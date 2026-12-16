using System;
using System.Collections.Generic;
using System.Threading;

namespace Mundaiis
{
    /// A snowball, rolled up out of a pile by the mouse pointer. It rests on a ledge (the top of a window, or
    /// a screen's floor) and rolls along it when the pointer pushes it, picking up snow as it goes, so it
    /// grows. Left alone for a few seconds it slumps back into a heap of snow. Rolled off the end of its
    /// ledge (or thrown off when its window is jerked) it drops: a short drop it takes in one piece, a long
    /// one breaks it apart.
    internal sealed class Snowball
    {
        public Surface S;                     // the ledge it rests on (null while it is in the air)
        public Surface From;                  // the ledge it came off (it doesn't land straight back on it)
        public float X, Y;                    // its middle (screen pixels)
        public float VX, VY;                  // how fast it goes (pixels a second)
        public float Snow;                    // how much snow it is made of (as much as it took up in the pile, px^2)
        public float R;                       // its radius (pixels)
        public float Angle;                   // how far round it has turned as it rolled (radians, clockwise)
        public float Scale;
        public double Touched;                // when the pointer last touched it
        public double Collapsing = -1;        // when it began to slump into a heap (-1: still a ball)
        public float Opacity = 1f;            // how solid it is drawn (it fades into the snow it turns into)
        public int Col;                       // the column under it when it last picked up snow
        public bool Gone;

        /// Resting (or rolling) on a ledge, in one piece.
        public bool Whole { get { return S != null && Collapsing < 0 && !Gone; } }
    }

    /// The snowball's picture at many sizes, drawn in code the first time each size is needed. It comes in
    /// two layers: the ball itself (a slightly lumpy outline, soft patches and specks of packed snow, a
    /// couple of seams where it picked up a layer), which turns as it rolls, and its shading (lit from the
    /// upper left, like the piles), which doesn't. A big picture takes a while to draw, so it is drawn in the
    /// background (a giant snowball would hold everything up otherwise), and let go once no snowball is
    /// that big any more (they take a lot of room).
    internal static class SnowballArt
    {
        public const int Buckets = 62;                 // from 1.5 up to about 500 pixels in radius (a bigger ball stretches the last)
        public const int QuickSize = 120;              // pictures up to this many pixels square are drawn right away
        const float R0 = 1.5f, Step = 1.1f;
        const float Lumps = 0.025f;                    // how far its outline bulges out and dips in (share of its radius)
        static readonly double LogStep = Math.Log(Step);
        public static readonly float[] Radius = new float[Buckets];
        public static readonly int[] Size = new int[Buckets];      // each picture is this many pixels square
        static readonly uint[][] bodies = new uint[Buckets][], shades = new uint[Buckets][];
        static readonly bool[] asked = new bool[Buckets];          // being drawn in the background
        static readonly object gate = new object();

        // specks in it: how far out (share of its radius), at what angle, and how big (share of its radius)
        static readonly float[] Specks =
        {
            0.55f, 0.4f, 0.04f,   0.30f, 2.0f, 0.035f,   0.72f, 2.9f, 0.03f,   0.45f, 4.1f, 0.04f,
            0.76f, 5.2f, 0.03f,   0.12f, 5.6f, 0.03f,    0.63f, 1.3f, 0.03f,   0.84f, 0.9f, 0.025f,
            0.38f, 3.3f, 0.03f,
        };
        // seams where it picked up a layer: an arc this far out (share of its radius), from this angle, this long (radians)
        static readonly float[] Seams = { 0.58f, 0.5f, 1.7f,   0.80f, 3.4f, 1.3f,   0.34f, 4.4f, 1.1f };

        static SnowballArt()
        {
            for (int k = 0; k < Buckets; k++)
            {
                float r = R0 * (float)Math.Pow(Step, k);
                Radius[k] = r;
                Size[k] = 2 * (int)Math.Ceiling(r * (1f + Lumps) + 2.5f);
            }
        }

        /// The smallest picture at least as big as a ball of radius r (it is drawn a little smaller to fit).
        public static int BucketFor(float r)
        {
            int k = (int)Math.Ceiling(Math.Log(Math.Max(r, R0) / R0) / LogStep - 1e-3);
            return k < 0 ? 0 : (k >= Buckets ? Buckets - 1 : k);
        }

        /// The picture to draw a ball of radius r with: the one that fits it, once it is drawn. Until then (a big
        /// one is drawn in the background), the biggest one below it that is ready, stretched to fit.
        public static int PictureFor(float r)
        {
            int want = BucketFor(r);
            if (Ready(want)) return want;
            for (int k = want - 1; k > 0; k--) if (Size[k] <= QuickSize || Painted(k)) return k;
            return 0;
        }

        static bool Painted(int k)
        {
            lock (gate) return bodies[k] != null;
        }

