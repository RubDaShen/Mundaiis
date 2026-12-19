using System;

namespace Mundaiis
{
    /// The look of the living wallpaper's blocks: a small square picture for each side of each kind of block,
    /// and the shapes of the small things that stand on the ground (tufts, flowers, mushrooms). All of it is drawn here,
    /// from numbers, by Mundaiis itself: none of it is copied or read from anywhere.
    internal sealed class BlockArt
    {
        public const int Kinds = 23;
        public const int Top = 0, Flank = 1, Bottom = 2;             // which side of a block a picture is for
        /// One picture takes this many numbers: itself (16 by 16), then itself shrunk to 8, 4, 2 and 1 across,
        /// four numbers to a dot: red, green, blue, and how much the dot glows at night (or, in a picture of
        /// leaves, whether the dot is a gap between them: see `Gap`).
        public const int SlotSize = (256 + 64 + 16 + 4 + 1) * 4;
        public static readonly int[] LevelAt = { 0, 256 * 4, 320 * 4, 336 * 4, 340 * 4 };

        public readonly float[] Texels = new float[Kinds * 3 * SlotSize];
        public readonly float[] Mean = new float[Kinds * 3 * 3];     // each picture's colour seen from far away
        /// The small things: each is 16 by 16 by 16 little cubes, 0 for none or else which of its colours.
        public readonly byte[] Models = new byte[Blockland.SmallKinds * 4096];
        public readonly float[] Tones = new float[Blockland.SmallKinds * 8 * 3];
        public readonly bool[] Leafy = new bool[Blockland.SmallKinds * 8];   // whether that colour is greenery (it takes the meadow's tint)
        /// Which kinds are rough, natural stuff: their pictures are turned about from block to block so that no
        /// pattern shows across the land.
        public static readonly bool[] Rough = new bool[Kinds];
        /// Which kinds glow of themselves, by day as by night (lava): the rest that glow (a lamp, a window)
        /// are only lit at night.
        public static readonly bool[] Fiery = new bool[Kinds];
        /// The colour each kind glows with (three numbers a kind): a lamp's warm light, unless said otherwise.
        public static readonly float[] Shine = new float[Kinds * 3];
        /// Leaves have gaps between them that can be seen through. A gap has a dark colour of its own in
        /// the picture, which is what shows wherever it is not looked through: this is that colour, for
        /// each kind of leaves (three numbers a kind, as amounts of light), for taking it out again where
        /// it is.
        public static readonly float[] Gap = new float[Kinds * 3];

        static BlockArt()
        {
            int[] rough = { Blockland.Stone, Blockland.Dirt, Blockland.Grass, Blockland.Sand, Blockland.Snow, Blockland.Leaves,
                Blockland.PineLeaves, Blockland.Cobble, Blockland.Path, Blockland.Turf, Blockland.Lava, Blockland.Magma, Blockland.Lichen };
            foreach (int kind in rough) Rough[kind] = true;
            for (int kind = 0; kind < Kinds; kind++) { Shine[kind * 3] = 3.4f; Shine[kind * 3 + 1] = 2.2f; Shine[kind * 3 + 2] = 0.75f; }
            Fiery[Blockland.Lava] = Fiery[Blockland.Magma] = true;
            Shine[Blockland.Lava * 3] = 3.0f; Shine[Blockland.Lava * 3 + 1] = 1.02f; Shine[Blockland.Lava * 3 + 2] = 0.12f;
            Shine[Blockland.Magma * 3] = 2.6f; Shine[Blockland.Magma * 3 + 1] = 0.72f; Shine[Blockland.Magma * 3 + 2] = 0.08f;
            Shine[Blockland.Lichen * 3] = 0.9f; Shine[Blockland.Lichen * 3 + 1] = 1.9f; Shine[Blockland.Lichen * 3 + 2] = 1.6f;
            Gaps(Blockland.Leaves, LeafGap); Gaps(Blockland.PineLeaves, PineGap);
        }

        static void Gaps(int kind, int colour)
        {
            Gap[kind * 3] = Light((colour >> 16) & 255); Gap[kind * 3 + 1] = Light((colour >> 8) & 255); Gap[kind * 3 + 2] = Light(colour & 255);
        }

