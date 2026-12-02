// Tracing a drawing's colour areas into outlines, shared by tools\TraceTree.cs and tools\TraceLights.cs:
// the edges between inside and outside pixels are linked into loops (inside always on the right) and
// simplified, so they stray no further than a tolerance from the pixels.
using System;
using System.Collections.Generic;

static class Tracing
{
    /// The outlines of the pixels set in mask m (W x H), as loops of x, y pairs.
    public static List<int[]> Trace(bool[] m, int W, int H, double tol)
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
}
