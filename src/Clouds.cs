using System;
using System.Runtime.InteropServices;

namespace Mundaiis
{
    /// The clouds of the living wallpaper: flat slabs high over the land, laid out in square cells, drifting
    /// slowly sideways. Their edges and corners are round, like pillows, and the sun (or the moon) lights the
    /// side of each that is turned to it.
    ///
    /// A cloud's shape is every point within `Round` of a flat plate, and the plate is the cloud's cells
    /// drawn in from their outer borders. So the top and the underside are flat, the sides half round, and
    /// where clouds join the join is smooth. How far a point is from the nearest cloud can be worked out from
    /// the cell it is in and the eight round that one, which is what makes them quick to paint: a ray of
    /// sight crosses their layer in leaps, each as long as the nearest cloud is far (see At).
    internal static unsafe class Clouds
    {
        public const float Low = 162f, High = 167f;         // the slab of sky they fill
        public const float Level = 164.5f;                  // ...and its middle
        const float Half = 2.5f;                            // half a cloud's thickness
        const float Round = 1.6f;                           // how round the edges are (no more than Half)
        const float Swell = 0.2f;                           // how far the flat plate reaches out past the cells' drawn-in middle
        const float Inset = 2.3f;                           // how far that middle is drawn in from the border to clear sky (more than Swell + Round, less than half a cell)
        const float Size = Daylight.CloudSize;
        const int Across = Daylight.CloudsAcross, Mask = Across - 1;
        const float Soft = 1.6f;                            // how wide a cloud's soft edge is, in dots of the picture
        const float Sure = 0.25f;                           // how near a ray may pass, in dots, and still count as having met the cloud
        const float FarAway = 1150f;                        // how far off the clouds have faded well into the sky
        const float UnderSun = 0.05f, UnderDeep = 0.03f;    // how much of the sun's light comes down through a cloud to its flat underside, and how much less in its middle
        const float UnderAir = 0.70f, UnderDim = 0.04f;     // ...and of the sky's light
        const float SideSun = 0.22f, SideAir = 0.98f;       // how much of each a side shows that is turned away from the sun
        const float FullSun = 0.62f;                        // ...and how much more of the sun's a side turned full to it
        const int IsCloud = 0x8000, West = 1, East = 2, North = 4, South = 8, NorthWest = 16, NorthEast = 32, SouthWest = 64, SouthEast = 128;

        static readonly byte* deep;         // for every cell: 0 clear sky; else cloud, from 1 at its edge to 255 deep inside
        static readonly ushort* near;       // for every cell: whether it is cloud, which of the eight round it are, and for clear sky how many cells off the nearest cloud is

        /// How much of the sky the clouds cover, 0 to 1.
        public static readonly float Share;

        static Clouds()
        {
            const int n = Across;
            deep = (byte*)Marshal.AllocHGlobal((IntPtr)(n * n));
            near = (ushort*)Marshal.AllocHGlobal((IntPtr)(n * n * 2));
            // the pattern: each cell cloud or clear sky, the clouds longer across than deep
            int clouds = 0;
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    float v = 0.5f * Wrapped(x, z, 26, 38, 401) + 0.32f * Wrapped(x, z, 52, 76, 402) + 0.18f * Wrapped(x, z, 104, 128, 403);
                    deep[x + z * n] = (byte)(v > 0.59f ? Math.Min(255, 1 + (int)((v - 0.59f) * 2400f)) : 0);
                    if (v > 0.59f) clouds++;
                }
            Share = clouds / (float)(n * n);

