using System;
using System.Collections.Generic;

namespace Mundaiis
{
    internal sealed class Display
    {
        public RECT Bounds, Work;
        public float Scale = 1f;
        public int RefreshHz;
        public bool Fullscreen;
        public Surface Floor;         // what catches the snow at the bottom: the top of the taskbar, or the screen's own edge
        public RECT Bar;              // the taskbar standing along the bottom edge (showing, or hidden just below it)...
        public int BarZ;
        public double BarSeen = -10;  // ...and when it was last there
    }

    internal struct Occluder
    {
        public IntPtr Hwnd;
        public RECT Rect;
        public int Z;
        public bool Taskbar, Zoomed;
    }

    internal struct Flake
    {
        public float X, Y, R, Alpha, Speed, SwayAmp, SwayFreq, Phase, Depth;
        public int Home;          // display it falls on
        public bool Resting;      // finished falling while snowfall is paused
        public float ShrinkTime;  // when the snowfall gets lighter, extra flakes shrink away over this many seconds (0: it stays)
        public float Shrunk;      // ...how many of them have passed
        public float FullR;       // ...and its size when it started
    }

    internal sealed class Clump
    {
        public float X, Y, VX, VY, R, Scale;
        public float Ox, Oy, R2;  // a second, smaller lump stuck to it, so it isn't a perfect ball
        public Surface Source;    // the ledge it fell off (it never lands back there)
        public float Alpha = 0.97f;   // how solid it looks (a bit knocked off a flake keeps the flake's look)
        public float PushX, PushY;    // a shove from the mouse pointer, which the air soon takes away
        public float Lag;             // it broke off partway through a frame: the part of the frame already gone
    }

    internal struct Sparkle
    {
        public Surface S;
        public int Col;
        public float T, Dur, Size;
    }

    /// Everything that moves: the snowflakes, the windows they land on, the piles and what falls off them.
    internal sealed partial class World
    {
        // ---- Snowflake tuning. One number per Snowfall setting, in the tray menu's order:
        //                                         Light  Moderate  Heavy  Blizzard
        static readonly int[]   FlakesPer1080p = { 150,   250,      500,   1000 };   // how many flakes are in the air (on a 1920x1080 screen)
        static readonly float[] FlakeSize      = { 1f,    1f,       1f,    1f   };   // how big every flake is (1 = normal, 2 = twice as wide)
        static readonly float[] BigChance      = { 0f,    0.0f,     0f,    0f   };   // share of flakes that come out big (0.1 = 1 in 10)
        static readonly float[] BigSize        = { 1f,    1f,     1f,    1f   };   // how much bigger those big ones are
        static readonly float[] FallSpeed      = { 1f,    1f,       1f,    1.3f };   // how fast flakes fall (1 = normal)
        static readonly float[] WindBoost      = { 1f,    1f,       1f,    1.5f };   // how hard the wind pushes them, on top of the Wind setting
        static readonly float[] Accumulation   = { 0.9f,  1.25f,    1.5f,  1.9f };   // how much snow a landed flake adds to a pile (per its area)
        const float PileRate = 0.1f;                                                 // ...times this, on every setting (0.1 = one fifth)
        static readonly float[] WindAmp = { 7f, 24f, 52f };                          // wind strength for each Wind setting: Calm, Breezy, Gusty
        const float ShrinkMin = 1f, ShrinkMax = 2.5f;                                // lowering Snowfall: each extra flake shrinks away within this many seconds
        static readonly bool PointerHitsFlakes = true;                               // flakes that touch the mouse pointer break and drop (false: they pass through)
        const float PointerFling = 1.25f;                                            // ...and a moving pointer bats them away: hit head-on, a bit leaves at this many times its speed
        const float PointerFlingReach = 120f;                                        // ...then the air slows it down fast: the bigger this, the farther it flies
        const float TreeShakeSpeed = 350f;                                           // how fast the pointer must swipe through the pine tree to shake it (pixels a second at 100%)
        const float TreeEvery = 10f;                                                 // every so many seconds, each screen's floor and each window with some snow on it...
        const float TreeChance = 0.2f;                                               // ...gets this chance (0.2 = 1 in 5) to sprout a pine tree there (one on each)...
        const float TreeSnow = 3f;                                                   // ...once its snow is this deep on average (pixels at 100% scaling)
        const float LightsEvery = 15f;                                               // every so many seconds, each window with a snowy ledge...
        const float LightsChance = 0.2f;                                             // ...gets this chance (0.2 = 1 in 5) to have one more string of Christmas lights put up (top-left, top-right or in between), till it has all three
        const float TreeKnockSpeed = 800f;                                           // shaking a window back and forth this fast (pixels a second at 100%) knocks its tree off
        const float TreeThrowSpeed = 1100f;                                          // letting go of a carried tree while moving it this fast (pixels a second at 100%) throws it: it flies off and shrinks away
        const float TreeDropLimit = 160f;                                            // letting go of it higher than this above the ledge under it (pixels at 100%): it shrinks away as it falls
        const float SnowballStart = 14f;                                             // moving the pointer this far through a pile rolls up a snowball (pixels at 100%)...
        const float SnowballGrowth = 0.16f;                                          // ...which gets this many pixels wider for every pixel it rolls through deep snow (no limit: in thinner snow, a big one grows more slowly)
        const float SnowballLasts = 3f;                                              // a snowball left alone this many seconds (by the pointer and by other snowballs) slumps into a heap of snow
        const float SnowballKnockSpeed = 800f;                                       // moving a window this fast (pixels a second at 100%) throws its snowball off
        // back to front; at the same depth, the pine tree's snow before the floor's (which covers its trunk)
        static readonly Comparison<PineTree> TreesBackToFront = (a, b) => b.Z.CompareTo(a.Z);
        static readonly Comparison<Surface> BackToFront = (a, b) => a.Z != b.Z ? b.Z.CompareTo(a.Z)
            : (a.Kind == SurfaceKind.Branch ? 0 : 1).CompareTo(b.Kind == SurfaceKind.Branch ? 0 : 1);
        const int MaxClumps = 3500;

        public readonly Settings Settings;
        public readonly List<Display> Displays = new List<Display>();
        public readonly List<Occluder> Occluders = new List<Occluder>();      // front-most first
        public readonly List<Surface> Surfaces = new List<Surface>();         // back-most first
        public readonly List<Clump> Clumps = new List<Clump>();
        public readonly List<Sparkle> Sparkles = new List<Sparkle>();
        public readonly List<Shoveler> Shovelers = new List<Shoveler>();
        public readonly List<Tossed> Tossed = new List<Tossed>();
        public readonly HashSet<IntPtr> OwnWindows = new HashSet<IntPtr>();
        public Flake[] Flakes = new Flake[0];
        public readonly List<PineTree> Trees = new List<PineTree>();         // every pine tree to draw, back to front
        readonly List<PineTree> sprouted = new List<PineTree>();             // the pine trees, on screens' floors and on windows
        PineTree held;                                                       // the one the mouse pointer is carrying, if any...
        int grabDX, grabDY, carriedX, carriedY;                              // ...where the pointer holds it (from its picture's corner), where the pointer was...
        float carryVX, carryVY;                                              // ...and how fast it's carried (pixels a second, evened out)
        public int CursorX, CursorY;                                         // where the mouse pointer's hot spot is (screen)
        public bool OverTree, NearTree;                                      // it's over a pine tree it can pick up (the snow layer takes the mouse there); it's near one
        public double Time;
        public int Frame;
        public bool Animating;
        public long Signature;

