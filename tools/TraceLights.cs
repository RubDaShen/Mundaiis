// Turns the flat-colour Christmas lights drawings (assets\textures-references\christmas-lights.png, for a
// window's top-left corner, christmas-lights-2.png, for its top-right one, and christmas-lights-3.png, for its
// top edge in between) into the shapes the app draws (src\LightsArt.cs). Every pixel is sorted into one of
// the drawings' colours (listed below with the part of the drawing each one belongs to: change them if the
// drawings' colours change; a colour may come in a few shades, and each drawing keeps the shade it uses
// most); a pixel where two colours blend takes the colour most of the pixels around it have, and colours
// that look alike (the snow's highlights and the white bulb, say) go with the part they're in. The snow's
// outline and the wire get bolder, so they still read at the lights' small size. Then the outline of each
// colour area is traced along the pixel edges, simplified, and written out as C# data. Given a folder, it
// also saves previews there: each drawing's shapes at its own size, and at the size the app draws them at
// 175% scaling. Run it with tools\trace-lights.cmd.
//   usage: TraceLights <out LightsArt.cs> <top-left drawing.png> <top-right drawing.png> <in-between drawing.png> [preview folder]
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

static class TraceLights
{
    const double Tolerance = 1.6;   // how far (in the drawing's pixels) the shapes may stray from its pixels
    const int OutlineBoost = 2;     // how many pixels bolder the snow's outline gets...
    const int WireBoost = 2;        // ...and the wire, so they still read at the lights' small size
    const int Solid = 10;           // a pixel this close to one of the colours is that colour (further off: a blend)
    const int Alike = 12;           // colours this close to each other look alike: the part around them decides
    const int Speck = 40;           // a bit of one part this small (pixels) inside another one is a blend, too
    const int Pad = 4;              // room round the drawing for the bolder lines
    const float PreviewWide = 76f * 1.75f;   // about as wide as the app draws the first drawing at 175% scaling

    // the parts of the drawing; the last four are the bulbs
    const int Outline = 0, Snow = 1, Wire = 2, Socket = 3, Red = 4, Gold = 5, Blue = 6, White = 7;

    static Color C(int r, int g, int b) { return Color.FromArgb(r, g, b); }

    // the drawings' colours (in all the shades they come in), and the part each one belongs to
    static readonly Color[][] Pal =
    {
        new[] { C(0, 0, 0) },                          //  0 the snow's outline
        new[] { C(169, 247, 255) },                    //  1 snow
        new[] { C(129, 244, 255) },                    //  2 snow, in shade
        new[] { C(68, 241, 255) },                     //  3 snow, in deeper shade
        new[] { C(0, 234, 255) },                      //  4 snow, in the deepest shade
        new[] { C(190, 249, 255) },                    //  5 snow, lit
        new[] { C(223, 252, 255) },                    //  6 snow, brightly lit
        new[] { C(255, 255, 255) },                    //  7 snow, its highlights
        new[] { C(112, 50, 0) },                       //  8 the wire, and the rims of the bulbs' sockets
        new[] { C(177, 85, 0) },                       //  9 a socket
        new[] { C(236, 115, 0) },                      // 10 a socket, lit
        new[] { C(150, 68, 0) },                       // 11 a socket, in shade
        new[] { C(190, 0, 0), C(198, 34, 34), C(202, 0, 0) },          // 12 the red bulb's rim
        new[] { C(255, 0, 0) },                        // 13 the red bulb
        new[] { C(255, 161, 163) },                    // 14 the red bulb, lit
        new[] { C(255, 229, 229) },                    // 15 the red bulb, its highlight
        new[] { C(253, 168, 0), C(255, 167, 0) },      // 16 the gold bulb's rim
        new[] { C(255, 205, 0) },                      // 17 the gold bulb
        new[] { C(255, 184, 0) },                      // 18 the gold bulb, in shade
        new[] { C(255, 232, 100) },                    // 19 the gold bulb, lit
        new[] { C(255, 246, 201) },                    // 20 the gold bulb, its highlight
        new[] { C(0, 138, 201), C(0, 120, 202) },      // 21 the blue bulb's rim
        new[] { C(0, 196, 255) },                      // 22 the blue bulb
        new[] { C(0, 168, 255) },                      // 23 the blue bulb, in shade
        new[] { C(107, 219, 255) },                    // 24 the blue bulb, lit
        new[] { C(193, 239, 255) },                    // 25 the blue bulb, its highlight
        new[] { C(201, 191, 159), C(219, 204, 178), C(227, 222, 194) },   // 26 the white bulb's rim
        new[] { C(255, 255, 255) },                    // 27 the white bulb
        new[] { C(255, 246, 196) },                    // 28 the white bulb, in shade
        new[] { C(255, 251, 228) },                    // 29 the white bulb, its highlight
    };
    static readonly int[] PartOf =
    {
        Outline, Snow, Snow, Snow, Snow, Snow, Snow, Snow, Wire, Socket, Socket, Socket,
        Red, Red, Red, Red, Gold, Gold, Gold, Gold, Gold, Blue, Blue, Blue, Blue, Blue, White, White, White, White,
    };

