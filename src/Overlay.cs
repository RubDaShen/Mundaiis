using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Mundaiis
{
    /// A transparent, click-through, always-on-top window covering one display, drawn with Direct2D.
    internal sealed class Overlay : IDisposable
    {
        const string ClassName = "MundaiisOverlay";
        static WndProc wndProc;            // kept alive for as long as the class is registered
        static bool registered;
        public static Action DisplayChanged;
        public static Func<int, int, bool> CanGrab;    // whether the mouse pointer at screen point (x, y) is over something it can pick up (a pine tree)...
        public static Func<int, int, bool> Grab;       // ...picks it up there (false: nothing there)...
        public static Action LetGo;                    // ...and lets go of it
        static readonly Dictionary<IntPtr, Overlay> byHwnd = new Dictionary<IntPtr, Overlay>();
        static IntPtr hand;

        public readonly Display Mon;
        public readonly IntPtr Hwnd;
        public bool NeedsFrame = true;
        readonly ID2D1Factory factory;
        readonly SpriteAtlas atlas;
        readonly int width, height;
        readonly Dictionary<Surface, PileTexture> textures = new Dictionary<Surface, PileTexture>();
        readonly List<Surface> deadScratch = new List<Surface>();
        ID2D1HwndRenderTarget rt;
        ID2D1Bitmap atlasBitmap;
        IntPtr atlasPtr;
        IntPtr figureBrush;                  // the shoveler: one flat colour, no shading
        readonly Dictionary<uint[], PileTexture> treePictures = new Dictionary<uint[], PileTexture>();   // by the trees' pixels
        readonly Dictionary<LightsPicture, PileTexture> lightPictures = new Dictionary<LightsPicture, PileTexture>();
        readonly List<LightsPicture> deadLights = new List<LightsPicture>();
        readonly List<uint[]> deadPictures = new List<uint[]>();
        readonly Dictionary<int, PileTexture> ballPictures = new Dictionary<int, PileTexture>();         // by size (shading: size + 1000)
        readonly List<int> deadBalls = new List<int>();
        bool visible = true, revealed;
        bool takesMouse;                     // the mouse goes to this window, not through it (only over a pine tree, or while carrying one)
        double retryAt;

        sealed class PileTexture
        {
            public ID2D1Bitmap Bitmap;
            public IntPtr Ptr;
            public int W, BH, Version;
        }

        public Overlay(Display mon, ID2D1Factory factory, SpriteAtlas atlas, bool hideFromCapture)
        {
            Mon = mon;
            this.factory = factory;
            this.atlas = atlas;
            IntPtr inst = Native.GetModuleHandle(null);
            if (!registered)
            {
                wndProc = WindowProc;
                var wc = new WNDCLASSEX();
                wc.cbSize = Marshal.SizeOf(typeof(WNDCLASSEX));
                wc.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc);
                wc.hInstance = inst;
                wc.lpszClassName = ClassName;
                Native.RegisterClassEx(ref wc);
                registered = true;
            }
            // One pixel short of the full display, so the shell never mistakes us for a full-screen app.
            width = mon.Bounds.Width;
            height = mon.Bounds.Height - 1;
            int ex = Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOPMOST
                   | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            Hwnd = Native.CreateWindowEx(ex, ClassName, "Mundaiis", Native.WS_POPUP,
                mon.Bounds.Left, mon.Bounds.Top, width, height, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
            if (Hwnd == IntPtr.Zero) throw new InvalidOperationException("Could not create the snow window.");
            byHwnd[Hwnd] = this;
            Native.SetLayeredWindowAttributes(Hwnd, 0, 0, Native.LWA_ALPHA);     // invisible until the first frame
            var glass = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Native.DwmExtendFrameIntoClientArea(Hwnd, ref glass);                // per-pixel alpha from our drawing
            SetCaptureExcluded(hideFromCapture);
            Native.ShowWindow(Hwnd, Native.SW_SHOWNOACTIVATE);
        }

        static IntPtr WindowProc(IntPtr h, uint msg, IntPtr wp, IntPtr lp)
        {
            switch (msg)
            {
                case Native.WM_NCHITTEST:
                    try { return new IntPtr(MouseHere(h, lp) ? Native.HTCLIENT : Native.HTTRANSPARENT); }
                    catch (Exception e) { Mishap(h, e); return new IntPtr(Native.HTTRANSPARENT); }
                case Native.WM_MOUSEACTIVATE: return new IntPtr(Native.MA_NOACTIVATE);
                case Native.WM_SETCURSOR:
                    if (hand == IntPtr.Zero) hand = Native.LoadCursor(IntPtr.Zero, new IntPtr(Native.IDC_HAND));
                    Native.SetCursor(hand);
                    return new IntPtr(1);
                case Native.WM_LBUTTONDOWN:
                    try { PressAt(h); }
                    catch (Exception e) { Mishap(h, e); }
                    return IntPtr.Zero;
                case Native.WM_LBUTTONUP:
                    if (Native.GetCapture() == h) Native.ReleaseCapture();     // (losing the mouse lets go of the tree)
                    return IntPtr.Zero;
                case Native.WM_CAPTURECHANGED:
                    try { if (LetGo != null) LetGo(); }
                    catch (Exception e) { Mishap(h, e); }
                    return IntPtr.Zero;
                case Native.WM_ERASEBKGND: return new IntPtr(1);
                case Native.WM_PAINT: Native.ValidateRect(h, IntPtr.Zero); return IntPtr.Zero;
                case Native.WM_DISPLAYCHANGE:
                case Native.WM_DPICHANGED:
                    Notify();
                    return IntPtr.Zero;
                case Native.WM_SETTINGCHANGE:
                    if (wp.ToInt64() == Native.SPI_SETWORKAREA) Notify();
                    break;
            }
            return Native.DefWindowProc(h, msg, wp, lp);
        }

        static void Notify()
        {
            Action a = DisplayChanged;
            if (a != null) a();
        }

        /// Lets the mouse through (off), or takes it (on: the pointer is over a pine tree it can pick up). While
        /// it carries one, it keeps the mouse till the button comes up.
        public void TakeMouse(bool on)
        {
            if (on == takesMouse || Native.GetCapture() == Hwnd) return;
            takesMouse = on;
            int ex = Native.GetWindowLong(Hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(Hwnd, Native.GWL_EXSTYLE, on ? ex & ~Native.WS_EX_TRANSPARENT : ex | Native.WS_EX_TRANSPARENT);
        }

        /// Whether the mouse goes to snow window h at the screen point in lp: only while it carries a tree, or over
        /// a tree the pointer can pick up. Off the tree, the window lets the mouse through again at once.
        static bool MouseHere(IntPtr h, IntPtr lp)
        {
            Overlay o;
            if (!byHwnd.TryGetValue(h, out o) || !o.takesMouse) return false;
            if (Native.GetCapture() == h) return true;
            long v = lp.ToInt64();
            int x = (short)(v & 0xFFFF), y = (short)((v >> 16) & 0xFFFF);
            Func<int, int, bool> can = CanGrab;
            if (can != null && can(x, y)) return true;
            o.TakeMouse(false);
            return false;
        }

        /// Something went wrong handling the mouse on snow window h (Windows calls in here directly, so it mustn't
        /// get out): it's noted in the error log, and the window lets the mouse through again.
        static void Mishap(IntPtr h, Exception e)
        {
            ErrorLog.Write(e);
            try
            {
                if (Native.GetCapture() == h) Native.ReleaseCapture();
                Overlay o;
                if (byHwnd.TryGetValue(h, out o)) o.TakeMouse(false);
            }
            catch (Exception) { }
        }

        /// The left button went down on snow window h: it picks up the tree under the pointer and keeps the mouse
        /// while it's carried (if there's no tree there after all, it lets the mouse through again).
        static void PressAt(IntPtr h)
        {
            POINT p;
            Func<int, int, bool> grab = Grab;
            if (grab != null && Native.GetCursorPos(out p) && grab(p.X, p.Y))
            {
                Native.SetCapture(h);
                return;
            }
            Overlay o;
            if (byHwnd.TryGetValue(h, out o)) o.TakeMouse(false);
        }

        public bool Visible { get { return visible; } }

        public void SetVisible(bool v)
        {
            if (v == visible) return;
            visible = v;
            if (v)
            {
                Native.ShowWindow(Hwnd, Native.SW_SHOWNOACTIVATE);
                KeepOnTop();
                NeedsFrame = true;
            }
            else Native.ShowWindow(Hwnd, Native.SW_HIDE);
        }

        public void KeepOnTop()
        {
            Native.SetWindowPos(Hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        }

        public void SetCaptureExcluded(bool on)
        {
            try { Native.SetWindowDisplayAffinity(Hwnd, on ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_NONE); }
            catch (Exception) { }
        }

        bool EnsureDevice(double now)
        {
            if (rt != null) return true;
            if (now < retryAt) return false;
            var rtp = new D2D_RENDER_TARGET_PROPERTIES();
            rtp.PixelFormat.Format = D2D.DXGI_FORMAT_B8G8R8A8_UNORM;
            rtp.PixelFormat.AlphaMode = D2D.ALPHA_MODE_PREMULTIPLIED;
            rtp.DpiX = 96f;
            rtp.DpiY = 96f;
            var hp = new D2D_HWND_RENDER_TARGET_PROPERTIES();
            hp.Hwnd = Hwnd;
            hp.PixelSize = new D2D_SIZE_U(width, height);
            hp.PresentOptions = D2D.PRESENT_OPTIONS_IMMEDIATELY;     // we pace frames ourselves
            ID2D1HwndRenderTarget target;
            int hr = factory.CreateHwndRenderTarget(ref rtp, ref hp, out target);
            if (hr < 0 || target == null) { retryAt = now + 2.0; return false; }
            rt = target;
            atlasBitmap = CreateBitmap(atlas.Pixels, atlas.Width, atlas.Height);
            if (atlasBitmap == null) { ReleaseDevice(); retryAt = now + 2.0; return false; }
            atlasPtr = Marshal.GetComInterfaceForObject(atlasBitmap, typeof(ID2D1Bitmap));
            var color = new D2D_COLOR_F { R = 0x38 / 255f, G = 0xAF / 255f, B = 0xFF / 255f, A = 1f };   // #38AFFF
            if (rt.CreateSolidColorBrush(ref color, IntPtr.Zero, out figureBrush) < 0) figureBrush = IntPtr.Zero;
            return true;
        }

        void ReleaseDevice()
        {
            FreeTrees();
            foreach (PileTexture t in lightPictures.Values) FreeTexture(t);
            lightPictures.Clear();
            foreach (PileTexture t in ballPictures.Values) FreeTexture(t);
            ballPictures.Clear();
            foreach (PileTexture t in textures.Values) FreeTexture(t);
            textures.Clear();
            if (atlasPtr != IntPtr.Zero) { Marshal.Release(atlasPtr); atlasPtr = IntPtr.Zero; }
            if (figureBrush != IntPtr.Zero) { Marshal.Release(figureBrush); figureBrush = IntPtr.Zero; }
            D2D.Release(atlasBitmap);
            atlasBitmap = null;
            D2D.Release(rt);
            rt = null;
        }

        static void FreeTexture(PileTexture t)
        {
            if (t.Ptr != IntPtr.Zero) { Marshal.Release(t.Ptr); t.Ptr = IntPtr.Zero; }
            D2D.Release(t.Bitmap);
            t.Bitmap = null;
        }

        unsafe ID2D1Bitmap CreateBitmap(uint[] pixels, int w, int h)
        {
            D2D_BITMAP_PROPERTIES props = D2D.BitmapProperties();
            ID2D1Bitmap bmp;
            int hr;
            fixed (uint* p = pixels) hr = rt.CreateBitmap(new D2D_SIZE_U(w, h), (IntPtr)p, (uint)(w * 4), ref props, out bmp);
            return hr < 0 ? null : bmp;
        }

        unsafe void Upload(PileTexture t, Surface s, int c0, int c1)
        {
            var r = new D2D_RECT_U((uint)c0, 0u, (uint)c1, (uint)s.BH);
            fixed (uint* p = s.Pixels) t.Bitmap.CopyFromMemory(ref r, (IntPtr)(p + c0), (uint)(s.W * 4));
        }

        PileTexture TextureFor(Surface s)
        {
            PileTexture t;
            if (textures.TryGetValue(s, out t) && (t.W != s.W || t.BH != s.BH))
            {
                FreeTexture(t);
                textures.Remove(s);
                t = null;
            }
            if (t == null)
            {
                ID2D1Bitmap bmp = CreateBitmap(s.Pixels, s.W, s.BH);
                if (bmp == null) return null;
                t = new PileTexture();
                t.Bitmap = bmp;
                t.Ptr = Marshal.GetComInterfaceForObject(bmp, typeof(ID2D1Bitmap));
                t.W = s.W;
                t.BH = s.BH;
                t.Version = s.Version;
                textures[s] = t;
                return t;
            }
            if (t.Version != s.Version)
            {
                if (t.Version == s.Version - 1 && s.UploadMax > s.UploadMin) Upload(t, s, s.UploadMin, s.UploadMax);
                else Upload(t, s, 0, s.W);
                t.Version = s.Version;
            }
            return t;
        }

        public void Render(World w, double now)
        {
            if (!visible || !EnsureDevice(now)) return;
            RECT b = Mon.Bounds;
            float ox = b.Left, oy = b.Top;
            rt.BeginDraw();
            var clear = new D2D_COLOR_F();
            rt.Clear(ref clear);

            // 1. snow piles, back-most first, with whatever is behind other windows cut away. Each pine tree
            //    goes in at the depth of what it stands on (the floor, or its window): behind its own snow and
            //    the snow it stands in, in front of what's further back. Snowballs go in just before the snow
            //    they rest on, which covers the bit of them pressed into it; one falling apart, just after it,
            //    fading into the snow it turned into. A window's Christmas lights go in after its snow, over
            //    its corner; ones falling off, at the very front.
            List<Surface> list = w.Surfaces;
            List<PineTree> trees = w.Trees;           // back to front, too
            int nextTree = 0;
            for (int k = 0; k < list.Count; k++)
            {
                Surface s = list[k];
                while (nextTree < trees.Count && s.Z <= trees[nextTree].Z) DrawTree(w, trees[nextTree++], ox, oy, b);
                bool balls = w.Balls.Count > 0;
                if (balls) DrawBallsOn(w, s, false, ox, oy, b);
                DrawPile(w, s, ox, oy, b);
                if (balls) DrawBallsOn(w, s, true, ox, oy, b);
                if (s.Kind == SurfaceKind.Window && w.Lights.Count > 0) DrawLightsOn(w, s, ox, oy, b);
            }

            while (nextTree < trees.Count) DrawTree(w, trees[nextTree++], ox, oy, b);
            for (int i = 0; i < w.Lights.Count; i++) if (w.Lights[i].Falling) DrawLights(w, w.Lights[i], ox, oy, b);

            // 2. twinkles on the snow
            var sparkSrc = new D2D_RECT_F(atlas.SparkleX, 1, atlas.SparkleX + atlas.SparkleSize, 1 + atlas.SparkleSize);
            for (int i = 0; i < w.Sparkles.Count; i++)
            {
                Sparkle sp = w.Sparkles[i];
                Surface s = sp.S;
                float x = s.Left + sp.Col + 0.5f + s.DrawDX;
                float y = s.Top + s.BaseOff[sp.Col] - s.H[sp.Col] + 0.6f * s.Scale;
                if (x < b.Left || x > b.Right || y < b.Top || y > b.Bottom) continue;
                if (w.IsCovered((int)x, (int)y - 1, s.Z)) continue;
                float e = (float)Math.Sin(Math.PI * sp.T / sp.Dur);
                float half = atlas.SparkleSize * sp.Size * (0.55f + 0.45f * e) * 0.5f;
                var d = new D2D_RECT_F(x - ox - half, y - oy - half, x - ox + half, y - oy + half);
                rt.DrawBitmap(atlasPtr, ref d, e * e, D2D.INTERPOLATION_LINEAR, ref sparkSrc);
            }

            // 3. shovelfuls flying off into the distance, then the shovelers themselves
            for (int i = 0; i < w.Tossed.Count; i++)
            {
                Tossed p = w.Tossed[i];
                float a = p.Age / p.Life;
                Sprite(p.X, p.Y, p.R * (1f - 0.7f * a), 0.95f * (1f - a) * (1f - 0.3f * a), ox, oy, b);
            }
            for (int i = 0; i < w.Shovelers.Count; i++) DrawFigure(w.Shovelers[i].Figure, ox, oy, b);

            // 4. clumps falling off ledges
            for (int i = 0; i < w.Clumps.Count; i++)
            {
                Clump c = w.Clumps[i];
                if (c.R2 > 0f) Sprite(c.X + c.Ox, c.Y + c.Oy, c.R2, c.Alpha, ox, oy, b);
                Sprite(c.X, c.Y, c.R, c.Alpha, ox, oy, b);
            }
            for (int i = 0; i < w.Balls.Count; i++) if (w.Balls[i].S == null) DrawBall(w, w.Balls[i], ox, oy, b);   // ...and snowballs

            // 5. snowflakes, far to near
            Flake[] fl = w.Flakes;
            for (int i = 0; i < fl.Length; i++)
            {
                if (fl[i].Resting) continue;
                Sprite(fl[i].X, fl[i].Y, fl[i].R, fl[i].Alpha, ox, oy, b);
            }

            int hr = rt.EndDraw(IntPtr.Zero, IntPtr.Zero);
            if (hr < 0)
            {
                ReleaseDevice();          // device lost (driver reset, sleep...): rebuild next frame
                retryAt = now + 0.5;
                return;
            }
            NeedsFrame = false;
            if (!revealed)
            {
                revealed = true;
                Native.SetLayeredWindowAttributes(Hwnd, 0, 255, Native.LWA_ALPHA);
            }
            if ((w.Frame & 31) == 0) { SweepTextures(); SweepTrees(w); SweepBalls(w); SweepLights(w); }
        }

        /// A ledge's snow, with whatever is behind other windows cut away.
        void DrawPile(World w, Surface s, float ox, float oy, RECT b)
        {
            if (!s.HasSnow) return;
            float lean = s.DrawDX;                                     // the tree's snow sways with it
            int reach = lean == 0f ? 0 : (int)Math.Ceiling(Math.Abs(lean));
            var pr = new RECT(s.Left - reach, s.BitmapTop, s.Right + reach, s.BitmapTop + s.BH);
            if (!pr.Intersects(b)) return;
            PileTexture t = TextureFor(s);
            if (t == null) return;
            var dest = new D2D_RECT_F(s.Left + lean - ox, pr.Top - oy, s.Right + lean - ox, pr.Bottom - oy);
            var src = new D2D_RECT_F(0f, 0f, s.W, s.BH);
            int filter = lean == 0f ? D2D.INTERPOLATION_NEAREST : D2D.INTERPOLATION_LINEAR;
            List<RECT> parts = w.VisiblePieces(pr, s.Z);
            if (parts.Count == 1 && parts[0].SameAs(pr))
            {
                rt.DrawBitmap(t.Ptr, ref dest, 1f, filter, ref src);
                return;
            }
            for (int p = 0; p < parts.Count; p++)
            {
                RECT q = parts[p];
                var clip = new D2D_RECT_F(q.Left - ox, q.Top - oy, q.Right - ox, q.Bottom - oy);
                rt.PushAxisAlignedClip(ref clip, D2D.ANTIALIAS_ALIASED);
                rt.DrawBitmap(t.Ptr, ref dest, 1f, filter, ref src);
                rt.PopAxisAlignedClip();
            }
        }

        void Sprite(float x, float y, float r, float alpha, float ox, float oy, RECT b)
        {
            float reach = 3f * r + 4f;
            if (x + reach < b.Left || x - reach > b.Right || y + reach < b.Top || y - reach > b.Bottom) return;
            int k = atlas.BucketFor(r);
            float half = atlas.CellSize[k] * (r / atlas.Radius[k]) * 0.5f;
            float cx = x - ox, cy = y - oy;
            var d = new D2D_RECT_F(cx - half, cy - half, cx + half, cy + half);
            var src = new D2D_RECT_F(atlas.CellX[k], 1, atlas.CellX[k] + atlas.CellSize[k], 1 + atlas.CellSize[k]);
            rt.DrawBitmap(atlasPtr, ref d, alpha, D2D.INTERPOLATION_LINEAR, ref src);
        }

        /// A pine tree, with whatever windows stand in front of it cut away: in one piece (at its size while
        /// it grows in or falls), or while it sways, in strips that lean further the higher up they are.
        void DrawTree(World w, PineTree t, float ox, float oy, RECT b)
        {
            float x0, y0, x1, y1;
            t.Frame(out x0, out y0, out x1, out y1);
            if (x1 - x0 < 0.5f) return;
            int lean = (int)Math.Ceiling(Math.Abs(t.Sway)) + 1;
            var r = new RECT((int)Math.Floor(x0) - lean, (int)Math.Floor(y0), (int)Math.Ceiling(x1) + lean, (int)Math.Ceiling(y1));
            if (!r.Intersects(b)) return;
            IntPtr pic = TreePicture(t);
            if (pic == IntPtr.Zero) return;
            List<RECT> parts = w.VisiblePieces(r, t.Z);
            bool whole = parts.Count == 1 && parts[0].SameAs(r);
            bool exact = t.Size == 1f && !t.Falling && !t.Dropping;
            int band = Math.Max(3, t.H / 16);
            for (int p = 0; p < parts.Count; p++)
            {
                if (!whole)
                {
                    RECT q = parts[p];
                    var clip = new D2D_RECT_F(q.Left - ox, q.Top - oy, q.Right - ox, q.Bottom - oy);
                    rt.PushAxisAlignedClip(ref clip, D2D.ANTIALIAS_ALIASED);
                }
                if (t.Sway == 0f)
                {
                    var dest = new D2D_RECT_F(x0 - ox, y0 - oy, x1 - ox, y1 - oy);
                    var src = new D2D_RECT_F(0f, 0f, t.W, t.H);
                    rt.DrawBitmap(pic, ref dest, 1f, exact ? D2D.INTERPOLATION_NEAREST : D2D.INTERPOLATION_LINEAR, ref src);
                }
                else
                {
                    float f = (x1 - x0) / t.W;
                    for (int y = 0; y < t.H; y += band)
                    {
                        int y2 = Math.Min(t.H, y + band);
                        float dx = t.LeanAtRow((y + y2) * 0.5f) * f;
                        var dest = new D2D_RECT_F(x0 + dx - ox, y0 + y * f - oy, x1 + dx - ox, y0 + y2 * f - oy);
                        var src = new D2D_RECT_F(0f, y, t.W, y2);
                        rt.DrawBitmap(pic, ref dest, 1f, D2D.INTERPOLATION_LINEAR, ref src);
                    }
                }
                if (!whole) rt.PopAxisAlignedClip();
            }
        }

        /// The picture of a tree on the graphics card (trees of one style share theirs).
        IntPtr TreePicture(PineTree t)
        {
            PileTexture pic;
            if (treePictures.TryGetValue(t.Pixels, out pic)) return pic.Ptr;
            ID2D1Bitmap bmp = CreateBitmap(t.Pixels, t.W, t.H);
            if (bmp == null) return IntPtr.Zero;
            pic = new PileTexture();
            pic.Bitmap = bmp;
            pic.Ptr = Marshal.GetComInterfaceForObject(bmp, typeof(ID2D1Bitmap));
            treePictures[t.Pixels] = pic;
            return pic.Ptr;
        }

        void FreeTrees()
        {
            foreach (PileTexture pic in treePictures.Values) FreeTexture(pic);
            treePictures.Clear();
        }

        /// Lets go of tree pictures no tree uses any more (another style, say).
        void SweepTrees(World w)
        {
            if (treePictures.Count == 0) return;
            deadPictures.Clear();
            foreach (uint[] key in treePictures.Keys)
            {
                bool used = false;
                foreach (PineTree t in w.Trees) if (t.Pixels == key) { used = true; break; }
                if (!used) deadPictures.Add(key);
            }
            foreach (uint[] key in deadPictures)
            {
                FreeTexture(treePictures[key]);
                treePictures.Remove(key);
            }
        }

        /// The snowballs on ledge s: the ones in one piece, or (falling) the ones falling apart.
        void DrawBallsOn(World w, Surface s, bool falling, float ox, float oy, RECT b)
        {
            List<Snowball> balls = w.Balls;
            for (int i = 0; i < balls.Count; i++)
                if (balls[i].S == s && (balls[i].Collapsing >= 0) == falling) DrawBall(w, balls[i], ox, oy, b);
        }

        /// A snowball: its picture turned as far as it has rolled, with its shading laid over it upright (the
        /// light doesn't turn with it), and cut away wherever a window stands in front of it.
        void DrawBall(World w, Snowball ball, float ox, float oy, RECT bounds)
        {
            if (ball.Gone || ball.R < 0.3f || ball.Opacity <= 0.004f) return;
            int k = SnowballArt.PictureFor(ball.R);
            float f = ball.R / SnowballArt.Radius[k];
            float sx = f, sy = f;
            float half = SnowballArt.Size[k] * 0.5f;
            float cx = ball.X, cy = ball.Y;
            var r = new RECT((int)Math.Floor(cx - half * sx) - 1, (int)Math.Floor(cy - half * sy) - 1,
                             (int)Math.Ceiling(cx + half * sx) + 1, (int)Math.Ceiling(cy + half * sy) + 1);
            if (!r.Intersects(bounds)) return;
            IntPtr body = BallPicture(k, false), shade = BallPicture(k, true);
            if (body == IntPtr.Zero || shade == IntPtr.Zero) return;
            RECT shown = r;
            if (ball.Collapsing >= 0 && ball.S != null)       // falling apart: what hung past its window's end has dropped off
            {
                shown.Left = Math.Max(shown.Left, ball.S.Left);
                shown.Right = Math.Min(shown.Right, ball.S.Right);
                if (shown.Right <= shown.Left) return;
            }
            List<RECT> parts = ball.S != null ? w.VisiblePieces(shown, ball.S.Z) : null;
            bool whole = parts == null || (parts.Count == 1 && parts[0].SameAs(r));
            int count = whole ? 1 : parts.Count;
            float cos = (float)Math.Cos(ball.Angle), sin = (float)Math.Sin(ball.Angle);
            var turned = new D2D_MATRIX_3X2_F { M11 = cos * sx, M12 = sin * sy, M21 = -sin * sx, M22 = cos * sy, Dx = cx - ox, Dy = cy - oy };
            var upright = new D2D_MATRIX_3X2_F { M11 = sx, M22 = sy, Dx = cx - ox, Dy = cy - oy };
            var plain = new D2D_MATRIX_3X2_F { M11 = 1f, M22 = 1f };
            var dest = new D2D_RECT_F(-half, -half, half, half);
            var src = new D2D_RECT_F(0f, 0f, SnowballArt.Size[k], SnowballArt.Size[k]);
            for (int p = 0; p < count; p++)
            {
                if (!whole)
                {
                    RECT q = parts[p];
                    var clip = new D2D_RECT_F(q.Left - ox, q.Top - oy, q.Right - ox, q.Bottom - oy);
                    rt.PushAxisAlignedClip(ref clip, D2D.ANTIALIAS_ALIASED);
                }
                rt.SetTransform(ref turned);
                rt.DrawBitmap(body, ref dest, ball.Opacity, D2D.INTERPOLATION_LINEAR, ref src);
                rt.SetTransform(ref upright);
                rt.DrawBitmap(shade, ref dest, ball.Opacity, D2D.INTERPOLATION_LINEAR, ref src);
                rt.SetTransform(ref plain);
                if (!whole) rt.PopAxisAlignedClip();
            }
        }

        /// A snowball's picture (or its shading) at size k, on the graphics card.
        IntPtr BallPicture(int k, bool shading)
        {
            int key = shading ? k + 1000 : k;
            PileTexture pic;
            if (ballPictures.TryGetValue(key, out pic)) return pic.Ptr;
            int n = SnowballArt.Size[k];
            ID2D1Bitmap bmp = CreateBitmap(shading ? SnowballArt.Shade(k) : SnowballArt.Body(k), n, n);
            if (bmp == null) return IntPtr.Zero;
            pic = new PileTexture();
            pic.Bitmap = bmp;
            pic.Ptr = Marshal.GetComInterfaceForObject(bmp, typeof(ID2D1Bitmap));
            ballPictures[key] = pic;
            return pic.Ptr;
        }

        /// Lets go of big snowball pictures no snowball is about the size of any more (a giant one's take a lot of room).
        void SweepBalls(World w)
        {
            if (ballPictures.Count == 0) return;
            deadBalls.Clear();
            foreach (int key in ballPictures.Keys)
            {
                int k = key % 1000;
                if (SnowballArt.Size[k] > SnowballArt.QuickSize && !SnowballArt.InUse(k, w.Balls)) deadBalls.Add(key);
            }
            foreach (int key in deadBalls)
            {
                FreeTexture(ballPictures[key]);
                ballPictures.Remove(key);
            }
            SnowballArt.Trim(w.Balls);
        }

        /// The Christmas lights on window ledge s's corner (the ones falling off are drawn at the very front).
        void DrawLightsOn(World w, Surface s, float ox, float oy, RECT b)
        {
            List<WindowLights> lights = w.Lights;
            for (int i = 0; i < lights.Count; i++) if (lights[i].Host == s && !lights[i].Falling) DrawLights(w, lights[i], ox, oy, b);
        }

        /// A window's Christmas lights, with whatever windows stand in front of them cut away: each bulb's glow,
        /// under the picture; the picture; and over each bulb its dimmed picture, as strongly as its twinkle has
        /// it just now.
        void DrawLights(World w, WindowLights c, float ox, float oy, RECT b)
        {
            float x0, y0, x1, y1;
            c.Frame(out x0, out y0, out x1, out y1);
            LightsPicture p = c.Pic;
            float f = (x1 - x0) / p.W;                                     // its size just now
            if (f < 0.01f) return;
            float half = p.GlowSize * 0.5f * f;
            var r = new RECT((int)Math.Floor(x0 - half), (int)Math.Floor(y0 - half), (int)Math.Ceiling(x1 + half), (int)Math.Ceiling(y1 + half));
            if (!r.Intersects(b)) return;
            IntPtr pic = LightsBitmap(p);
            if (pic == IntPtr.Zero) return;
            List<RECT> parts = w.VisiblePieces(r, c.Z);
            bool whole = parts.Count == 1 && parts[0].SameAs(r);
            int filter = c.Size == 1f && !c.Falling ? D2D.INTERPOLATION_NEAREST : D2D.INTERPOLATION_LINEAR;
            int n = p.Art.BulbCount;
            for (int k = 0; k < parts.Count; k++)
            {
                if (!whole)
                {
                    RECT q = parts[k];
                    var clip = new D2D_RECT_F(q.Left - ox, q.Top - oy, q.Right - ox, q.Bottom - oy);
                    rt.PushAxisAlignedClip(ref clip, D2D.ANTIALIAS_ALIASED);
                }
                for (int i = 0; i < n; i++)
                {
                    float glow = c.GlowOf(i);
                    if (glow <= 0.01f) continue;
                    float gx = x0 + p.GlowCX[i] * f - ox, gy = y0 + p.GlowCY[i] * f - oy;
                    var dest = new D2D_RECT_F(gx - half, gy - half, gx + half, gy + half);
                    var src = new D2D_RECT_F(p.GlowX[i], p.GlowY, p.GlowX[i] + p.GlowSize, p.GlowY + p.GlowSize);
                    rt.DrawBitmap(pic, ref dest, glow, D2D.INTERPOLATION_LINEAR, ref src);
                }
                var all = new D2D_RECT_F(x0 - ox, y0 - oy, x1 - ox, y1 - oy);
                var drawing = new D2D_RECT_F(0f, 0f, p.W, p.H);
                rt.DrawBitmap(pic, ref all, 1f, filter, ref drawing);
                for (int i = 0; i < n; i++)
                {
                    float dim = c.DimOf(i);
                    if (dim <= 0.01f) continue;
                    RECT q = p.Bulbs[i];
                    int top = (i + 1) * p.H;
                    var dest = new D2D_RECT_F(x0 + q.Left * f - ox, y0 + q.Top * f - oy, x0 + q.Right * f - ox, y0 + q.Bottom * f - oy);
                    var src = new D2D_RECT_F(q.Left, top + q.Top, q.Right, top + q.Bottom);
                    rt.DrawBitmap(pic, ref dest, dim, filter, ref src);
                }
                if (!whole) rt.PopAxisAlignedClip();
            }
        }

        /// The lights' picture on the graphics card (every window's lights at one scaling share it).
        IntPtr LightsBitmap(LightsPicture p)
        {
            PileTexture pic;
            if (lightPictures.TryGetValue(p, out pic)) return pic.Ptr;
            ID2D1Bitmap bmp = CreateBitmap(p.Pixels, p.AtlasW, p.AtlasH);
            if (bmp == null) return IntPtr.Zero;
            pic = new PileTexture();
            pic.Bitmap = bmp;
            pic.Ptr = Marshal.GetComInterfaceForObject(bmp, typeof(ID2D1Bitmap));
            lightPictures[p] = pic;
            return pic.Ptr;
        }

        /// Lets go of lights' pictures no lights use any more (theirs were at another scaling, say).
        void SweepLights(World w)
        {
            if (lightPictures.Count == 0) return;
            deadLights.Clear();
            foreach (LightsPicture p in lightPictures.Keys)
            {
                bool used = false;
                foreach (WindowLights c in w.Lights) if (c.Pic == p) { used = true; break; }
                if (!used) deadLights.Add(p);
            }
            foreach (LightsPicture p in deadLights)
            {
                FreeTexture(lightPictures[p]);
                lightPictures.Remove(p);
            }
        }

        /// A stick figure: lines with round ends (a dot at each end) and a ring for the head.
        void DrawFigure(StickFigure f, float ox, float oy, RECT b)
        {
            if (figureBrush == IntPtr.Zero) return;
            if (f.Right < b.Left || f.Left > b.Right || f.Bottom < b.Top || f.Top > b.Bottom) return;
            if (f.Opacity <= 0.004f) return;
            // Fading: the whole figure is drawn into a layer and the layer is faded, so that its
            // overlapping lines and joints don't show through each other.
            bool fading = f.Opacity < 0.996f;
            if (fading)
            {
                var layer = new D2D_LAYER_PARAMETERS();
                layer.ContentBounds = new D2D_RECT_F(f.Left - ox, f.Top - oy, f.Right - ox, f.Bottom - oy);
                layer.MaskTransform.M11 = 1f;
                layer.MaskTransform.M22 = 1f;
                layer.Opacity = f.Opacity;
                rt.PushLayer(ref layer, IntPtr.Zero);
            }
            float w = f.Stroke, cap = w * 0.5f;
            for (int i = 0; i < f.Lines; i++)
            {
                float x0 = f.A[i].X - ox, y0 = f.A[i].Y - oy, x1 = f.B[i].X - ox, y1 = f.B[i].Y - oy;
                rt.DrawLine(new D2D_POINT_2F(x0, y0), new D2D_POINT_2F(x1, y1), figureBrush, w, IntPtr.Zero);
                var e0 = new D2D_ELLIPSE(x0, y0, cap);
                var e1 = new D2D_ELLIPSE(x1, y1, cap);
                rt.FillEllipse(ref e0, figureBrush);
                rt.FillEllipse(ref e1, figureBrush);
            }
            var head = new D2D_ELLIPSE(f.Head.X - ox, f.Head.Y - oy, f.HeadRadius);
            rt.DrawEllipse(ref head, figureBrush, w, IntPtr.Zero);
            for (int i = 0; i < f.SnowCount; i++) Sprite(f.Snow[i].X, f.Snow[i].Y, f.SnowR[i], 1f, ox, oy, b);
            if (fading) rt.PopLayer();
        }

        void SweepTextures()
        {
            deadScratch.Clear();
            foreach (var kv in textures) if (kv.Key.Dead) deadScratch.Add(kv.Key);
            foreach (Surface s in deadScratch)
            {
                FreeTexture(textures[s]);
                textures.Remove(s);
            }
        }

        public void Dispose()
        {
            ReleaseDevice();
            Native.DestroyWindow(Hwnd);
            byHwnd.Remove(Hwnd);
        }
    }
}