        readonly Dictionary<IntPtr, Surface> windowSurfaces = new Dictionary<IntPtr, Surface>();
        readonly List<Surface> floors = new List<Surface>();                  // one for each display, in the same order
        readonly Dictionary<IntPtr, WinInfo> infos = new Dictionary<IntPtr, WinInfo>();
        readonly List<IntPtr> enumList = new List<IntPtr>();
        readonly List<IntPtr> scratch = new List<IntPtr>();
        readonly EnumWindowsProc enumProc;
        readonly Random rnd = new Random();
        readonly Pointer pointer = new Pointer();
        List<RECT> pieces = new List<RECT>(), piecesTmp = new List<RECT>();
        readonly float windP1, windP2, windP3, windDir;
        double nextFullscreenCheck, nextShovelCheck;
        int activeFlakes;
        RECT virtualBounds;
        IntPtr quickSettings;          // Windows 11's Quick Settings panel, once found
        double quickSettingsSearch;    // when to look for it again while it isn't there

        sealed class WinInfo
        {
            public string Class;
            public bool Ignore, Taskbar, HasFrame, Cloaked;
            public RECT LastRect, Frame;
            public double CloakCheck;
            public int Seen;
        }

        public World(Settings settings)
        {
            Settings = settings;
            enumProc = (h, l) => { enumList.Add(h); return true; };
            windP1 = R01() * 6.283f;
            windP2 = R01() * 6.283f;
            windP3 = R01() * 6.283f;
            windDir = rnd.Next(2) == 0 ? -1f : 1f;
        }

        float R01() { return (float)rnd.NextDouble(); }
        float BaseScale { get { return Displays.Count > 0 ? Displays[0].Scale : 1f; } }

        // ------------------------------------------------------------------ setup

        public void SetDisplays(List<Display> list)
        {
            foreach (Surface s in windowSurfaces.Values) s.Dead = true;
            foreach (Surface s in floors) s.Dead = true;
            foreach (PineTree t in sprouted) foreach (Surface s in t.Tiers) s.Dead = true;
            sprouted.Clear();
            Trees.Clear();
            held = null;
            windowSurfaces.Clear();
            floors.Clear();
            Surfaces.Clear();
            Clumps.Clear();
            Sparkles.Clear();
            Shovelers.Clear();
            Tossed.Clear();
            Balls.Clear();
            ForgetLights();
            Displays.Clear();
            Displays.AddRange(list);
            Flakes = new Flake[0];
            if (Displays.Count == 0) return;
            virtualBounds = Displays[0].Bounds;
            foreach (Display d in Displays)
            {
                RECT b = d.Bounds;
                virtualBounds = new RECT(Math.Min(virtualBounds.Left, b.Left), Math.Min(virtualBounds.Top, b.Top),
                                         Math.Max(virtualBounds.Right, b.Right), Math.Max(virtualBounds.Bottom, b.Bottom));
                // Every screen has a floor. It is the top of the taskbar while one stands there and the
                // bottom edge of the screen otherwise; either way it is the same pile of snow.
                var g = new Surface(IntPtr.Zero, SurfaceKind.Ground, b.Left, b.Bottom - 1, b.Right, d.Scale, rnd.Next());
                g.Z = -1;             // in front of every window
                floors.Add(g);
                d.Floor = g;
            }
            ApplyDensity();
        }

        /// True if these are the screens we already have, so nothing needs to start over.
        public bool SameDisplays(List<Display> list)
        {
            if (list.Count != Displays.Count) return false;
            for (int i = 0; i < list.Count; i++)
            {
                Display a = Displays[i], b = list[i];
                if (!a.Bounds.SameAs(b.Bounds) || a.Scale != b.Scale || a.RefreshHz != b.RefreshHz) return false;
            }
            for (int i = 0; i < list.Count; i++) Displays[i].Work = list[i].Work;
            return true;
        }

        /// Sizes the flake population to the snowfall setting, keeping the flakes already in the air.
        /// They are kept in order from far to near, so when there are too many, flakes are kept at even
        /// steps along that order: the near, big ones thin out just as much as the far, small ones. The
        /// others don't vanish mid-air: each one shrinks away as it falls.
        public void ApplyDensity()
        {
            var list = new List<Flake>();
            var mine = new List<Flake>();
            for (int di = 0; di < Displays.Count; di++)
            {
                Display d = Displays[di];
                double logicalArea = (double)d.Bounds.Width * d.Bounds.Height / (d.Scale * d.Scale);
                int want = (int)(FlakesPer1080p[Settings.Density] * logicalArea / (1920.0 * 1080.0));
                mine.Clear();
                foreach (Flake old in Flakes)
                {
                    if (old.Home != di) continue;
                    if (old.ShrinkTime > 0f) list.Add(old);       // already on its way out
                    else mine.Add(old);
                }
                int have = Math.Min(want, mine.Count), next = 0;
                for (int k = 0; k < have; k++)
                {
                    int keep = (int)((2L * k + 1) * mine.Count / (2L * have));
                    while (next < keep) Retire(mine[next++], list);
                    list.Add(mine[next++]);
                }
                while (next < mine.Count) Retire(mine[next++], list);
                for (; have < want; have++)
                {
                    var f = new Flake();
                    f.Home = di;
                    f.Depth = (float)Math.Pow(rnd.NextDouble(), 1.35);
                    Spawn(ref f, true);
                    if (Settings.Paused) f.Resting = true;
                    list.Add(f);
                }
            }
            list.Sort((a, b) => a.Depth.CompareTo(b.Depth));    // far, small flakes are drawn first
            Flakes = list.ToArray();
        }

        /// A flake the lighter snowfall can do without. One in the air shrinks away as it falls, each in
        /// its own time; one waiting out a pause is out of sight, so it can just go.
        void Retire(Flake f, List<Flake> list)
        {
            if (f.Resting) return;
            f.ShrinkTime = ShrinkMin + (ShrinkMax - ShrinkMin) * R01();
            f.Shrunk = 0f;
            f.FullR = f.R;
            list.Add(f);
        }

        void Spawn(ref Flake f, bool spreadAbove)
        {
            Display d = Displays[f.Home];
            float s = d.Scale, depth = f.Depth;
            int level = Settings.Density;
            float size = FlakeSize[level] * (R01() < BigChance[level] ? BigSize[level] : 1f);
            f.R = s * (0.7f + 2.5f * (float)Math.Pow(depth, 1.25)) * (0.88f + 0.24f * R01()) * size;
            f.Alpha = 0.5f + 0.5f * depth;
            f.Speed = s * (40f + 72f * depth) * (0.85f + 0.3f * R01()) * FallSpeed[level];
            f.SwayAmp = s * (3f + 12f * depth) * (0.5f + 0.5f * R01());
            f.SwayFreq = 0.6f + 1.1f * R01();
            f.Phase = R01() * 6.283f;
            f.X = d.Bounds.Left + R01() * d.Bounds.Width;
            f.Y = spreadAbove
                ? d.Bounds.Top - R01() * d.Bounds.Height * 0.9f - f.R
                : d.Bounds.Top - f.R - 2f - R01() * 30f * s;
            f.Resting = false;
        }

        // ------------------------------------------------------------------ per frame