    // what gets drawn, in order: (role, colour, bulb, the colours it covers). Roles: 0 the whole silhouette
    // (in the outline colour; it covers everything), 1 the snow, 2 the wire, 3 a bulb's glass, 4 a detail on
    // top of one of those. Bulb: which bulb the shape belongs to (0 red, 1 gold, 2 blue, 3 white), or -1.
    static readonly int[][] Plan =
    {
        new[] { 0, 0, -1 },
        new[] { 1, 1, -1,   1, 2, 3, 4, 5, 6, 7 },
        new[] { 4, 2, -1,   2 },
        new[] { 4, 3, -1,   3 },
        new[] { 4, 4, -1,   4 },
        new[] { 4, 5, -1,   5 },
        new[] { 4, 6, -1,   6 },
        new[] { 4, 7, -1,   7 },
        new[] { 2, 8, -1,   8, 9, 10, 11 },
        new[] { 4, 9, -1,   9, 10, 11 },
        new[] { 4, 10, -1,  10 },
        new[] { 4, 11, -1,  11 },
        new[] { 3, 12, 0,   12, 13, 14, 15 },
        new[] { 4, 13, 0,   13, 14, 15 },
        new[] { 4, 14, 0,   14, 15 },
        new[] { 4, 15, 0,   15 },
        new[] { 3, 16, 1,   16, 17, 18, 19, 20 },
        new[] { 4, 17, 1,   17, 18, 19, 20 },
        new[] { 4, 18, 1,   18, 19, 20 },
        new[] { 4, 19, 1,   19, 20 },
        new[] { 4, 20, 1,   20 },
        new[] { 3, 21, 2,   21, 22, 23, 24, 25 },
        new[] { 4, 22, 2,   22, 23, 24, 25 },
        new[] { 4, 23, 2,   23, 24, 25 },
        new[] { 4, 24, 2,   24, 25 },
        new[] { 4, 25, 2,   25 },
        new[] { 3, 26, 3,   26, 27, 28, 29 },
        new[] { 4, 27, 3,   27, 28, 29 },
        new[] { 4, 28, 3,   28, 29 },
        new[] { 4, 29, 3,   29 },
    };
    const int Bulbs = 4;
    static readonly int[] GlowOf = { 13, 17, 22, 28 };   // each bulb's glow: the colour of its glass

    /// One drawing, traced.
    sealed class Drawing
    {
        public string Name, File;
        public List<List<int[]>> Shapes = new List<List<int[]>>();
        public int Left, Top, Right, Bottom;          // what it covers, in its own pixels
        public Color[] Colours;                       // the shade of each of Pal's colours it uses
        public int[] Classes;                         // its pixels' colours (with Pad round it), W x H
        public int W, H;
    }

    static int W, H;

    // the drawings, in the order they're given, and what each one is for
    static readonly string[] Names = { "TopLeft", "TopRight", "Between" };
    static readonly string[] Uses = { "a window's top-left corner", "its top-right one", "its top edge in between" };

