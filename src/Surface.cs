using System;
using System.Collections.Generic;

namespace Mundaiis
{
    internal enum SurfaceKind { Window, Ground, Branch }

    /// A ledge that collects snow: the top edge of a window, a screen's floor (the top of its
    /// taskbar, or its bottom edge when there is no taskbar or the taskbar has hidden itself), or
    /// the upper side of a layer of the pine tree's branches.
    /// Snow is a height per pixel column. It is drawn on the CPU into a small strip bitmap
    /// (only the columns that changed), and the GPU just blits that strip each frame.
    internal sealed class Surface
    {
        public readonly IntPtr Hwnd;
        public readonly SurfaceKind Kind;
        public readonly float Scale;
        public readonly int Seed;
        public int Left, Top, Right;          // the pile sits on the line y = Top, x in [Left, Right)
        public int Z;                         // z-order, 0 = front-most; screen bottoms are behind everything
        public int SeenFrame;
        public bool Dead;
        public bool Idle;                     // a floor that is switched off (no snow on the taskbar wanted)

        public int W;                         // number of columns
        public int CapPx, BH;                 // strip layout: CapPx + Pad rows above the line (more while a heap settles), Drop below
        public readonly int Pad, Drop;
        public float[] H;                     // snow height per column, in pixels
        public float[] Cap;                   // how high each column may grow
        public float[] Hill;                  // 0..1, where drifts like to form
        public int[] BaseOff;                 // the line dips at rounded window corners, and slopes down a branch
        public float DrawDX;                  // drawn this far to the side (the pine tree's snow sways with it)
        public uint[] Pixels;                 // premultiplied BGRA, W x BH
        public int DirtyMin = int.MaxValue, DirtyMax = -1;
        public int UploadMin, UploadMax, Version;
        public float SpillL, SpillR;          // snow that slid off the ends, waiting to drop
        public float MaxH;
        public double ActiveUntil;
        public const float MaxSlope = 0.75f;  // the steepest the snow lies before it slumps (rise per column)
        public int Barrier = -1;              // a shovel cut, between columns Barrier-1 and Barrier: the snow there...
        public float BarrierStep = float.PositiveInfinity;   // ...may stand this tall a step (any height while the shovel holds it)
        public double FullSince = -1, ShovelDelay;
        public double TreeRoll = -1;          // a window's ledge: when it next gets its chance to sprout a pine tree...
        public double LightsRoll = -1;        // ...and to have one more string of Christmas lights put up

        readonly float capBase;
        readonly int edgeZone;
        readonly int cornerR;
        readonly int[] profile;               // a branch: how far below Top its upper side runs, column by column
        readonly int baseCapPx;
        // things standing on the ledge (a window's Christmas lights, with their own snow), by what they are: the
        // snow under each may come no higher above the line than its Most, column by column from column From
        sealed class Hold { public int From; public float[] Most; }
        readonly Dictionary<object, Hold> holds = new Dictionary<object, Hold>();

        // A snowball that fell apart here: for a while its snow stands taller than the pile may (room: how much
        // taller, column by column). It starts out in the ball's shape, gives way under its own weight, and
        // settles down to the pile's usual depth.
        float[] room;
        float[] under;                        // how deep the pile was where it landed, before it did
        float heapBase;                       // ...at the lowest, under it: it sinks down towards there, keeping its shape
        int heapFrom, heapTo;                 // the columns it covers, with room to slump into
        float heapStep, heapSlope;            // how steep a step its sides stood at first; how steep they may stand now
        bool heapHolds;                       // giving way: the smoothing leaves it alone (the slumping shapes it)
        double heapSince;
        const float SnapTime = 0.06f;         // seconds its upright sides take to give way...
        const float SagSlope = 2.5f;          // ...down to this steep (rise per column)...
        const float GiveTime = 0.6f;          // ...and its top to sag down to the way snow usually lies...
        const float SinkFrom = 0.15f;         // ...while from this many seconds on it sinks too...
        const float SettleTime = 0.8f;        // ...by about two thirds every this many seconds, till it fits the pile

        /// A heap giving way right now (it slumps faster than snow usually does).
        public bool Slumping { get { return room != null && heapHolds; } }

