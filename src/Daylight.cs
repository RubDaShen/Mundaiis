using System;

namespace Mundaiis
{
    /// The light of one moment of the day over the living wallpaper's land: where the sun and the moon are, how
    /// bright their light is and what colour, the colours of the sky and of the haze in the air, and how the
    /// picture is taken (how much light is let in, how rich the colours come out).
    ///
    /// The day is a plain one, the same all year, and its hours are those of a world of blocks: the sun is
    /// up from about a quarter past five in the morning till a quarter to seven in the evening. Which way
    /// the sun and the moon go across the sky is the person's to choose (the menu's "Path of the sun and
    /// moon"), one of three courses:
    ///
    /// Across: in an arch across the picture. The sun comes up at one side of the picture, stands highest
    /// in the middle, a little under the picture's top, and goes down at the other side; and the moon
    /// follows it the same way half a day later, so that whichever of them is up is in the picture. They
    /// come up at the side where the land's east is (see Blockland.Sunrise). The light keeps the colours of
    /// the hour, as if the sun climbed as high as it does on the other two courses.
    ///
    /// Overhead: as in a world of blocks. Up in the land's east, straight overhead at noon, down in the
    /// west; and the moon straight across the sky from the sun.
    ///
    /// Ahead: up straight ahead of the eye, in the middle of the picture (over the meadow, the app's own
    /// land: through the pass between the mountains), straight up from there to overhead at noon, and
    /// down behind the eye; and the moon straight across the sky from the sun, so that it too comes up in
    /// the middle of the picture, as the sun goes down.
    internal sealed class Daylight
    {
        /// The courses the sun and the moon can take (see above).
        public const int Across = 0, Overhead = 1, Ahead = 2;

        const float Rad = 0.0174532925f;
        const float Aim = 3.5f * Rad;                // on the course Ahead, over a land that does not say where its east is (the meadow): how far right of straight ahead the sun comes up (there: in the pass)
        const float Crest = 21.2f;                   // on the course Across: how far above the middle of the picture the sun stands at noon, in degrees (a little under the picture's top)
        const float Aside = 34f * Rad;               // ...and how far to either side of straight ahead it comes up and goes down (just inside the picture)
        const float FillMore = 0.6f;                 // ...and how much more the sky's own light counts for there by day (see below)
        /// Far-off hills ring the land, this far away (how high they stand is the land's to say: see
        /// Blockland.RidgeTop): a sun or moon lower than them lights only what stands above their shadow, the
        /// mountain tops.
        public const float RidgeAway = 700f;
        public const float CloudPace = 60f;          // how many blocks an hour the clouds drift
        /// The mist of early morning lies low (at the land's Blockland.MistFloor), and thins to about a
        /// third this many blocks up.
        public const float MistDeep = 11f;

        public readonly int Course;                          // which course the sun and the moon take: Across, Overhead or Ahead
        public readonly int Sunrise;                         // where the sun comes up over this land (see Blockland.Sunrise)
        public readonly float Tilt;                          // how far up from level the land's eye looks, in degrees (see Blockland.Tilt)
        public readonly float RiseX, RiseZ;                  // along the ground, toward the side the sun comes up on (on the courses Overhead and Ahead: toward sunrise)
        public readonly float NoonX, NoonY, NoonZ;           // square to that and to the line below (on those two: toward the noon sun, straight up)
        public readonly float AxisX, AxisY, AxisZ;           // the line the whole sky turns about

