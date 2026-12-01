using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Mundaiis
{
    /// The mouse pointer, as something the snowflakes can bump into. Once a frame it notes where the
    /// pointer is; a flake touches it when it comes within its own radius of the pointer's visible
    /// outline anywhere along the pointer's move since the frame before, so a quick swipe catches every
    /// flake in its way. Each pointer picture (arrow, text beam, hand...) is read once, into a small map
    /// of how far every spot around it is from its outline.
    internal sealed class Pointer
    {
        const int Margin = 16;                 // how far past the outline the map reaches (picture pixels)
        const int MostShapes = 16;             // pictures remembered (some apps make new pointers all the time)

        sealed class Shape
        {
            public int Left, Top, W, H;        // the map's place and size, in picture pixels from the hot spot
            public float MidX, MidY;           // the middle of the outline, from the hot spot
            public float[] Dist;               // for each spot of the map, how far it is from the outline
            public float[] EdgeU, EdgeV;       // the outline itself: the middle of each pixel along its edge, from the hot spot
        }

        readonly Dictionary<IntPtr, Shape> shapes = new Dictionary<IntPtr, Shape>();
        Shape shape;
        float x0, y0, x1, y1;                  // the hot spot a frame ago and now (screen pixels)
        float k = 1f;                          // screen pixels per picture pixel
        float boxL, boxT, boxR, boxB;          // all the screen the map passed over during the move
        int steps;                             // how finely the move is checked
        bool seen;                             // it was showing a frame ago
        long lastLook;                         // when it was looked at last (Stopwatch ticks)
        float systemScale;

        public bool Active;                    // showing, over a screen with snow on it
        public float VX, VY;                   // how fast it moves (screen pixels per second)
        public float MidX, MidY;               // the middle of its outline now (screen pixels)...
        public float LastMidX, LastMidY;       // ...and at the start of its latest move
        public float HitWhen;                  // the latest touch: when during the move (0 at its start, 1 now)...
        public float HitNX, HitNY;             // ...and which way the outline faced there (an arrow of length 1, pointing out)

        public void Update(List<Display> displays)
        {
            long now = Stopwatch.GetTimestamp();
            float elapsed = (float)((now - lastLook) / (double)Stopwatch.Frequency);
            lastLook = now;
            Active = false;
            var ci = new CURSORINFO();
            ci.cbSize = Marshal.SizeOf(typeof(CURSORINFO));
            Display d = null;
            if (Native.GetCursorInfo(ref ci) && (ci.flags & Native.CURSOR_SHOWING) != 0 && ci.hCursor != IntPtr.Zero)
                foreach (Display e in displays)
                    if (e.Bounds.Contains(ci.ptScreenPos.X, ci.ptScreenPos.Y)) { d = e; break; }
            if (d == null || d.Fullscreen) { seen = false; return; }
            if (!shapes.TryGetValue(ci.hCursor, out shape))
            {
                if (shapes.Count >= MostShapes) shapes.Clear();
                shape = Measure(ci.hCursor);
                shapes[ci.hCursor] = shape;
            }
            if (shape == null) { seen = false; return; }          // a blank picture: the pointer is hidden
            if (systemScale <= 0f) systemScale = SystemScale(displays);
            k = d.Scale / systemScale;     // pictures are made for the main screen; Windows resizes them to suit each screen
            Follow(ci.ptScreenPos.X, ci.ptScreenPos.Y, elapsed, d.Scale);
        }

        /// The hot spot is at (px, py) now, and was where it was last seen `elapsed` seconds ago.
        void Follow(float px, float py, float elapsed, float scale)
        {
            bool moved = seen && elapsed < 0.1f;   // after a long gap there's no telling which way it went
            x0 = moved ? x1 : px;
            y0 = moved ? y1 : py;
            x1 = px;
            y1 = py;
            float dx = x1 - x0, dy = y1 - y0, dist = (float)Math.Sqrt(dx * dx + dy * dy);
            if (dist > 800f * scale) { x0 = x1; y0 = y1; dx = 0f; dy = 0f; dist = 0f; }   // a jump, not a swipe
            float time = Math.Max(elapsed, 0.004f);
            VX = dx / time;
            VY = dy / time;
            steps = Math.Min(64, (int)Math.Ceiling(dist / 2f));
            boxL = Math.Min(x0, x1) + shape.Left * k;
            boxT = Math.Min(y0, y1) + shape.Top * k;
            boxR = Math.Max(x0, x1) + (shape.Left + shape.W) * k;
            boxB = Math.Max(y0, y1) + (shape.Top + shape.H) * k;
            MidX = x1 + shape.MidX * k;
            MidY = y1 + shape.MidY * k;
            LastMidX = x0 + shape.MidX * k;
            LastMidY = y0 + shape.MidY * k;
            seen = true;
            Active = true;
        }

        /// Whether a flake of radius r at (x, y) touches the pointer anywhere along its latest move. If it
        /// does, HitWhen, HitNX and HitNY say when and where.
        public bool Touches(float x, float y, float r)
        {
            if (!Active || x < boxL || x >= boxR || y < boxT || y >= boxB) return false;
            Shape s = shape;
            float reach = r / k;
            for (int i = 0; i <= steps; i++)
            {
                float t = steps == 0 ? 1f : (float)i / steps;
                float u = (x - x0 - (x1 - x0) * t) / k - s.Left;
                float v = (y - y0 - (y1 - y0) * t) / k - s.Top;
                if (u < 0f || v < 0f || u >= s.W || v >= s.H) continue;
                int cu = (int)u, cv = (int)v;
                if (s.Dist[cv * s.W + cu] > reach) continue;
                HitWhen = t;
                Facing(s, cu, cv);
                return true;
            }
            return false;
        }

        /// Whether (x, y) comes within `reach` of anywhere the outline passed during its latest move.
        public bool Near(float x, float y, float reach)
        {
            return Active && x >= boxL - reach && x < boxR + reach && y >= boxT - reach && y < boxB + reach;
        }

        /// Whether anywhere the outline passed during its latest move overlaps the box from (l, t) to (r, b).
        public bool Over(float l, float t, float r, float b)
        {
            return Active && l < boxR && r > boxL && t < boxB && b > boxT;
        }

        /// How many even steps to go over its latest move in, so that none is longer than `most` pixels.
        public int StepsOf(float most)
        {
            float dx = x1 - x0, dy = y1 - y0;
            return Math.Min(48, Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dy * dy) / Math.Max(most, 0.5f))));
        }

        /// How far its hot spot moved across since the frame before (screen pixels).
        public float MoveX { get { return x1 - x0; } }

        /// The outline, spot by spot (screen pixels: the middle of each pixel along its edge, which reach half
        /// a pixel further, PixelHalf): as it is now...
        public int OutlineCount { get { return Active ? shape.EdgeU.Length : 0; } }
        public float OutlineX(int i) { return x1 + shape.EdgeU[i] * k; }
        public float OutlineY(int i) { return y1 + shape.EdgeV[i] * k; }
        public float PixelHalf { get { return 0.5f * k; } }

        /// ...and at moment t of its latest move (0 at its start, 1 now).
        public void OutlineAt(int i, float t, out float x, out float y)
        {
            x = x0 + (x1 - x0) * t + shape.EdgeU[i] * k;
            y = y0 + (y1 - y0) * t + shape.EdgeV[i] * k;
        }

        /// Which way the outline faces next to map spot (cu, cv): the way the distances from it grow. Deep
        /// inside the outline they don't; there it faces the way it is moving.
        void Facing(Shape s, int cu, int cv)
        {
            int row = cv * s.W;
            float gx = s.Dist[row + Math.Min(cu + 1, s.W - 1)] - s.Dist[row + Math.Max(cu - 1, 0)];
            float gy = s.Dist[Math.Min(cv + 1, s.H - 1) * s.W + cu] - s.Dist[Math.Max(cv - 1, 0) * s.W + cu];
            float len = (float)Math.Sqrt(gx * gx + gy * gy);
            if (len < 0.01f)
            {
                gx = VX;
                gy = VY;
                len = (float)Math.Sqrt(gx * gx + gy * gy);
                if (len < 0.01f) { gx = 0f; gy = -1f; len = 1f; }
            }
            HitNX = gx / len;
            HitNY = gy / len;
        }

        /// Reads a pointer picture and maps how far each spot around it is from its outline. Null if
        /// nothing of it shows.
        static Shape Measure(IntPtr cursor)
        {
            int w, h, hotX, hotY;
            bool[] vis = ReadPicture(cursor, out w, out h, out hotX, out hotY);
            if (vis == null)
            {
                // can't be read: stand in a small round blob at the hot spot
                w = 11; h = 11; hotX = 5; hotY = 5;
                vis = new bool[w * h];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++) vis[y * w + x] = (x - 5) * (x - 5) + (y - 5) * (y - 5) <= 25;
            }
            int bx0 = w, by0 = h, bx1 = -1, by1 = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (!vis[y * w + x]) continue;
                    bx0 = Math.Min(bx0, x); bx1 = Math.Max(bx1, x);
                    by0 = Math.Min(by0, y); by1 = Math.Max(by1, y);
                }
            if (bx1 < 0) return null;

            var s = new Shape();
            s.Left = bx0 - Margin - hotX;
            s.Top = by0 - Margin - hotY;
            s.W = bx1 - bx0 + 1 + 2 * Margin;
            s.H = by1 - by0 + 1 + 2 * Margin;
            s.MidX = (bx0 + bx1 + 1) * 0.5f - hotX;
            s.MidY = (by0 + by1 + 1) * 0.5f - hotY;
            int W = s.W, H = s.H;
            float[] d = new float[W * H];
            const float Far = 1e6f, Diag = 1.41421f;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int px = x + s.Left + hotX, py = y + s.Top + hotY;
                    d[y * W + x] = px >= 0 && py >= 0 && px < w && py < h && vis[py * w + px] ? 0f : Far;
                }
            // the distances, spread out from the outline in one sweep down and one back up
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = y * W + x;
                    float v = d[i];
                    if (x > 0) v = Math.Min(v, d[i - 1] + 1f);
                    if (y > 0)
                    {
                        v = Math.Min(v, d[i - W] + 1f);
                        if (x > 0) v = Math.Min(v, d[i - W - 1] + Diag);
                        if (x + 1 < W) v = Math.Min(v, d[i - W + 1] + Diag);
                    }
                    d[i] = v;
                }
            for (int y = H - 1; y >= 0; y--)
                for (int x = W - 1; x >= 0; x--)
                {
                    int i = y * W + x;
                    float v = d[i];
                    if (x + 1 < W) v = Math.Min(v, d[i + 1] + 1f);
                    if (y + 1 < H)
                    {
                        v = Math.Min(v, d[i + W] + 1f);
                        if (x + 1 < W) v = Math.Min(v, d[i + W + 1] + Diag);
                        if (x > 0) v = Math.Min(v, d[i + W - 1] + Diag);
                    }
                    d[i] = v;
                }
            s.Dist = d;
            // the pixels along the outline's edge: showing, with a hidden one (or the picture's border) beside them
            var eu = new List<float>();
            var ev = new List<float>();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (!vis[y * w + x]) continue;
                    bool edge = x == 0 || y == 0 || x == w - 1 || y == h - 1
                             || !vis[y * w + x - 1] || !vis[y * w + x + 1] || !vis[(y - 1) * w + x] || !vis[(y + 1) * w + x];
                    if (!edge) continue;
                    eu.Add(x + 0.5f - hotX);
                    ev.Add(y + 0.5f - hotY);
                }
            s.EdgeU = eu.ToArray();
            s.EdgeV = ev.ToArray();
            return s;
        }

        /// Which pixels of a pointer picture show: by their alpha for colour pointers, by the two masks
        /// for black-and-white ones. Null if the picture can't be read.
        static bool[] ReadPicture(IntPtr cursor, out int w, out int h, out int hotX, out int hotY)
        {
            w = 0; h = 0; hotX = 0; hotY = 0;
            ICONINFO ii;
            if (!Native.GetIconInfo(cursor, out ii)) return null;
            try
            {
                BITMAP bm;
                if (ii.hbmMask == IntPtr.Zero || Native.GetObject(ii.hbmMask, Marshal.SizeOf(typeof(BITMAP)), out bm) == 0) return null;
                bool mono = ii.hbmColor == IntPtr.Zero;
                w = bm.bmWidth;
                h = mono ? bm.bmHeight / 2 : bm.bmHeight;
                hotX = ii.xHotspot;
                hotY = ii.yHotspot;
                if (w <= 0 || h <= 0 || w > 256 || h > 256) return null;
                int[] mask = ReadBits(ii.hbmMask, w, mono ? 2 * h : h);
                int[] color = mono ? null : ReadBits(ii.hbmColor, w, h);
                if (mask == null || (!mono && color == null)) return null;
                bool alpha = false;
                if (color != null)
                    foreach (int p in color) if (((uint)p >> 24) != 0) { alpha = true; break; }
                var vis = new bool[w * h];
                for (int i = 0; i < w * h; i++)
                {
                    if (alpha) { vis[i] = ((uint)color[i] >> 24) > 16; continue; }
                    bool keep = (mask[i] & 0xFFFFFF) != 0;                              // leaves the screen as it is...
                    bool flip = ((mono ? mask[i + w * h] : color[i]) & 0xFFFFFF) != 0;    // ...unless this paints over it
                    vis[i] = !keep || flip;
                }
                return vis;
            }
            finally
            {
                if (ii.hbmMask != IntPtr.Zero) Native.DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) Native.DeleteObject(ii.hbmColor);
            }
        }

        static int[] ReadBits(IntPtr bitmap, int w, int h)
        {
            var bi = new BITMAPINFOHEADER();
            bi.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bi.biWidth = w;
            bi.biHeight = -h;                  // top row first
            bi.biPlanes = 1;
            bi.biBitCount = 32;
            var px = new int[w * h];
            IntPtr dc = Native.GetDC(IntPtr.Zero);
            try { return Native.GetDIBits(dc, bitmap, 0, (uint)h, px, ref bi, 0) == h ? px : null; }
            finally { Native.ReleaseDC(IntPtr.Zero, dc); }
        }

        /// The scaling Windows made the pointer pictures for: the main screen's, as it was at sign-in.
        static float SystemScale(List<Display> displays)
        {
            try
            {
                uint dpi = Native.GetDpiForSystem();
                if (dpi > 0) return dpi / 96f;
            }
            catch (EntryPointNotFoundException) { }
            foreach (Display d in displays) if (d.Bounds.Contains(0, 0)) return d.Scale;
            return 1f;
        }
    }
}