        public Surface(IntPtr hwnd, SurfaceKind kind, int left, int top, int right, float scale, int seed,
                       int[] profile = null, float cap = 0f)
        {
            Hwnd = hwnd;
            Kind = kind;
            Scale = scale;
            Seed = seed;
            this.profile = profile;
            capBase = cap > 0f ? cap : (kind == SurfaceKind.Window ? 19f : kind == SurfaceKind.Branch ? 13f : 17f) * scale;
            CapPx = (int)Math.Ceiling(capBase);
            Pad = (int)Math.Ceiling(3f * scale) + 2;
            cornerR = kind == SurfaceKind.Window ? (int)Math.Round(8f * scale) : 0;
            int dip = cornerR;
            if (profile != null) foreach (int v in profile) dip = Math.Max(dip, v);
            Drop = dip + 3;
            BH = CapPx + Pad + Drop;
            baseCapPx = CapPx;
            edgeZone = kind == SurfaceKind.Window ? Math.Max(3, (int)(10f * scale))
                     : kind == SurfaceKind.Branch ? Math.Max(3, (int)(5f * scale)) : 0;
            Top = top;
            Layout(left, right, null, 0);
        }

        public int BitmapTop { get { return Top - CapPx - Pad; } }
        public bool HasSnow { get { return MaxH > 0.05f; } }

        /// Lays the pile out over [left, right), keeping whatever snow is still over the ledge.
        public void Layout(int left, int right, float[] oldH, int oldLeft)
        {
            if (room != null)
            {
                room = null;                  // a heap still settling is done settling (it gets cut down to size below)
                under = null;
                heapHolds = false;
                CapPx = baseCapPx;
                BH = CapPx + Pad + Drop;
            }
            int w = Math.Max(1, right - left);
            var h = new float[w];
            var cap = new float[w];
            var hill = new float[w];
            var baseOff = new int[w];
            for (int i = 0; i < w; i++)
            {
                hill[i] = Noise(i);
                if (Kind != SurfaceKind.Ground)
                {
                    float d = Math.Min(i, w - 1 - i) + 0.5f;
                    if (d < cornerR)
                    {
                        float q = cornerR - d;
                        baseOff[i] = (int)Math.Round(cornerR - Math.Sqrt(Math.Max(0f, cornerR * cornerR - q * q)));
                    }
                }
                if (profile != null) baseOff[i] = profile[Math.Min(i, profile.Length - 1)];
                cap[i] = HeldCap(i, w, baseOff[i]);
                if (oldH != null)
                {
                    int j = left + i - oldLeft;
                    if (j >= 0 && j < oldH.Length) h[i] = Math.Min(oldH[j], cap[i]);
                }
            }
            Left = left;
            Right = left + w;
            W = w;
            H = h; Cap = cap; Hill = hill; BaseOff = baseOff;
            Pixels = new uint[w * BH];
            DirtyMin = 0;
            DirtyMax = w - 1;
            Version += 2;
        }

        /// How deep the snow in column i (of w) may grow: deeper on the hills, and thinning out toward the
        /// ends of a window or a branch.
        float CapAt(int i, int w)
        {
            float taper = 1f;
            if (Kind != SurfaceKind.Ground)
            {
                float d = Math.Min(i, w - 1 - i) + 0.5f;
                taper = MathX.SmoothStep(0f, Kind == SurfaceKind.Branch ? 1.5f * Scale : 10f * Scale, d);   // snow lies right out to a branch's tip
            }
            float low = Kind == SurfaceKind.Branch ? 0.6f : 0.38f;      // snow on a branch lies more evenly
            return capBase * (low + (1f - low) * Noise(i)) * taper;
        }

        /// How deep the snow in column i (of w; the line dips `off` pixels there) may grow, held down by whatever
        /// stands on the ledge there.
        float HeldCap(int i, int w, int off)
        {
            float cap = CapAt(i, w);
            foreach (Hold h in holds.Values)
            {
                int k = i - h.From;
                if (k >= 0 && k < h.Most.Length) cap = Math.Min(cap, h.Most[k] + off);
            }
            return cap;
        }

