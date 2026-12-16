using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Mundaiis
{
    internal static class Program
    {
        internal const string ExitEventName = @"Local\Mundaiis.Exit";
        internal const string WakeEventName = @"Local\Mundaiis.Wake";
        internal const string ShovelEventName = @"Local\Mundaiis.Shovel";

        [STAThread]
        static int Main(string[] args)
        {
            string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            if (cmd == "--write-icon" && args.Length > 1)
            {
                IconArt.WriteIco(args[1]);
                return 0;
            }
            bool stop = cmd == "--exit" || cmd == "--stop" || cmd == "/exit" || cmd == "/stop";
            bool shovel = cmd == "--shovel" || cmd == "/shovel";
            bool first;
            using (var mutex = new Mutex(true, @"Local\Mundaiis.Instance", out first))
            {
                if (!first)
                {
                    // talk to the copy that is already running
                    Signal(stop ? ExitEventName : (shovel ? ShovelEventName : WakeEventName));
                    return 0;
                }
                if (stop) return 0;
                Native.EnableDpiAwareness();
                // anything that goes wrong is noted in the error log, and the snow carries on (no error boxes)
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) => ErrorLog.Write(e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => ErrorLog.Write(e.ExceptionObject as Exception);
                Settings.KeepStartupWorking();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var app = new SnowApp()) app.Run();
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        static void Signal(string name)
        {
            try { using (EventWaitHandle e = EventWaitHandle.OpenExisting(name)) e.Set(); }
            catch (Exception) { }
        }
    }

    /// Notes what went wrong in %APPDATA%\Mundaiis\error.log, so a problem someone runs into can be looked into.
    /// It stays small: past 256 KB it starts over, and a mistake that keeps happening is noted only now and then.
    internal static class ErrorLog
    {
        static int count;

        public static void Write(Exception e)
        {
            if (e == null) return;
            int n = Interlocked.Increment(ref count);
            if (n > 20 && n % 100 != 0) return;
            try
            {
                Directory.CreateDirectory(Settings.Folder);
                string path = Path.Combine(Settings.Folder, "error.log");
                if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024) File.Delete(path);
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  Mundaiis " + Application.ProductVersion
                    + ", " + Environment.OSVersion + " (" + n + " so far this run)\r\n" + e + "\r\n\r\n");
            }
            catch (Exception) { }
        }
    }

    internal sealed class SnowApp : IDisposable
    {
        readonly Settings settings = Settings.Load();
        readonly World world;
        readonly ID2D1Factory factory = D2D.CreateFactory();
        readonly List<Overlay> overlays = new List<Overlay>();
        readonly Dictionary<float, SpriteAtlas> atlases = new Dictionary<float, SpriteAtlas>();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly EventWaitHandle exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ExitEventName);
        readonly EventWaitHandle wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.WakeEventName);
        readonly EventWaitHandle shovelEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShovelEventName);
        NotifyIcon tray;
        ContextMenuStrip menu;
        ToolStripMenuItem pauseItem, windowsItem, taskbarItem, treeItem, windowTreesItem, lightsItem, snowballsItem, shovelerItem, fullscreenItem, captureItem, startupItem;
        ToolStripMenuItem[] densityItems, windItems;
        volatile bool rebuild = true;
        volatile bool locked;
        bool exiting;
        bool fresh;                          // start everything afresh at the next rebuild (after something went wrong)
        int troubles;                        // how many frames went wrong lately...
        double lastTrouble = -100;           // ...and when the last one did
        double lastTick, nextDue, nextTopmost, refreshHz = 60, frameInterval = 1 / 60.0;
        int vsyncDiv = 1;
        long lastSignature = long.MinValue;

        public SnowApp()
        {
            world = new World(settings);
            Overlay.DisplayChanged = () => rebuild = true;
            Overlay.CanGrab = (x, y) => world.CanPickUp(x, y);      // pine trees can be picked up and carried
            Overlay.Grab = (x, y) => world.PickUp(x, y);
            Overlay.LetGo = () => world.LetGo();
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            BuildTray();
        }

        public void Run()
        {
            Native.timeBeginPeriod(1);
            Application.Idle += OnIdle;
            Application.Run();
            Application.Idle -= OnIdle;
            Native.timeEndPeriod(1);
        }

        // Runs the animation whenever the message queue is empty, sleeping between frames.
        void OnIdle(object sender, EventArgs e)
        {
            NativeMessage msg;
            while (!exiting && !Native.PeekMessage(out msg, IntPtr.Zero, 0, 0, Native.PM_NOREMOVE))
            {
                double now = clock.Elapsed.TotalSeconds;
                if (now < nextDue)
                {
                    int ms = (int)((nextDue - now) * 1000.0);
                    if (ms > 0) Native.MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, (uint)ms, Native.QS_ALLINPUT, Native.MWMO_INPUTAVAILABLE);
                    continue;
                }
                Tick(now);
            }
        }

        void Tick(double now)
        {
            try { Advance(now); }
            catch (Exception e) { Trouble(e, now); }
        }

        /// Something went wrong in a frame: it's noted in the error log. The first time, everything starts
        /// afresh (new snow windows, the snow and all on them cleared); while it keeps going wrong, frames come
        /// further and further apart, so it can't keep the computer busy.
        void Trouble(Exception e, double now)
        {
            ErrorLog.Write(e);
            troubles = now - lastTrouble < 60.0 ? troubles + 1 : 1;
            lastTrouble = now;
            if (troubles == 1) { fresh = true; rebuild = true; }
            nextDue = now + Math.Min(5.0, 0.2 * troubles);
        }

        /// One frame: the world moves on a step, and the snow windows are drawn (when anything changed).
        void Advance(double now)
        {
            float dt = (float)Math.Max(0.001, Math.Min(0.1, now - lastTick));
            lastTick = now;
            if (exitEvent.WaitOne(0)) { Exit(); return; }
            if (wakeEvent.WaitOne(0)) Wake();
            if (locked) { nextDue = now + 0.25; return; }      // nobody can see it: rest
            if (rebuild) Rebuild();
            if (shovelEvent.WaitOne(0)) world.CallShoveler();

            world.Step(dt);
            // the snow takes the mouse only where the pointer is over a pine tree it can pick up
            foreach (Overlay o in overlays)
                o.TakeMouse(world.OverTree && o.Visible && o.Mon.Bounds.Contains(world.CursorX, world.CursorY));

            bool changed = world.Animating || world.Signature != lastSignature;
            lastSignature = world.Signature;
            bool drew = false;
            foreach (Overlay o in overlays)
            {
                o.SetVisible(!o.Mon.Fullscreen);
                if (!o.Visible || !(changed || o.NeedsFrame)) continue;
                o.Render(world, now);
                drew = true;
            }
            if (now >= nextTopmost)
            {
                foreach (Overlay o in overlays) if (o.Visible) o.KeepOnTop();
                nextTopmost = now + 2.0;
            }

            // Pace to the display: draw on every vsyncDiv-th refresh (60 fps on a 120/240 Hz screen).
            if (drew)
            {
                double before = clock.Elapsed.TotalSeconds;
                Native.DwmFlush();
                double after = clock.Elapsed.TotalSeconds;
                if (after - before > 0.0007)
                    nextDue = after + (vsyncDiv - 1) / refreshHz + (vsyncDiv > 1 ? 0.3 / refreshHz : 0.0);
                else
                    nextDue = now + frameInterval;
            }
            else
            {
                nextDue = now + (world.Animating || world.NearTree ? frameInterval : 0.05);   // nothing moving: check 20x a second (more often near a tree, to see the pointer reach it)
            }
        }

        void Rebuild()
        {
            rebuild = false;
            List<Display> displays = EnumerateDisplays();
            // Windows also announces changes that leave the screens as they were, such as the taskbar
            // being set to hide itself (which only changes the work area). Nothing to rebuild then:
            // the snow, the piles and the shoveler all carry on.
            if (!fresh && overlays.Count == displays.Count && world.SameDisplays(displays)) return;
            fresh = false;
            foreach (Overlay o in overlays) o.Dispose();
            overlays.Clear();
            world.OwnWindows.Clear();
            world.SetDisplays(displays);
            refreshHz = 60;
            foreach (Display d in displays) { if (d.RefreshHz > 1) { refreshHz = d.RefreshHz; break; } }
            vsyncDiv = Math.Max(1, (int)Math.Floor(refreshHz / 60.0 + 0.25));
            frameInterval = vsyncDiv / refreshHz;
            foreach (Display d in displays)
            {
                try
                {
                    var o = new Overlay(d, factory, AtlasFor(d.Scale), settings.HideFromCapture);
                    overlays.Add(o);
                    world.OwnWindows.Add(o.Hwnd);
                }
                catch (Exception) { }
            }
        }

        SpriteAtlas AtlasFor(float scale)
        {
            SpriteAtlas a;
            if (!atlases.TryGetValue(scale, out a)) { a = new SpriteAtlas(scale); atlases[scale] = a; }
            return a;
        }

        static List<Display> EnumerateDisplays()
        {
            var list = new List<Display>();
            MonitorEnumProc callback = (IntPtr h, IntPtr dc, ref RECT r, IntPtr data) =>
            {
                var mi = new MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
                if (!Native.GetMonitorInfo(h, ref mi)) return true;
                var d = new Display();
                d.Bounds = mi.rcMonitor;
                d.Work = mi.rcWork;
                try
                {
                    uint dx, dy;
                    if (Native.GetDpiForMonitor(h, 0, out dx, out dy) == 0 && dx > 0) d.Scale = dx / 96f;
                }
                catch (Exception) { }
                var dm = new DEVMODE();
                dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                if (Native.EnumDisplaySettings(mi.szDevice, Native.ENUM_CURRENT_SETTINGS, ref dm)) d.RefreshHz = dm.dmDisplayFrequency;
                if ((mi.dwFlags & 1) != 0) list.Insert(0, d); else list.Add(d);     // primary first
                return true;
            };
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            return list;
        }

        // ------------------------------------------------------------------ tray icon

        void BuildTray()
        {
            menu = new ContextMenuStrip();
            pauseItem = new ToolStripMenuItem("", null, (s, e) => TogglePause());
            menu.Items.Add(pauseItem);
            menu.Items.Add(new ToolStripSeparator());

            var density = new ToolStripMenuItem("Snowfall");
            string[] densityNames = { "Light", "Moderate", "Heavy", "Blizzard" };
            densityItems = new ToolStripMenuItem[densityNames.Length];
            for (int i = 0; i < densityNames.Length; i++)
            {
                int v = i;
                densityItems[i] = new ToolStripMenuItem(densityNames[i], null, (s, e) => SetDensity(v));
                density.DropDownItems.Add(densityItems[i]);
            }
            menu.Items.Add(density);

            var wind = new ToolStripMenuItem("Wind");
            string[] windNames = { "Calm", "Breezy", "Gusty" };
            windItems = new ToolStripMenuItem[windNames.Length];
            for (int i = 0; i < windNames.Length; i++)
            {
                int v = i;
                windItems[i] = new ToolStripMenuItem(windNames[i], null, (s, e) => { settings.Wind = v; Changed(); });
                wind.DropDownItems.Add(windItems[i]);
            }
            menu.Items.Add(wind);
            menu.Items.Add(new ToolStripSeparator());

            windowsItem = new ToolStripMenuItem("Snow piles up on windows", null,
                (s, e) => { settings.PileOnWindows = !settings.PileOnWindows; Changed(); });
            taskbarItem = new ToolStripMenuItem("Snow piles up on the taskbar", null,
                (s, e) => { settings.PileOnTaskbar = !settings.PileOnTaskbar; Changed(); });
            var tree = new ToolStripMenuItem("Pine trees");
            treeItem = new ToolStripMenuItem("Show pine trees", null, (s, e) => { settings.Tree = !settings.Tree; Changed(); });
            tree.DropDownItems.Add(treeItem);
            tree.DropDownItems.Add(new ToolStripSeparator());
            windowTreesItem = new ToolStripMenuItem("On snowy windows too", null,
                (s, e) => { settings.WindowTrees = !settings.WindowTrees; Changed(); });
            tree.DropDownItems.Add(windowTreesItem);
            lightsItem = new ToolStripMenuItem("Christmas lights on windows", null,
                (s, e) => { settings.Lights = !settings.Lights; Changed(); });
            snowballsItem = new ToolStripMenuItem("Roll snowballs with the mouse pointer", null,
                (s, e) => { settings.Snowballs = !settings.Snowballs; Changed(); });
            fullscreenItem = new ToolStripMenuItem("Hide during full-screen apps", null,
                (s, e) => { settings.HideInFullscreen = !settings.HideInFullscreen; Changed(); });
            captureItem = new ToolStripMenuItem("Hide from screenshots && screen sharing", null, (s, e) =>
            {
                settings.HideFromCapture = !settings.HideFromCapture;
                foreach (Overlay o in overlays) o.SetCaptureExcluded(settings.HideFromCapture);
                Changed();
            });
            shovelerItem = new ToolStripMenuItem("Snow shoveler clears the taskbar", null,
                (s, e) => { settings.Shoveler = !settings.Shoveler; Changed(); });
            menu.Items.Add(windowsItem);
            menu.Items.Add(taskbarItem);
            menu.Items.Add(tree);
            menu.Items.Add(lightsItem);
            menu.Items.Add(snowballsItem);
            menu.Items.Add(shovelerItem);
            menu.Items.Add(new ToolStripMenuItem("Call the snow shoveler now", null, (s, e) => world.CallShoveler()));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(fullscreenItem);
            menu.Items.Add(captureItem);
            menu.Items.Add(new ToolStripMenuItem("Shake all the snow off", null, (s, e) => world.ShakeAll()));
            menu.Items.Add(new ToolStripSeparator());
            startupItem = new ToolStripMenuItem("Start with Windows", null, (s, e) =>
            {
                Settings.StartWithWindows = !Settings.StartWithWindows;
                RefreshMenu();
            });
            menu.Items.Add(startupItem);
            menu.Items.Add(new ToolStripMenuItem("Exit", null, (s, e) => Exit()));
            menu.Opening += (s, e) => RefreshMenu();

            tray = new NotifyIcon();
            tray.Icon = IconArt.MakeIcon(Math.Max(16, Native.GetSystemMetrics(Native.SM_CXSMICON)));
            tray.ContextMenuStrip = menu;
            tray.MouseDoubleClick += (s, e) => { if (e.Button == MouseButtons.Left) TogglePause(); };
            tray.Visible = true;
            RefreshMenu();

            if (!settings.Welcomed)
            {
                settings.Welcomed = true;
                settings.Save();
                tray.ShowBalloonTip(8000, "It's snowing! \u2744",
                    "Snow piles up on your windows and taskbar. Drag a window quickly to shake it off. " +
                    "Right-click the snowflake in the tray for options.", ToolTipIcon.None);
            }
        }

        void RefreshMenu()
        {
            pauseItem.Text = settings.Paused ? "\u2744  Let it snow" : "Pause snowfall";
            for (int i = 0; i < densityItems.Length; i++) densityItems[i].Checked = settings.Density == i;
            for (int i = 0; i < windItems.Length; i++) windItems[i].Checked = settings.Wind == i;
            windowsItem.Checked = settings.PileOnWindows;
            taskbarItem.Checked = settings.PileOnTaskbar;
            treeItem.Checked = settings.Tree;
            windowTreesItem.Checked = settings.WindowTrees;
            windowTreesItem.Enabled = settings.Tree;
            lightsItem.Checked = settings.Lights;
            lightsItem.Enabled = settings.PileOnWindows;          // (they hang on the snow on windows)
            snowballsItem.Checked = settings.Snowballs;
            shovelerItem.Checked = settings.Shoveler;
            fullscreenItem.Checked = settings.HideInFullscreen;
            captureItem.Checked = settings.HideFromCapture;
            startupItem.Checked = Settings.StartWithWindows;
            tray.Text = settings.Paused ? "Mundaiis (paused)" : "Mundaiis";
        }

        void Changed()
        {
            settings.Save();
            RefreshMenu();
        }

        void TogglePause()
        {
            settings.Paused = !settings.Paused;
            Changed();
        }

        void SetDensity(int v)
        {
            settings.Density = v;
            world.ApplyDensity();
            Changed();
        }

        void Wake()
        {
            if (settings.Paused) TogglePause();
            tray.ShowBalloonTip(4000, "Mundaiis", "It's already running. The snowflake is in your system tray.", ToolTipIcon.None);
        }

        void OnDisplaySettingsChanged(object sender, EventArgs e) { rebuild = true; }

        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            switch (e.Reason)
            {
                case SessionSwitchReason.SessionLock:
                case SessionSwitchReason.ConsoleDisconnect:
                case SessionSwitchReason.RemoteDisconnect:
                    locked = true;
                    break;
                case SessionSwitchReason.SessionUnlock:
                case SessionSwitchReason.ConsoleConnect:
                case SessionSwitchReason.RemoteConnect:
                    locked = false;
                    foreach (Overlay o in overlays) o.NeedsFrame = true;
                    break;
            }
        }

        void Exit()
        {
            if (exiting) return;
            exiting = true;
            tray.Visible = false;
            Application.ExitThread();
        }

        public void Dispose()
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            foreach (Overlay o in overlays) o.Dispose();
            overlays.Clear();
            D2D.Release(factory);
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (menu != null) menu.Dispose();
            exitEvent.Close();
            wakeEvent.Close();
            shovelEvent.Close();
        }
    }
}