        public BlockArt()
        {
            All(Blockland.Stone, StoneAt);
            All(Blockland.Dirt, DirtAt);
            Paint(Blockland.Grass, Top, GrassAt, null); Paint(Blockland.Grass, Flank, GrassFlankAt, null); Paint(Blockland.Grass, Bottom, DirtAt, null);
            All(Blockland.Sand, SandAt);
            All(Blockland.Snow, SnowAt);
            Paint(Blockland.Water, Top, WaterAt, null); Paint(Blockland.Water, Flank, WaterfallAt, null); Paint(Blockland.Water, Bottom, WaterAt, null);
            Paint(Blockland.Log, Top, RingsAt, null); Paint(Blockland.Log, Flank, BarkAt, null); Paint(Blockland.Log, Bottom, RingsAt, null);
            All(Blockland.Leaves, LeavesAt, LeavesGapAt);
            Paint(Blockland.PineLog, Top, PineRingsAt, null); Paint(Blockland.PineLog, Flank, PineBarkAt, null); Paint(Blockland.PineLog, Bottom, PineRingsAt, null);
            All(Blockland.PineLeaves, PineLeavesAt, PineGapAt);
            All(Blockland.Planks, PlanksAt);
            All(Blockland.Roof, RoofAt);
            All(Blockland.Cobble, CobbleAt);
            Paint(Blockland.Window, Top, FrameAt, null); Paint(Blockland.Window, Flank, WindowAt, WindowGlow); Paint(Blockland.Window, Bottom, FrameAt, null);
            Paint(Blockland.DoorLow, Top, FrameAt, null); Paint(Blockland.DoorLow, Flank, DoorLowAt, null); Paint(Blockland.DoorLow, Bottom, FrameAt, null);
            Paint(Blockland.DoorHigh, Top, FrameAt, null); Paint(Blockland.DoorHigh, Flank, DoorHighAt, DoorGlow); Paint(Blockland.DoorHigh, Bottom, FrameAt, null);
            Paint(Blockland.Path, Top, PathAt, null); Paint(Blockland.Path, Flank, DirtAt, null); Paint(Blockland.Path, Bottom, DirtAt, null);
            Paint(Blockland.Lamp, Top, LampAt, LampGlow); Paint(Blockland.Lamp, Flank, LampAt, LampGlow); Paint(Blockland.Lamp, Bottom, LampAt, LampGlow);
            Paint(Blockland.Turf, Top, GrassAt, null); Paint(Blockland.Turf, Flank, TurfFlankAt, null); Paint(Blockland.Turf, Bottom, DirtAt, null);
            Paint(Blockland.Lava, Top, LavaAt, LavaGlow); Paint(Blockland.Lava, Flank, LavaAt, LavaGlow); Paint(Blockland.Lava, Bottom, LavaAt, LavaGlow);
            Paint(Blockland.Magma, Top, MagmaAt, MagmaGlow); Paint(Blockland.Magma, Flank, MagmaAt, MagmaGlow); Paint(Blockland.Magma, Bottom, MagmaAt, MagmaGlow);
            Paint(Blockland.Lichen, Top, LichenAt, LichenGlow); Paint(Blockland.Lichen, Flank, LichenAt, LichenGlow); Paint(Blockland.Lichen, Bottom, LichenAt, LichenGlow);
            All(Blockland.Iron, IronAt);
            Shrink();
            SmallThings();
        }

        // ------------------------------------------------------------------ the tools the pictures are drawn with

        static int Rgb(int r, int g, int b) { return (r << 16) | (g << 8) | b; }

        /// A colour made lighter (or, with a number below zero, darker).
        static int Lighter(int colour, int by)
        {
            int r = Math.Max(0, Math.Min(255, ((colour >> 16) & 255) + by));
            int g = Math.Max(0, Math.Min(255, ((colour >> 8) & 255) + by));
            int b = Math.Max(0, Math.Min(255, (colour & 255) + by));
            return Rgb(r, g, b);
        }

        /// From how a screen stores a colour (0..255) to how much light that is (0..1).
        public static float Light(int stored)
        {
            float c = stored / 255f;
            return c <= 0.04045f ? c / 12.92f : (float)Math.Pow((c + 0.055f) / 1.055f, 2.4);
        }

        /// A number from 0 to 1 for a dot, unrelated to its neighbours'.
        static float Speck(int x, int y, int seed) { return Grain.Hash01(x & 15, y & 15, seed); }

        /// Soft blotches, 0 to 1, that carry on unbroken from one edge of the picture round to the other:
        /// `across` of them across and `down` of them down.
        static float Blotch(int x, int y, int across, int down, int seed)
        {
            float fx = (x + 0.5f) * across / 16f, fy = (y + 0.5f) * down / 16f;
            int xi = (int)fx, yi = (int)fy;
            float tx = fx - xi, ty = fy - yi;
            tx = tx * tx * (3f - 2f * tx); ty = ty * ty * (3f - 2f * ty);
            int x1 = (xi + 1) % across, y1 = (yi + 1) % down;
            xi %= across; yi %= down;
            float a = Grain.Hash01(xi, yi, seed), b = Grain.Hash01(x1, yi, seed), c = Grain.Hash01(xi, y1, seed), d = Grain.Hash01(x1, y1, seed);
            return a + (b - a) * tx + (c - a) * ty + (a - b - c + d) * tx * ty;
        }

