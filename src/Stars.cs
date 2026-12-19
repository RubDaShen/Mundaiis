using System;

namespace Mundaiis
{
    /// The stars of the living wallpaper's night: little squares scattered over a sky that turns.
    ///
    /// Where they are is worked out from nothing but numbers. The sky is a cube round the eye, each face
    /// ruled into cells, and a cell in twelve has a star somewhere in it (see Has). A picture of the land
    /// painted whole has them painted in, where the hour puts them (see LandPainter.Star). A picture
    /// painted in layers leaves them out: whatever shows the layers draws the stars itself, under the layer
    /// that lies behind the clouds (whose cover tells where the open sky is), and turns them as time goes
    /// by, slowly, by the clock the clouds drift by (see Place; LiveSky draws them in its windows, and Draw
    /// in a picture put together from layers).
    internal static unsafe class Stars
    {
        public const float Cells = 56f;         // how many cells each face of the cube is ruled into, each way
        public const double Turn = 3600.0;      // how many seconds the sky takes to turn once round, where it is drawn turning
        public const float From = 0.02f;        // how much the stars must show (see Daylight.Stars) for any to be drawn
        public const int Most = 2048;           // more than there are of them

        /// The faint glow round a star: how far it reaches (in heights of the picture), the least of it
        /// worth drawing, and its colour as the screen stores it.
        public const float HaloWide = 0.0225f, HaloLeast = 0.006f;
        public const float HaloR = 1f, HaloG = 0.82f, HaloB = 0.58f;
        public const int HaloSize = 32;         // how many dots across the picture of it is (see HaloDots)

        /// A star, in the turning sky's own three ways (toward the sun, along its path, along the line the
        /// sky turns about): its middle, on the cube, and from there to the middles of two of its sides
        /// (the one never along the third way, the other never along the first).
        struct Spot
        {
            public float A, P, C, UA, UP, VP, VC;
            public float Glow, Warmth, Size;        // (Size: how much of the sky it takes up, beside a middling one)
        }

        /// A star as it lies in a picture: its middle, in dots from the picture's top left corner; from
        /// there to the middles of two of its sides; how much brighter than the sky behind it the screen is
        /// to show it (0 no brighter .. 1 by all the screen can show); and how strong the glow round it is,
        /// at its middle, counted the same way.
        public struct Seen
        {
            public float X, Y, UX, UY, VX, VY, R, G, B, Halo;
        }

        /// How much of what lies behind the clouds shows at a dot of a picture, for all that the clouds
        /// hide of it (0 none .. 1 all).
        public delegate float Clear(int x, int y);

        static readonly Spot[] all = Scatter();

        /// The cell that a direction falls in (given in the turning sky's own three ways): which face of
        /// the cube, and where on it, in cells.
        public static void Cell(float a, float p, float c, out int face, out float fu, out float fv)
        {
            float ma = a < 0f ? -a : a, mp = p < 0f ? -p : p, mc = c < 0f ? -c : c, u, v;
            if (ma >= mp && ma >= mc) { face = a > 0f ? 0 : 1; u = p / ma; v = c / ma; }
            else if (mp >= mc) { face = p > 0f ? 2 : 3; u = a / mp; v = c / mp; }
            else { face = c > 0f ? 4 : 5; u = a / mc; v = p / mc; }
            fu = (u * 0.5f + 0.5f) * Cells; fv = (v * 0.5f + 0.5f) * Cells;
        }

        /// Whether a cell has a star: then where in the cell its middle is, and half its width (in cells).
        public static bool Has(int face, int iu, int iv, out float mu, out float mv, out float half)
        {
            uint h = Grain.Hash(iu + face * 1000, iv, 701);
            mu = 0f; mv = 0f; half = 0f;
            if ((h & 255) >= 22) return false;
            half = 0.03f + ((h >> 8) & 255) * (0.035f / 255f);
            mu = 0.15f + ((h >> 16) & 255) * (0.7f / 255f); mv = 0.15f + ((h >> 24) & 255) * (0.7f / 255f);
            return true;
        }

        /// How bright a cell's star is beside the others (0.4 .. 1), and how warm its colour (0 .. 1).
        public static float Glow(int face, int iu, int iv) { return 0.4f + 0.6f * Grain.Hash01(iu, iv, 702 + face); }
        public static float Warmth(int face, int iu, int iv) { return Grain.Hash01(iu, iv, 720 + face); }

        /// The colour of a star's light, by how warm it is.
        public static void Tint(float warmth, out float r, out float g, out float b)
        {
            r = 0.82f + 0.18f * warmth; g = 0.9f; b = 1f - 0.2f * warmth;
        }

