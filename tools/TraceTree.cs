// Turns the flat-colour pine tree drawing (assets\textures-references\pine-tree.png) into the shapes the app
// draws (src\PineArt.cs): every pixel is sorted into one of the drawing's colours (listed below: change them
// if the drawing's colours change), the outline of each colour area is traced along the pixel edges,
// simplified, and written out as C# data. Given a folder, it also saves previews there: the shapes at the
// drawing's size, and at the size the app draws them. Run it with tools\trace-tree.cmd.
//   usage: TraceTree <drawing.png> <out PineArt.cs> [preview folder]
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

static class TraceTree
{
    const double Tolerance = 1.6;   // how far (in the drawing's pixels) the shapes may stray from its pixels
    const int Boost = 2;            // how many pixels bolder its outlines get, so they still read at the tree's small size

    // the drawing's colours; 0 is the outline
    static readonly Color[] Pal =
    {
        Color.FromArgb(0, 0, 0),        // 0 outline
        Color.FromArgb(0, 157, 0),      // 1 needles
        Color.FromArgb(0, 201, 0),      // 2 needles, lit
        Color.FromArgb(120, 68, 36),    // 3 bark
        Color.FromArgb(155, 94, 53),    // 4 bark, lit
        Color.FromArgb(110, 49, 7),     // 5 bark, in shade
        Color.FromArgb(255, 247, 0),    // 6 star
        Color.FromArgb(255, 205, 0),    // 7 star, in shade
        Color.FromArgb(255, 244, 116),  // 8 star, lit
    };

    // what gets drawn, in order: (role, colour, the classes it covers). Roles: 0 the whole silhouette (in the
    // outline colour), 1 the needles, 2 the trunk, 3 the star, 4 a detail on top of one of those.
    static readonly int[][] Plan =
    {
        new[] { 0, 0,  1, 2, 3, 4, 5, 6, 7, 8, 0 },
        new[] { 1, 1,  1, 2 },
        new[] { 4, 2,  2 },
        new[] { 2, 3,  3, 4, 5 },
        new[] { 4, 4,  4 },
        new[] { 4, 5,  5 },
        new[] { 3, 6,  6, 7, 8 },
        new[] { 4, 7,  7 },
        new[] { 4, 8,  8 },
    };

    static int W, H;

    static void Main(string[] args)
    {
        double tol = Tolerance;
        int boost = Boost;
        int[] cls;
        using (var bmp = new Bitmap(args[0]))
        {
            W = bmp.Width; H = bmp.Height;
            cls = new int[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    Color c = bmp.GetPixel(x, y);
                    if (c.A < 128) { cls[y * W + x] = -1; continue; }
                    int best = 0; int bd = int.MaxValue;
                    for (int i = 0; i < Pal.Length; i++)
                    {
                        int dr = c.R - Pal[i].R, dg = c.G - Pal[i].G, db = c.B - Pal[i].B, d = dr * dr + dg * dg + db * db;
                        if (d < bd) { bd = d; best = i; }
                    }
                    cls[y * W + x] = best;
                }
        }
        // bolder lines: the outline grows by `boost` pixels into the colours and out into the background
        for (int pass = 0; pass < boost; pass++)
        {
            var next = (int[])cls.Clone();
            for (int y = 1; y < H - 1; y++)
                for (int x = 1; x < W - 1; x++)
                {
                    int i = y * W + x;
                    if (cls[i] == 0) continue;
                    if (cls[i - 1] == 0 || cls[i + 1] == 0 || cls[i - W] == 0 || cls[i + W] == 0) next[i] = 0;
                }
            cls = next;
        }
        // tidy specks: a pixel whose four neighbours all agree on another class takes theirs
        for (int y = 1; y < H - 1; y++)
            for (int x = 1; x < W - 1; x++)
            {
                int i = y * W + x, a = cls[i - 1];
                if (a != cls[i] && a == cls[i + 1] && a == cls[i - W] && a == cls[i + W]) cls[i] = a;
            }

        int x0 = W, y0 = H, x1 = -1, y1 = -1, treeTop = H;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int c = cls[y * W + x];
                if (c < 0) continue;
                x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                if (c == 1 || c == 2) treeTop = Math.Min(treeTop, y);
            }
        float axis = (x0 + x1 + 1) * 0.5f, reach = Math.Max(axis - x0, x1 + 1 - axis);

