using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Mundaiis
{
    /// Christmas lights on one of a window's top corners: a string of cartoon bulbs wound round a cap of snow
    /// that drapes over the corner (the drawings in assets\textures-references, christmas-lights.png for the
    /// top-left corner and christmas-lights-2.png for the top-right one, traced into shapes in LightsArt). Each
    /// bulb twinkles slowly, in its own time: it dims a little and brightens again, glowing softly as it does.
    /// The lights pop out of the corner when a window gets them, ride along with it, and fall off, shrinking
    /// away, when it loses its snowy ledge (closed, minimised or maximised). The window's own snow stays down
    /// behind the lights' snow, and drifts up against its end.
    internal sealed class CornerLights
    {
        public const float Wide = 76f;                        // how big the lights are: the top-left drawing this wide, in pixels at 100% scaling (the top-right one to the same scale)
        public static readonly LightsArt[] Art = { LightsArt.TopLeft, LightsArt.TopRight };   // the drawing for each top corner: left, right...
        public static readonly float[] CornerX = { 255f, 572f }, CornerY = { 195f, 264f };   // ...and where the window's corner goes in it (in its pixels)
        const float Dim = 0.5f;                               // how far a bulb dims as it twinkles (0: never, 1: right down to its dimmed picture)
        const float GrowTime = 0.45f, FallTime = 1f;

        public readonly Surface Host;                         // the window's ledge
        public readonly int Side;                             // which of its top corners: 0 left, 1 right
        public readonly LightsPicture Pic;
        public int Left, Top;                                 // where the picture sits on the screen
        public int Z;                                         // its place in the z-order: its window's
        public float Size;                                    // drawn at this size: it pops in, and shrinks away as it falls
        public bool Falling, Gone;
        public int SeenFrame;
        readonly float[] light;                               // how brightly each bulb shines just now (0 at its dimmest, 1 lit)
        readonly double[] rate, phase;                        // ...its own slow twinkle
        bool grown;
        double born, fellAt;
        float drop, dropSpeed;

        public CornerLights(Surface host, int side, Random rnd, double now)
        {
            Host = host;
            Side = side;
            Pic = LightsPicture.For(side, host.Scale);
            born = now;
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
            host.HoldDown(side == 1, Pic.Hold);
        }

        /// How big the drawings are drawn on a screen at this scaling: picture pixels per pixel of a drawing.
        public static float SizeFor(float scale) { return Wide * scale / (Art[0].Right - Art[0].Left); }

        /// Whether a window (its ledge s, its rectangle r) has room for lights on its top-left corner (side 0):
        /// it's wide enough and tall enough for them; or on its top-right one (side 1) too: wide enough for both.
        public static bool Fits(Surface s, RECT r, int side)
        {
            float k = SizeFor(s.Scale), sc = s.Scale;
            float left = (Art[0].Right - CornerX[0]) * k, right = (CornerX[1] - Art[1].Left) * k;   // how far each reaches along the top edge...
            float deep = (Art[side].Bottom - CornerY[side]) * k;                                    // ...and down the side
            return r.Height >= deep + 20f * sc && r.Width >= (side == 0 ? left + 30f * sc : left + right + 20f * sc);
        }

        /// Keeps it on its window's corner (a window moves), and at that one's place in the z-order.
        public void Place()
        {
            Z = Host.Z;
            Left = (int)Math.Round((Side == 0 ? Host.Left : Host.Right) - Pic.CornerX);
            Top = (int)Math.Round(Host.Top - Pic.CornerY);
        }

        /// Its right edge on the screen (pine trees sprout clear of it).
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
            Host.HoldDown(Side == 1, null);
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

        /// Where the picture goes on the screen just now: popping out of the window's corner, or shrinking
        /// toward its middle as it falls.
        public void Frame(out float x0, out float y0, out float x1, out float y1)
        {
            float l = Left, t = Top + drop, r = Left + Pic.W, b = Top + Pic.H + drop;
            float ax = Falling ? (l + r) * 0.5f : Left + Pic.CornerX, ay = Falling ? (t + b) * 0.5f : Top + Pic.CornerY;
            x0 = ax + (l - ax) * Size;
            x1 = ax + (r - ax) * Size;
            y0 = ay + (t - ay) * Size;
            y1 = ay + (b - ay) * Size;
        }
    }

    /// The picture of the lights for one top corner at one scaling, painted once in code from the shapes of
    /// its drawing (LightsArt) and shared by every window's lights there: the drawing itself; below it, each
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
        public readonly float CornerX, CornerY;   // where the window's corner goes in it
        public readonly int AtlasW, AtlasH;
        public readonly uint[] Pixels;        // premultiplied BGRA, AtlasW x AtlasH
        public readonly RECT[] Bulbs;         // where each bulb is in the drawing (its dimmed picture: the same spot, (bulb + 1) * H further down)
        public readonly float[] GlowCX, GlowCY;   // each bulb's glow: its middle in the drawing...
        public readonly int[] GlowX;          // ...and where its picture is in the atlas (along the bottom)
        public readonly int GlowY, GlowSize;
        public readonly float[] Hold;         // how high above its window's top edge the lights' snow reaches, column by column from the window's corner along the edge
        readonly float k;                     // picture pixels per pixel of the drawing

        static readonly Dictionary<float, LightsPicture>[] made = { new Dictionary<float, LightsPicture>(), new Dictionary<float, LightsPicture>() };

        /// The picture for top corner `side` (0 left, 1 right) at this scaling.
        public static LightsPicture For(int side, float scale)
        {
            LightsPicture p;
            if (!made[side].TryGetValue(scale, out p)) { p = new LightsPicture(side, scale); made[side][scale] = p; }
            return p;
        }

        LightsPicture(int side, float scale)
        {
            Art = CornerLights.Art[side];
            Scale = scale;
            float wide = Art.Right - Art.Left, high = Art.Bottom - Art.Top;
            k = CornerLights.SizeFor(scale);
            W = (int)Math.Ceiling(wide * k) + 2 * Margin;
            H = (int)Math.Ceiling(high * k) + 2 * Margin;
            CornerX = Margin + (CornerLights.CornerX[side] - Art.Left) * k;
            CornerY = Margin + (CornerLights.CornerY[side] - Art.Top) * k;
            int n = Art.BulbCount;

            // the drawing, and each bulb on its own, darker, stacked one below the other
            uint[] frames = Paint(n);
            Hold = SnowLine(side == 1);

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

        /// How high above the window's top edge the lights' snow reaches, column by column from the window's
        /// corner along the edge (rightward from its left edge; leftward from its right one, for a top-right
        /// corner), as far along the edge as it goes (where there's none, the window's snow may come as high as
        /// it likes): the window's snow hides behind it.
        float[] SnowLine(bool right)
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
            int corner = (int)Math.Round(CornerX), line = (int)Math.Round(CornerY);
            var hold = new List<float>();
            for (int x = right ? Math.Min(W, corner) - 1 : Math.Max(0, corner); right ? x >= 0 : x < W; x += right ? -1 : 1)
            {
                int top = -1;
                for (int y = 0; y < line; y++) if (cover[y * W + x] >= 0.5f) { top = y; break; }
                hold.Add(top < 0 ? float.MaxValue : Math.Max(0.5f, line - top));
            }
            int length = hold.Count;
            while (length > 0 && hold[length - 1] == float.MaxValue) length--;
            return hold.GetRange(0, length).ToArray();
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
        public readonly List<CornerLights> Lights = new List<CornerLights>();    // every window's lights (and falling ones), to draw
        readonly Dictionary<Surface, CornerLights>[] corners =                     // the ones on windows' top-left and top-right corners, by their ledge
            { new Dictionary<Surface, CornerLights>(), new Dictionary<Surface, CornerLights>() };
        readonly List<CornerLights> fallingLights = new List<CornerLights>();
        readonly List<Surface> lightScratch = new List<Surface>();

        /// Puts lights on the top corners of each window that has a snowy ledge and room for them (on its
        /// top-left corner; on its top-right one too if it's wide enough for both), and drops the ones whose
        /// window has lost either (or all of them, when the lights are switched off). Called once the ledges
        /// are in place.
        void ReconcileLights()
        {
            if (Settings.Lights)
                foreach (Occluder o in Occluders)
                {
                    Surface s;
                    if (!windowSurfaces.TryGetValue(o.Hwnd, out s) || s.Dead) continue;
                    for (int side = 0; side < 2; side++)
                    {
                        if (!CornerLights.Fits(s, o.Rect, side)) continue;
                        CornerLights c;
                        if (!corners[side].TryGetValue(s, out c)) { c = new CornerLights(s, side, rnd, Time); corners[side][s] = c; }
                        c.SeenFrame = Frame;
                    }
                }
            Lights.Clear();
            foreach (Dictionary<Surface, CornerLights> on in corners)
            {
                lightScratch.Clear();
                foreach (var kv in on) if (kv.Value.SeenFrame != Frame) lightScratch.Add(kv.Key);
                foreach (Surface s in lightScratch)
                {
                    CornerLights c = on[s];
                    on.Remove(s);
                    c.Fall(Time);
                    fallingLights.Add(c);
                }
                foreach (CornerLights c in on.Values)
                {
                    c.Place();
                    Lights.Add(c);
                }
            }
            for (int i = fallingLights.Count - 1; i >= 0; i--)
                if (fallingLights[i].Gone) fallingLights.RemoveAt(i);
                else Lights.Add(fallingLights[i]);
        }

        /// One frame of the lights: they twinkle, pop in, or fall.
        void UpdateLights(float dt)
        {
            foreach (CornerLights c in Lights) c.Animate(Time, dt);
        }

        bool LightsBusy()
        {
            foreach (CornerLights c in Lights) if (c.Busy) return true;
            return false;
        }

        /// Keeps the stretch of window ledge s where a pine tree's trunk may stand (from, to: screen x) clear of
        /// the Christmas lights on its corners, if it has any (halfTree: half the tree's width).
        void ClearOfLights(Surface s, float halfTree, ref float from, ref float to)
        {
            CornerLights c;
            if (corners[0].TryGetValue(s, out c)) from = Math.Max(from, c.Right + halfTree);
            if (corners[1].TryGetValue(s, out c)) to = Math.Min(to, c.Left - halfTree);
        }

        void ForgetLights()
        {
            foreach (Dictionary<Surface, CornerLights> on in corners) on.Clear();
            fallingLights.Clear();
            Lights.Clear();
        }
    }
}