        public readonly float Hour;
        public readonly float SunX, SunY, SunZ;              // toward the sun
        public readonly float MoonX, MoonY, MoonZ;           // toward the moon
        public readonly float Height;                        // how high the sun counts as standing, for the colours of the hour: 1 overhead, 0 on the horizon, below 0 under it
        public readonly float WheelX, WheelY, WheelZ;        // how far the sky has turned: where a star now is that was where Rise points when the sun came up
        public readonly float PathX, PathY, PathZ;           // ...and the way that star is travelling
        public readonly float LevelX, LevelZ, UprightX, UprightY, UprightZ;   // level and upright as seen looking at whichever of the two lights the land (see Key)
        public readonly float FlatX, FlatZ;                  // toward the sun along the ground
        public readonly float KeyX, KeyY, KeyZ, KeyFlat;     // toward whichever of the two lights the land now
        public readonly bool Moonlit;                        // ...and whether that is the moon
        public readonly float KeyR, KeyG, KeyB;              // its light
        public readonly float AmbR, AmbG, AmbB;              // the sky's own light, on a face looking straight up
        public readonly float BounceR, BounceG, BounceB;     // light thrown back up by the lit ground, onto walls and undersides
        public readonly float WarmR, WarmG, WarmB;           // the glow of the horizon under a low sun, on faces turned toward it
        public readonly float UnderR, UnderG, UnderB;        // a sun on or under the horizon, lighting the clouds from below
        public readonly float DiscR, DiscG, DiscB;           // the colour of the sun itself
        public readonly float ShaftR, ShaftG, ShaftB;        // the colour and strength of the sun's (or moon's) rays in the air
        public readonly float Stars;                         // how much the stars show, 0..1
        public readonly float Lamps;                         // how much the lamp and the windows are lit, 0..1
        public readonly float Drift;                         // how far the clouds have drifted, in blocks
        public readonly float CloudAir, CloudSun;            // how much of the sky's light, and of the sun's or moon's, the clouds show
        public readonly float CloudDim;                      // how much of the sun a cloud's shadow takes away
        public readonly float Thin;                          // one over how many blocks off things have mostly faded into the distance (see LandPainter.Fade)
        public readonly float MistThick;                     // how thick the trace of mist over the low ground is
        public readonly float Exposure;                      // how much light the picture is taken with
        public readonly float Rich;                          // how rich its colours are (1 as they are)
        public readonly float Dark;                          // how far it is night, 0..1: in the dark, colours fade toward blue
        public readonly float Glow;                          // how strongly very bright things spread a glow round themselves
        readonly float zenR, zenG, zenB, horR, horG, horB, tintR, tintG, tintB, glareR, glareG, glareB, low, halo, moonHalo, sunFlat;

        /// The light at an hour of the day (0 to 24), with the clouds drifted that many blocks: for asking
        /// what hour of the day it is like (see Changing), which is the same for every land and course.
        public Daylight(double hour, double drift) : this(hour, drift, 0, 0f, Across) { }

        /// The same light with the clouds drifted another way.
        public Daylight Drifted(double drift) { return new Daylight(Hour, drift, Sunrise, Tilt, Course); }