        /// One of three colours, by where a number falls: flat patches of colour, the way a picture drawn dot
        /// by dot has them.
        static int Three(float n, int dark, int mid, int light) { return n < 0.41f ? dark : (n < 0.6f ? mid : light); }

        void Paint(int kind, int face, Func<int, int, int> colour, Func<int, int, float> glow)
        {
            int at = (kind * 3 + face) * SlotSize;
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    int c = colour(x, y), i = at + (x + y * 16) * 4;
                    Texels[i] = Light((c >> 16) & 255);
                    Texels[i + 1] = Light((c >> 8) & 255);
                    Texels[i + 2] = Light(c & 255);
                    Texels[i + 3] = glow == null ? 0f : glow(x, y);
                }
        }

        void All(int kind, Func<int, int, int> colour) { All(kind, colour, null); }

        /// The same picture on every side. (`gaps`: for leaves, which of its dots are gaps between them, 1, and
        /// which are not, 0.)
        void All(int kind, Func<int, int, int> colour, Func<int, int, float> gaps)
        {
            Paint(kind, Top, colour, gaps); Paint(kind, Flank, colour, gaps); Paint(kind, Bottom, colour, gaps);
        }

        /// Makes each picture's smaller copies (each dot the average of four of the one before), down to the
        /// single dot that is its colour from far away.
        void Shrink()
        {
            for (int slot = 0; slot < Kinds * 3; slot++)
            {
                int at = slot * SlotSize;
                for (int level = 1; level < 5; level++)
                {
                    int size = 16 >> level, from = at + LevelAt[level - 1], to = at + LevelAt[level];
                    for (int y = 0; y < size; y++)
                        for (int x = 0; x < size; x++)
                            for (int k = 0; k < 4; k++)
                            {
                                int i = from + (2 * x + 2 * y * size * 2) * 4 + k;
                                Texels[to + (x + y * size) * 4 + k] = 0.25f * (Texels[i] + Texels[i + 4] + Texels[i + size * 8] + Texels[i + size * 8 + 4]);
                            }
                }
                for (int k = 0; k < 3; k++) Mean[slot * 3 + k] = Texels[at + LevelAt[4] + k];
            }
        }

        // ------------------------------------------------------------------ the pictures (x across, y down from the top)

        static int StoneAt(int x, int y)
        {
            int c = Three(Blotch(x, y, 4, 4, 101), Rgb(106, 107, 112), Rgb(124, 125, 130), Rgb(141, 142, 147));
            float s = Speck(x, y, 102);
            if (s < 0.06f) c = Rgb(90, 91, 97);
            else if (s > 0.95f) c = Rgb(154, 155, 160);
            return c;
        }

        static int DirtAt(int x, int y)
        {
            int c = Three(Blotch(x, y, 5, 5, 111), Rgb(116, 82, 56), Rgb(132, 95, 65), Rgb(146, 107, 75));
            float s = Speck(x, y, 112);
            if (s < 0.07f) c = Rgb(98, 68, 46);
            else if (s > 0.955f) c = Rgb(158, 148, 136);                         // a pebble
            return c;
        }

        static int GrassAt(int x, int y)
        {
            int c = Three(Blotch(x, y, 5, 5, 121), Rgb(84, 148, 56), Rgb(96, 163, 62), Rgb(108, 176, 70));
            float s = Speck(x, y, 122);
            if (s < 0.08f) c = Rgb(72, 132, 50);
            else if (s > 0.93f) c = Rgb(126, 192, 82);
            return c;
        }

        /// The side of a grassy block: earth, with the grass hanging raggedly over its top edge.
        static int GrassFlankAt(int x, int y)
        {
            int deep = 2 + (int)(Speck(x, 0, 131) * 3.4f);
            if (y < deep - 1) return GrassAt(x, y);
            if (y == deep - 1) return Rgb(66, 122, 46);
            return DirtAt(x, y);
        }

        /// The side of a block on a grown-over slope: grass all the way down, a little darker than on top.
        static int TurfFlankAt(int x, int y)
        {
            int c = Three(Blotch(x, y, 5, 5, 125), Rgb(74, 134, 50), Rgb(84, 147, 55), Rgb(95, 160, 62));
            float s = Speck(x, y, 126);
            if (s < 0.12f) c = Rgb(62, 116, 44);
            else if (s > 0.94f) c = Rgb(110, 176, 72);
            return c;
        }

        static int SandAt(int x, int y)
        {
            int c = Three(Blotch(x, y, 4, 4, 141), Rgb(214, 198, 148), Rgb(224, 209, 160), Rgb(232, 219, 172));
            if (Speck(x, y, 142) < 0.06f) c = Rgb(198, 180, 130);
            return c;
        }