        /// Something (who: a window's Christmas lights, with their own snow) stands on the ledge from column
        /// `from` on: the snow there may come no higher than most[k] pixels above the line, column by column
        /// (null: it's gone). Snow already higher packs down.
        public void HoldDown(object who, int from, float[] most)
        {
            Hold h;
            holds.TryGetValue(who, out h);
            if (h == null ? most == null : h.From == from && h.Most == most) return;
            int a = int.MaxValue, b = int.MinValue;                 // the columns it held, and holds now
            if (h != null) { a = h.From; b = h.From + h.Most.Length; }
            if (most == null) holds.Remove(who);
            else
            {
                if (h == null) { h = new Hold(); holds[who] = h; }
                h.From = from;
                h.Most = most;
                a = Math.Min(a, from);
                b = Math.Max(b, from + most.Length);
            }
            a = Math.Max(a, 0);
            b = Math.Min(b, W);
            for (int i = a; i < b; i++)
            {
                Cap[i] = HeldCap(i, W, BaseOff[i]);
                if (H[i] > Limit(i)) H[i] = Limit(i);
            }
            if (b > a) MarkDirty(a, b - 1);
        }

        float Noise(int i)
        {
            float a = ValueNoise(i / (115f * Scale), Seed);
            float b = ValueNoise(i / (38f * Scale), Seed * 7 + 3);
            return MathX.SmoothStep(0.12f, 0.88f, 0.68f * a + 0.32f * b);
        }

        static float ValueNoise(float x, int seed)
        {
            int xi = (int)Math.Floor(x);
            float f = x - xi;
            float a = MathX.Hash01(xi, seed), b = MathX.Hash01(xi + 1, seed);
            return a + (b - a) * (f * f * (3f - 2f * f));
        }

        public void MarkDirty(int a, int b)
        {
            if (a < 0) a = 0;
            if (b > W - 1) b = W - 1;
            if (a > b) return;
            if (a < DirtyMin) DirtyMin = a;
            if (b > DirtyMax) DirtyMax = b;
        }

        /// A flake or clump of the given volume (px^2) lands at screen x.
        public void Deposit(float x, float volume, float radius, double now)
        {
            int c = (int)Math.Floor(x) - Left;
            bool branch = Kind == SurfaceKind.Branch;     // snow sticks to a branch where it lands: all of it, where there's room
            int rk = branch ? Math.Max(1, (int)(radius * 1.1f)) : Math.Max(3, (int)(radius * 2.2f + 2f * Scale));
            float sum = 0f;
            for (int j = -rk; j <= rk; j++)
            {
                if (branch && !Room(c + j)) continue;
                float q = j / (rk + 1f);
                sum += 1f - q * q;
            }
            if (sum <= 0f) return;
            for (int j = -rk; j <= rk; j++)
            {
                int i = c + j;
                if (branch && !Room(i)) continue;
                float q = j / (rk + 1f);
                float amount = volume * (1f - q * q) / sum;
                if (i < 0) { SpillL += amount; continue; }
                if (i >= W) { SpillR += amount; continue; }
                H[i] += amount * (0.45f + 0.8f * Hill[i]);
                if (H[i] > Limit(i)) Overflow(i);
            }
            MarkDirty(c - rk, c + rk);
            ActiveUntil = now + 4.0;
        }

        bool Room(int i) { return i >= 0 && i < W && Cap[i] > 0f; }

        /// How deep the snow in column i may be: its cap, or more where a heap is settling.
        float Limit(int i) { return room == null ? Cap[i] : Cap[i] + room[i]; }

        bool Holding(int i) { return heapHolds && i >= heapFrom && i < heapTo; }

        void Overflow(int i)
        {
            float limit = Limit(i);
            float extra = H[i] - limit;
            H[i] = limit;
            if (Kind == SurfaceKind.Ground) return;           // taskbar / screen bottom: it just packs down
            if (i < edgeZone) SpillL += extra;
            else if (i >= W - edgeZone) SpillR += extra;
        }

