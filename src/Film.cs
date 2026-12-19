using System;

namespace Mundaiis
{
    /// How the living wallpaper's pictures are taken: the way from an amount of light to what the screen
    /// stores for it, the same for the land and for its clouds.
    internal static class Film
    {
        public static readonly float[] Curve = new float[32770];        // from an amount of light to what the screen stores for it (0..255)
        public static readonly float[] Bend = new float[32770];         // the first half of that: the light as the screen will show it (0..1)
        public static readonly float[] Stored = new float[8194];        // ...and the second half
        public static readonly float[] Shown = new float[256];          // and back: from what the screen stores to the light it shows
        public static readonly float[] Noise = new float[4096];         // a grain of half a step either way, against bands in smooth skies

        static Film()
        {
            // The screen's curve: a little more contrast than the light itself has, about a middle grey; and
            // from fairly bright on it bends over, so that what is brighter than the screen can show (the sun,
            // a lit window, snow in the sun) keeps some colour rather than going flat white.
            for (int i = 0; i < Curve.Length; i++)
            {
                double x = i / 8192.0;
                double y = 0.18 * Math.Pow(x / 0.18, 1.07);
                if (y > 0.5) y = 0.5 + 0.5 * (1.0 - Math.Exp(-(y - 0.5) / 0.5));
                Bend[i] = (float)y;
                Curve[i] = (float)(255.0 * Encoded(y));
            }
            for (int i = 0; i < Stored.Length; i++) Stored[i] = (float)(255.0 * Encoded(Math.Min(1.0, i / 8192.0)));
            for (int i = 0; i < Shown.Length; i++)
            {
                double c = i / 255.0;
                Shown[i] = (float)(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4));
            }
            for (int i = 0; i < Noise.Length; i++) Noise[i] = Grain.Hash01(i & 63, i >> 6, 901) - 0.5f;
        }

        static double Encoded(double light)
        {
            return light <= 0.0031308 ? 12.92 * light : 1.055 * Math.Pow(light, 1.0 / 2.4) - 0.055;
        }

        /// Where in the curve's table an amount of light is.
        public static int Slot(float light)
        {
            int i = (int)(light * 8192f);
            return i < 0 ? 0 : (i > 32768 ? 32768 : i);
        }

        public static byte Byte(float v) { return (byte)(v <= 0f ? 0 : (v >= 255f ? 255 : (int)(v + 0.5f))); }

        /// A stored colour with more light laid over it, as on a screen: `more` (0 none .. 1 all the way to
        /// white) brightens what is dark and never goes past white. (`n`: a grain, see Noise.)
        public static byte Lit(byte was, float more, float n)
        {
            float light = Shown[was];
            return Byte(Stored[(int)((light + (1f - light) * more) * 8192f)] + n);
        }

        /// The picture's own look, given to every colour before it goes to the screen: how much light the
        /// picture is taken with; colours a little richer, the dull ones most; and at night what is dim
        /// drained toward blue, as the eye sees by moonlight, while what a lamp lights keeps its warmth.
        public static void Grade(Daylight sky, ref float r, ref float g, ref float b)
        {
            float take = sky.Exposure;
            r *= take; g *= take; b *= take;
            float l = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            if (sky.Dark > 0f)
            {
                float v = (l - 0.03f) * 4f;
                float k = sky.Dark * 0.62f * (1f - (v < 0f ? 0f : (v > 1f ? 1f : v)));
                r += (l * 0.62f - r) * k; g += (l * 0.86f - g) * k; b += (l * 1.42f - b) * k;
            }
            if (sky.Rich != 1f)
            {
                float most = r > g ? (r > b ? r : b) : (g > b ? g : b), least = r < g ? (r < b ? r : b) : (g < b ? g : b);
                if (most > 1e-5f)
                {
                    float k = 1f + (sky.Rich - 1f) * (1f - (most - least) / most) * 2f;
                    r = l + (r - l) * k; g = l + (g - l) * k; b = l + (b - l) * k;
                }
            }
        }
    }
}
