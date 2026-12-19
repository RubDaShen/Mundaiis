using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Mundaiis
{
    /// From where and how a picture of the land is taken: the eye, the way it looks (along z, tilted up or
    /// down, never to a side), and how much it takes in.
    internal struct View
    {
        public float EyeX, EyeY, EyeZ;
        public float LookY, LookZ, UpY, UpZ;        // the way it looks, and what is upward in the picture
        public float TanAcross, TanDown;            // the tangents of half the angle taken in, from side to side and from top to bottom
        public float Focal;                         // how many dots across a block is, one block away from the eye
        public int Width, Height;
    }

    /// The living wallpaper's picture in two layers, for clouds that move to be drawn between them (see
    /// LandPainter.PaintLayers and Clouds.Paint): what lies behind the clouds, which is the sky with its
    /// sun and moon and any land that stands up among the clouds; and what lies in front of them, the
    /// rest of the land, see-through wherever it leaves the other layer to be seen. (The stars are in
    /// neither: see Starry.)
    internal sealed unsafe class Layers : IDisposable
    {
        public readonly int Width, Height;
        public readonly Daylight Light;             // the light they were painted in
        public View View;

        /// The two pictures: four bytes a dot (blue, green, red, cover), each row Width * 4 bytes. The one
        /// behind covers all of its dots; the one in front holds its colours already times their cover.
        public byte* Back, Front;

        /// The light has stars, and they are not in the pictures: they are to be drawn under the picture
        /// behind (see Stars). That picture's cover then tells where they show: nothing of a dot of open
        /// sky, all of one that is land or the moon; and its colours are stored as they are, not times
        /// their cover, so that laid over the stars open sky adds its light to theirs.
        public bool Starry;

        /// The glow round what is bright and the sun's rays in the air (three numbers a dot, as amounts of
        /// light), on a picture GlowShrink times smaller each way: they are in both pictures already, and
        /// kept for the clouds. Nothing where there is neither.
        public float[] Glow;
        public int GlowWidth, GlowHeight, GlowShrink = 1;

        /// Where the picture in front leaves anything behind it to be seen, on a picture OpenScale times
        /// smaller each way: 1 for a dot that is see-through anywhere, else 0 (see MarkOpen).
        public byte[] Open;
        public int OpenScale, OpenWidth, OpenHeight;

        /// The rows and columns of the picture outside of which the one in front covers everything
        /// (Top and Left the first that do not, Bottom and Right the first after them that do again).
        public int SkyTop, SkyBottom, SkyLeft, SkyRight;

        /// Whether anybody can see the desktop, on any screen, while these are shown (said by the windows
        /// that show them, read by the thread that paints the clouds for them: see LiveSky).
        public volatile bool Watched = true;

        /// The eye has to be this many blocks under the clouds, at the least, for pictures of them to be
        /// painted by themselves and slid along.
        public const float Headroom = 12f;

        IntPtr memory;

        public Layers(int width, int height, Daylight light)
        {
            Width = width; Height = height; Light = light;
            memory = Marshal.AllocHGlobal((IntPtr)((long)width * height * 8));
            Back = (byte*)memory; Front = Back + (long)width * height * 4;
        }

        /// Keeps a copy of the glow as the painter worked it out.
        public void KeepGlow(float* glow, int width, int height, int shrink)
        {
            float[] kept = new float[width * height * 3];
            Marshal.Copy((IntPtr)glow, kept, 0, kept.Length);
            Glow = kept; GlowWidth = width; GlowHeight = height; GlowShrink = shrink;
        }

        /// Notes where the picture in front is see-through, for a picture `scale` times smaller each way.
        public void MarkOpen(int scale)
        {
            int across = (Width + scale - 1) / scale, rows = (Height + scale - 1) / scale;
            byte[] open = new byte[across * rows];
            int top = Height, bottom = 0, left = Width, right = 0;
            for (int y = 0; y < Height; y++)
            {
                byte* cover = Front + (long)y * Width * 4 + 3;
                int row = (y / scale) * across;
                for (int x = 0; x < Width; x++, cover += 4)
                {
                    if (*cover == 255) continue;
                    open[row + x / scale] = 1;
                    if (x < left) left = x;
                    if (x >= right) right = x + 1;
                    if (y < top) top = y;
                    bottom = y + 1;
                }
            }
            if (bottom == 0) { top = 0; left = 0; }
            Open = open; OpenScale = scale; OpenWidth = across; OpenHeight = rows;
            SkyTop = top; SkyBottom = bottom; SkyLeft = left; SkyRight = right;
        }

        /// How a picture of the clouds painted for these layers (see Clouds.Paint) is slid to show them
        /// `blocks` further on their way. The clouds drift level, straight across the view, so each row of
        /// the picture only moves sideways, the rows higher up (where the clouds are nearer) more than the
        /// ones lower down: row y of this picture goes `across - lean * y` of its dots to the left.
        public void Slide(double blocks, out float across, out float lean)
        {
            if (Clouds.Low - View.EyeY < Headroom) { across = 0f; lean = 0f; return; }
            // (as things at the clouds' middle height move: their undersides a little more, their tops a little less)
            float under = Clouds.Level - View.EyeY;
            across = (float)(blocks * (View.Focal * View.LookY + Height * 0.5 * View.UpY) / under);
            lean = (float)(blocks * View.UpY / under);
        }

        /// Gives back the memory of the two pictures (what is noted about them stays).
        public void Dispose()
        {
            IntPtr held = Interlocked.Exchange(ref memory, IntPtr.Zero);
            Back = null; Front = null;
            if (held != IntPtr.Zero) Marshal.FreeHGlobal(held);
            GC.SuppressFinalize(this);
        }

        ~Layers()
        {
            IntPtr held = Interlocked.Exchange(ref memory, IntPtr.Zero);
            if (held != IntPtr.Zero) Marshal.FreeHGlobal(held);
        }
    }
}