        /// Settles the snow into soft, rounded drifts: a little diffusion each frame melts away the
        /// bumps left by single flakes, while the big rolling hills (from Hill/Cap) survive.
        public void Smooth(float k)
        {
            if (W < 3 || Kind == SurfaceKind.Branch) return;     // snow sticks to a branch: it doesn't flow along it
            int lo = int.MaxValue, hi = -1;
            float prev = H[0];
            for (int i = 1; i < W - 1; i++)
            {
                float cur = H[i];
                float next = H[i + 1];
                if (Cap[i] <= 0f || Holding(i)) { prev = cur; continue; }    // no room for snow here (under a higher branch), or a heap holding its shape: a wall
                float left = i == Barrier || Cap[i - 1] <= 0f || Holding(i - 1) ? cur : prev;
                float right = i + 1 == Barrier || Cap[i + 1] <= 0f || Holding(i + 1) ? cur : next;
                float delta = k * (left - 2f * cur + right);
                prev = cur;
                if (delta > -0.004f && delta < 0.004f) continue;
                H[i] = cur + delta;
                if (H[i] > Limit(i)) Overflow(i);
                if (i < lo) lo = i;
                hi = i;
            }
            if (hi >= 0) MarkDirty(lo, hi);
        }

        /// Lets steep bits slump sideways (one sweep per frame).
        public void Relax(bool forward)
        {
            int lo = int.MaxValue, hi = -1, n = W - 1;
            for (int k = 0; k < n; k++)
            {
                int i = forward ? k : n - 1 - k;
                if (Cap[i] <= 0f || Cap[i + 1] <= 0f) continue;   // it doesn't slump into a spot with no room for it
                float maxSlope = i + 1 == Barrier ? Math.Max(MaxSlope, BarrierStep) : MaxSlope;
                if (room != null && i >= heapFrom && i < heapTo) maxSlope = Math.Max(maxSlope, heapSlope);    // a heap's sides, giving way
                float d = H[i] - H[i + 1];
                if (d > maxSlope)
                {
                    float m = (d - maxSlope) * 0.5f;
                    H[i] -= m; H[i + 1] += m;
                    if (H[i + 1] > Limit(i + 1)) Overflow(i + 1);
                }
                else if (d < -maxSlope)
                {
                    float m = (-d - maxSlope) * 0.5f;
                    H[i + 1] -= m; H[i] += m;
                    if (H[i] > Limit(i)) Overflow(i);
                }
                else continue;
                if (i < lo) lo = i;
                if (i + 1 > hi) hi = i + 1;
            }
            if (hi >= 0) MarkDirty(lo, hi);
        }

        /// How full the pile is, 0..1, compared with how high it can grow.
        public float FillRatio()
        {
            double h = 0, c = 0;
            for (int i = 0; i < W; i++) { h += H[i]; c += Cap[i]; }
            return c > 0 ? (float)(h / c) : 0f;
        }

        public float TotalSnow()
        {
            double h = 0;
            for (int i = 0; i < W; i++) h += H[i];
            return (float)h;
        }