        /// The light at an hour of the day (0 to 24) over a land where the sun comes up `sunrise` way (see
        /// Blockland.Sunrise) and whose eye looks `tilt` degrees up from level, with the sun and the moon on
        /// `course` (Across, Overhead or Ahead) and the clouds drifted that many blocks.
        public Daylight(double hour, double drift, int sunrise, float tilt, int course)
        {
            Sunrise = sunrise; Tilt = tilt; Course = course == Overhead || course == Ahead ? course : Across;
            // The sun goes round a circle in the sky, and the moon half a day behind it: `reach` from the
            // circle's middle, and `from` round it already as it comes over the horizon. On the courses
            // Overhead and Ahead the circle is the widest there is, right round the sky and straight overhead.
            bool arch = Course == Across;
            double reach = Math.PI * 0.5, from = 0.0;
            float midY = 0f, midZ = 0f;
            if (arch)
            {
                // An arch across the picture. The circle's middle is straight ahead, about on the horizon,
                // and what of the circle is over the horizon is in the picture: its top a little under the
                // picture's, its ends just inside the picture's sides.
                double crest = (tilt + Crest) * Rad;
                crest = crest < 18.0 * Rad ? 18.0 * Rad : (crest > 55.0 * Rad ? 55.0 * Rad : crest);
                double dip = Math.Atan((Math.Cos(crest) - Math.Cos(Aside)) / Math.Sin(crest));
                reach = crest + dip;
                from = Math.Asin(Math.Tan(dip) / Math.Tan(reach));
                RiseX = sunrise == 4 ? -1f : 1f; RiseZ = 0f;        // (up at the side where east is; at the right if east is ahead or behind, or the land does not say)
                NoonX = 0f; NoonY = (float)Math.Cos(dip); NoonZ = (float)Math.Sin(dip);
                midY = -(float)Math.Sin(dip); midZ = (float)Math.Cos(dip);
            }
            else if (Course == Overhead)
            {
                // up in the east (at the right, if the land does not say where its east is)
                RiseX = sunrise == 4 ? -1f : (sunrise == 1 || sunrise == 3 ? 0f : 1f);
                RiseZ = sunrise == 1 ? 1f : (sunrise == 3 ? -1f : 0f);
                NoonX = 0f; NoonY = 1f; NoonZ = 0f;
            }
            else
            {
                // up straight ahead
                float aim = sunrise == 0 ? Aim : 0f;
                RiseX = (float)Math.Sin(aim); RiseZ = (float)Math.Cos(aim);
                NoonX = 0f; NoonY = 1f; NoonZ = 0f;
            }
            AxisX = -RiseZ * NoonY; AxisY = RiseZ * NoonX - RiseX * NoonZ; AxisZ = RiseX * NoonY;

            Hour = (float)(hour - Math.Floor(hour / 24.0) * 24.0);
            Drift = (float)(drift - Math.Floor(drift / CloudsRepeat) * CloudsRepeat);
            // How far round its path the sun is, counted from where it comes up. The hours are those of a
            // world of blocks: its sun does not go round quite evenly, so that it is a little way up already
            // at six in the morning, and still up at six in the evening.
            double part = (Hour - 12.0) / 24.0;
            part -= Math.Floor(part);
            double round = part + ((1.0 - (Math.Cos(part * Math.PI) + 1.0) * 0.5) - part) / 3.0;
            double turn = (round - 0.75) * (2.0 * Math.PI);
            double sunAt = Along(turn, from), moonAt = Along(turn + Math.PI, from);
            float wide = (float)Math.Sin(reach), mid = (float)Math.Cos(reach);
            float cs = (float)Math.Cos(sunAt), sn = (float)Math.Sin(sunAt);
            WheelX = cs * RiseX + sn * NoonX; WheelY = sn * NoonY; WheelZ = cs * RiseZ + sn * NoonZ;
            PathX = -sn * RiseX + cs * NoonX; PathY = cs * NoonY; PathZ = -sn * RiseZ + cs * NoonZ;
            SunX = wide * WheelX; SunY = mid * midY + wide * WheelY; SunZ = mid * midZ + wide * WheelZ;
            cs = (float)Math.Cos(moonAt); sn = (float)Math.Sin(moonAt);
            MoonX = wide * (cs * RiseX + sn * NoonX); MoonY = mid * midY + wide * sn * NoonY; MoonZ = mid * midZ + wide * (cs * RiseZ + sn * NoonZ);
            float flat = (float)Math.Sqrt(SunX * SunX + SunZ * SunZ);
            sunFlat = flat;
            if (flat > 1e-4f) { FlatX = SunX / flat; FlatZ = SunZ / flat; }
            else { FlatX = RiseX; FlatZ = RiseZ; }           // (straight overhead, or straight underfoot)

            // How high the sun stands, for the colours of the hour: 1 overhead, 0 on the horizon, below 0 under
            // it. (On the course Across: as high as it would stand by now on the other two.)
            float h = arch ? (float)Math.Sin(turn) : SunY;
            Height = h;
            float day = h > 0f ? Grain.Smooth(0f, 0.34f, h) : 0f, night = h < 0f ? Grain.Smooth(0f, -0.24f, h) : 0f;
            // (the sky and its light have one more look between the horizon's and the day's: a low sun's, about
            // a hand's breadth up, which is where the sun stands at six in the morning and in the evening)
            float golden = h > 0f ? Grain.Smooth(0f, LowSun, h) : 0f, full = h > LowSun ? Grain.Smooth(LowSun, 0.52f, h) : 0f;

            // the sky: overhead, and down at the horizon (the side away from a low sun; its own side glows, see Above)
            zenR = Keyed(h, golden, full, night, L(6), L(34), L(84), L(30)); zenG = Keyed(h, golden, full, night, L(11), L(46), L(88), L(96)); zenB = Keyed(h, golden, full, night, L(30), L(110), L(140), L(226));
            horR = Keyed(h, golden, full, night, L(30), L(128), L(240), L(146)); horG = Keyed(h, golden, full, night, L(42), L(116), L(206), L(198)); horB = Keyed(h, golden, full, night, L(72), L(158), L(184), L(248));
            low = 0.85f * (h >= 0f ? 1f - Grain.Smooth(0.05f, 0.42f, h) : 1f - Grain.Smooth(0f, 0.18f, -h));
            halo = Grain.Smooth(-0.10f, -0.02f, h) * (0.35f + 0.65f * day);
            Stars = h < 0f ? Grain.Smooth(0f, -0.22f, h) : 0f;
            moonHalo = Stars;
            Lamps = Grain.Smooth(0.08f, -0.05f, h);
            float high = Grain.Smooth(0f, 0.28f, h);
            DiscR = 3.2f + 4.8f * high; DiscG = 0.50f + 6.9f * high; DiscB = 0.05f + 5.55f * high;        // red on the horizon, white-hot high up
            glareR = 1f - 0.10f * high; glareG = 0.34f + 0.48f * high; glareB = 0.07f + 0.55f * high;     // the glare round it, and its rays

            float up = Grain.Smooth(-0.02f, 0.035f, SunY);   // how much of the sun has cleared the horizon
            if (up > 0.003f)
            {
                // Sunlight, after its way through the air: the lower the sun, the more air, and air takes the
                // blue out first, then the green. So it is warm white from high up, gold, then red, as it sinks.
                float hh = h > 0f ? h : 0f;
                float air = 1f / (hh + 0.025f * (float)Math.Exp(-11f * hh));         // 1 from straight overhead .. 40 from the horizon
                KeyX = SunX; KeyY = SunY; KeyZ = SunZ;
                KeyR = 1.42f * up * (float)Math.Exp(-0.040f * air); KeyG = 1.35f * up * (float)Math.Exp(-0.118f * air); KeyB = 1.21f * up * (float)Math.Exp(-0.225f * air);
                float rays = up * (0.15f + 0.35f * (1f - Grain.Smooth(0.03f, 0.30f, h)));     // (strongest with the sun low)
                if (Course != Overhead) rays *= 0.65f;       // (fainter where the sun is in the picture, all day or as it comes up: they are a veil over it, too)
                ShaftR = rays * glareR; ShaftG = rays * glareG; ShaftB = rays * glareB;
            }
            else
            {
                // moonlight: faint and blue
                float t = Grain.Smooth(0.03f, 0.2f, -h);
                KeyX = MoonX; KeyY = MoonY; KeyZ = MoonZ;
                KeyR = MoonR * t; KeyG = MoonG * t; KeyB = MoonB * t;
                Moonlit = true;
                // (its rays in the air: faint, and none where it crosses the picture, or the night would be grey with them)
                float beams = arch ? 0f : 0.35f * t;
                ShaftR = 0.05f * beams; ShaftG = 0.075f * beams; ShaftB = 0.12f * beams;
            }
            KeyFlat = (float)Math.Sqrt(KeyX * KeyX + KeyZ * KeyZ);
            float kx = KeyFlat > 1e-4f ? KeyX / KeyFlat : RiseX, kz = KeyFlat > 1e-4f ? KeyZ / KeyFlat : RiseZ;
            LevelX = kz; LevelZ = -kx;
            UprightX = -KeyY * kx; UprightY = KeyFlat; UprightZ = -KeyY * kz;

            // The sky's own light: blue by day, so that whatever the sun does not reach lies in blue shadow;
            // much dimmer under a low sun, so that what its light does not reach is dark against it; dimmer
            // still and violet as the sun crosses the horizon; and next to none at night, which is dark.
            AmbR = Keyed(h, golden, full, night, NightR, DuskR, 0.135f, 0.240f); AmbG = Keyed(h, golden, full, night, NightG, DuskG, 0.138f, 0.335f); AmbB = Keyed(h, golden, full, night, NightB, DuskB, 0.170f, 0.530f);
            if (arch)
            {
                // The arch keeps the sun ahead of the eye, so most of what the picture shows is turned away
                // from it. The sky's own light counts for more there by day, as it does in a picture taken
                // toward the sun so as to show what lies in shadow.
                float fill = 1f + FillMore * day;
                AmbR *= fill; AmbG *= fill; AmbB *= fill;
            }
            // Sunlit ground throws some of its light back up, warm and a little green, onto walls and the undersides of things.
            float ground = KeyY > 0f ? KeyY : 0f;
            BounceR = KeyR * ground * 0.17f; BounceG = KeyG * ground * 0.20f; BounceB = KeyB * ground * 0.10f;
            float glowing = low * Grain.Smooth(-0.08f, 0.06f, h);       // (it is gone soon after the sun is)
            WarmR = glowing * 0.30f; WarmG = glowing * 0.13f; WarmB = glowing * 0.04f;
            float under = Grain.Smooth(-0.14f, -0.01f, h) * (1f - Grain.Smooth(0.04f, 0.24f, h)), gold = Grain.Smooth(-0.10f, 0.08f, h);
            UnderR = under * (0.62f + 0.53f * gold); UnderG = under * (0.22f + 0.38f * gold); UnderB = under * (0.30f - 0.08f * gold);

            CloudAir = Keyed(h, day, night, 0.75f, 1.2f, 1.5f);
            CloudSun = Keyed(h, day, night, 0.5f, 0.6f, 0.6f);
            CloudDim = 0.55f;

            // the air: clear. Only what is far off fades into the sky's colour (see LandPainter.Fade), a little
            // sooner about sunrise and sunset than by day; and no more than a trace of mist lies over the low
            // ground.
            Thin = 1f / Keyed(h, day, night, 330f, 300f, 360f);
            MistThick = 0.00012f;
            tintR = Keyed(h, day, night, 1f, 1f, 0.80f); tintG = Keyed(h, day, night, 1f, 1f, 0.90f); tintB = 1f;

            Exposure = 1f;
            Rich = Keyed(h, day, night, 1f, 1.14f, 1.10f);
            Dark = Grain.Smooth(0.02f, -0.2f, h);
            Glow = Keyed(h, day, night, 1f, 0.8f, 0.5f);
        }

