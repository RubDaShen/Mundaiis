using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Mundaiis
{
    /// What a ray of sight met.
    internal struct Seen
    {
        public float T;                 // how far along the ray
        public int X, Y, Z;             // the cell it is in
        public int Kind;                // what it is made of
        public int Axis, Sign;          // the ray was moving `Sign` (1 or -1) along `Axis` (0 x, 1 y, 2 z) on meeting it: the face met looks the other way
        public int Tone, Up;            // for a small thing: which of its colours, and how high up it (0..15)
        public int Inner;               // for a shaped block: 0 if the face met is one of its cell's own six, or else 1 + how far into the cell it lies (in sixteenths)
    }

    /// What of a look lies behind the clouds (see LandPainter.Look): its colour, as amounts of light times
    /// the share of the look it takes up, and that share (0 none of it .. 1 all). (When the clouds are not
    /// painted apart from the rest, it holds instead what light of the sky the clouds hide, less their own:
    /// added to the look's colour, that gives the look without its clouds. The share then counts for nothing.)
    /// `Starry`: the share of the look that is open sky, where a star may show (see Stars).
    internal struct Back
    {
        public float R, G, B, Share, Starry;

        public void Add(float r, float g, float b, float share) { R += r * share; G += g * share; B += b * share; Share += share; }
    }

    /// Paints the living wallpaper's land as a picture, for one moment of the day.
    ///
    /// For every dot of the picture it follows a ray of sight from the eye out into the land until that meets a
    /// block, then works out that spot's colour: the block's own picture; the blue light of the sky on it, less
    /// of it in a corner or under a tree; and the warm light of the sun (or the moon's), unless more rays from
    /// the spot toward the sun find something in the way, which is what makes the shadows real ones that move
    /// through the day. Several rays, since the sun is wide: that is what makes a shadow's edge soft. Leaves
    /// let some of the light through, and sight too: through the gaps between them it goes on to whatever
    /// lies behind (see Lacework). Then the air in between: haze, and mist over the low ground.
    ///
    /// Where neighbouring dots show different things (an edge), a second pass looks four times within the dot
    /// and averages, so that edges come out smooth. A third pass spreads a glow round whatever is very bright
    /// and draws the sun's rays in the air. The work is shared among several threads, each taking a few rows
    /// at a time.
    internal sealed unsafe class LandPainter : IDisposable
    {
        const int SX = Blockland.SizeX, SY = Blockland.SizeY, SZ = Blockland.SizeZ;
        const float ViewAngle = 50f;        // how much the picture takes in from top to bottom, in degrees
        const float SunWide = 0.018f;       // how wide the sun counts as, for the soft edges of shadows (the tangent of half its angle)
        const int BandRows = 8;
        const int Shrink = 4;               // the glow and the sun's rays are worked out on a picture this many times smaller each way
        const int LaceDeep = 6;             // through how many blocks of leaves, one behind the other, sight goes on by their gaps
        const float LaceLeft = 0.15f;       // ...and how little of a dot may be left showing through them before the looking stops
        const float LaceNear = 1f, LaceFar = 2.5f;      // how small the leaves' picture is seen (see Gap) where its gaps begin to be looked through less, and where not at all
        const float LaceShade = 0.3f;       // how much of their light is left to leaves seen through other leaves close before them: the inside of a tree
        const float LaceClose = 2f, LaceApart = 12f;    // ...how far behind counts as close, in blocks, and from how far they have all their light

        readonly Blockland land;
        readonly BlockArt art;
        readonly float[] ringX = new float[11], ringY = new float[11];     // points spread evenly over the sun's face
        readonly float[] turnX = new float[64], turnY = new float[64];     // a full turn in 64 steps
        readonly float farR, farG, farB;                // the colour, seen from far away, of the ground past the land's edge
        readonly float farLevel, mistFloor, ridgeTop;   // the land's own heights (see Blockland): that ground's, the mist's, the far hills'
        readonly float edge;                            // how near the land's edge things begin to melt into the mist (0: they do not)
        readonly int glowX, glowY, glowZ;               // where in the land the box of lamplight is

        // what one picture is painted with: set by Paint, read by its workers
        Daylight sky;
        byte* pixels, cells, glow, models, roofs, boxKinds;
        byte* frontDots, backDots;          // the two pictures, when it is painted in layers (see PaintLayers); `into`: what they belong to
        Layers into;
        float cloudR, cloudG, cloudB;       // ...and then the colour clouds usually have in this light (see Gather)
        ushort* ids, backs, shapedAs;       // (`ids`, `backs`: for every dot of the picture, the two halves of what Look says it shows)
        int* shapeBoxes, shapedCells;       // the shaped blocks (see Blockland.Boxes)
        float* boxes;
        int shapedMask;
        float* tex, shine, beams, spare, haloes;
        int width, height, stride, pass, nextBand, bands, edges, smallW, smallH;
        float focal, dot, smallReach, lookY, lookZ, upY, upZ, tanAcross, tanDown, eyeX, eyeY, eyeZ, brightFrom;
        bool keyOn, layered, starlit;
        Exception failed;

        /// Set to have a picture being painted given up at once (it is left unfinished).
        public volatile bool Stop;

        /// Set for quicker, plainer pictures: shadows with hard edges. For showing many pictures a second.
        public bool Quick;

        /// Gives back the memory of the land it paints. Call it when no picture is being painted any more.
        public void Dispose() { land.Dispose(); }

        /// Which way the sun comes up over the land it paints (see Blockland.Sunrise).
        public int Sunrise { get { return land.Sunrise; } }

        /// How far up from level its eye looks, in degrees (see Blockland.Tilt).
        public float Tilt { get { return land.Tilt; } }

        /// How many dots of the last picture were on an edge and looked at again (for testing).
        public int Edges { get { return edges; } }

        public LandPainter(Blockland land, BlockArt art)
        {
            this.land = land;
            this.art = art;
            // where on the sun's face the rays that soften a shadow's edge aim: spread evenly over it, in a spiral
            for (int i = 0; i < ringX.Length; i++)
            {
                double far = 0.85 * Math.Sqrt((i + 0.5) / ringX.Length), angle = i * 2.39996323;
                ringX[i] = (float)(far * Math.Cos(angle)); ringY[i] = (float)(far * Math.Sin(angle));
            }
            for (int i = 0; i < turnX.Length; i++)
            {
                turnX[i] = (float)Math.Cos(i * Math.PI / 32.0); turnY[i] = (float)Math.Sin(i * Math.PI / 32.0);
            }

            int ground = (land.FarKind * 3 + BlockArt.Top) * 3;
            farR = art.Mean[ground]; farG = art.Mean[ground + 1]; farB = art.Mean[ground + 2];
            farLevel = land.FarLevel; mistFloor = land.MistFloor; ridgeTop = land.RidgeTop; edge = land.EdgeMist;
            glowX = land.GlowX; glowY = land.GlowY; glowZ = land.GlowZ;
        }

        // ------------------------------------------------------------------ painting a picture

        /// Paints the land as it is in `light` into a picture of 24-bit dots (blue, green, red) held at `scan0`,
        /// each row `stride` bytes on from the one before. `workers` threads share the work, at `priority`.
        public void Paint(IntPtr scan0, int stride, int width, int height, Daylight light, int workers, ThreadPriority priority)
        {
            pixels = (byte*)scan0;
            this.stride = stride;
            try { Run(width, height, light, workers, priority); }
            finally { pixels = null; }
        }

        /// Paints the land as it is in `light` as two pictures, for clouds that move to be drawn between
        /// them (see Layers): what lies behind the clouds, and what lies in front of them. The clouds
        /// themselves are left out. Gives back nothing if the painting was given up (see Stop).
        public Layers PaintLayers(int width, int height, Daylight light, int workers, ThreadPriority priority)
        {
            Layers made = new Layers(width, height, light);
            bool whole = false;
            try
            {
                frontDots = made.Front; backDots = made.Back; into = made; layered = true;
                starlit = light.Stars > Stars.From;
                made.Starry = starlit;
                Clouds.Usual(light, out cloudR, out cloudG, out cloudB);
                Run(width, height, light, workers, priority);
                whole = !Stop;
                if (whole)
                {
                    View view = new View();
                    view.EyeX = eyeX; view.EyeY = eyeY; view.EyeZ = eyeZ;
                    view.LookY = lookY; view.LookZ = lookZ; view.UpY = upY; view.UpZ = upZ;
                    view.TanAcross = tanAcross; view.TanDown = tanDown; view.Focal = focal;
                    view.Width = width; view.Height = height;
                    made.View = view;
                }
            }
            finally
            {
                layered = false; starlit = false; frontDots = null; backDots = null; into = null;
                if (!whole) made.Dispose();
            }
            return whole ? made : null;
        }

        /// Paints a picture: into `pixels`, or in layers (see Paint and PaintLayers, which set that up).
        void Run(int width, int height, Daylight light, int workers, ThreadPriority priority)
        {
            sky = light;
            this.width = width; this.height = height;
            tanDown = (float)Math.Tan(ViewAngle * Math.PI / 360.0);
            tanAcross = tanDown * width / height;
            focal = height * 0.5f / tanDown;
            dot = 1f / focal;                       // how wide one dot of the picture is, a block away from the eye
            smallReach = focal / 16f / 0.6f;        // out where a small thing's little cubes are well under a dot across
            lookY = (float)Math.Sin(land.Tilt * Math.PI / 180.0); lookZ = (float)Math.Cos(land.Tilt * Math.PI / 180.0);
            upY = lookZ; upZ = -lookY;
            eyeX = land.EyeX; eyeY = land.EyeY; eyeZ = land.EyeZ;
            keyOn = light.KeyR + light.KeyG + light.KeyB > 0.0015f;
            brightFrom = 0.85f - 0.45f * light.Dark;        // (at night, when little is bright, less is needed to glow)
            bands = (height + BandRows - 1) / BandRows;
            smallW = (width + Shrink - 1) / Shrink; smallH = (height + Shrink - 1) / Shrink;
            edges = 0;
            failed = null;

            if (land.Cells == null) throw new ObjectDisposedException("Blockland");
            GCHandle holdGlow = GCHandle.Alloc(land.Glow, GCHandleType.Pinned);
            GCHandle holdModels = GCHandle.Alloc(art.Models, GCHandleType.Pinned), holdTex = GCHandle.Alloc(art.Texels, GCHandleType.Pinned);
            GCHandle holdRoof = GCHandle.Alloc(land.Tops, GCHandleType.Pinned);
            GCHandle holdBoxes = GCHandle.Alloc(land.Boxes, GCHandleType.Pinned), holdBoxKinds = GCHandle.Alloc(land.BoxKinds, GCHandleType.Pinned);
            GCHandle holdShapes = GCHandle.Alloc(land.ShapeBoxes, GCHandleType.Pinned), holdShaped = GCHandle.Alloc(land.ShapedCells, GCHandleType.Pinned);
            GCHandle holdShapedAs = GCHandle.Alloc(land.ShapedAs, GCHandleType.Pinned);
            IntPtr idMemory = IntPtr.Zero, smallMemory = IntPtr.Zero;
            try
            {
                // the small pictures: what glows (three numbers a dot), the sky near the sun (one), room to
                // work in (three), and the glow and rays as they come out (three)
                int small = smallW * smallH;
                idMemory = Marshal.AllocHGlobal((IntPtr)((long)width * height * 4));
                smallMemory = Marshal.AllocHGlobal((IntPtr)((long)small * 10 * sizeof(float)));
                cells = land.Cells; glow = (byte*)holdGlow.AddrOfPinnedObject();
                models = (byte*)holdModels.AddrOfPinnedObject(); tex = (float*)holdTex.AddrOfPinnedObject();
                roofs = (byte*)holdRoof.AddrOfPinnedObject();
                boxes = (float*)holdBoxes.AddrOfPinnedObject(); boxKinds = (byte*)holdBoxKinds.AddrOfPinnedObject();
                shapeBoxes = (int*)holdShapes.AddrOfPinnedObject(); shapedCells = (int*)holdShaped.AddrOfPinnedObject();
                shapedAs = (ushort*)holdShapedAs.AddrOfPinnedObject(); shapedMask = land.ShapedMask;
                ids = (ushort*)idMemory; backs = ids + (long)width * height;
                shine = (float*)smallMemory; beams = shine + small * 3; spare = beams + small; haloes = spare + small * 3;
                for (int i = 0; i < small * 4; i++) shine[i] = 0f;
                for (pass = 0; pass < 3 && failed == null; pass++)
                {
                    if (pass == 2)
                    {
                        if (Stop || !Spread()) break;
                        if (layered) into.KeepGlow(haloes, smallW, smallH, Shrink);     // (the clouds will want the same glow: see Clouds.Paint)
                    }
                    nextBand = 0;
                    Thread[] threads = new Thread[Math.Max(1, workers)];
                    try
                    {
                        for (int i = 0; i < threads.Length; i++)
                        {
                            threads[i] = new Thread(Work);
                            threads[i].IsBackground = true;
                            threads[i].Priority = priority;
                            threads[i].Start();
                        }
                    }
                    catch (Exception e)
                    {
                        if (failed == null) failed = e;         // (the threads already going stop at their next few rows)
                        throw;
                    }
                    finally
                    {
                        // never leave while a thread is still painting: the memory they paint from and into is about to go
                        foreach (Thread thread in threads) if (thread != null && thread.IsAlive) thread.Join();
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(idMemory); Marshal.FreeHGlobal(smallMemory);
                holdGlow.Free(); holdModels.Free(); holdTex.Free(); holdRoof.Free();
                holdBoxes.Free(); holdBoxKinds.Free(); holdShapes.Free(); holdShaped.Free(); holdShapedAs.Free();
                cells = null; glow = null; roofs = null; models = null; tex = null; ids = null; backs = null;
                boxes = null; boxKinds = null; shapeBoxes = null; shapedCells = null; shapedAs = null;
                shine = null; beams = null; spare = null; haloes = null;
            }
            if (failed != null) throw new InvalidOperationException("The land could not be painted.", failed);
        }

        /// One worker: takes the next few rows nobody has taken yet, until there are none left.
        void Work()
        {
            try
            {
                for (;;)
                {
                    int band = Interlocked.Increment(ref nextBand) - 1;
                    if (band >= bands || failed != null || Stop) return;
                    int from = band * BandRows, to = Math.Min(height, from + BandRows);
                    for (int y = from; y < to; y++)
                    {
                        if (layered) { if (pass == 0) RowLayers(y); else if (pass == 1) SoftenLayers(y); else FinishLayers(y); }
                        else if (pass == 0) Row(y);
                        else if (pass == 1) Soften(y);
                        else Finish(y);
                    }
                }
            }
            catch (Exception e) { failed = e; }
        }

        /// First pass: one look through the middle of each dot of a row. Also notes what each dot showed,
        /// and gathers, small, what is bright enough to glow and how much sky near the sun shows.
        void Row(int y)
        {
            byte* p = pixels + (long)y * stride;
            ushort* id = ids + (long)y * width, back = backs + (long)y * width;
            float* lit = shine + (y / Shrink) * smallW * 3, beam = beams + (y / Shrink) * smallW;
            const float part = 1f / (Shrink * Shrink);
            for (int x = 0; x < width; x++, p += 3)
            {
                float r, g, b, ray;
                Back hid = new Back();
                int shows = Through(x + 0.5f, y + 0.5f, false, out r, out g, out b, out ray, ref hid);
                id[x] = (ushort)shows; back[x] = (ushort)(shows >> 16);
                bool clouded = hid.R != 0f || hid.G != 0f || hid.B != 0f;
                float cr = r + hid.R, cg = g + hid.G, cb = b + hid.B;       // (the dot as it would be without its cloud)
                Film.Grade(sky, ref r, ref g, ref b);
                float n = Film.Noise[(x & 63) + ((y & 63) << 6)];
                p[2] = Film.Byte(Film.Curve[Film.Slot(r)] + n); p[1] = Film.Byte(Film.Curve[Film.Slot(g)] + n); p[0] = Film.Byte(Film.Curve[Film.Slot(b)] + n);
                // (the clouds themselves spread no glow: what glows is the dot without them)
                if (clouded) Film.Grade(sky, ref cr, ref cg, ref cb); else { cr = r; cg = g; cb = b; }
                float most = cr > cg ? (cr > cb ? cr : cb) : (cg > cb ? cg : cb);
                if (most > brightFrom)
                {
                    float k = (most - brightFrom) / most * part;
                    if (most > 4f) k *= 4f / most;
                    float* s = lit + (x / Shrink) * 3;
                    s[0] += cr * k; s[1] += cg * k; s[2] += cb * k;
                }
                if (ray > 0f) beam[x / Shrink] += ray * part;
            }
        }

        /// Whether two dots show the same thing, going by the two halves of what Look says of each. Where
        /// both show the same face of leaves (see Lacework), a dot of leaf and a dot of gap count as the
        /// same, since the leaves' picture is itself smooth where the two meet. Two dots of gap with
        /// different things behind them do not, nor two dots of leaf of which only one is in the sun.
        static bool Alike(int id, int back, int otherId, int otherBack)
        {
            return id == otherId && (back == otherBack || (back < 8) != (otherBack < 8));
        }

        /// Second pass: each dot that shows something else than a neighbour does is on an edge. It is looked
        /// through four more times, spread over the dot, and becomes their average.
        void Soften(int y)
        {
            byte* p = pixels + (long)y * stride;
            ushort* id = ids + (long)y * width, back = backs + (long)y * width;
            int count = 0;
            for (int x = 0; x < width; x++, p += 3)
            {
                int me = id[x], mine = back[x];
                if ((x == 0 || Alike(me, mine, id[x - 1], back[x - 1])) && (x == width - 1 || Alike(me, mine, id[x + 1], back[x + 1]))
                    && (y == 0 || Alike(me, mine, id[x - width], back[x - width]))
                    && (y == height - 1 || Alike(me, mine, id[x + width], back[x + width]))) continue;
                float r, g, b, ray, sr, sg, sb;
                Back none = new Back();
                Through(x + 0.375f, y + 0.125f, true, out r, out g, out b, out ray, ref none);
                Film.Grade(sky, ref r, ref g, ref b);
                sr = Film.Bend[Film.Slot(r)]; sg = Film.Bend[Film.Slot(g)]; sb = Film.Bend[Film.Slot(b)];
                Through(x + 0.875f, y + 0.375f, true, out r, out g, out b, out ray, ref none);
                Film.Grade(sky, ref r, ref g, ref b);
                sr += Film.Bend[Film.Slot(r)]; sg += Film.Bend[Film.Slot(g)]; sb += Film.Bend[Film.Slot(b)];
                Through(x + 0.125f, y + 0.625f, true, out r, out g, out b, out ray, ref none);
                Film.Grade(sky, ref r, ref g, ref b);
                sr += Film.Bend[Film.Slot(r)]; sg += Film.Bend[Film.Slot(g)]; sb += Film.Bend[Film.Slot(b)];
                Through(x + 0.625f, y + 0.875f, true, out r, out g, out b, out ray, ref none);
                Film.Grade(sky, ref r, ref g, ref b);
                sr += Film.Bend[Film.Slot(r)]; sg += Film.Bend[Film.Slot(g)]; sb += Film.Bend[Film.Slot(b)];
                float n = Film.Noise[(x & 63) + ((y & 63) << 6)];
                p[2] = Film.Byte(Film.Stored[(int)(sr * 2048f)] + n); p[1] = Film.Byte(Film.Stored[(int)(sg * 2048f)] + n); p[0] = Film.Byte(Film.Stored[(int)(sb * 2048f)] + n);
                count++;
            }
            Interlocked.Add(ref edges, count);
        }

        /// Third pass: adds the glow and the sun's rays (worked out small by Spread) to each dot of a row.
        void Finish(int y)
        {
            byte* p = pixels + (long)y * stride;
            float fy = (y + 0.5f) / Shrink - 0.5f;
            int y0 = Floor(fy);
            float ty = fy - y0;
            int ya = y0 < 0 ? 0 : y0, yb = y0 + 1 >= smallH ? smallH - 1 : y0 + 1;
            float* rowA = haloes + ya * smallW * 3, rowB = haloes + yb * smallW * 3;
            for (int x = 0; x < width; x++, p += 3)
            {
                float fx = (x + 0.5f) / Shrink - 0.5f;
                int x0 = Floor(fx);
                float tx = fx - x0;
                int xa = (x0 < 0 ? 0 : x0) * 3, xb = (x0 + 1 >= smallW ? smallW - 1 : x0 + 1) * 3;
                float wa = (1f - tx) * (1f - ty), wb = tx * (1f - ty), wc = (1f - tx) * ty, wd = tx * ty;
                float r = rowA[xa] * wa + rowA[xb] * wb + rowB[xa] * wc + rowB[xb] * wd;
                float g = rowA[xa + 1] * wa + rowA[xb + 1] * wb + rowB[xa + 1] * wc + rowB[xb + 1] * wd;
                float b = rowA[xa + 2] * wa + rowA[xb + 2] * wb + rowB[xa + 2] * wc + rowB[xb + 2] * wd;
                if (r < 0.0003f && g < 0.0003f && b < 0.0003f) continue;
                // light over light, as on a screen: it brightens what is dark and never goes past white
                float was = Film.Shown[p[2]], n = Film.Noise[((x + 23) & 63) + (((y + 41) & 63) << 6)];
                p[2] = Film.Byte(Film.Stored[(int)((was + (1f - was) * (1f - (float)Math.Exp(-r))) * 8192f)] + n);
                was = Film.Shown[p[1]];
                p[1] = Film.Byte(Film.Stored[(int)((was + (1f - was) * (1f - (float)Math.Exp(-g))) * 8192f)] + n);
                was = Film.Shown[p[0]];
                p[0] = Film.Byte(Film.Stored[(int)((was + (1f - was) * (1f - (float)Math.Exp(-b))) * 8192f)] + n);
            }
        }

        // ------------------------------------------------------------------ the same three passes, in layers

        static readonly float[] SpotX = { 0.375f, 0.875f, 0.125f, 0.625f }, SpotY = { 0.125f, 0.375f, 0.625f, 0.875f };     // where in a dot on an edge the four further looks go

        /// First pass when the picture is painted in layers (see PaintLayers): as Row, but what of each dot
        /// lies behind the clouds goes to one picture and the rest to the other.
        void RowLayers(int y)
        {
            byte* f = frontDots + (long)y * width * 4, k = backDots + (long)y * width * 4;
            ushort* id = ids + (long)y * width, behind = backs + (long)y * width;
            float* lit = shine + (y / Shrink) * smallW * 3, beam = beams + (y / Shrink) * smallW;
            float* sum = stackalloc float[14];
            const float part = 1f / (Shrink * Shrink);
            for (int x = 0; x < width; x++, f += 4, k += 4)
            {
                float r, g, b, ray;
                Back far = new Back();
                int shows = Through(x + 0.5f, y + 0.5f, false, out r, out g, out b, out ray, ref far);
                id[x] = (ushort)shows; behind[x] = (ushort)(shows >> 16);
                float n = Film.Noise[(x & 63) + ((y & 63) << 6)];
                if (far.Share > 0.002f && far.Share < 0.998f)
                {
                    // part land, part sky: through the gaps between leaves
                    for (int i = 0; i < 14; i++) sum[i] = 0f;
                    Gather(r, g, b, ref far, sum);
                    Split(sum, 1, n, f, k);
                    Film.Grade(sky, ref r, ref g, ref b);
                }
                else
                {
                    Film.Grade(sky, ref r, ref g, ref b);
                    byte vr = Film.Byte(Film.Curve[Film.Slot(r)] + n), vg = Film.Byte(Film.Curve[Film.Slot(g)] + n), vb = Film.Byte(Film.Curve[Film.Slot(b)] + n);
                    if (far.Share > 0.5f)
                    {
                        k[2] = vr; k[1] = vg; k[0] = vb;
                        k[3] = starlit ? Film.Byte(255f - 255f * far.Starry) : (byte)255;     // (see Split)
                        f[0] = f[1] = f[2] = f[3] = 0;
                    }
                    else
                    {
                        f[2] = vr; f[1] = vg; f[0] = vb; f[3] = 255;
                        k[0] = k[1] = k[2] = 0; k[3] = 255;
                    }
                }
                float most = r > g ? (r > b ? r : b) : (g > b ? g : b);
                if (most > brightFrom)
                {
                    float much = (most - brightFrom) / most * part;
                    if (most > 4f) much *= 4f / most;
                    float* s = lit + (x / Shrink) * 3;
                    s[0] += r * much; s[1] += g * much; s[2] += b * much;
                }
                if (ray > 0f) beam[x / Shrink] += ray * part;
            }
        }

        /// Adds one look through a dot to the sums its two layers are worked out from (see Split): the
        /// look's colour as it is, and as it would be with a cloud behind the land; and the colour of what
        /// lies behind the clouds by itself, clear and with a cloud before it. (Fourteen sums: three
        /// colours of each, in that order; how much of the looks lies behind the clouds; and how much of
        /// them is open sky, where a star may show.)
        void Gather(float r, float g, float b, ref Back far, float* sum)
        {
            const float cover = 0.9f;
            float open = far.Share > 1f ? 1f : far.Share, cr = r, cg = g, cb = b;
            Film.Grade(sky, ref cr, ref cg, ref cb);
            float fr = Film.Bend[Film.Slot(cr)], fg = Film.Bend[Film.Slot(cg)], fb = Film.Bend[Film.Slot(cb)];
            sum[0] += fr; sum[1] += fg; sum[2] += fb;
            if (open <= 0.002f) { sum[3] += fr; sum[4] += fg; sum[5] += fb; return; }
            cr = r + (cloudR * open - far.R) * cover; cg = g + (cloudG * open - far.G) * cover; cb = b + (cloudB * open - far.B) * cover;
            Film.Grade(sky, ref cr, ref cg, ref cb);
            sum[3] += Film.Bend[Film.Slot(cr)]; sum[4] += Film.Bend[Film.Slot(cg)]; sum[5] += Film.Bend[Film.Slot(cb)];
            float each = 1f / open, br = far.R * each, bg = far.G * each, bb = far.B * each;
            cr = br; cg = bg; cb = bb;
            Film.Grade(sky, ref cr, ref cg, ref cb);
            sum[6] += open * Film.Bend[Film.Slot(cr)]; sum[7] += open * Film.Bend[Film.Slot(cg)]; sum[8] += open * Film.Bend[Film.Slot(cb)];
            cr = br + (cloudR - br) * cover; cg = bg + (cloudG - bg) * cover; cb = bb + (cloudB - bb) * cover;
            Film.Grade(sky, ref cr, ref cg, ref cb);
            sum[9] += open * Film.Bend[Film.Slot(cr)]; sum[10] += open * Film.Bend[Film.Slot(cg)]; sum[11] += open * Film.Bend[Film.Slot(cb)];
            sum[12] += open;
            sum[13] += far.Starry > open ? open : far.Starry;
        }

        /// Works out a dot's two layers (`f` in front, `k` behind) from the sums of `looks` looks through it
        /// (see Gather). Layers are laid over one another as the screen stores them, which is not how light
        /// adds up. So the dot in front is given the colour and the see-through that make the two together
        /// come out right both ways: with clear sky behind the land, and with a cloud there.
        ///
        /// The dot behind covers all of what is under it, but for a picture whose light has stars. There
        /// its cover is how much of it is not open sky, and its colours are stored as they are, not times
        /// that cover: laid over the stars (see Stars), open sky then adds its own light to theirs, and
        /// land that stands up among the clouds hides them, and so does the moon.
        void Split(float* sum, int looks, float n, byte* f, byte* k)
        {
            float each = 1f / looks, open = sum[12] * each;
            float fr = Film.Stored[(int)(sum[0] * each * 8192f)], fg = Film.Stored[(int)(sum[1] * each * 8192f)], fb = Film.Stored[(int)(sum[2] * each * 8192f)];
            if (open <= 0.002f)
            {
                f[2] = Film.Byte(fr + n); f[1] = Film.Byte(fg + n); f[0] = Film.Byte(fb + n); f[3] = 255;
                k[0] = k[1] = k[2] = 0; k[3] = 255;
                return;
            }
            float share = 1f / sum[12];
            float dr = Film.Stored[(int)(sum[6] * share * 8192f)], dg = Film.Stored[(int)(sum[7] * share * 8192f)], db = Film.Stored[(int)(sum[8] * share * 8192f)];
            k[2] = Film.Byte(dr + n); k[1] = Film.Byte(dg + n); k[0] = Film.Byte(db + n);
            k[3] = starlit ? Film.Byte(255f - 255f * sum[13] * share) : (byte)255;
            if (open >= 0.998f) { f[0] = f[1] = f[2] = f[3] = 0; return; }
            // how much of the dot behind shows through: as much as makes a cloud there change the two together the way it should
            float ar = Film.Stored[(int)(sum[9] * share * 8192f)] - dr, ag = Film.Stored[(int)(sum[10] * share * 8192f)] - dg, ab = Film.Stored[(int)(sum[11] * share * 8192f)] - db;
            float across = ar * ar + ag * ag + ab * ab, through = open;
            if (across > 12f)
                through = ((Film.Stored[(int)(sum[3] * each * 8192f)] - fr) * ar + (Film.Stored[(int)(sum[4] * each * 8192f)] - fg) * ag + (Film.Stored[(int)(sum[5] * each * 8192f)] - fb) * ab) / across;
            int cover = 255 - (int)((through < 0f ? 0f : (through > 1f ? 1f : through)) * 255f + 0.5f);
            through = (255 - cover) * (1f / 255f);
            // ...and the colour that, over the dot behind as that is stored, gives the look as it is
            f[2] = Film.Byte(fr + n - through * k[2]); f[1] = Film.Byte(fg + n - through * k[1]); f[0] = Film.Byte(fb + n - through * k[0]); f[3] = (byte)cover;
        }

        /// Second pass in layers: as Soften, for both pictures.
        void SoftenLayers(int y)
        {
            byte* f = frontDots + (long)y * width * 4, k = backDots + (long)y * width * 4;
            ushort* id = ids + (long)y * width, back = backs + (long)y * width;
            float* sum = stackalloc float[14];
            int count = 0;
            for (int x = 0; x < width; x++, f += 4, k += 4)
            {
                int me = id[x], mine = back[x];
                if ((x == 0 || Alike(me, mine, id[x - 1], back[x - 1])) && (x == width - 1 || Alike(me, mine, id[x + 1], back[x + 1]))
                    && (y == 0 || Alike(me, mine, id[x - width], back[x - width]))
                    && (y == height - 1 || Alike(me, mine, id[x + width], back[x + width]))) continue;
                for (int i = 0; i < 14; i++) sum[i] = 0f;
                for (int look = 0; look < 4; look++)
                {
                    float r, g, b, ray;
                    Back far = new Back();
                    Through(x + SpotX[look], y + SpotY[look], true, out r, out g, out b, out ray, ref far);
                    Gather(r, g, b, ref far, sum);
                }
                Split(sum, 4, Film.Noise[(x & 63) + ((y & 63) << 6)], f, k);
                count++;
            }
            Interlocked.Add(ref edges, count);
        }

        /// Third pass in layers: as Finish, for both pictures.
        void FinishLayers(int y)
        {
            byte* f = frontDots + (long)y * width * 4, k = backDots + (long)y * width * 4;
            float fy = (y + 0.5f) / Shrink - 0.5f;
            int y0 = Floor(fy);
            float ty = fy - y0;
            int ya = y0 < 0 ? 0 : y0, yb = y0 + 1 >= smallH ? smallH - 1 : y0 + 1;
            float* rowA = haloes + ya * smallW * 3, rowB = haloes + yb * smallW * 3;
            for (int x = 0; x < width; x++, f += 4, k += 4)
            {
                float fx = (x + 0.5f) / Shrink - 0.5f;
                int x0 = Floor(fx);
                float tx = fx - x0;
                int xa = (x0 < 0 ? 0 : x0) * 3, xb = (x0 + 1 >= smallW ? smallW - 1 : x0 + 1) * 3;
                float wa = (1f - tx) * (1f - ty), wb = tx * (1f - ty), wc = (1f - tx) * ty, wd = tx * ty;
                float r = rowA[xa] * wa + rowA[xb] * wb + rowB[xa] * wc + rowB[xb] * wd;
                float g = rowA[xa + 1] * wa + rowA[xb + 1] * wb + rowB[xa + 1] * wc + rowB[xb + 1] * wd;
                float b = rowA[xa + 2] * wa + rowA[xb + 2] * wb + rowB[xa + 2] * wc + rowB[xb + 2] * wd;
                if (r < 0.0003f && g < 0.0003f && b < 0.0003f) continue;
                float n = Film.Noise[((x + 23) & 63) + (((y + 41) & 63) << 6)];
                r = 1f - (float)Math.Exp(-r); g = 1f - (float)Math.Exp(-g); b = 1f - (float)Math.Exp(-b);
                int cover = f[3];
                if (cover != 255) { k[2] = Film.Lit(k[2], r, n); k[1] = Film.Lit(k[1], g, n); k[0] = Film.Lit(k[0], b, n); }
                if (cover == 255) { f[2] = Film.Lit(f[2], r, n); f[1] = Film.Lit(f[1], g, n); f[0] = Film.Lit(f[0], b, n); }
                else if (cover != 0)
                {
                    // (a see-through dot's colour is stored times its cover)
                    float whole = 255f / cover, held = cover * (1f / 255f);
                    f[2] = Film.Byte(Film.Lit(Film.Byte(f[2] * whole), r, 0f) * held + n);
                    f[1] = Film.Byte(Film.Lit(Film.Byte(f[1] * whole), g, 0f) * held + n);
                    f[0] = Film.Byte(Film.Lit(Film.Byte(f[0] * whole), b, 0f) * held + n);
                }
            }
        }

        /// Between the second pass and the third: works out, small, the glow round whatever is very bright
        /// and the rays of the sun (or the moon) in the air. False if this picture has neither.
        bool Spread()
        {
            int w = smallW, h = smallH, n = w * h;
            bool any = false;
            for (int i = 0; i < n * 3; i++) haloes[i] = 0f;
            for (int i = 0; i < n * 3 && !any; i++) any = shine[i] > 0.002f;
            if (any)
            {
                // the glow: what is bright, spread out three times over, each time wider and fainter
                float much = sky.Glow;
                Blur(shine, spare, w, h, 3, Math.Max(1, (int)(h * 0.006f + 0.5f)));
                for (int i = 0; i < n * 3; i++) haloes[i] += 0.50f * much * shine[i];
                Blur(shine, spare, w, h, 3, Math.Max(2, (int)(h * 0.02f + 0.5f)));
                for (int i = 0; i < n * 3; i++) haloes[i] += 0.32f * much * shine[i];
                Blur(shine, spare, w, h, 3, Math.Max(3, (int)(h * 0.06f + 0.5f)));
                for (int i = 0; i < n * 3; i++) haloes[i] += 0.26f * much * shine[i];
            }

            // The rays: where the picture shows something between a dot and the sun, less of the sun's light
            // is in the air along that line of sight. So each dot takes the share of bright sky near the sun
            // along the straight line, in the picture, from it to the sun; fainter the farther from the sun.
            float ahead = sky.KeyY * lookY + sky.KeyZ * lookZ;
            if (ahead > 0.25f && sky.ShaftR + sky.ShaftG + sky.ShaftB > 0.02f)
            {
                float sunX = (sky.KeyX / ahead / tanAcross * 0.5f + 0.5f) * width / Shrink - 0.5f;
                float sunY = (0.5f - (sky.KeyY * upY + sky.KeyZ * upZ) / ahead / tanDown * 0.5f) * height / Shrink - 0.5f;
                if (sunX > -0.6f * w && sunX < 1.6f * w && sunY > -0.8f * h && sunY < 1.5f * h)
                {
                    const int steps = 44;
                    float reach = 1f / (0.85f * h);
                    for (int y = 0; y < h; y++)
                    {
                        if (Stop) return false;
                        for (int x = 0; x < w; x++)
                        {
                            float vx = (sunX - x) * (1f / steps), vy = (sunY - y) * (1f / steps), start = Grain.Hash01(x, y, 77);
                            float sx = x + vx * start + 0.5f, sy = y + vy * start + 0.5f, sum = 0f;
                            for (int k = 0; k < steps; k++, sx += vx, sy += vy)
                            {
                                int ix = Floor(sx), iy = Floor(sy);
                                if ((uint)ix < (uint)w && (uint)iy < (uint)h) sum += beams[ix + iy * w];
                            }
                            float far = (float)Math.Sqrt((sunX - x) * (sunX - x) + (sunY - y) * (sunY - y)) * reach;
                            spare[x + y * w] = sum * (1f / steps) * (float)Math.Exp(-far * far);
                        }
                    }
                    Blur(spare, spare + n, w, h, 1, 2);
                    float sr = 1.8f * sky.ShaftR, sg = 1.8f * sky.ShaftG, sb = 1.8f * sky.ShaftB;
                    for (int i = 0; i < n; i++)
                    {
                        float s = spare[i];
                        haloes[i * 3] += sr * s; haloes[i * 3 + 1] += sg * s; haloes[i * 3 + 2] += sb * s;
                    }
                    any = true;
                }
            }
            return any;
        }

        /// Blurs a small picture (of `channels` numbers a dot) out to about `radius` dots each way, softly,
        /// with `room` (as large) to work in.
        static void Blur(float* picture, float* room, int w, int h, int channels, int radius)
        {
            for (int turn = 0; turn < 3; turn++)
            {
                Box(picture, room, h, w, channels, radius, channels, w * channels);       // along the rows
                Box(room, picture, w, h, channels, radius, w * channels, channels);       // down the columns
            }
        }

        /// Each number along each line becomes the average of those within `radius` of it on the line.
        static void Box(float* from, float* to, int lines, int length, int channels, int radius, int step, int lineStep)
        {
            float scale = 1f / (2 * radius + 1);
            int last = length - 1;
            for (int line = 0; line < lines; line++)
                for (int c = 0; c < channels; c++)
                {
                    float* a = from + line * lineStep + c, o = to + line * lineStep + c;
                    float sum = a[0] * (radius + 1);
                    for (int i = 1; i <= radius; i++) sum += a[(i > last ? last : i) * step];
                    for (int i = 0; i < length; i++)
                    {
                        o[i * step] = sum * scale;
                        int add = i + radius + 1, drop = i - radius;
                        sum += a[(add > last ? last : add) * step] - a[(drop < 0 ? 0 : drop) * step];
                    }
                }
        }

        static int Floor(float v) { int i = (int)v; return v < i ? i - 1 : i; }

        static float Unit(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }

        /// A number that tells one thing seen from another: dots whose numbers differ lie on an edge.
        static int Id(int a, int b, int c) { return (int)(Grain.Hash(a, b, c) % 65528u) + 8; }

        /// What shows through a point of the picture (in dots, from its top left corner). `ray`: how much
        /// of the bright sky near the sun shows there (for the sun's rays: see Spread). `far`: see Look.
        int Through(float sx, float sy, bool again, out float r, out float g, out float b, out float ray, ref Back far)
        {
            float across = (2f * sx / width - 1f) * tanAcross, upward = (1f - 2f * sy / height) * tanDown;
            float dx = across, dy = lookY + upward * upY, dz = lookZ + upward * upZ;
            float inv = 1f / (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
            // A number 0..1 that differs from each dot to the next, evenly, in no pattern the eye can pick
            // out. It turns the rays that soften a shadow's edge, so that what grain they leave is fine.
            float spin = 0.26844224f * sx + 0.0233486f * sy;
            spin = 52.9829189f * (spin - (int)spin);
            spin -= (int)spin;
            if (again) spin += 1f;      // (one of the four further looks through a dot on an edge: see Sun)
            return Look(eyeX, eyeY, eyeZ, dx * inv, dy * inv, dz * inv, 0f, spin, out r, out g, out b, out ray, ref far);
        }

        /// What is seen from a spot in a direction: its colour, as amounts of light, and its Id. `before` is
        /// how far sight had already come to reach the spot (not 0 for what is seen mirrored in water).
        ///
        /// What it gives back is two numbers in one. The lower sixteen bits are the Id of what is seen. The
        /// upper sixteen are 0, except where sight goes on through the gaps of a block of leaves (see
        /// Lacework).
        ///
        /// When the picture is painted in layers (see PaintLayers), the eye's own looks leave the clouds
        /// out, and what of the look lies behind the clouds is also added to `far`: the sky, and land that
        /// stands up among the clouds.
        int Look(float ox, float oy, float oz, float dx, float dy, float dz, float before, float spin, out float r, out float g, out float b, out float ray, ref Back far)
        {
            ray = 0f;
            bool apart = layered && before <= 0f;
            int id;
            Seen seen = new Seen();
            if (!March(ox, oy, oz, dx, dy, dz, 900f, before > 0f ? 0f : smallReach, ref seen))
                return Beyond(ox, oy, oz, dx, dy, dz, before, !apart, 1f, out r, out g, out b, out ray, ref far);
            // (what is seen mirrored in water is rippled and dim: leaves are whole blocks there, as they are painted)
            if (before <= 0f && Lacy(ref seen)) return Lacework(ref seen, ox, oy, oz, dx, dy, dz, spin, out r, out g, out b, out ray, ref far);
            id = Shade(ref seen, ox, oy, oz, dx, dy, dz, before, spin, false, !apart, out r, out g, out b);
            if (apart && oy + dy * seen.T > Clouds.Low) far.Add(r, g, b, 1f);
            return id;
        }

        /// The colour of whatever a ray met (see March), and its Id. (`plain`: see ShadeBlock. `clouded`: see Veil.)
        int Shade(ref Seen seen, float ox, float oy, float oz, float dx, float dy, float dz, float before, float spin, bool plain, bool clouded, out float r, out float g, out float b)
        {
            int id;
            bool sunny;
            if (seen.Kind >= Blockland.FirstSmall) id = ShadeSmall(ref seen, ox, oy, oz, dx, dy, dz, spin, out r, out g, out b);
            else if (seen.Kind == Blockland.Water && before <= 0f && seen.Axis == 1 && seen.Sign < 0)
                id = ShadeWater(ref seen, ox, oy, oz, dx, dy, dz, spin, out r, out g, out b);
            else id = ShadeBlock(ref seen, ox, oy, oz, dx, dy, dz, before, spin, 0f, plain, 1f, out r, out g, out b, out sunny);
            Veil(ref seen, ox, oy, oz, dx, dy, dz, clouded, ref r, ref g, ref b);
            return id;
        }

        /// What lies between the eye and a thing a ray met, drawn over the thing's colour: the mist at the
        /// land's edge, and a cloud, if the thing stands up among them. (`clouded` false: not the cloud,
        /// since the clouds are painted apart from the land.)
        void Veil(ref Seen seen, float ox, float oy, float oz, float dx, float dy, float dz, bool clouded, ref float r, ref float g, ref float b)
        {
            if (edge > 0f) Melt(ref r, ref g, ref b, ox + dx * seen.T, oz + dz * seen.T, dx, dz);
            if (clouded && oy + dy * seen.T > Clouds.Low)
            {
                // it stands up into the clouds' height: one of them may be this side of it
                float cr, cg, cb, veil, cover = Clouds.At(sky, dot, ox, oy, oz, dx, dy, dz, seen.T, out cr, out cg, out cb, out veil);
                if (cover > 0f) { r = cr + r * (1f - cover); g = cg + g * (1f - cover); b = cb + b * (1f - cover); }
            }
        }

        /// Whether what a ray met is a whole block of leaves, whose gaps sight goes on through. (Not a shaped
        /// block made of leaves, a vine or a lily pad: those are painted as they always were.)
        bool Lacy(ref Seen seen)
        {
            return (seen.Kind == Blockland.Leaves || seen.Kind == Blockland.PineLeaves) && cells[seen.X + SX * (seen.Z + SZ * seen.Y)] == 128 + seen.Kind;
        }

        /// What is seen where a ray meets a block of leaves. Leaves have gaps between them (see BlockArt.Gap),
        /// and through a gap the ray goes on: to the block of leaves behind, perhaps, and through a gap in
        /// that one too, until it meets something solid or the sky. So one dot of the picture may show
        /// several things, each as far as those before it leave room. This adds them up, the nearest first.
        /// `seen` is the block the ray met first.
        ///
        /// It stops at the `LaceDeep`th block of leaves, one behind the other, which is painted whole; and
        /// sooner once so little of the dot is left to fill that it would hardly show.
        ///
        /// It gives back two numbers in one (see Look). The lower is the face of leaves met first, the same
        /// for all of that face. The upper tells the dots of the face apart (see Alike): 1 or 2 for a dot
        /// that is mostly leaf (in the sun, or not), and for a dot that is mostly gap the Id of what shows
        /// through it, which is 8 at the least.
        ///
        /// (`far`: see Look. Each thing the dot shows is in front of the clouds or behind them by itself.)
        int Lacework(ref Seen seen, float ox, float oy, float oz, float dx, float dy, float dz, float spin, out float r, out float g, out float b, out float ray, ref Back far)
        {
            r = g = b = ray = 0f;
            float left = 1f, cr, cg, cb;            // (`left`: how much of the dot is still to be filled)
            float light = 1f;                       // (how much of its light the face of leaves at hand has: see LaceShade)
            int front = 0, back = 0;
            Seen next = new Seen();
            for (int deep = 0; ; deep++)
            {
                // a face of leaves: how much of the spot is gap, and the leaves' colour in the rest of it
                float gap = deep < LaceDeep ? Gap(ref seen, ox, oy, oz, dx, dy, dz) : 0f;
                int id = LeafId(ref seen);
                if (gap < 0.004f) gap = 0f; else if (gap > 0.996f) gap = 1f;
                if (gap < 1f)
                {
                    bool sunny;
                    ShadeBlock(ref seen, ox, oy, oz, dx, dy, dz, 0f, spin, gap, deep > 0, light, out cr, out cg, out cb, out sunny);
                    Veil(ref seen, ox, oy, oz, dx, dy, dz, !layered, ref cr, ref cg, ref cb);
                    float part = left * (1f - gap);
                    r += cr * part; g += cg * part; b += cb * part;
                    if (layered && oy + dy * seen.T > Clouds.Low) far.Add(cr, cg, cb, part);
                    if (deep == 0 && gap <= 0.5f) back = sunny ? 1 : 2;
                }
                if (deep == 0) front = id; else if (back == 0) back = id;
                left *= gap;
                if (left < LaceLeft) break;

                // on through the gap and out of this block: to more leaves, to something else, or to nothing
                if (!Onward(ox, oy, oz, dx, dy, dz, seen.T, seen.X, seen.Y, seen.Z, true, 900f, smallReach, ref next))
                {
                    id = Beyond(ox, oy, oz, dx, dy, dz, 0f, !layered, left, out cr, out cg, out cb, out ray, ref far);
                    ray *= left;
                }
                else if (Lacy(ref next))
                {
                    light = LaceShade + (1f - LaceShade) * Grain.Smooth(LaceClose, LaceApart, next.T - seen.T);
                    seen = next;
                    continue;
                }
                else
                {
                    id = Shade(ref next, ox, oy, oz, dx, dy, dz, 0f, spin, true, !layered, out cr, out cg, out cb);
                    if (layered && oy + dy * next.T > Clouds.Low) far.Add(cr, cg, cb, left);
                }
                r += cr * left; g += cg * left; b += cb * left;
                if (back == 0) back = id < 8 ? id + 8 : id;
                return front | (back << 16);
            }
            // (the little that would still have shown through is made up for by what does show)
            if (left > 0f)
            {
                float more = 1f / (1f - left);
                r *= more; g *= more; b *= more;
                far.R *= more; far.G *= more; far.B *= more; far.Share *= more;
            }
            return front | (back << 16);
        }

        /// How much of a spot on a face of a block of leaves is gap between the leaves, 0 (none) to 1 (all of
        /// it): as far as the gaps are looked through there, that is. From far off, where they are too small
        /// to tell apart, they are looked through less and less and then not at all, and show their own dark
        /// colour instead: that comes to much the same, and saves the looking.
        float Gap(ref Seen s, float ox, float oy, float oz, float dx, float dy, float dz)
        {
            float t = s.T, small = 16f * t / focal, tu, tv, spread, r, g, b, gap;      // (`small`: how many of the picture's dots one dot of the screen covers, seen squarely from this far)
            uint mix;
            if (small >= LaceFar) return 0f;
            int face = Pictured(ref s, Unit(ox + dx * t - s.X), Unit(oy + dy * t - s.Y), Unit(oz + dz * t - s.Z), dx, dy, dz, t, out tu, out tv, out spread, out mix);
            Texel(s.Kind * 3 + face, tu, tv, spread, out r, out g, out b, out gap);
            // (Where leaf and gap share a dot, the leaf counts for more than its share. Light adds up as it
            // does, and a bright sky behind would otherwise eat the dark leaves away at their edges.)
            gap *= gap;
            return small > LaceNear ? gap * (LaceFar - small) / (LaceFar - LaceNear) : gap;
        }

        /// The Id of a face of a block of leaves: the same all over the face, in the sun or out of it.
        static int LeafId(ref Seen s)
        {
            return Id(s.Axis * 2 + (s.Sign > 0 ? 1 : 0) + s.Kind * 16, s.Axis == 1 ? s.Y : (s.Axis == 0 ? s.X : s.Z), 11);
        }

        /// Toward the edge of a land that stops short there (see Blockland.EdgeMist), what is seen melts into
        /// the mist: wholly at the edge itself, not at all `edge` blocks short of it. (Not at the edge behind
        /// the eye, which the eye stands close to.)
        void Melt(ref float r, ref float g, ref float b, float px, float pz, float dx, float dz)
        {
            float near = px < SX - px ? px : SX - px;
            if (SZ - pz < near) near = SZ - pz;
            if (near >= edge) return;
            float keep = Grain.Smooth(0f, edge, near), mr, mg, mb;
            sky.Haze(dx, dz, out mr, out mg, out mb);
            r = mr + (r - mr) * keep; g = mg + (g - mg) * keep; b = mb + (b - mb) * keep;
        }

        // ------------------------------------------------------------------ following a ray

        /// Follows a ray from a spot inside the land, in a direction (of length 1), until it meets something or
        /// has gone `reach` or leaves the land. Small things are only noticed nearer than `smallReach` (and
        /// fewer and fewer of them from half that far on), since from far off they are too small to see.
        ///
        /// It goes cell by cell, except that an empty cell says how far away the nearest block is (see
        /// Blockland), and the ray leaps that far at once: that is what makes this fast across open air.
        bool March(float ox, float oy, float oz, float dx, float dy, float dz, float reach, float smallReach, ref Seen seen)
        {
            int ix = Floor(ox), iy = Floor(oy), iz = Floor(oz);
            if ((uint)ix >= SX || (uint)iy >= SY || (uint)iz >= SZ) return false;
            return Onward(ox, oy, oz, dx, dy, dz, 0f, ix, iy, iz, false, reach, smallReach, ref seen);
        }

        /// March from some way along the ray: `t` along it, where it is in the cell `ix`, `iy`, `iz`. With
        /// `leaving`, that is a block the ray is on its way out of, and not one for it to meet.
        bool Onward(float ox, float oy, float oz, float dx, float dy, float dz, float t, int ix, int iy, int iz, bool leaving,
            float reach, float smallReach, ref Seen seen)
        {
            int sx = dx > 0f ? 1 : -1, sy = dy > 0f ? 1 : -1, sz = dz > 0f ? 1 : -1;
            float ax = dx > 0f ? dx : -dx, ay = dy > 0f ? dy : -dy, az = dz > 0f ? dz : -dz;
            float ex = ax > 1e-8f ? 1f / ax : 1e30f, ey = ay > 1e-8f ? 1f / ay : 1e30f, ez = az > 1e-8f ? 1f / az : 1e30f;   // how far along the ray one cell is, each way
            float hx = ox + dx * t, hy = oy + dy * t, hz = oz + dz * t;         // where along it the ray is
            float wx = dx > 0f ? ix + 1 - hx : hx - ix, wy = dy > 0f ? iy + 1 - hy : hy - iy, wz = dz > 0f ? iz + 1 - hz : hz - iz;   // how far it is to the cell's far side, each way
            // (a ray that carries on from a block's face may be a hair outside the block's cell there: it is
            // not to go back along itself, which for a ray all but level with the face could be a long way)
            if (wx < 0f) wx = 0f;
            if (wy < 0f) wy = 0f;
            if (wz < 0f) wz = 0f;
            float nx = t + wx * ex, ny = t + wy * ey, nz = t + wz * ez;       // how far along it the next cell is
            float leap = 1f / (ax + ay + az);
            int stepY = sy * SX * SZ, stepZ = sz * SX;
            int i = ix + SX * (iz + SZ * iy), axis = -1, left = leaving ? i : -1;
            byte* c = cells;
            for (;;)
            {
                int v = c[i];
                if (v >= 128)
                {
                    int kind = v - 128;
                    if (kind < Blockland.FirstSmall)
                    {
                        if (i != left)
                        {
                            seen.T = t; seen.X = ix; seen.Y = iy; seen.Z = iz; seen.Kind = kind;
                            seen.Axis = axis < 0 ? 1 : axis;
                            seen.Sign = axis == 0 ? sx : (axis == 2 ? sz : sy);
                            return true;
                        }
                    }
                    else if (kind >= Blockland.Slight)
                    {
                        if (Shape(i, ix, iy, iz, ox, oy, oz, dx, dy, dz, ex, ey, ez, ref seen)) return true;
                    }
                    else if (t * (1f + (Grain.Hash(ix, iz, 5) & 255) * (1f / 255f)) < smallReach
                        && Small(kind, ix, iy, iz, ox, oy, oz, dx, dy, dz, t, ex, ey, ez, axis, ref seen)) return true;
                }
                else if (v >= 6)
                {
                    // nothing within v cells of here: safe to go on v - 4 cells' worth, whatever the direction
                    t += (v - 4) * leap;
                    if (t >= reach) return false;
                    float px = ox + dx * t, py = oy + dy * t, pz = oz + dz * t;
                    ix = Floor(px); iy = Floor(py); iz = Floor(pz);
                    if ((uint)ix >= SX || (uint)iy >= SY || (uint)iz >= SZ) return false;
                    nx = t + (dx > 0f ? ix + 1 - px : px - ix) * ex;
                    ny = t + (dy > 0f ? iy + 1 - py : py - iy) * ey;
                    nz = t + (dz > 0f ? iz + 1 - pz : pz - iz) * ez;
                    i = ix + SX * (iz + SZ * iy);
                    continue;
                }
                if (nx < ny && nx < nz) { t = nx; nx += ex; ix += sx; i += sx; axis = 0; if ((uint)ix >= SX) return false; }
                else if (ny < nz) { t = ny; ny += ey; iy += sy; i += stepY; axis = 1; if ((uint)iy >= SY) return false; }
                else { t = nz; nz += ez; iz += sz; i += stepZ; axis = 2; if ((uint)iz >= SZ) return false; }
                if (t >= reach) return false;
            }
        }

        /// Follows the ray through a cell that holds a shaped block (see Blockland.Boxes): finds the nearest
        /// of the shape's boxes that the ray meets, if it meets any. (`cell`: the cell's number; `ex`, `ey`,
        /// `ez`: how far along the ray one cell is, each way.)
        bool Shape(int cell, int cx, int cy, int cz, float ox, float oy, float oz, float dx, float dy, float dz,
            float ex, float ey, float ez, ref Seen seen)
        {
            int slot = Blockland.Slot(cell, shapedMask);
            for (; shapedCells[slot] != cell + 1; slot = (slot + 1) & shapedMask)
                if (shapedCells[slot] == 0) return false;
            int shape = shapedAs[slot], found = -1, axis = 0;
            float rx = ox - cx, ry = oy - cy, rz = oz - cz, best = 1e30f;        // the ray's start, counted from the cell's corner
            for (int k = shapeBoxes[shape], end = shapeBoxes[shape + 1]; k < end; k++)
            {
                // how far along the ray it comes in between the box's two faces, and goes out again, each way
                float* box = boxes + k * 6;
                float x0, x1, y0, y1, z0, z1;
                if (dx > 0f) { x0 = (box[0] - rx) * ex; x1 = (box[3] - rx) * ex; } else { x0 = (rx - box[3]) * ex; x1 = (rx - box[0]) * ex; }
                if (dy > 0f) { y0 = (box[1] - ry) * ey; y1 = (box[4] - ry) * ey; } else { y0 = (ry - box[4]) * ey; y1 = (ry - box[1]) * ey; }
                if (dz > 0f) { z0 = (box[2] - rz) * ez; z1 = (box[5] - rz) * ez; } else { z0 = (rz - box[5]) * ez; z1 = (rz - box[2]) * ez; }
                float enter = x0, leave = x1;
                int by = 0;
                if (y0 > enter) { enter = y0; by = 1; }
                if (z0 > enter) { enter = z0; by = 2; }
                if (y1 < leave) leave = y1;
                if (z1 < leave) leave = z1;
                if (enter >= leave || enter < 0f || enter >= best) continue;
                best = enter; found = k; axis = by;
            }
            if (found < 0) return false;
            float* met = boxes + found * 6;
            int sign = (axis == 0 ? dx : (axis == 1 ? dy : dz)) > 0f ? 1 : -1;
            float at = sign > 0 ? met[axis] : met[axis + 3];                     // where across the cell the face met lies
            seen.T = best; seen.X = cx; seen.Y = cy; seen.Z = cz; seen.Kind = boxKinds[found];
            seen.Axis = axis; seen.Sign = sign;
            seen.Inner = (sign > 0 ? at <= 0f : at >= 1f) ? 0 : 1 + (int)(at * 16f + 0.5f);
            return true;
        }

        /// Whether a ray meets any box of the shaped block in a cell (for light: see Pass). `rx`, `ry`, `rz`:
        /// the ray's start, counted from the cell's corner.
        bool Blocked(int cell, float rx, float ry, float rz, float dx, float dy, float dz, float ex, float ey, float ez)
        {
            int slot = Blockland.Slot(cell, shapedMask);
            for (; shapedCells[slot] != cell + 1; slot = (slot + 1) & shapedMask)
                if (shapedCells[slot] == 0) return false;
            int shape = shapedAs[slot];
            for (int k = shapeBoxes[shape], end = shapeBoxes[shape + 1]; k < end; k++)
            {
                float* box = boxes + k * 6;
                float x0, x1, y0, y1, z0, z1;
                if (dx > 0f) { x0 = (box[0] - rx) * ex; x1 = (box[3] - rx) * ex; } else { x0 = (rx - box[3]) * ex; x1 = (rx - box[0]) * ex; }
                if (dy > 0f) { y0 = (box[1] - ry) * ey; y1 = (box[4] - ry) * ey; } else { y0 = (ry - box[4]) * ey; y1 = (ry - box[1]) * ey; }
                if (dz > 0f) { z0 = (box[2] - rz) * ez; z1 = (box[5] - rz) * ez; } else { z0 = (rz - box[5]) * ez; z1 = (rz - box[2]) * ez; }
                float enter = x0 > y0 ? (x0 > z0 ? x0 : z0) : (y0 > z0 ? y0 : z0), leave = x1 < y1 ? (x1 < z1 ? x1 : z1) : (y1 < z1 ? y1 : z1);
                if (enter < leave && leave > 0f) return true;
            }
            return false;
        }

        /// Follows the ray on through a cell that holds a small thing, little cube by little cube, from where
        /// it came in (`t` along the ray). False if it passes clean through.
        bool Small(int kind, int cx, int cy, int cz, float ox, float oy, float oz, float dx, float dy, float dz, float t,
            float ex, float ey, float ez, int axis, ref Seen seen)
        {
            byte* model = models + (kind - Blockland.FirstSmall) * 4096;
            float px = (ox + dx * t - cx) * 16f, py = (oy + dy * t - cy) * 16f, pz = (oz + dz * t - cz) * 16f;
            // each one is turned about its own way (flipped left to right, or front to back), so no two side by side match
            uint turn = Grain.Hash(cx, cz, 7);
            bool flipX = (turn & 1) != 0, flipZ = (turn & 2) != 0;
            if (flipX) { px = 16f - px; dx = -dx; }
            if (flipZ) { pz = 16f - pz; dz = -dz; }
            px = px < 0.001f ? 0.001f : (px > 15.999f ? 15.999f : px);
            py = py < 0.001f ? 0.001f : (py > 15.999f ? 15.999f : py);
            pz = pz < 0.001f ? 0.001f : (pz > 15.999f ? 15.999f : pz);
            int vx = (int)px, vy = (int)py, vz = (int)pz;
            int sx = dx > 0f ? 1 : -1, sy = dy > 0f ? 1 : -1, sz = dz > 0f ? 1 : -1;
            ex *= 0.0625f; ey *= 0.0625f; ez *= 0.0625f;
            float nx = t + (dx > 0f ? vx + 1 - px : px - vx) * ex, ny = t + (dy > 0f ? vy + 1 - py : py - vy) * ey, nz = t + (dz > 0f ? vz + 1 - pz : pz - vz) * ez;
            for (;;)
            {
                int tone = model[vx + 16 * (vz + 16 * vy)];
                if (tone != 0)
                {
                    int sign = axis == 0 ? sx : (axis == 2 ? sz : sy);
                    if ((axis == 0 && flipX) || (axis == 2 && flipZ)) sign = -sign;
                    seen.T = t; seen.X = cx; seen.Y = cy; seen.Z = cz; seen.Kind = kind;
                    seen.Axis = axis < 0 ? 1 : axis; seen.Sign = sign; seen.Tone = tone; seen.Up = vy;
                    return true;
                }
                if (nx < ny && nx < nz) { t = nx; nx += ex; vx += sx; axis = 0; if ((uint)vx >= 16) return false; }
                else if (ny < nz) { t = ny; ny += ey; vy += sy; axis = 1; if ((uint)vy >= 16) return false; }
                else { t = nz; nz += ez; vz += sz; axis = 2; if ((uint)vz >= 16) return false; }
            }
        }

        /// How much light gets along a ray from a spot, in a direction, clear out of the land: all of it (1)
        /// down to none (0). A block stops it. Leaves let some of it through, more in one place and less in
        /// the next, which is what dapples the ground under a tree. Small things stop it only within
        /// `smallReach` of the spot.
        float Pass(float ox, float oy, float oz, float dx, float dy, float dz, float smallReach)
        {
            int ix = Floor(ox), iy = Floor(oy), iz = Floor(oz);
            if ((uint)ix >= SX || (uint)iy >= SY || (uint)iz >= SZ) return 1f;
            int sx = dx > 0f ? 1 : -1, sy = dy > 0f ? 1 : -1, sz = dz > 0f ? 1 : -1;
            float ax = dx > 0f ? dx : -dx, ay = dy > 0f ? dy : -dy, az = dz > 0f ? dz : -dz;
            float ex = ax > 1e-8f ? 1f / ax : 1e30f, ey = ay > 1e-8f ? 1f / ay : 1e30f, ez = az > 1e-8f ? 1f / az : 1e30f;
            float nx = (dx > 0f ? ix + 1 - ox : ox - ix) * ex, ny = (dy > 0f ? iy + 1 - oy : oy - iy) * ey, nz = (dz > 0f ? iz + 1 - oz : oz - iz) * ez;
            float leap = 1f / (ax + ay + az);
            int stepY = sy * SX * SZ, stepZ = sz * SX;
            int i = ix + SX * (iz + SZ * iy), axis = -1;
            float t = 0f, light = 1f;
            byte* c = cells;
            int tileSeen = -1;
            Seen none = new Seen();
            for (int turns = 0; ; turns++)
            {
                int v = c[i];
                if (turns > 4096) return light;             // (far more turns than any ray across the land needs: nothing may ever keep a picture from being finished)
                if (v >= 128)
                {
                    int kind = v - 128;
                    if (kind >= Blockland.Slight)
                    {
                        // a shaped block: it stops the light wherever one of its boxes is in the way
                        if (Blocked(i, ox - ix, oy - iy, oz - iz, dx, dy, dz, ex, ey, ez)) return 0f;
                    }
                    else if (kind >= Blockland.FirstSmall)
                    {
                        if (t < smallReach && Small(kind, ix, iy, iz, ox, oy, oz, dx, dy, dz, t, ex, ey, ez, axis, ref none)) return 0f;
                    }
                    else if (kind == Blockland.Leaves || kind == Blockland.PineLeaves)
                    {
                        // a block of leaves is not the same all through: it is thin in some places (a
                        // quarter of a block across) and thick in the rest. Which, half way along the
                        // ray's path through it?
                        float half = (t + (nx < ny ? (nx < nz ? nx : nz) : (ny < nz ? ny : nz))) * 0.5f;
                        uint gap = Grain.Hash(Floor((ox + dx * half) * 4f) + 1543 * Floor((oy + dy * half) * 4f), Floor((oz + dz * half) * 4f), 23) & 255;
                        if (kind == Blockland.Leaves) light *= gap < 84 ? 0.92f : 0.44f;
                        else light *= gap < 56 ? 0.90f : 0.36f;
                        if (light < 0.03f) return 0f;
                    }
                    else return 0f;
                }
                else if (v >= 5)
                {
                    // (no block within v cells of this one: going on v - 3 cells' worth lands the ray in a
                    // cell less than v away from here, whatever the direction, so nothing is passed over)
                    t += (v - 3) * leap;
                    float px = ox + dx * t, py = oy + dy * t, pz = oz + dz * t;
                    ix = Floor(px); iy = Floor(py); iz = Floor(pz);
                    if ((uint)ix >= SX || (uint)iy >= SY || (uint)iz >= SZ) return light;
                    nx = t + (dx > 0f ? ix + 1 - px : px - ix) * ex;
                    ny = t + (dy > 0f ? iy + 1 - py : py - iy) * ey;
                    nz = t + (dz > 0f ? iz + 1 - pz : pz - iz) * ez;
                    i = ix + SX * (iz + SZ * iy);
                    continue;
                }
                else if (t >= smallReach)
                {
                    // Low over open ground the ray cannot leap, the ground being so near. But the land also
                    // knows, for each square of eight cells by eight, how high the highest block in it
                    // stands: a ray that keeps above that goes straight on to the square's far side.
                    int tile = (ix >> Blockland.TileShift) + Blockland.TilesX * (iz >> Blockland.TileShift);
                    if (tile != tileSeen)
                    {
                        tileSeen = tile;
                        float tx = dx > 0f ? ((ix | 7) + 1 - ox) * ex : (ox - (ix & ~7)) * ex, tz = dz > 0f ? ((iz | 7) + 1 - oz) * ez : (oz - (iz & ~7)) * ez;
                        float exit = tx < tz ? tx : tz, yNow = oy + dy * t, yThen = oy + dy * exit;
                        // (only ever onward: for a ray running along the square's edge, where it leaves
                        // comes out so inexactly that it could seem to lie behind it)
                        if (exit > t + 0.01f && (yNow < yThen ? yNow : yThen) >= roofs[tile])
                        {
                            t = exit + 0.001f;
                            float px = ox + dx * t, py = oy + dy * t, pz = oz + dz * t;
                            ix = Floor(px); iy = Floor(py); iz = Floor(pz);
                            if ((uint)ix >= SX || (uint)iy >= SY || (uint)iz >= SZ) return light;
                            nx = t + (dx > 0f ? ix + 1 - px : px - ix) * ex;
                            ny = t + (dy > 0f ? iy + 1 - py : py - iy) * ey;
                            nz = t + (dz > 0f ? iz + 1 - pz : pz - iz) * ez;
                            i = ix + SX * (iz + SZ * iy);
                            continue;
                        }
                    }
                }
                if (nx < ny && nx < nz) { t = nx; nx += ex; ix += sx; i += sx; axis = 0; if ((uint)ix >= SX) return light; }
                else if (ny < nz) { t = ny; ny += ey; iy += sy; i += stepY; axis = 1; if ((uint)iy >= SY) return light; }
                else { t = nz; nz += ez; iz += sz; i += stepZ; axis = 2; if ((uint)iz >= SZ) return light; }
            }
        }

        /// How much of the sun's light (or the moon's, at night) reaches a spot, 0 to 1. Whatever stands
        /// between them stops it (see Pass). The sun is wide, so where only part of it is hidden the shadow
        /// has a soft edge, the softer the farther off the thing that casts it: four more rays, to the sun's
        /// rim, find out whether that is so here, and if it is eleven more over its face measure how much
        /// of it shows. A cloud overhead dims the light too. `soft` false: one ray, for a hard edge.
        /// (`spin`: see Through. From 1 up it marks one of four looks through the same dot, which are
        /// averaged afterwards: then about half as many rays are enough for each.)
        float Sun(float px, float py, float pz, float smallReach, float spin, bool soft)
        {
            float kx = sky.KeyX, ky = sky.KeyY, kz = sky.KeyZ;
            int every = 1;
            if (spin >= 1f) { spin -= 1f; every = 2; }
            // Far-off hills ring the land, and a low sun is behind them for all but the mountain tops: the
            // edge of their shadow, soft and uneven, climbs the mountains as the sun goes down.
            float clear = 5f;                       // how far above the hills' shadow the spot is, in blocks (5 or more: well clear)
            if (ky * 4f < sky.KeyFlat)
            {
                float across = (px * kz - pz * kx) / (sky.KeyFlat + 1e-6f);
                float top = ridgeTop + 26f * (Grain.Value(across / 80f, 0.5f, 55) - 0.5f);
                clear = ky * Daylight.RidgeAway / (sky.KeyFlat + 1e-6f) - (top - py);
                if (clear <= -5f) return 0f;
            }
            float light = Pass(px, py, pz, kx, ky, kz, smallReach);
            if (soft && !Quick)
            {
                int turn = (int)(spin * 64f) & 63;
                float cs = turnX[turn], sn = turnY[turn], tx = cs * SunWide, ty = sn * SunWide;
                float lx = sky.LevelX, lz = sky.LevelZ, ux = sky.UprightX, uy = sky.UprightY, uz = sky.UprightZ;
                float a = Pass(px, py, pz, kx + tx * lx + ty * ux, ky + ty * uy, kz + tx * lz + ty * uz, smallReach);
                float c = Pass(px, py, pz, kx - tx * lx - ty * ux, ky - ty * uy, kz - tx * lz - ty * uz, smallReach);
                float least = light, most = light, sum = light + a + c;
                int rays = 3;
                if (a < least) least = a; if (c < least) least = c;
                if (a > most) most = a; if (c > most) most = c;
                if (every == 1)
                {
                    float b = Pass(px, py, pz, kx - ty * lx + tx * ux, ky + tx * uy, kz - ty * lz + tx * uz, smallReach);
                    float d = Pass(px, py, pz, kx + ty * lx - tx * ux, ky - tx * uy, kz + ty * lz - tx * uz, smallReach);
                    if (b < least) least = b; if (d < least) least = d;
                    if (b > most) most = b; if (d > most) most = d;
                    sum += b + d; rays = 5;
                }
                if (most - least > 0.05f && most > 0.15f)
                {
                    for (int i = 0; i < ringX.Length; i += every, rays++)
                    {
                        float fx = (ringX[i] * cs - ringY[i] * sn) * SunWide, fy = (ringX[i] * sn + ringY[i] * cs) * SunWide;
                        sum += Pass(px, py, pz, kx + fx * lx + fy * ux, ky + fy * uy, kz + fx * lz + fy * uz, smallReach);
                    }
                }
                light = sum / rays;
            }
            if (light <= 0f) return 0f;
            if (ky > 0.05f && py < Clouds.Low)
            {
                // a cloud between the spot and the sun: where the way to the sun crosses the clouds' height
                float t = (Clouds.Level - py) / ky;
                light *= 1f - sky.CloudDim * Grain.Smooth(0.05f, 0.14f, ky) * Clouds.Overcast(px + kx * t + sky.Drift, pz + kz * t);
            }
            return clear >= 5f ? light : light * (clear + 5f) * 0.1f;
        }

        /// Fades a colour into the air's own, the more of the air it has come through. The air is clear:
        /// what is near keeps its colour whole, and only far off (from about half of Daylight.Thin's
        /// distance on) do things fade, quickly then, into the sky's colour at the horizon: that is what
        /// hides where the land ends. There is also the trace of mist that lies over the low ground and
        /// thins out upward. `far`: how far the colour has come, from a spot `oy` high, in a direction.
        void Fade(ref float r, ref float g, ref float b, float far, float oy, float dx, float dy, float dz)
        {
            float low = (mistFloor - oy) * (1f / Daylight.MistDeep), slope = dy * far * (1f / Daylight.MistDeep);
            if (low > 0.2f) low = 0.2f;
            if (slope < -3f) slope = -3f;
            // (how much of the mist lies along the way, as against a level way through it at the height it set out from)
            float along = slope > 0.01f || slope < -0.01f ? (1f - (float)Math.Exp(-slope)) / slope : 1f - 0.5f * slope;
            float off = far * sky.Thin;
            float keep = (float)Math.Exp(-off * off * off - far * sky.MistThick * (float)Math.Exp(low) * along), mr, mg, mb;
            sky.Haze(dx, dz, out mr, out mg, out mb);
            r = mr + (r - mr) * keep; g = mg + (g - mg) * keep; b = mb + (b - mb) * keep;
        }

        // ------------------------------------------------------------------ a block's picture

        /// One of a picture's sizes (0 the full 16 across .. 4 a single dot), at a spot, blended smoothly
        /// between its dots. `sharp` above 1 narrows the blend to that fraction of a dot, which keeps the dots
        /// crisp squares when they are seen large.
        static void Blend(float* picture, int level, float u, float v, float sharp, out float r, out float g, out float b, out float lit)
        {
            int size = 16 >> level, mask = size - 1;
            float* at = picture + BlockArt.LevelAt[level];
            float x = u * size - 0.5f, y = v * size - 0.5f;
            int xi = Floor(x), yi = Floor(y);
            float fx = x - xi, fy = y - yi;
            if (sharp > 1f)
            {
                fx = Unit((fx - 0.5f) * sharp + 0.5f);
                fy = Unit((fy - 0.5f) * sharp + 0.5f);
            }
            int x0 = xi & mask, x1 = (xi + 1) & mask, y0 = (yi & mask) * size, y1 = ((yi + 1) & mask) * size;
            float* a = at + (x0 + y0) * 4, bb = at + (x1 + y0) * 4, c = at + (x0 + y1) * 4, d = at + (x1 + y1) * 4;
            float wa = (1f - fx) * (1f - fy), wb = fx * (1f - fy), wc = (1f - fx) * fy, wd = fx * fy;
            r = a[0] * wa + bb[0] * wb + c[0] * wc + d[0] * wd;
            g = a[1] * wa + bb[1] * wb + c[1] * wc + d[1] * wd;
            b = a[2] * wa + bb[2] * wb + c[2] * wc + d[2] * wd;
            lit = a[3] * wa + bb[3] * wb + c[3] * wc + d[3] * wd;
        }

        /// The colour of a block's picture at a spot, taken so that it looks right at any distance. `spread` is
        /// how many of the picture's dots one dot of the screen covers there: under 1 the picture is seen
        /// large and its dots stay crisp; over 1 it is seen small, and its ready-shrunk copies are used, which
        /// is what keeps far ground from turning into a crawl of speckles.
        void Texel(int slot, float u, float v, float spread, out float r, out float g, out float b, out float lit)
        {
            float* picture = tex + slot * BlockArt.SlotSize;
            if (spread <= 1f)
            {
                Blend(picture, 0, u, v, 1f / (spread < 0.02f ? 0.02f : spread), out r, out g, out b, out lit);
                return;
            }
            int level;
            float part;
            if (spread < 2f) { level = 0; part = spread - 1f; }
            else if (spread < 4f) { level = 1; part = spread * 0.5f - 1f; }
            else if (spread < 8f) { level = 2; part = spread * 0.25f - 1f; }
            else if (spread < 16f) { level = 3; part = spread * 0.125f - 1f; }
            else { level = 4; part = 0f; }
            Blend(picture, level, u, v, 1f, out r, out g, out b, out lit);
            if (level == 4) return;
            float r2, g2, b2, lit2;
            Blend(picture, level + 1, u, v, 1f, out r2, out g2, out b2, out lit2);
            r += (r2 - r) * part; g += (g2 - g) * part; b += (b2 - b) * part; lit += (lit2 - lit) * part;
        }

        /// How much lamplight reaches a spot, 0..1: the light spread through the air round the lamps (see
        /// Blockland.Lamplight), smoothed between the cells.
        float Lamplight(float qx, float qy, float qz)
        {
            const int nx = Blockland.GlowSizeX, nz = Blockland.GlowSizeZ, row = nx, slab = nx * nz;
            float gx = qx - glowX - 0.5f, gy = qy - glowY - 0.5f, gz = qz - glowZ - 0.5f;
            int x0 = Floor(gx), y0 = Floor(gy), z0 = Floor(gz);
            if (x0 < 0 || y0 < 0 || z0 < 0 || x0 >= nx - 1 || y0 >= Blockland.GlowSizeY - 1 || z0 >= nz - 1) return 0f;
            float fx = gx - x0, fy = gy - y0, fz = gz - z0;
            byte* p = glow + x0 + nx * (z0 + nz * y0);
            // A cell with a block in it holds no light: it borrows the spot's own cell's, so that a wall or a
            // post does not dim the light on the ground beside it.
            int own = p[(fx < 0.5f ? 0 : 1) + (fz < 0.5f ? 0 : row) + (fy < 0.5f ? 0 : slab)];
            float a = p[0] != 0 ? p[0] : own, b = p[1] != 0 ? p[1] : own, c = p[row] != 0 ? p[row] : own, d = p[row + 1] != 0 ? p[row + 1] : own;
            float low = a + (b - a) * fx + (c - a) * fz + (a - b - c + d) * fx * fz;
            a = p[slab] != 0 ? p[slab] : own; b = p[slab + 1] != 0 ? p[slab + 1] : own;
            c = p[slab + row] != 0 ? p[slab + row] : own; d = p[slab + row + 1] != 0 ? p[slab + row + 1] : own;
            float high = a + (b - a) * fx + (c - a) * fz + (a - b - c + d) * fx * fz;
            float level = (low + (high - low) * fy) / 15f;
            return level / (4f - 3f * level);
        }

        // ------------------------------------------------------------------ the colour of what a ray met

        static int Full(int cell) { return cell >= 128 && cell < 128 + Blockland.FirstSmall ? 1 : 0; }

        /// How open a corner of a face is, 0 (shut in) to 3 (open), from the blocks beside it and across it.
        static int Corner(int beside, int other, int across) { return beside + other == 2 ? 0 : 3 - beside - other - across; }

        /// How much of the open sky a spot on a face has before it, 0 (shut in) to 1: less under a tree or
        /// a roof, at the foot of a wall or a cliff, down in a hollow. It is read from the air some way out
        /// from the face, where every empty cell knows how near the nearest block is (see Blockland): out
        /// in the open that is as far as the face itself, and anything else nearer has closed the sky in.
        float Open(float px, float py, float pz, int axis, int sign)
        {
            float qx = px, qy = py, qz = pz, wx = px, wy = py, wz = pz;
            if (axis == 0) { qx -= sign * 3.5f; wx -= sign * 7.5f; }
            else if (axis == 1) { qy -= sign * 3.5f; wy -= sign * 7.5f; }
            else { qz -= sign * 3.5f; wz -= sign * 7.5f; }
            return 0.5f * (Clear(qx, qy, qz, axis, 3f) + Clear(wx, wy, wz, axis, 6f));
        }

        /// How clear of blocks the air is at a point, 0 to 1 (1: none within `full` cells), smoothed between
        /// the cells either side of it along the two ways across `axis`.
        float Clear(float qx, float qy, float qz, int axis, float full)
        {
            float a, b;
            int ia, ib, at, stepA, stepB;
            if (axis == 1)
            {
                a = qx - 0.5f; b = qz - 0.5f; ia = Floor(a); ib = Floor(b);
                int y = Floor(qy);
                if ((uint)y >= SY || ia < 0 || ib < 0 || ia >= SX - 1 || ib >= SZ - 1) return 1f;
                at = ia + SX * (ib + SZ * y); stepA = 1; stepB = SX;
            }
            else if (axis == 0)
            {
                a = qz - 0.5f; b = qy - 0.5f; ia = Floor(a); ib = Floor(b);
                int x = Floor(qx);
                if ((uint)x >= SX || ia < 0 || ib < 0 || ia >= SZ - 1 || ib >= SY - 1) return 1f;
                at = x + SX * (ia + SZ * ib); stepA = SX; stepB = SX * SZ;
            }
            else
            {
                a = qx - 0.5f; b = qy - 0.5f; ia = Floor(a); ib = Floor(b);
                int z = Floor(qz);
                if ((uint)z >= SZ || ia < 0 || ib < 0 || ia >= SX - 1 || ib >= SY - 1) return 1f;
                at = ia + SX * (z + SZ * ib); stepA = 1; stepB = SX * SZ;
            }
            float fa = a - ia, fb = b - ib;
            byte* c = cells + at;
            float v00 = Room(c[0], full), v10 = Room(c[stepA], full), v01 = Room(c[stepB], full), v11 = Room(c[stepA + stepB], full);
            float low = v00 + (v10 - v00) * fa, high = v01 + (v11 - v01) * fa;
            return (low + (high - low) * fb) / full;
        }

        static readonly float[] NookReach = { 0.07f, 0.16f, 0.26f, 0.38f };

        /// How much of the sky's light the shaped blocks about a spot on a face leave it: all (1) down to
        /// about a half. It feels its way out from the spot along the face, four ways, for a box standing in
        /// the way: the nearer one stands, the darker. That is what marks the angle between a stair's tread
        /// and the step above it, and the foot of a post.
        float Nook(float px, float py, float pz, int axis, int sign)
        {
            float qx = px, qy = py, qz = pz;                // (a point just in front of the face)
            if (axis == 0) qx -= sign * 0.03f; else if (axis == 1) qy -= sign * 0.03f; else qz -= sign * 0.03f;
            float shut = 0f;
            for (int way = 0; way < 4; way++)
            {
                float ax = 0f, ay = 0f, az = 0f, step = (way & 1) == 0 ? 1f : -1f;
                if (axis == 0) { if (way < 2) ay = step; else az = step; }
                else if (axis == 1) { if (way < 2) ax = step; else az = step; }
                else { if (way < 2) ax = step; else ay = step; }
                for (int k = 0; k < 4; k++)
                {
                    float far = NookReach[k];
                    if (!InShape(qx + ax * far, qy + ay * far, qz + az * far)) continue;
                    shut += 1f - k * 0.25f;
                    break;
                }
            }
            return 1f - 0.42f * (shut > 1.25f ? 1.25f : shut);
        }

        /// Whether a point lies inside one of the boxes of a shaped block.
        bool InShape(float qx, float qy, float qz)
        {
            int ix = Floor(qx), iy = Floor(qy), iz = Floor(qz);
            if ((uint)ix >= SX || (uint)iy >= SY || (uint)iz >= SZ) return false;
            int cell = ix + SX * (iz + SZ * iy);
            if (cells[cell] < 128 + Blockland.Slight) return false;
            int slot = Blockland.Slot(cell, shapedMask);
            for (; shapedCells[slot] != cell + 1; slot = (slot + 1) & shapedMask)
                if (shapedCells[slot] == 0) return false;
            int shape = shapedAs[slot];
            float rx = qx - ix, ry = qy - iy, rz = qz - iz;
            for (int k = shapeBoxes[shape], end = shapeBoxes[shape + 1]; k < end; k++)
            {
                float* box = boxes + k * 6;
                if (rx > box[0] && rx < box[3] && ry > box[1] && ry < box[4] && rz > box[2] && rz < box[5]) return true;
            }
            return false;
        }

        /// How many cells of clear air there are round a cell, up to `full`. (A small thing is not in the way,
        /// nor a slight shape.)
        static float Room(int cell, float full)
        {
            if (cell >= 128) return cell >= 128 + Blockland.FirstSmall && cell != 128 + Blockland.Shaped ? full : 0f;
            return cell < full ? cell : full;
        }

        /// Which of a block's pictures a spot on one of its faces shows (BlockArt.Top, Flank or Bottom), and
        /// where on it: `tu` across and `tv` down, each 0 to 1; and `spread`, how many of the picture's dots
        /// one dot of the screen covers there. `fx`, `fy`, `fz`: the spot, counted from the block's corner;
        /// `far`: how far sight has come to reach it. `mix` is a number of the block's own.
        int Pictured(ref Seen s, float fx, float fy, float fz, float dx, float dy, float dz, float far, out float tu, out float tv, out float spread, out uint mix)
        {
            float u, v, squarely;           // (`squarely`: how squarely the face is seen)
            int face;
            if (s.Axis == 1) { u = fx; v = fz; face = s.Sign < 0 ? BlockArt.Top : BlockArt.Bottom; squarely = dy < 0f ? -dy : dy; }
            else if (s.Axis == 0) { u = fz; v = 1f - fy; face = BlockArt.Flank; squarely = dx < 0f ? -dx : dx; }
            else { u = fx; v = 1f - fy; face = BlockArt.Flank; squarely = dz < 0f ? -dz : dz; }
            // rough, natural stuff has its picture turned a different way on every block
            mix = Grain.Hash(s.X + s.Y * 613, s.Z, 9);
            tu = u; tv = v;
            if (BlockArt.Rough[s.Kind])
            {
                if (face == BlockArt.Flank) { if ((mix & 1) != 0) tu = 1f - u; }
                else if ((mix & 3) == 1) { tu = v; tv = 1f - u; }
                else if ((mix & 3) == 2) { tu = 1f - u; tv = 1f - v; }
                else if ((mix & 3) == 3) { tu = 1f - v; tv = u; }
            }
            spread = 16f * far / (focal * (float)Math.Sqrt(squarely + 0.02f));
            return face;
        }

        /// The colour of a spot on a face of a block. `sunny`: whether the sun (or the moon) shines on it.
        ///
        /// For a block of leaves whose gaps are looked through (see Lacework): `gap` is how much of the spot
        /// is gap, which is left out of the colour, so that it is the leaves' alone. `plain` is set for what
        /// is seen through the gaps, where a plain shadow will do; and if that is more leaves, `light` is
        /// how much of their light they have (see LaceShade): 1 for anything else.
        int ShadeBlock(ref Seen s, float ox, float oy, float oz, float dx, float dy, float dz, float before, float spin, float gap, bool plain, float light,
            out float r, out float g, out float b, out bool sunny)
        {
            float t = s.T;
            float px = ox + dx * t, py = oy + dy * t, pz = oz + dz * t;
            int kind = s.Kind, axis = s.Axis, sign = s.Sign;
            float fx = Unit(px - s.X), fy = Unit(py - s.Y), fz = Unit(pz - s.Z);
            int cell = s.X + SX * (s.Z + SZ * s.Y);

            // The face: how squarely it faces the light; how much of the sky's light a face turned that way
            // gets; and the two ways along it (a, b), for looking at the cells round the one in front of it.
            float facing, share, ta, tb;
            int plane, front, stepA, stepB;
            bool room;
            if (axis == 1)
            {
                facing = -sign * sky.KeyY; share = sign < 0 ? 1f : 0.30f;
                ta = fx; tb = fz; stepA = 1; stepB = SX; front = cell - sign * SX * SZ; plane = s.Y;
                room = s.X > 0 && s.X < SX - 1 && s.Z > 0 && s.Z < SZ - 1 && (uint)(s.Y - sign) < SY;
            }
            else if (axis == 0)
            {
                facing = -sign * sky.KeyX; share = 0.58f;
                ta = fz; tb = fy; stepA = SX; stepB = SX * SZ; front = cell - sign; plane = s.X;
                room = s.Z > 0 && s.Z < SZ - 1 && s.Y > 0 && s.Y < SY - 1 && (uint)(s.X - sign) < SX;
            }
            else
            {
                facing = -sign * sky.KeyZ; share = 0.72f;
                ta = fx; tb = fy; stepA = 1; stepB = SX * SZ; front = cell - sign * SX; plane = s.Z;
                room = s.X > 0 && s.X < SX - 1 && s.Y > 0 && s.Y < SY - 1 && (uint)(s.Z - sign) < SZ;
            }
            if (s.Inner != 0)
            {
                // a face inside its cell (the tread of a stair, the top of a low slab): the air before it is
                // the cell's own, and it lies in a plane of its own
                front = cell;
                plane = 1024 + plane * 17 + s.Inner;
                room = s.X > 0 && s.X < SX - 1 && s.Y > 0 && s.Y < SY - 1 && s.Z > 0 && s.Z < SZ - 1;
            }

            // Corners are darker: where blocks stand beside the face, less of the sky's light gets in.
            float open = 1f;
            if (room)
            {
                byte* f = cells + front;
                int west = Full(f[-stepA]), east = Full(f[stepA]), north = Full(f[-stepB]), south = Full(f[stepB]);
                int c00 = Corner(west, north, Full(f[-stepA - stepB])), c10 = Corner(east, north, Full(f[stepA - stepB]));
                int c01 = Corner(west, south, Full(f[stepB - stepA])), c11 = Corner(east, south, Full(f[stepA + stepB]));
                float low = c00 + (c10 - c00) * ta, high = c01 + (c11 - c01) * ta;
                open = 0.46f + 0.18f * (low + (high - low) * tb);
                // ...and where a shaped block stands by: in the angle of a stair, at the foot of a fence post
                const int shaped = 128 + Blockland.Slight;
                if (f[0] >= shaped || f[-stepA] >= shaped || f[stepA] >= shaped || f[-stepB] >= shaped || f[stepB] >= shaped)
                    open *= Nook(px, py, pz, axis, sign);
            }

            // the block's picture there
            bool rough = BlockArt.Rough[kind], leaves = kind == Blockland.Leaves || kind == Blockland.PineLeaves;
            float tu, tv, spread, lit;
            uint mix;
            int face = Pictured(ref s, fx, fy, fz, dx, dy, dz, before + t, out tu, out tv, out spread, out mix);
            Texel(kind * 3 + face, tu, tv, spread, out r, out g, out b, out lit);
            if (leaves)
            {
                // (in a picture of leaves that fourth number is not a glow: it marks the gaps between them)
                lit = 0f;
                if (gap > 0f)
                {
                    // the gaps' own colour is in the picture, mixed in with the leaves' wherever the two meet: out with it
                    float whole = 1f / (1f - gap);
                    r = (r - gap * BlockArt.Gap[kind * 3]) * whole; g = (g - gap * BlockArt.Gap[kind * 3 + 1]) * whole; b = (b - gap * BlockArt.Gap[kind * 3 + 2]) * whole;
                    if (r < 0f) r = 0f; if (g < 0f) g = 0f; if (b < 0f) b = 0f;
                }
            }

            // no two blocks quite the same shade; and the meadow and the trees greener here, yellower there
            float vary = 1f + (((mix >> 8) & 255) * (1f / 255f) - 0.5f) * (leaves ? 0.2f : (rough ? 0.07f : 0.03f));
            r *= vary; g *= vary; b *= vary;
            bool turf = (kind == Blockland.Grass && face == BlockArt.Top) || (kind == Blockland.Turf && face != BlockArt.Bottom);
            if (turf)
            {
                float tint = land.Tint[s.X + SX * s.Z];
                r *= 0.90f + 0.22f * tint; g *= 0.98f + 0.05f * tint; b *= 0.94f - 0.18f * tint;
            }
            else if (kind == Blockland.Leaves)
            {
                float tint = land.Tint[s.X + SX * s.Z];
                r *= 0.90f + 0.20f * tint; b *= 0.96f - 0.14f * tint;
            }

            // The light on it. First the sky's own, blue by day: less of it in corners, and less wherever
            // a tree, a roof or a cliff shuts part of the sky out.
            float wide = Open(px, py, pz, axis, sign);
            float air = share * open * (0.42f + 0.58f * wide);
            float lr = sky.AmbR * air, lg = sky.AmbG * air, lb = sky.AmbB * air;
            // what the sunlit ground throws back up, onto walls and the undersides of things
            float lift = (axis == 1 ? (sign > 0 ? 1f : 0f) : 0.5f) * open * (0.5f + 0.5f * wide);
            lr += sky.BounceR * lift; lg += sky.BounceG * lift; lb += sky.BounceB * lift;
            if (sky.WarmR > 0.004f)
            {
                // the glow of the sky round a low sun, on whatever is turned toward it
                float turned = axis == 1 ? (sign < 0 ? 0.3f : 0f) : -sign * (axis == 0 ? sky.FlatX : sky.FlatZ);
                if (turned > 0f)
                {
                    turned *= open * (0.4f + 0.6f * wide);
                    lr += sky.WarmR * turned; lg += sky.WarmG * turned; lb += sky.WarmB * turned;
                }
            }
            // then the sun's or the moon's, if nothing is in the way
            float sunlit = 0f;
            if (keyOn)
            {
                if (facing > 0.002f)
                {
                    float qx = px, qy = py, qz = pz;
                    if (axis == 0) qx -= sign * 0.003f; else if (axis == 1) qy -= sign * 0.003f; else qz -= sign * 0.003f;
                    sunlit = Sun(qx, qy, qz, before + t < smallReach ? 6f : 0f, spin, before <= 0f && !plain);      // (what is seen mirrored: a plain shadow will do)
                    float sun = sunlit * facing * (0.55f + 0.45f * open);
                    if (turf && face == BlockArt.Top && sunlit > 0f)
                    {
                        // Grass is not flat: its blades stand up and catch a low sun that only skims the
                        // ground; and looked at toward the sun, they shine.
                        float toward = dx * sky.KeyX + dy * sky.KeyY + dz * sky.KeyZ;
                        sun = sunlit * (0.75f * facing + 0.30f * sky.KeyFlat) * (0.55f + 0.45f * open);
                        if (toward > 0f) sun += sunlit * toward * toward * (1f - facing) * 0.30f;
                    }
                    lr += sky.KeyR * sun; lg += sky.KeyG * sun; lb += sky.KeyB * sun;
                }
                else if (leaves)
                {
                    // the side of a tree away from the sun: its light comes through the leaves, and comes
                    // out greener and yellower; most of all looked at with the sun behind the tree
                    float qx = px, qy = py, qz = pz;
                    if (axis == 0) qx += sign * 0.02f; else if (axis == 1) qy += sign * 0.02f; else qz += sign * 0.02f;
                    float through = Sun(qx, qy, qz, 0f, spin, false);
                    if (through > 0f)
                    {
                        float toward = dx * sky.KeyX + dy * sky.KeyY + dz * sky.KeyZ;
                        through *= 0.26f + (toward > 0f ? 0.62f * toward * toward : 0f);
                        lr += sky.KeyR * through * 0.92f; lg += sky.KeyG * through * 1.06f; lb += sky.KeyB * through * 0.24f;
                    }
                }
            }
            if (sky.Lamps > 0f)
            {
                float qx = px, qy = py, qz = pz;
                if (axis == 0) qx -= sign * 0.5f; else if (axis == 1) qy -= sign * 0.5f; else qz -= sign * 0.5f;
                float lamp = sky.Lamps * Lamplight(qx, qy, qz);
                lr += 1.30f * lamp; lg += 0.84f * lamp; lb += 0.40f * lamp;
            }
            r *= lr * light; g *= lg * light; b *= lb * light;
            if (lit > 0f && (sky.Lamps > 0f || BlockArt.Fiery[kind]))
            {
                // the glass of a lit window or lamp: it gives off light of its own, at night; and lava
                // does by day as well
                float shining = BlockArt.Fiery[kind] ? lit * (0.5f + 0.5f * sky.Lamps) : lit * sky.Lamps;
                r += BlockArt.Shine[kind * 3] * shining; g += BlockArt.Shine[kind * 3 + 1] * shining; b += BlockArt.Shine[kind * 3 + 2] * shining;
            }
            Fade(ref r, ref g, ref b, t, oy, dx, dy, dz);
            sunny = sunlit > 0.5f;
            return Id(axis * 2 + (sign > 0 ? 1 : 0) + (sunny ? 8 : 0) + kind * 16, plane, 11);
        }

        /// The colour of a spot on a small thing (a blade of grass, a petal).
        int ShadeSmall(ref Seen s, float ox, float oy, float oz, float dx, float dy, float dz, float spin, out float r, out float g, out float b)
        {
            float t = s.T;
            float px = ox + dx * t, py = oy + dy * t, pz = oz + dz * t;
            int axis = s.Axis, sign = s.Sign, tone = (s.Kind - Blockland.FirstSmall) * 8 + s.Tone;
            r = art.Tones[tone * 3]; g = art.Tones[tone * 3 + 1]; b = art.Tones[tone * 3 + 2];
            bool leafy = art.Leafy[tone];
            if (leafy)
            {
                float tint = land.Tint[s.X + SX * s.Z];
                r *= 0.90f + 0.22f * tint; g *= 0.98f + 0.05f * tint; b *= 0.94f - 0.18f * tint;
            }
            float foot = 0.66f + 0.34f * (s.Up >= 9 ? 1f : s.Up / 9f);              // darker down among the blades
            float facing = -sign * (axis == 0 ? sky.KeyX : (axis == 1 ? sky.KeyY : sky.KeyZ));
            float share = axis == 1 ? 1f : (axis == 0 ? 0.7f : 0.82f);
            // the sky's light, as much as reaches the ground it grows from
            float air = share * foot * (0.42f + 0.58f * Open(s.X + 0.5f, s.Y, s.Z + 0.5f, 1, -1));
            float lr = sky.AmbR * air, lg = sky.AmbG * air, lb = sky.AmbB * air;
            float sunlit = 0f;
            if (keyOn && sky.KeyY > -0.02f)
            {
                // A blade or a petal is thin: the sun lights it whichever way it faces, and shines through
                // it when it stands between the eye and the sun. (Other small things cast no shadow on it.)
                sunlit = Sun(px, s.Y + 0.5f, pz, 0f, spin, true);
                if (sunlit > 0f)
                {
                    float toward = dx * sky.KeyX + dy * sky.KeyY + dz * sky.KeyZ;
                    float sun = sunlit * foot * (0.50f + 0.40f * (facing > 0f ? facing : 0f));
                    float through = toward > 0f ? sunlit * foot * toward * toward * (leafy ? 0.75f : 0.45f) : 0f;
                    lr += sky.KeyR * (sun + through); lg += sky.KeyG * (sun + through); lb += sky.KeyB * (sun + 0.3f * through);
                }
            }
            if (sky.Lamps > 0f)
            {
                float lamp = sky.Lamps * Lamplight(px, py, pz);
                lr += 1.30f * lamp; lg += 0.84f * lamp; lb += 0.40f * lamp;
            }
            r *= lr; g *= lg; b *= lb;
            Fade(ref r, ref g, ref b, t, oy, dx, dy, dz);
            return Id(s.X * 8 + s.Tone, s.Z * 64 + s.Up * 4 + axis + (sunlit > 0.5f ? 2048 : 0), 12);
        }

        /// The colour of a spot on the lake: part what lies under the water, part what is mirrored in it,
        /// more of the mirror the flatter it is seen. Little ripples tilt the mirror.
        int ShadeWater(ref Seen s, float ox, float oy, float oz, float dx, float dy, float dz, float spin, out float r, out float g, out float b)
        {
            float t = s.T;
            float px = ox + dx * t, py = oy + dy * t, pz = oz + dz * t;
            // The ripples: the water is made of little flat squares, eight to a block, each tilted a touch,
            // neighbours much alike. They calm down with distance, where they would be smaller than a dot.
            float calm = Unit((focal / (t * 8f) - 0.6f) * 0.5f);
            int ix = Floor(px * 8f), iz = Floor(pz * 8f);
            float wx = (Grain.Value(ix * 0.21f + sky.Drift * 0.31f, iz * 0.55f, 301) - 0.5f) * 0.05f * calm;
            float wz = (Grain.Value(ix * 0.17f - sky.Drift * 0.23f, iz * 0.47f + 9f, 302) - 0.5f) * 0.075f * calm;
            float inv = 1f / (float)Math.Sqrt(wx * wx + 1f + wz * wz);
            float nx = -wx * inv, ny = inv, nz = -wz * inv;
            float into = dx * nx + dy * ny + dz * nz;                                // (below 0: the ray comes down onto the water)
            float rx = dx - 2f * into * nx, ry = dy - 2f * into * ny, rz = dz - 2f * into * nz;
            if (ry < 0.02f)
            {
                ry = 0.02f;
                inv = 1f / (float)Math.Sqrt(rx * rx + ry * ry + rz * rz);
                rx *= inv; ry *= inv; rz *= inv;
            }
            float mr, mg, mb, none;
            Back unused = new Back();
            int mirrored = Look(px, py + 0.004f, pz, rx, ry, rz, t, spin, out mr, out mg, out mb, out none, ref unused);
            // how much of a mirror it is: hardly at all looked straight down into, nearly all seen at a glance
            float square = Unit(-into), glance = 1f - square, g2 = glance * glance;
            float mirror = 0.02f + 1.15f * g2 * g2 * glance;
            if (mirror > 0.92f) mirror = 0.92f;

            // What lies under it: the lake's bed, seen through the water, which takes the red out of light
            // first, so the deeper the bluer; and the water's own blue-green, more of it the more water sight
            // goes through. (Sight bends steeper on entering the water: that shortens its way to the bed.)
            int deep = 1;
            byte* c = cells + s.X + SX * (s.Z + SZ * s.Y);
            while (deep < 8 && s.Y - deep >= 0 && c[-deep * SX * SZ] == 128 + Blockland.Water) deep++;
            int under = s.Y - deep >= 0 ? c[-deep * SX * SZ] - 128 : Blockland.Stone;
            if (under < 0 || under >= BlockArt.Kinds) under = Blockland.Stone;
            int bed = (under * 3 + BlockArt.Top) * 3;
            float way = deep / (float)Math.Sqrt(1f - (1f - square * square) * 0.5653f), there = way + deep * 1.12f;
            float sunlit = keyOn && sky.KeyY > 0.002f ? Sun(px, py + 0.004f, pz, 0f, spin, true) : 0f;
            float sun = sunlit * sky.KeyY, air = 0.45f + 0.55f * Open(px, py, pz, 1, -1);
            float lr = sky.AmbR * air + sky.KeyR * sun, lg = sky.AmbG * air + sky.KeyG * sun, lb = sky.AmbB * air + sky.KeyB * sun;
            float murk = 1f - (float)Math.Exp(-0.16f * way);
            r = lr * (art.Mean[bed] * (float)Math.Exp(-0.45f * there) + 0.012f * murk);
            g = lg * (art.Mean[bed + 1] * (float)Math.Exp(-0.12f * there) + 0.150f * murk);
            b = lb * (art.Mean[bed + 2] * (float)Math.Exp(-0.07f * there) + 0.240f * murk);
            r += (mr - r) * mirror; g += (mg - g) * mirror; b += (mb - b) * mirror;
            Fade(ref r, ref g, ref b, t, oy, dx, dy, dz);
            return Id(mirrored, deep + (sunlit > 0.5f ? 8 : 0), 13);
        }

        // ------------------------------------------------------------------ past the land's edge, and the sky

        /// What a ray that met nothing in the land shows. (`before`, `ray`: see Look and Through.) `clouded`
        /// false leaves the clouds out, and the stars (it is the eye's own look, for a picture in layers:
        /// see Stars). If it is the sky, that is added to `far` (see Back) for the `share` of its look that
        /// this ray is.
        int Beyond(float ox, float oy, float oz, float dx, float dy, float dz, float before, bool clouded, float share, out float r, out float g, out float b, out float ray, ref Back far)
        {
            ray = 0f;
            if (dy < -0.0004f && edge > 0f)
            {
                // Looking down past the edge of a land that melts into the mist there: the mist.
                sky.Haze(dx, dz, out r, out g, out b);
                return 7;
            }
            if (dy < -0.0004f)
            {
                // Looking down: the ground, carried on level past the land's edge and fading into the distance.
                float t = (farLevel + 1f - oy) / dy;
                if (t < 0f) t = 600f;       // (an eye lower than that ground: only its far haze shows)
                float qx = ox + dx * t, qz = oz + dz * t;
                float tint = Grain.Fbm(qx / 46f, qz / 46f, 2, 51);
                float clear = sky.KeyY * Daylight.RidgeAway / (sky.KeyFlat + 1e-6f) - (ridgeTop - farLevel);
                float sun = sky.KeyY > 0f ? (0.75f * sky.KeyY + 0.30f * sky.KeyFlat) * Unit((clear + 5f) * 0.1f) : 0f;
                if (sun > 0f && sky.KeyY > 0.05f)
                {
                    float up = (Clouds.Level - farLevel - 1f) / sky.KeyY;
                    sun *= 1f - sky.CloudDim * Grain.Smooth(0.05f, 0.14f, sky.KeyY) * Clouds.Overcast(qx + sky.KeyX * up + sky.Drift, qz + sky.KeyZ * up);
                }
                r = farR * (0.90f + 0.22f * tint) * (sky.AmbR + sky.KeyR * sun);
                g = farG * (0.98f + 0.05f * tint) * (sky.AmbG + sky.KeyG * sun);
                b = farB * (0.94f - 0.18f * tint) * (sky.AmbB + sky.KeyB * sun);
                Fade(ref r, ref g, ref b, t, oy, dx, dy, dz);
                return 7;
            }
            if (dy < 0f) dy = 0f;
            sky.Above(dx, dy, dz, out r, out g, out b);
            // the sun or the moon, or a star; then any cloud in front of them
            int id = SunOrMoon(dx, dy, dz, ref r, ref g, ref b), got;
            float veil = 0f;
            if (id == 0 && clouded && sky.Stars > Stars.From) id = Star(dx, dy, dz, ref r, ref g, ref b);
            float sr = r, sg = g, sb = b;
            if (clouded)
            {
                float cr, cg, cb, cover = Clouds.At(sky, dot, ox, oy, oz, dx, dy, dz, 1e30f, out cr, out cg, out cb, out veil);
                if (cover > 0f) { r = cr + r * (1f - cover); g = cg + g * (1f - cover); b = cb + b * (1f - cover); }
            }
            if ((got = Hills(dx, dy, dz, ref r, ref g, ref b)) != 0) return got;
            if (!clouded)
            {
                far.Add(r, g, b, share);
                if (id == 0) far.Starry += share;       // (no star shows through the sun or the moon)
            }
            else { far.R += (sr - r) * share; far.G += (sg - g) * share; far.B += (sb - b) * share; }
            if (before <= 0f)
            {
                // the bright sky round the sun (or the moon), dimmer where a cloud covers it: where the rays come from
                float toward = dx * sky.KeyX + dy * sky.KeyY + dz * sky.KeyZ;
                if (toward > 0.8f)
                {
                    float p = toward * toward; p *= p; p *= p; p *= p; p *= p; p *= p; p *= p;
                    if (!clouded)
                    {
                        // (the clouds are painted apart, but as they are now they stop the rays all the same)
                        float cr, cg, cb;
                        Clouds.At(sky, dot, ox, oy, oz, dx, dy, dz, 1e30f, out cr, out cg, out cb, out veil);
                    }
                    ray = p * (1f - 0.8f * veil);
                }
            }
            return id;
        }

        /// The stars: little squares scattered over the sky, which turn with it through the night (see Stars).
        int Star(float dx, float dy, float dz, ref float r, ref float g, ref float b)
        {
            // where this direction is in the turning sky: then which cell that is, and whether its star is here
            float a = dx * sky.WheelX + dy * sky.WheelY + dz * sky.WheelZ, p = dx * sky.PathX + dy * sky.PathY + dz * sky.PathZ;
            float c = dx * sky.AxisX + dy * sky.AxisY + dz * sky.AxisZ;
            float fu, fv, mu, mv, half, tr, tg, tb;
            int face;
            Stars.Cell(a, p, c, out face, out fu, out fv);
            int iu = (int)fu, iv = (int)fv;
            if (!Stars.Has(face, iu, iv, out mu, out mv, out half)) return 0;
            float su = fu - iu - mu, sv = fv - iv - mv;
            if (su > half || su < -half || sv > half || sv < -half) return 0;
            float bright = sky.Stars * Stars.Glow(face, iu, iv) * Unit(dy * 9f);   // (dimmer low down, in the haze)
            Stars.Tint(Stars.Warmth(face, iu, iv), out tr, out tg, out tb);
            r += bright * tr; g += bright * tg; b += bright * tb;
            return Id(iu, iv, 710 + face);
        }

        /// A row of the moon's face to each number, a dark patch for each set bit.
        static readonly int[] MoonMarks = { 0x00, 0x06, 0x26, 0x00, 0x30, 0x34, 0x00, 0x00 };
        const float SunHalf = 0.040f, MoonHalf = 0.031f;      // half their widths, as seen (the tangent of the angle)

        /// The sun and the moon: squares, each made of eight by eight smaller squares.
        int SunOrMoon(float dx, float dy, float dz, ref float r, ref float g, ref float b)
        {
            float toward = dx * sky.SunX + dy * sky.SunY + dz * sky.SunZ, bx = sky.SunX, by = sky.SunY, bz = sky.SunZ;
            bool moon = false;
            if (toward < 0.99f)
            {
                toward = dx * sky.MoonX + dy * sky.MoonY + dz * sky.MoonZ;
                if (toward < 0.99f) return 0;
                moon = true; bx = sky.MoonX; by = sky.MoonY; bz = sky.MoonZ;
            }
            float half = moon ? MoonHalf : SunHalf;
            // across its face: level, and upright (its square stands straight)
            float flat = (float)Math.Sqrt(bx * bx + bz * bz), fx = flat > 1e-4f ? bx / flat : 1f, fz = flat > 1e-4f ? bz / flat : 0f;
            float u = (dx * fz - dz * fx) / toward;
            float v = (dy * flat - by * (dx * fx + dz * fz)) / toward;
            if (u >= half || u <= -half || v >= half || v <= -half) return 0;
            int iu = (int)((u / half * 0.5f + 0.5f) * 8f), iv = (int)((v / half * 0.5f + 0.5f) * 8f);
            if (moon)
            {
                float shade = (MoonMarks[(7 - iv) & 7] >> (iu & 7) & 1) != 0 ? 0.72f : 1f, show = 0.3f + 0.7f * sky.Stars;
                r += (0.80f * shade - r) * show; g += (0.84f * shade - g) * show; b += (0.93f * shade - b) * show;
                return Id(iu, iv, 802);
            }
            float rim = iu == 0 || iu == 7 || iv == 0 || iv == 7 ? 0.62f : 1f;   // a deeper-coloured rim round it
            r = sky.DiscR * rim; g = sky.DiscG * rim * rim; b = sky.DiscB * rim * rim * rim;
            return Id(iu, iv, 801);
        }

        /// Far-off hills along the horizon, in two rows, cut in square steps: they hide where the land ends.
        /// (A land that melts into the mist at its edge has none: there the mist does that, and above it
        /// is the sky, which is the mist's colour down at the horizon.)
        int Hills(float dx, float dy, float dz, ref float r, ref float g, ref float b)
        {
            if (edge > 0f) return 0;
            float flat = (float)Math.Sqrt(dx * dx + dz * dz);
            if (flat < 0.5f || dy > 0.125f * flat) return 0;
            float rise = dy / flat;
            const float step = 0.0042f;
            int q = Floor((float)Math.Atan2(dx, dz) / step);
            float near = step * (int)((0.014f + 0.052f * Grain.Fbm(q * 0.021f, 3.7f, 3, 601)) / step + 0.5f);
            float keep;
            int id;
            if (rise < near) { keep = 0.40f; id = 5; }
            else
            {
                float far = step * (int)((0.030f + 0.085f * Grain.Fbm(q * 0.012f + 40f, 9.1f, 3, 602)) / step + 0.5f);
                if (rise >= far) return 0;
                keep = 0.21f; id = 6;
            }
            float sun = 0.5f * (sky.KeyY > 0f ? sky.KeyY : 0f), mr, mg, mb;
            sky.Haze(dx, dz, out mr, out mg, out mb);
            r = mr + (0.050f * (sky.AmbR + sky.KeyR * sun) - mr) * keep;
            g = mg + (0.090f * (sky.AmbG + sky.KeyG * sun) - mg) * keep;
            b = mb + (0.060f * (sky.AmbB + sky.KeyB * sun) - mb) * keep;
            return id;
        }
    }
}