        static Spot[] Scatter()
        {
            var found = new System.Collections.Generic.List<Spot>();
            int cells = (int)Cells;
            for (int face = 0; face < 6; face++)
                for (int iv = 0; iv < cells; iv++)
                    for (int iu = 0; iu < cells; iu++)
                    {
                        float mu, mv, half;
                        if (!Has(face, iu, iv, out mu, out mv, out half)) continue;
                        float u = (iu + mu) / Cells * 2f - 1f, v = (iv + mv) / Cells * 2f - 1f, d = half / Cells * 2f;
                        float side = (face & 1) == 0 ? 1f : -1f;
                        var s = new Spot();
                        if (face < 2) { s.A = side; s.P = u; s.C = v; s.UP = d; s.VC = d; }
                        else if (face < 4) { s.A = u; s.P = side; s.C = v; s.UA = d; s.VC = d; }
                        else { s.A = u; s.P = v; s.C = side; s.UA = d; s.VP = d; }
                        s.Glow = Glow(face, iu, iv);
                        s.Warmth = Warmth(face, iu, iv);
                        s.Size = half * half * (1f / (0.0475f * 0.0475f));
                        found.Add(s);
                    }
            return found.ToArray();
        }

        /// The stars that show in a picture painted in layers, the sky turned as it is at `moment` (in
        /// seconds, by the clock the clouds drift by): fills `into` and says how many there are. None
        /// unless the picture's light has stars.
        public static int Place(Layers of, double moment, Seen[] into)
        {
            Daylight light = of.Light;
            if (light.Stars <= From) return 0;
            View view = of.View;
            double turn = moment / Turn;
            turn = (turn - Math.Floor(turn)) * (2.0 * Math.PI);
            float cs = (float)Math.Cos(turn), sn = (float)Math.Sin(turn);
            // the turning sky's own three ways, in the land's
            float ax = cs * light.RiseX + sn * light.NoonX, ay = sn * light.NoonY, az = cs * light.RiseZ + sn * light.NoonZ;
            float px = -sn * light.RiseX + cs * light.NoonX, py = cs * light.NoonY, pz = -sn * light.RiseZ + cs * light.NoonZ;
            float cx = light.AxisX, cy = light.AxisY, cz = light.AxisZ;
            float halfW = of.Width * 0.5f, halfH = of.Height * 0.5f, kx = halfW / view.TanAcross, ky = halfH / view.TanDown;
            float edge = HaloWide * of.Height + 8f;
            int n = 0;
            for (int i = 0; i < all.Length && n < into.Length; i++)
            {
                Spot s = all[i];
                float dx = s.A * ax + s.P * px + s.C * cx, dy = s.A * ay + s.P * py + s.C * cy, dz = s.A * az + s.P * pz + s.C * cz;
                if (dy <= 0.01f) continue;                                  // (under the horizon)
                float deep = dy * view.LookY + dz * view.LookZ;
                if (deep <= 0.05f) continue;                                // (behind the eye)
                float x = halfW + dx / deep * kx, y = halfH - (dy * view.UpY + dz * view.UpZ) / deep * ky;
                if (x < -edge || y < -edge || x > of.Width + edge || y > of.Height + edge) continue;
                float away = 1f / (float)Math.Sqrt(dx * dx + dy * dy + dz * dz), up = dy * away;
                float low = up * 9f, bright = light.Stars * s.Glow * (low > 1f ? 1f : low);     // (dimmer low down, in the haze)
                if (bright < 0.003f) continue;

                // how much brighter than the sky behind it the screen is to show it
                float sr, sg, sb, tr, tg, tb;
                light.Above(dx * away, up, dz * away, out sr, out sg, out sb);
                Tint(s.Warmth, out tr, out tg, out tb);
                float r = sr + bright * tr, g = sg + bright * tg, b = sb + bright * tb;
                Film.Grade(light, ref r, ref g, ref b);
                Film.Grade(light, ref sr, ref sg, ref sb);
                r = (Film.Curve[Film.Slot(r)] - Film.Curve[Film.Slot(sr)]) * (1f / 255f);
                g = (Film.Curve[Film.Slot(g)] - Film.Curve[Film.Slot(sg)]) * (1f / 255f);
                b = (Film.Curve[Film.Slot(b)] - Film.Curve[Film.Slot(sb)]) * (1f / 255f);
                if (r < 0f) r = 0f;
                if (g < 0f) g = 0f;
                if (b < 0f) b = 0f;
                float most = r > g ? (r > b ? r : b) : (g > b ? g : b);
                if (most < 0.004f) continue;

                // its sides, as they lie in the picture
                float ex = dx + s.UA * ax + s.UP * px, ey = dy + s.UA * ay + s.UP * py, ez = dz + s.UA * az + s.UP * pz;
                float far = ey * view.LookY + ez * view.LookZ;
                if (far <= 0.02f) continue;
                Seen seen = new Seen();
                seen.X = x; seen.Y = y;
                seen.UX = halfW + ex / far * kx - x; seen.UY = halfH - (ey * view.UpY + ez * view.UpZ) / far * ky - y;
                ex = dx + s.VP * px + s.VC * cx; ey = dy + s.VP * py + s.VC * cy; ez = dz + s.VP * pz + s.VC * cz;
                far = ey * view.LookY + ez * view.LookZ;
                if (far <= 0.02f) continue;
                seen.VX = halfW + ex / far * kx - x; seen.VY = halfH - (ey * view.UpY + ez * view.UpZ) / far * ky - y;
                seen.R = r; seen.G = g; seen.B = b;
                seen.Halo = 0.06f * s.Size * most * most;
                into[n++] = seen;
            }
            return n;
        }