        /// Whether the light is changing fast just now: the sun is near the horizon, coming up or going down.
        public bool Changing { get { return Height > -0.2f && Height < 0.2f; } }

        /// The clouds are a pattern this many cells across (each CloudSize blocks), which then comes round again.
        public const int CloudsAcross = 256;
        public const float CloudSize = 12f;
        const double CloudsRepeat = CloudsAcross * CloudSize;

        /// The light right now, by the computer's clock.
        public static Daylight Now(int sunrise, float tilt, int course)
        {
            DateTime now = DateTime.Now;
            return new Daylight(now.TimeOfDay.TotalHours, (now - new DateTime(2026, 1, 1)).TotalHours * CloudPace, sunrise, tilt, course);
        }

        /// How far round its circle the sun is, `turn` of the day after it came up (or the moon, given half
        /// a turn more): evenly from the horizon up and over to the horizon again, then evenly on round
        /// underneath. (`from`: how far round the circle the horizon is.)
        static double Along(double turn, double from)
        {
            turn -= Math.Floor(turn / (2.0 * Math.PI)) * (2.0 * Math.PI);
            return turn <= Math.PI ? from + (Math.PI - 2.0 * from) * turn / Math.PI
                : Math.PI - from + (Math.PI + 2.0 * from) * (turn - Math.PI) / Math.PI;
        }