    static void Main(string[] args)
    {
        var drawings = new List<Drawing>();
        for (int k = 0; k < Names.Length; k++) drawings.Add(Trace(Names[k], args[1 + k]));
        Write(args[0], drawings);
        if (args.Length <= Names.Length + 1) return;
        string folder = args[Names.Length + 1];
        float scale = PreviewWide / (drawings[0].Right - drawings[0].Left);
        foreach (Drawing d in drawings)
        {
            Preview(Path.Combine(folder, "lights_full_" + d.Name + ".png"), d, 1f, 1);
            Preview(Path.Combine(folder, "lights_small_" + d.Name + ".png"), d, scale, 4);
            SaveClasses(Path.Combine(folder, "lights_parts_" + d.Name + ".png"), d);
        }
    }

    /// Traces one drawing (file) into shapes, following the plan.
    static Drawing Trace(string name, string file)
    {
        var d = new Drawing();
        d.Name = name;
        d.File = Path.GetFileName(file);
        int[] cls;
        using (var bmp = new Bitmap(file)) cls = Classify(bmp, out d.Colours);
        // bolder lines: the snow's outline grows into the snow and out into the background; then the wire (which
        // lies on top of the snow) into the snow, its outline and the background
        cls = Grow(cls, 0, OutlineBoost, Snow, -1);
        cls = Grow(cls, 8, WireBoost, Snow, Outline);
        // tidy specks: a pixel whose four neighbours all agree on another class takes theirs
        for (int y = 1; y < H - 1; y++)
            for (int x = 1; x < W - 1; x++)
            {
                int i = y * W + x, a = cls[i - 1];
                if (a != cls[i] && a == cls[i + 1] && a == cls[i - W] && a == cls[i + W]) cls[i] = a;
            }
        d.Classes = cls;
        d.W = W;
        d.H = H;

        int x0 = W, y0 = H, x1 = -1, y1 = -1;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                if (cls[y * W + x] >= 0) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
        d.Left = x0 - Pad; d.Top = y0 - Pad; d.Right = x1 + 1 - Pad; d.Bottom = y1 + 1 - Pad;

        int points = 0;
        foreach (int[] step in Plan)
        {
            var mask = new bool[W * H];
            for (int i = 0; i < mask.Length; i++)
            {
                if (cls[i] < 0) continue;
                if (step[0] == 0) { mask[i] = true; continue; }
                for (int j = 3; j < step.Length; j++) if (cls[i] == step[j]) { mask[i] = true; break; }
            }
            List<int[]> loops = Tracing.Trace(mask, W, H, Tolerance);
            foreach (int[] l in loops)
            {
                for (int k = 0; k < l.Length; k++) l[k] -= Pad;     // back to the drawing's own pixels
                points += l.Length / 2;
            }
            d.Shapes.Add(loops);
        }
        Console.WriteLine(d.File + ": spans x " + d.Left + "-" + (d.Right - 1) + ", y " + d.Top + "-" + (d.Bottom - 1) + "; " + points + " points in all");
        var empty = new StringBuilder();
        for (int s = 0; s < Plan.Length; s++) if (d.Shapes[s].Count == 0) empty.Append(" " + s);
        if (empty.Length > 0) Console.WriteLine("  (nothing of shape" + empty + " in it)");
        return d;
    }

    // ---- sorting the pixels into colours