        static int SnowAt(int x, int y)
        {
            int c = Three(Blotch(x, y, 4, 4, 151), Rgb(228, 236, 248), Rgb(240, 245, 252), Rgb(250, 252, 255));
            if (Speck(x, y, 152) < 0.05f) c = Rgb(214, 226, 244);
            return c;
        }

        static int WaterAt(int x, int y) { return Rgb(44, 104, 182); }          // (water is painted in its own way: see LandPainter)

        /// Water seen from the side is water coming down: streaks from top to bottom, some paler than the
        /// rest, and flecks of foam.
        static int WaterfallAt(int x, int y)
        {
            float streak = Grain.Hash01(x / 2, 0, 205);
            int c = streak < 0.34f ? Rgb(48, 110, 190) : (streak < 0.70f ? Rgb(68, 134, 208) : Rgb(104, 164, 226));
            if (Grain.Hash01(x, y / 6, 206) < 0.10f) c = Rgb(190, 222, 248);
            return c;
        }

        static int Bark(int x, int y, int seed, int dark, int mid, int light, int crack)
        {
            int c = Three(Blotch(x, y, 8, 2, seed), dark, mid, light);          // long streaks running up the trunk
            if (Grain.Hash01(x, y / 5, seed + 1) < 0.13f) c = crack;
            return c;
        }

        /// The cut end of a log: bark round the edge, and rings inside it.
        static int Rings(int x, int y, int bark, int light, int dark)
        {
            int d = Math.Max(Math.Abs(2 * x - 15), Math.Abs(2 * y - 15)) / 2;   // 0 in the middle .. 7 at the edge
            return d >= 7 ? bark : (d % 2 == 0 ? light : dark);
        }

        static int BarkAt(int x, int y) { return Bark(x, y, 161, Rgb(86, 64, 40), Rgb(102, 78, 49), Rgb(116, 90, 58), Rgb(68, 50, 32)); }
        static int RingsAt(int x, int y) { return Rings(x, y, Rgb(86, 64, 40), Rgb(178, 144, 90), Rgb(158, 124, 74)); }
        static int PineBarkAt(int x, int y) { return Bark(x, y, 171, Rgb(64, 47, 34), Rgb(77, 58, 41), Rgb(90, 69, 49), Rgb(50, 36, 26)); }
        static int PineRingsAt(int x, int y) { return Rings(x, y, Rgb(64, 47, 34), Rgb(160, 126, 84), Rgb(140, 106, 68)); }

        const int LeafSeed = 181;
        const float LeafGaps = 0.17f;                                   // how much of the picture of a tree's leaves is gaps between them
        static readonly int LeafGap = Rgb(36, 84, 32), PineGap = Rgb(14, 28, 20);     // the gaps' own colour (see `Gap`)

        static int Leaf(int x, int y, int seed, int gap, int dark, int mid, int light, int shine)
        {
            int c = Three(Blotch(x, y, 6, 6, seed), dark, mid, light);
            float s = Speck(x, y, seed + 1);
            if (s < LeafGaps) c = gap;                                           // a dark gap between the leaves
            else if (s > 0.92f) c = shine;
            return c;
        }

        static int LeavesAt(int x, int y) { return Leaf(x, y, LeafSeed, LeafGap, Rgb(52, 112, 40), Rgb(64, 130, 46), Rgb(78, 148, 54), Rgb(98, 168, 66)); }
        static float LeavesGapAt(int x, int y) { return Speck(x, y, LeafSeed + 1) < LeafGaps ? 1f : 0f; }

        /// A spruce's needles, drawn dot by dot: little boughs one over the other, each a bright tip (t), a
        /// body of needles that widens under it (l the lighter ones, m the darker) and a ragged fringe of
        /// needle ends (d), with the dark of the tree's inside showing between them.
        static readonly string[] Boughs =
        {
            "ll...lll.llldmdl",
            "mmdt.ddddmmmt.dm",
            "..lll......lll.d",
            ".dmmmd..t..dmd.t",
            "l.td...lll..t.ll",
            ".lll..td...llldd",
            "dmmmdlll..dmmmd.",
            "d.t.dmmmdt.d.t..",
            ".lll.dtdlll.lll.",
            "t..d.llldmd.d.d.",
            "ll..t..ddt.....l",
            "md.lll..lll...td",
            "d..dmdt..ddt.lll",
            "..t..lll..llld..",
            ".lll.dd..dmmmt..",
            "t.....t..dtdlll.",
        };

        static int PineLeavesAt(int x, int y)
        {
            switch (Boughs[y][x])
            {
                case 't': return Rgb(88, 132, 82);
                case 'l': return Rgb(62, 100, 63);
                case 'm': return Rgb(46, 76, 50);
                case 'd': return Rgb(30, 52, 35);
            }
            return PineGap;
        }

        static float PineGapAt(int x, int y) { return "tlmd".IndexOf(Boughs[y][x]) < 0 ? 1f : 0f; }

