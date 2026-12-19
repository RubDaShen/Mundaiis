using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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
        internal const string WallpaperEventName = @"Local\Mundaiis.Wallpaper";
        internal const string DayEventName = @"Local\Mundaiis.Day";
        internal const string SceneEventName = @"Local\Mundaiis.Scene";
        const string PreviewsEventName = @"Local\Mundaiis.Previews";       // set: every window that shows a land's file closes

        [STAThread]
        static int Main(string[] args)
        {
            string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            if (cmd == "--write-icon" && args.Length > 1)
            {
                IconArt.WriteIco(args[1]);
                return 0;
            }
            if (cmd == "--pack-lands" && args.Length > 2)
            {
                // (build.cmd's doing: the lands of a folder go into one file, which it then puts inside Mundaiis.exe)
                try
                {
                    Say(Scenes.Pack(args[1], args[2]));
                    return 0;
                }
                catch (Exception e)
                {
                    Say("The lands could not be packed: " + e.Message);
                    return 1;
                }
            }
            if ((cmd == "--preview" || cmd == "/preview") && args.Length > 1) return Preview(args[1]);
            bool stop = cmd == "--exit" || cmd == "--stop" || cmd == "/exit" || cmd == "/stop";
            bool shovel = cmd == "--shovel" || cmd == "/shovel";
            // (to the copy that is running: switch the living wallpaper on or off; show a day in a minute)
            bool wallpaper = cmd == "--wallpaper" || cmd == "/wallpaper", day = cmd == "--day" || cmd == "/day";
            // (...and: show this scene, by its name, or the meadow if none is named)
            bool scene = cmd == "--scene" || cmd == "/scene";
            // (...and: send its sun and moon this way: 0, 1 or 2, see Daylight's courses)
            bool path = (cmd == "--sun-path" || cmd == "/sun-path") && args.Length > 1;
            bool first;
            using (var mutex = new Mutex(true, @"Local\Mundaiis.Instance", out first))
            {
                if (scene)
                {
                    // the name goes by way of the settings' file: the copy that is running looks for it there
                    Settings asked = Settings.Load();
                    asked.Scene = args.Length > 1 ? args[1].Trim() : Scenes.Meadow;
                    asked.Save();
                }
                if (path)
                {
                    // (the same way)
                    int course;
                    if (int.TryParse(args[1].Trim(), out course) && course >= Daylight.Across && course <= Daylight.Ahead)
                    {
                        Settings asked = Settings.Load();
                        asked.SunPath = course;
                        asked.Save();
                    }
                }
                if (!first)
                {
                    // talk to the copy that is already running
                    Signal(stop ? ExitEventName : (shovel ? ShovelEventName : (wallpaper ? WallpaperEventName
                        : (day ? DayEventName : (scene || path ? SceneEventName : WakeEventName)))));
                }
                if (stop) StopOthers();
                if (!first || stop) return 0;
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

        /// Shows a land read from a layout file (one that tools\import-world made from a world built in
        /// Minecraft) living through its day, in a window. This is a look at the file and nothing more: it
        /// runs apart from any Mundaiis that is already running, and leaves that one, the settings and the
        /// desktop alone.
        static int Preview(string path)
        {
            Native.EnableDpiAwareness();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => ErrorLog.Write(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => ErrorLog.Write(e.ExceptionObject as Exception);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Words.Use(Settings.Load().Language);
            Blockland land;
            try
            {
                using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) land = new Blockland(file);
            }
            catch (Exception e)
            {
                MessageBox.Show(Words.Of("This land could not be opened:", "No se pudo abrir este terreno:") + "\r\n" + path + "\r\n\r\n" + e.Message,
                    "Mundaiis", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
            // (Mundaiis.exe --exit closes this window as well: see StopOthers)
            EventWaitHandle close = null;
            try { close = new EventWaitHandle(false, EventResetMode.ManualReset, PreviewsEventName); }
            catch (Exception) { }
            using (var window = new DayPreview(land, Path.GetFileNameWithoutExtension(path)) { Course = Settings.Load().SunPath })
            using (var look = new System.Windows.Forms.Timer())
            {
                look.Interval = 200;
                look.Tick += (s, e) => { if (close != null && close.WaitOne(0)) window.Close(); };
                look.Start();
                Application.Run(window);
            }
            if (close != null) close.Close();
            return 0;
        }

        static void Signal(string name)
        {
            try { using (EventWaitHandle e = EventWaitHandle.OpenExisting(name)) e.Set(); }
            catch (Exception) { }
        }

        /// Mundaiis.exe --exit: besides the copy that is running (told above), the windows that show a land's
        /// file close too, and this waits until all of them are gone, for some seconds at most. After it,
        /// the program's file is free to be replaced, which is what build.cmd asks it for.
        static void StopOthers()
        {
            try
            {
                using (var close = new EventWaitHandle(false, EventResetMode.ManualReset, PreviewsEventName))
                {
                    close.Set();
                    try
                    {
                        int me, session;
                        string name;                    // (this program's, whatever its file has been renamed to)
                        using (Process self = Process.GetCurrentProcess()) { me = self.Id; session = self.SessionId; name = self.ProcessName; }
                        for (int waited = 0; waited < 10000; waited += 100)
                        {
                            bool others = false;
                            foreach (Process each in Process.GetProcessesByName(name))
                            {
                                try { if (each.Id != me && each.SessionId == session && !each.HasExited) others = true; }
                                catch (Exception) { }
                                each.Dispose();
                            }
                            if (!others && waited >= 300) break;    // (a window that was only just opening has had time to see it too)
                            Thread.Sleep(100);
                        }
                    }
                    finally { close.Reset(); }
                }
            }
            catch (Exception) { }
        }

        /// Says something to whoever ran Mundaiis from a command prompt, as build.cmd does. (A program with
        /// windows has no prompt of its own to write in: it borrows the one it was started from.)
        static void Say(string words)
        {
            try
            {
                // (unless what it writes is being sent to a file or to another program already)
                IntPtr goes = Native.GetStdHandle(-11);
                int to = goes == IntPtr.Zero || goes == (IntPtr)(-1) ? 0 : Native.GetFileType(goes);
                if (to != 1 && to != 3) Native.AttachConsole(-1);
                Console.WriteLine(words.TrimEnd());
            }
            catch (Exception) { }
        }
    }

    /// The words the app shows (its tray menu and messages), in English or Spanish.
    internal static class Words
    {
        public static bool Spanish;

        /// Picks the language: the one chosen in the menu ("en" or "es"), or else (none chosen yet) the one
        /// Windows shows itself in, if it's Spanish, and English otherwise.
        public static void Use(string chosen)
        {
            Spanish = chosen == "es" || (chosen != "en" && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es");
        }

        /// The English or the Spanish, whichever the app is showing.
        public static string Of(string english, string spanish) { return Spanish ? spanish : english; }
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
        readonly EventWaitHandle wallpaperEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.WallpaperEventName);
        readonly EventWaitHandle dayEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.DayEventName);
        readonly EventWaitHandle sceneEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.SceneEventName);
        NotifyIcon tray;
        ContextMenuStrip menu;
        ToolStripMenuItem pauseItem, windowsItem, taskbarItem, treeItem, windowTreesItem, lightsItem, snowballsItem, shovelerItem, fullscreenItem, captureItem, startupItem;
        ToolStripMenuItem densityMenu, windMenu, treeMenu, shovelNowItem, shakeItem, languageMenu, englishItem, spanishItem, exitItem;
        ToolStripMenuItem[] densityItems, windItems;
        ToolStripMenuItem wallpaperMenu, wallpaperItem, movingItem, previewItem, meadowItem, pathMenu;
        ToolStripMenuItem[] pathItems;                                                  // the courses there are for the sun and moon (see Daylight), in their order
        ToolStripSeparator sceneLine;
        readonly List<ToolStripMenuItem> sceneItems = new List<ToolStripMenuItem>();    // the lands there are to pick besides the meadow
        readonly List<ToolStripMenuItem> oldSceneItems = new List<ToolStripMenuItem>(); // ones taken off the menu, to be cleared away
        readonly LiveWallpaper wallpaper = new LiveWallpaper();
        LiveSky sky;                          // the windows that show its clouds moving, while it is on and they are to
        double skyRetry;                      // (after those went wrong: when to try them again)
        DayPreview preview;
        double mendDue = -1, wallpaperCheck;  // when to tidy up after the living wallpaper went off; when to next see that it is running if it should be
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
            Words.Use(settings.Language);
            Overlay.DisplayChanged = () => rebuild = true;
            Overlay.CanGrab = (x, y) => world.CanPickUp(x, y);      // pine trees can be picked up and carried
            Overlay.Grab = (x, y) => world.PickUp(x, y);
            Overlay.LetGo = () => world.LetGo();
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.SessionEnding += OnSessionEnding;
            BuildTray();
            StartWallpaper();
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
            if (wallpaperEvent.WaitOne(0)) ToggleWallpaper();
            if (dayEvent.WaitOne(0)) ShowPreview();
            if (sceneEvent.WaitOne(0)) SceneAsked();
            TendWallpaper(now);
            if (locked) { nextDue = now + 0.25; return; }      // nobody can see it: rest
            if (rebuild) Rebuild();
            if (shovelEvent.WaitOne(0)) world.CallShoveler();
            if (sky != null)
            {
                // (whatever goes wrong with the clouds stays with them: the snow carries on)
                try { sky.Tick(now, world.Displays); }
                catch (Exception e)
                {
                    ErrorLog.Write(e);
                    TendSky(false);
                    skyRetry = now + 60.0;
                }
            }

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
            if (sky != null && sky.NextDue < nextDue) nextDue = sky.NextDue;                   // (the clouds' next frame)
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
            // (the items' words are put on them in RefreshMenu, each time the menu opens, in the language chosen)
            menu = new ContextMenuStrip();
            pauseItem = new ToolStripMenuItem("", null, (s, e) => TogglePause());
            menu.Items.Add(pauseItem);
            menu.Items.Add(new ToolStripSeparator());

            densityMenu = new ToolStripMenuItem();
            densityItems = new ToolStripMenuItem[4];
            for (int i = 0; i < densityItems.Length; i++)
            {
                int v = i;
                densityItems[i] = new ToolStripMenuItem("", null, (s, e) => SetDensity(v));
                densityMenu.DropDownItems.Add(densityItems[i]);
            }
            menu.Items.Add(densityMenu);

            windMenu = new ToolStripMenuItem();
            windItems = new ToolStripMenuItem[3];
            for (int i = 0; i < windItems.Length; i++)
            {
                int v = i;
                windItems[i] = new ToolStripMenuItem("", null, (s, e) => { settings.Wind = v; Changed(); });
                windMenu.DropDownItems.Add(windItems[i]);
            }
            menu.Items.Add(windMenu);
            menu.Items.Add(new ToolStripSeparator());

            windowsItem = new ToolStripMenuItem("", null, (s, e) => { settings.PileOnWindows = !settings.PileOnWindows; Changed(); });
            taskbarItem = new ToolStripMenuItem("", null, (s, e) => { settings.PileOnTaskbar = !settings.PileOnTaskbar; Changed(); });
            treeMenu = new ToolStripMenuItem();
            treeItem = new ToolStripMenuItem("", null, (s, e) => { settings.Tree = !settings.Tree; Changed(); });
            treeMenu.DropDownItems.Add(treeItem);
            treeMenu.DropDownItems.Add(new ToolStripSeparator());
            windowTreesItem = new ToolStripMenuItem("", null, (s, e) => { settings.WindowTrees = !settings.WindowTrees; Changed(); });
            treeMenu.DropDownItems.Add(windowTreesItem);
            lightsItem = new ToolStripMenuItem("", null, (s, e) => { settings.Lights = !settings.Lights; Changed(); });
            snowballsItem = new ToolStripMenuItem("", null, (s, e) => { settings.Snowballs = !settings.Snowballs; Changed(); });
            fullscreenItem = new ToolStripMenuItem("", null, (s, e) => { settings.HideInFullscreen = !settings.HideInFullscreen; Changed(); });
            captureItem = new ToolStripMenuItem("", null, (s, e) =>
            {
                settings.HideFromCapture = !settings.HideFromCapture;
                foreach (Overlay o in overlays) o.SetCaptureExcluded(settings.HideFromCapture);
                Changed();
            });
            shovelerItem = new ToolStripMenuItem("", null, (s, e) => { settings.Shoveler = !settings.Shoveler; Changed(); });
            shovelNowItem = new ToolStripMenuItem("", null, (s, e) => world.CallShoveler());
            shakeItem = new ToolStripMenuItem("", null, (s, e) => world.ShakeAll());
            menu.Items.Add(windowsItem);
            menu.Items.Add(taskbarItem);
            menu.Items.Add(treeMenu);
            menu.Items.Add(lightsItem);
            menu.Items.Add(snowballsItem);
            menu.Items.Add(shovelerItem);
            menu.Items.Add(shovelNowItem);
            menu.Items.Add(new ToolStripSeparator());
            wallpaperMenu = new ToolStripMenuItem();
            wallpaperItem = new ToolStripMenuItem("", null, (s, e) => ToggleWallpaper());
            movingItem = new ToolStripMenuItem("", null, (s, e) => ToggleMoving());
            previewItem = new ToolStripMenuItem("", null, (s, e) => ShowPreview());
            wallpaperMenu.DropDownItems.Add(wallpaperItem);
            wallpaperMenu.DropDownItems.Add(movingItem);
            wallpaperMenu.DropDownItems.Add(previewItem);
            // which way its sun and moon go
            pathMenu = new ToolStripMenuItem();
            pathItems = new ToolStripMenuItem[3];
            for (int i = 0; i < pathItems.Length; i++)
            {
                int course = i;
                pathItems[i] = new ToolStripMenuItem("", null, (s, e) => SetSunPath(course));
                pathMenu.DropDownItems.Add(pathItems[i]);
            }
            wallpaperMenu.DropDownItems.Add(pathMenu);
            // which scene it shows: the meadow, then the lands there are besides it (put there by ListScenes)
            sceneLine = new ToolStripSeparator();
            meadowItem = new ToolStripMenuItem("", null, (s, e) => SetScene(Scenes.Meadow));
            wallpaperMenu.DropDownItems.Add(sceneLine);
            wallpaperMenu.DropDownItems.Add(meadowItem);
            menu.Items.Add(wallpaperMenu);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(fullscreenItem);
            menu.Items.Add(captureItem);
            menu.Items.Add(shakeItem);
            menu.Items.Add(new ToolStripSeparator());
            languageMenu = new ToolStripMenuItem();
            englishItem = new ToolStripMenuItem("English", null, (s, e) => SetLanguage("en"));
            spanishItem = new ToolStripMenuItem("Español", null, (s, e) => SetLanguage("es"));
            languageMenu.DropDownItems.Add(englishItem);
            languageMenu.DropDownItems.Add(spanishItem);
            menu.Items.Add(languageMenu);
            startupItem = new ToolStripMenuItem("", null, (s, e) =>
            {
                Settings.StartWithWindows = !Settings.StartWithWindows;
                RefreshMenu();
            });
            menu.Items.Add(startupItem);
            exitItem = new ToolStripMenuItem("", null, (s, e) => Exit());
            menu.Items.Add(exitItem);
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
                tray.ShowBalloonTip(8000, Words.Of("It's snowing! \u2744", "¡Está nevando! \u2744"),
                    Words.Of("Snow piles up on your windows and taskbar. Drag a window quickly to shake it off. " +
                             "Right-click the snowflake in the tray for options.",
                             "La nieve se acumula en tus ventanas y en la barra de tareas. Mueve una ventana rápido para " +
                             "sacudirla. Haz clic derecho en el copo de nieve, junto al reloj, para ver las opciones."), ToolTipIcon.None);
            }
        }

        /// Puts the menu's words on it, in the language chosen, and ticks what's switched on.
        void RefreshMenu()
        {
            pauseItem.Text = settings.Paused ? Words.Of("\u2744  Let it snow", "\u2744  Que nieve") : Words.Of("Pause snowfall", "Pausar la nevada");
            densityMenu.Text = Words.Of("Snowfall", "Nevada");
            string[] densityNames = Words.Spanish ? new[] { "Ligera", "Moderada", "Intensa", "Ventisca" } : new[] { "Light", "Moderate", "Heavy", "Blizzard" };
            for (int i = 0; i < densityItems.Length; i++) { densityItems[i].Text = densityNames[i]; densityItems[i].Checked = settings.Density == i; }
            windMenu.Text = Words.Of("Wind", "Viento");
            string[] windNames = Words.Spanish ? new[] { "Suave", "Con brisa", "Con ráfagas" } : new[] { "Calm", "Breezy", "Gusty" };
            for (int i = 0; i < windItems.Length; i++) { windItems[i].Text = windNames[i]; windItems[i].Checked = settings.Wind == i; }
            windowsItem.Text = Words.Of("Snow piles up on windows", "La nieve se acumula en las ventanas");
            taskbarItem.Text = Words.Of("Snow piles up on the taskbar", "La nieve se acumula en la barra de tareas");
            treeMenu.Text = Words.Of("Pine trees", "Pinos");
            treeItem.Text = Words.Of("Show pine trees", "Mostrar pinos");
            windowTreesItem.Text = Words.Of("On snowy windows too", "También en ventanas con nieve");
            lightsItem.Text = Words.Of("Christmas lights on windows", "Luces navideñas en las ventanas");
            snowballsItem.Text = Words.Of("Roll snowballs with the mouse pointer", "Hacer bolas de nieve con el puntero del mouse");
            shovelerItem.Text = Words.Of("Lucas clears the taskbar", "Lucas limpia la barra de tareas");
            shovelNowItem.Text = Words.Of("Call Lucas now", "Llamar a Lucas ahora");
            fullscreenItem.Text = Words.Of("Hide during full-screen apps", "Ocultar con apps en pantalla completa");
            captureItem.Text = Words.Of("Hide from screenshots && screen sharing", "Ocultar en capturas y al compartir pantalla");
            shakeItem.Text = Words.Of("Shake all the snow off", "Sacudir toda la nieve");
            wallpaperMenu.Text = Words.Of("Living wallpaper", "Fondo de pantalla vivo");
            wallpaperItem.Text = Words.Of("Show it on the desktop", "Mostrarlo en el escritorio");
            wallpaperItem.Checked = settings.Wallpaper;
            movingItem.Text = Words.Of("Clouds that move", "Nubes que se mueven");
            movingItem.Checked = settings.MovingClouds;
            movingItem.Enabled = settings.Wallpaper;
            previewItem.Text = Words.Of("Watch a whole day in one minute", "Ver un día entero en un minuto");
            pathMenu.Text = Words.Of("Path of the sun and moon", "Recorrido del sol y la luna");
            pathItems[Daylight.Across].Text = Words.Of("In an arch across the picture", "En arco, cruzando la imagen");
            pathItems[Daylight.Overhead].Text = Words.Of("Overhead, from east to west", "Por lo alto, de este a oeste");
            pathItems[Daylight.Ahead].Text = Words.Of("Up the middle, from straight ahead", "Por el centro, saliendo de frente");
            for (int i = 0; i < pathItems.Length; i++) pathItems[i].Checked = settings.SunPath == i;
            ListScenes();
            meadowItem.Text = Words.Of("Meadow", "Pradera");
            meadowItem.Checked = settings.Scene == Scenes.Meadow;
            foreach (ToolStripMenuItem item in sceneItems)
                item.Checked = string.Equals((string)item.Tag, settings.Scene, StringComparison.OrdinalIgnoreCase);
            sceneLine.Visible = meadowItem.Visible = sceneItems.Count > 0;      // (nothing to choose between with the meadow alone)
            languageMenu.Text = Words.Of("Language (Idioma)", "Idioma (Language)");
            englishItem.Checked = !Words.Spanish;
            spanishItem.Checked = Words.Spanish;
            startupItem.Text = Words.Of("Start with Windows", "Iniciar con Windows");
            exitItem.Text = Words.Of("Exit", "Salir");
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
            tray.Text = settings.Paused ? Words.Of("Mundaiis (paused)", "Mundaiis (en pausa)") : "Mundaiis";
        }

        /// The lands there are to pick as the living wallpaper's scene, besides the meadow, each an item of
        /// the menu (see Scenes). They are looked up every time the menu opens: one may have been imported,
        /// or taken away, since.
        void ListScenes()
        {
            List<string> names = Scenes.Names();
            Predicate<string> chosen = n => string.Equals(n, settings.Scene, StringComparison.OrdinalIgnoreCase);
            if (settings.Scene != Scenes.Meadow && !names.Exists(chosen))
            {
                // The scene chosen is not there. (A land that is being imported again is gone for an instant
                // while its file is replaced: so, a second look a moment later.)
                Thread.Sleep(80);
                names = Scenes.Names();
                if (!names.Exists(chosen))
                {
                    // it is gone: back to the meadow
                    settings.Scene = Scenes.Meadow;
                    settings.Save();
                    wallpaper.Scene = Scenes.Meadow;
                    wallpaper.Nudge(true);
                }
            }
            bool same = names.Count == sceneItems.Count;
            for (int i = 0; same && i < names.Count; i++) same = (string)sceneItems[i].Tag == names[i];
            if (same) return;
            // (an item that is taken off may be the very one whose click led here: it is cleared away the next time)
            foreach (ToolStripMenuItem old in oldSceneItems) old.Dispose();
            oldSceneItems.Clear();
            foreach (ToolStripMenuItem old in sceneItems)
            {
                wallpaperMenu.DropDownItems.Remove(old);
                oldSceneItems.Add(old);
            }
            sceneItems.Clear();
            foreach (string each in names)
            {
                string name = each;
                var item = new ToolStripMenuItem(name.Replace("&", "&&"), null, (s, e) => SetScene(name));
                item.Tag = name;
                sceneItems.Add(item);
                wallpaperMenu.DropDownItems.Add(item);
            }
        }

        /// The menu's language is chosen ("en" English, "es" Spanish): it shows in it from now on.
        void SetLanguage(string language)
        {
            settings.Language = language;
            Words.Use(language);
            Changed();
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
            tray.ShowBalloonTip(4000, "Mundaiis", Words.Of("It's already running. The snowflake is in your system tray.",
                                                           "Ya está en marcha. El copo de nieve está junto al reloj."), ToolTipIcon.None);
        }

        // ------------------------------------------------------------------ the living wallpaper

        /// Mundaiis starts: the living wallpaper carries on if it was on. If it wasn't, anything a run that
        /// ended badly left behind is cleared up (the person's own background goes back).
        void StartWallpaper()
        {
            try
            {
                wallpaper.Scene = settings.Scene;
                wallpaper.SunPath = settings.SunPath;
                TendSky(settings.Wallpaper && settings.MovingClouds);
                if (settings.Wallpaper && wallpaper.TurnOn(false) != LiveWallpaper.Started)
                {
                    settings.Wallpaper = false;
                    settings.Save();
                }
                TendSky(settings.Wallpaper && settings.MovingClouds);
                if (!settings.Wallpaper)
                {
                    LiveWallpaper.PutBack(false);
                    LiveWallpaper.MendRecent(true);
                }
            }
            catch (Exception e) { ErrorLog.Write(e); }
        }

        /// The menu's switch: the living wallpaper goes on, or goes off and the person's own background back.
        void ToggleWallpaper()
        {
            try
            {
                if (settings.Wallpaper)
                {
                    settings.Wallpaper = false;
                    TendSky(false);
                    wallpaper.TurnOff(true);
                    mendDue = clock.Elapsed.TotalSeconds + 10.0;
                }
                else
                {
                    TendSky(settings.MovingClouds);
                    int answer = wallpaper.TurnOn(true);
                    settings.Wallpaper = answer == LiveWallpaper.Started;
                    TendSky(settings.Wallpaper && settings.MovingClouds);
                    if (answer == LiveWallpaper.CannotStart)
                        tray.ShowBalloonTip(9000, "Mundaiis", Words.Of(
                            "Your background is a slideshow or Windows Spotlight, which the living wallpaper couldn't put back afterwards. " +
                            "Choose a picture or a colour as your background in Windows' settings first.",
                            "Tu fondo es una presentación o Contenido destacado de Windows, y el fondo de pantalla vivo no podría devolverlo " +
                            "después. Primero elige una imagen o un color como fondo en la configuración de Windows."), ToolTipIcon.None);
                }
            }
            catch (Exception e)
            {
                ErrorLog.Write(e);
                settings.Wallpaper = wallpaper.On;
                TendSky(settings.Wallpaper && settings.MovingClouds);
            }
            Changed();
        }

        /// The menu's other switch: whether the living wallpaper's clouds drift across the sky as one looks.
        void ToggleMoving()
        {
            settings.MovingClouds = !settings.MovingClouds;
            skyRetry = 0;
            try
            {
                TendSky(settings.Wallpaper && settings.MovingClouds && wallpaper.On);
                wallpaper.Nudge(true);
            }
            catch (Exception e) { ErrorLog.Write(e); }
            Changed();
        }

        /// Puts up the windows that show the clouds moving, or takes them away (see LiveSky). They are up
        /// just while the living wallpaper is on and its clouds are to move; without them the wallpaper's
        /// painter goes back to whole pictures by itself.
        void TendSky(bool wanted)
        {
            if (wanted && sky == null && !exiting)
            {
                try
                {
                    sky = new LiveSky(factory, wallpaper);
                    wallpaper.Sky = sky;
                }
                catch (Exception e)
                {
                    ErrorLog.Write(e);
                    sky = null;
                }
            }
            else if (!wanted && sky != null)
            {
                LiveSky was = sky;
                sky = null;
                wallpaper.Sky = null;
                try { was.Dispose(); }
                catch (Exception e) { ErrorLog.Write(e); }
            }
        }

        /// A scene is picked: the living wallpaper shows it from now on (the desktop is painted afresh right
        /// away, if it is on), and so does the window with the whole day in a minute, if that is open.
        void SetScene(string name)
        {
            string scene = Scenes.Find(name);
            if (scene == null)
            {
                RefreshMenu();                  // (it was taken away since the menu listed it)
                return;
            }
            settings.Scene = scene;
            wallpaper.Scene = scene;
            wallpaper.Nudge(true);
            if (preview != null && !preview.IsDisposed)
            {
                System.Drawing.Point place = preview.Location;
                preview.Close();
                preview = new DayPreview(settings.Scene) { Course = settings.SunPath };
                preview.StartPosition = FormStartPosition.Manual;
                preview.Location = place;
                preview.Show();
            }
            Changed();
        }

        /// A course for the sun and the moon is picked (see Daylight): the living wallpaper shows it from
        /// now on (the desktop is painted afresh right away, if it is on), and so does the window with the
        /// whole day in a minute, if that is open.
        void SetSunPath(int course)
        {
            settings.SunPath = course;
            wallpaper.SunPath = course;
            wallpaper.Nudge(true);
            if (preview != null && !preview.IsDisposed) preview.Course = course;
            Changed();
        }

        /// Another Mundaiis was started to say which scene to show (Mundaiis.exe --scene name), or which way
        /// the sun and moon are to go (Mundaiis.exe --sun-path number). It left that in the settings' file.
        void SceneAsked()
        {
            Settings said = Settings.Load();
            bool turned = said.SunPath != settings.SunPath;
            if (turned) SetSunPath(said.SunPath);
            string asked = said.Scene;
            if (Scenes.Find(asked) == null) settings.Save();        // (there is no such scene: the file says again what is so)
            else if (!turned || !string.Equals(asked, settings.Scene, StringComparison.OrdinalIgnoreCase)) SetScene(asked);
        }

        /// Each frame: tells the living wallpaper whether the desktop can be seen at all, and sees to what
        /// it leaves for the app to do.
        void TendWallpaper(double now)
        {
            bool hidden = locked;
            if (!hidden)
            {
                // A full-screen app is up: the land rests only if the desktop shows on no other screen.
                // (The windows that show the clouds moving know whether it does; without them, it is
                // taken to show on every screen that has no full-screen app on it.)
                bool full = false, bare = false;
                foreach (Display d in world.Displays) { if (d.Fullscreen) full = true; else bare = true; }
                if (full) hidden = sky != null && sky.Ready ? !sky.Showing : !bare;
            }
            bool rested = wallpaper.Resting;
            wallpaper.Resting = hidden;
            wallpaper.Away = locked;
            if (rested && !hidden) wallpaper.Nudge(false);      // (what is overdue is painted at once, not whenever the thread next looks)

            if (wallpaper.GaveWay)
            {
                // the person chose another background in Windows' settings: theirs stands
                TendSky(false);
                wallpaper.TurnOff(false);
                settings.Wallpaper = false;
                mendDue = now + 10.0;
                Changed();
                tray.ShowBalloonTip(7000, "Mundaiis", Words.Of("You chose another background, so the living wallpaper has switched itself off.",
                    "Elegiste otro fondo, así que el fondo de pantalla vivo se apagó solo."), ToolTipIcon.None);
            }
            string failed = wallpaper.Failed;
            if (failed != null)
            {
                // the scene chosen could not be opened (its file is damaged, or gone): back to the meadow
                wallpaper.Failed = null;
                if (string.Equals(failed, settings.Scene, StringComparison.OrdinalIgnoreCase))
                {
                    settings.Scene = Scenes.Meadow;
                    wallpaper.Scene = Scenes.Meadow;
                    Changed();
                    tray.ShowBalloonTip(7000, "Mundaiis", Words.Of(
                        "The scene \"" + failed + "\" could not be opened, so the living wallpaper is showing the meadow again.",
                        "No se pudo abrir la escena \u00AB" + failed + "\u00BB, así que el fondo de pantalla vivo vuelve a mostrar la pradera."), ToolTipIcon.None);
                }
            }
            if (mendDue >= 0 && now >= mendDue)
            {
                mendDue = -1;
                if (!wallpaper.On) LiveWallpaper.MendRecent(true);
            }
            if (now >= wallpaperCheck)
            {
                // (it should be on but isn't: Windows began to shut down, it stepped aside, and the shutdown was called off)
                wallpaperCheck = now + 30.0;
                if (settings.Wallpaper && !wallpaper.On && !exiting)
                {
                    TendSky(settings.MovingClouds);
                    if (wallpaper.TurnOn(true) != LiveWallpaper.Started)
                    {
                        settings.Wallpaper = false;
                        Changed();
                    }
                    TendSky(settings.Wallpaper && settings.MovingClouds);
                }
                else if (settings.Wallpaper && settings.MovingClouds && wallpaper.On && sky == null && now >= skyRetry)
                {
                    // (the windows for the moving clouds went wrong a while ago: another go)
                    TendSky(true);
                    wallpaper.Nudge(false);
                }
            }
        }

        void ShowPreview()
        {
            if (preview != null && !preview.IsDisposed) { preview.Activate(); return; }
            preview = new DayPreview(settings.Scene) { Course = settings.SunPath };
            preview.Show();
        }

        /// Windows is shutting down or signing out. If Mundaiis isn't set to start with Windows, nothing would
        /// keep the living wallpaper up to date the next time, so the person's own background goes back now.
        /// (If it is set to, the picture stays, and Mundaiis carries on from it when it starts again.)
        void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            try
            {
                if (wallpaper.On && !Settings.StartWithWindows)
                {
                    TendSky(false);
                    wallpaper.TurnOff(true);
                    wallpaperCheck = clock.Elapsed.TotalSeconds + 30.0;
                }
            }
            catch (Exception x) { ErrorLog.Write(x); }
        }

        void OnDisplaySettingsChanged(object sender, EventArgs e) { rebuild = true; wallpaper.Nudge(true); }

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
                    wallpaper.Resting = false;
                    wallpaper.Away = false;
                    wallpaper.Nudge(false);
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
            SystemEvents.SessionEnding -= OnSessionEnding;
            if (preview != null && !preview.IsDisposed) preview.Close();
            TendSky(false);
            wallpaper.Dispose();                // (the person's own background goes back; it stays switched on for the next time)
            foreach (Overlay o in overlays) o.Dispose();
            overlays.Clear();
            D2D.Release(factory);
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (menu != null) menu.Dispose();
            exitEvent.Close();
            wakeEvent.Close();
            shovelEvent.Close();
            wallpaperEvent.Close();
            dayEvent.Close();
            sceneEvent.Close();
        }
    }
}