        /// A snowball falls apart here: its snow stands in the ball's shape (h[k]: how deep at column c0 + k),
        /// deeper than the pile may usually be. It holds that shape for a moment, then gives way under its own
        /// weight (its sides slump the way a cut the shoveler leaves does) and settles to the usual depth.
        public void Heap(int c0, float[] h, double now)
        {
            float tallest = 0f;
            for (int k = 0; k < h.Length; k++) tallest = Math.Max(tallest, h[k]);
            if (tallest <= 0f) return;
            int reach = (int)Math.Ceiling(tallest / MaxSlope) + 1;
            int a = Math.Max(0, c0 - reach), b = Math.Min(W, c0 + h.Length + reach);
            if (a >= b) return;
            if (room == null)
            {
                room = new float[W];
                under = new float[W];
                for (int i = 0; i < W; i++) under[i] = Math.Min(H[i], Cap[i]);
                heapFrom = a;
                heapTo = b;
            }
            else
            {
                for (int i = a; i < b; i++) if (i < heapFrom || i >= heapTo) under[i] = Math.Min(H[i], Cap[i]);
                heapFrom = Math.Min(heapFrom, a);
                heapTo = Math.Max(heapTo, b);
            }
            // room for it: its own shape, with slopes as steep as snow lies running down from it, to slump into
            var shape = new float[b - a];
            for (int k = 0; k < h.Length; k++)
            {
                int i = c0 + k;
                if (i >= a && i < b) shape[i - a] = Math.Max(shape[i - a], h[k]);
            }
            for (int i = 1; i < shape.Length; i++) shape[i] = Math.Max(shape[i], shape[i - 1] - MaxSlope);
            for (int i = shape.Length - 2; i >= 0; i--) shape[i] = Math.Max(shape[i], shape[i + 1] - MaxSlope);
            for (int i = a; i < b; i++)
                if (Kind == SurfaceKind.Ground || (i >= edgeZone && i < W - edgeZone))     // (near a window's end, it pours off)
                    room[i] = Math.Max(room[i], shape[i - a] - Cap[i]);
            // the snow takes the ball's shape
            float low = float.MaxValue;
            for (int k = 0; k < h.Length; k++)
            {
                int i = c0 + k;
                if (i >= 0 && i < W && h[k] > 0f) low = Math.Min(low, under[i]);
            }
            heapBase = heapHolds ? Math.Min(heapBase, low) : low;
            for (int k = 0; k < h.Length; k++)
            {
                int i = c0 + k;
                if (i < 0 || i >= W || h[k] <= H[i]) continue;
                H[i] = h[k];
                if (H[i] > Limit(i)) Overflow(i);
            }
            float step = SagSlope;
            for (int i = Math.Max(1, a); i < Math.Min(W, b + 1); i++) step = Math.Max(step, Math.Abs(H[i] - H[i - 1]));
            heapStep = step;
            heapSlope = step;
            heapHolds = true;
            heapSince = now;
            if (tallest + 2f > CapPx) Restrip((int)Math.Ceiling(tallest) + 2);     // the strip grows to fit it
            MarkDirty(a - 1, b);
            ActiveUntil = Math.Max(ActiveUntil, now + 4.0);
        }

        /// One frame of a heap settling (see Heap): giving way, then sinking down.
        public void Settle(double now, float dt)
        {
            if (room == null) return;
            float t = (float)(now - heapSince);
            if (t < SnapTime) heapSlope = MathX.Lerp(heapStep, SagSlope, t / SnapTime);
            else heapSlope = MathX.Lerp(SagSlope, MaxSlope, MathX.SmoothStep(SnapTime, GiveTime, t));
            heapHolds = t < GiveTime;
            ActiveUntil = Math.Max(ActiveUntil, now + 2.0);
            if (t < SinkFrom) return;
            // and it sinks under its weight, keeping its rounded shape, until it is no deeper than the pile may be
            float keep = (float)Math.Exp(-dt / SettleTime), worst = float.MinValue;
            for (int i = heapFrom; i < heapTo; i++)
            {
                float over = H[i] - heapBase;
                if (over > 0f) H[i] = Math.Max(Math.Min(H[i], under[i]), heapBase + over * keep);
                room[i] = Math.Max(room[i] * keep, H[i] - Cap[i]);
                if (H[i] - Cap[i] > worst) worst = H[i] - Cap[i];
            }
            MarkDirty(heapFrom, heapTo - 1);
            if (heapHolds || worst > 0.2f) return;
            for (int i = heapFrom; i < heapTo; i++) if (H[i] > Cap[i]) H[i] = Cap[i];
            room = null;
            under = null;
            heapHolds = false;
            Restrip(baseCapPx);                                                     // settled: the strip shrinks back
        }

        /// Re-lays the strip with room for snow capPx deep.
        void Restrip(int capPx)
        {
            if (capPx == CapPx) return;
            CapPx = capPx;
            BH = CapPx + Pad + Drop;
            Pixels = new uint[W * BH];
            MarkDirty(0, W - 1);
            Version += 2;
        }

        /// Empties the pile.
        public void Clear()
        {
            room = null;
            under = null;
            heapHolds = false;
            Restrip(baseCapPx);
            Array.Clear(H, 0, W);
            SpillL = 0f;
            SpillR = 0f;
            MarkDirty(0, W - 1);
        }