        /// Four boards, one above the other.
        static int PlanksAt(int x, int y)
        {
            int board = y / 4;
            if (y % 4 == 3) return Rgb(122, 88, 48);
            if (x == (int)(Grain.Hash01(board, 3, 202) * 16f)) return Rgb(130, 95, 52);      // where two boards meet end to end
            int tone = (int)(Grain.Hash01(board, 7, 201) * 3f);
            int c = tone == 0 ? Rgb(168, 126, 72) : (tone == 1 ? Rgb(178, 136, 80) : Rgb(160, 119, 67));
            if (Grain.Hash01(x / 3, y, 203) < 0.14f) c = Lighter(c, -14);                    // the grain
            return c;
        }

        /// Rows of tiles, each row set half a tile along from the one above.
        static int RoofAt(int x, int y)
        {
            int row = y / 4;
            if (y % 4 == 3) return Rgb(98, 38, 32);
            int along = (x + (row % 2) * 2) % 16;
            if (along % 4 == 3) return Rgb(118, 46, 37);
            int tone = (int)(Grain.Hash01(along / 4, row, 211) * 3f);
            return tone == 0 ? Rgb(152, 62, 48) : (tone == 1 ? Rgb(166, 72, 54) : Rgb(140, 55, 43));
        }

        /// Rounded stones set in mortar.
        static int CobbleAt(int x, int y)
        {
            float best = 999f, second = 999f, below = 0f;
            int which = 0;
            for (int cy = -1; cy <= 4; cy++)
                for (int cx = -1; cx <= 4; cx++)
                {
                    int wx = (cx + 4) % 4, wy = (cy + 4) % 4;
                    float ax = x + 0.5f - (cx * 4f + 0.8f + Grain.Hash01(wx, wy, 221) * 2.4f);
                    float ay = y + 0.5f - (cy * 4f + 0.8f + Grain.Hash01(wx, wy, 222) * 2.4f);
                    float d = ax * ax + ay * ay;
                    if (d < best) { second = best; best = d; which = wx + wy * 4; below = ay; }
                    else if (d < second) second = d;
                }
            if (Math.Sqrt(second) - Math.Sqrt(best) < 0.75) return Rgb(78, 79, 84);          // the mortar between two stones
            int tone = (int)(Grain.Hash01(which, 5, 223) * 3f);
            int c = tone == 0 ? Rgb(118, 119, 124) : (tone == 1 ? Rgb(134, 135, 140) : Rgb(148, 149, 154));
            return below < -0.9f ? Lighter(c, 12) : (below > 1f ? Lighter(c, -12) : c);      // lit from above
        }

        static int FrameAt(int x, int y) { return (x + y) % 5 == 0 ? Rgb(120, 88, 50) : Rgb(134, 100, 58); }

        static int WindowAt(int x, int y)
        {
            if (x == 0 || x == 15 || y == 0 || y == 15) return Rgb(92, 66, 38);
            if (x == 1 || x == 14 || y == 1 || y == 14) return Rgb(134, 100, 58);
            int k = x + y;
            return k == 9 || k == 10 || k == 15 ? Rgb(196, 224, 246) : Rgb(128, 176, 222);  // glass, with streaks of shine
        }

        static float WindowGlow(int x, int y) { return x >= 2 && x <= 13 && y >= 2 && y <= 13 ? 1f : 0f; }

        static int DoorHighAt(int x, int y)
        {
            if (x == 0 || x == 15 || y == 0) return Rgb(84, 58, 32);
            if (x >= 4 && x <= 11 && y >= 4 && y <= 10)                                      // its little window
            {
                if (x == 4 || x == 11 || y == 4 || y == 10) return Rgb(104, 72, 40);
                return (x + y) % 6 == 0 ? Rgb(196, 224, 246) : Rgb(128, 176, 222);
            }
            return x % 5 == 0 ? Rgb(128, 90, 50) : Rgb(150, 108, 62);
        }

        static float DoorGlow(int x, int y) { return x >= 5 && x <= 10 && y >= 5 && y <= 9 ? 0.85f : 0f; }

        static int DoorLowAt(int x, int y)
        {
            if (x == 0 || x == 15) return Rgb(84, 58, 32);
            if (x == 12 && (y == 2 || y == 3)) return Rgb(216, 192, 112);                    // the handle
            if (y == 9 || y == 10) return Rgb(122, 86, 48);
            return x % 5 == 0 ? Rgb(128, 90, 50) : Rgb(150, 108, 62);
        }

        static int PathAt(int x, int y)
        {
            int c = Three(Blotch(x, y, 5, 5, 231), Rgb(160, 134, 92), Rgb(174, 147, 102), Rgb(186, 159, 114));
            float s = Speck(x, y, 232);
            if (s < 0.06f) c = Rgb(138, 114, 78);
            else if (s > 0.945f) c = Rgb(204, 196, 178);
            return c;
        }

