using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Mundaiis
{
    /// A pine tree. Now and then one sprouts where snow has piled up a bit: on a screen's floor (the top
    /// of its taskbar, or its bottom edge), where like the snow it stands in front of the windows and rides
    /// up and down with a taskbar that hides itself; or on top of a window, which it rides along with.
    /// Its picture is painted once, in code, at the screen's scaling, from the cartoon tree's shapes (traced
    /// from a drawing, in PineArt). Snow piles up along its branches (only where falling snow can get to
    /// it), and snow sliding off a branch's tip drops onto the branches below.
    /// A quick swipe of the mouse pointer through it sets it swaying and shakes its snow off. It can be picked
    /// up with the pointer (its snow falls off) and carried, leaning back as it goes; let go of, it drops onto
    /// the ledge under it, or shrinks away if that's too far down or it was thrown.
    internal sealed class PineTree
    {
        public const float Tall = 69.5f;         // how tall the tree itself is, in pixels at 100% scaling, to the tip of its needles:
                                                 // 1.25 times as tall as the snow shoveler (54.5 px, head to toe); its star stands on top
        const float BranchSnow = 0.075f;         // how deep the snow on a branch can get, as a share of that

        public Display D;
        public Surface Host;                     // the ledge it stands on: a screen's floor, or a window's top edge
        public float BaseX;                      // ...and where its trunk stands on it (screen x)
        public readonly float Scale;
        public readonly int W, H;                // the picture's size
        public readonly uint[] Pixels;           // premultiplied BGRA, W x H
        public readonly Surface[] Tiers;         // the snow along its branches
        public int Left, Top;                    // where the picture sits on the screen
        public int Z;                            // its place in the z-order: its ledge's
        public float Sway;                       // how far its top leans just now (pixels; + is to the right)
        public double LastShake = -10;
        public float Size = 1f;                  // drawn at this size: it grows in, and shrinks away as it falls
        public bool Falling, Gone;
        public bool Held, Dropping;              // carried by the mouse pointer; let go of, and dropping onto a ledge...
        public Surface Target;                   // ...this one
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
        readonly float[] layerMid;               // the middle height of the snow on each ledge, in the picture
        readonly float k;                        // picture pixels per pixel of the drawing (PineArt's)...
        float[] silhouette;                      // ...and how much of each picture pixel the tree covers
        double swayStart = -10;
        float swayAmp, swayDir;
        float lean;                              // carried: how far its top leans back (pixels)

        // the pictures already painted, one for each scaling, shared by all the trees
        sealed class Painted { public uint[] Pixels; public float[] Silhouette; }
        static readonly Dictionary<float, Painted> painted = new Dictionary<float, Painted>();

        /// A tree standing on a ledge (host: a screen's floor or a window, on screen d), its trunk at screen x
        /// baseX: it grows in from now.
        public PineTree(Display d, Random rnd, Surface host, float baseX, double now)
        {
            D = d;
            Host = host;
            BaseX = baseX;
            Scale = host.Scale;
            born = now;
            Size = 0f;
            unit = Tall * Scale;
            k = 0.98f * unit / (PineArt.Ground - PineArt.TreeTop);      // the tree, to the tip of its needles, as tall as Tall
            W = 2 * (int)Math.Ceiling(PineArt.Reach * k) + 4;
            ground = 2f + (PineArt.Ground - PineArt.Top) * k;            // its star stands above that
            H = (int)Math.Ceiling(ground) + 1;
            axis = W * 0.5f;
            Painted p;
            float key = Scale;
            if (painted.TryGetValue(key, out p))
            {
                Pixels = p.Pixels;
                silhouette = p.Silhouette;
            }
            else
            {
                Pixels = new uint[W * H];
                Paint();
                p = new Painted();
                p.Pixels = Pixels;
                p.Silhouette = silhouette;
                painted[key] = p;
            }
            Spot(out Left, out Top);
            Z = host.Z;
            Tiers = Ledges(rnd, out layerMid);
        }

        /// Where the picture belongs: standing on its ledge, its trunk at BaseX.
        void Spot(out int left, out int top)
        {
            top = Host.Top - (int)Math.Ceiling(ground);
            left = (int)Math.Round(BaseX - axis);
        }

        /// Keeps it standing on its ledge (a window moves, and so does a floor when its taskbar pops up or
        /// hides itself), and at that one's place in the z-order. Its snow comes along.
        public void Place()
        {
            Z = Host.Z;
            foreach (Surface s in Tiers) s.Z = Z;
            int left, top;
            Spot(out left, out top);
            Shift(left, top);
        }

        /// Moves the picture's top-left corner to (left, top), and the ledges along its branches with it.
        void Shift(int left, int top)
        {
            int dx = left - Left, dy = top - Top;
            if (dx == 0 && dy == 0) return;
            Left = left;
            Top = top;
            foreach (Surface s in Tiers) { s.Left += dx; s.Right += dx; s.Top += dy; }
        }

        /// Where its foot is on the screen (the bottom of its trunk), as it's drawn just now.
        public float FootX { get { return Left + axis + drift; } }
        public float FootY { get { return Top + (float)Math.Ceiling(ground) + drop; } }

        /// How fast it's falling (pixels a second).
        public float DropSpeed { get { return dropSpeed; } }

        /// The mouse pointer picks it up: it's carried in front of everything.
        public void PickUp()
        {
            Held = true;
            Z = -2;
            swayStart = -10;
            lean = 0f;
        }

        /// Carried along: its picture's top-left corner goes to (left, top); moving at vx pixels a second, its
        /// top leans back (a little, and the more the faster it goes).
        public void Carry(int left, int top, float vx)
        {
            Shift(left, top);
            float most = 0.12f * unit;
            lean = MathX.Lerp(lean, MathX.Clamp(-0.006f * vx, -most, most), 0.25f);
        }

        /// Let go of: it drops (starting at `speed` pixels a second) onto ledge `onto`.
        public void Drop(Surface onto, float speed)
        {
            Held = false;
            Dropping = true;
            Target = onto;
            drop = 0f;
            dropSpeed = speed;
        }

        /// It comes down on ledge `onto` (on screen d), its foot at screen x: it stands there now.
        public void Land(Surface onto, float x, Display d)
        {
            Host = onto;
            BaseX = x;
            if (d != null) D = d;
            Dropping = false;
            Target = null;
            drop = 0f;
            dropSpeed = 0f;
            lean = 0f;
            Place();
        }

        /// Stands in full straight away (put down on a screen at another scaling: a new picture, no growing in).
        public void SkipGrowing()
        {
            Size = 1f;
            grown = true;
        }

        /// The ledges along its branches, read off its silhouette: in each column of the picture the snow
        /// settles on the top of the outline. A new ledge starts wherever a branch's tip (or the star) juts out
        /// over what lies below it, with a gap under the tip, so snow sliding off the tip drops onto the next one.
        Surface[] Ledges(Random rnd, out float[] mids)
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

        /// Whether screen point (x, y) is on the tree (its branches, trunk or star).
        public bool Covers(float x, float y)
        {
            int px = (int)Math.Floor(x - Left), py = (int)Math.Floor(y - Top);
            return px >= 0 && py >= 0 && px < W && py < H && silhouette[py * W + px] >= 0.5f;
        }

        /// How much of ledge i's snow a swipe that hit the tree at screen height y shakes off, as a share of a
        /// full shake: all of it where it hit, less further away.
        public float ShakeShare(int i, float y)
        {
            return Math.Max(0.35f, 1f - 2f * Math.Abs(y - (Top + layerMid[i])) / unit);
        }

        /// Standing in full: it catches snow and can be shaken or picked up (not growing in, falling, carried or
        /// dropping).
        public bool Standing { get { return grown && !Falling && !Held && !Dropping; } }

        /// Something about it is on the move: it grows, sways, is carried or falls.
        public bool Busy { get { return !grown || Falling || Held || Dropping || Sway != 0f; } }

        /// Its ledge went away, or isn't under it any more, or its window threw it off (at vx, vy pixels a
        /// second): it falls, shrinking away. (Its snow is the world's to drop.)
        public void Fall(double now, float vx, float vy)
        {
            if (Falling) return;
            Falling = true;
            Held = false;
            Dropping = false;
            Target = null;
            fellAt = now;
            driftSpeed = vx;
            dropSpeed = vy;
            Sway = 0f;
            lean = 0f;
            Z = -2;                              // in front of everything while it falls
            foreach (Surface s in Tiers) s.Dead = true;
        }

        /// Grows it in when it sprouts (out a little past full size and back, a cartoon pop), lets it fall, or
        /// drops it (straightening up as it goes) once it's let go of.
        public void Animate(double now, float dt)
        {
            if (Dropping)
            {
                dropSpeed += 980f * Scale * dt;
                drop += dropSpeed * dt;
                lean = Math.Abs(lean) < 0.05f ? 0f : MathX.Lerp(lean, 0f, Math.Min(1f, 6f * dt));
                return;
            }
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
            if (Held || Dropping) Sway = lean;
            else
            {
                double t = now - swayStart;
                Sway = t < 1.8 ? swayDir * swayAmp * (float)(Math.Exp(-t / 0.4) * Math.Sin(2.0 * Math.PI * 3.2 * t)) : 0f;
            }
            for (int i = 0; i < Tiers.Length; i++) Tiers[i].DrawDX = SwayAt(Top + layerMid[i]);
        }

        /// How far it leans at screen height y while it sways: the top the most, the roots not at all.
        public float SwayAt(float y) { return LeanAtRow(y - Top); }

        /// ...the same, at row `row` of its picture.
        public float LeanAtRow(float row)
        {
            if (Sway == 0f) return 0f;
            float h = MathX.Clamp01((ground - row) / unit);
            return Sway * h * (float)Math.Sqrt(h);
        }

        // ------------------------------------------------------------------ the picture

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

        void Paint()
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
    }
}