        static float L(int stored) { return BlockArt.Light(stored); }

        const float LowSun = 0.21f;                  // how high a low sun stands (see `gold` above): as at six in the morning
        const float MoonR = 0.022f, MoonG = 0.036f, MoonB = 0.075f;            // moonlight
        const float NightR = 0.038f, NightG = 0.050f, NightB = 0.080f;         // the night sky's own light
        const float DuskR = 0.032f, DuskG = 0.034f, DuskB = 0.054f;            // ...and the sky's as the sun crosses the horizon

        /// A colour for now, out of what it is at night, as the sun crosses the horizon, under a low sun, and by day.
        static float Keyed(float h, float gold, float full, float night, float atNight, float atHorizon, float lowSun, float byDay)
        {
            if (h < 0f) return atHorizon + (atNight - atHorizon) * night;
            float v = atHorizon + (lowSun - atHorizon) * gold;
            return v + (byDay - v) * full;
        }

        /// A colour for now, out of what it is at night, as the sun crosses the horizon, and by day.
        static float Keyed(float h, float day, float night, float atNight, float atHorizon, float byDay)
        {
            return h >= 0f ? atHorizon + (byDay - atHorizon) * day : atHorizon + (atNight - atHorizon) * night;
        }

        /// The colour of the empty sky in a direction: deep blue overhead, paler toward the horizon; under a
        /// low sun gold and fire on its side of the sky and a band of rose on the far side; and a glare round
        /// the sun and the moon. (The sun, moon, stars and clouds themselves are LandPainter's to draw.)
        public void Above(float dx, float dy, float dz, out float r, out float g, out float b)
        {
            float e = dy > 0f ? 1f - dy : 1f;
            float e2 = e * e, e3 = e2 * e;
            r = zenR + (horR - zenR) * e3; g = zenG + (horG - zenG) * e3; b = zenB + (horB - zenB) * e3;
            if (low > 0.004f)
            {
                float flat = (float)Math.Sqrt(dx * dx + dz * dz);
                float side = flat > 1e-5f ? 0.5f + 0.5f * (dx * FlatX + dz * FlatZ) / flat : 0.5f;
                // the sun's side: gold spreading up the sky, over a band of fire along the horizon
                float wash = 0.55f * low * side * side * e3, fire = low * side * side * side * e3 * e3 * e2;
                r += wash + fire; g += 0.56f * wash + 0.26f * fire; b += 0.20f * wash + 0.04f * fire;
                // the far side: a band of rose a little way up
                float x = (dy > 0f ? dy : 0f) * (1f / 0.14f), far = 1f - side;
                float rose = 0.5f * low * far * far * x * x * (float)Math.Exp(2f - 2f * x);
                r += 0.55f * rose; g += 0.20f * rose; b += 0.30f * rose;
            }
            float toSun = dx * SunX + dy * SunY + dz * SunZ;
            if (toSun > 0f && halo > 0f)
            {
                // the glare round the sun: wide and faint, then closer in and brighter
                float p8 = toSun * toSun; p8 *= p8; p8 *= p8;
                float p64 = p8 * p8; p64 *= p64; p64 *= p64;
                float p512 = p64 * p64; p512 *= p512; p512 *= p512;
                float k = halo * (0.09f * p8 + 0.22f * p64 + 0.60f * p512);
                r += k * glareR; g += k * glareG; b += k * glareB;
            }
            float toMoon = moonHalo > 0f ? dx * MoonX + dy * MoonY + dz * MoonZ : 0f;
            if (toMoon > 0.5f)
            {
                float p = toMoon * toMoon; p *= p; p *= p; p *= p; p *= p;
                float q = p * p; q *= q; q *= q; q *= q;
                float k = moonHalo * (0.010f * p + 0.055f * q);
                r += 0.80f * k; g += 0.95f * k; b += 1.30f * k;
            }
        }

        /// The colour far-off things fade into, looking that way along the ground: nearly the sky's at the
        /// horizon there, a touch bluer by day, which is what turns far mountains blue.
        public void Haze(float dx, float dz, out float r, out float g, out float b)
        {
            r = horR; g = horG; b = horB;
            float flat = (float)Math.Sqrt(dx * dx + dz * dz);
            float c = flat > 1e-5f ? (dx * FlatX + dz * FlatZ) / flat : 0f;
            if (low > 0.004f)
            {
                float side = 0.5f + 0.5f * c;
                float wash = 0.55f * low * side * side, fire = 0.45f * low * side * side * side;
                r += wash + fire; g += 0.56f * wash + 0.26f * fire; b += 0.20f * wash + 0.04f * fire;
            }
            r *= tintR; g *= tintG; b *= tintB;
            float toSun = c * sunFlat;
            if (toSun > 0f && halo > 0f)
            {
                float p8 = toSun * toSun; p8 *= p8; p8 *= p8;
                float p64 = p8 * p8; p64 *= p64; p64 *= p64;
                float k = halo * (0.09f * p8 + 0.12f * p64);
                r += k * glareR; g += k * glareG; b += k * glareB;
            }
        }
    }
}
