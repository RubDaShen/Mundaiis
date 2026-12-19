using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Threading;

namespace Mundaiis
{
    /// Numbers that look random but come out the same every time: they shape the land and speckle its blocks.
    internal static class Grain
    {
        public static uint Hash(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)x * 374761393u + (uint)y * 668265263u + (uint)seed * 2246822519u;
                h = (h ^ (h >> 13)) * 1274126177u;
                return h ^ (h >> 16);
            }
        }

        /// From 0 up to (never reaching) 1.
        public static float Hash01(int x, int y, int seed) { return (Hash(x, y, seed) & 0xFFFFFF) / 16777216f; }

        public static float Hash01(int x, int y, int z, int seed)
        {
            unchecked { return Hash01(x + z * 7919, y - z * 104729, seed + z); }
        }

        public static int Floor(float v) { int i = (int)v; return v < i ? i - 1 : i; }

        /// 0 at `from`, 1 at `to`, easing in and out between them (`from` may be the larger of the two).
        public static float Smooth(float from, float to, float v)
        {
            float t = (v - from) / (to - from);
            t = t < 0f ? 0f : (t > 1f ? 1f : t);
            return t * t * (3f - 2f * t);
        }

        /// Smooth rises and dips between 0 and 1, about one to every unit.
        public static float Value(float x, float y, int seed)
        {
            int xi = Floor(x), yi = Floor(y);
            float fx = x - xi, fy = y - yi;
            float u = fx * fx * (3f - 2f * fx), v = fy * fy * (3f - 2f * fy);
            float a = Hash01(xi, yi, seed), b = Hash01(xi + 1, yi, seed), c = Hash01(xi, yi + 1, seed), d = Hash01(xi + 1, yi + 1, seed);
            return a + (b - a) * u + (c - a) * v + (a - b - c + d) * u * v;
        }

        /// Rises and dips with smaller ones on top of them, between 0 and 1.
        public static float Fbm(float x, float y, int octaves, int seed)
        {
            float sum = 0f, amp = 0.5f, total = 0f;
            for (int i = 0; i < octaves; i++)
            {
                sum += amp * Value(x, y, seed + i * 17);
                total += amp;
                x = x * 2.03f + 13.7f; y = y * 2.03f - 7.1f; amp *= 0.5f;
            }
            return sum / total;
        }

        /// The same, folded into sharp crests: mountain ridges.
        public static float Ridged(float x, float y, int octaves, int seed)
        {
            float sum = 0f, amp = 0.5f, total = 0f;
            for (int i = 0; i < octaves; i++)
            {
                float v = 1f - Math.Abs(2f * Value(x, y, seed + i * 17) - 1f);
                sum += amp * v * v;
                total += amp;
                x = x * 2.03f + 13.7f; y = y * 2.03f - 7.1f; amp *= 0.5f;
            }
            return sum / total;
        }
    }

    /// The land the living wallpaper shows: a meadow with a lake and a cottage, and mountains beyond it, all
    /// made of cubes. It is Mundaiis' own, drawn from the numbers in this file (nothing is read from a picture
    /// or a file), and comes out the same every time. Making it takes about a second, on the wallpaper's own
    /// thread, when the living wallpaper is switched on.
    ///
    /// A land can also be read from a layout file instead: one that tools\import-world made from a world
    /// built in Minecraft. Such a file holds only which kind of block is where, and where the eye is; the
    /// blocks are drawn with Mundaiis' own pictures all the same.
    ///
    /// Each cell of the land is one byte. A cell with a block in it holds Solid + what the block is made of.
    /// An empty cell holds how many cells away the nearest block is, going only along the three axes (never
    /// diagonally): that lets a ray of sight leap across open air instead of visiting every cell on its way.
    /// A block with a shape of its own (a stair, a fence: only a land read from a file has those) holds a
    /// mark that says so, and its shape, a few boxes within the cell, is kept apart.
    internal sealed unsafe class Blockland : IDisposable
    {
        public const int SizeX = 448, SizeY = 256, SizeZ = 320;
        const int MeadowTop = 138;                   // the land drawn here keeps under this; one read from a file may fill the whole height
        public const int Solid = 128;
        public const int Level = 40;                 // the meadow's height (its top blocks)
        public const int WaterLevel = 38;            // the lake's top blocks

        // what a block is made of
        public const int Stone = 0, Dirt = 1, Grass = 2, Sand = 3, Snow = 4, Water = 5, Log = 6, Leaves = 7, PineLog = 8,
            PineLeaves = 9, Planks = 10, Roof = 11, Cobble = 12, Window = 13, DoorLow = 14, DoorHigh = 15, Path = 16, Lamp = 17,
            Turf = 18,                               // (grass all down its sides: the mountains' green slopes)
            Lava = 19, Magma = 20, Lichen = 21, Iron = 22;
        // ...and from here on, the small things that don't fill their cell (their shapes are in BlockArt)
        public const int FirstSmall = 64;
        public const int TuftA = 64, TuftB = 65, FlowerRed = 66, FlowerYellow = 67, FlowerWhite = 68, FlowerBlue = 69,
            MushroomBrown = 70, MushroomRed = 71, Cane = 72, Litter = 73;
        public const int SmallKinds = 10;
        // ...and last, a block with a shape of its own: a stair, a slab, a fence, a lantern. Its cell says only
        // that it is one, and whether the shape shuts the cell off much as a whole block would (Shaped) or
        // leaves it mostly open (Slight). The shape itself is kept apart: see Boxes.
        public const int Slight = 126, Shaped = 127;

        // the box in which lamps and windows light up what is round them at night, and where in the land it
        // is (here: round the cottage)
        public const int GlowSizeX = 64, GlowSizeY = 28, GlowSizeZ = 56;
        public int GlowX = 216, GlowY = 36, GlowZ = 68;

        /// Every cell of the land. They are held in memory asked of Windows directly, which goes straight
        /// back to it when the land is done with (Dispose): thirty-seven megabytes are not left lying about.
        public byte* Cells;
        IntPtr cellMemory;
        public readonly float[] Tint = new float[SizeX * SizeZ];        // 0..1 over the land: where the grass is darker, where lighter
        public readonly byte[] Glow = new byte[GlowSizeX * GlowSizeY * GlowSizeZ];   // lamplight in each cell of that box: 0 none .. 15 at the lamp
        public float EyeX, EyeY, EyeZ;               // where the picture is taken from (looking along z)
        public float Tilt = 4f;                      // how far up from level the eye looks, in degrees
        /// Past the land's edge the ground is taken to carry on level: this high (its top blocks), made of this.
        public int FarLevel = Level, FarKind = Grass;
        public float MistFloor = 38f;                // the height the mist of early morning lies at (here: the lake's)
        public float RidgeTop = 96f;                 // how high the far-off hills that ring the land stand (see LandPainter.Sun)
        /// A land read from a file stops short at its edges: within this many blocks of them it melts into the
        /// mist, so that the edge is never seen. (0 here: this land is ringed by its own mountains.)
        public float EdgeMist;
        /// Which way the sun comes up, seen from the eye. 0: this land's own way, straight ahead through the
        /// pass, its path leaning over to the left. A land brought in from a world of blocks says where that
        /// world's east is: 1 straight ahead of the eye, 2 to the right, 3 behind the eye, 4 to the left. Its
        /// sun and moon cross the picture in an arch, and come up at the side where east is (at the right, if
        /// east is ahead or behind). (See Daylight.)
        public int Sunrise;
        /// The land in squares of eight cells by eight: how high the highest block in each stands (its top).
        /// A ray of light that keeps above that crosses the whole square freely.
        public const int TileShift = 3, TilesX = SizeX >> TileShift, TilesZ = SizeZ >> TileShift;
        public readonly byte[] Tops = new byte[TilesX * TilesZ];

        /// The blocks with a shape of their own (only a land read from a file has any). A shape is a few
        /// boxes inside the cell, each made of something: a stair is two, a fence a post and its rails. Many
        /// cells share one shape. Which shape a cell has is found in a table, by the cell's number.
        public float[] Boxes = new float[0];         // six numbers a box: where it begins along x, y and z, then where it ends (0..1 across the cell)
        public byte[] BoxKinds = new byte[0];        // what each box is made of
        public int[] ShapeBoxes = new int[1];        // a shape's boxes: from this one up to (not including) the next shape's first
        public byte[] ShapeGlow = new byte[0];       // how brightly a shape lights what is round it at night (0: not at all)
        public int[] ShapedCells = new int[2];       // the table: a cell's number plus one (0: a free place)...
        public ushort[] ShapedAs = new ushort[2];    // ...and which shape that cell has
        public int ShapedMask = 1;                   // (the table's length, less one)
        public const int MostBoxes = 48;             // a shape has no more boxes than this
        const int MostShaped = 4000000;              // ...and a land no more shaped blocks than this

        readonly int[] top = new int[SizeX * SizeZ]; // the ground's top block in every column

        // where things stand
        const int EyeAtX = 224, EyeAtZ = 30;
        const int HouseX0 = 243, HouseX1 = 253, HouseZ0 = 92, HouseZ1 = 99, HouseGround = Level;
        const float GapX = 236f;                     // the pass between the mountains, where the sun and the moon rise
        static readonly float[] PathX = { 248f, 245.5f, 234f, 226f, 224.5f };
        static readonly float[] PathZ = { 91f, 80f, 64f, 48f, 36f };

        public Blockland()
        {
            cellMemory = Marshal.AllocHGlobal((IntPtr)(SizeX * SizeY * SizeZ));
            Cells = (byte*)cellMemory;
            for (long* cell = (long*)Cells, end = cell + SizeX * SizeY * SizeZ / 8; cell < end; cell++) *cell = 0;   // (all empty to begin with)
            Raise();
            Lake();
            LayPath();
            Cottage();
            Trees();
            SmallThings();
            EyeX = EyeAtX + 0.5f;
            EyeZ = EyeAtZ + 0.5f;
            EyeY = top[EyeAtX + SizeX * EyeAtZ] + 1 + 3.0f;
            Distances();
            Lamplight();
        }

        public const int LayoutMark = 0x444E4C4D;    // how a layout file begins: the letters MLND
        public const int LayoutVersion = 3;          // (the first kind of file had no shaped blocks, the second did not say which way the sun comes up: both are still read)

        /// A land read from a layout file (see the class's note), in place of the one drawn here.
        public Blockland(Stream layout)
        {
            cellMemory = Marshal.AllocHGlobal((IntPtr)(SizeX * SizeY * SizeZ));
            Cells = (byte*)cellMemory;
            try
            {
                Read(layout);
                Distances();
                Lamplight();
            }
            catch (Exception)
            {
                Dispose();
                throw;
            }
        }

        /// Whether a layout file is one that this Mundaiis can read, going by how it begins (see Read).
        public static bool Fits(Stream layout)
        {
            var head = new BinaryReader(layout);
            if (head.ReadInt32() != LayoutMark) return false;
            int version = head.ReadByte();
            return version >= 1 && version <= LayoutVersion
                && head.ReadUInt16() == SizeX && head.ReadUInt16() == SizeY && head.ReadUInt16() == SizeZ;
        }

        /// Where in the table of shaped cells a cell's number is looked for first (and from there on, place
        /// after place, until it or a free place is found).
        public static int Slot(int cell, int mask) { return (int)(((uint)cell * 2654435761u) >> 8) & mask; }

        /// Which shape the block in a cell has, or -1 if it has none.
        public int ShapeAt(int cell)
        {
            for (int slot = Slot(cell, ShapedMask); ; slot = (slot + 1) & ShapedMask)
            {
                int held = ShapedCells[slot];
                if (held == cell + 1) return ShapedAs[slot];
                if (held == 0) return -1;
            }
        }

        /// Reads a layout file: a few numbers about the land, then every cell of it, packed.
        void Read(Stream layout)
        {
            var head = new BinaryReader(layout);
            if (head.ReadInt32() != LayoutMark) throw new InvalidDataException("This is not a Mundaiis land.");
            int version = head.ReadByte();
            if (version < 1 || version > LayoutVersion) throw new InvalidDataException("A land this Mundaiis cannot read (version " + version + ").");
            int sizeX = head.ReadUInt16(), sizeY = head.ReadUInt16(), sizeZ = head.ReadUInt16();
            if (sizeX != SizeX || sizeY != SizeY || sizeZ != SizeZ)
                throw new InvalidDataException("A land of another size (" + sizeX + " by " + sizeY + " by " + sizeZ + ").");
            EyeX = head.ReadSingle(); EyeY = head.ReadSingle(); EyeZ = head.ReadSingle();
            Tilt = head.ReadSingle();
            FarLevel = head.ReadInt16(); FarKind = head.ReadByte();
            MistFloor = head.ReadSingle(); RidgeTop = head.ReadSingle(); EdgeMist = head.ReadSingle();
            Sunrise = version >= 3 ? head.ReadByte() : 0;
            if (Sunrise > 4) Sunrise = 0;
            // (the painter trusts these: a number out of range would send it outside the land's memory)
            if (!(EyeX >= 1f && EyeX < SizeX - 1 && EyeY >= 1f && EyeY < SizeY - 1 && EyeZ >= 1f && EyeZ < SizeZ - 1))
                throw new InvalidDataException("The land's eye is outside it.");
            if (!(Tilt >= -40f && Tilt <= 40f)) Tilt = 4f;
            FarLevel = Math.Max(0, Math.Min(SizeY - 1, FarLevel));
            if (FarKind >= BlockArt.Kinds) FarKind = Grass;
            if (!(MistFloor >= -1000f && MistFloor <= 1000f)) MistFloor = FarLevel;
            if (!(RidgeTop >= -1000f && RidgeTop <= 1000f)) RidgeTop = FarLevel + 56f;
            if (!(EdgeMist >= 0f && EdgeMist <= 200f)) EdgeMist = 48f;

            // Every cell, a column at a time (the columns row by row, each row from left to right), and each
            // column from the bottom up, as runs of cells that hold the same: what they hold (0 for empty
            // ones, or else Solid + what the block is made of), then how many of them there are, less one.
            bool[] known = new bool[256];
            known[0] = true;
            for (int kind = 0; kind < BlockArt.Kinds; kind++) known[Solid + kind] = true;
            for (int kind = 0; kind < SmallKinds; kind++) known[Solid + FirstSmall + kind] = true;
            if (version >= 2) known[Solid + Slight] = known[Solid + Shaped] = true;
            const int slab = SizeX * SizeZ, all = SizeX * SizeY * SizeZ;
            for (long* cell = (long*)Cells, end = cell + all / 8; cell < end; cell++) *cell = 0;   // (all empty to begin with)
            byte[] part = new byte[1 << 16];
            int held = 0, at = 0;                    // how much of the file is in `part`, and how much of that has been read
            var lit = new List<int>();
            var shaped = new List<int>();            // the cells with a shaped block in them, in the order they come
            using (var packed = new DeflateStream(layout, CompressionMode.Decompress, true))
            {
                for (int column = 0; column < slab; column++)
                    for (int y = 0; y < SizeY; )
                    {
                        if (held - at < 2)
                        {
                            // (more of the file: what is left of the last lot, a byte at most, goes to the front)
                            if (held > at) part[0] = part[at];
                            held -= at;
                            at = 0;
                            while (held < 2)
                            {
                                int n = packed.Read(part, held, part.Length - held);
                                if (n <= 0) throw new InvalidDataException("The land's file ends too soon.");
                                held += n;
                            }
                        }
                        int v = part[at], count = part[at + 1] + 1;
                        at += 2;
                        if (count > SizeY - y) throw new InvalidDataException("The land's file is damaged.");
                        if (v != 0 && known[v])      // (one that is not known: a kind of block this Mundaiis has no picture for, left out)
                        {
                            byte* cell = Cells + column + slab * y;
                            for (int k = 0; k < count; k++, cell += slab) *cell = (byte)v;
                            if (v == Solid + Lamp || v == Solid + Window)
                                for (int k = 0; k < count && lit.Count < 200000; k++) lit.Add(column + slab * (y + k));
                            else if (v >= Solid + Slight)
                            {
                                if (shaped.Count + count > MostShaped) throw new InvalidDataException("The land's file is damaged.");
                                for (int k = 0; k < count; k++) shaped.Add(column + slab * (y + k));
                            }
                        }
                        y += count;
                    }
                if (version >= 2) ReadShapes(packed, part, ref held, ref at, shaped, lit);
            }
            Cells[Index((int)EyeX, (int)EyeY, (int)EyeZ)] = 0;              // (the eye is never inside a block)
            for (byte* cell = Cells + SizeX * SizeZ * (SizeY - 1), end = Cells + all; cell < end; cell++) *cell = 0;   // (nor anything in the topmost layer: see Tops)
            for (int z = 0, i = 0; z < SizeZ; z++)
                for (int x = 0; x < SizeX; x++, i++) Tint[i] = Grain.Fbm(x / 46f, z / 46f, 2, 51);

            // the box that lamplight is worked out in goes round the middle one of the lamps and lit windows
            if (lit.Count == 0) return;
            int[] xs = new int[lit.Count], ys = new int[lit.Count], zs = new int[lit.Count];
            for (int k = 0; k < lit.Count; k++)
            {
                int i = lit[k];
                xs[k] = i % SizeX; zs[k] = i / SizeX % SizeZ; ys[k] = i / (SizeX * SizeZ);
            }
            Array.Sort(xs); Array.Sort(ys); Array.Sort(zs);
            int mid = lit.Count / 2;
            GlowX = Math.Max(0, Math.Min(SizeX - GlowSizeX, xs[mid] - GlowSizeX / 2));
            GlowY = Math.Max(0, Math.Min(SizeY - GlowSizeY, ys[mid] - GlowSizeY / 2));
            GlowZ = Math.Max(0, Math.Min(SizeZ - GlowSizeZ, zs[mid] - GlowSizeZ / 2));
        }

        /// The next byte of a packed file that is being read through `part` (see Read).
        static int Next(Stream packed, byte[] part, ref int held, ref int at)
        {
            if (at >= held)
            {
                held = packed.Read(part, 0, part.Length);
                at = 0;
                if (held <= 0) throw new InvalidDataException("The land's file ends too soon.");
            }
            return part[at++];
        }

        /// Reads the shapes of the land's shaped blocks (see Boxes), which follow its cells in the file: how
        /// many shapes there are; then each one's boxes (how many, and seven bytes a box: where it begins
        /// along x, y and z, where it ends, both in sixteenths of the cell, and what it is made of); and
        /// then, for each shaped cell in the order the cells came in, which shape it has.
        void ReadShapes(Stream packed, byte[] part, ref int held, ref int at, List<int> shaped, List<int> lit)
        {
            const string damaged = "The land's file is damaged.";
            int count = 0;
            for (int k = 0; k < 4; k++) count |= Next(packed, part, ref held, ref at) << (8 * k);
            if (count < 0 || count > 65536) throw new InvalidDataException(damaged);
            var boxes = new List<float>();
            var kinds = new List<byte>();
            ShapeBoxes = new int[count + 1];
            ShapeGlow = new byte[count];
            byte[] box = new byte[7];
            for (int shape = 0; shape < count; shape++)
            {
                int n = Next(packed, part, ref held, ref at);
                if (n > MostBoxes) throw new InvalidDataException(damaged);
                for (int k = 0; k < n; k++)
                {
                    for (int j = 0; j < 7; j++) box[j] = (byte)Next(packed, part, ref held, ref at);
                    if (box[3] > 16 || box[4] > 16 || box[5] > 16 || box[0] >= box[3] || box[1] >= box[4] || box[2] >= box[5])
                        throw new InvalidDataException(damaged);
                    int kind = box[6];
                    if (kind >= BlockArt.Kinds || kind == Water) continue;      // (made of something this Mundaiis has no picture for: left out)
                    for (int j = 0; j < 6; j++) boxes.Add(box[j] / 16f);
                    kinds.Add((byte)kind);
                    int glow = kind == Lamp ? 14 : (kind == Lava ? 13 : (kind == Window ? 11 : 0));
                    if (glow > ShapeGlow[shape]) ShapeGlow[shape] = (byte)glow;
                }
                ShapeBoxes[shape + 1] = kinds.Count;
            }
            Boxes = boxes.ToArray();
            BoxKinds = kinds.ToArray();

            int size = 16;
            while (size < shaped.Count * 2) size *= 2;
            ShapedCells = new int[size];
            ShapedAs = new ushort[size];
            ShapedMask = size - 1;
            foreach (int cell in shaped)
            {
                int shape = Next(packed, part, ref held, ref at);
                shape |= Next(packed, part, ref held, ref at) << 8;
                if (shape >= count) throw new InvalidDataException(damaged);
                if (ShapeBoxes[shape + 1] == ShapeBoxes[shape]) { Cells[cell] = 0; continue; }     // (nothing of it that can be shown)
                int slot = Slot(cell, ShapedMask);
                while (ShapedCells[slot] != 0) slot = (slot + 1) & ShapedMask;
                ShapedCells[slot] = cell + 1;
                ShapedAs[slot] = (ushort)shape;
                if (ShapeGlow[shape] != 0 && lit.Count < 200000) lit.Add(cell);
            }
        }

        /// Gives the land's memory back. Nothing may be painting from it any more.
        public void Dispose()
        {
            IntPtr memory = Interlocked.Exchange(ref cellMemory, IntPtr.Zero);
            if (memory != IntPtr.Zero)
            {
                Cells = null;
                Marshal.FreeHGlobal(memory);
            }
            GC.SuppressFinalize(this);
        }

        ~Blockland() { Dispose(); }

        // ------------------------------------------------------------------ reading and writing cells

        static int Index(int x, int y, int z) { return x + SizeX * (z + SizeZ * y); }

        static bool Inside(int x, int y, int z) { return (uint)x < SizeX && (uint)y < SizeY && (uint)z < SizeZ; }

        void Put(int x, int y, int z, int kind)
        {
            if (Inside(x, y, z)) Cells[Index(x, y, z)] = (byte)(Solid + kind);
        }

        void PutIfEmpty(int x, int y, int z, int kind)
        {
            if (Inside(x, y, z) && Cells[Index(x, y, z)] < Solid) Cells[Index(x, y, z)] = (byte)(Solid + kind);
        }

        void Clear(int x, int y, int z)
        {
            if (Inside(x, y, z)) Cells[Index(x, y, z)] = 0;
        }

        /// What the block there is made of, or -1 where there is none.
        int KindAt(int x, int y, int z)
        {
            if (!Inside(x, y, z)) return -1;
            int v = Cells[Index(x, y, z)];
            return v >= Solid ? v - Solid : -1;
        }

        void Box(int x0, int y0, int z0, int x1, int y1, int z1, int kind)
        {
            for (int y = y0; y <= y1; y++)
                for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++) Put(x, y, z, kind);
        }

        // ------------------------------------------------------------------ the ground

        static float Dist(float x, float z) { return (float)Math.Sqrt(x * x + z * z); }

        /// How high the ground stands at a spot: the rolling meadow, the knoll the picture is taken from, the
        /// lake's basin, the level patch under the cottage, and the mountains at the far end with a pass
        /// between them.
        /// Where the lake lies: under about 1 inside its shore, over that outside, more the farther away.
        static float LakeAt(float fx, float fz)
        {
            float lx = (fx - 172f) / 60f, lz = (fz - 112f) / 30f;
            return lx * lx + lz * lz + 0.3f * (Grain.Value(fx / 23f, fz / 23f, 5) - 0.5f);    // (a wobbly shore)
        }

        static float HeightAt(int x, int z)
        {
            float fx = x, fz = z;
            float h = Level + 3.6f * (Grain.Fbm(fx / 64f, fz / 64f, 3, 11) - 0.5f);
            h += 7f * Grain.Smooth(40f, 6f, Dist(fx - EyeAtX, fz - 26f));

            h -= 8f * Grain.Smooth(1.12f, 0.72f, LakeAt(fx, fz));

            float house = Grain.Smooth(22f, 11f, Dist(fx - 248f, fz - 96f));
            h += (HouseGround - h) * house;

            float far = Grain.Smooth(126f, 208f, fz) * Grain.Smooth(SizeZ - 1f, SizeZ - 30f, fz);
            float pass = Grain.Smooth(12f, 105f, Math.Abs(fx - GapX));
            float rim = Grain.Smooth(0f, 64f, fx) * Grain.Smooth(SizeX - 1f, SizeX - 65f, fx);
            float ridge = Grain.Ridged(fx / 115f, fz / 115f, 5, 21);
            float broad = Grain.Value(fx / 170f, fz / 170f, 31);
            float lower = 1f - 0.08f * Grain.Smooth(200f, 272f, fx);                                 // (the right-hand massif is a little lower)
            float lift = 0.62f * ridge + 0.38f * broad;
            h += far * rim * (0.2f + 0.8f * pass) * lower * (20f + 150f * lift * lift);

            // a level beach all the way round the lake, one block above the water
            const float beach = WaterLevel + 1;
            if (h > beach) h += (beach - h) * Grain.Smooth(1.34f, 1.16f, LakeAt(fx, fz));
            return h;
        }

        void Raise()
        {
            for (int z = 0; z < SizeZ; z++)
                for (int x = 0; x < SizeX; x++)
                {
                    int h = (int)Math.Round(HeightAt(x, z));
                    top[x + SizeX * z] = Math.Max(4, Math.Min(MeadowTop, h));
                }
            for (int z = 0; z < SizeZ; z++)
                for (int x = 0; x < SizeX; x++)
                {
                    int i = x + SizeX * z, h = top[i];
                    int steep = 0;
                    if (x > 0) steep = Math.Max(steep, Math.Abs(h - top[i - 1]));
                    if (x < SizeX - 1) steep = Math.Max(steep, Math.Abs(h - top[i + 1]));
                    if (z > 0) steep = Math.Max(steep, Math.Abs(h - top[i - SizeX]));
                    if (z < SizeZ - 1) steep = Math.Max(steep, Math.Abs(h - top[i + SizeX]));

                    float snowLine = 92f + 8f * Grain.Value(x / 28f, z / 28f, 41);
                    float treeLine = 74f + 7f * (Grain.Value(x / 17f, z / 17f, 43) - 0.5f);
                    int surface, under, deep;
                    if (h <= WaterLevel + 1 && LakeAt(x, z) < 1.34f) { surface = Sand; under = Sand; deep = 3; }   // the lake's bed and beach
                    else if (h >= snowLine && steep <= (h >= snowLine + 8f ? 5 : 2)) { surface = Snow; under = Snow; deep = 1; }
                    else if (steep >= 3 || h > treeLine) { surface = Stone; under = Stone; deep = 0; }
                    else if (h > Level + 5 && steep >= 1) { surface = Turf; under = Turf; deep = 2; }
                    else { surface = Grass; under = Dirt; deep = 3; }

                    for (int y = 0; y <= h; y++)
                        Cells[Index(x, y, z)] = (byte)(Solid + (y == h ? surface : (y >= h - deep ? under : Stone)));
                    Tint[i] = Grain.Fbm(x / 46f, z / 46f, 2, 51);
                }
        }

        void Lake()
        {
            for (int z = 0; z < SizeZ; z++)
                for (int x = 0; x < SizeX; x++)
                    for (int y = top[x + SizeX * z] + 1; y <= WaterLevel; y++) Put(x, y, z, Water);
        }

        /// How far a spot is from the path (the line through PathX, PathZ).
        static float FromPath(float x, float z)
        {
            float best = float.MaxValue;
            for (int i = 0; i + 1 < PathX.Length; i++)
            {
                float ax = PathX[i], az = PathZ[i], bx = PathX[i + 1] - ax, bz = PathZ[i + 1] - az;
                float t = ((x - ax) * bx + (z - az) * bz) / (bx * bx + bz * bz);
                t = t < 0f ? 0f : (t > 1f ? 1f : t);
                float d = Dist(x - (ax + bx * t), z - (az + bz * t));
                if (d < best) best = d;
            }
            return best;
        }

        void LayPath()
        {
            for (int z = 30; z < 96; z++)
                for (int x = 214; x < 256; x++)
                {
                    float ragged = 1.25f + 0.5f * (Grain.Hash01(x, z, 53) - 0.5f);
                    if (FromPath(x + 0.5f, z + 0.5f) > ragged) continue;
                    int h = top[x + SizeX * z];
                    if (KindAt(x, h, z) == Grass) Put(x, h, z, Path);
                }
        }

        // ------------------------------------------------------------------ the cottage

        void Cottage()
        {
            const int g = HouseGround, x0 = HouseX0, x1 = HouseX1, z0 = HouseZ0, z1 = HouseZ1;
            // level ground for it to stand on
            for (int z = z0 - 3; z <= z1 + 3; z++)
                for (int x = x0 - 3; x <= x1 + 3; x++)
                {
                    for (int y = g + 1; y < g + 16; y++) Clear(x, y, z);
                    for (int y = g - 3; y < g; y++) Put(x, y, z, Dirt);
                    if (KindAt(x, g, z) != Path) Put(x, g, z, Grass);
                    top[x + SizeX * z] = g;
                }

            Box(x0, g + 1, z0, x1, g + 1, z1, Cobble);                      // footing
            Box(x0 + 1, g + 1, z0 + 1, x1 - 1, g + 1, z1 - 1, Planks);      // floor
            for (int y = g + 2; y <= g + 5; y++)                            // walls, hollow inside
                for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++)
                    {
                        bool wall = x == x0 || x == x1 || z == z0 || z == z1;
                        bool corner = (x == x0 || x == x1) && (z == z0 || z == z1);
                        if (wall) Put(x, y, z, corner ? PineLog : Planks);
                    }
            for (int x = x0; x <= x1; x++) { Put(x, g + 6, z0, Planks); Put(x, g + 6, z1, Planks); }   // (up to under the eaves)
            int door = (x0 + x1) / 2;
            Put(door, g + 2, z0, DoorLow);
            Put(door, g + 3, z0, DoorHigh);
            for (int y = g + 3; y <= g + 4; y++)                            // windows: two in front, one in each side
            {
                Put(x0 + 2, y, z0, Window); Put(x0 + 3, y, z0, Window);
                Put(x1 - 3, y, z0, Window); Put(x1 - 2, y, z0, Window);
                Put(x0, y, z0 + 3, Window); Put(x0, y, z0 + 4, Window);
                Put(x1, y, z0 + 3, Window); Put(x1, y, z0 + 4, Window);
            }
            for (int k = 0; k <= 4; k++)                                    // the roof, stepping up to its ridge, and the gables under it
            {
                int y = g + 6 + k;
                for (int x = x0 - 1; x <= x1 + 1; x++) { Put(x, y, z0 - 1 + k, Roof); Put(x, y, z1 + 1 - k, Roof); }
                for (int z = z0 + k; z <= z1 - k; z++) { Put(x0, y, z, Planks); Put(x1, y, z, Planks); }
            }
            for (int y = g + 6; y <= g + 12; y++) Put(x1 - 2, y, z1 - 2, Cobble);   // chimney

            // a lamp on a post by the path, and a few logs stacked by the wall
            Put(x0 + 1, g + 1, z0 - 5, PineLog); Put(x0 + 1, g + 2, z0 - 5, PineLog); Put(x0 + 1, g + 3, z0 - 5, PineLog);
            Put(x0 + 1, g + 4, z0 - 5, Lamp);
            Put(x1 + 2, g + 1, z0 + 3, Log); Put(x1 + 2, g + 1, z0 + 4, Log); Put(x1 + 3, g + 1, z0 + 3, Log); Put(x1 + 2, g + 2, z0 + 3, Log);
        }

        // ------------------------------------------------------------------ trees and small things

        bool OnGrass(int x, int z)
        {
            if (x < 3 || z < 3 || x >= SizeX - 3 || z >= SizeZ - 3) return false;
            int h = top[x + SizeX * z];
            int kind = KindAt(x, h, z);
            return (kind == Grass || kind == Turf) && KindAt(x, h + 1, z) < 0;
        }

        /// A leafy tree: a trunk and a round crown.
        void Tree(int x, int z, int height, float crown, int seed)
        {
            int g = top[x + SizeX * z];
            int cy = g + height;
            int reach = (int)Math.Ceiling(crown) + 1;
            for (int dy = -1; dy <= reach; dy++)
                for (int dz = -reach; dz <= reach; dz++)
                    for (int dx = -reach; dx <= reach; dx++)
                    {
                        float d = dx * dx + dz * dz + (dy - crown * 0.25f) * (dy - crown * 0.25f) * 1.7f;
                        if (d < crown * crown * (0.72f + 0.5f * Grain.Hash01(x + dx, cy + dy, z + dz, seed)))
                            PutIfEmpty(x + dx, cy + dy, z + dz, Leaves);
                    }
            for (int y = g + 1; y <= cy; y++) Put(x, y, z, Log);
        }

        /// The big tree at the edge of the picture: a thick trunk and a wide crown.
        void BigTree(int x, int z)
        {
            int g = Math.Min(Math.Min(top[x + SizeX * z], top[x + 1 + SizeX * z]), Math.Min(top[x + SizeX * (z + 1)], top[x + 1 + SizeX * (z + 1)]));
            const int height = 12;
            const float crown = 6.6f;
            int cy = g + height + 2;
            for (int dy = -4; dy <= 7; dy++)
                for (int dz = -8; dz <= 8; dz++)
                    for (int dx = -8; dx <= 8; dx++)
                    {
                        float d = dx * dx + dz * dz + dy * dy * 2.1f;
                        if (d < crown * crown * (0.7f + 0.5f * Grain.Hash01(x + dx, cy + dy, z + dz, 77)))
                            PutIfEmpty(x + dx, cy + dy, z + dz, Leaves);
                    }
            for (int y = g - 1; y <= cy; y++) { Put(x, y, z, Log); Put(x + 1, y, z, Log); Put(x, y, z + 1, Log); Put(x + 1, y, z + 1, Log); }
            Put(x + 2, cy - 4, z, Log); Put(x + 3, cy - 3, z, Log); Put(x - 1, cy - 5, z + 1, Log); Put(x - 2, cy - 4, z + 1, Log);   // two boughs
        }

        /// A pine: a trunk, and rings of needles widening down from its tip.
        void Pine(int x, int z, int height)
        {
            int g = top[x + SizeX * z];
            int tip = g + height + 1;
            int lowest = g + Math.Max(2, height / 3);
            for (int y = tip; y >= lowest; y--)
            {
                int j = tip - y;
                int r = j == 0 ? 0 : Math.Max(1, 1 + j / 3 - (j % 2 == 0 ? 1 : 0));
                for (int dz = -r; dz <= r; dz++)
                    for (int dx = -r; dx <= r; dx++)
                        if (dx * dx + dz * dz <= r * r + 1) PutIfEmpty(x + dx, y, z + dz, PineLeaves);
            }
            for (int y = g + 1; y <= g + height; y++) Put(x, y, z, PineLog);
        }

        /// A boulder lying in the grass.
        void Boulder(int x, int z, float r)
        {
            int g = top[x + SizeX * z];
            int reach = (int)Math.Ceiling(r);
            for (int dy = -1; dy <= reach; dy++)
                for (int dz = -reach; dz <= reach; dz++)
                    for (int dx = -reach; dx <= reach; dx++)
                        if (dx * dx + dz * dz + dy * dy * 1.6f < r * r * (0.75f + 0.4f * Grain.Hash01(x + dx, dy, z + dz, 91)))
                            Put(x + dx, g + 1 + dy, z + dz, Stone);
        }

        /// Whether a tree here would stand in the way: on the path or the cottage, or between the eye and them.
        static bool KeepClear(int x, int z)
        {
            if (FromPath(x, z) < 6f) return true;
            if (x > HouseX0 - 8 && x < HouseX1 + 8 && z > HouseZ0 - 10 && z < HouseZ1 + 7) return true;
            if (Dist(x - EyeAtX, z - EyeAtZ) < 16f) return true;
            return z < 84 && Math.Abs(x - 226) < 9;
        }

        void Trees()
        {
            BigTree(198, 60);
            Tree(262, 104, 6, 3.3f, 1); Tree(238, 108, 5, 2.8f, 2); Tree(268, 90, 5, 2.6f, 3);     // round the cottage
            Tree(206, 14, 6, 3.0f, 4); Tree(238, 9, 7, 3.4f, 5); Tree(252, 21, 5, 2.7f, 6);         // behind the eye: their shadows reach
            Tree(190, 24, 6, 3.1f, 7); Tree(262, 40, 5, 2.6f, 8);                                   // forward into the picture late in the day
            Boulder(266, 66, 2.3f); Boulder(207, 88, 1.7f); Boulder(236, 124, 2.0f);

            // scattered over the meadow
            for (int gz = 4; gz < 16; gz++)
                for (int gx = 1; gx < 49; gx++)
                {
                    int x = gx * 9 + (int)(Grain.Hash01(gx, gz, 61) * 9f), z = gz * 9 + (int)(Grain.Hash01(gx, gz, 62) * 9f);
                    if (!OnGrass(x, z) || KeepClear(x, z) || Grain.Hash01(gx, gz, 63) > 0.13f) continue;
                    float pick = Grain.Hash01(gx, gz, 64);
                    if (pick < 0.3f) Pine(x, z, 6 + (int)(pick * 12f));
                    else Tree(x, z, 4 + (int)(pick * 3f), 2.3f + pick, gx * 31 + gz);
                }

            // pine woods on the mountains' lower slopes, thinning out with height
            for (int gz = 23; gz < 64; gz++)
                for (int gx = 1; gx < 89; gx++)
                {
                    int x = gx * 5 + (int)(Grain.Hash01(gx, gz, 65) * 5f), z = gz * 5 + (int)(Grain.Hash01(gx, gz, 66) * 5f);
                    if (!OnGrass(x, z)) continue;
                    int h = top[x + SizeX * z];
                    float chance = 0.5f * Grain.Smooth(80f, 54f, h) * Grain.Smooth(116f, 136f, z);
                    if (Grain.Hash01(gx, gz, 67) > chance) continue;
                    float pick = Grain.Hash01(gx, gz, 68);
                    if (pick < 0.12f && h < 60) Tree(x, z, 4 + (int)(pick * 20f), 2.4f + pick * 3f, gx * 31 + gz);
                    else Pine(x, z, 6 + (int)(pick * 5f));
                }
        }

        /// Tufts of grass and flowers on the meadow, thicker in patches and nearer the eye.
        void SmallThings()
        {
            for (int z = 4; z < 180; z++)
                for (int x = 4; x < SizeX - 4; x++)
                {
                    if (!OnGrass(x, z) || Dist(x - EyeAtX, z - EyeAtZ) < 5f) continue;
                    float near = Grain.Smooth(180f, 60f, z);
                    float patch = Grain.Smooth(0.5f, 0.78f, Grain.Value(x / 13f, z / 13f, 71));
                    float roll = Grain.Hash01(x, z, 72);
                    int y = top[x + SizeX * z] + 1;
                    if (roll < 0.045f * near * (0.3f + patch * 2f))
                        Put(x, y, z, FlowerRed + (int)(Grain.Hash01(x, z, 73) * 4f));
                    else if (roll < 0.05f + 0.11f * near)
                        Put(x, y, z, Grain.Hash01(x, z, 74) < 0.5f ? TuftA : TuftB);
                }
        }

        // ------------------------------------------------------------------ what the painter needs worked out ahead

        /// Fills every empty cell with its distance to the nearest block (see the class's note), in two
        /// sweeps across the land.
        void Distances()
        {
            byte* c = Cells;
            const int row = SizeX, slab = SizeX * SizeZ, all = SizeX * SizeY * SizeZ;
            for (int y = 0, i = 0; y < SizeY; y++)
                for (int z = 0; z < SizeZ; z++)
                    for (int x = 0; x < SizeX; x++, i++)
                    {
                        int v = c[i];
                        if (v < Solid) c[i] = 127;
                        else if (v < Solid + FirstSmall || v >= Solid + Slight)      // (a small thing does not count: see LandPainter.Pass)
                            Tops[(x >> TileShift) + TilesX * (z >> TileShift)] = (byte)Math.Min(255, y + 1);
                    }
            for (int y = 0, i = 0; y < SizeY; y++)
                for (int z = 0; z < SizeZ; z++)
                    for (int x = 0; x < SizeX; x++, i++)
                    {
                        int d = c[i];
                        if (d >= Solid) continue;
                        if (x > 0) { int n = c[i - 1]; n = n >= Solid ? 1 : n + 1; if (n < d) d = n; }
                        if (z > 0) { int n = c[i - row]; n = n >= Solid ? 1 : n + 1; if (n < d) d = n; }
                        if (y > 0) { int n = c[i - slab]; n = n >= Solid ? 1 : n + 1; if (n < d) d = n; }
                        c[i] = (byte)d;
                    }
            for (int y = SizeY - 1, i = all - 1; y >= 0; y--)
                for (int z = SizeZ - 1; z >= 0; z--)
                    for (int x = SizeX - 1; x >= 0; x--, i--)
                    {
                        int d = c[i];
                        if (d >= Solid) continue;
                        if (x < SizeX - 1) { int n = c[i + 1]; n = n >= Solid ? 1 : n + 1; if (n < d) d = n; }
                        if (z < SizeZ - 1) { int n = c[i + row]; n = n >= Solid ? 1 : n + 1; if (n < d) d = n; }
                        if (y < SizeY - 1) { int n = c[i + slab]; n = n >= Solid ? 1 : n + 1; if (n < d) d = n; }
                        c[i] = (byte)d;
                    }
        }

        /// Whether lamplight passes through a cell: empty ones, and those with only a small thing or a slight
        /// shape in them.
        bool Open(int x, int y, int z)
        {
            int v = Cells[Index(x, y, z)];
            return v < Solid || (v >= Solid + FirstSmall && v != Solid + Shaped);
        }

        /// Spreads light from the lamp and the windows through the air round the cottage, a step dimmer with
        /// every cell it travels, so that at night the ground near them glows.
        void Lamplight()
        {
            var queue = new Queue<int>();
            for (int y = 0; y < GlowSizeY; y++)
                for (int z = 0; z < GlowSizeZ; z++)
                    for (int x = 0; x < GlowSizeX; x++)
                    {
                        int kind = KindAt(GlowX + x, GlowY + y, GlowZ + z);
                        int level = kind == Lamp ? 14 : (kind == Window ? 11 : 0);
                        if (kind >= Slight)
                        {
                            // a shaped block that gives light: a lantern, a torch, a pane of a lit window
                            int shape = ShapeAt(Index(GlowX + x, GlowY + y, GlowZ + z));
                            if (shape >= 0) level = ShapeGlow[shape];
                            // (a slight one stands in open air, which its light fills first)
                            if (level != 0 && kind == Slight) { Spread(queue, x, y, z, level + 1); continue; }
                        }
                        if (level == 0) continue;
                        Spread(queue, x - 1, y, z, level); Spread(queue, x + 1, y, z, level);
                        Spread(queue, x, y - 1, z, level); Spread(queue, x, y + 1, z, level);
                        Spread(queue, x, y, z - 1, level); Spread(queue, x, y, z + 1, level);
                    }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                int x = i % GlowSizeX, z = i / GlowSizeX % GlowSizeZ, y = i / (GlowSizeX * GlowSizeZ);
                int level = Glow[i] - 1;
                if (level <= 0) continue;
                Spread(queue, x - 1, y, z, level); Spread(queue, x + 1, y, z, level);
                Spread(queue, x, y - 1, z, level); Spread(queue, x, y + 1, z, level);
                Spread(queue, x, y, z - 1, level); Spread(queue, x, y, z + 1, level);
            }
        }

        void Spread(Queue<int> queue, int x, int y, int z, int level)
        {
            if ((uint)x >= GlowSizeX || (uint)y >= GlowSizeY || (uint)z >= GlowSizeZ) return;
            int i = x + GlowSizeX * (z + GlowSizeZ * y);
            if (Glow[i] >= level || !Open(GlowX + x, GlowY + y, GlowZ + z)) return;
            Glow[i] = (byte)level;
            queue.Enqueue(i);
        }
    }
}