        /// Whether picture k can be drawn with now. If it isn't drawn yet, it gets drawn: a small one when it is
        /// asked for, a big one in the background.
        static bool Ready(int k)
        {
            if (Size[k] <= QuickSize) return true;
            lock (gate)
            {
                if (bodies[k] != null) return true;
                if (asked[k]) return false;
                asked[k] = true;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Paint(k); }
                catch (Exception e) { ErrorLog.Write(e); }     // (too big to paint, say: the ball keeps using a smaller picture)
            });
            return false;
        }

        static void Paint(int k)
        {
            uint[] body = PaintBody(Radius[k], Size[k]), shade = PaintShade(Radius[k], Size[k]);
            lock (gate) { bodies[k] = body; shades[k] = shade; }
        }

        /// The ball itself at size k (drawn on the spot if it isn't yet).
        public static uint[] Body(int k)
        {
            lock (gate) { if (bodies[k] != null) return bodies[k]; }
            Paint(k);
            lock (gate) return bodies[k];
        }

        /// Its shading at size k (drawn on the spot if it isn't yet).
        public static uint[] Shade(int k)
        {
            lock (gate) { if (shades[k] != null) return shades[k]; }
            Paint(k);
            lock (gate) return shades[k];
        }

        /// Whether some snowball is about the size of picture k (or a little smaller: it may grow into it).
        public static bool InUse(int k, List<Snowball> balls)
        {
            foreach (Snowball b in balls)
            {
                if (b.Gone) continue;
                int d = k - BucketFor(b.R);
                if (d >= -3 && d <= 1) return true;
            }
            return false;
        }

        /// Lets go of the big pictures no snowball is about the size of any more.
        public static void Trim(List<Snowball> balls)
        {
            lock (gate)
            {
                for (int k = 0; k < Buckets; k++)
                {
                    if (Size[k] <= QuickSize || (bodies[k] == null && !asked[k]) || InUse(k, balls)) continue;
                    bodies[k] = null;
                    shades[k] = null;
                    asked[k] = false;
                }
            }
        }

        /// How far out the outline is at angle th (1 = the radius).
        static float Outline(float th)
        {
            return 1f + 0.012f * (float)Math.Sin(7f * th + 0.7f) + 0.008f * (float)Math.Sin(11f * th + 2.1f)
                      + 0.005f * (float)Math.Sin(17f * th + 4.0f);
        }

        /// Soft patches, 0..1, over the ball's face (cells about a third of its radius across).
        static float Patches(float x, float y, float cell)
        {
            float u = x / cell + 100f, v = y / cell + 100f;
            int iu = (int)Math.Floor(u), iv = (int)Math.Floor(v);
            float fu = u - iu, fv = v - iv;
            fu = fu * fu * (3f - 2f * fu);
            fv = fv * fv * (3f - 2f * fv);
            float a = MathX.Hash01(iu * 7919 + iv, 11), b = MathX.Hash01((iu + 1) * 7919 + iv, 11);
            float c = MathX.Hash01(iu * 7919 + iv + 1, 11), d = MathX.Hash01((iu + 1) * 7919 + iv + 1, 11);
            return MathX.Lerp(MathX.Lerp(a, b, fu), MathX.Lerp(c, d, fu), fv);
        }

        static uint[] PaintBody(float R, int n)
        {
            var px = new uint[n * n];
            float c = n * 0.5f;
            float lumpy = MathX.SmoothStep(3f, 8f, R) * (1f - 0.5f * MathX.SmoothStep(60f, 250f, R));   // a tiny ball is just round; a giant one, nearly
            float detail = MathX.SmoothStep(3f, 8f, R);        // the patches, specks and seams show on bigger ones
            float cell = Math.Max(2.5f, 0.34f * R);
            float seam = Math.Max(0.8f, 0.03f * R);            // how wide a seam is
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    float dx = x + 0.5f - c, dy = y + 0.5f - c;
                    float d = (float)Math.Sqrt(dx * dx + dy * dy);
                    float th = (float)Math.Atan2(dy, dx);
                    float edge = R * (1f + lumpy * (Outline(th) - 1f));
                    float cov = MathX.Clamp01(edge - d + 0.5f);
                    if (cov <= 0f) continue;

                    // snow white, a little cooler towards the rim
                    float cool = MathX.SmoothStep(0.5f, 1f, d / edge) * 0.34f;
                    float cr = MathX.Lerp(0.94f, 0.80f, cool), cg = MathX.Lerp(0.955f, 0.86f, cool), cb = MathX.Lerp(0.985f, 0.965f, cool);

                    float mark = 0f;
                    if (detail > 0f)
                    {
                        // soft patches of packed snow, a little cooler
                        mark = MathX.SmoothStep(0.45f, 0.9f, Patches(dx, dy, cell)) * 0.13f;
                        // seams, where it picked up a layer
                        for (int i = 0; i < Seams.Length; i += 3)
                        {
                            float along = th - Seams[i + 1];
                            along -= 2f * (float)Math.PI * (float)Math.Floor(along / (2f * (float)Math.PI));
                            if (along > Seams[i + 2]) continue;
                            float ends = Math.Min(along, Seams[i + 2] - along) / 0.35f;
                            float off = Math.Abs(d - Seams[i] * R) / seam;
                            mark = Math.Max(mark, MathX.Clamp01(1f - off) * MathX.Clamp01(ends) * 0.15f);
                        }
                        // specks
                        for (int i = 0; i < Specks.Length; i += 3)
                        {
                            float mx = Specks[i] * R * (float)Math.Cos(Specks[i + 1]), my = Specks[i] * R * (float)Math.Sin(Specks[i + 1]);
                            float rr = Math.Max(0.75f, Specks[i + 2] * R);
                            float q = (float)Math.Sqrt((dx - mx) * (dx - mx) + (dy - my) * (dy - my)) / rr;
                            if (q < 1f) mark = Math.Max(mark, (1f - q * q) * 0.3f);
                        }
                        mark *= detail;
                    }
                    cr = MathX.Lerp(cr, 0.66f, mark); cg = MathX.Lerp(cg, 0.75f, mark); cb = MathX.Lerp(cb, 0.92f, mark);

                    // a faint cool outline, so it still reads against white windows (like the piles)
                    float ol = MathX.Clamp01(1.4f - (edge - d)) * 0.5f;
                    cr = MathX.Lerp(cr, 0.55f, ol); cg = MathX.Lerp(cg, 0.64f, ol); cb = MathX.Lerp(cb, 0.78f, ol);
                    px[y * n + x] = MathX.Pack(cr * cov, cg * cov, cb * cov, cov);
                }
            }
            return px;
        }

        static uint[] PaintShade(float R, int n)
        {
            var px = new uint[n * n];
            float c = n * 0.5f;
            float lx = -0.5f, ly = -0.62f, lz = 0.6f;              // the light: from the upper left, and in front
            float ll = (float)Math.Sqrt(lx * lx + ly * ly + lz * lz);
            lx /= ll; ly /= ll; lz /= ll;
            float inner = 1f - Lumps - 1.2f / R;                    // the shading stays inside the lumpy outline
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f - c) / R, dy = (y + 0.5f - c) / R;
                    float d2 = dx * dx + dy * dy;
                    if (d2 >= 1f) continue;
                    float d = (float)Math.Sqrt(d2), nz = (float)Math.Sqrt(1f - d2);
                    float inside = MathX.SmoothStep(1f, inner, d);
                    float lit = dx * lx + dy * ly + nz * lz;
                    float shadow = MathX.SmoothStep(0.5f, -0.3f, lit) * 0.42f * inside;
                    float hx = dx + 0.38f, hy = dy + 0.42f;
                    float glint = (float)Math.Exp(-(hx * hx + hy * hy) / 0.045f) * 0.6f * inside;
                    // premultiplied: the cool shadow, then the glint over it
                    float a = shadow, r = 0.58f * shadow, g = 0.68f * shadow, b = 0.88f * shadow;
                    r = glint + r * (1f - glint); g = glint + g * (1f - glint); b = glint + b * (1f - glint); a = glint + a * (1f - glint);
                    px[y * n + x] = MathX.Pack(r, g, b, a);
                }
            }
            return px;
        }
    }

    /// The snowballs' part of the world.
    internal sealed partial class World
    {
        public readonly List<Snowball> Balls = new List<Snowball>();     // the snowballs, in no particular order
        float plowed;                         // how far the pointer has moved through snow since its last snowball (pixels)
        double ballTouched = -10;             // when the pointer last touched any snowball
        const float Pack = 0.75f;             // a snowball takes up this share of the room its snow took up in the pile
        const float FadeTime = 0.2f;          // seconds a ball that falls apart takes to fade into the snow it turns into
        const int MostBalls = 6;

        static float RadiusOf(float snow) { return (float)Math.Sqrt(snow * Pack / Math.PI); }

        void UpdateSnowballs(float dt)
        {
            for (int i = 0; i < Balls.Count; i++)
            {
                Snowball b = Balls[i];
                if (b.Gone) continue;
                if (b.Collapsing >= 0) Slump(b);
                else if (b.S == null) Fly(b, dt);
                else Roll(b, dt);
            }
            Bump();
            for (int i = Balls.Count - 1; i >= 0; i--) if (Balls[i].Gone) Balls.RemoveAt(i);
            MakeBall();
        }

        /// One frame of a snowball on its ledge: it rolls down any slope it stands on, slows in the snow, gets
        /// pushed by the pointer, picks up snow along the way, and slumps into a heap once left alone long enough.
        void Roll(Snowball b, float dt)
        {
            Surface s = b.S;
            if (s.Dead || s.Idle) { Drop(b, 0f, 0f); return; }
            if (!Settings.Snowballs || Time - b.Touched > SnowballLasts) { StartSlump(b); return; }
            float sc = b.Scale, x0 = b.X;
            float slope = (RestY(b, b.X + 2f * sc) - RestY(b, b.X - 2f * sc)) / (4f * sc);
            float pull = 980f * sc * (5f / 7f) * slope / (1f + slope * slope);    // gravity, for a ball rolling down a slope
            float hold = 150f * sc;                                                // the snow holds it back...
            if (b.VX != 0f || Math.Abs(pull) > hold)
            {
                b.VX += pull * dt;
                b.VX *= 1f - Math.Min(1f, 3f * dt);                                // ...harder the faster it goes
                float stop = hold * dt;
                b.VX = Math.Abs(b.VX) <= stop ? 0f : b.VX - Math.Sign(b.VX) * stop;
            }
            b.X += b.VX * dt;
            bool pushed = Push(b, dt);
            float vx = b.VX;
            Fence(b, x0);
            if (pushed)   // it keeps going about as fast as it went this frame, evened out (the pointer moves in uneven little steps)
                b.VX = MathX.Clamp(MathX.Lerp(vx, (b.X - x0) / Math.Max(dt, 0.004f), 0.5f), -2500f * sc, 2500f * sc);
            if (s.Kind != SurfaceKind.Ground && (b.X < s.Left || b.X >= s.Right))
            {
                Drop(b, b.VX, 0f);                                                 // off the end of its window: down it goes
                return;
            }
            Gather(b);
            float rest = RestY(b, b.X) + Sink(b);
            b.Y += (rest - b.Y) * Math.Min(1f, dt / 0.035f);                       // (eased: the snow under it is a little uneven)
            b.Angle += (b.X - x0) / Math.Max(b.R, 0.5f);
        }

        /// The pointer's outline shoves the ball along its ledge wherever it came into it during its latest move:
        /// into the ball, or into the snow it sits on (which takes the ball along). The ball goes straight along
        /// the ledge, the way the pointer pushes it, just far enough to clear the whole outline; pressing down on
        /// top of it rolls it the way the pointer slides instead. True if it moved it.
        bool Push(Snowball b, float dt)
        {
            Surface s = b.S;
            float sc = b.Scale, margin = 1.5f * sc, edge = pointer.PixelHalf;
            float line = LineUnder(b);
            if (!pointer.Over(b.X - b.R - margin, b.Y - b.R - margin, b.X + b.R + margin, Math.Max(b.Y, line) + margin)) return false;
            int n = pointer.StepsOf(Math.Max(1.5f * sc, 0.4f * b.R)), count = pointer.OutlineCount;
            bool touched = false, pushed = false;
            for (int k = 1; k <= n; k++)
            {
                // how far it would have to go right (or left) to clear every bit of the outline that is in it
                float right = 0f, left = 0f, lowest = float.MinValue, cx = 0f, cy = 0f, t = (float)k / n;
                bool near = false, inLeft = false, inRight = false;
                for (int i = 0; i < count; i++)
                {
                    float ex, ey;
                    pointer.OutlineAt(i, t, out ex, out ey);
                    float dx = ex - b.X, w = Across(b, line, ey, edge + margin);
                    if (Math.Abs(dx) >= w) continue;
                    if (!near) { near = true; cx = ex; cy = ey; }
                    w = Across(b, line, ey, edge);
                    if (Math.Abs(dx) >= w) continue;
                    right = Math.Max(right, dx + w);
                    left = Math.Max(left, w - dx);
                    if (dx <= 0f) inLeft = true; else inRight = true;
                    if (ey > lowest) { lowest = ey; cx = ex; cy = ey; }
                }
                if (!near || IsCovered((int)Math.Floor(cx), (int)Math.Floor(cy), s.Z)) continue;   // behind a window: out of reach
                touched = true;
                if (!inLeft && !inRight) continue;
                float move, mx = pointer.MoveX;
                if (lowest < b.Y - 0.6f * b.R) move = mx / n * 0.5f;    // pressing down on top of it: it turns under the pointer
                else if (mx > 0.25f && inLeft) move = right;            // pushed along, the way the pointer goes
                else if (mx < -0.25f && inRight) move = -left;
                else
                {
                    // the pointer isn't pushing it (it's still, or going the other way): it only stops it rolling into it
                    float at = inRight && !inLeft ? 1f : (inLeft && !inRight ? -1f : 0f);
                    if (b.VX * at > 0f) b.VX = -b.VX * 0.3f;
                    continue;
                }
                move = MathX.Clamp(move, -b.R - 24f * sc, b.R + 24f * sc);
                if (move == 0f) continue;
                b.X += move;
                line = LineUnder(b);
                pushed = true;
            }
            if (touched)
            {
                b.Touched = Time;
                ballTouched = Time;
            }
            return pushed;
        }

        /// How far the ball, and the column of snow it sits on (down to its ledge), reach either side of its middle
        /// at height y, grown by `grow` all round. 0 where they don't reach that high or that low.
        static float Across(Snowball b, float line, float y, float grow)
        {
            float r = b.R + grow, dy = y - b.Y, w = 0f;
            if (dy * dy < r * r) w = (float)Math.Sqrt(r * r - dy * dy);
            if (dy > 0f && y < line + grow) w = Math.Max(w, Math.Min(b.R, line - y) + grow);
            return w;
        }

        /// What a snowball can't roll through: the shoveler at work on its floor, and the floor's ends (the
        /// edges of the screen).
        void Fence(Snowball b, float x0)
        {
            Surface s = b.S;
            float a, c;
            foreach (Shoveler sh in Shovelers)
            {
                if (sh.S != s || !sh.Span(out a, out c) || b.X + b.R <= a || b.X - b.R >= c) continue;
                float side = x0 <= (a + c) * 0.5f ? -1f : 1f;      // stopped on the side it came from
                b.X = side < 0f ? a - b.R : c + b.R;
                if (b.VX * side < 0f) b.VX = -b.VX * 0.2f;
            }
            if (s.Kind != SurfaceKind.Ground) return;
            if (2f * b.R >= s.W) { b.X = (s.Left + s.Right) * 0.5f; b.VX = 0f; }    // wider than the screen itself: it sits in the middle
            else if (b.X < s.Left + b.R) { b.X = s.Left + b.R; if (b.VX < 0f) b.VX = -b.VX * 0.3f; }
            else if (b.X > s.Right - b.R) { b.X = s.Right - b.R; if (b.VX > 0f) b.VX = -b.VX * 0.3f; }
        }

        /// The ledge's line right under the ball.
        static float LineUnder(Snowball b)
        {
            Surface s = b.S;
            int c = Math.Max(0, Math.Min(s.W - 1, (int)Math.Floor(b.X) - s.Left));
            return s.Top + s.BaseOff[c];
        }

        /// Where the middle of ball b is when it stands at x on its ledge: on the lowest of the snow (or the ledge)
        /// right under its middle, which is the groove it rolls out (not the untouched snow it is about to pick
        /// up, a column further on). Deeper snow to either side comes up round it: it sits down in the snow.
        static float RestY(Snowball b, float x)
        {
            Surface s = b.S;
            int c = (int)Math.Floor(x) - s.Left;
            return Math.Max(TopOf(s, c), Math.Max(TopOf(s, c - 1), TopOf(s, c + 1))) - b.R;
        }

        static float TopOf(Surface s, int c)
        {
            c = Math.Max(0, Math.Min(s.W - 1, c));
            return s.Top + s.BaseOff[c] - s.H[c];
        }

        /// How far its weight presses it into the snow under it.
        static float Sink(Snowball b)
        {
            Surface s = b.S;
            int c = (int)Math.Floor(b.X) - s.Left;
            if (c < 0 || c >= s.W) return 0f;
            return Math.Min(s.H[c], Math.Min(0.12f * b.R, 2.5f * b.Scale));
        }

        /// The ball rolled on to a new column. From each column it crossed it picks up the top layer of snow (as
        /// thick as it takes for the ball to keep widening at the same pace) and grows; it slows a little, too,
        /// being heavier.
        void Gather(Snowball b)
        {
            Surface s = b.S;
            int col = (int)Math.Floor(b.X) - s.Left, from = b.Col;
            b.Col = col;
            if (col == from) return;
            int dir = col > from ? 1 : -1;
            float layer = (float)Math.PI * b.R * SnowballGrowth / Pack;
            float got = 0f;
            for (int i = from + dir; i != col + dir; i += dir)
            {
                if (i < 0 || i >= s.W) continue;
                float take = Math.Min(s.H[i] * 0.85f, layer);     // (a dusting stays behind)
                if (take <= 0f) continue;
                s.H[i] -= take;
                got += take;
            }
            if (got <= 0f) return;
            s.MarkDirty(Math.Min(from, col), Math.Max(from, col));
            s.ActiveUntil = Math.Max(s.ActiveUntil, Time + 4.0);
            float before = b.Snow;
            b.Snow += got;
            b.R = RadiusOf(b.Snow);
            b.VX *= (float)Math.Sqrt(before / b.Snow);
        }

        /// The pointer moving through the snow on a ledge rolls up a new snowball just ahead of itself, once it
        /// has gone far enough through it (and isn't busy pushing one already).
        void MakeBall()
        {
            if (!Settings.Snowballs || !pointer.Active || Balls.Count >= MostBalls || Time - ballTouched < 0.5)
            {
                plowed = 0f;
                return;
            }
            float dir = pointer.MoveX >= 0f ? 1f : -1f, lead;
            Surface s = SnowAtPointer(dir, out lead);
            if (s == null) { plowed = 0f; return; }
            plowed += Math.Abs(pointer.MoveX);
            float sc = s.Scale;
            if (plowed < SnowballStart * sc) return;
            float r0 = 3f * sc, x = lead + dir * (r0 + sc);
            if (x - r0 < s.Left || x + r0 >= s.Right) return;
            foreach (Snowball o in Balls)
                if (o.S == s && Math.Abs(o.X - x) < o.R + r0 + 10f * sc) { plowed = 0f; return; }   // one is there already
            // it is made of the snow right there (if there's enough of it)
            float want = (float)Math.PI * r0 * r0 / Pack;
            int c = (int)Math.Floor(x) - s.Left, span = (int)Math.Ceiling(1.5f * r0);
            int c0 = Math.Max(0, c - span), c1 = Math.Min(s.W - 1, c + span);
            float each = want / (c1 - c0 + 1) * 1.6f, there = 0f;
            for (int i = c0; i <= c1; i++) there += Math.Min(s.H[i], each);
            if (there < 0.35f * want) return;
            float got = 0f;
            for (int i = c0; i <= c1 && got < want; i++)
            {
                float take = Math.Min(Math.Min(s.H[i], each), want - got);
                s.H[i] -= take;
                got += take;
            }
            s.MarkDirty(c0, c1);
            s.ActiveUntil = Math.Max(s.ActiveUntil, Time + 4.0);
            plowed = 0f;
            var b = new Snowball();
            b.S = s;
            b.Scale = sc;
            b.X = x;
            b.Snow = got;
            b.R = RadiusOf(got);
            b.Col = c;
            b.Angle = R01() * 6.283f;            // so no two look quite the same
            b.Touched = Time;
            b.Y = RestY(b, x) + Sink(b);
            Balls.Add(b);
        }

        /// The front-most ledge whose snow the pointer's outline is in (snow deep enough, and in sight), and how
        /// far into it the outline reaches the way the pointer is going (lead).
        Surface SnowAtPointer(float dir, out float lead)
        {
            lead = 0f;
            int n = pointer.OutlineCount;
            for (int k = Surfaces.Count - 1; k >= 0; k--)
            {
                Surface s = Surfaces[k];
                if (s.Kind == SurfaceKind.Branch || s.MaxH < 1.5f * s.Scale) continue;
                if (!pointer.Over(s.Left, s.Top - s.CapPx - s.Pad, s.Right, s.Top + s.Drop)) continue;
                bool found = false;
                for (int i = 0; i < n; i++)
                {
                    float x = pointer.OutlineX(i), y = pointer.OutlineY(i);
                    int c = (int)Math.Floor(x) - s.Left;
                    if (c < 0 || c >= s.W || s.H[c] < s.Scale) continue;
                    float line = s.Top + s.BaseOff[c];
                    if (y < line - s.H[c] || y > line + 1f) continue;
                    if (IsCovered((int)Math.Floor(x), (int)Math.Floor(y), s.Z)) continue;
                    if (!found || (x - lead) * dir > 0f) lead = x;
                    found = true;
                }
                if (found) return s;
            }
            return null;
        }

        /// A snowball in the air: it falls, and lands on whatever ledge it meets first.
        void Fly(Snowball b, float dt)
        {
            float sc = b.Scale;
            b.VY = Math.Min(b.VY + 980f * sc * dt, 900f * sc);
            b.VX *= 1f - Math.Min(1f, 0.3f * dt);
            float nx = b.X + b.VX * dt, ny = b.Y + b.VY * dt;
            b.Angle += b.VX * dt / Math.Max(b.R, 0.5f);
            Surface hit = ny > b.Y ? FindLanding(nx, b.Y + b.R, ny + b.R, b.From) : null;
            if (hit != null) { Land(b, hit, nx); return; }
            b.X = nx;
            b.Y = ny;
            if (b.Y - b.R > virtualBounds.Bottom || b.X + b.R < virtualBounds.Left - 50 || b.X - b.R > virtualBounds.Right + 50)
                b.Gone = true;
        }

        /// It lands on ledge s at x: in one piece after a short drop onto a window or a floor; after a long one
        /// (or onto the pine tree's branches) it breaks, part of it heaping up where it hit, the rest flying apart.
        void Land(Snowball b, Surface s, float x)
        {
            int c = Math.Max(0, Math.Min(s.W - 1, (int)Math.Floor(x) - s.Left));
            if (s.Kind != SurfaceKind.Branch && b.VY < 450f * b.Scale && Settings.Snowballs)
            {
                b.S = s;
                b.From = null;
                b.X = x;
                b.VY = 0f;
                b.VX *= 0.6f;
                b.Col = c;
                b.Y = RestY(b, x) + Sink(b);
                return;
            }
            b.X = x;
            b.Y = s.Top + s.BaseOff[c] - s.H[c] - b.R;
            s.Deposit(x, b.Snow * 0.4f, b.R * 0.5f, Time);
            Burst(b, b.Snow * 0.6f, b.VX * 0.3f, 160f * b.Scale, 140f * b.Scale);
            b.Gone = true;
        }

        /// Some of a snowball's snow flies off it in bits: out from its upper half (`spread`: how hard) and up
        /// (`lift`: how high), on top of `vx`.
        void Burst(Snowball b, float volume, float vx, float spread, float lift)
        {
            float sc = b.Scale;
            float maxVol = (float)Math.PI * (3.2f * sc) * (3.2f * sc), minVol = 0.6f * sc * sc;
            while (volume > minVol && Clumps.Count < MaxClumps)
            {
                float v = Math.Min(volume, maxVol * (0.3f + 0.7f * R01()));
                volume -= v;
                var c = new Clump();
                c.Scale = sc;
                float split = 0.62f + 0.2f * R01();
                c.R = (float)Math.Sqrt(v * split / Math.PI);
                c.R2 = c.R > 1.6f * sc ? (float)Math.Sqrt(v * (1f - split) / Math.PI) : 0f;
                double side = R01() * Math.PI * 2;
                c.Ox = (float)Math.Cos(side) * c.R * 0.7f;
                c.Oy = (float)Math.Sin(side) * c.R * 0.7f;
                double ang = Math.PI * (1.05 + 0.9 * R01());
                float ux = (float)Math.Cos(ang), uy = (float)Math.Sin(ang);
                c.X = b.X + ux * b.R * 0.85f;
                c.Y = b.Y + uy * b.R * 0.85f;
                c.VX = vx + ux * spread * (0.3f + 0.7f * R01());
                c.VY = -lift * (0.3f + 0.7f * R01());
                Clumps.Add(c);
            }
        }

        /// Left alone, a snowball falls apart where it stands. Its snow keeps the ball's shape at first, standing in
        /// the pile (any of it hanging out past the end of a window drops off), then gives way under its own weight
        /// and settles like the rest of the pile (see Surface.Heap). The ball fades into it.
        void StartSlump(Snowball b)
        {
            Surface s = b.S;
            b.Collapsing = Time;
            b.VX = 0f;
            int c0 = (int)Math.Floor(b.X - b.R) - s.Left;
            var h = new float[(int)Math.Ceiling(2f * b.R) + 2];
            for (int k = 0; k < h.Length; k++)
            {
                int c = c0 + k;
                if (c < 0 || c >= s.W) continue;
                float dx = s.Left + c + 0.5f - b.X, q = b.R * b.R - dx * dx;
                if (q > 0f) h[k] = s.Top + s.BaseOff[c] - (b.Y - (float)Math.Sqrt(q));    // up to the top of the ball
            }
            s.Heap(c0, h, Time);
            DropOff(b, s, b.X - b.R, s.Left);
            DropOff(b, s, s.Right, b.X + b.R);
        }

        /// The part of ball b from x = from to x = to hangs out past the end of its window: it drops off in bits.
        void DropOff(Snowball b, Surface s, float from, float to)
        {
            if (to <= from) return;
            float sc = b.Scale, maxVol = (float)Math.PI * (3.2f * sc) * (3.2f * sc), minVol = 0.6f * sc * sc;
            float volume = 0f;                                  // the ball's height there, column by column
            for (float x = from + 0.5f; x < to; x += 1f)
            {
                float dx = x - b.X, q = b.R * b.R - dx * dx;
                if (q > 0f) volume += 2f * (float)Math.Sqrt(q);
            }
            while (volume > minVol && Clumps.Count < MaxClumps)
            {
                float v = Math.Min(volume, maxVol * (0.3f + 0.7f * R01()));
                volume -= v;
                float x = from + R01() * (to - from), dx = x - b.X;
                float half = (float)Math.Sqrt(Math.Max(0f, b.R * b.R - dx * dx));
                var c = new Clump();
                c.Scale = sc;
                c.Source = s;
                c.R = (float)Math.Sqrt(v / Math.PI);
                c.X = x;
                c.Y = b.Y + (2f * R01() - 1f) * half;
                c.VX = (x < b.X ? -1f : 1f) * (5f + 20f * R01()) * sc;
                c.VY = 0f;
                Clumps.Add(c);
            }
        }

        /// The ball fades into the snow it turned into.
        void Slump(Snowball b)
        {
            Surface s = b.S;
            if (s == null || s.Dead || s.Idle) { b.Gone = true; return; }
            float p = MathX.Clamp01((float)(Time - b.Collapsing) / FadeTime);
            b.Opacity = 1f - MathX.SmoothStep(0f, 1f, p);
            if (p >= 1f) b.Gone = true;
        }

        /// The ball loses its ledge and flies off at (vx, vy). (One already slumping goes with its ledge's snow.)
        void Drop(Snowball b, float vx, float vy)
        {
            if (b.Collapsing >= 0) { b.Gone = true; return; }
            b.From = b.S;
            b.S = null;
            b.VX = vx;
            b.VY = vy;
        }

        /// Its window moved by (dx, dy) in `step` seconds: the ball rides along, unless the window jumped away
        /// from under it, or was jerked hard enough to throw it off.
        void Carry(Snowball b, float dx, float dy, float step, bool jump)
        {
            if (jump) { Drop(b, 0f, 0f); return; }
            b.X += dx;
            b.Y += dy;
            float vx = dx / step, vy = dy / step;
            if (b.Collapsing < 0 && (float)Math.Sqrt(vx * vx + vy * vy) / b.Scale >= SnowballKnockSpeed)
                Drop(b, vx * 0.6f, Math.Min(0f, vy) * 0.5f - 120f * b.Scale);    // off it flies, with a hop
        }

        /// Snowballs on the same ledge don't roll through each other: they knock together, softly. A knock (or
        /// one shoving the other along) counts as touching both, like the pointer does: neither falls apart then.
        /// Two that just rest against each other don't keep each other going.
        void Bump()
        {
            for (int i = 0; i < Balls.Count; i++)
            {
                Snowball a = Balls[i];
                if (!a.Whole) continue;
                for (int j = i + 1; j < Balls.Count; j++)
                {
                    Snowball b = Balls[j];
                    if (!b.Whole || b.S != a.S) continue;
                    float dy = b.Y - a.Y, reach = a.R + b.R;
                    if (Math.Abs(dy) >= reach) continue;
                    float need = (float)Math.Sqrt(reach * reach - dy * dy), dx = b.X - a.X;
                    if (Math.Abs(dx) >= need) continue;
                    float side = dx >= 0f ? 1f : -1f, ma = a.Snow, mb = b.Snow, sum = ma + mb, over = need - Math.Abs(dx);
                    a.X -= side * over * mb / sum;
                    b.X += side * over * ma / sum;
                    float va = a.VX, vb = b.VX, closing = (va - vb) * side;
                    if (closing > 0f)
                    {
                        const float Bounce = 0.3f;
                        a.VX = (ma * va + mb * vb + mb * Bounce * (vb - va)) / sum;
                        b.VX = (ma * va + mb * vb + ma * Bounce * (va - vb)) / sum;
                    }
                    float sc = Math.Min(a.Scale, b.Scale);
                    if (closing > 12f * sc || over > 0.3f * sc)
                    {
                        a.Touched = Time;
                        b.Touched = Time;
                    }
                }
            }
        }

        /// A flake or a bit of snow at (x, y) that runs into a snowball sticks to it. True if it did.
        bool Stick(float x, float y, float volume)
        {
            for (int i = 0; i < Balls.Count; i++)
            {
                Snowball b = Balls[i];
                if (!b.Whole) continue;
                float dx = x - b.X, dy = y - b.Y;
                if (dx * dx + dy * dy > b.R * b.R || IsCovered((int)Math.Floor(x), (int)Math.Floor(y), b.S.Z)) continue;
                b.Snow += volume;
                b.R = RadiusOf(b.Snow);
                return true;
            }
            return false;
        }

        /// Shaking all the snow off: every snowball bursts apart.
        void BurstBalls()
        {
            foreach (Snowball b in Balls)
            {
                if (!b.Gone && b.Collapsing < 0) Burst(b, b.Snow, 0f, 120f * b.Scale, 80f * b.Scale);   // (one falling apart is pile snow already)
                b.Gone = true;
            }
            Balls.Clear();
        }

        /// The near side of the first snowball ahead on floor s, for a shoveler at x working towards dir (it can't
        /// shovel a snowball up, only the heap it slumps into). NaN if there is none.
        public float BallAhead(Surface s, float x, int dir)
        {
            float best = float.NaN;
            foreach (Snowball b in Balls)
            {
                if (!b.Whole || b.S != s || (b.X - x) * dir <= 0f) continue;
                float edge = b.X - dir * b.R;
                if (float.IsNaN(best) || (edge - best) * dir < 0f) best = edge;
            }
            return best;
        }
    }
}
