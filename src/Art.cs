using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace Mundaiis
{
    internal static class MathX
    {
        public static float Clamp(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }
        public static float Clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }
        public static float Lerp(float a, float b, float t) { return a + (b - a) * t; }

        public static float SmoothStep(float e0, float e1, float x)
        {
            float t = Clamp01((x - e0) / (e1 - e0));
            return t * t * (3f - 2f * t);
        }

        /// Packs premultiplied colour channels (0..1) into a BGRA pixel.
        public static uint Pack(float r, float g, float b, float a)
        {
            if (a <= 0f) return 0u;
            if (a > 1f) a = 1f;
            r = Clamp(r, 0f, a); g = Clamp(g, 0f, a); b = Clamp(b, 0f, a);
            return ((uint)(a * 255f + 0.5f) << 24) | ((uint)(r * 255f + 0.5f) << 16)
                 | ((uint)(g * 255f + 0.5f) << 8) | (uint)(b * 255f + 0.5f);
        }

        public static float Hash01(int x, int seed)
        {
            unchecked
            {
                uint h = (uint)x * 374761393u + (uint)seed * 668265263u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / 16777216f;
            }
        }
    }

    /// One texture holding pre-drawn snowflakes at many sizes, plus a twinkle.
    internal sealed class SpriteAtlas
    {
        public const int Buckets = 40;            // pre-drawn flakes from 0.5 up to about 20 pixels in radius
        const float R0 = 0.5f, Step = 1.1f;
        static readonly double LogStep = Math.Log(Step);

        public readonly float[] Radius = new float[Buckets];
        public readonly int[] CellX = new int[Buckets];
        public readonly int[] CellSize = new int[Buckets];
        public readonly int SparkleX, SparkleSize, Width, Height;
        public readonly uint[] Pixels;

        public SpriteAtlas(float scale)
        {
            int x = 1, tallest = 0;
            for (int b = 0; b < Buckets; b++)
            {
                float r = R0 * (float)Math.Pow(Step, b);
                int size = (int)Math.Ceiling(2f * (1.6f * r + 2.5f)) + 2;
                Radius[b] = r;
                CellX[b] = x;
                CellSize[b] = size;
                x += size + 2;
                tallest = Math.Max(tallest, size);
            }
            SparkleSize = ((int)Math.Ceiling(11f * scale)) | 1;
            SparkleX = x;
            x += SparkleSize + 2;
            tallest = Math.Max(tallest, SparkleSize);
            Width = x;
            Height = tallest + 2;
            Pixels = new uint[Width * Height];
            for (int b = 0; b < Buckets; b++) DrawFlake(CellX[b], CellSize[b], Radius[b]);
            DrawSparkle(SparkleX, SparkleSize);
        }

        public int BucketFor(float r)
        {
            int b = (int)Math.Round(Math.Log(Math.Max(r, R0) / R0) / LogStep);
            return b < 0 ? 0 : (b >= Buckets ? Buckets - 1 : b);
        }

        void DrawFlake(int x0, int size, float radius)
        {
            float c = size * 0.5f;
            float soft = Math.Max(0.85f, radius * 0.35f);
            float glowSigma = radius * 0.9f + 0.5f;
            float sx = 0.25f * radius + 0.35f, sy = 0.45f * radius + 0.55f;
            float shadowA = 0.16f * Math.Min(1f, radius / 1.4f);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f - c, py = y + 0.5f - c;
                    float d = (float)Math.Sqrt(px * px + py * py);
                    float core = MathX.Clamp01((radius - d) / soft + 0.5f);
                    float glow = 0.2f * (float)Math.Exp(-(d * d) / (2f * glowSigma * glowSigma));
                    float qx = px - sx, qy = py - sy;
                    float ds = (float)Math.Sqrt(qx * qx + qy * qy);
                    float sh = shadowA * MathX.Clamp01((radius + 0.3f - ds) / (soft * 1.6f) + 0.5f);

                    // premultiplied "over": a faint cool shadow, a soft glow, then the flake
                    float a = sh, r = 0.10f * sh, g = 0.14f * sh, bl = 0.22f * sh;
                    r = glow + r * (1f - glow); g = glow + g * (1f - glow); bl = glow + bl * (1f - glow); a = glow + a * (1f - glow);
                    r = 0.97f * core + r * (1f - core); g = 0.985f * core + g * (1f - core); bl = core + bl * (1f - core); a = core + a * (1f - core);
                    Pixels[(1 + y) * Width + x0 + x] = MathX.Pack(r, g, bl, a);
                }
            }
        }

        void DrawSparkle(int x0, int size)
        {
            float c = size * 0.5f, arm = c - 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f - c, py = y + 0.5f - c;
                    float ax = Math.Abs(px), ay = Math.Abs(py);
                    float armH = (float)(Math.Exp(-ay * ay / (2 * 0.45 * 0.45)) * Math.Pow(Math.Max(0, 1 - ax / arm), 1.6));
                    float armV = (float)(Math.Exp(-ax * ax / (2 * 0.45 * 0.45)) * Math.Pow(Math.Max(0, 1 - ay / arm), 1.6));
                    float core = (float)Math.Exp(-(px * px + py * py) / 2.0);
                    float arms = Math.Max(armH, armV);
                    float a = MathX.Clamp01(arms * 0.95f + core * 0.9f);
                    float white = core / (core + arms + 1e-4f);
                    float r = MathX.Lerp(0.72f, 1f, white), g = MathX.Lerp(0.88f, 1f, white);
                    Pixels[(1 + y) * Width + x0 + x] = MathX.Pack(r * a, g * a, a, a);
                }
            }
        }
    }

    /// The snowflake badge used for the tray icon and the .exe icon.
    internal static class IconArt
    {
        public static Bitmap Draw(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                float s = size;
                var disc = new RectangleF(s * 0.03f, s * 0.03f, s * 0.94f, s * 0.94f);
                using (var bg = new LinearGradientBrush(disc, Color.FromArgb(255, 92, 186, 255), Color.FromArgb(255, 22, 96, 186), 90f))
                    g.FillEllipse(bg, disc);
                float cx = s / 2f, cy = s / 2f, R = s * 0.36f;
                using (var pen = new Pen(Color.White, Math.Max(1.2f, s * 0.075f)))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    for (int k = 0; k < 6; k++)
                    {
                        double a = Math.PI / 2 + k * Math.PI / 3;
                        float ex = cx + (float)Math.Cos(a) * R, ey = cy - (float)Math.Sin(a) * R;
                        g.DrawLine(pen, cx, cy, ex, ey);
                        if (size < 20) continue;
                        float bx = cx + (float)Math.Cos(a) * R * 0.58f, by = cy - (float)Math.Sin(a) * R * 0.58f;
                        float len = R * 0.32f;
                        for (int sgn = -1; sgn <= 1; sgn += 2)
                        {
                            double b = a + sgn * Math.PI / 4;
                            g.DrawLine(pen, bx, by, bx + (float)Math.Cos(b) * len, by - (float)Math.Sin(b) * len);
                        }
                    }
                }
            }
            return bmp;
        }

        public static Icon MakeIcon(int size)
        {
            using (Bitmap b = Draw(size))
            {
                IntPtr h = b.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(h)) return (Icon)tmp.Clone();
                }
                finally { Native.DestroyIcon(h); }
            }
        }

        /// Writes a multi-size .ico (PNG-compressed entries) for the build to embed in the .exe.
        public static void WriteIco(string path)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
            var images = new byte[sizes.Length][];
            for (int i = 0; i < sizes.Length; i++)
            {
                using (Bitmap b = Draw(sizes[i]))
                using (var ms = new MemoryStream())
                {
                    b.Save(ms, ImageFormat.Png);
                    images[i] = ms.ToArray();
                }
            }
            using (FileStream fs = File.Create(path))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((short)0);
                w.Write((short)1);
                w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    byte dim = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
                    w.Write(dim); w.Write(dim);
                    w.Write((byte)0); w.Write((byte)0);
                    w.Write((short)1); w.Write((short)32);
                    w.Write(images[i].Length);
                    w.Write(offset);
                    offset += images[i].Length;
                }
                foreach (byte[] img in images) w.Write(img);
            }
        }
    }
}