            // what is round each cell; and, cell by cell outward from the clouds, how far off they are
            int[] queue = new int[n * n];
            int filled = 0;
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    int w = (x - 1) & Mask, e = (x + 1) & Mask, no = ((z - 1) & Mask) * n, so = ((z + 1) & Mask) * n, at = z * n;
                    int bits = (deep[w + at] != 0 ? West : 0) | (deep[e + at] != 0 ? East : 0) | (deep[x + no] != 0 ? North : 0) | (deep[x + so] != 0 ? South : 0)
                        | (deep[w + no] != 0 ? NorthWest : 0) | (deep[e + no] != 0 ? NorthEast : 0) | (deep[w + so] != 0 ? SouthWest : 0) | (deep[e + so] != 0 ? SouthEast : 0);
                    if (deep[x + at] != 0) { bits |= IsCloud; queue[filled++] = x + at; }
                    near[x + at] = (ushort)bits;
                }
            int[] off = new int[n * n];
            for (int taken = 0; taken < filled; taken++)
            {
                int cell = queue[taken], x = cell & Mask, z = cell >> 8, far = off[cell] + 1;
                for (int k = 0; k < 9; k++)
                {
                    int other = ((x + k % 3 - 1) & Mask) + (((z + k / 3 - 1) & Mask) << 8);
                    if (deep[other] != 0 || off[other] != 0) continue;
                    off[other] = far;
                    queue[filled++] = other;
                }
            }
            for (int i = 0; i < n * n; i++)
                if (deep[i] == 0) near[i] |= (ushort)(Math.Min(31, Math.Max(1, off[i])) << 8);
        }

        /// Soft rises and dips over the cloud pattern that carry on unbroken round its edges.
        static float Wrapped(int x, int z, int across, int down, int seed)
        {
            const float n = Across;
            float fx = x * across / n, fz = z * down / n;
            int xi = (int)fx, zi = (int)fz;
            float tx = fx - xi, tz = fz - zi;
            tx = tx * tx * (3f - 2f * tx); tz = tz * tz * (3f - 2f * tz);
            int x1 = (xi + 1) % across, z1 = (zi + 1) % down;
            float a = Grain.Hash01(xi, zi, seed), b = Grain.Hash01(x1, zi, seed), c = Grain.Hash01(xi, z1, seed), d = Grain.Hash01(x1, z1, seed);
            return a + (b - a) * tx + (c - a) * tz + (a - b - c + d) * tx * tz;
        }

        static int Floor(float v) { int i = (int)v; return v < i ? i - 1 : i; }

        /// How much cloud is over a point at the clouds' height, 0 to 1: it runs smoothly from a cloud's
        /// cell to the clear sky beside it, as a real cloud's shadow has a soft edge.
        public static float Overcast(float x, float z)
        {
            float fx = x * (1f / Size) - 0.5f, fz = z * (1f / Size) - 0.5f;
            int cx = Floor(fx), cz = Floor(fz);
            float tx = fx - cx, tz = fz - cz;
            int z0 = (cz & Mask) << 8, z1 = ((cz + 1) & Mask) << 8, x0 = cx & Mask, x1 = (cx + 1) & Mask;
            float a = deep[x0 + z0] != 0 ? 1f : 0f, b = deep[x1 + z0] != 0 ? 1f : 0f, c = deep[x0 + z1] != 0 ? 1f : 0f, d = deep[x1 + z1] != 0 ? 1f : 0f;
            return Grain.Smooth(0.2f, 0.8f, a + (b - a) * tx + (c - a) * tz + (a - b - c + d) * tx * tz);
        }

        /// How deep inside a cloud a point is, 0 (at its rim, or in clear sky) to 1: read smoothly from cell to cell.
        static float Inside(float x, float z)
        {
            float fx = x * (1f / Size) - 0.5f, fz = z * (1f / Size) - 0.5f;
            int cx = Floor(fx), cz = Floor(fz);
            float tx = fx - cx, tz = fz - cz;
            int z0 = (cz & Mask) << 8, z1 = ((cz + 1) & Mask) << 8, x0 = cx & Mask, x1 = (cx + 1) & Mask;
            float a = deep[x0 + z0], b = deep[x1 + z0], c = deep[x0 + z1], d = deep[x1 + z1];
            return (a + (b - a) * tx + (c - a) * tz + (a - b - c + d) * tx * tz) * (1f / 255f);
        }

        /// How far, level, a point is from the nearest cloud's flat plate (0 over or under the plate itself),
        /// and which way, level, leads straight away from it. Near a cloud this is exact; far from every
        /// cloud it may say less than the truth, never more, so that a leap this long never jumps a cloud.
        static float Plan(float x, float z, out float gx, out float gz)
        {
            float fx = x * (1f / Size), fz = z * (1f / Size);
            int cx = Floor(fx), cz = Floor(fz);
            float lx = (fx - cx) * Size, lz = (fz - cz) * Size, ax = Size - lx, az = Size - lz, far;
            int bits = near[(cx & Mask) + ((cz & Mask) << 8)];
            gx = gz = 0f;
            if ((bits & IsCloud) != 0)
            {
                // In a cloud's cell. Its middle is drawn in from each side that borders clear sky...
                float mx = 0f, mz = 0f, sx = 0f, sz = 0f;
                if (lx < Inset) { sx = -1f; if ((bits & West) == 0) mx = Inset - lx; }
                else if (ax < Inset) { sx = 1f; if ((bits & East) == 0) mx = Inset - ax; }
                if (lz < Inset) { sz = -1f; if ((bits & North) == 0) mz = Inset - lz; }
                else if (az < Inset) { sz = 1f; if ((bits & South) == 0) mz = Inset - az; }
                if (mx > 0f && mz > 0f)
                {
                    far = (float)Math.Sqrt(mx * mx + mz * mz);
                    gx = sx * mx / far; gz = sz * mz / far;
                }
                else if (mx > 0f) { far = mx; gx = sx; }
                else if (mz > 0f) { far = mz; gz = sz; }
                else
                {
                    // ...and round a corner where two neighbours are cloud and the cell between them, across the corner, is clear sky
                    if (sx == 0f || sz == 0f) return 0f;
                    int across = sx < 0f ? (sz < 0f ? NorthWest : SouthWest) : (sz < 0f ? NorthEast : SouthEast);
                    if ((bits & across) != 0) return 0f;
                    float ex = sx < 0f ? lx : ax, ez = sz < 0f ? lz : az, off = (float)Math.Sqrt(ex * ex + ez * ez);
                    if (off >= Inset) return 0f;
                    far = Inset - off;
                    if (off > 1e-4f) { gx = sx * ex / off; gz = sz * ez / off; } else { gx = sx * 0.7071f; gz = sz * 0.7071f; }
                }
            }
            else
            {
                // In clear sky: the nearest plate is in one of the eight cells round this one, or farther off than those.
                float rim = lx < ax ? lx : ax, rimZ = lz < az ? lz : az;
                if (rimZ < rim) rim = rimZ;
                int around = bits & 255;
                if (around == 0) return Inset - Swell + (((bits >> 8) & 31) - 1) * Size + rim;
                float best = (Size + rim) * (Size + rim), bx = 0f, bz = 0f, ex, ez, lo, hi, d2;
                if ((around & West) != 0)
                {
                    ex = lx + Inset; lo = (around & NorthWest) != 0 ? 0f : Inset; hi = (around & SouthWest) != 0 ? Size : Size - Inset;
                    ez = lz < lo ? lz - lo : (lz > hi ? lz - hi : 0f); d2 = ex * ex + ez * ez;
                    if (d2 < best) { best = d2; bx = ex; bz = ez; }
                }
                if ((around & East) != 0)
                {
                    ex = ax + Inset; lo = (around & NorthEast) != 0 ? 0f : Inset; hi = (around & SouthEast) != 0 ? Size : Size - Inset;
                    ez = lz < lo ? lz - lo : (lz > hi ? lz - hi : 0f); d2 = ex * ex + ez * ez;
                    if (d2 < best) { best = d2; bx = -ex; bz = ez; }
                }
                if ((around & North) != 0)
                {
                    ez = lz + Inset; lo = (around & NorthWest) != 0 ? 0f : Inset; hi = (around & NorthEast) != 0 ? Size : Size - Inset;
                    ex = lx < lo ? lx - lo : (lx > hi ? lx - hi : 0f); d2 = ex * ex + ez * ez;
                    if (d2 < best) { best = d2; bx = ex; bz = ez; }
                }
                if ((around & South) != 0)
                {
                    ez = az + Inset; lo = (around & SouthWest) != 0 ? 0f : Inset; hi = (around & SouthEast) != 0 ? Size : Size - Inset;
                    ex = lx < lo ? lx - lo : (lx > hi ? lx - hi : 0f); d2 = ex * ex + ez * ez;
                    if (d2 < best) { best = d2; bx = ex; bz = -ez; }
                }
                if ((around & (NorthWest | West | North)) == NorthWest)
                {
                    ex = lx + Inset; ez = lz + Inset; d2 = ex * ex + ez * ez;
                    if (d2 < best) { best = d2; bx = ex; bz = ez; }
                }
                if ((around & (NorthEast | East | North)) == NorthEast)
                {
                    ex = ax + Inset; ez = lz + Inset; d2 = ex * ex + ez * ez;
                    if (d2 < best) { best = d2; bx = -ex; bz = ez; }
                }
                if ((around & (SouthWest | West | South)) == SouthWest)
                {
                    ex = lx + Inset; ez = az + Inset; d2 = ex * ex + ez * ez;
                    if (d2 < best) { best = d2; bx = ex; bz = -ez; }
                }
                if ((around & (SouthEast | East | South)) == SouthEast)
                {
                    ex = ax + Inset; ez = az + Inset; d2 = ex * ex + ez * ez;
                    if (d2 < best) { best = d2; bx = -ex; bz = -ez; }
                }
                far = (float)Math.Sqrt(best);
                gx = bx / far; gz = bz / far;
            }
            far -= Swell;
            if (far <= 0f) { gx = gz = 0f; return 0f; }
            return far;
        }

        /// How far a point is from the nearest cloud's surface: below 0 inside a cloud. (Like Plan, far from
        /// every cloud it may say less than the truth.)
        static float Away(float x, float y, float z)
        {
            float gx, gz, level = Plan(x, z, out gx, out gz), rise = y - Level;
            if (rise < 0f) rise = -rise;
            rise -= Half - Round;
            if (rise <= 0f) return level - Round;
            return (float)Math.Sqrt(level * level + rise * rise) - Round;
        }

        /// What a ray of sight shows of the clouds: how much of what lies behind them they cover, 0 (none)
        /// to 1, and their colour as amounts of light, already times that. The ray sets out from below them
        /// (`dx`, `dy`, `dz` of length 1); only clouds nearer than `reach` count (the ray met something that
        /// far off). `dot` is how wide one dot of the picture is a block away from the eye: a cloud's edge
        /// is soft over `Soft` dots, which is what keeps it smooth without looking again.
        ///
        /// The ray comes up into the clouds' layer and goes through it in leaps, each as long as the nearest
        /// cloud is far from where it stands (see Away), until it stands on a cloud or leaves the layer
        /// through its top. On the way it notes how nearly it brushed past any cloud's edge.
        ///
        /// `veil`: how much of the ray the clouds stop, 0 to 1, however far off and faded they are (for the
        /// sun's rays in the air, which a far cloud stops as well as a near one).
        public static float At(Daylight sky, float dot, float ox, float oy, float oz, float dx, float dy, float dz, float reach, out float r, out float g, out float b, out float veil)
        {
            r = g = b = veil = 0f;
            if (dy < 0.012f || oy >= Low) return 0f;
            float t = (Low - oy) / dy, leave = (High - oy) / dy;
            reach -= 0.05f;                 // (a face of the land that lies just where a cloud begins hides the cloud: not now the one, now the other)
            if (t > 2800f || t >= reach) return 0f;
            if (leave > reach) leave = reach;
            ox += sky.Drift;
            float left = 1f, clear = 1f, cr, cg, cb;        // (`left`: how much of what lies behind still shows; `clear`: how much of the ray has met no cloud)
            float before = 1e30f, earlier = 1e30f, beforeT = t, earlierT = t;
            bool done = false;
            for (int step = 0; step < 96; step++)
            {
                float away = Away(ox + dx * t, oy + dy * t, oz + dz * t), wide = dot * t;
                if (away < Sure * wide)
                {
                    // on a cloud
                    float show = Light(sky, ox + dx * t, oy + dy * t, oz + dz * t, dx, dy, dz, t, out cr, out cg, out cb);
                    r += cr * show * left; g += cg * show * left; b += cb * show * left;
                    left *= 1f - show;
                    clear = 0f;
                    done = true;
                    break;
                }
                if (away > before && before <= earlier && before < (Sure + Soft) * 1.6f * dot * beforeT)
                {
                    // it has just brushed past an edge: where along the ray it came nearest, and how near
                    float nearT = beforeT, nearest = before;
                    if (earlier < 1e29f)
                    {
                        float a = beforeT - earlierT, c = beforeT - t, p = a * (before - away), q = c * (before - earlier), under = p - q;
                        if (under > 1e-9f || under < -1e-9f)
                        {
                            float at = beforeT - 0.5f * (a * p - c * q) / under;
                            if (at > earlierT && at < t)
                            {
                                float found = Away(ox + dx * at, oy + dy * at, oz + dz * at);
                                if (found < nearest) { nearest = found; nearT = at; }
                            }
                        }
                    }
                    Brush(sky, dot, ox, oy, oz, dx, dy, dz, nearT, nearest, ref left, ref clear, ref r, ref g, ref b);
                }
                earlier = before; earlierT = beforeT; before = away; beforeT = t;
                float least = 0.75f * wide;
                if (least < 0.02f) least = 0.02f;
                t += away > least ? away : least;
                if (t >= leave) break;
            }
            if (!done && leave > beforeT)
            {
                // leaving the layer (or stopped by the land) while still drawing nearer to a cloud: how near it got
                float away = Away(ox + dx * leave, oy + dy * leave, oz + dz * leave);
                if (away < before) Brush(sky, dot, ox, oy, oz, dx, dy, dz, leave, away, ref left, ref clear, ref r, ref g, ref b);
                else if (before <= earlier) Brush(sky, dot, ox, oy, oz, dx, dy, dz, beforeT, before, ref left, ref clear, ref r, ref g, ref b);
            }
            veil = 1f - clear;
            return 1f - left;
        }

        /// A ray that passed a cloud's edge at `nearest` blocks from it, `t` along: the soft edge covers part of the dot.
        static void Brush(Daylight sky, float dot, float ox, float oy, float oz, float dx, float dy, float dz, float t, float nearest, ref float left, ref float clear, ref float r, ref float g, ref float b)
        {
            float cover = 1f - (nearest / (dot * t) - Sure) * (1f / Soft), cr, cg, cb;
            if (cover <= 0f) return;
            if (cover > 1f) cover = 1f;
            clear *= 1f - cover;
            cover *= Light(sky, ox + dx * t, oy + dy * t, oz + dz * t, dx, dy, dz, t, out cr, out cg, out cb);
            r += cr * cover * left; g += cg * cover * left; b += cb * cover * left;
            left *= 1f - cover;
        }

        /// The colour the flat underside of a cloud's middle has in a light: what a cloud mostly shows.
        public static void Usual(Daylight sky, out float r, out float g, out float b)
        {
            float sun = (UnderSun - UnderDeep * 0.6f) * sky.CloudSun, air = (UnderAir - UnderDim * 0.6f) * sky.CloudAir;
            r = sky.AmbR * air + sky.KeyR * sun + sky.UnderR * 0.7f;
            g = sky.AmbG * air + sky.KeyG * sun + sky.UnderG * 0.7f;
            b = sky.AmbB * air + sky.KeyB * sun + sky.UnderB * 0.7f;
        }

        /// Paints the clouds by themselves, as they are in `sky`, for a picture taken as `layers` was: a
        /// see-through picture as many times smaller than that one each way as its note of where the sky
        /// is open (see Layers.MarkOpen), and `margin` of its own dots wider at either side, for the clouds
        /// about to drift into view. Four bytes a dot (blue, green, red, cover; the colours already times
        /// the cover), each row `stride` bytes on from the one before.
        ///
        /// It paints only where a cloud could show: where the land leaves the sky open, or would within
        /// `slide` dots to either side, which is as far as this picture is slid about before the next one
        /// is painted. It gives up early, leaving the picture unfinished, once `stop` says so.
        ///
        /// The colours are those that come out right when the picture is laid over the layer behind as
        /// the screen stores it (which is not how light adds up), with clear sky behind the cloud.
        public static void Paint(Layers layers, Daylight sky, int margin, int slide, byte* dots, int stride, Func<bool> stop)
        {
            View view = layers.View;
            int scale = layers.OpenScale, across = layers.OpenWidth, rows = layers.OpenHeight, width = across + 2 * margin;
            int[] seen = new int[across + 1];
            float dot = scale / view.Focal;
            float[] glow = layers.Glow;
            int glowW = layers.GlowWidth, glowH = layers.GlowHeight;
            float glowStep = 1f / layers.GlowShrink;
            for (int y = 0; y < rows; y++)
            {
                if (stop != null && stop()) return;
                byte* p = dots + (long)y * stride;
                // how many dots of this row, up to each, are open
                int open = 0;
                for (int x = 0; x < across; x++) { seen[x] = open; if (layers.Open[x + y * across] != 0) open++; }
                seen[across] = open;
                float sy = (y + 0.5f) * scale, upward = (1f - 2f * sy / view.Height) * view.TanDown;
                float dy = view.LookY + upward * view.UpY, dz = view.LookZ + upward * view.UpZ;
                if (open == 0 || dy < 0.01f)
                {
                    for (int i = 0; i < width * 4; i++) p[i] = 0;
                    continue;
                }
                float gy = sy * glowStep - 0.5f;
                int g0 = Floor(gy);
                float ty = gy - g0;
                int ga = (g0 < 0 ? 0 : (g0 >= glowH ? glowH - 1 : g0)) * glowW * 3, gb = (g0 + 1 < 0 ? 0 : (g0 + 1 >= glowH ? glowH - 1 : g0 + 1)) * glowW * 3;
                for (int x = 0; x < width; x++, p += 4)
                {
                    int at = x - margin, from = at - slide, to = at + slide + 1;
                    if (from < 0) from = 0;
                    if (to > across) to = across;
                    p[0] = p[1] = p[2] = p[3] = 0;
                    if (from >= to || seen[to] == seen[from]) continue;
                    float sx = (at + 0.5f) * scale, dx = (2f * sx / view.Width - 1f) * view.TanAcross;
                    float inv = 1f / (float)Math.Sqrt(dx * dx + dy * dy + dz * dz), r, g, b, sr, sg, sb;
                    float veil, cover = At(sky, dot, view.EyeX, view.EyeY, view.EyeZ, dx * inv, dy * inv, dz * inv, 1e30f, out r, out g, out b, out veil);
                    int stored = (int)(cover * 255f + 0.5f);
                    if (stored <= 0) continue;
                    // the cloud over clear sky, as light adds up; and that sky by itself
                    float through = 1f - stored * (1f / 255f);
                    sky.Above(dx * inv, dy * inv, dz * inv, out sr, out sg, out sb);
                    r += sr * (1f - cover); g += sg * (1f - cover); b += sb * (1f - cover);
                    Film.Grade(sky, ref r, ref g, ref b);
                    Film.Grade(sky, ref sr, ref sg, ref sb);
                    r = Film.Curve[Film.Slot(r)]; g = Film.Curve[Film.Slot(g)]; b = Film.Curve[Film.Slot(b)];
                    sr = Film.Curve[Film.Slot(sr)]; sg = Film.Curve[Film.Slot(sg)]; sb = Film.Curve[Film.Slot(sb)];
                    if (glow != null)
                    {
                        // the glow round what is bright, and the sun's rays, lie over the clouds as over all else
                        float gx = sx * glowStep - 0.5f;
                        int h0 = Floor(gx);
                        float tx = gx - h0;
                        int ha = (h0 < 0 ? 0 : (h0 >= glowW ? glowW - 1 : h0)) * 3, hb = (h0 + 1 < 0 ? 0 : (h0 + 1 >= glowW ? glowW - 1 : h0 + 1)) * 3;
                        float wa = (1f - tx) * (1f - ty), wb = tx * (1f - ty), wc = (1f - tx) * ty, wd = tx * ty;
                        float lr = glow[ga + ha] * wa + glow[ga + hb] * wb + glow[gb + ha] * wc + glow[gb + hb] * wd;
                        float lg = glow[ga + ha + 1] * wa + glow[ga + hb + 1] * wb + glow[gb + ha + 1] * wc + glow[gb + hb + 1] * wd;
                        float lb = glow[ga + ha + 2] * wa + glow[ga + hb + 2] * wb + glow[gb + ha + 2] * wc + glow[gb + hb + 2] * wd;
                        if (lr >= 0.0003f || lg >= 0.0003f || lb >= 0.0003f)
                        {
                            lr = 1f - (float)Math.Exp(-lr); lg = 1f - (float)Math.Exp(-lg); lb = 1f - (float)Math.Exp(-lb);
                            r = Film.Lit(Film.Byte(r), lr, 0f); g = Film.Lit(Film.Byte(g), lg, 0f); b = Film.Lit(Film.Byte(b), lb, 0f);
                            sr = Film.Lit(Film.Byte(sr), lr, 0f); sg = Film.Lit(Film.Byte(sg), lg, 0f); sb = Film.Lit(Film.Byte(sb), lb, 0f);
                        }
                    }
                    float n = Film.Noise[(x & 63) + ((y & 63) << 6)];
                    p[2] = Film.Byte(r - through * sr + n); p[1] = Film.Byte(g - through * sg + n); p[0] = Film.Byte(b - through * sb + n); p[3] = (byte)stored;
                }
            }
        }

        /// The colour of a spot on (or just off) a cloud's surface, seen along a ray that has come `t` to
        /// it; and how much the cloud shows there, less the farther off, fading out toward the horizon.
        ///
        /// White in the sky's light. The sun's (or the moon's): full on the side turned to it and fading
        /// round the cloud's roundness to the side turned away; on the flat underside only what comes down
        /// through the cloud, less the deeper into the cloud; and, looked at toward the sun, shining through
        /// a cloud's thin rim.
        static float Light(Daylight sky, float x, float y, float z, float dx, float dy, float dz, float t, out float r, out float g, out float b)
        {
            float gx, gz, level = Plan(x, z, out gx, out gz), rise = y - Level, way = 1f;
            if (rise < 0f) { rise = -rise; way = -1f; }
            rise -= Half - Round;
            if (rise < 0f) rise = 0f;
            float off = (float)Math.Sqrt(level * level + rise * rise), side = 0f, up = way;      // (`side`, `up`: how far the surface looks sideways, and upward)
            if (off > 1e-4f) { side = level / off; up = way * rise / off; }
            float nx = gx * side, nz = gz * side;
            float inside = Inside(x, z), down = up < 0f ? -up : 0f;
            float facing = nx * sky.KeyX + up * sky.KeyY + nz * sky.KeyZ;
            float lit = (facing + 0.3f) * (1f / 1.3f);
            if (lit < 0f) lit = 0f;
            float sun = (UnderSun - UnderDeep * inside) * down + SideSun * (1f - down) + FullSun * lit * lit;
            float air = (UnderAir - UnderDim * inside) * down + SideAir * (1f - down);
            float toward = dx * sky.KeyX + dy * sky.KeyY + dz * sky.KeyZ;
            if (toward > 0f)
            {
                float p = toward * toward; p *= p; p *= p;
                sun += 1.2f * p * (1f - 0.4f * inside * down);
            }
            sun *= sky.CloudSun; air *= sky.CloudAir;
            r = sky.AmbR * air + sky.KeyR * sun; g = sky.AmbG * air + sky.KeyG * sun; b = sky.AmbB * air + sky.KeyB * sun;
            if (sky.UnderR > 0.003f)
            {
                // a sun on or just under the horizon lights the clouds from below: gold, then rose
                float flat = (float)Math.Sqrt(dx * dx + dz * dz);
                float k = (0.6f + 0.4f * down) * (0.7f + 0.3f * (flat > 1e-5f ? (dx * sky.FlatX + dz * sky.FlatZ) / flat : 0f));
                r += sky.UnderR * k; g += sky.UnderG * k; b += sky.UnderB * k;
            }
            float far = t * (1f / FarAway);
            return 0.94f * (float)Math.Exp(-far * far);
        }
    }
}