        public void Step(float dt)
        {
            Time += dt;
            Frame++;
            if (Displays.Count == 0) { Animating = false; return; }
            TrackWindows();
            Reconcile(dt);
            if (Time >= nextFullscreenCheck) { CheckFullscreen(); nextFullscreenCheck = Time + 0.5; }
            if (PointerHitsFlakes) pointer.Update(Displays); else pointer.Active = false;
            POINT cursor;
            if (Native.GetCursorPos(out cursor)) { CursorX = cursor.X; CursorY = cursor.Y; }
            if (held != null) pointer.Active = false;     // carrying a tree, the pointer neither bats snowflakes nor rolls snowballs
            UpdateTrees(dt);
            LookForTrees();
            UpdateLights(dt);
            UpdateSnowballs(dt);
            UpdateFlakes(dt);
            UpdateClumps(dt);
            UpdatePiles(dt);
            UpdateSparkles(dt);
            UpdateShovelers(dt);
            for (int i = 0; i < Surfaces.Count; i++) Surfaces[i].RenderDirty();

            Animating = activeFlakes > 0 || Clumps.Count > 0 || Sparkles.Count > 0
                        || Shovelers.Count > 0 || Tossed.Count > 0 || Balls.Count > 0 || TreesBusy() || LightsBusy();
            long sig = 17;
            foreach (Surface s in Surfaces)
            {
                if (!s.HasSnow) continue;
                sig = sig * 31 + s.Left; sig = sig * 31 + s.Top; sig = sig * 31 + s.Right;
                sig = sig * 31 + s.Z; sig = sig * 31 + s.Version;
            }
            foreach (Occluder o in Occluders)
            {
                sig = sig * 31 + o.Rect.Left; sig = sig * 31 + o.Rect.Top;
                sig = sig * 31 + o.Rect.Right; sig = sig * 31 + o.Rect.Bottom;
            }
            foreach (PineTree t in Trees)
            {
                sig = sig * 31 + t.Left; sig = sig * 31 + t.Top; sig = sig * 31 + t.Z;
                sig = sig * 31 + (long)Math.Round(t.Sway * 8f); sig = sig * 31 + (long)Math.Round(t.Size * 64f);
            }
            foreach (WindowLights c in Lights)
            {
                sig = sig * 31 + c.Left; sig = sig * 31 + c.Top; sig = sig * 31 + c.Z;
                sig = sig * 31 + (long)Math.Round(c.Size * 64f);
            }
            if (Lights.Count > 0) sig = sig * 31 + (long)(Time * 15.0);   // the lights twinkle: a fresh picture now and then
            foreach (Snowball b in Balls)
            {
                sig = sig * 31 + (long)Math.Round(b.X * 4f); sig = sig * 31 + (long)Math.Round(b.Y * 4f);
                sig = sig * 31 + (long)Math.Round(b.R * 8f); sig = sig * 31 + (long)Math.Round(b.Angle * 32f);
            }
            Signature = sig;
        }