        /// A lantern: an iron frame round warm glass.
        static int LampAt(int x, int y)
        {
            int edge = Math.Min(Math.Min(x, 15 - x), Math.Min(y, 15 - y));
            if (edge == 0) return Rgb(46, 40, 38);
            if (edge == 1) return Rgb(76, 66, 58);
            return edge >= 5 ? Rgb(255, 240, 188) : Rgb(248, 212, 128);
        }

        static float LampGlow(int x, int y)
        {
            int edge = Math.Min(Math.Min(x, 15 - x), Math.Min(y, 15 - y));
            return edge < 2 ? 0f : (edge >= 5 ? 1f : 0.8f);
        }

        /// How hot a dot of lava is, 0 to 1: slow swirls, with finer ones on them.
        static float Heat(int x, int y) { return 0.6f * Blotch(x, y, 3, 3, 241) + 0.4f * Blotch(x, y, 6, 6, 242); }

        /// Molten rock: brightest where it is hottest, with a darker skin drifting on it.
        static int LavaAt(int x, int y)
        {
            float n = Heat(x, y);
            int c = n < 0.40f ? Rgb(198, 64, 14) : (n < 0.50f ? Rgb(226, 98, 18) : (n < 0.60f ? Rgb(244, 140, 26) : Rgb(252, 188, 58)));
            if (Speck(x, y, 243) > 0.955f) c = Rgb(255, 226, 116);
            return c;
        }

        static float LavaGlow(int x, int y)
        {
            float n = Heat(x, y);
            return n < 0.40f ? 0.5f : (n < 0.50f ? 0.7f : (n < 0.60f ? 0.88f : 1f));
        }

        /// How near a dot is to a crack between two plates of a rock's crust (under 0.8: on the crack);
        /// `plate`: which plate the dot is on.
        static float Crack(int x, int y, out int plate)
        {
            float best = 999f, second = 999f;
            plate = 0;
            for (int cy = -1; cy <= 3; cy++)
                for (int cx = -1; cx <= 3; cx++)
                {
                    int wx = (cx + 3) % 3, wy = (cy + 3) % 3;
                    float ax = x + 0.5f - (cx * 5.3333f + 1f + Grain.Hash01(wx, wy, 251) * 3.3f);
                    float ay = y + 0.5f - (cy * 5.3333f + 1f + Grain.Hash01(wx, wy, 252) * 3.3f);
                    float d = ax * ax + ay * ay;
                    if (d < best) { second = best; best = d; plate = wx + wy * 3; }
                    else if (d < second) second = d;
                }
            return (float)(Math.Sqrt(second) - Math.Sqrt(best));
        }

        /// Rock with fire under it: a dark crust, and the glow showing through its cracks.
        static int MagmaAt(int x, int y)
        {
            int plate;
            float near = Crack(x, y, out plate);
            if (near < 0.8f) return Speck(x, y, 254) < 0.45f ? Rgb(250, 168, 44) : Rgb(232, 104, 22);
            int tone = (int)(Grain.Hash01(plate, 5, 253) * 3f);
            int c = tone == 0 ? Rgb(58, 30, 26) : (tone == 1 ? Rgb(72, 36, 28) : Rgb(86, 44, 32));
            return near < 1.7f ? Rgb(124, 52, 26) : c;                          // (the crust is hot along the cracks)
        }

        static float MagmaGlow(int x, int y)
        {
            int plate;
            float near = Crack(x, y, out plate);
            return near < 0.8f ? 0.8f : (near < 1.7f ? 0.12f : 0f);
        }

        /// The pale, flat growth that glows faintly on the rock of caves.
        static int LichenAt(int x, int y)
        {
            int c = Three(Blotch(x, y, 5, 5, 261), Rgb(96, 118, 104), Rgb(118, 142, 124), Rgb(140, 166, 146));
            float s = Speck(x, y, 262);
            if (s < 0.10f) c = Rgb(78, 98, 88);
            else if (s > 0.88f) c = Rgb(176, 208, 190);
            return c;
        }

        static float LichenGlow(int x, int y) { return Speck(x, y, 262) > 0.88f ? 0.20f : 0.06f; }

        /// Dark iron: a lantern's frame, a chain, the bars of a grating. Blocks that are black (coal,
        /// obsidian) are shown with it too.
        static int IronAt(int x, int y)
        {
            int c = Three(Blotch(x, y, 4, 4, 271), Rgb(50, 48, 50), Rgb(60, 58, 61), Rgb(71, 69, 73));
            float s = Speck(x, y, 272);
            if (s < 0.07f) c = Rgb(40, 38, 40);
            else if (s > 0.95f) c = Rgb(96, 94, 100);
            return c;
        }

        // ------------------------------------------------------------------ the small things

