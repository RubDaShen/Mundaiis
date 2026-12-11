using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Mundaiis
{
    /// Christmas lights on a snowy window: on each of its top corners, a string of cartoon bulbs wound round a
    /// cap of snow that drapes over the corner, and somewhere along its top edge in between, one more on a
    /// drift of snow (the drawings in assets\textures-references: christmas-lights.png for the top-left corner,
    /// christmas-lights-2.png for the top-right one and christmas-lights-3.png for in between, traced into shapes
    /// in LightsArt). Each bulb twinkles slowly, in its own time: it dims a little and brightens again, glowing
    /// softly as it does. The lights pop out of their spot when a window gets them, ride along with it, and
    /// fall off, shrinking away, when it loses its snowy ledge (closed, minimised or maximised) or room for
    /// them. The window's own snow stays down behind the lights' snow, and drifts up against it.
    internal sealed class WindowLights
    {
        public const int TopLeft = 0, TopRight = 1, Between = 2;   // the spots on a window
        public const float Wide = 76f;                        // how big the lights are: the top-left drawing this wide, in pixels at 100% scaling (the others to the same scale)
        public static readonly LightsArt[] Art = { LightsArt.TopLeft, LightsArt.TopRight, LightsArt.Between };   // the drawing for each spot...
        public static readonly float[] AnchorX = { 255f, 572f, 428f }, AnchorY = { 195f, 264f, 280f };   // ...and the point in it (its pixels) that goes on the window's corner (in between: on its top edge)
        const float Gap = 20f;                                // in between: at least this far from the lights on the corners (pixels at 100%)
        const float Dim = 0.5f;                               // how far a bulb dims as it twinkles (0: never, 1: right down to its dimmed picture)
        const float GrowTime = 0.45f, FallTime = 1f;

        public readonly Surface Host;                         // the window's ledge
        public readonly int Spot;                             // where on the window: TopLeft, TopRight or Between
        public readonly LightsPicture Pic;
        public int Left, Top;                                 // where the picture sits on the screen
        public int Z;                                         // its place in the z-order: its window's
        public float Size;                                    // drawn at this size: it pops in, and shrinks away as it falls
        public bool Falling, Gone;
        public int SeenFrame;
        readonly float[] light;                               // how brightly each bulb shines just now (0 at its dimmest, 1 lit)
        readonly double[] rate, phase;                        // ...its own slow twinkle
        readonly float along;                                 // in between: how far along the stretch between the corners' lights (0..1)
        bool grown;
        double born, fellAt;
        float drop, dropSpeed;

        public WindowLights(Surface host, int spot, Random rnd, double now)
        {
            Host = host;
            Spot = spot;
            Pic = LightsPicture.For(spot, host.Scale);
            born = now;
            along = (float)rnd.NextDouble();
            int n = Pic.Art.BulbCount;
            light = new float[n];
            rate = new double[n];
            phase = new double[n];
            for (int i = 0; i < n; i++)
            {
                rate[i] = 2.0 * Math.PI / (3.5 + 3.0 * rnd.NextDouble());     // a breath every 3.5 to 6.5 seconds
                phase[i] = 2.0 * Math.PI * rnd.NextDouble();
            }
            Place();
            Twinkle(now);
        }

        /// How big the drawings are drawn on a screen at this scaling: picture pixels per pixel of a drawing.
        public static float SizeFor(float scale) { return Wide * scale / (Art[0].Right - Art[0].Left); }

        /// Whether a window (its ledge s, its rectangle r) has room for lights at `spot`: it's tall enough for
        /// them, and wide enough: for the top-left ones; for the top-right ones as well; for those two and the
        /// ones in between, with a little room on either side of these.
        public static bool Fits(Surface s, RECT r, int spot)
        {
            float sc = s.Scale, gap = Gap * sc;
            LightsPicture p = LightsPicture.For(spot, sc);
            if (r.Height < p.H - p.AnchorY + 20f * sc) return false;
            float left = Reach(TopLeft, sc), right = Reach(TopRight, sc);
            if (spot == TopLeft) return r.Width >= left + 30f * sc;
            if (spot == TopRight) return r.Width >= left + right + gap;
            return r.Width >= left + right + p.W + 2f * gap;
        }

        /// How far the lights on a corner reach along the window's top edge from the corner (pixels).
        static float Reach(int corner, float scale)
        {
            LightsPicture p = LightsPicture.For(corner, scale);
            return corner == TopLeft ? p.W - p.AnchorX : p.AnchorX;
        }

        /// Keeps it in its spot on its window (a window moves or changes size), and at that one's place in the
        /// z-order. The window's snow stays down behind it.
        public void Place()
        {
            Z = Host.Z;
            float x;
            if (Spot == TopLeft) x = Host.Left;
            else if (Spot == TopRight) x = Host.Right;
            else
            {
                float sc = Host.Scale, gap = Gap * sc;
                float from = Reach(TopLeft, sc) + gap, to = Host.W - Reach(TopRight, sc) - gap - Pic.W;   // where its picture's left edge may go (from the window's left edge)
                x = Host.Left + from + along * Math.Max(0f, to - from) + Pic.AnchorX;
            }
            Left = (int)Math.Round(x - Pic.AnchorX);
            Top = (int)Math.Round(Host.Top - Pic.AnchorY);
            Host.HoldDown(this, Left + Pic.HoldFrom - Host.Left, Pic.Hold);
        }

        /// Its right edge on the screen (pine trees sprout clear of it, and of its left edge).
        public float Right { get { return Left + Pic.W; } }

        /// Something about it is on the move: it pops in, or falls.
        public bool Busy { get { return !grown || Falling; } }

        /// Its window lost its ledge, or room for it, or the lights were switched off: it falls, shrinking away.
        public void Fall(double now)
        {
            if (Falling) return;
            Falling = true;
            fellAt = now;
            Z = -2;                                           // in front of everything while it falls
            Host.HoldDown(this, 0, null);
        }

        /// One frame: the bulbs twinkle; it pops in (out a little past full size and back), or falls.
        public void Animate(double now, float dt)
        {
            Twinkle(now);
            if (Falling)
            {
                float t = (float)(now - fellAt) / FallTime;
                dropSpeed += 980f * Host.Scale * dt;
                drop += dropSpeed * dt;
                Size = 1f - MathX.SmoothStep(0f, 1f, t);
                if (t >= 1f) Gone = true;
                return;
            }
            if (grown) return;
            float g = MathX.Clamp01((float)(now - born) / GrowTime), u = g - 1f;
            Size = 1f + 2.70158f * u * u * u + 1.70158f * u * u;
            if (g >= 1f) { Size = 1f; grown = true; }
        }

        void Twinkle(double now)
        {
            for (int i = 0; i < light.Length; i++) light[i] = 0.5f + 0.5f * (float)Math.Sin(now * rate[i] + phase[i]);
        }

        /// How strongly bulb i's dimmed picture covers it just now (0: fully lit).
        public float DimOf(int i) { return Dim * (1f - light[i]); }

        /// How strongly bulb i glows just now.
        public float GlowOf(int i) { return light[i]; }

        /// Where the picture goes on the screen just now: popping out of its spot on the window, or shrinking
        /// toward its middle as it falls.
        public void Frame(out float x0, out float y0, out float x1, out float y1)
        {
            float l = Left, t = Top + drop, r = Left + Pic.W, b = Top + Pic.H + drop;
            float ax = Falling ? (l + r) * 0.5f : Left + Pic.AnchorX, ay = Falling ? (t + b) * 0.5f : Top + Pic.AnchorY;
            x0 = ax + (l - ax) * Size;
            x1 = ax + (r - ax) * Size;
            y0 = ay + (t - ay) * Size;
            y1 = ay + (b - ay) * Size;
        }
    }

    /// The picture of the lights for one spot on a window at one scaling, painted once in code from the shapes
    /// of its drawing (LightsArt) and shared by every window's lights there: the drawing itself; below it, each
    /// bulb on its own, a little darker (laid over the bulb as it dims); and below those, each bulb's glow, a
    /// soft oval round it in its colour.
    internal sealed class LightsPicture
    {
        const int Margin = 2;                 // clear pixels round the drawing
        const float Darker = 0.5f;            // a bulb's dimmed picture: its colours this much darker
        const float GlowReach = 4.5f;         // how far a bulb's glow reaches past its glass (pixels at 100%)...
        const float GlowAlpha = 0.6f;         // ...and how strong it is in the glass's middle

        public readonly LightsArt Art;        // the drawing
        public readonly float Scale;
        public readonly int W, H;             // the drawing's size in the picture
        public readonly float AnchorX, AnchorY;   // where its spot on the window goes in it (the window's corner, or its top edge)
        public readonly int AtlasW, AtlasH;
        public readonly uint[] Pixels;        // premultiplied BGRA, AtlasW x AtlasH
        public readonly RECT[] Bulbs;         // where each bulb is in the drawing (its dimmed picture: the same spot, (bulb + 1) * H further down)
        public readonly float[] GlowCX, GlowCY;   // each bulb's glow: its middle in the drawing...
        public readonly int[] GlowX;          // ...and where its picture is in the atlas (along the bottom)
        public readonly int GlowY, GlowSize;
        public readonly float[] Hold;         // how high above its window's top edge the lights' snow reaches, column by column...
        public readonly int HoldFrom;         // ...from this column of the picture on
        readonly float k;                     // picture pixels per pixel of the drawing

        static readonly Dictionary<float, LightsPicture>[] made =
            { new Dictionary<float, LightsPicture>(), new Dictionary<float, LightsPicture>(), new Dictionary<float, LightsPicture>() };

        /// The picture for this spot on a window (WindowLights.TopLeft, TopRight or Between) at this scaling.
        public static LightsPicture For(int spot, float scale)
        {
            LightsPicture p;
            if (!made[spot].TryGetValue(scale, out p)) { p = new LightsPicture(spot, scale); made[spot][scale] = p; }
            return p;
        }

        LightsPicture(int spot, float scale)
        {
            Art = WindowLights.Art[spot];
            Scale = scale;
            float wide = Art.Right - Art.Left, high = Art.Bottom - Art.Top;
            k = WindowLights.SizeFor(scale);
            W = (int)Math.Ceiling(wide * k) + 2 * Margin;
            H = (int)Math.Ceiling(high * k) + 2 * Margin;
            AnchorX = Margin + (WindowLights.AnchorX[spot] - Art.Left) * k;
            AnchorY = Margin + (WindowLights.AnchorY[spot] - Art.Top) * k;
            int n = Art.BulbCount;

            // the drawing, and each bulb on its own, darker, stacked one below the other
            uint[] frames = Paint(n);
            Hold = SnowLine(out HoldFrom);

            // each bulb's glow: an oval along the bulb, a little bigger than its glass
            Bulbs = new RECT[n];
            GlowCX = new float[n];
            GlowCY = new float[n];
            var angle = new float[n];
            var reachU = new float[n];
            var reachV = new float[n];
            float most = 0f;
            for (int i = 0; i < n; i++)
            {
                float cx, cy, along, across;
                Measure(frames, (i + 1) * H, out Bulbs[i], out cx, out cy, out angle[i], out along, out across);
                GlowCX[i] = cx;
                GlowCY[i] = cy;
                reachU[i] = along + GlowReach * scale;
                reachV[i] = across + GlowReach * scale;
                most = Math.Max(most, reachU[i]);
            }
            GlowSize = 2 * (int)Math.Ceiling(most) + 2;
            AtlasW = Math.Max(W, n * (GlowSize + 1));
            AtlasH = (n + 1) * H + GlowSize;
            GlowY = (n + 1) * H;
            GlowX = new int[n];
            Pixels = new uint[AtlasW * AtlasH];
            for (int y = 0; y < (n + 1) * H; y++) Array.Copy(frames, y * W, Pixels, y * AtlasW, W);
            for (int i = 0; i < n; i++)
            {
                GlowX[i] = i * (GlowSize + 1);
                uint c = Art.Glows[i];
                float cr = ((c >> 16) & 255) / 255f, cg = ((c >> 8) & 255) / 255f, cb = (c & 255) / 255f;
                float cos = (float)Math.Cos(angle[i]), sin = (float)Math.Sin(angle[i]), half = GlowSize * 0.5f;
                for (int y = 0; y < GlowSize; y++)
                    for (int x = 0; x < GlowSize; x++)
                    {
                        float dx = x + 0.5f - half, dy = y + 0.5f - half;
                        float u = (dx * cos + dy * sin) / reachU[i], v = (dy * cos - dx * sin) / reachV[i];
                        float d = (float)Math.Sqrt(u * u + v * v);
                        if (d >= 1f) continue;
                        float a = GlowAlpha * (1f - d) * (1f - d);
                        Pixels[(GlowY + y) * AtlasW + GlowX[i] + x] = MathX.Pack(cr * a, cg * a, cb * a, a);
                    }
            }
        }

        /// One of the drawing's shapes, placed in the picture (dy rows further down).
        GraphicsPath ArtShape(int s, float dy)
        {
            var path = new GraphicsPath(FillMode.Alternate);
            foreach (short[] loop in Art.Shapes[s])
            {
                var p = new PointF[loop.Length / 2];
                for (int i = 0; i < p.Length; i++)
                    p[i] = new PointF(Margin + (loop[2 * i] - Art.Left) * k, dy + Margin + (loop[2 * i + 1] - Art.Top) * k);
                path.AddPolygon(p);
            }
            return path;
        }

        /// The drawing (all its shapes), and below it each bulb's shapes on their own, darker.
        uint[] Paint(int n)
        {
            using (var bmp = new Bitmap(W, (n + 1) * H, PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);
                    for (int s = 0; s < Art.Shapes.Length; s++)
                    {
                        if (Art.Shapes[s].Length == 0) continue;
                        uint c = Art.Colours[s];
                        using (GraphicsPath p = ArtShape(s, 0f))
                        using (var b = new SolidBrush(Color.FromArgb((int)c))) g.FillPath(b, p);
                        int bulb = Art.Bulbs[s];
                        if (bulb < 0) continue;
                        var dark = Color.FromArgb((int)(((c >> 16) & 255) * Darker), (int)(((c >> 8) & 255) * Darker), (int)((c & 255) * Darker));
                        using (GraphicsPath p = ArtShape(s, (bulb + 1) * H))
                        using (var b = new SolidBrush(dark)) g.FillPath(b, p);
                    }
                }
                var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, bmp.PixelFormat);
                var raw = new int[bmp.Width * bmp.Height];
                Marshal.Copy(data.Scan0, raw, 0, raw.Length);
                bmp.UnlockBits(data);
                var px = new uint[raw.Length];
                for (int i = 0; i < raw.Length; i++) px[i] = (uint)raw[i];
                return px;
            }
        }

        /// How high above the window's top edge the lights' snow reaches, column by column of the picture (from:
        /// the first column it reaches up in), as far as it goes (where there's none, the window's snow may come
        /// as high as it likes): the window's snow hides behind it.
        float[] SnowLine(out int from)
        {
            var cover = new float[W * H];
            using (var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);
                    for (int s = 0; s < Art.Shapes.Length; s++)
                        if (Art.Roles[s] == LightsArt.Snow && Art.Shapes[s].Length > 0)
                            using (GraphicsPath p = ArtShape(s, 0f)) g.FillPath(Brushes.White, p);
                }
                var data = bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, bmp.PixelFormat);
                var raw = new int[W * H];
                Marshal.Copy(data.Scan0, raw, 0, raw.Length);
                bmp.UnlockBits(data);
                for (int i = 0; i < raw.Length; i++) cover[i] = ((uint)raw[i] >> 24) / 255f;
            }
            int line = (int)Math.Round(AnchorY);
            var hold = new float[W];
            for (int x = 0; x < W; x++)
            {
                int top = -1;
                for (int y = 0; y < line; y++) if (cover[y * W + x] >= 0.5f) { top = y; break; }
                hold[x] = top < 0 ? float.MaxValue : Math.Max(0.5f, line - top);
            }
            int a = 0, b = W;
            while (a < b && hold[a] == float.MaxValue) a++;
            while (b > a && hold[b - 1] == float.MaxValue) b--;
            from = a;
            var o = new float[b - a];
            Array.Copy(hold, a, o, 0, b - a);
            return o;
        }

        /// A bulb's shape, from its dimmed picture (`top`: the row it starts at): the box round it, its middle
        /// (in the drawing), which way it points (radians) and how far it reaches along and across that way.
        void Measure(uint[] frames, int top, out RECT box, out float cx, out float cy, out float angle, out float along, out float across)
        {
            double sum = 0, sx = 0, sy = 0, sxx = 0, sxy = 0, syy = 0;
            int x0 = W, y0 = H, x1 = -1, y1 = -1;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float a = (frames[(top + y) * W + x] >> 24) / 255f;
                    if (a <= 0f) continue;
                    x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                    double px = x + 0.5, py = y + 0.5;
                    sum += a; sx += a * px; sy += a * py; sxx += a * px * px; sxy += a * px * py; syy += a * py * py;
                }
            if (sum <= 0) { box = new RECT(0, 0, 1, 1); cx = cy = angle = along = across = 0f; return; }
            box = new RECT(Math.Max(0, x0 - 1), Math.Max(0, y0 - 1), Math.Min(W, x1 + 2), Math.Min(H, y1 + 2));
            double mx = sx / sum, my = sy / sum;
            double vxx = sxx / sum - mx * mx, vxy = sxy / sum - mx * my, vyy = syy / sum - my * my;
            double mid = (vxx + vyy) * 0.5, spread = Math.Sqrt((vxx - vyy) * (vxx - vyy) * 0.25 + vxy * vxy);
            cx = (float)mx;
            cy = (float)my;
            angle = (float)(0.5 * Math.Atan2(2.0 * vxy, vxx - vyy));
            along = (float)(2.0 * Math.Sqrt(Math.Max(0.0, mid + spread)));       // (an even oval's variance along an axis: a quarter of its half-length squared)
            across = (float)(2.0 * Math.Sqrt(Math.Max(0.0, mid - spread)));
        }
    }

    /// The Christmas lights' part of the world.
    internal sealed partial class World
    {
        public readonly List<WindowLights> Lights = new List<WindowLights>();    // every window's lights (and falling ones), to draw
        readonly Dictionary<Surface, WindowLights>[] placed =                     // the ones on windows, for each spot (top-left, top-right, in between) by their ledge
            { new Dictionary<Surface, WindowLights>(), new Dictionary<Surface, WindowLights>(), new Dictionary<Surface, WindowLights>() };
        readonly List<WindowLights> fallingLights = new List<WindowLights>();
        readonly List<Surface> lightScratch = new List<Surface>();

        /// Puts lights up on the windows that have a snowy ledge, now and then, one string at a time (see Hang),
        /// and drops the ones whose window has lost its ledge or room for them (or all of them, when the lights
        /// are switched off). Called once the ledges are in place.
        void ReconcileLights()
        {
            if (Settings.Lights)
                foreach (Occluder o in Occluders)
                {
                    Surface s;
                    if (!windowSurfaces.TryGetValue(o.Hwnd, out s) || s.Dead) continue;
                    for (int spot = 0; spot < placed.Length; spot++)
                    {
                        WindowLights c;
                        if (placed[spot].TryGetValue(s, out c) && WindowLights.Fits(s, o.Rect, spot)) c.SeenFrame = Frame;
                    }
                    Hang(s, o.Rect);
                }
            else
                foreach (Surface s in windowSurfaces.Values) s.LightsRoll = -1;    // (switched on again, they start over: the first chance comes LightsEvery seconds later)
            Lights.Clear();
            foreach (Dictionary<Surface, WindowLights> on in placed)
            {
                lightScratch.Clear();
                foreach (var kv in on) if (kv.Value.SeenFrame != Frame) lightScratch.Add(kv.Key);
                foreach (Surface s in lightScratch)
                {
                    WindowLights c = on[s];
                    on.Remove(s);
                    c.Fall(Time);
                    fallingLights.Add(c);
                }
                foreach (WindowLights c in on.Values)
                {
                    c.Place();
                    Lights.Add(c);
                }
            }
            for (int i = fallingLights.Count - 1; i >= 0; i--)
                if (fallingLights[i].Gone) fallingLights.RemoveAt(i);
                else Lights.Add(fallingLights[i]);
        }

        /// Every LightsEvery seconds window ledge s (its window's rectangle: r) gets its chance (LightsChance) to
        /// have one more string of lights put up: in a spot it has none in yet and room for (its top-left corner,
        /// its top-right one, or in between), picked at random. It pops in there.
        void Hang(Surface s, RECT r)
        {
            if (s.LightsRoll < 0) { s.LightsRoll = Time + LightsEvery; return; }
            if (Time < s.LightsRoll) return;
            s.LightsRoll = Time + LightsEvery;
            if (R01() >= LightsChance) return;
            int free = 0;
            for (int spot = 0; spot < placed.Length; spot++) if (!placed[spot].ContainsKey(s) && WindowLights.Fits(s, r, spot)) free++;
            if (free == 0) return;
            int pick = rnd.Next(free);
            for (int spot = 0; spot < placed.Length; spot++)
            {
                if (placed[spot].ContainsKey(s) || !WindowLights.Fits(s, r, spot) || pick-- > 0) continue;
                var c = new WindowLights(s, spot, rnd, Time);
                c.SeenFrame = Frame;
                placed[spot][s] = c;
                return;
            }
        }

        /// One frame of the lights: they twinkle, pop in, or fall.
        void UpdateLights(float dt)
        {
            foreach (WindowLights c in Lights) c.Animate(Time, dt);
        }

        bool LightsBusy()
        {
            foreach (WindowLights c in Lights) if (c.Busy) return true;
            return false;
        }

        /// Keeps the stretch of window ledge s where a pine tree's trunk may stand (from, to: screen x) clear of
        /// the Christmas lights on its corners, if it has any (halfTree: half the tree's width).
        void ClearOfLights(Surface s, float halfTree, ref float from, ref float to)
        {
            WindowLights c;
            if (placed[WindowLights.TopLeft].TryGetValue(s, out c)) from = Math.Max(from, c.Right + halfTree);
            if (placed[WindowLights.TopRight].TryGetValue(s, out c)) to = Math.Min(to, c.Left - halfTree);
        }

        /// Whether a pine tree reaching from screen x0 to x1 on window ledge s would stand in the Christmas
        /// lights in between its corners.
        bool InLights(Surface s, float x0, float x1)
        {
            WindowLights c;
            return placed[WindowLights.Between].TryGetValue(s, out c) && x1 > c.Left && x0 < c.Right;
        }

        void ForgetLights()
        {
            foreach (Dictionary<Surface, WindowLights> on in placed) on.Clear();
            fallingLights.Clear();
            Lights.Clear();
        }
    }
}