    /// The colour (Pal) of each pixel of the drawing, with room (Pad) round it; -1 where there's nothing. used:
    /// the shade of each colour the drawing uses most.
    static int[] Classify(Bitmap src, out Color[] used)
    {
        W = src.Width + 2 * Pad;
        H = src.Height + 2 * Pad;
        int[] argb = Read(src);
        var cls = new int[W * H];
        var count = new int[Pal.Length][];
        for (int c = 0; c < Pal.Length; c++) count[c] = new int[Pal[c].Length];
        for (int i = 0; i < cls.Length; i++) cls[i] = -1;
        for (int y = 0; y < src.Height; y++)
            for (int x = 0; x < src.Width; x++)
            {
                uint p = (uint)argb[y * src.Width + x];
                if ((p >> 24) < 128) continue;
                int r = (int)((p >> 16) & 255), g = (int)((p >> 8) & 255), b = (int)(p & 255);
                int best = -2, shade = 0, bd = Solid * Solid + 1;
                for (int c = 0; c < Pal.Length; c++)
                    for (int k = 0; k < Pal[c].Length; k++)
                    {
                        int dr = r - Pal[c][k].R, dg = g - Pal[c][k].G, db = b - Pal[c][k].B, d = dr * dr + dg * dg + db * db;
                        if (d < bd) { bd = d; best = c; shade = k; }
                    }
                cls[(y + Pad) * W + x + Pad] = best;            // -2: a blend of two colours
                if (best >= 0) count[best][shade]++;
            }
        used = new Color[Pal.Length];
        for (int c = 0; c < Pal.Length; c++)
        {
            int most = 0;
            for (int k = 1; k < Pal[c].Length; k++) if (count[c][k] > count[c][most]) most = k;
            used[c] = Pal[c][most];
        }
        FillBlends(cls);

        // specks: two colours of one part can blend into something close to a colour of another part (the blue
        // bulb's and the snow's light colours, say), leaving a thin line of that part inside the first one
        var seen = new bool[cls.Length];
        var bit = new List<int>();
        var queue = new Queue<int>();
        for (int s = 0; s < cls.Length; s++)
        {
            if (cls[s] < 0 || seen[s]) continue;
            int part = PartOf[cls[s]];
            bit.Clear();
            queue.Enqueue(s);
            seen[s] = true;
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                bit.Add(i);
                int[] near = { i - 1, i + 1, i - W, i + W };
                foreach (int j in near)
                    if (cls[j] >= 0 && !seen[j] && PartOf[cls[j]] == part) { seen[j] = true; queue.Enqueue(j); }
            }
            if (bit.Count < Speck) foreach (int i in bit) cls[i] = -2;
        }
        FillBlends(cls);