        void Cube(int kind, int x, int y, int z, int tone)
        {
            if ((uint)x < 16 && (uint)y < 16 && (uint)z < 16) Models[(kind - Blockland.FirstSmall) * 4096 + x + 16 * (z + 16 * y)] = (byte)tone;
        }

        void Tone(int kind, int tone, int r, int g, int b, bool leafy)
        {
            int i = (kind - Blockland.FirstSmall) * 8 + tone;
            Tones[i * 3] = Light(r); Tones[i * 3 + 1] = Light(g); Tones[i * 3 + 2] = Light(b);
            Leafy[i] = leafy;
        }

        /// A tuft of grass: blades of different heights, darker at the foot and lighter at the tip, the tall
        /// ones bending over at the top.
        void Tuft(int kind, int blades, int low, int high, int seed)
        {
            Tone(kind, 1, 66, 126, 46, true); Tone(kind, 2, 88, 154, 58, true); Tone(kind, 3, 116, 184, 76, true);
            for (int i = 0; i < blades; i++)
            {
                int x = 1 + (int)(Grain.Hash01(i, 1, seed) * 14f), z = 1 + (int)(Grain.Hash01(i, 2, seed) * 14f);
                int tall = low + (int)(Grain.Hash01(i, 3, seed) * (high - low + 1));
                int bend = Grain.Hash01(i, 4, seed) < 0.5f ? -1 : 1;
                bool alongX = Grain.Hash01(i, 5, seed) < 0.5f;
                for (int y = 0; y < tall; y++)
                {
                    int off = tall >= 6 && y >= tall - 2 ? bend : 0;
                    Cube(kind, x + (alongX ? off : 0), y, z + (alongX ? 0 : off), y < 2 ? 1 : (y >= tall - 2 ? 3 : 2));
                }
            }
        }

        /// A flower's stalk, with two leaves on it. Colour 1 is its green.
        void Stalk(int kind, int tall)
        {
            Tone(kind, 1, 62, 132, 52, true);
            for (int y = 0; y < tall; y++) Cube(kind, 8, y, 8, 1);
            Cube(kind, 7, 2, 8, 1); Cube(kind, 6, 3, 8, 1); Cube(kind, 9, 3, 8, 1); Cube(kind, 8, 4, 9, 1);
        }