        /// How much of a dot of the picture a star takes up: 0 none of it .. 1 all.
        public static float Cover(ref Seen s, int x, int y)
        {
            float det = s.UX * s.VY - s.UY * s.VX;
            if (det > -1e-6f && det < 1e-6f) return 0f;
            float inv = 1f / det;
            int inside = 0;
            for (int j = 0; j < 4; j++)
                for (int i = 0; i < 4; i++)
                {
                    float qx = x + (i + 0.5f) * 0.25f - s.X, qy = y + (j + 0.5f) * 0.25f - s.Y;
                    float u = (qx * s.VY - qy * s.VX) * inv, v = (qy * s.UX - qx * s.UY) * inv;
                    if (u >= -1f && u <= 1f && v >= -1f && v <= 1f) inside++;
                }
            return inside * (1f / 16f);
        }

        /// How the glow round a star falls off: 1 at the star's middle, nothing where the glow ends. (`q`:
        /// how far from the middle, as a share of how far the glow reaches, times itself.)
        static float Fall(float q) { return q >= 1f ? 0f : (float)Math.Exp(-3.4f * q) * (1f - q); }

        /// A picture of the glow round a star, HaloSize dots each way, for a graphics card to draw: four
        /// bytes a dot, all light and no cover, so that drawn over a picture it adds its light to it.
        public static byte[] HaloDots()
        {
            byte[] dots = new byte[HaloSize * HaloSize * 4];
            float half = HaloSize * 0.5f;
            for (int y = 0; y < HaloSize; y++)
                for (int x = 0; x < HaloSize; x++)
                {
                    float qx = (x + 0.5f - half) / half, qy = (y + 0.5f - half) / half, v = 255f * Fall(qx * qx + qy * qy);
                    int i = (y * HaloSize + x) * 4;
                    dots[i] = (byte)(v * HaloB + 0.5f); dots[i + 1] = (byte)(v * HaloG + 0.5f); dots[i + 2] = (byte)(v * HaloR + 0.5f);
                }
            return dots;
        }

        /// Adds the stars to a picture that has been put together from layers and their clouds (three bytes
        /// a dot: blue, green, red; `stride` bytes a row), the sky turned as it is at `moment`.
        public static void Draw(Layers of, double moment, byte* dots, int stride, Clear through)
        {
            if (!of.Starry) return;
            Seen[] seen = new Seen[Most];
            int count = Place(of, moment, seen), width = of.Width, height = of.Height;
            float reach = HaloWide * height, wide = 1f / (reach * reach);
            for (int n = 0; n < count; n++)
            {
                Seen s = seen[n];
                bool glows = s.Halo >= HaloLeast;
                float rx = (s.UX < 0f ? -s.UX : s.UX) + (s.VX < 0f ? -s.VX : s.VX) + 1f, ry = (s.UY < 0f ? -s.UY : s.UY) + (s.VY < 0f ? -s.VY : s.VY) + 1f;
                if (glows && reach > rx) rx = reach;
                if (glows && reach > ry) ry = reach;
                int x0 = (int)Math.Floor(s.X - rx), y0 = (int)Math.Floor(s.Y - ry), x1 = (int)Math.Ceiling(s.X + rx) + 1, y1 = (int)Math.Ceiling(s.Y + ry) + 1;
                if (x0 < 0) x0 = 0;
                if (y0 < 0) y0 = 0;
                if (x1 > width) x1 = width;
                if (y1 > height) y1 = height;
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        float core = Cover(ref s, x, y), halo = 0f;
                        if (glows)
                        {
                            float qx = x + 0.5f - s.X, qy = y + 0.5f - s.Y;
                            halo = s.Halo * Fall((qx * qx + qy * qy) * wide);
                        }
                        if (core <= 0f && halo < 0.002f) continue;
                        byte* f = of.Front + ((long)y * width + x) * 4, k = of.Back + ((long)y * width + x) * 4;
                        float shows = (255 - f[3]) * (255 - k[3]) * (1f / 65025f);
                        if (shows <= 0f) continue;
                        shows *= through(x, y) * 255f;
                        byte* p = dots + (long)y * stride + x * 3;
                        float b = p[0] + shows * (core * s.B + halo * HaloB) + 0.5f, g = p[1] + shows * (core * s.G + halo * HaloG) + 0.5f, r = p[2] + shows * (core * s.R + halo * HaloR) + 0.5f;
                        p[0] = b >= 255f ? (byte)255 : (byte)b; p[1] = g >= 255f ? (byte)255 : (byte)g; p[2] = r >= 255f ? (byte)255 : (byte)r;
                    }
            }
        }
    }
}