        // colours that look alike go with the part around them: each patch of them takes the colour (of the
        // ones alike) that belongs to the part bordering it most
        var done = new bool[cls.Length];
        var patch = new List<int>();
        var partVotes = new int[8];
        for (int s = 0; s < cls.Length; s++)
        {
            if (cls[s] < 0 || done[s]) continue;
            List<int> alike = Alikes(cls[s]);
            if (alike.Count < 2) continue;
            patch.Clear();
            queue.Enqueue(s);
            done[s] = true;
            Array.Clear(partVotes, 0, partVotes.Length);
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                patch.Add(i);
                int[] near = { i - 1, i + 1, i - W, i + W };
                foreach (int j in near)
                {
                    if (cls[j] < 0) continue;
                    if (alike.Contains(cls[j])) { if (!done[j]) { done[j] = true; queue.Enqueue(j); } }
                    else partVotes[PartOf[cls[j]]]++;
                }
            }
            int part = PartOf[cls[s]];
            for (int k = 0; k < partVotes.Length; k++) if (partVotes[k] > partVotes[part]) part = k;
            foreach (int i in patch)
            {
                if (PartOf[cls[i]] == part) continue;
                foreach (int c in alike) if (PartOf[c] == part) { cls[i] = c; break; }
            }
        }
        return cls;
    }

    /// Each blend (-2) takes the colour most of the pixels round it have, from the blends' edges inward; one
    /// with nothing but background round it is background.
    static void FillBlends(int[] cls)
    {
        var votes = new int[Pal.Length];
        for (bool changed = true; changed; )
        {
            changed = false;
            var next = (int[])cls.Clone();
            for (int y = 1; y < H - 1; y++)
                for (int x = 1; x < W - 1; x++)
                {
                    int i = y * W + x;
                    if (cls[i] != -2) continue;
                    Array.Clear(votes, 0, votes.Length);
                    int most = -1;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int c = cls[i + dy * W + dx];
                            if (c < 0) continue;
                            votes[c]++;
                            if (most < 0 || votes[c] > votes[most]) most = c;
                        }
                    if (most >= 0) { next[i] = most; changed = true; }
                }
            Array.Copy(next, cls, cls.Length);
        }
        for (int i = 0; i < cls.Length; i++) if (cls[i] == -2) cls[i] = -1;
    }

    /// The colours that look like colour c (c among them): some shade of theirs is close to some shade of its.
    static List<int> Alikes(int c)
    {
        var o = new List<int>();
        for (int e = 0; e < Pal.Length; e++)
        {
            bool near = false;
            foreach (Color a in Pal[c])
                foreach (Color b in Pal[e])
                {
                    int dr = a.R - b.R, dg = a.G - b.G, db = a.B - b.B;
                    if (dr * dr + dg * dg + db * db <= Alike * Alike) near = true;
                }
            if (near) o.Add(e);
        }
        return o;
    }

    /// Colour c grows `passes` pixels into its neighbours that are background or of part a or b.
    static int[] Grow(int[] cls, int c, int passes, int a, int b)
    {
        for (int pass = 0; pass < passes; pass++)
        {
            var next = (int[])cls.Clone();
            for (int y = 1; y < H - 1; y++)
                for (int x = 1; x < W - 1; x++)
                {
                    int i = y * W + x, k = cls[i];
                    if (k == c || (k >= 0 && PartOf[k] != a && PartOf[k] != b)) continue;
                    if (cls[i - 1] == c || cls[i + 1] == c || cls[i - W] == c || cls[i + W] == c) next[i] = c;
                }
            cls = next;
        }
        return cls;
    }

    static int[] Read(Bitmap src)
    {
        using (var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(src, 0, 0, src.Width, src.Height);
            }
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, bmp.PixelFormat);
            var raw = new int[bmp.Width * bmp.Height];
            Marshal.Copy(data.Scan0, raw, 0, raw.Length);
            bmp.UnlockBits(data);
            return raw;
        }
    }

    // ---- output

    static void Write(string file, List<Drawing> drawings)
    {
        var sb = new StringBuilder();
        Action<string> L = s => sb.Append(s + "\r\n");
        L("namespace Mundaiis");
        L("{");
        L("    /// The Christmas lights as shapes, traced from the drawings in assets\\textures-references by");
        L("    /// tools\\trace-lights.cmd (don't edit it by hand: trace the drawings again):");
        for (int k = 0; k < drawings.Count; k++) L("    /// " + drawings[k].File + ", for " + Uses[k] + (k + 1 < drawings.Count ? ";" : "."));
        L("    /// Drawn in order, each shape is one colour filling its outlines (x, y pairs in the drawing's pixels; an");
        L("    /// outline inside another one cuts a hole in it). A bulb's shapes are marked with its number.");
        L("    internal sealed class LightsArt");
        L("    {");
        L("        public const int Silhouette = 0, Snow = 1, Wire = 2, Glass = 3, Detail = 4;");
        L("        public readonly float Left, Top, Right, Bottom;   // what the drawing covers");
        L("        public readonly int BulbCount;");
        L("        public readonly int[] Roles, Bulbs;               // each shape's role, and which bulb it belongs to (-1: none)");
        L("        public readonly uint[] Colours, Glows;            // each shape's colour; each bulb's glow");
        L("        public readonly short[][][] Shapes;");
        L("");
        L("        LightsArt(float left, float top, float right, float bottom, int bulbCount, int[] roles, int[] bulbs,");
        L("                  uint[] colours, uint[] glows, short[][][] shapes)");
        L("        {");
        L("            Left = left; Top = top; Right = right; Bottom = bottom;");
        L("            BulbCount = bulbCount; Roles = roles; Bulbs = bulbs; Colours = colours; Glows = glows; Shapes = shapes;");
        L("        }");
        foreach (Drawing d in drawings)
        {
            var roles = new StringBuilder(); var bulbs = new StringBuilder(); var cols = new StringBuilder(); var glows = new StringBuilder();
            for (int s = 0; s < Plan.Length; s++)
            {
                if (s > 0) { roles.Append(", "); bulbs.Append(", "); cols.Append(", "); }
                roles.Append(Plan[s][0]);
                bulbs.Append(Plan[s][2]);
                cols.Append(Hex(d.Colours[Plan[s][1]]));
            }
            for (int b = 0; b < Bulbs; b++) glows.Append((b > 0 ? ", " : "") + Hex(d.Colours[GlowOf[b]]));
            L("");
            L("        /// " + d.File);
            L("        public static readonly LightsArt " + d.Name + " = new LightsArt(" + d.Left + "f, " + d.Top + "f, " + d.Right + "f, " + d.Bottom + "f, " + Bulbs + ",");
            L("            new int[] { " + roles + " },");
            L("            new int[] { " + bulbs + " },");
            L("            new uint[] { " + cols + " },");
            L("            new uint[] { " + glows + " },");
            L("            new short[][][]");
            L("            {");
            foreach (List<int[]> loops in d.Shapes)
            {
                L("                new short[][]");
                L("                {");
                foreach (int[] loop in loops)
                {
                    var line = new StringBuilder("                    new short[] {");
                    int col = line.Length;
                    for (int i = 0; i < loop.Length; i += 2)
                    {
                        string pt = " " + loop[i] + "," + loop[i + 1] + (i + 2 < loop.Length ? "," : "");
                        if (col + pt.Length > 118) { L(line.ToString()); line.Clear(); line.Append("                       "); col = line.Length; }
                        line.Append(pt); col += pt.Length;
                    }
                    line.Append(" },");
                    L(line.ToString());
                }
                L("                },");
            }
            L("            });");
        }
        L("    }");
        L("}");
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
    }

    static string Hex(Color c)
    {
        return "0x" + (0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B).ToString("X8");
    }

    static void Preview(string file, Drawing d, float scale, int zoom)
    {
        int w = (int)Math.Ceiling((d.Right - d.Left) * scale) + 4, h = (int)Math.Ceiling((d.Bottom - d.Top) * scale) + 4;
        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.FromArgb(27, 35, 53));
                for (int s = 0; s < d.Shapes.Count; s++)
                    using (var path = new GraphicsPath(FillMode.Alternate))
                    using (var brush = new SolidBrush(d.Colours[Plan[s][1]]))
                    {
                        foreach (int[] loop in d.Shapes[s])
                        {
                            var p = new PointF[loop.Length / 2];
                            for (int i = 0; i < p.Length; i++) p[i] = new PointF(2f + (loop[2 * i] - d.Left) * scale, 2f + (loop[2 * i + 1] - d.Top) * scale);
                            path.AddPolygon(p);
                        }
                        if (path.PointCount > 0) g.FillPath(brush, path);
                    }
            }
            using (var big = new Bitmap(w * zoom, h * zoom))
            using (Graphics g = Graphics.FromImage(big))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(bmp, 0, 0, w * zoom, h * zoom);
                big.Save(file, ImageFormat.Png);
            }
        }
    }

    /// The parts each pixel was sorted into, in flat colours (to check the sorting).
    static void SaveClasses(string file, Drawing d)
    {
        Color[] look = { Color.Black, Color.FromArgb(150, 230, 255), Color.FromArgb(150, 80, 20), Color.FromArgb(255, 140, 0),
                         Color.Red, Color.Gold, Color.RoyalBlue, Color.Magenta };
        using (var bmp = new Bitmap(d.W, d.H, PixelFormat.Format32bppArgb))
        {
            for (int y = 0; y < d.H; y++)
                for (int x = 0; x < d.W; x++)
                {
                    int c = d.Classes[y * d.W + x];
                    bmp.SetPixel(x, y, c < 0 ? Color.FromArgb(40, 44, 52) : look[PartOf[c]]);
                }
            bmp.Save(file, ImageFormat.Png);
        }
    }
}