        void SmallThings()
        {
            Tuft(Blockland.TuftA, 15, 4, 11, 301);
            Tuft(Blockland.TuftB, 22, 2, 6, 311);

            // a red flower: a ring of petals round a yellow heart
            Stalk(Blockland.FlowerRed, 9);
            Tone(Blockland.FlowerRed, 2, 222, 56, 52, false); Tone(Blockland.FlowerRed, 3, 250, 208, 72, false);
            for (int z = 7; z <= 9; z++)
                for (int x = 7; x <= 9; x++) Cube(Blockland.FlowerRed, x, 9, z, x == 8 && z == 8 ? 3 : 2);
            Cube(Blockland.FlowerRed, 8, 10, 8, 3);

            // a yellow one, shorter, its petals in a cross
            Stalk(Blockland.FlowerYellow, 6);
            Tone(Blockland.FlowerYellow, 2, 246, 206, 62, false); Tone(Blockland.FlowerYellow, 3, 232, 142, 44, false);
            Cube(Blockland.FlowerYellow, 7, 6, 8, 2); Cube(Blockland.FlowerYellow, 9, 6, 8, 2); Cube(Blockland.FlowerYellow, 8, 6, 7, 2);
            Cube(Blockland.FlowerYellow, 8, 6, 9, 2); Cube(Blockland.FlowerYellow, 8, 6, 8, 3); Cube(Blockland.FlowerYellow, 8, 7, 8, 3);

            // a white daisy: long petals round a yellow heart
            Stalk(Blockland.FlowerWhite, 8);
            Tone(Blockland.FlowerWhite, 2, 246, 246, 240, false); Tone(Blockland.FlowerWhite, 3, 244, 200, 66, false);
            for (int z = 6; z <= 10; z++)
                for (int x = 6; x <= 10; x++)
                {
                    int away = Math.Abs(x - 8) + Math.Abs(z - 8);
                    if (away == 0) { Cube(Blockland.FlowerWhite, x, 8, z, 3); Cube(Blockland.FlowerWhite, x, 9, z, 3); }
                    else if (away <= 2 && (x == 8 || z == 8 || away == 2)) Cube(Blockland.FlowerWhite, x, 8, z, 2);
                }

            // a blue one: a spike of little bells up the stalk
            Stalk(Blockland.FlowerBlue, 6);
            Tone(Blockland.FlowerBlue, 2, 84, 112, 232, false); Tone(Blockland.FlowerBlue, 3, 136, 164, 246, false);
            for (int y = 6; y <= 11; y++)
            {
                Cube(Blockland.FlowerBlue, 8, y, 8, y == 11 ? 3 : 2);
                if (y == 11) continue;
                if (y % 2 == 0) { Cube(Blockland.FlowerBlue, 7, y, 8, 3); Cube(Blockland.FlowerBlue, 9, y, 8, 2); }
                else { Cube(Blockland.FlowerBlue, 8, y, 7, 2); Cube(Blockland.FlowerBlue, 8, y, 9, 3); }
            }

            // a brown mushroom: a short pale stem under a wide flat cap
            Tone(Blockland.MushroomBrown, 1, 212, 202, 178, false); Tone(Blockland.MushroomBrown, 2, 150, 108, 76, false);
            Tone(Blockland.MushroomBrown, 3, 180, 136, 98, false);
            Cap(Blockland.MushroomBrown, 0, 3, 1, 1);
            Cap(Blockland.MushroomBrown, 4, 4, 3, 2);
            Cap(Blockland.MushroomBrown, 5, 5, 2, 3);

            // a red one: taller, its cap a dome with white spots
            Tone(Blockland.MushroomRed, 1, 232, 226, 210, false); Tone(Blockland.MushroomRed, 2, 208, 46, 42, false);
            Tone(Blockland.MushroomRed, 3, 246, 242, 234, false); Tone(Blockland.MushroomRed, 4, 164, 34, 34, false);
            Cap(Blockland.MushroomRed, 0, 4, 1, 1);
            Cap(Blockland.MushroomRed, 5, 5, 3, 4);
            Cap(Blockland.MushroomRed, 6, 6, 3, 2);
            Cap(Blockland.MushroomRed, 7, 7, 2, 2);
            Cube(Blockland.MushroomRed, 5, 6, 7, 3); Cube(Blockland.MushroomRed, 8, 6, 5, 3); Cube(Blockland.MushroomRed, 10, 6, 8, 3);
            Cube(Blockland.MushroomRed, 7, 6, 10, 3); Cube(Blockland.MushroomRed, 7, 7, 7, 3); Cube(Blockland.MushroomRed, 8, 7, 8, 3);

            // canes: three stalks the whole height of the cell (so that they carry on up through the next
            // one), ringed darker at their joints, with a leaf or two
            Tone(Blockland.Cane, 1, 112, 168, 76, true); Tone(Blockland.Cane, 2, 138, 194, 96, true); Tone(Blockland.Cane, 3, 86, 136, 60, true);
            int[] caneX = { 4, 10, 8 }, caneZ = { 5, 3, 11 };
            for (int stalk = 0; stalk < 3; stalk++)
                for (int y = 0; y < 16; y++)
                {
                    int tone = (y + stalk * 2) % 6 == 5 ? 3 : 1 + stalk % 2;
                    for (int k = 0; k < 4; k++) Cube(Blockland.Cane, caneX[stalk] + (k & 1), y, caneZ[stalk] + (k >> 1), tone);
                }
            Cube(Blockland.Cane, 6, 9, 5, 2); Cube(Blockland.Cane, 7, 10, 5, 2); Cube(Blockland.Cane, 9, 12, 4, 2); Cube(Blockland.Cane, 8, 13, 4, 2);
            Cube(Blockland.Cane, 10, 6, 12, 2); Cube(Blockland.Cane, 11, 7, 12, 2); Cube(Blockland.Cane, 3, 4, 6, 2);

            // fallen leaves: dry ones lying flat on the ground, a few here and a few there
            Tone(Blockland.Litter, 1, 174, 116, 62, false); Tone(Blockland.Litter, 2, 148, 96, 54, false);
            Tone(Blockland.Litter, 3, 196, 140, 76, false); Tone(Blockland.Litter, 4, 126, 82, 48, false);
            for (int z = 0; z < 16; z++)
                for (int x = 0; x < 16; x++)
                    if (Grain.Hash01(x >> 1, z >> 1, 331) < 0.44f && Grain.Hash01(x, z, 332) > 0.18f)
                        Cube(Blockland.Litter, x, 0, z, 1 + (int)(Grain.Hash01(x >> 1, z >> 1, 333) * 4f));
        }

        /// A round layer of a mushroom, about the middle of the cell: from `low` to `high` up, reaching
        /// `reach` little cubes out from the middle two each way, with its corners off.
        void Cap(int kind, int low, int high, int reach, int tone)
        {
            for (int y = low; y <= high; y++)
                for (int z = 8 - reach; z < 8 + reach; z++)
                    for (int x = 8 - reach; x < 8 + reach; x++)
                    {
                        bool corner = reach > 1 && (x == 8 - reach || x == 7 + reach) && (z == 8 - reach || z == 7 + reach);
                        if (!corner) Cube(kind, x, y, z, tone);
                    }
        }
    }
}