        var shapes = new List<List<int[]>>();
        int points = 0;
        foreach (int[] step in Plan)
        {
            var mask = new bool[W * H];
            for (int i = 0; i < mask.Length; i++)
                for (int j = 2; j < step.Length; j++) if (cls[i] == step[j]) { mask[i] = true; break; }
            List<int[]> loops = Trace(mask, tol);
            foreach (int[] l in loops) points += l.Length / 2;
            shapes.Add(loops);
        }
        Console.WriteLine("drawing spans x " + x0 + "-" + x1 + ", y " + y0 + "-" + y1 + "; needles start at y " + treeTop + "; " + points + " points in all");
        for (int s = 0; s < Plan.Length; s++) Console.WriteLine("  shape " + s + " (role " + Plan[s][0] + "): " + shapes[s].Count + " outlines");

        Write(args[1], shapes, y0, treeTop, y1 + 1, axis, reach);
        if (args.Length < 3) return;
        Preview(Path.Combine(args[2], "art_full.png"), shapes, 1f, 1);
        float k = 0.98f * 69.5f * 1.75f / (y1 + 1 - treeTop);
        Preview(Path.Combine(args[2], "art_small.png"), shapes, k, 4);
    }

    // ---- tracing: the edges between inside and outside pixels, inside always on the right, linked into loops

    static List<int[]> Trace(bool[] m, double tol)
    {
        int VW = W + 1;
        var ex0 = new List<int>(); var ey0 = new List<int>(); var ex1 = new List<int>(); var ey1 = new List<int>();
        Func<int, int, bool> In = (x, y) => x >= 0 && y >= 0 && x < W && y < H && m[y * W + x];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                if (!m[y * W + x]) continue;
                if (!In(x, y - 1)) { ex0.Add(x); ey0.Add(y); ex1.Add(x + 1); ey1.Add(y); }
                if (!In(x + 1, y)) { ex0.Add(x + 1); ey0.Add(y); ex1.Add(x + 1); ey1.Add(y + 1); }
                if (!In(x, y + 1)) { ex0.Add(x + 1); ey0.Add(y + 1); ex1.Add(x); ey1.Add(y + 1); }
                if (!In(x - 1, y)) { ex0.Add(x); ey0.Add(y + 1); ex1.Add(x); ey1.Add(y); }
            }
        int n = ex0.Count;
        var outA = new int[VW * (H + 1)]; var outB = new int[VW * (H + 1)];
        for (int i = 0; i < outA.Length; i++) { outA[i] = -1; outB[i] = -1; }
        for (int e = 0; e < n; e++)
        {
            int v = ey0[e] * VW + ex0[e];
            if (outA[v] < 0) outA[v] = e; else outB[v] = e;
        }
        var used = new bool[n];
        var loops = new List<int[]>();
        for (int s = 0; s < n; s++)
        {
            if (used[s]) continue;
            var pts = new List<int>();
            int e = s;
            while (!used[e])
            {
                used[e] = true;
                pts.Add(ex0[e]); pts.Add(ey0[e]);
                int v = ey1[e] * VW + ex1[e];
                int a = outA[v], b = outB[v], next = -1;
                bool aFree = a >= 0 && !used[a], bFree = b >= 0 && !used[b];
                if (aFree && bFree)
                {
                    int dx = ex1[e] - ex0[e], dy = ey1[e] - ey0[e];      // take the right turn
                    next = (ex1[a] - ex0[a] == -dy && ey1[a] - ey0[a] == dx) ? a : b;
                }
                else if (aFree) next = a;
                else if (bFree) next = b;
                if (next < 0) break;
                e = next;
            }
            int[] loop = Simplify(pts, tol);
            if (loop.Length >= 6 && Math.Abs(Area(loop)) >= 16) loops.Add(loop);
        }
        return loops;
    }

    static double Area(int[] p)
    {
        double a = 0;
        for (int i = 0, j = p.Length - 2; i < p.Length; j = i, i += 2) a += (double)p[j] * p[i + 1] - (double)p[i] * p[j + 1];
        return a / 2;
    }

    // Douglas-Peucker on a closed loop: split it at the point farthest from the first, simplify both halves
    static int[] Simplify(List<int> pts, double tol)
    {
        int n = pts.Count / 2;
        if (n < 4) return pts.ToArray();
        int far = 0; double best = -1;
        for (int i = 1; i < n; i++)
        {
            double dx = pts[2 * i] - pts[0], dy = pts[2 * i + 1] - pts[1], d = dx * dx + dy * dy;
            if (d > best) { best = d; far = i; }
        }
        var keep = new bool[n + 1];
        keep[0] = keep[far] = keep[n] = true;
        Dp(pts, 0, far, tol, keep);
        Dp(pts, far, n, tol, keep);
        var o = new List<int>();
        for (int i = 0; i < n; i++) if (keep[i]) { o.Add(pts[2 * i]); o.Add(pts[2 * i + 1]); }
        return o.ToArray();
    }

    static void Dp(List<int> pts, int a, int b, double tol, bool[] keep)
    {
        int n = pts.Count / 2;
        if (b - a < 2) return;
        double ax = pts[2 * (a % n)], ay = pts[2 * (a % n) + 1], bx = pts[2 * (b % n)], by = pts[2 * (b % n) + 1];
        double len = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
        int far = -1; double best = tol;
        for (int i = a + 1; i < b; i++)
        {
            double px = pts[2 * i], py = pts[2 * i + 1];
            double d = len > 1e-9 ? Math.Abs((bx - ax) * (ay - py) - (ax - px) * (by - ay)) / len : Math.Sqrt((px - ax) * (px - ax) + (py - ay) * (py - ay));
            if (d > best) { best = d; far = i; }
        }
        if (far < 0) return;
        keep[far] = true;
        Dp(pts, a, far, tol, keep);
        Dp(pts, far, b, tol, keep);
    }

    // ---- output

    static void Write(string file, List<List<int[]>> shapes, int top, int treeTop, int ground, float axis, float reach)
    {
        var sb = new StringBuilder();
        Action<string> L = s => sb.Append(s + "\r\n");
        L("namespace Mundaiis");
        L("{");
        L("    /// The cartoon pine tree as shapes, traced from assets\\textures-references\\pine-tree.png by");
        L("    /// tools\\trace-tree.cmd (don't edit it by hand: trace the drawing again). Drawn in order, each shape is");
        L("    /// one colour filling its outlines (x, y pairs in the drawing's pixels; an outline inside another one");
        L("    /// cuts a hole in it).");
        L("    internal static class PineArt");
        L("    {");
        L("        public const float Top = " + top + "f, TreeTop = " + treeTop + "f, Ground = " + ground + "f;   // the star's tip, the needles' tip, the trunk's foot");
        L("        public const float Axis = " + axis.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "f, Reach = " + reach.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "f;          // its middle, and how far it reaches to either side");
        L("        public const int Silhouette = 0, Needles = 1, Trunk = 2, Star = 3, Detail = 4;");
        var roles = new StringBuilder(); var cols = new StringBuilder();
        for (int s = 0; s < Plan.Length; s++)
        {
            if (s > 0) { roles.Append(", "); cols.Append(", "); }
            roles.Append(Plan[s][0]);
            Color c = Pal[Plan[s][1]];
            cols.Append("0x" + (0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B).ToString("X8"));
        }
        L("        public static readonly int[] Roles = { " + roles + " };");
        L("        public static readonly uint[] Colours = { " + cols + " };");
        L("        public static readonly short[][][] Shapes =");
        L("        {");
        foreach (List<int[]> loops in shapes)
        {
            L("            new short[][]");
            L("            {");
            foreach (int[] loop in loops)
            {
                var line = new StringBuilder("                new short[] {");
                int col = line.Length;
                for (int i = 0; i < loop.Length; i += 2)
                {
                    string pt = " " + loop[i] + "," + loop[i + 1] + (i + 2 < loop.Length ? "," : "");
                    if (col + pt.Length > 118) { L(line.ToString()); line.Clear(); line.Append("                   "); col = line.Length; }
                    line.Append(pt); col += pt.Length;
                }
                line.Append(" },");
                L(line.ToString());
            }
            L("            },");
        }
        L("        };");
        L("    }");
        L("}");
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
    }

    static void Preview(string file, List<List<int[]>> shapes, float scale, int zoom)
    {
        int w = (int)Math.Ceiling(W * scale), h = (int)Math.Ceiling(H * scale);
        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.FromArgb(27, 35, 53));
                for (int s = 0; s < shapes.Count; s++)
                    using (var path = new GraphicsPath(FillMode.Alternate))
                    using (var brush = new SolidBrush(Pal[Plan[s][1]]))
                    {
                        foreach (int[] loop in shapes[s])
                        {
                            var p = new PointF[loop.Length / 2];
                            for (int i = 0; i < p.Length; i++) p[i] = new PointF(loop[2 * i] * scale, loop[2 * i + 1] * scale);
                            path.AddPolygon(p);
                        }
                        g.FillPath(brush, path);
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
}