        /// Lists the visible windows front to back, with the frame bounds you actually see.
        void TrackWindows()
        {
            enumList.Clear();
            Native.EnumWindows(enumProc, IntPtr.Zero);
            Occluders.Clear();
            int z = 0;
            Occluder panel;
            if (TrackQuickSettings(out panel)) { panel.Z = z++; Occluders.Add(panel); }    // in front of every window
            for (int k = 0; k < enumList.Count; k++)
            {
                IntPtr h = enumList[k];
                if (OwnWindows.Contains(h) || !Native.IsWindowVisible(h)) continue;
                WinInfo info;
                if (!infos.TryGetValue(h, out info))
                {
                    info = new WinInfo();
                    info.Class = Native.ClassNameOf(h);
                    info.Taskbar = info.Class == "Shell_TrayWnd" || info.Class == "Shell_SecondaryTrayWnd";
                    info.Ignore = info.Class == "Progman" || info.Class == "WorkerW";
                    info.CloakCheck = -1;
                    infos[h] = info;
                }
                info.Seen = Frame;
                if (info.Ignore || Native.IsIconic(h)) continue;
                int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
                if (!info.Taskbar)
                {
                    if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_TRANSPARENT)) != 0) continue;
                    if ((ex & Native.WS_EX_LAYERED) != 0)
                    {
                        uint key, flags; byte alpha;
                        if (Native.GetLayeredWindowAttributes(h, out key, out alpha, out flags)
                            && (flags & Native.LWA_ALPHA) != 0 && alpha < 10) continue;
                    }
                    if (Time >= info.CloakCheck)
                    {
                        info.Cloaked = Native.IsCloaked(h);       // hidden UWP apps, other virtual desktops
                        info.CloakCheck = Time + 0.25 + rnd.NextDouble() * 0.15;
                    }
                    if (info.Cloaked) continue;
                }
                RECT wr;
                if (!Native.GetWindowRect(h, out wr)) continue;
                if (!info.HasFrame || !wr.SameAs(info.LastRect))
                {
                    RECT fr;
                    info.LastRect = wr;
                    info.Frame = Native.TryGetFrameBounds(h, out fr) && !fr.IsEmpty ? fr : wr;
                    info.HasFrame = true;
                }
                RECT r = info.Frame;
                if (r.Width < 40 || r.Height < 24 || !OnAnyDisplay(r)) continue;
                if (info.Taskbar)
                {
                    // a taskbar that has hidden itself hangs off the bottom of its screen: keep the part on it
                    Display own = DisplayAt(r.Left + r.Width / 2, r.Top);
                    if (own != null && r.Bottom > own.Bounds.Bottom) r.Bottom = own.Bounds.Bottom;
                }
                if (!info.Taskbar && (ex & Native.WS_EX_TOPMOST) != 0 && (ex & Native.WS_EX_LAYERED) != 0 && CoversADisplay(r))
                    continue;                                     // invisible full-screen overlays from other apps
                Occluder o;
                o.Hwnd = h;
                o.Rect = r;
                o.Z = z++;
                o.Taskbar = info.Taskbar;
                o.Zoomed = !info.Taskbar && Native.IsZoomed(h);
                Occluders.Add(o);
            }
            if ((Frame & 255) == 0)
            {
                scratch.Clear();
                foreach (var kv in infos) if (Frame - kv.Value.Seen > 120) scratch.Add(kv.Key);
                foreach (IntPtr h in scratch) infos.Remove(h);
            }
        }

        /// Windows 11's Quick Settings panel (Win+A, or the network and volume icons on the taskbar). It
        /// floats above every window, this app's too, in a layer that EnumWindows leaves out, so it is
        /// looked up by name. Its window reaches all the way up the screen; the panel you see is the
        /// window's region, less the margin kept clear for its shadow.
        bool TrackQuickSettings(out Occluder o)
        {
            o = new Occluder();
            if (quickSettings == IntPtr.Zero || !Native.IsWindow(quickSettings))
            {
                quickSettings = IntPtr.Zero;
                if (Time < quickSettingsSearch) return false;
                quickSettingsSearch = Time + 2.0;
                quickSettings = Native.FindWindow("ControlCenterWindow", null);
                if (quickSettings == IntPtr.Zero) return false;
            }
            if (!Native.IsWindowVisible(quickSettings) || Native.IsCloaked(quickSettings)) return false;
            RECT w, box;
            if (!Native.GetWindowRect(quickSettings, out w)) return false;
            int shape = Native.GetWindowRgnBox(quickSettings, out box);
            if (shape != Native.SIMPLEREGION && shape != Native.COMPLEXREGION) return false;   // no telling where it is
            Display d = DisplayAt(w.Left + (box.Left + box.Right) / 2, w.Top + box.Bottom - 1);
            if (d == null) return false;
            int side = (int)Math.Round(12 * d.Scale), above = (int)Math.Round(8 * d.Scale);
            RECT r = new RECT(w.Left + box.Left + side, w.Top + box.Top + above,
                              w.Left + box.Right - side, w.Top + box.Bottom - side);
            if (r.Width < 40 || r.Height < 24) return false;
            o.Hwnd = quickSettings;
            o.Rect = r;
            return true;
        }

        bool OnAnyDisplay(RECT r)
        {
            foreach (Display d in Displays) if (d.Bounds.Intersects(r)) return true;
            return false;
        }

        bool CoversADisplay(RECT r)
        {
            foreach (Display d in Displays) if (r.Covers(d.Bounds)) return true;
            return false;
        }

        Display DisplayAt(int x, int y)
        {
            foreach (Display d in Displays) if (d.Bounds.Contains(x, y)) return d;
            return null;
        }

        /// Matches ledges to windows: new windows get a ledge, moved ones carry (or shake off) their
        /// snow, and closed, minimised or maximised ones drop theirs.
        void Reconcile(float dt)
        {
            for (int k = 0; k < Occluders.Count; k++)
            {
                Occluder o = Occluders[k];
                Display d = DisplayAt(o.Rect.Left + o.Rect.Width / 2, o.Rect.Top);
                bool eligible = d != null && o.Rect.Top > d.Bounds.Top + (int)(4 * d.Scale);
                if (o.Taskbar)
                {
                    // A taskbar along the bottom lifts that screen's floor (see below); it has no ledge of its own.
                    if (eligible) { d.Bar = o.Rect; d.BarZ = o.Z; d.BarSeen = Time; }
                    continue;
                }
                eligible = eligible && Settings.PileOnWindows && !o.Zoomed;

                Surface s;
                windowSurfaces.TryGetValue(o.Hwnd, out s);
                if (!eligible)
                {
                    if (s != null) { Release(s, 1f, 0f, 0f); s.Dead = true; windowSurfaces.Remove(o.Hwnd); }
                    continue;
                }
                if (s == null)
                {
                    s = new Surface(o.Hwnd, SurfaceKind.Window, o.Rect.Left, o.Rect.Top, o.Rect.Right, d.Scale, rnd.Next());
                    windowSurfaces[o.Hwnd] = s;
                }
                else if (o.Rect.Width != s.W) Resize(s, o.Rect);
                else if (o.Rect.Left != s.Left || o.Rect.Top != s.Top) Move(s, o.Rect, dt);
                s.Z = o.Z;
                s.SeenFrame = Frame;
            }

            scratch.Clear();
            foreach (var kv in windowSurfaces) if (kv.Value.SeenFrame != Frame) scratch.Add(kv.Key);
            foreach (IntPtr h in scratch)
            {
                Surface s = windowSurfaces[h];
                Release(s, 1f, 0f, 0f);
                s.Dead = true;
                windowSurfaces.Remove(h);
            }

            Surfaces.Clear();
            for (int i = 0; i < floors.Count; i++)
            {
                Surface g = floors[i];
                Display d = Displays[i];
                if (d.BarSeen == Time)
                {
                    // A taskbar stands here: the floor is its top edge. One that is set to hide itself
                    // drops below the screen, leaving a sliver showing, and the floor goes down with it
                    // (snow, shoveler and all) and comes back up when it does.
                    PlaceFloor(g, d.Bar.Left, d.Bar.Right, d.Bar.Top, d.BarZ);
                }
                else if (Time - d.BarSeen > 1.0)
                {
                    // No taskbar on this screen: the floor is the bottom edge itself. (Windows takes the
                    // taskbar away for a moment when its settings change; hence the short wait.)
                    PlaceFloor(g, d.Bounds.Left, d.Bounds.Right, d.Bounds.Bottom - 1, -1);
                }
                if (!Settings.PileOnTaskbar)
                {
                    // no snow wanted here (the floor still follows the taskbar: the pine tree stands on it)
                    if (!g.Idle) g.Clear();
                    g.Idle = true;
                    continue;
                }
                g.Idle = false;
                Surfaces.Add(g);
            }
            foreach (Surface s in windowSurfaces.Values) Surfaces.Add(s);
            Trees.Clear();
            ReconcileTrees();
            ReconcileLights();
            Trees.Sort(TreesBackToFront);
            Surfaces.Sort(BackToFront);
        }

        /// Puts a screen's floor where it belongs now. Its snow comes along.
        static void PlaceFloor(Surface g, int left, int right, int top, int z)
        {
            g.Top = top;
            g.Z = z;
            if (right - left != g.W) g.Layout(left, right, g.H, g.Left);
            else { g.Left = left; g.Right = right; }
        }

        void Move(Surface s, RECT r, float dt)
        {
            float step = Math.Max(dt, 0.004f);
            float dx = r.Left - s.Left, dy = r.Top - s.Top;
            foreach (PineTree t in sprouted) if (t.Host == s) t.BaseX += dx;         // its tree comes along
            float dist = (float)Math.Sqrt(dx * dx + dy * dy);
            foreach (Snowball b in Balls) if (b.S == s) Carry(b, dx, dy, step, dist > 400f * s.Scale);   // and its snowballs
            float speed = dist / step / s.Scale;                  // logical pixels per second
            float f = dist > 400f * s.Scale ? 1f : MathX.Clamp((speed - 160f) / 1600f, 0f, 0.35f);
            if (f > 0f && s.HasSnow) Release(s, f, dx / step * 0.35f, Math.Min(0f, dy / step) * 0.25f);
            foreach (PineTree t in sprouted)
                if (t.Host == s && t.Standing) Jolt(t, f, dx / step, dy / step, dist > 400f * s.Scale);
            s.Left = r.Left;
            s.Right = r.Right;
            s.Top = r.Top;
        }

        void Resize(Surface s, RECT r)
        {
            if (s.HasSnow)
            {
                Release(s, 1f, 0f, 0f, 0, r.Left - s.Left);                // snow past the new edges falls off
                Release(s, 1f, 0f, 0f, r.Right - s.Left, s.W);
            }
            s.Top = r.Top;
            s.Layout(r.Left, r.Right, s.H, s.Left);
        }

        void Release(Surface s, float fraction, float vx, float vy)
        {
            Release(s, fraction, vx, vy, 0, s.W);
        }

        /// Turns a fraction of the snow in columns [c0, c1) into falling clumps.
        void Release(Surface s, float fraction, float vx, float vy, int c0, int c1)
        {
            if (c0 < 0) c0 = 0;
            if (c1 > s.W) c1 = s.W;
            if (c0 >= c1) return;
            float sc = s.Scale;
            float maxVol = (float)Math.PI * (3.2f * sc) * (3.2f * sc);
            float minVol = 0.6f * sc * sc;
            float acc = 0f;
            int segStart = c0;
            int segLen = (int)(4f * sc) + rnd.Next((int)(4f * sc) + 1);
            for (int i = c0; i < c1; i++)
            {
                float take = s.H[i] * fraction;
                if (take > 0f) { s.H[i] -= take; acc += take; }
                if (i - segStart < segLen && i != c1 - 1) continue;
                while (acc > minVol)
                {
                    float v = Math.Min(acc, maxVol * (0.3f + 0.7f * R01()));
                    acc -= v;
                    if (Clumps.Count >= MaxClumps) continue;
                    var c = new Clump();
                    c.Scale = sc;
                    c.Source = s;
                    // split the volume between a main lump and a smaller one stuck to its side
                    float split = 0.62f + 0.2f * R01();
                    c.R = (float)Math.Sqrt(v * split / Math.PI);
                    c.R2 = c.R > 1.6f * sc ? (float)Math.Sqrt(v * (1f - split) / Math.PI) : 0f;
                    double ang = R01() * Math.PI * 2;
                    c.Ox = (float)Math.Cos(ang) * c.R * 0.7f;
                    c.Oy = (float)Math.Sin(ang) * c.R * 0.7f;
                    c.X = s.Left + segStart + R01() * (i - segStart + 1);
                    c.Y = s.Top + s.BaseOff[i] - s.H[i] - R01() * take - c.R;
                    c.VX = vx + (R01() - 0.5f) * 40f * sc;
                    c.VY = vy - R01() * 35f * sc;
                    Clumps.Add(c);
                }
                segStart = i + 1;
                segLen = (int)(4f * sc) + rnd.Next((int)(4f * sc) + 1);
            }
            s.MarkDirty(c0, c1 - 1);
        }

        public void ShakeAll()
        {
            foreach (Surface s in Surfaces) if (s.HasSnow) Release(s, 1f, 0f, -30f * s.Scale);
            foreach (PineTree t in Trees) if (t.Standing) t.Shake(Time, 1f, rnd.Next(2) == 0 ? 1f : -1f);
            BurstBalls();
        }

        void CheckFullscreen()
        {
            foreach (Display d in Displays) d.Fullscreen = false;
            if (!Settings.HideInFullscreen) return;
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || OwnWindows.Contains(fg)) return;
            WinInfo info;
            string cls = infos.TryGetValue(fg, out info) ? info.Class : Native.ClassNameOf(fg);
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return;
            RECT r;
            if (!Native.GetWindowRect(fg, out r)) return;
            bool framedAndMaximized = (Native.GetWindowLong(fg, Native.GWL_STYLE) & Native.WS_CAPTION) == Native.WS_CAPTION
                                      && Native.IsZoomed(fg);
            if (framedAndMaximized) return;          // a normal maximised window (e.g. with an auto-hide taskbar)
            foreach (Display d in Displays) if (r.Covers(d.Bounds)) d.Fullscreen = true;
        }

        float Wind(float y)
        {
            float s = BaseScale;
            float amp = WindAmp[Settings.Wind] * WindBoost[Settings.Density] * s;
            float t = (float)Time - y / (320f * s);              // gusts roll down the screen
            float v = 0.55f * (float)Math.Sin(0.071f * t + windP1)
                    + 0.30f * (float)Math.Sin(0.163f * t + windP2)
                    + 0.15f * (float)Math.Sin(0.37f * t + windP3);
            return amp * (0.3f * windDir + v);
        }

        void UpdateFlakes(float dt)
        {
            bool paused = Settings.Paused;
            float accum = Accumulation[Settings.Density] * PileRate;
            int active = 0, gone = 0;
            for (int i = 0; i < Flakes.Length; i++)
            {
                Flake f = Flakes[i];
                if (f.Resting)
                {
                    if (paused || R01() >= dt * 0.6f) continue;
                    Spawn(ref f, false);
                }
                if (f.ShrinkTime > 0f)
                {
                    // one too many for the lighter snowfall: it dwindles to nothing as it falls
                    f.Shrunk += dt;
                    if (f.Shrunk >= f.ShrinkTime) { Flakes[i] = f; gone++; continue; }
                    f.R = f.FullR * (1f - MathX.SmoothStep(0f, 1f, f.Shrunk / f.ShrinkTime));
                }
                active++;
                Display d = Displays[f.Home];
                f.Phase += f.SwayFreq * dt;
                float vx = Wind(f.Y) * (0.35f + 0.65f * f.Depth) + f.SwayAmp * f.SwayFreq * (float)Math.Cos(f.Phase);
                float vy = f.Speed * (1f + 0.12f * (float)Math.Sin(f.Phase * 0.7f + f.Depth * 9f));
                float nx = f.X + vx * dt, ny = f.Y + vy * dt;
                if (pointer.Touches(nx, ny, f.R))
                {
                    Knock(f, nx, ny, vx, accum, dt);
                    if (Recycle(ref f, paused)) gone++;
                    Flakes[i] = f;
                    continue;
                }
                if (Balls.Count > 0 && Stick(nx, ny, (float)Math.PI * f.R * f.R * accum))
                {
                    if (Recycle(ref f, paused)) gone++;          // it hit a snowball and stuck to it
                    Flakes[i] = f;
                    continue;
                }
                float foot = f.R * 0.6f;
                Surface hit = FindLanding(nx, f.Y + foot, ny + foot, null);
                if (hit != null)
                {
                    hit.Deposit(nx, (float)Math.PI * f.R * f.R * accum, f.R, Time);
                    if (Recycle(ref f, paused)) gone++;
                }
                else
                {
                    f.X = nx;
                    f.Y = ny;
                    // off the bottom of the screen, or caught below the floor (a hidden taskbar has
                    // just popped up over it): either way it is gone
                    Surface floor = d.Floor;
                    if (f.Y - f.R > d.Bounds.Bottom
                        || (!floor.Idle && f.Y - f.R > floor.Top + 2f && nx >= floor.Left && nx < floor.Right))
                    {
                        if (Recycle(ref f, paused)) gone++;
                    }
                    else
                    {
                        float margin = 40f * d.Scale;
                        if (f.X < d.Bounds.Left - margin) f.X += d.Bounds.Width + 2 * margin;
                        else if (f.X > d.Bounds.Right + margin) f.X -= d.Bounds.Width + 2 * margin;
                    }
                }
                Flakes[i] = f;
            }
            activeFlakes = active;
            if (gone > 0) RemoveGone();
        }

        /// A flake that landed or left the screen starts again from the top (or waits there while the
        /// snowfall is paused), unless it was shrinking away: then it is gone. True if it is gone.
        bool Recycle(ref Flake f, bool paused)
        {
            if (f.ShrinkTime > 0f) { f.Shrunk = f.ShrinkTime; return true; }
            if (paused) f.Resting = true; else Spawn(ref f, false);
            return false;
        }

        /// A flake ran into the mouse pointer: it breaks into a bit of snow. On a still pointer the bit stops
        /// and drops off the nearer side, like snow off the end of a ledge; a moving pointer bats it away, as
        /// hard as its outline came at it. The bit holds as much snow as the flake would have left on a ledge.
        void Knock(Flake f, float x, float y, float vx, float accum, float dt)
        {
            if (Clumps.Count >= MaxClumps) return;
            float sc = Displays[f.Home].Scale;
            var c = new Clump();
            c.Scale = sc;
            c.R = f.R * (float)Math.Sqrt(accum / 0.9f);    // landed, a clump leaves 0.9 of its own area
            c.Alpha = f.Alpha;
            c.X = x;
            c.Y = y;
            float dx = x - pointer.MidX;
            float side = Math.Abs(dx) > 0.5f ? Math.Sign(dx) : (R01() < 0.5f ? -1f : 1f);
            c.VX = side * (15f + 30f * R01()) * sc + vx * 0.5f;
            c.VY = -R01() * 20f * sc;
            // the bat: straight out from the outline where it hit, as hard as the outline came at it, and
            // dragged a little way along by the rest of the pointer's move
            float nx = pointer.HitNX, ny = pointer.HitNY;
            float into = pointer.VX * nx + pointer.VY * ny;
            float bat = Math.Max(0f, into) * PointerFling * (0.8f + 0.4f * R01());
            c.PushX = bat * nx + 0.3f * (pointer.VX - into * nx);
            c.PushY = bat * ny + 0.3f * (pointer.VY - into * ny);
            c.Lag = pointer.HitWhen * dt;
            Clumps.Add(c);
        }

        /// Takes out the flakes that have finished shrinking away, keeping the rest in far-to-near order.
        void RemoveGone()
        {
            int n = 0;
            for (int i = 0; i < Flakes.Length; i++)
            {
                if (Flakes[i].ShrinkTime > 0f && Flakes[i].Shrunk >= Flakes[i].ShrinkTime) continue;
                Flakes[n++] = Flakes[i];
            }
            Array.Resize(ref Flakes, n);
        }

        /// The first ledge a falling particle reaches between yPrev and yNew at column x, if any.
        /// A ledge only counts where it can be seen, i.e. not hidden behind a window in front of it.
        Surface FindLanding(float x, float yPrev, float yNew, Surface exclude)
        {
            int xi = (int)Math.Floor(x);
            Surface best = null;
            float bestTop = float.MaxValue;
            for (int k = 0; k < Surfaces.Count; k++)
            {
                Surface s = Surfaces[k];
                if (s == exclude || xi < s.Left || xi >= s.Right) continue;
                int c = xi - s.Left;
                float top = s.Top + s.BaseOff[c] - s.H[c];
                if (yNew < top || yPrev > top + 1.5f || top >= bestTop) continue;
                if (IsCovered(xi, (int)Math.Floor(top) - 1, s.Z)) continue;
                best = s;
                bestTop = top;
            }
            return best;
        }

        public bool IsCovered(int x, int y, int z)
        {
            for (int k = 0; k < Occluders.Count; k++)
            {
                Occluder o = Occluders[k];
                if (o.Z >= z) break;
                if (o.Rect.Contains(x, y)) return true;
            }
            return false;
        }

        /// The parts of rectangle r that are not hidden behind windows in front of z-order z.
        public List<RECT> VisiblePieces(RECT r, int z)
        {
            pieces.Clear();
            pieces.Add(r);
            for (int k = 0; k < Occluders.Count; k++)
            {
                Occluder o = Occluders[k];
                if (o.Z >= z) break;
                if (!o.Rect.Intersects(r)) continue;
                piecesTmp.Clear();
                for (int p = 0; p < pieces.Count; p++) Subtract(pieces[p], o.Rect, piecesTmp);
                List<RECT> t = pieces; pieces = piecesTmp; piecesTmp = t;
                if (pieces.Count == 0) break;
            }
            return pieces;
        }

        static void Subtract(RECT p, RECT o, List<RECT> output)
        {
            if (!p.Intersects(o)) { output.Add(p); return; }
            if (o.Top > p.Top) output.Add(new RECT(p.Left, p.Top, p.Right, o.Top));
            if (o.Bottom < p.Bottom) output.Add(new RECT(p.Left, o.Bottom, p.Right, p.Bottom));
            int t = Math.Max(p.Top, o.Top), b = Math.Min(p.Bottom, o.Bottom);
            if (o.Left > p.Left) output.Add(new RECT(p.Left, t, o.Left, b));
            if (o.Right < p.Right) output.Add(new RECT(o.Right, t, p.Right, b));
        }

        void UpdateClumps(float dt)
        {
            for (int i = Clumps.Count - 1; i >= 0; i--)
            {
                Clump c = Clumps[i];
                float step = dt - c.Lag;            // one that broke off partway through this frame moves for the rest of it
                c.Lag = 0f;
                c.VY = Math.Min(c.VY + 980f * c.Scale * step, 520f * c.Scale);
                c.VX *= 1f - Math.Min(1f, 1.4f * step);
                float nx = c.X + c.VX * step, ny = c.Y + c.VY * step;
                if (c.PushX != 0f || c.PushY != 0f)
                {
                    // batted by the pointer: the air takes that speed away, the faster it goes the harder
                    float push = (float)Math.Sqrt(c.PushX * c.PushX + c.PushY * c.PushY);
                    float reach = PointerFlingReach * c.Scale;
                    float slow = 1f + push * step / reach;
                    float went = reach * (float)Math.Log(slow) / push;     // how far it gets this frame, per unit of push
                    nx += c.PushX * went;
                    ny += c.PushY * went;
                    float keep = (1f - Math.Min(1f, 1.4f * step)) / slow;
                    c.PushX *= keep;
                    c.PushY *= keep;
                    if (push * keep < 2f * c.Scale) { c.PushX = 0f; c.PushY = 0f; }
                }
                bool stuck = Balls.Count > 0 && Stick(nx, ny, (float)Math.PI * (c.R * c.R + c.R2 * c.R2) * 0.9f);
                Surface hit = !stuck && ny > c.Y ? FindLanding(nx, c.Y + c.R * 0.5f, ny + c.R * 0.5f, c.Source) : null;
                bool remove;
                if (stuck) remove = true;                    // it hit a snowball and stuck to it
                else if (hit != null)
                {
                    hit.Deposit(nx, (float)Math.PI * (c.R * c.R + c.R2 * c.R2) * 0.9f, c.R, Time);
                    remove = true;
                }
                else
                {
                    c.X = nx;
                    c.Y = ny;
                    remove = c.Y - c.R > virtualBounds.Bottom || c.X < virtualBounds.Left - 50 || c.X > virtualBounds.Right + 50;
                }
                if (remove)
                {
                    int last = Clumps.Count - 1;
                    Clumps[i] = Clumps[last];
                    Clumps.RemoveAt(last);
                }
            }
        }

        void UpdatePiles(float dt)
        {
            bool forward = (Frame & 1) == 0;
            float smooth = MathX.Clamp(0.2f * dt * 60f, 0f, 0.45f);
            for (int k = 0; k < Surfaces.Count; k++)
            {
                Surface s = Surfaces[k];
                s.Settle(Time, dt);                   // a snowball that fell apart here, settling
                if (s.ActiveUntil > Time)
                {
                    s.Smooth(smooth);
                    s.Relax(forward);
                    if (s.Slumping) { s.Relax(!forward); s.Relax(forward); }
                }
                if (s.Kind == SurfaceKind.Ground) { s.SpillL = 0f; s.SpillR = 0f; continue; }
                float lump = (float)Math.PI * (1.5f * s.Scale) * (1.5f * s.Scale);
                if (s.SpillL > lump) { Spill(s, true, lump); s.SpillL -= lump; }
                if (s.SpillR > lump) { Spill(s, false, lump); s.SpillR -= lump; }
            }
        }

        /// A little snow slides off the end of a ledge.
        void Spill(Surface s, bool left, float volume)
        {
            if (Clumps.Count >= MaxClumps) return;
            var c = new Clump();
            c.Scale = s.Scale;
            c.R = (float)Math.Sqrt(volume / Math.PI);
            c.Source = s;
            int col = left ? 0 : s.W - 1;
            c.X = left ? s.Left - c.R * 0.3f : s.Right + c.R * 0.3f;
            c.Y = s.Top + s.BaseOff[col] - c.R;
            c.VX = (left ? -1f : 1f) * (8f + 20f * R01()) * s.Scale;
            c.VY = 0f;
            Clumps.Add(c);
        }

        void UpdateSparkles(float dt)
        {
            for (int i = Sparkles.Count - 1; i >= 0; i--)
            {
                Sparkle sp = Sparkles[i];
                sp.T += dt;
                if (sp.T >= sp.Dur || sp.S.Dead || sp.Col >= sp.S.W || sp.S.H[sp.Col] < 1f)
                {
                    int last = Sparkles.Count - 1;
                    Sparkles[i] = Sparkles[last];
                    Sparkles.RemoveAt(last);
                    continue;
                }
                Sparkles[i] = sp;
            }
            if (Sparkles.Count > 60) return;
            for (int k = 0; k < Surfaces.Count; k++)
            {
                Surface s = Surfaces[k];
                if (s.MaxH < 3f * s.Scale) continue;
                float rate = 1.1f * s.W / (900f * s.Scale);       // twinkles per second
                if (R01() >= rate * dt) continue;
                for (int tries = 0; tries < 4; tries++)
                {
                    int col = rnd.Next(s.W);
                    if (s.H[col] < 2.5f * s.Scale) continue;
                    Sparkle sp;
                    sp.S = s;
                    sp.Col = col;
                    sp.T = 0f;
                    sp.Dur = 0.45f + 0.65f * R01();
                    sp.Size = 0.55f + 0.45f * R01();
                    Sparkles.Add(sp);
                    break;
                }
            }
        }

        // ------------------------------------------------------------------ the pine trees

        /// The pine trees, on screens' floors and on windows: now and then a snowy one sprouts a tree; a tree
        /// whose ledge has gone (or no longer stands under it) falls and shrinks away; the rest stand where
        /// their ledges are.
        void ReconcileTrees()
        {
            if (Settings.Tree) SproutTrees();
            for (int i = sprouted.Count - 1; i >= 0; i--)
            {
                PineTree t = sprouted[i];
                if (t.Gone) { sprouted.RemoveAt(i); continue; }
                if (t.Held || t.Dropping)
                {
                    if (!Settings.Tree) { if (t == held) held = null; t.Fall(Time, 0f, t.DropSpeed); }
                }
                else if (!t.Falling)
                {
                    Surface h = t.Host;
                    if (!Wanted(h) || h.Dead || t.BaseX < h.Left || t.BaseX >= h.Right)
                        DropTree(t);
                    else
                    {
                        t.Place();
                        if (t.Standing) foreach (Surface s in t.Tiers) Surfaces.Add(s);
                    }
                }
                Trees.Add(t);
            }
        }

        /// Whether pine trees go on ledge h: on any screen's floor when there are pine trees at all, and on a
        /// window when they grow on windows too.
        bool Wanted(Surface h)
        {
            return Settings.Tree && (h.Kind == SurfaceKind.Ground || Settings.WindowTrees);
        }

        /// Every TreeEvery seconds each screen's floor (and each window, if trees grow there too) gets its
        /// chance to sprout a tree.
        void SproutTrees()
        {
            for (int i = 0; i < floors.Count; i++) Sprout(floors[i], Displays[i]);
            if (Settings.WindowTrees)
                foreach (Surface s in windowSurfaces.Values) Sprout(s, DisplayAt(s.Left + s.W / 2, s.Top));
        }

        /// Ledge s (on screen d) sprouts a tree when its time comes and the chance falls its way: if it has none
        /// yet, has some snow on it, and has room for one (the whole tree on it, clear of its Christmas lights,
        /// the screen above it, and no window in front of where it would stand). It comes up at a random spot
        /// along it.
        void Sprout(Surface s, Display d)
        {
            if (s.TreeRoll < 0) { s.TreeRoll = Time + TreeEvery; return; }
            if (Time < s.TreeRoll) return;
            s.TreeRoll = Time + TreeEvery;
            if (d == null || R01() >= TreeChance || HasTree(s) || s.TotalSnow() < TreeSnow * s.Scale * s.W) return;
            var t = new PineTree(d, rnd, s, 0f, Time);
            float margin = t.W * 0.5f + 12f * s.Scale, from = s.Left + margin, to = s.Right - margin;
            ClearOfLights(s, t.W * 0.5f, ref from, ref to);
            if (to <= from || s.Top - t.H < d.Bounds.Top) return;
            for (int tries = 0; tries < 6; tries++)
            {
                float x = from + R01() * (to - from);
                if (IsCovered((int)x, s.Top - 2, s.Z) || IsCovered((int)x, s.Top - t.H / 2, s.Z)) continue;
                if (InLights(s, x - t.W * 0.5f, x + t.W * 0.5f)) continue;
                t.BaseX = x;
                t.Place();
                sprouted.Add(t);
                return;
            }
        }

        bool HasTree(Surface s)
        {
            foreach (PineTree t in sprouted) if (t.Host == s && !t.Falling && !t.Held && !t.Dropping) return true;
            return false;
        }

        /// A tree loses its footing: its snow drops off, and it falls, shrinking away.
        void DropTree(PineTree t) { DropTree(t, 0f, 0f); }

        /// ...flung this way (pixels a second) when its window knocked it off.
        void DropTree(PineTree t, float vx, float vy)
        {
            foreach (Surface s in t.Tiers) if (s.HasSnow) Release(s, 1f, vx * 0.5f, Math.Min(0f, vy) * 0.5f);
            t.Fall(Time, vx, vy);
        }

        /// Its window moved at (vx, vy) pixels a second (or jumped somewhere else): the tree sheds its snow
        /// as fast as the window does (share f), and sways, lagging behind. Shaken hard, quickly back and
        /// forth (it turns round twice), the window throws it off; it goes when the window jumps, too.
        void Jolt(PineTree t, float f, float vx, float vy, bool jump)
        {
            if (jump) { DropTree(t); return; }
            if (f > 0f)
                foreach (Surface s in t.Tiers) if (s.HasSnow) Release(s, f, vx * 0.35f, Math.Min(0f, vy) * 0.25f);
            float speed = (float)Math.Sqrt(vx * vx + vy * vy) / t.Scale;
            if (speed > 160f && Time - t.LastShake > 0.25)
                t.Shake(Time, MathX.Clamp(speed / 1500f, 0.2f, 1f), vx > 0f ? -1f : 1f);
            if (speed < TreeKnockSpeed) return;
            bool turned = Time - t.LastJolt < 0.35 && vx * t.JoltVX + vy * t.JoltVY < 0f;
            t.Turns = (Time - t.LastJolt < 0.6 ? t.Turns : 0) + (turned ? 1 : 0);
            t.JoltVX = vx;
            t.JoltVY = vy;
            t.LastJolt = Time;
            if (t.Turns >= 2) DropTree(t, vx * 0.6f, Math.Min(0f, vy) * 0.6f - 150f * t.Scale);   // off it flies, with a hop
        }

        bool TreesBusy()
        {
            foreach (PineTree t in Trees) if (t.Busy) return true;
            return false;
        }

        /// Grows and drops the trees, carries the one the pointer holds, sets down the ones let go of, and shakes
        /// any that a quick swipe of the pointer runs into: it sways, and its snow comes off.
        void UpdateTrees(float dt)
        {
            foreach (PineTree t in Trees) t.Animate(Time, dt);
            if (held != null) Carry(dt);
            for (int i = 0; i < Trees.Count; i++) if (Trees[i].Dropping) SetDown(i);
            if (pointer.Active)
            {
                float speed = (float)Math.Sqrt(pointer.VX * pointer.VX + pointer.VY * pointer.VY);
                float ax = pointer.LastMidX, ay = pointer.LastMidY, bx = pointer.MidX, by = pointer.MidY;
                float len = (float)Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
                foreach (PineTree t in Trees)
                {
                    if (!t.Standing || Time - t.LastShake <= 0.3 || speed / t.Scale <= TreeShakeSpeed || !t.Near(ax, ay, bx, by)) continue;
                    // follow the middle of the pointer's outline along its move, up to where it meets the tree
                    int n = Math.Min(64, 1 + (int)(len / (3f * t.Scale)));
                    for (int k = 0; k <= n; k++)
                    {
                        float x = ax + (bx - ax) * k / n, y = ay + (by - ay) * k / n;
                        if (!t.Covers(x, y) || IsCovered((int)x, (int)y, t.Z)) continue;
                        ShakeTree(t, speed / t.Scale, y);
                        break;
                    }
                }
            }
            foreach (PineTree t in Trees) t.UpdateSway(Time);
        }

        /// The pine tree the mouse pointer could pick up at screen point (x, y): the front-most one standing there
        /// (not growing in, falling or carried), where no window in front of it hides it.
        PineTree TreeAt(int x, int y)
        {
            if (!Settings.Tree) return null;
            for (int i = Trees.Count - 1; i >= 0; i--)
            {
                PineTree t = Trees[i];
                if (t.Standing && t.Covers(x, y) && !IsCovered(x, y, t.Z)) return t;
            }
            return null;
        }

        /// Whether the mouse pointer at screen point (x, y) is over a pine tree it can pick up.
        public bool CanPickUp(int x, int y) { return held == null && TreeAt(x, y) != null; }

        /// The left mouse button went down at screen point (x, y): picks up the pine tree there, if there's one.
        /// Lifted off its ledge, it shakes its snow off.
        public bool PickUp(int x, int y)
        {
            if (held != null) return false;
            PineTree t = TreeAt(x, y);
            if (t == null) return false;
            foreach (Surface s in t.Tiers) if (s.HasSnow) Release(s, 1f, 0f, 0f);
            t.PickUp();
            held = t;
            grabDX = x - t.Left;
            grabDY = y - t.Top;
            carriedX = x;
            carriedY = y;
            carryVX = carryVY = 0f;
            OverTree = false;
            return true;
        }

        /// The left mouse button came up (or the snow layer lost the mouse): lets go of the carried tree. Moving
        /// fast, it's thrown: it flies off and shrinks away. Otherwise it drops onto the ledge under it, unless
        /// that's too far down (or there's none): then it shrinks away as it falls.
        public void LetGo()
        {
            PineTree t = held;
            if (t == null) return;
            held = null;
            float sc = t.Scale, speed = (float)Math.Sqrt(carryVX * carryVX + carryVY * carryVY);
            if (speed > TreeThrowSpeed * sc)
            {
                t.Fall(Time, carryVX * 0.6f, carryVY * 0.6f);
                return;
            }
            float top;
            Surface ledge = LedgeUnder(t, t.FootX, t.FootY, out top);
            if (ledge == null || top - t.FootY > TreeDropLimit * sc) t.Fall(Time, carryVX * 0.3f, Math.Max(0f, carryVY) * 0.3f);
            else t.Drop(ledge, Math.Max(0f, carryVY) * 0.5f);
        }

        /// The ledge a tree let go of with its foot at screen point (x, y) comes down on: the nearest one under its
        /// foot (or one its foot is only a little way into: it's set down on that; on the screen the pointer is
        /// on, its floor however far down into the taskbar its foot is) where trees may stand and no window in
        /// front hides it (it falls on past one behind a window); null if there's none. top: its top.
        Surface LedgeUnder(PineTree t, float x, float y, out float top)
        {
            Surface best = null;
            top = float.MaxValue;
            float into = 0.3f * t.H;
            int xi = (int)Math.Floor(x);
            for (int i = 0; i < floors.Count; i++)
                Consider(floors[i], xi, Displays[i].Bounds.Contains(CursorX, CursorY) ? float.MinValue : y - into, ref best, ref top);
            if (Settings.WindowTrees) foreach (Surface s in windowSurfaces.Values) Consider(s, xi, y - into, ref best, ref top);
            return best;
        }

        void Consider(Surface s, int x, float from, ref Surface best, ref float top)
        {
            if (s.Dead || x < s.Left || x >= s.Right || s.Top < from || s.Top >= top || IsCovered(x, s.Top - 2, s.Z)) return;
            best = s;
            top = s.Top;
        }

        /// The carried tree follows the mouse pointer, leaning back the faster it goes.
        void Carry(float dt)
        {
            PineTree t = held;
            if (t.Falling) { held = null; return; }
            float step = Math.Max(dt, 0.004f);
            carryVX = MathX.Lerp(carryVX, (CursorX - carriedX) / step, 0.5f);
            carryVY = MathX.Lerp(carryVY, (CursorY - carriedY) / step, 0.5f);
            carriedX = CursorX;
            carriedY = CursorY;
            t.Carry(CursorX - grabDX, CursorY - grabDY, carryVX);
        }

        /// A tree let go of (Trees[i]) stands on its ledge once its foot gets down to it, with a little wobble.
        /// If the ledge has gone, or isn't under it any more, it shrinks away as it falls instead. Put down on a
        /// screen at another scaling, it takes that screen's size.
        void SetDown(int i)
        {
            PineTree t = Trees[i];
            Surface s = t.Target;
            float x = t.FootX;
            if (s == null || s.Dead || !Wanted(s) || x < s.Left || x >= s.Right) { t.Fall(Time, 0f, t.DropSpeed); return; }
            if (t.FootY < s.Top) return;
            float hit = t.DropSpeed / t.Scale;
            Display d = DisplayAt((int)x, s.Top - 1);
            if (s.Scale != t.Scale && d != null)
            {
                var n = new PineTree(d, rnd, s, x, Time);
                n.SkipGrowing();
                int k = sprouted.IndexOf(t);
                if (k >= 0) sprouted[k] = n;
                foreach (Surface b in t.Tiers) b.Dead = true;
                Trees[i] = n;
                t = n;
            }
            else t.Land(s, x, d);
            t.Shake(Time, MathX.Clamp(0.2f + hit / 2500f, 0.2f, 0.7f), R01() < 0.5f ? -1f : 1f);
        }

        /// Notes whether the mouse pointer is over a pine tree it can pick up (the snow layer takes the mouse
        /// there), or near one (the pointer is then looked at often, so it's noticed in time).
        void LookForTrees()
        {
            OverTree = held == null && TreeAt(CursorX, CursorY) != null;
            NearTree = false;
            if (held != null || !Settings.Tree) return;
            foreach (PineTree t in Trees)
            {
                if (!t.Standing) continue;
                float reach = 40f * t.Scale;
                if (CursorX >= t.Left - reach && CursorX < t.Left + t.W + reach && CursorY >= t.Top - reach && CursorY < t.Top + t.H + reach)
                {
                    NearTree = true;
                    return;
                }
            }
        }

        /// The pointer ran into tree t at this speed, this high up on the screen (y): the branches where it hit
        /// lose the most snow, the ones further off less.
        void ShakeTree(PineTree t, float speed, float y)
        {
            float strength = MathX.Clamp(0.35f + (speed - TreeShakeSpeed) / 2000f, 0.35f, 1f);
            t.Shake(Time, strength, pointer.VX >= 0f ? 1f : -1f);
            for (int i = 0; i < t.Tiers.Length; i++)
            {
                Surface s = t.Tiers[i];
                if (!s.HasSnow) continue;
                float share = strength * t.ShakeShare(i, y);
                int first = Clumps.Count;
                Release(s, share, 0f, 0f);
                for (int k = first; k < Clumps.Count; k++)
                {
                    float fling = 0.25f * R01();              // some of it is swept along by the pointer
                    Clumps[k].PushX = pointer.VX * fling;
                    Clumps[k].PushY = pointer.VY * fling;
                }
            }
        }

        // ------------------------------------------------------------------ the snow shoveler

        void UpdateShovelers(float dt)
        {
            for (int i = Shovelers.Count - 1; i >= 0; i--)
            {
                Shoveler sh = Shovelers[i];
                sh.Update(dt, this);
                if (!sh.Done) continue;
                if (!sh.S.Dead) sh.S.Barrier = -1;
                Shovelers.RemoveAt(i);
            }

            for (int i = Tossed.Count - 1; i >= 0; i--)
            {
                Tossed p = Tossed[i];
                p.Age += dt;
                p.VY += 300f * p.Scale * dt;     // light gravity: it sails off into the distance
                p.VX *= 1f - Math.Min(1f, 0.8f * dt);
                p.X += p.VX * dt;
                p.Y += p.VY * dt;
                if (p.Age < p.Life) continue;
                int last = Tossed.Count - 1;
                Tossed[i] = Tossed[last];
                Tossed.RemoveAt(last);
            }

            if (Time < nextShovelCheck) return;
            nextShovelCheck = Time + 0.5;
            // When the snow on a screen's floor (its taskbar, or its bottom edge) is nearly as deep as it gets,
            // the shoveler comes out a little later to clear it, and the snow can pile up again.
            foreach (Surface s in Surfaces)
            {
                if (s.Kind != SurfaceKind.Ground) continue;
                if (!Settings.Shoveler || Settings.Paused || HasShoveler(s) || s.FillRatio() < 0.8f)
                {
                    s.FullSince = -1;
                    continue;
                }
                if (s.FullSince < 0)
                {
                    s.FullSince = Time;
                    s.ShovelDelay = 6.0 + rnd.NextDouble() * 14.0;
                }
                else if (Time - s.FullSince >= s.ShovelDelay)
                {
                    s.FullSince = -1;
                    StartShoveler(s);
                }
            }
        }

        bool HasShoveler(Surface s)
        {
            foreach (Shoveler sh in Shovelers) if (sh.S == s) return true;
            return false;
        }

        void StartShoveler(Surface s)
        {
            Shovelers.Add(new Shoveler(s, rnd.Next(2) == 0 ? 1 : -1, rnd));
        }

        /// Sends the shoveler out right away, to the floor with the most snow.
        public bool CallShoveler()
        {
            Surface best = null;
            float bestSnow = -1f;
            foreach (Surface s in Surfaces)
            {
                if (s.Kind != SurfaceKind.Ground || HasShoveler(s)) continue;
                float snow = s.TotalSnow();
                if (snow > bestSnow) { bestSnow = snow; best = s; }
            }
            if (best == null) return false;
            StartShoveler(best);
            return true;
        }
    }
}