        /// Removes all the snow in one column and returns how much there was.
        public float TakeAll(int i)
        {
            if (i < 0 || i >= W) return 0f;
            float v = H[i];
            if (v <= 0f) return 0f;
            H[i] = 0f;
            MarkDirty(i, i);
            return v;
        }

        /// Redraws the columns that changed. Returns true if the strip changed.
        public bool RenderDirty()
        {
            if (DirtyMax < DirtyMin) return false;
            int a = Math.Max(0, DirtyMin - 1), b = Math.Min(W - 1, DirtyMax + 1);
            for (int i = a; i <= b; i++) RenderColumn(i);
            DirtyMin = int.MaxValue;
            DirtyMax = -1;
            UploadMin = a;
            UploadMax = b + 1;
            Version++;
            float m = 0f;
            for (int i = 0; i < W; i++) if (H[i] > m) m = H[i];
            MaxH = m;
            return true;
        }

        void RenderColumn(int i)
        {
            int w = W;
            for (int r = 0, p = i; r < BH; r++, p += w) Pixels[p] = 0u;
            float h = H[i];
            if (h < 0.05f) return;

            float s = Scale;
            int baseRow = CapPx + Pad + BaseOff[i];
            float top = baseRow - h;
            int r0 = Math.Max(1, (int)Math.Floor(top));
            float frac = Math.Max(0f, top - r0);
            float hl = i > 0 ? H[i - 1] : h, hr = i < w - 1 ? H[i + 1] : h;
            float lit = MathX.Clamp01(0.55f + (hr - hl) * 0.45f);   // light comes from the upper left
            float vis = Math.Min(1f, h / 1.5f);

            // a faint cool outline, so the snow still reads against white windows
            const float OA = 0.32f;
            float oa = OA * (1f - frac) * vis;
            Pixels[(r0 - 1) * w + i] = MathX.Pack(0.55f * oa, 0.64f * oa, 0.78f * oa, oa);

            for (int r = r0; r < baseRow; r++)
            {
                float cov = r == r0 ? 1f - frac : 1f;
                float depth = (r + 0.5f) - top;          // below the surface
                float above = baseRow - (r + 0.5f);      // above the ledge
                float cr = MathX.Lerp(0.88f, 1f, lit), cg = MathX.Lerp(0.92f, 1f, lit), cb = MathX.Lerp(0.98f, 1f, lit);
                float t = MathX.Clamp01((depth - 1.2f) / (3.5f * s));
                cr = MathX.Lerp(cr, 0.94f, t); cg = MathX.Lerp(cg, 0.96f, t); cb = MathX.Lerp(cb, 0.995f, t);
                t = MathX.Clamp01((depth - 4f * s) / (16f * s)) * 0.75f;
                cr = MathX.Lerp(cr, 0.80f, t); cg = MathX.Lerp(cg, 0.86f, t); cb = MathX.Lerp(cb, 0.97f, t);
                t = MathX.Clamp01(1f - above / (2.5f * s)) * Math.Min(1f, h / (4f * s)) * 0.45f;
                cr = MathX.Lerp(cr, 0.70f, t); cg = MathX.Lerp(cg, 0.77f, t); cb = MathX.Lerp(cb, 0.90f, t);
                float grain = 1f - 0.03f * MathX.Hash01(i * 131 + r, Seed);
                float a = cov * vis;
                float pr = cr * grain * a, pg = cg * grain * a, pb = cb * grain * a, pa = a;
                if (r == r0 && frac > 0f)
                {
                    float o = OA * frac * vis;
                    pr += 0.55f * o; pg += 0.64f * o; pb += 0.78f * o; pa += o;
                }
                Pixels[r * w + i] = MathX.Pack(pr, pg, pb, pa);
            }

            // a soft contact shadow where the snow sits on the ledge
            float sh = 0.18f * Math.Min(1f, h / (2f * s));
            if (baseRow < BH) Pixels[baseRow * w + i] = MathX.Pack(0.03f * sh, 0.05f * sh, 0.10f * sh, sh);
            if (baseRow + 1 < BH)
            {
                float s2 = sh * 0.45f;
                Pixels[(baseRow + 1) * w + i] = MathX.Pack(0.03f * s2, 0.05f * s2, 0.10f * s2, s2);
            }
        }
    }
}
