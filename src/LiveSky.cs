using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Mundaiis
{
    /// A picture of the clouds by themselves as they are at one moment (see Clouds.Paint), on its way from
    /// the thread that painted it to the windows that show it.
    internal sealed class SkyFrame
    {
        public Layers Of;                   // the layers it goes between
        public IntPtr Dots;                 // four bytes a dot, each row Width * 4 bytes
        public int Width, Height, Margin;   // (Margin: how many of its dots it reaches past the layers at either side)
        public double Moment;               // when the clouds are where it shows them, by their own time (see LiveSky.Aloft)

        public void Free()
        {
            IntPtr held = Interlocked.Exchange(ref Dots, IntPtr.Zero);
            if (held != IntPtr.Zero) Marshal.FreeHGlobal(held);
        }
    }

    /// The living wallpaper with clouds that move: a window on each screen, behind the desktop's icons and
    /// in front of its background picture, showing the land in layers (see Layers) with the clouds drawn
    /// between them, drifting.
    ///
    /// The layers come from the living wallpaper's painting thread every few minutes, as its pictures
    /// always have (see LiveWallpaper), and a fresh picture of the clouds alone every few seconds. In
    /// between, the picture of the clouds is slid along (see Layers.Slide); each new one fades in over the
    /// one before, both slid to the same moment, so nothing of the change is seen but the clouds going on.
    /// By night the stars are drawn here too, under the layer behind, and turned as time goes by (see Stars).
    ///
    /// The desktop's real background goes on being set as before, to the same picture with its clouds
    /// standing still: that is what shows wherever one of these windows cannot be put up or has nothing
    /// to show, and it is what the person's own background is put back over.
    ///
    /// Nothing is drawn, and no clouds are painted, while nobody can see the desktop on any screen: the
    /// clouds' time stands still then (see Aloft), and they go on from where they were. While it can be
    /// seen on some screen, the windows of the screens where it cannot are kept up to date all the same,
    /// a few times a second, so that they have nothing to catch up on either when somebody can see them.
    internal sealed unsafe class LiveSky : IDisposable
    {
        public const double Wind = 0.8;                 // how many blocks a second the clouds drift
        public const double Every = 4.0;                // how many seconds apart the clouds are painted anew
        const double Fade = 1.0;                        // how long a new picture of the clouds takes to come in over the one before
        /// How far ahead of its painting the moment is that a picture of the clouds is painted for: the
        /// middle of the time it will be showing, so that it is slid as little as can be, back and then forth.
        public const double Ahead = Every * 0.5 + Fade * 0.5;
        public const double Span = 6.0;                 // the furthest a picture of the clouds is ever slid, in seconds of drifting
        const double WorldFade = 2.0;                   // how long new layers take to come in over the ones before
        const double Appear = 0.8;                      // ...and a window to appear
        const string ClassName = "MundaiisSky";
        const int IgnoreAlpha = 3;                      // (Direct2D's word for a picture that covers the whole of its window)

        static readonly Stopwatch watch = Stopwatch.StartNew();
        static readonly double began = (DateTime.UtcNow - new DateTime(2026, 1, 1)).TotalSeconds;
        static WndProc wndProc;                         // kept alive for as long as the class is registered
        static bool registered;

        /// The clock everything here is timed by, in seconds. (It only ever runs on evenly.)
        public static double Moment { get { return began + watch.Elapsed.TotalSeconds; } }

        // The clouds keep a time of their own, which runs only while a window is being drawn. While none
        // is (nobody can see the desktop, the screen is locked, the computer sleeps) it stands still, and
        // the clouds go on from where they were when somebody can see them again: there is nothing to
        // catch up on, so nothing jumps and nothing has to fade over to where they "should" be by now.
        const double Lull = 0.5;                        // nothing drawn for this long: the clouds are standing still
        const double Warm = 0.25;                       // how many seconds apart a window nobody can see is drawn, while another can be seen
        static readonly object clock = new object();
        static double behind;                           // how far the clouds' time has fallen behind Moment
        static double drawn = -1;                       // the Moment a window was last drawn

        /// The clouds' time `ahead` seconds from now: what the painting thread paints them for.
        public static double Aloft(double ahead)
        {
            lock (clock)
            {
                double moment = Moment;
                if (drawn >= 0 && moment - drawn > Lull) moment = drawn;
                return moment - behind + ahead;
            }
        }

        /// The clouds' time for a frame that is drawn now.
        static double Drawing()
        {
            lock (clock)
            {
                double moment = Moment;
                if (drawn >= 0 && moment - drawn > Lull) behind += moment - drawn;
                drawn = moment;
                return moment - behind;
            }
        }

        /// How far the clouds have drifted at a moment of their own time, in blocks.
        public static double DriftAt(double moment) { return moment * Wind; }

        sealed class Cloud
        {
            public ID2D1Bitmap Bitmap;
            public IntPtr Ptr;
            public int Width, Height, Margin;
            public double Moment;           // when the clouds are where it shows them
            public double Since;            // when it began to show, by the app's clock (long ago for one that came with its layers)
        }

        /// A picture of the land as one window has it: the two layers and the clouds that go between them.
        sealed class Stack
        {
            public Layers Of;
            public ID2D1Bitmap Back, Front;
            public IntPtr BackPtr, FrontPtr;
            public readonly List<Cloud> Clouds = new List<Cloud>();     // the oldest first
            public double Since;            // when it began to come in
        }

        /// One screen's window.
        sealed class Pane
        {
            public RECT Bounds;
            public int Width, Height;
            public IntPtr Hwnd;
            public ID2D1HwndRenderTarget Target;
            public double RetryAt;
            public Stack Now, Next;         // what it shows; and what is coming in over that
            public bool Shown;              // the window is up
            public bool Seen = true;        // the desktop can be seen on this screen
            public bool Stale;              // it has been given layers that it has not drawn yet
            public double ShownSince, FrameDue, Pace = 0.1;
            public byte Alpha;
            public ID2D1SolidColorBrush Ink;    // what the stars are drawn with: a brush, and a picture of the glow round one (see Starlight)
            public IntPtr InkPtr;
            public ID2D1Bitmap Halo;
            public IntPtr HaloPtr;
        }

        readonly ID2D1Factory factory;
        readonly LiveWallpaper wallpaper;
        readonly List<Pane> panes = new List<Pane>();
        readonly Stars.Seen[] spots = new Stars.Seen[Stars.Most];      // the stars of the picture being drawn
        static bool inkless;                            // the brush the stars are drawn with cannot be had: there are none then
        readonly object gate = new object();
        readonly StringBuilder name = new StringBuilder(64);
        readonly uint ownProcess;
        // what the painting thread has handed over and nobody has taken yet (see Hand)
        List<Layers> handedWorld;
        List<SkyFrame> handedFirst;
        readonly List<SkyFrame> handedFrames = new List<SkyFrame>();
        // layers taken from there, on their way into the windows, one window each time round
        List<Layers> waiting;
        List<SkyFrame> waitingFirst;
        int waitingAt;
        IntPtr progman, defView, parent;                // the desktop's own windows: the whole of it, its icons, and the one these windows go into
        bool raised;                                    // the icons are in the desktop's window itself (Windows 11 from 24H2), not in one of their own in front of it
        bool disposed, nothing, gaveUp;
        bool showing = true;                            // the desktop can be seen on one screen at the least
        double checkDue, probeDue, askDue;
        int asks;

        /// Whether there is, as far as can be told, a place behind the icons to show the clouds moving: the
        /// painting thread then paints in layers and hands them here.
        public volatile bool Ready;

        /// Whether the desktop can be seen on any screen at all, as far as these windows can tell.
        public bool Showing { get { return showing; } }

        /// When Tick next has something to do, by the app's clock.
        public double NextDue;

        public LiveSky(ID2D1Factory factory, LiveWallpaper wallpaper)
        {
            this.factory = factory;
            this.wallpaper = wallpaper;
            ownProcess = (uint)Process.GetCurrentProcess().Id;
            Ready = Find();
        }

        // ------------------------------------------------------------------ from the painting thread

        /// New layers, one for each size of screen, each with its first picture of the clouds. They are
        /// this object's from here on. (Two empty lists: there is nothing to show after all.)
        public void Hand(List<Layers> world, List<SkyFrame> first)
        {
            List<Layers> oldWorld;
            List<SkyFrame> oldFirst, oldFrames = null;
            lock (gate)
            {
                if (disposed) { oldWorld = world; oldFirst = first; }
                else
                {
                    oldWorld = handedWorld; oldFirst = handedFirst;
                    handedWorld = world; handedFirst = first;
                    oldFrames = new List<SkyFrame>(handedFrames);       // (those were for the layers before)
                    handedFrames.Clear();
                }
            }
            Drop(oldWorld, oldFirst);
            Drop(null, oldFrames);
        }

        /// A fresh picture of the clouds for layers handed over before.
        public void Hand(SkyFrame frame)
        {
            lock (gate)
            {
                if (!disposed) { handedFrames.Add(frame); return; }
            }
            frame.Free();
        }

        static void Drop(List<Layers> world, List<SkyFrame> frames)
        {
            if (world != null) foreach (Layers layers in world) layers.Dispose();
            if (frames != null) foreach (SkyFrame frame in frames) frame.Free();
        }

        // ------------------------------------------------------------------ the windows

        static IntPtr WindowProc(IntPtr h, uint msg, IntPtr wp, IntPtr lp)
        {
            switch (msg)
            {
                case Native.WM_NCHITTEST: return new IntPtr(Native.HTTRANSPARENT);
                case Native.WM_MOUSEACTIVATE: return new IntPtr(Native.MA_NOACTIVATE);
                case Native.WM_ERASEBKGND: return new IntPtr(1);
            }
            // (Being asked to paint is left to Windows' own answer, which just marks the window as painted.
            // Marking it so by ValidateRect does nothing for a window that is not showing, and one of these
            // is asked to paint even then: it would be asked again and again, and nothing else would get done.)
            return Native.DefWindowProc(h, msg, wp, lp);
        }

        /// Finds the place behind the desktop's icons. The desktop is first asked to keep its background in
        /// a window of its own (as it does itself when it fades from one background to the next). Then,
        /// on Windows 11 from 24H2, the icons and that window are both inside the desktop's window, and
        /// these windows go in between the two; on Windows before that, the icons are in a window in front
        /// and the background's window is where these go.
        bool Find()
        {
            defView = IntPtr.Zero; parent = IntPtr.Zero; raised = false;
            progman = Native.FindWindow("Progman", null);
            if (progman == IntPtr.Zero) return false;
            IntPtr answer;
            Native.SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), Native.SMTO_ABORTIFHUNG, 1000, out answer);
            defView = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero)
            {
                raised = true;
                parent = progman;
                return true;
            }
            IntPtr behind = IntPtr.Zero;
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                    behind = Native.FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
                return true;
            }, IntPtr.Zero);
            parent = behind;
            return parent != IntPtr.Zero;
        }

        /// Makes a window for each screen: there from the start but not showing, till it has a picture.
        void Attach(List<Display> displays)
        {
            if (!Find()) { Ready = false; return; }
            IntPtr inst = Native.GetModuleHandle(null);
            if (!registered)
            {
                wndProc = WindowProc;
                var wc = new WNDCLASSEX();
                wc.cbSize = Marshal.SizeOf(typeof(WNDCLASSEX));
                wc.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc);
                wc.hInstance = inst;
                wc.lpszClassName = ClassName;
                Native.RegisterClassEx(ref wc);
                registered = true;
            }
            foreach (Display d in displays)
            {
                var p = new Pane();
                p.Bounds = d.Bounds; p.Width = d.Bounds.Width; p.Height = d.Bounds.Height;
                var corner = new POINT();
                corner.X = p.Bounds.Left; corner.Y = p.Bounds.Top;
                Native.ScreenToClient(parent, ref corner);
                // (a window of the desktop's own from the start: one made by itself and handed to the
                // desktop afterwards does not show. Among the desktop's icons it has to be a layered one.)
                p.Hwnd = Native.CreateWindowEx(Native.WS_EX_NOACTIVATE | (raised ? Native.WS_EX_LAYERED : 0), ClassName, "Mundaiis", Native.WS_CHILD,
                    corner.X, corner.Y, p.Width, p.Height, parent, IntPtr.Zero, inst, IntPtr.Zero);
                if (p.Hwnd == IntPtr.Zero)
                {
                    // (all of them or none: it is tried again in a while)
                    Detach();
                    Ready = false;
                    return;
                }
                if (raised) Native.SetLayeredWindowAttributes(p.Hwnd, 0, 0, Native.LWA_ALPHA);
                Native.SetWindowPos(p.Hwnd, raised ? defView : IntPtr.Zero, corner.X, corner.Y, p.Width, p.Height, Native.SWP_NOACTIVATE);
                panes.Add(p);
            }
            Ready = panes.Count > 0;
        }

        void Detach()
        {
            foreach (Pane p in panes)
            {
                ReleaseDevice(p);
                if (Native.IsWindow(p.Hwnd)) Native.DestroyWindow(p.Hwnd);
            }
            panes.Clear();
            Drop(waiting, waitingFirst);
            waiting = null; waitingFirst = null;
        }

        bool Ours(IntPtr h)
        {
            foreach (Pane p in panes) if (p.Hwnd == h) return true;
            return false;
        }

        /// Sees that a window is still where its screen is, and just under the icons.
        void Place(Pane p)
        {
            RECT at;
            if (!Native.GetWindowRect(p.Hwnd, out at)) return;
            IntPtr above = Native.GetWindow(p.Hwnd, Native.GW_HWNDPREV);
            bool under = !raised || above == defView || Ours(above);
            if (under && at.SameAs(p.Bounds)) return;
            var corner = new POINT();
            corner.X = p.Bounds.Left; corner.Y = p.Bounds.Top;
            Native.ScreenToClient(parent, ref corner);
            Native.SetWindowPos(p.Hwnd, raised ? defView : IntPtr.Zero, corner.X, corner.Y, p.Width, p.Height, Native.SWP_NOACTIVATE);
        }

        /// Every couple of seconds: are the windows still there, one to a screen? (They go when the
        /// desktop itself starts afresh, and the screens can change.) If not, they are made anew.
        void Check(double now, List<Display> displays)
        {
            if (displays.Count == 0 || gaveUp) return;
            bool whole = panes.Count == displays.Count && Native.FindWindow("Progman", null) == progman;
            for (int i = 0; whole && i < panes.Count; i++)
                whole = panes[i].Bounds.SameAs(displays[i].Bounds) && Native.IsWindow(panes[i].Hwnd) && Native.GetParent(panes[i].Hwnd) == parent;
            if (!whole)
            {
                bool had = panes.Count > 0, was = Ready;
                Detach();
                Attach(displays);
                // (the first time, the land is being painted already; after that it has to be asked for)
                askDue = now + (had ? 1.0 : 20.0);
                if (Ready != was) wallpaper.Nudge(false);
            }
            else foreach (Pane p in panes) Place(p);

            // a window with nothing to show, and nothing on its way: the land is asked for afresh
            if (!Ready || nothing || waiting != null || now < askDue) return;
            bool empty = false;
            foreach (Pane p in panes) if (p.Now == null) empty = true;
            if (!empty) return;
            if (++asks > 3)
            {
                // it keeps coming to nothing: the clouds stand still from here on
                gaveUp = true;
                Detach();
                Ready = false;
                wallpaper.Nudge(false);
                return;
            }
            askDue = now + 20.0;
            wallpaper.Nudge(true);
        }

        /// Whether a window found at some spot of a screen is the desktop (so that the desktop shows there).
        bool IsDesktop(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            IntPtr root = Native.GetAncestor(h, Native.GA_ROOT);
            if (root == progman || root == parent) return true;
            uint process;
            Native.GetWindowThreadProcessId(root, out process);
            if (process == ownProcess) return true;     // (the snow's own window, while it takes the mouse: the desktop may well show through it)
            name.Length = 0;
            Native.GetClassName(root, name, 64);
            string kind = name.ToString();
            return kind == "WorkerW" || kind == "Progman";
        }

        /// Four times a second: can the desktop be seen on each screen? Sixteen spots spread over the screen
        /// are tried; it can if it shows at one of them at the least.
        void Probe()
        {
            bool woke = false, any = false;
            foreach (Pane p in panes)
            {
                bool seen = false;
                for (int i = 0; i < 16 && !seen; i++)
                {
                    var at = new POINT();
                    at.X = p.Bounds.Left + (int)(p.Width * (0.125 + 0.25 * (i & 3)));
                    at.Y = p.Bounds.Top + (int)(p.Height * (0.125 + 0.25 * (i >> 2)));
                    seen = IsDesktop(Native.WindowFromPoint(at));
                }
                if (seen && !p.Seen) { woke = true; p.FrameDue = 0; }
                p.Seen = seen;
                if (seen) any = true;
            }
            showing = any;
            // The painting thread paints clouds only while somebody can see the desktop somewhere: then for
            // every screen's layers, so that a window nobody can see just now is ready for when somebody can.
            foreach (Pane p in panes)
            {
                if (p.Now != null && p.Now.Of.Watched != any) p.Now.Of.Watched = any;
                if (p.Next != null && p.Next.Of.Watched != any) p.Next.Of.Watched = any;
            }
            if (woke) wallpaper.Nudge(false);
        }

        // ------------------------------------------------------------------ pictures

        bool EnsureDevice(Pane p, double now)
        {
            if (p.Target != null) return true;
            if (now < p.RetryAt) return false;
            var rtp = new D2D_RENDER_TARGET_PROPERTIES();
            rtp.PixelFormat.Format = D2D.DXGI_FORMAT_B8G8R8A8_UNORM;
            rtp.PixelFormat.AlphaMode = IgnoreAlpha;
            rtp.DpiX = 96f;
            rtp.DpiY = 96f;
            var hp = new D2D_HWND_RENDER_TARGET_PROPERTIES();
            hp.Hwnd = p.Hwnd;
            hp.PixelSize = new D2D_SIZE_U(p.Width, p.Height);
            hp.PresentOptions = D2D.PRESENT_OPTIONS_IMMEDIATELY;
            ID2D1HwndRenderTarget target;
            int hr = factory.CreateHwndRenderTarget(ref rtp, ref hp, out target);
            if (hr < 0 || target == null) { p.RetryAt = now + 2.0; return false; }
            p.Target = target;
            return true;
        }

        static void Release(Cloud c)
        {
            if (c.Ptr != IntPtr.Zero) { Marshal.Release(c.Ptr); c.Ptr = IntPtr.Zero; }
            D2D.Release(c.Bitmap);
            c.Bitmap = null;
        }

        static void Release(Stack s)
        {
            if (s == null) return;
            if (s.BackPtr != IntPtr.Zero) { Marshal.Release(s.BackPtr); s.BackPtr = IntPtr.Zero; }
            if (s.FrontPtr != IntPtr.Zero) { Marshal.Release(s.FrontPtr); s.FrontPtr = IntPtr.Zero; }
            D2D.Release(s.Back); s.Back = null;
            D2D.Release(s.Front); s.Front = null;
            foreach (Cloud c in s.Clouds) Release(c);
            s.Clouds.Clear();
        }

        void ReleaseDevice(Pane p)
        {
            Release(p.Now); p.Now = null;
            Release(p.Next); p.Next = null;
            if (p.HaloPtr != IntPtr.Zero) { Marshal.Release(p.HaloPtr); p.HaloPtr = IntPtr.Zero; }
            D2D.Release(p.Halo); p.Halo = null;
            if (p.InkPtr != IntPtr.Zero) { Marshal.Release(p.InkPtr); p.InkPtr = IntPtr.Zero; }
            D2D.Release(p.Ink); p.Ink = null;
            D2D.Release(p.Target);
            p.Target = null;
        }

        /// Gets what a window draws the stars with, if it has not got it yet. False if it cannot be had.
        bool Starlight(Pane p)
        {
            if (inkless) return false;
            if (p.Ink == null)
            {
                var black = new D2D_COLOR_F();
                black.A = 1f;
                IntPtr brush;
                if (p.Target.CreateSolidColorBrush(ref black, IntPtr.Zero, out brush) < 0 || brush == IntPtr.Zero) return false;
                try { p.Ink = (ID2D1SolidColorBrush)Marshal.GetObjectForIUnknown(brush); }
                catch (Exception) { inkless = true; }
                if (p.Ink == null) { Marshal.Release(brush); return false; }
                p.InkPtr = brush;
            }
            if (p.Halo == null)
            {
                fixed (byte* dots = Stars.HaloDots()) p.Halo = Picture(p, (IntPtr)dots, Stars.HaloSize, Stars.HaloSize, out p.HaloPtr);
            }
            return p.Halo != null;
        }

        void Hide(Pane p)
        {
            if (p.Shown && Native.IsWindow(p.Hwnd)) Native.ShowWindow(p.Hwnd, Native.SW_HIDE);
            p.Shown = false;
            p.Alpha = 0;
        }

        /// What draws the window is gone (the graphics driver started afresh, the computer slept...), and
        /// its pictures with it: the window steps aside till there are new ones.
        void LoseDevice(Pane p, double now)
        {
            ReleaseDevice(p);
            p.RetryAt = now + 0.5;
            Hide(p);
            if (askDue > now + 1.0) askDue = now + 1.0;
        }

        static ID2D1Bitmap Picture(Pane p, IntPtr dots, int width, int height, out IntPtr ptr)
        {
            ptr = IntPtr.Zero;
            D2D_BITMAP_PROPERTIES props = D2D.BitmapProperties();
            ID2D1Bitmap made;
            if (p.Target.CreateBitmap(new D2D_SIZE_U(width, height), dots, (uint)(width * 4), ref props, out made) < 0 || made == null) return null;
            ptr = Marshal.GetComInterfaceForObject(made, typeof(ID2D1Bitmap));
            return made;
        }

        static Cloud Upload(Pane p, SkyFrame frame, double now)
        {
            if (frame.Dots == IntPtr.Zero) return null;
            var c = new Cloud();
            c.Bitmap = Picture(p, frame.Dots, frame.Width, frame.Height, out c.Ptr);
            if (c.Bitmap == null) return null;
            c.Width = frame.Width; c.Height = frame.Height; c.Margin = frame.Margin;
            c.Moment = frame.Moment;
            c.Since = now;
            return c;
        }

        /// Takes what the painting thread has handed over, and gets it into the windows.
        void Take(double now)
        {
            List<Layers> world;
            List<SkyFrame> first, frames = null;
            lock (gate)
            {
                world = handedWorld; first = handedFirst;
                handedWorld = null; handedFirst = null;
                if (handedFrames.Count > 0)
                {
                    frames = new List<SkyFrame>(handedFrames);
                    handedFrames.Clear();
                }
            }
            if (world != null)
            {
                Drop(waiting, waitingFirst);            // (layers that had not got to every window yet: these are newer)
                waiting = world; waitingFirst = first; waitingAt = 0;
                nothing = world.Count == 0;
                if (nothing)
                {
                    foreach (Pane p in panes)
                    {
                        Release(p.Now); p.Now = null;
                        Release(p.Next); p.Next = null;
                        Hide(p);
                    }
                    waiting = null; waitingFirst = null;
                }
            }
            if (frames != null)
            {
                foreach (SkyFrame frame in frames)
                {
                    foreach (Pane p in panes)
                    {
                        if (p.Target == null) continue;
                        Stack s = p.Next != null && p.Next.Of == frame.Of ? p.Next : (p.Now != null && p.Now.Of == frame.Of ? p.Now : null);
                        if (s == null) continue;
                        Cloud c = Upload(p, frame, now);
                        if (c == null) continue;
                        s.Clouds.Add(c);
                        p.FrameDue = 0;
                    }
                    frame.Free();
                }
            }
            // layers go into one window each time round: it takes a moment, and the snow is not to stutter
            if (waiting != null)
            {
                if (waitingAt < panes.Count) Begin(panes[waitingAt++], now);
                if (waitingAt >= panes.Count)
                {
                    Drop(waiting, waitingFirst);
                    waiting = null; waitingFirst = null;
                }
            }
        }

        /// Gives a window the layers that are waiting: those of its own size, or else of the shape nearest
        /// to its own (they are stretched to fit).
        void Begin(Pane p, double now)
        {
            int best = -1;
            double least = double.MaxValue;
            for (int i = 0; i < waiting.Count; i++)
            {
                Layers l = waiting[i];
                double off = l.Width == p.Width && l.Height == p.Height ? -1.0
                    : Math.Abs(Math.Log(((double)l.Width / l.Height) / ((double)p.Width / p.Height)));
                if (off < least) { least = off; best = i; }
            }
            if (best < 0 || waiting[best].Back == null || !EnsureDevice(p, now)) return;
            Layers of = waiting[best];
            var s = new Stack();
            s.Of = of;
            s.Since = now;
            s.Back = Picture(p, (IntPtr)of.Back, of.Width, of.Height, out s.BackPtr);
            if (s.Back != null) s.Front = Picture(p, (IntPtr)of.Front, of.Width, of.Height, out s.FrontPtr);
            if (s.Front == null)
            {
                Release(s);
                LoseDevice(p, now);
                return;
            }
            Cloud c = best < waitingFirst.Count ? Upload(p, waitingFirst[best], now) : null;
            if (c != null)
            {
                c.Since = -1e9;
                s.Clouds.Add(c);
            }
            if (p.Next != null)
            {
                // (one was still coming in: it is in, as of now)
                Release(p.Now);
                p.Now = p.Next;
                p.Next = null;
            }
            if (p.Now == null) p.Now = s; else p.Next = s;
            // often enough for the clouds at the top of the picture to move a quarter of a dot at a time
            float across, lean;
            of.Slide(Wind, out across, out lean);
            p.Pace = 1.0 / Math.Max(8.0, Math.Min(30.0, 4.0 * Math.Abs(across) * p.Width / of.Width));
            p.FrameDue = 0;
            p.Stale = true;
            asks = 0;
        }

        // ------------------------------------------------------------------ each frame

        /// Called by the app whenever it comes round (not while the screen is locked): looks after the
        /// windows, takes what there is to take, and draws the ones whose next frame is due.
        public void Tick(double now, List<Display> displays)
        {
            if (disposed) return;
            if (now >= checkDue) { checkDue = now + 2.0; Check(now, displays); }
            Take(now);
            if (now >= probeDue) { probeDue = now + 0.25; Probe(); }
            double due = now + 0.25;
            foreach (Pane p in panes)
            {
                // (While nobody can see the desktop anywhere, nothing is drawn but new layers, once: what
                // comes into view when somebody can again is then never long out of date.)
                if (p.Now == null || !(showing || p.Stale)) continue;
                if (now >= p.FrameDue) Draw(p, now);
                if (p.Now != null && p.FrameDue < due) due = p.FrameDue;
            }
            NextDue = due;
        }

        void Draw(Pane p, double now)
        {
            ID2D1HwndRenderTarget rt = p.Target;
            if (rt == null) return;
            float coming = 1f;
            if (p.Next != null)
            {
                coming = p.Seen ? (float)((now - p.Next.Since) / WorldFade) : 1f;
                if (coming >= 1f)
                {
                    Release(p.Now);
                    p.Now = p.Next;
                    p.Next = null;
                }
                else coming = coming * coming * (3f - 2f * coming);
            }
            double moment = Drawing();
            rt.BeginDraw();
            bool busy = false;                          // (something is fading that wants more frames than the clouds' drifting does)
            Paint(p, p.Now, now, moment);
            if (p.Next != null)
            {
                var whole = new D2D_MATRIX_3X2_F();
                whole.M11 = 1f; whole.M22 = 1f;
                rt.SetTransform(ref whole);
                var layer = new D2D_LAYER_PARAMETERS();
                layer.ContentBounds = new D2D_RECT_F(0, 0, p.Width, p.Height);
                layer.MaskTransform.M11 = 1f;
                layer.MaskTransform.M22 = 1f;
                layer.Opacity = coming;
                rt.PushLayer(ref layer, IntPtr.Zero);
                Paint(p, p.Next, now, moment);
                rt.PopLayer();
                busy = true;
            }
            int hr = rt.EndDraw(IntPtr.Zero, IntPtr.Zero);
            if (hr < 0)
            {
                LoseDevice(p, now);
                return;
            }
            p.Stale = false;
            if (!p.Shown)
            {
                p.Shown = true;
                p.ShownSince = now;
                p.Alpha = 0;
                if (raised) Native.SetLayeredWindowAttributes(p.Hwnd, 0, 0, Native.LWA_ALPHA);
                Native.ShowWindow(p.Hwnd, Native.SW_SHOWNOACTIVATE);
            }
            if (raised && p.Alpha < 255)
            {
                // it appears gently, over the desktop's background (which is the same picture)
                double t = p.Seen ? (now - p.ShownSince) / Appear : 1.0;
                p.Alpha = t >= 1.0 ? (byte)255 : (byte)(255.0 * t * t * (3.0 - 2.0 * t));
                Native.SetLayeredWindowAttributes(p.Hwnd, 0, p.Alpha, Native.LWA_ALPHA);
                busy = true;
            }
            p.FrameDue = now + (busy ? 1.0 / 30.0 : (p.Seen ? p.Pace : Warm));
        }

        /// Draws what lies behind the clouds: the layer behind; and under it, in a night's picture, the
        /// stars (so many of them, in `spots`: see Stars.Place). That layer's cover tells where they show,
        /// and where it has none its light is added to theirs (see Layers.Starry).
        void Behind(Pane p, Stack s, ref D2D_MATRIX_3X2_F plain, ref D2D_RECT_F all, int stars)
        {
            ID2D1HwndRenderTarget rt = p.Target;
            Layers of = s.Of;
            rt.SetTransform(ref plain);
            if (of.Starry)
            {
                var ink = new D2D_COLOR_F();
                ink.A = 1f;
                if (!Starlight(p)) rt.Clear(ref ink);
                else
                {
                    // black, for the sky's light to be added to; then each star, a square turned as it lies
                    p.Ink.SetColor(ref ink);
                    rt.FillRectangle(ref all, p.InkPtr);
                    var unit = new D2D_RECT_F(-1f, -1f, 1f, 1f);
                    var at = new D2D_MATRIX_3X2_F();
                    for (int i = 0; i < stars; i++)
                    {
                        at.M11 = spots[i].UX * plain.M11; at.M12 = spots[i].UY * plain.M22;
                        at.M21 = spots[i].VX * plain.M11; at.M22 = spots[i].VY * plain.M22;
                        at.Dx = spots[i].X * plain.M11; at.Dy = spots[i].Y * plain.M22;
                        rt.SetTransform(ref at);
                        ink.R = spots[i].R; ink.G = spots[i].G; ink.B = spots[i].B;
                        p.Ink.SetColor(ref ink);
                        rt.FillRectangle(ref unit, p.InkPtr);
                    }
                    // ...and the faint glow round each, its light added to what is there
                    rt.SetTransform(ref plain);
                    float reach = Stars.HaloWide * of.Height;
                    var whole = new D2D_RECT_F(0, 0, Stars.HaloSize, Stars.HaloSize);
                    for (int i = 0; i < stars; i++)
                    {
                        if (spots[i].Halo < Stars.HaloLeast) continue;
                        var round = new D2D_RECT_F(spots[i].X - reach, spots[i].Y - reach, spots[i].X + reach, spots[i].Y + reach);
                        rt.DrawBitmap(p.HaloPtr, ref round, spots[i].Halo, D2D.INTERPOLATION_LINEAR, ref whole);
                    }
                }
            }
            rt.DrawBitmap(s.BackPtr, ref all, 1f, D2D.INTERPOLATION_LINEAR, ref all);
        }

        /// Draws one picture of the land: the layer behind (with the stars, by night, turned to where they
        /// are at `moment`), the clouds slid to where they are then, the layer in front.
        void Paint(Pane p, Stack s, double now, double moment)
        {
            ID2D1HwndRenderTarget rt = p.Target;
            Layers of = s.Of;
            float sx = (float)p.Width / of.Width, sy = (float)p.Height / of.Height;
            var plain = new D2D_MATRIX_3X2_F();
            plain.M11 = sx; plain.M22 = sy;
            var all = new D2D_RECT_F(0, 0, of.Width, of.Height);
            int stars = of.Starry ? Stars.Place(of, moment, spots) : 0;
            Behind(p, s, ref plain, ref all, stars);

            // A new picture of the clouds comes in over the one before, which then goes. It comes in as
            // sky and clouds together, a whole picture fading in over a whole picture: clouds fading in by
            // themselves over the others would make every soft edge thicker for as long as both were there.
            while (s.Clouds.Count > 1 && now - s.Clouds[1].Since >= Fade)
            {
                Release(s.Clouds[0]);
                s.Clouds.RemoveAt(0);
            }
            for (int i = 0; i < s.Clouds.Count; i++)
            {
                Cloud c = s.Clouds[i];
                bool coming = i > 0;
                if (coming)
                {
                    double show = (now - c.Since) / Fade;
                    if (show <= 0.002) continue;
                    rt.SetTransform(ref plain);
                    var layer = new D2D_LAYER_PARAMETERS();
                    layer.ContentBounds = new D2D_RECT_F(of.SkyLeft, of.SkyTop, of.SkyRight, of.SkyBottom);     // (the clouds show nowhere else)
                    layer.MaskTransform.M11 = 1f;
                    layer.MaskTransform.M22 = 1f;
                    layer.Opacity = (float)Math.Min(1.0, show);
                    rt.PushLayer(ref layer, IntPtr.Zero);
                    Behind(p, s, ref plain, ref all, stars);
                }
                // slid from the moment it was painted for to this one (no further than it has margin for)
                double on = moment - c.Moment;
                if (on > Span) on = Span; else if (on < -Span) on = -Span;
                float across, lean;
                of.Slide(on * Wind, out across, out lean);
                var slid = new D2D_MATRIX_3X2_F();
                slid.M11 = sx; slid.M21 = sx * lean; slid.M22 = sy; slid.Dx = -sx * across;
                rt.SetTransform(ref slid);
                int scale = of.OpenScale;
                var dest = new D2D_RECT_F(-c.Margin * scale, 0, (c.Width - c.Margin) * scale, c.Height * scale);
                var from = new D2D_RECT_F(0, 0, c.Width, c.Height);
                rt.DrawBitmap(c.Ptr, ref dest, 1f, D2D.INTERPOLATION_LINEAR, ref from);
                if (coming) rt.PopLayer();
            }

            rt.SetTransform(ref plain);
            rt.DrawBitmap(s.FrontPtr, ref all, 1f, D2D.INTERPOLATION_LINEAR, ref all);
        }

        public void Dispose()
        {
            List<Layers> world;
            List<SkyFrame> first, frames;
            lock (gate)
            {
                disposed = true;
                world = handedWorld; first = handedFirst;
                frames = new List<SkyFrame>(handedFrames);
                handedWorld = null; handedFirst = null;
                handedFrames.Clear();
            }
            Drop(world, first);
            Drop(null, frames);
            Detach();
            Ready = false;
        }
    }
}
