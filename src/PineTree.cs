using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Mundaiis
{
    /// A pine tree standing on the main screen's floor near its right corner. Like the snow along the
    /// bottom, it is in front of the windows and rides up and down with a taskbar that hides itself.
    /// Its picture is painted once, in code, at the screen's scaling: the cartoon tree (shapes traced from
    /// a drawing, in PineArt) or the classic one (shaded needles). Snow piles up along its branches (only
    /// where falling snow can get to it), and snow sliding off a branch's tip drops onto the branches below.
    /// A quick swipe of the mouse pointer through it sets it swaying and shakes its snow off.
    internal sealed class PineTree
    {
        public const float Tall = 69.5f;         // how tall its picture is, in pixels at 100% scaling: the tree itself (its tip is a
                                                 // little below the top) stands 1.25 times as tall as the snow shoveler (54.5 px, head to toe)
                                                 // (the cartoon tree's star stands on top of that)
        const float BranchSnow = 0.075f;         // how deep the snow on a branch can get, as a share of that
        const float Detail = Tall / 240f;        // the needles and bark were drawn for a 240 px tree: this keeps them as fine in pixels
        const float FromRight = 110f;            // how far its widest branches keep from the screen's right edge (same units)
        public const int Layers = 3;             // the classic tree's layers of branches

        // The classic tree's shape, in units of its height: y is 0 at the top of the picture and 1 on the
        // ground, x is measured from the trunk. Layer 0 is the top one.
        static float Apex(int i) { return 0.02f + 0.23f * i; }               // where a layer meets the trunk
        static float TipY(int i) { return Apex(i) + 0.35f + 0.006f * i; }    // how low its tips hang
        static float Half(int i) { return 0.13f + 0.0875f * i; }             // how far out they reach
        const float Lift = 0.065f;                                           // its underside rises this much toward the trunk
        const float ToothWidth = 0.06f, ToothDepth = 0.03f;                  // the clumps of needles along the underside
        const float TrunkTop = 0.5f, TrunkHalfTop = 0.026f, TrunkHalfBase = 0.036f;

        public readonly Display D;
        public readonly Surface Host;            // the window ledge it stands on (null: the screen's floor)
        public float BaseX;                      // ...and where its trunk stands on it (screen x)
        public readonly bool Cartoon;
        public readonly float Scale;
        public readonly int W, H;                // the picture's size
        public readonly uint[] Pixels;           // premultiplied BGRA, W x H
        public readonly Surface[] Tiers;         // the snow along its branches (the classic tree: one per layer, the top one first)
        public int Left, Top;                    // where the picture sits on the screen
        public bool Shown;
        public int Z;                            // its place in the z-order: the floor's, in front of the windows
        public float Sway;                       // how far its top leans just now (pixels; + is to the right)
        public double LastShake = -10;
        public float Size = 1f;                  // drawn at this size: a window's tree grows in, and shrinks away as it falls
        public bool Falling, Gone;
        const float GrowTime = 0.45f, FallTime = 1f;
        bool grown;
        double born, fellAt;
        float drop, dropSpeed;                   // how far it has fallen, and how fast it is falling (pixels, pixels a second)...
        float drift, driftSpeed;                 // ...and sideways (flung off a shaken window)
        public int Turns;                        // its window shaken hard: how often it has turned round just now...
        public double LastJolt = -10;            // ...when it last moved fast...
        public float JoltVX, JoltVY;             // ...and which way (pixels a second)
        readonly float unit;                     // pixels per unit of height
        readonly float axis;                     // the trunk's x in the picture
        readonly float ground;                   // the picture row it stands on
        readonly float reach;                    // how far its widest branches reach from the trunk, in units of its height
        readonly float[] layerMid;               // the middle height of the snow on each ledge, in the picture
        readonly float k;                        // the cartoon tree: picture pixels per drawing pixel...
        float[] silhouette, trunk;               // ...and how much of each picture pixel the whole tree, and its trunk, cover
        double swayStart = -10;
        float swayAmp, swayDir;

        // the pictures already painted, one for each style and scaling, shared by all the trees
        sealed class Painted { public uint[] Pixels; public float[] Silhouette, Trunk; }
        static readonly Dictionary<float, Painted> painted = new Dictionary<float, Painted>();

        /// The tree on the screen's floor.
        public PineTree(Display d, Random rnd, bool cartoon) : this(d, rnd, cartoon, null, 0f, 0.0) { }

        /// A tree standing on a window's ledge (host), its trunk at screen x baseX: it grows in from now.
        public PineTree(Display d, Random rnd, bool cartoon, Surface host, float baseX, double now)
        {
            D = d;
            Host = host;
            BaseX = baseX;
            Cartoon = cartoon;
            Scale = host != null ? host.Scale : d.Scale;
            grown = host == null;
            born = now;
            if (host != null) Size = 0f;
            unit = Tall * Scale;
            if (cartoon)
            {
                // the tree itself, to the tip of its needles, is as tall as the classic one; the star stands on top
                k = 0.98f * unit / (PineArt.Ground - PineArt.TreeTop);
                reach = PineArt.Reach * k / unit;
                W = 2 * (int)Math.Ceiling(PineArt.Reach * k) + 4;
                ground = 2f + (PineArt.Ground - PineArt.Top) * k;
            }
            else
            {
                reach = Half(Layers - 1);
                W = (int)Math.Ceiling(2f * Half(Layers - 1) * unit) + 6;
                ground = unit;
            }
            H = (int)Math.Ceiling(ground) + 1;
            axis = W * 0.5f;
            Painted p;
            float key = (cartoon ? 1000f : 0f) + Scale;
            if (painted.TryGetValue(key, out p))
            {
                Pixels = p.Pixels;
                silhouette = p.Silhouette;
                trunk = p.Trunk;
            }
            else
            {
                Pixels = new uint[W * H];
                if (cartoon) PaintCartoon(); else Paint();
                p = new Painted();
                p.Pixels = Pixels;
                p.Silhouette = silhouette;
                p.Trunk = trunk;
                painted[key] = p;
            }
            Spot(out Left, out Top);
            Z = host != null ? host.Z : d.Floor.Z;
            if (cartoon) Tiers = CartoonLedges(rnd, out layerMid);
            else
            {
                Tiers = new Surface[Layers];
                layerMid = new float[Layers];
                for (int i = 0; i < Layers; i++)
                {
                    Tiers[i] = Ledge(i, rnd.Next());
                    layerMid[i] = (Apex(i) + TipY(i)) * 0.5f * unit;
                }
            }
        }

        /// Where the picture belongs: standing on its window's ledge, or on the floor (the top of the
        /// taskbar, or the screen's bottom edge) near the right corner.
        void Spot(out int left, out int top)
        {
            if (Host != null)
            {
                top = Host.Top - (int)Math.Ceiling(ground);
                left = (int)Math.Round(BaseX - axis);
                return;
            }
            top = D.Floor.Top - (int)Math.Ceiling(ground);
            left = (int)Math.Round(D.Bounds.Right - (reach * Tall + FromRight) * Scale - axis);
        }

        /// Keeps it standing on its window or the floor (which moves when the taskbar pops up or hides
        /// itself), and at that one's place in the z-order. Its snow comes along.
        public void Place()
        {
            Z = Host != null ? Host.Z : D.Floor.Z;
            foreach (Surface s in Tiers) s.Z = Z;
            int left, top;
            Spot(out left, out top);
            int dx = left - Left, dy = top - Top;
            if (dx == 0 && dy == 0) return;
            Left = left;
            Top = top;
            foreach (Surface s in Tiers) { s.Left += dx; s.Right += dx; s.Top += dy; }
        }

        /// The ledge along a layer's upper side, from tip to tip. Where the layer above hangs over it,
        /// falling snow can't get to it, and only as much fits as there is room for under that layer.
        Surface Ledge(int i, int seed)
        {
            int left = Left + (int)Math.Floor(axis - Half(i) * unit);
            int right = Left + (int)Math.Ceiling(axis + Half(i) * unit);
            int top = Top + (int)Math.Floor(Apex(i) * unit);
            int w = right - left;
            var profile = new int[w];
            var room = new float[w];
            for (int c = 0; c < w; c++)
            {
                float x = (left + c + 0.5f - Left - axis) / unit;
                float edge = TopEdge(i, x);
                profile[c] = Math.Max(0, (int)Math.Round(Top + edge * unit - top));
                room[c] = i > 0 && Math.Abs(x) < Half(i - 1) ? Math.Max(0f, (edge - Underside(i - 1, x)) * unit - 1.5f) : float.MaxValue;
            }
            var s = new Surface(IntPtr.Zero, SurfaceKind.Branch, left, top, right, Scale, seed, profile, BranchSnow * unit);
            for (int c = 0; c < w; c++) if (s.Cap[c] > room[c]) s.Cap[c] = room[c];
            s.Z = Z;
            return s;
        }

        /// The cartoon tree's ledges, read off its silhouette: in each column of the picture the snow settles
        /// on the top of the outline. A new ledge starts wherever a branch's tip (or the star) juts out over
        /// what lies below it, with a gap under the tip, so snow sliding off the tip drops onto the next one.
        Surface[] CartoonLedges(Random rnd, out float[] mids)
        {
            var edge = new int[W];
            for (int c = 0; c < W; c++)
            {
                edge[c] = -1;
                for (int r = 0; r < H; r++) if (silhouette[r * W + c] >= 0.5f) { edge[c] = r; break; }
            }
            var ledges = new List<Surface>();
            var midList = new List<float>();
            int from = -1;
            for (int c = 0; c <= W; c++)
            {
                bool open = c < W && edge[c] >= 0;
                if (from >= 0 && (!open || JutsOut(c - 1, c, edge)))
                {
                    if (c - from >= 3)
                    {
                        int highest = H, lowest = 0;
                        for (int j = from; j < c; j++) highest = Math.Min(highest, edge[j]);
                        var profile = new int[c - from];
                        for (int j = from; j < c; j++) { profile[j - from] = edge[j] - highest; lowest = Math.Max(lowest, profile[j - from]); }
                        var s = new Surface(IntPtr.Zero, SurfaceKind.Branch, Left + from, Top + highest, Left + c, Scale, rnd.Next(), profile, BranchSnow * unit);
                        s.Z = Z;
                        ledges.Add(s);
                        midList.Add(highest + lowest * 0.5f);
                    }
                    from = -1;
                }
                if (open && from < 0) from = c;
            }
            mids = midList.ToArray();
            return ledges.ToArray();
        }

        /// Whether, between neighbouring columns a and b, the higher one's outline is a tip over a gap
        /// (rather than the slope of a branch, which is solid underneath).
        bool JutsOut(int a, int b, int[] edge)
        {
            int high = edge[a] <= edge[b] ? a : b;
            int from = Math.Min(edge[a], edge[b]), to = Math.Max(edge[a], edge[b]);
            for (int r = from; r <= to; r++) if (silhouette[r * W + high] < 0.5f) return true;
            return false;
        }

        static float TopEdge(int i, float x)
        {
            float t = Math.Min(1f, Math.Abs(x) / Half(i));
            return Apex(i) + (TipY(i) - Apex(i)) * (float)Math.Pow(t, 1.25);
        }

        static float Underside(int i, float x)
        {
            float t = Math.Min(1f, Math.Abs(x) / Half(i));
            float u = Math.Abs(x) / ToothWidth;
            int k = (int)u;
            float tooth = 1f - Math.Abs(2f * (u - k) - 1f);      // 0 between two clumps of needles, 1 at a clump's tip
            float depth = ToothDepth * (0.7f + 0.6f * MathX.Hash01(k * 7 + i, 4243)) * (1f - MathX.SmoothStep(0.65f, 1f, t));
            return TipY(i) - Lift * (1f - t * t) + depth * (float)Math.Pow(tooth, 0.85);
        }

        static float TrunkHalf(float y)
        {
            float t = MathX.Clamp01((y - TrunkTop) / (1f - TrunkTop));
            return MathX.Lerp(TrunkHalfTop, TrunkHalfBase, t) + 0.012f * MathX.SmoothStep(0.94f, 1f, y);   // it spreads into roots
        }

        /// Which part of the tree is at screen point (x, y): a layer of branches (0 is the top one; the
        /// cartoon tree's branches are all 0), Layers for the trunk, or -1 for none.
        public int PartAt(float x, float y)
        {
            if (Cartoon)
            {
                int px = (int)Math.Floor(x - Left), py = (int)Math.Floor(y - Top);
                if (px < 0 || py < 0 || px >= W || py >= H || silhouette[py * W + px] < 0.5f) return -1;
                return trunk[py * W + px] >= 0.5f ? Layers : 0;
            }
            float tx = (x - Left - axis) / unit, ty = (y - Top) / unit;
            for (int i = 0; i < Layers; i++)
                if (Math.Abs(tx) <= Half(i) && ty >= TopEdge(i, tx) && ty <= Underside(i, tx)) return i;
            if (ty >= TrunkTop && ty <= 1f && Math.Abs(tx) <= TrunkHalf(ty)) return Layers;
            return -1;
        }

        /// How much of ledge i's snow a swipe that hit `part` at screen height y shakes off, as a share of a
        /// full shake: all of it where it hit, less further away.
        public float ShakeShare(int i, int part, float y)
        {
            if (Cartoon) return Math.Max(0.35f, 1f - 2f * Math.Abs(y - (Top + layerMid[i])) / unit);
            int gap = Math.Abs(i - part);                 // the trunk (part == Layers) is next to the bottom layer
            return gap == 0 ? 1f : gap == 1 ? 0.6f : 0.35f;
        }

        /// Standing in full: it catches snow and can be shaken (not growing in, nor falling).
        public bool Standing { get { return grown && !Falling; } }

        /// Something about it is on the move: it grows, sways or falls.
        public bool Busy { get { return !grown || Falling || Sway != 0f; } }

        /// Its window went away, or isn't under it any more, or threw it off (at vx, vy pixels a second): it
        /// falls, shrinking away. (Its snow is the world's to drop.)
        public void Fall(double now, float vx, float vy)
        {
            if (Falling) return;
            Falling = true;
            fellAt = now;
            driftSpeed = vx;
            dropSpeed = vy;
            Sway = 0f;
            Z = -2;                              // in front of everything while it falls
            foreach (Surface s in Tiers) s.Dead = true;
        }

        /// Grows it in when it sprouts (out a little past full size and back, a cartoon pop), or lets it fall.
        public void Animate(double now, float dt)
        {
            if (Falling)
            {
                float t = (float)(now - fellAt) / FallTime;
                dropSpeed += 980f * Scale * dt;
                drop += dropSpeed * dt;
                driftSpeed *= 1f - Math.Min(1f, 1.4f * dt);
                drift += driftSpeed * dt;
                Size = 1f - MathX.SmoothStep(0f, 1f, t);
                if (t >= 1f) Gone = true;
                return;
            }
            if (grown) return;
            float g = MathX.Clamp01((float)(now - born) / GrowTime), u = g - 1f;
            Size = 1f + 2.70158f * u * u * u + 1.70158f * u * u;
            if (g >= 1f) { Size = 1f; grown = true; }
        }

        /// Where the picture goes on the screen just now: growing from its foot, or shrinking toward its
        /// middle as it falls.
        public void Frame(out float x0, out float y0, out float x1, out float y1)
        {
            float l = Left + drift, t = Top + drop, r = Left + W + drift, b = Top + H + drop;
            float ax = Falling ? (l + r) * 0.5f : Left + axis, ay = Falling ? (t + b) * 0.5f : Top + ground;
            x0 = ax + (l - ax) * Size;
            x1 = ax + (r - ax) * Size;
            y0 = ay + (t - ay) * Size;
            y1 = ay + (b - ay) * Size;
        }

        /// Whether the line from (x0, y0) to (x1, y1) comes anywhere near the picture.
        public bool Near(float x0, float y0, float x1, float y1)
        {
            return Math.Max(x0, x1) >= Left && Math.Min(x0, x1) < Left + W && Math.Max(y0, y1) >= Top && Math.Min(y0, y1) < Top + H;
        }

        /// Sets it swaying: strength from 0 to 1, dir +1 to the right or -1 to the left.
        public void Shake(double now, float strength, float dir)
        {
            swayStart = now;
            swayAmp = (0.025f + 0.045f * strength) * unit;
            swayDir = dir;
            LastShake = now;
        }

        public void UpdateSway(double now)
        {
            if (Falling) { Sway = 0f; return; }
            double t = now - swayStart;
            Sway = t < 1.8 ? swayDir * swayAmp * (float)(Math.Exp(-t / 0.4) * Math.Sin(2.0 * Math.PI * 3.2 * t)) : 0f;
            for (int i = 0; i < Tiers.Length; i++) Tiers[i].DrawDX = SwayAt(Top + layerMid[i]);
        }

        /// How far it leans at screen height y while it sways: the top the most, the roots not at all.
        public float SwayAt(float y)
        {
            if (Sway == 0f) return 0f;
            float h = MathX.Clamp01((Top + ground - y) / unit);
            return Sway * h * (float)Math.Sqrt(h);
        }

        // ------------------------------------------------------------------ the cartoon picture

        /// One of PineArt's shapes, placed in the picture.
        GraphicsPath ArtShape(int s)
        {
            var path = new GraphicsPath(FillMode.Alternate);
            foreach (short[] loop in PineArt.Shapes[s])
            {
                var p = new PointF[loop.Length / 2];
                for (int i = 0; i < p.Length; i++)
                    p[i] = new PointF(axis + (loop[2 * i] - PineArt.Axis) * k, 2f + (loop[2 * i + 1] - PineArt.Top) * k);
                path.AddPolygon(p);
            }
            return path;
        }

        void PaintCartoon()
        {
            using (var bmp = new Bitmap(W, H, PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);
                    for (int s = 0; s < PineArt.Shapes.Length; s++)
                        using (GraphicsPath p = ArtShape(s))
                        using (var b = new SolidBrush(Color.FromArgb((int)PineArt.Colours[s]))) g.FillPath(b, p);
                }
                int[] raw = Read(bmp);
                for (int i = 0; i < raw.Length; i++) Pixels[i] = (uint)raw[i];
            }
            silhouette = Coverage(PineArt.Silhouette);
            trunk = Coverage(PineArt.Trunk);
        }

        /// How much of each picture pixel the (first) shape with this role covers.
        float[] Coverage(int role)
        {
            int s = Array.IndexOf(PineArt.Roles, role);
            using (var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                using (GraphicsPath p = ArtShape(s))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(Color.Transparent);
                    g.FillPath(Brushes.White, p);
                }
                int[] raw = Read(bmp);
                var m = new float[raw.Length];
                for (int i = 0; i < raw.Length; i++) m[i] = ((uint)raw[i] >> 24) / 255f;
                return m;
            }
        }

        static int[] Read(Bitmap bmp)
        {
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, bmp.PixelFormat);
            var raw = new int[bmp.Width * bmp.Height];
            Marshal.Copy(data.Scan0, raw, 0, raw.Length);
            bmp.UnlockBits(data);
            return raw;
        }

        // ------------------------------------------------------------------ the classic picture

        void Paint()
        {
            const int SS = 4;                    // samples per pixel, each way, for smooth edges
            int sw = W * SS;
            var top = new float[Layers][];
            var bottom = new float[Layers][];
            for (int i = 0; i < Layers; i++)
            {
                top[i] = new float[sw];
                bottom[i] = new float[sw];
                for (int j = 0; j < sw; j++)
                {
                    float x = ((j + 0.5f) / SS - axis) / unit;
                    if (Math.Abs(x) <= Half(i)) { top[i][j] = TopEdge(i, x); bottom[i][j] = Underside(i, x); }
                    else { top[i][j] = 2f; bottom[i][j] = -1f; }
                }
            }
            float pix = 1f / unit, full = SS * SS;
            for (int py = 0; py < H; py++)
            {
                float y = (py + 0.5f) * pix;
                for (int px = 0; px < W; px++)
                {
                    float x = (px + 0.5f - axis) * pix;
                    float r = 0f, g = 0f, b = 0f, a = 0f, cr, cg, cb;
                    // back to front: the trunk, then the layers from the bottom one up
                    if (y >= TrunkTop - pix && Math.Abs(x) <= TrunkHalfBase + 0.02f)
                    {
                        int n = 0;
                        for (int sy = 0; sy < SS; sy++)
                        {
                            float ys = (py + (sy + 0.5f) / SS) * pix;
                            if (ys < TrunkTop || ys > 1f) continue;
                            float half = TrunkHalf(ys);
                            for (int sx = 0; sx < SS; sx++)
                                if (Math.Abs((px + (sx + 0.5f) / SS - axis) * pix) <= half) n++;
                        }
                        if (n > 0)
                        {
                            Bark(x, y, out cr, out cg, out cb);
                            Over(ref r, ref g, ref b, ref a, cr, cg, cb, n / full);
                        }
                    }
                    for (int i = Layers - 1; i >= 0; i--)
                    {
                        if (y < Apex(i) - 2f * pix || y > TipY(i) + 1.3f * ToothDepth + 2f * pix) continue;
                        int n = 0;
                        for (int sy = 0; sy < SS; sy++)
                        {
                            float ys = (py + (sy + 0.5f) / SS) * pix;
                            for (int sx = 0, j = px * SS; sx < SS; sx++, j++)
                                if (ys >= top[i][j] && ys <= bottom[i][j]) n++;
                        }
                        if (n == 0) continue;
                        Needles(i, x, y, out cr, out cg, out cb);
                        Over(ref r, ref g, ref b, ref a, cr, cg, cb, n / full);
                    }
                    Pixels[py * W + px] = MathX.Pack(r, g, b, a);
                }
            }
        }

        static void Over(ref float r, ref float g, ref float b, ref float a, float cr, float cg, float cb, float cover)
        {
            r = cr * cover + r * (1f - cover);
            g = cg * cover + g * (1f - cover);
            b = cb * cover + b * (1f - cover);
            a = cover + a * (1f - cover);
        }

        /// The needles of layer i at (x, y): lit from the upper left, darker underneath and in the shadow
        /// of the layer above, in streaks fanning out from the trunk.
        void Needles(int i, float x, float y, out float r, out float g, out float b)
        {
            float t = x / Half(i);
            float edge = TopEdge(i, x), under = Underside(i, x);
            float v = MathX.Clamp01((y - edge) / Math.Max(0.004f, under - edge));
            float shade = 0.36f + 0.24f * t + 0.30f * v * v;
            if (i > 0 && Math.Abs(x) < Half(i - 1))
            {
                float d = y - Underside(i - 1, x);
                if (d > -0.01f) shade += 0.36f * MathX.Clamp01(1f - d / 0.05f);
            }
            float ang = (float)Math.Atan2(y - Apex(i) + 0.03f, x);
            float dy = y - Apex(i);
            float along = (float)Math.Sqrt(x * x + dy * dy);
            float streak = 0.65f * Noise(ang * Detail / 0.045f, 101 + i) + 0.35f * Noise(ang * Detail / 0.017f, 211 + i);
            streak = 0.75f * streak + 0.25f * Noise(along * Detail / 0.012f + ang * 9f, 307 + i);
            shade += 0.22f * (streak - 0.5f);
            float rim = MathX.Clamp01(1f - (y - edge) * unit / (1.6f * Scale)) * MathX.Clamp01(0.55f - t);
            shade -= 0.3f * rim;                 // the upper edge catches the light
            shade = MathX.Clamp01(shade);
            // light, middle and deep greens, a little blue for the cold
            if (shade < 0.5f)
            {
                float k = shade / 0.5f;
                r = MathX.Lerp(0.37f, 0.15f, k); g = MathX.Lerp(0.64f, 0.42f, k); b = MathX.Lerp(0.46f, 0.30f, k);
            }
            else
            {
                float k = (shade - 0.5f) / 0.5f;
                r = MathX.Lerp(0.15f, 0.05f, k); g = MathX.Lerp(0.42f, 0.21f, k); b = MathX.Lerp(0.30f, 0.17f, k);
            }
        }

        /// The trunk at (x, y): bark in long strips, lit from the left, in the shade of the branches above.
        void Bark(float x, float y, out float r, out float g, out float b)
        {
            float half = TrunkHalf(Math.Max(y, TrunkTop));
            float t = MathX.Clamp01((x / half + 1f) * 0.5f);
            float s = 0.2f + 0.55f * t;
            s += 0.3f * (Noise(x * Detail / 0.0065f + 3f * Noise(y * Detail / 0.05f, 17), 23) - 0.5f);
            s += 0.5f * MathX.Clamp01(1f - (y - Underside(Layers - 1, x)) / 0.07f);
            s = MathX.Clamp01(s);
            r = MathX.Lerp(0.52f, 0.20f, s); g = MathX.Lerp(0.37f, 0.13f, s); b = MathX.Lerp(0.26f, 0.10f, s);
        }

        static float Noise(float x, int seed)
        {
            int xi = (int)Math.Floor(x);
            float f = x - xi;
            float a = MathX.Hash01(xi, seed), c = MathX.Hash01(xi + 1, seed);
            return a + (c - a) * (f * f * (3f - 2f * f));
        }
    }
}
