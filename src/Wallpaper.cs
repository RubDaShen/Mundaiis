using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace Mundaiis
{
    /// Windows' own way to set the desktop's background, screen by screen. (Only some of these are used; the
    /// rest are here because each must be in its place for the ones after it to be found.)
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string screen, [MarshalAs(UnmanagedType.LPWStr)] string file);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string screen, [MarshalAs(UnmanagedType.LPWStr)] out string file);
        [PreserveSig] int GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string screen);
        uint GetMonitorDevicePathCount();
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string screen, out RECT bounds);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(int position);
        int GetPosition();
        void SetSlideshow(IntPtr items);
        IntPtr GetSlideshow();
        void SetSlideshowOptions(int options, uint tick);
        void GetSlideshowOptions(out int options, out uint tick);
        void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string screen, int direction);
        [PreserveSig] int GetStatus(out int state);
        void Enable([MarshalAs(UnmanagedType.Bool)] bool enable);
    }

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    internal class DesktopWallpaperObject { }

    /// The living wallpaper: while it is on, the desktop's background is a picture of a little blocky land,
    /// painted afresh every few minutes as it looks at that time of day (see Blockland, LandPainter). Which
    /// land is the person's choice: the meadow Mundaiis draws itself, or another of its scenes (see Scenes).
    ///
    /// It is the desktop's real background that is set, through Windows itself, so it sits behind the icons
    /// like any picture. The background the person had is noted down first (in a small file beside the
    /// settings) and put back when this is switched off or Mundaiis exits; the note also survives a crash or
    /// a power cut, so it can still be put back the next time. If they choose another background in Windows'
    /// settings while this is on, theirs stands, and this switches itself off.
    ///
    /// The painting is done by a thread of its own, at low priority, a few minutes apart, so it stays out of
    /// the way of everything else. Nothing is kept in memory in between.
    ///
    /// With clouds that move (see LiveSky), the land is painted in layers instead, which are handed to
    /// the windows that show them; and from then on the clouds by themselves, every few seconds. The
    /// desktop's background is still set, to the same picture put together with its clouds standing still.
    internal sealed class LiveWallpaper : IDisposable
    {
        public const int Started = 0, CannotStart = 1, StoodDown = 2;       // what TurnOn answers
        const int FillTheScreen = 4;                                        // the way of fitting a picture that Windows calls Fill
        const long MostDots = 3840L * 2160L;                                // bigger screens get a picture this size, which Windows stretches

        static string Folder { get { return Path.Combine(Settings.Folder, "wallpaper"); } }
        static string NotePath { get { return Path.Combine(Settings.Folder, "wallpaper-before.ini"); } }
        static string RecentPath { get { return Path.Combine(Settings.Folder, "wallpaper-recent.ini"); } }
        const string RecentKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers";

        readonly AutoResetEvent nudge = new AutoResetEvent(false);
        readonly Dictionary<string, string> shown = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // the picture last set on each screen
        Thread worker;
        LandPainter painting;                       // the painter at work right now, so that it can be told to stop
        volatile bool stop, afresh;

        /// Nobody can see the desktop just now (the screen is locked, or a full-screen app is up and the
        /// desktop shows on no other screen), so the land is not painted. When that is over the app nudges
        /// this, and what is overdue is painted at once.
        public volatile bool Resting;
        /// The screen is locked: nothing at all is painted, not even clouds for the windows that show them
        /// moving. (Otherwise those windows say themselves whether anybody can see them: Layers.Watched.)
        public volatile bool Away;
        /// The person chose another background themselves, so this has stopped; the app is to switch it off.
        public volatile bool GaveWay;
        /// Which land the pictures are of (see Scenes). After changing it, Nudge(true) has it shown right away.
        public volatile string Scene = Scenes.Meadow;
        /// Which course its sun and moon take (see Daylight). After changing it, Nudge(true) has it shown right away.
        public volatile int SunPath = Daylight.Across;
        /// A scene that could not be opened, so that the meadow was painted in its place; the app is to go
        /// back to the meadow and say so.
        public volatile string Failed;
        /// The windows that show the clouds moving, while there are any (see LiveSky).
        public volatile LiveSky Sky;

        List<Layers> live = new List<Layers>();     // the layers handed to those windows last (what is noted about them: the pictures themselves are the windows' by then)
        double frameDue;                            // when the clouds are next to be painted for them, by LiveSky's clock

        /// How many threads share the painting of a picture: half the processor's (eight at most), and
        /// they work at the lowest priority, so that anything else goes first.
        static int Workers { get { return Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2)); } }

        public bool On { get { return worker != null; } }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SystemParametersInfo(uint action, uint param, string value, uint flags);

        static IDesktopWallpaper Desk() { return (IDesktopWallpaper)new DesktopWallpaperObject(); }

        static bool Ours(string file)
        {
            return !string.IsNullOrEmpty(file) && file.StartsWith(Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        /// The screens that are plugged in now, each with its size in dots.
        static List<KeyValuePair<string, RECT>> Screens(IDesktopWallpaper desk)
        {
            var list = new List<KeyValuePair<string, RECT>>();
            uint count = desk.GetMonitorDevicePathCount();
            for (uint i = 0; i < count; i++)
            {
                string screen;
                RECT bounds;
                if (desk.GetMonitorDevicePathAt(i, out screen) != 0 || string.IsNullOrEmpty(screen)) continue;
                if (desk.GetMonitorRECT(screen, out bounds) != 0 || bounds.IsEmpty) continue;       // (one that was plugged in once and still has a picture noted)
                list.Add(new KeyValuePair<string, RECT>(screen, bounds));
            }
            return list;
        }

        /// Whether the desktop is showing one of this feature's own pictures.
        static bool ShowsOurs(IDesktopWallpaper desk)
        {
            foreach (KeyValuePair<string, RECT> screen in Screens(desk))
            {
                string file;
                if (desk.GetWallpaper(screen.Key, out file) >= 0 && Ours(file)) return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ on and off

        /// Switches it on. `asked` says the person just chose it in the menu (rather than Mundaiis starting
        /// with it already on). Answers Started; or CannotStart, when the background is a slideshow or
        /// Windows Spotlight, which could not be put back afterwards; or StoodDown, when it was on the last
        /// time but the person has since chosen another background, which is theirs to keep.
        public int TurnOn(bool asked)
        {
            if (On) return Started;
            IDesktopWallpaper desk = Desk();
            try
            {
                bool noted = File.Exists(NotePath), ours = ShowsOurs(desk);
                if (!asked && noted && !ours)
                {
                    Forget();
                    return StoodDown;
                }
                if (!ours)
                {
                    int state;
                    object kind = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers", "BackgroundType", 0);
                    if ((desk.GetStatus(out state) >= 0 && (state & 2) != 0) || (kind is int && (int)kind >= 2)) return CannotStart;
                    Note(desk);
                }
                desk.SetPosition(FillTheScreen);
            }
            finally { Marshal.ReleaseComObject(desk); }

            Directory.CreateDirectory(Folder);
            stop = false; afresh = true; GaveWay = false;
            shown.Clear();
            worker = new Thread(Run);
            worker.IsBackground = true;
            worker.Priority = ThreadPriority.BelowNormal;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Name = "Mundaiis living wallpaper";
            worker.Start();
            return Started;
        }

        /// Switches it off, and (with `putBack`) puts the person's own background back.
        public void TurnOff(bool putBack)
        {
            Thread was = worker;
            if (was != null)
            {
                stop = true;
                LandPainter busy = painting;
                if (busy != null) busy.Stop = true;
                nudge.Set();
                was.Join(15000);
                worker = null;
            }
            GaveWay = false;
            if (putBack) PutBack(false);
        }

        /// The screens changed, or the desktop can be seen again: have a look now rather than later.
        public void Nudge(bool paintAfresh)
        {
            if (paintAfresh) afresh = true;
            nudge.Set();
        }

        public void Dispose()
        {
            try { TurnOff(On); }
            catch (Exception e) { ErrorLog.Write(e); }
        }

        // ------------------------------------------------------------------ the person's own background

        /// Notes down the background the desktop has now: how pictures are fitted, and each screen's picture.
        static void Note(IDesktopWallpaper desk)
        {
            var lines = new List<string>();
            lines.Add("Position=" + desk.GetPosition());
            string all;
            if (desk.GetWallpaper(null, out all) == 0 && !string.IsNullOrEmpty(all) && !Ours(all)) lines.Add("All=" + all);   // one picture on every screen
            uint count = desk.GetMonitorDevicePathCount();
            for (uint i = 0; i < count; i++)
            {
                string screen, file;
                if (desk.GetMonitorDevicePathAt(i, out screen) != 0 || string.IsNullOrEmpty(screen)) continue;
                if (desk.GetWallpaper(screen, out file) < 0 || Ours(file)) continue;       // (never one of this feature's own as theirs)
                lines.Add("Screen=" + screen);
                lines.Add("File=" + (file ?? ""));
            }
            Directory.CreateDirectory(Settings.Folder);
            File.WriteAllLines(NotePath, lines.ToArray());

            // ...and the pictures in Windows' list of recent backgrounds (see MendRecent), unless they are
            // noted already
            if (File.Exists(RecentPath)) return;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RecentKey))
            {
                if (key == null) return;
                List<string> recent = Recent(key);
                recent.RemoveAll(Ours);
                File.WriteAllLines(RecentPath, recent.ToArray());
            }
        }

        static List<string> Recent(RegistryKey key)
        {
            var list = new List<string>();
            for (int i = 0; i < 5; i++)
            {
                string file = key.GetValue("BackgroundHistoryPath" + i) as string;
                if (!string.IsNullOrEmpty(file)) list.Add(file);
            }
            return list;
        }

        /// Windows keeps a list of the last five background pictures and offers them in its settings. The
        /// living wallpaper's own pictures get into that list and push the person's out of it. This takes
        /// them back out and puts back the ones that were pushed out, as noted when it was switched on.
        /// (Windows writes the list a few seconds after a background is set, so this is done once right
        /// away and once more later.) `settled` says the living wallpaper has been off for a while, so the
        /// note is no longer needed.
        public static void MendRecent(bool settled)
        {
            try
            {
                if (!File.Exists(RecentPath)) return;
                string[] before = File.ReadAllLines(RecentPath);
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RecentKey, true))
                {
                    if (key != null)
                    {
                        List<string> now = Recent(key), mended = new List<string>();
                        foreach (string file in now) if (!Ours(file)) mended.Add(file);
                        if (mended.Count != now.Count)              // (only when one of ours is in it: otherwise it is left alone)
                        {
                            foreach (string file in before)
                            {
                                string wanted = file;
                                if (wanted != "" && mended.Count < 5 && !mended.Exists(m => string.Equals(m, wanted, StringComparison.OrdinalIgnoreCase)))
                                    mended.Add(wanted);
                            }
                            for (int i = 0; i < 5; i++)
                            {
                                if (i < mended.Count) key.SetValue("BackgroundHistoryPath" + i, mended[i], RegistryValueKind.String);
                                else key.DeleteValue("BackgroundHistoryPath" + i, false);
                            }
                        }
                    }
                }
                if (settled) File.Delete(RecentPath);
            }
            catch (Exception e) { ErrorLog.Write(e); }
        }

        /// Puts back the background noted down before this was switched on, wherever one of this feature's
        /// pictures is showing (a screen the person has since given another picture keeps it), and clears
        /// this feature's own pictures away. Does nothing when nothing is noted. With `theirsStands` (they
        /// changed the background themselves) the way of fitting pictures is left as they have it now.
        public static void PutBack(bool theirsStands)
        {
            try
            {
                if (!File.Exists(NotePath)) return;
                int position = FillTheScreen;
                string all = null, screen = null;
                var noted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string line in File.ReadAllLines(NotePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq), value = line.Substring(eq + 1);
                    if (key == "Position") int.TryParse(value, out position);
                    else if (key == "All") all = value;
                    else if (key == "Screen") screen = value;
                    else if (key == "File" && screen != null) { noted[screen] = value; screen = null; }
                }

                IDesktopWallpaper desk = Desk();
                try
                {
                    var ours = new List<string>();              // the screens showing one of this feature's pictures
                    List<KeyValuePair<string, RECT>> screens = Screens(desk);
                    foreach (KeyValuePair<string, RECT> s in screens)
                    {
                        string file;
                        if (desk.GetWallpaper(s.Key, out file) >= 0 && Ours(file)) ours.Add(s.Key);
                    }
                    bool left = false;                          // one of this feature's pictures has to stay up somewhere
                    if (ours.Count > 0 && ours.Count == screens.Count && !string.IsNullOrEmpty(all) && File.Exists(all))
                        desk.SetWallpaper(null, all);
                    else
                    {
                        int pictures = 0, plain = 0;
                        foreach (string s in ours)
                        {
                            string file;
                            if (!noted.TryGetValue(s, out file)) file = all ?? "";  // (a screen plugged in since: it gets what the others had)
                            if (file == "") { plain++; continue; }
                            pictures++;
                            if (!File.Exists(file)) { left = true; continue; }      // (their picture is gone: this feature's last one stays up)
                            try { desk.SetWallpaper(s, file); }
                            catch (Exception e) { ErrorLog.Write(e); left = true; }
                        }
                        // they had no picture at all, just a plain colour
                        if (pictures == 0 && plain > 0 && ours.Count == screens.Count) SystemParametersInfo(0x0014, 0, "", 3);
                        else if (plain > 0) left = true;
                    }
                    if (!theirsStands) desk.SetPosition(position);
                    File.Delete(NotePath);
                    // Windows takes a moment to own up to the change. Waiting for it here means that whatever
                    // comes next (switching straight back on, say) finds the desktop as it now is.
                    for (int i = 0; i < 60 && !left && ShowsOurs(desk); i++) Thread.Sleep(50);
                    if (!left && !ShowsOurs(desk)) ClearPictures();
                }
                finally { Marshal.ReleaseComObject(desk); }
            }
            catch (Exception e) { ErrorLog.Write(e); }
            MendRecent(false);
        }

        /// The person's own choice of background stands: there is nothing to put back.
        static void Forget()
        {
            try { File.Delete(NotePath); }
            catch (Exception e) { ErrorLog.Write(e); }
            ClearPictures();
        }

        static void ClearPictures()
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                foreach (string file in Directory.GetFiles(Folder, "land-*.jpg")) File.Delete(file);
            }
            catch (Exception) { }
        }

        // ------------------------------------------------------------------ the thread that paints

        void Run()
        {
            DateTime painted = DateTime.MinValue;
            DateTime written = DateTime.MinValue;       // when the scene's file had last been written, at the last painting
            int troubles = 0;
            bool moving = false;                        // the last pictures were painted in layers, for clouds that move
            live.Clear();
            while (!stop)
            {
                int wait = 15000;
                try
                {
                    LiveSky sky = Sky;
                    bool layered = sky != null && sky.Ready;
                    if (layered != moving)
                    {
                        // clouds that move were switched on or off, or turn out to have nowhere to show:
                        // the other kind of picture is wanted, now
                        moving = layered;
                        afresh = true;
                        live.Clear();
                    }
                    DateTime now = DateTime.Now;
                    double since = (now - painted).TotalMinutes;
                    // every five minutes, or every two while the sun is near the horizon and the light changes fast
                    double every = new Daylight(now.TimeOfDay.TotalHours, 0).Changing ? 2.0 : 5.0;
                    DateTime file = Scenes.Stamp(Scene);        // (a land that has been imported again is shown right away)
                    if (!Resting && (afresh || since >= every || since < 0 || file != written))
                    {
                        afresh = false;
                        painted = now;
                        written = file;
                        // The land and the picture were big: their memory is handed back as soon as the
                        // painting is over (out here, where nothing of it is still in use), not whenever.
                        try { Update(layered ? sky : null); }
                        finally { HandBack(); }
                        troubles = 0;
                    }
                    if (layered && !Away && !stop && !GaveWay) wait = Frames(sky);
                }
                catch (Exception e)
                {
                    ErrorLog.Write(e);
                    troubles++;
                }
                if (GaveWay || stop) return;
                nudge.WaitOne(troubles > 2 ? 120000 : wait);
            }
        }

        /// Tidies up after a painting right away, rather than whenever: the land's big block has gone back
        /// to Windows already (LandPainter.Dispose); this clears out the smaller things painting left behind.
        internal static void HandBack()
        {
            GC.Collect();
        }

        /// Paints the land as it is now, once for each size of screen, and sets the pictures as the background.
        /// With `sky`, it is painted in layers, which are handed to those windows once the background is set.
        [MethodImpl(MethodImplOptions.NoInlining)]
        void Update(LiveSky sky)
        {
            IDesktopWallpaper desk = Desk();
            LandPainter painter = null;
            var world = new List<Layers>();             // in layers: each size's, and its first picture of the clouds
            var first = new List<SkyFrame>();
            bool handed = false;
            try
            {
                List<KeyValuePair<string, RECT>> screens = Screens(desk);
                if (screens.Count == 0) return;

                // Has the person chosen another background since the last picture was set? Then theirs stands.
                foreach (KeyValuePair<string, RECT> screen in screens)
                {
                    string was, now;
                    if (!shown.TryGetValue(screen.Key, out was) || desk.GetWallpaper(screen.Key, out now) < 0) continue;
                    if (string.Equals(was, now, StringComparison.OrdinalIgnoreCase)) continue;
                    PutBack(true);
                    GaveWay = true;
                    return;
                }

                string scene = Scene;
                Blockland land = null;
                if (!string.IsNullOrEmpty(scene))
                {
                    // (a scene that cannot be opened: the meadow is painted in its place, and the app is told)
                    try { land = Scenes.Open(scene); }
                    catch (Exception e)
                    {
                        ErrorLog.Write(e);
                        Failed = scene;
                    }
                }
                Blockland ground = land ?? new Blockland();
                if (sky != null && ground.EyeY > Clouds.Low - Layers.Headroom)
                {
                    // an eye up among the clouds: they cannot be painted by themselves, so here they stand still
                    sky.Hand(new List<Layers>(), new List<SkyFrame>());
                    live.Clear();
                    sky = null;
                }
                painter = new LandPainter(ground, new BlockArt());
                painting = painter;
                if (stop) return;
                Daylight light = Daylight.Now(ground.Sunrise, ground.Tilt, SunPath);
                // Pictures are saved under two names in turn: a new name each time makes sure Windows takes
                // the new picture, and the one it is showing is never written over.
                string showing;
                bool second = desk.GetWallpaper(screens[0].Key, out showing) >= 0 && showing != null
                    && showing.EndsWith("-a.jpg", StringComparison.OrdinalIgnoreCase);
                var pictures = new Dictionary<string, string>();       // each screen's picture; screens of one size share one
                var files = new List<string>();
                foreach (KeyValuePair<string, RECT> screen in screens)
                {
                    int width = screen.Value.Width, height = screen.Value.Height;
                    if ((long)width * height > MostDots)
                    {
                        double shrink = Math.Sqrt(MostDots / ((double)width * height));
                        width = (int)(width * shrink); height = (int)(height * shrink);
                    }
                    string file = Path.Combine(Folder, "land-" + width + "x" + height + (second ? "-b" : "-a") + ".jpg");
                    if (!files.Contains(file))
                    {
                        if (sky == null) PaintTo(painter, light, width, height, file);
                        else
                        {
                            Layers layers = painter.PaintLayers(width, height, light, Workers, ThreadPriority.Lowest);
                            if (layers == null) return;
                            world.Add(layers);
                            // (the clouds are painted on a picture half the size each way, a third on the biggest screens)
                            layers.MarkOpen(Math.Max(2, (int)Math.Round(height / 720.0)));
                        }
                        if (stop) return;
                        files.Add(file);
                    }
                    pictures[screen.Key] = file;
                }
                if (sky != null)
                {
                    // The clouds as they will be in a moment, for the windows to start from; and the same
                    // picture put together, as the desktop's background.
                    double moment = LiveSky.Aloft(LiveSky.Ahead + 0.4);
                    for (int i = 0; i < world.Count; i++)
                    {
                        SkyFrame frame = PaintClouds(world[i], moment);
                        if (frame == null) return;
                        first.Add(frame);
                        Compose(world[i], frame, files[i]);
                        if (stop) return;
                    }
                }
                foreach (KeyValuePair<string, string> picture in pictures)
                {
                    desk.SetWallpaper(picture.Key, picture.Value);
                    shown[picture.Key] = picture.Value;
                }
                foreach (string old in Directory.GetFiles(Folder, "land-*.jpg"))
                {
                    if (files.Contains(old)) continue;
                    try { File.Delete(old); }
                    catch (Exception) { }
                }
                if (sky != null)
                {
                    sky.Hand(world, first);
                    handed = true;
                    live = new List<Layers>(world);
                    frameDue = LiveSky.Moment + LiveSky.Every - 0.4;
                }
            }
            finally
            {
                if (!handed)
                {
                    foreach (Layers layers in world) layers.Dispose();
                    foreach (SkyFrame frame in first) frame.Free();
                }
                painting = null;
                if (painter != null) painter.Dispose();         // (the land's memory goes back to Windows at once)
                Marshal.ReleaseComObject(desk);
            }
        }

        void PaintTo(LandPainter painter, Daylight light, int width, int height, string file)
        {
            using (Bitmap picture = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                BitmapData data = picture.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try { painter.Paint(data.Scan0, data.Stride, width, height, light, Workers, ThreadPriority.Lowest); }
                finally { picture.UnlockBits(data); }
                if (stop) return;
                Save(picture, file);
            }
        }

        static void Save(Bitmap picture, string file)
        {
            ImageCodecInfo jpeg = null;
            foreach (ImageCodecInfo codec in ImageCodecInfo.GetImageEncoders()) if (codec.FormatID == ImageFormat.Jpeg.Guid) jpeg = codec;
            using (var options = new EncoderParameters(1))
            {
                options.Param[0] = new EncoderParameter(Encoder.Quality, 95L);
                picture.Save(file, jpeg, options);
            }
        }

        // ------------------------------------------------------------------ clouds that move

        /// Paints the clouds anew for the windows that show them moving, if it is time to, and hands the
        /// pictures over. Answers how many thousandths of a second it is till the next time.
        int Frames(LiveSky sky)
        {
            bool watched = false;
            foreach (Layers layers in live) if (layers.Watched) watched = true;
            if (!watched) return 15000;                 // (nobody can see the desktop: the windows say when somebody can again)
            double now = LiveSky.Moment;
            if (now >= frameDue)
            {
                foreach (Layers layers in live)
                {
                    if (!layers.Watched) continue;
                    SkyFrame frame = PaintClouds(layers, LiveSky.Aloft(LiveSky.Ahead));
                    if (frame == null) return 15000;
                    sky.Hand(frame);
                }
                // (in step with the last time, unless that is long past)
                frameDue = (now - frameDue > LiveSky.Every ? now : frameDue) + LiveSky.Every;
                now = LiveSky.Moment;
            }
            return Math.Max(15, (int)((frameDue - now) * 1000.0) + 1);
        }

        /// A picture of the clouds by themselves as they are at `moment` (of their own time: see
        /// LiveSky.Aloft), in the light `layers` were painted
        /// in, with room at its sides for as far as it may come to be slid. Nothing if this is stopping.
        unsafe SkyFrame PaintClouds(Layers layers, double moment)
        {
            float across, lean;
            layers.Slide(LiveSky.Wind * LiveSky.Span, out across, out lean);
            int margin = Math.Min(96, (int)Math.Ceiling(Math.Abs(across) / layers.OpenScale) + 2);
            var frame = new SkyFrame();
            frame.Of = layers;
            frame.Margin = margin;
            frame.Moment = moment;
            frame.Width = layers.OpenWidth + 2 * margin;
            frame.Height = layers.OpenHeight;
            frame.Dots = Marshal.AllocHGlobal((IntPtr)((long)frame.Width * frame.Height * 4));
            Daylight sky = layers.Light.Drifted(LiveSky.DriftAt(moment));
            Clouds.Paint(layers, sky, margin, margin, (byte*)frame.Dots, frame.Width * 4, () => stop);
            if (stop)
            {
                frame.Free();
                return null;
            }
            return frame;
        }

        /// How much of what lies behind the clouds shows at a dot of the layers' picture, for all that a
        /// picture of the clouds (`scale` times smaller each way) hides of it: 0 none .. 1 all.
        static unsafe float Through(SkyFrame frame, int scale, int x, int y)
        {
            int across = frame.Width, rows = frame.Height;
            float step = 1f / scale, cy = (y + 0.5f) * step - 0.5f, cx = (x + 0.5f) * step - 0.5f + frame.Margin;
            int y0 = (int)Math.Floor(cy), x0 = (int)cx;
            float ty = cy - y0, tx = cx - x0;
            byte* clouds = (byte*)frame.Dots;
            byte* upper = clouds + (long)(y0 < 0 ? 0 : (y0 >= rows ? rows - 1 : y0)) * across * 4;
            byte* lower = clouds + (long)(y0 + 1 < 0 ? 0 : (y0 + 1 >= rows ? rows - 1 : y0 + 1)) * across * 4;
            int xa = (x0 >= across ? across - 1 : x0) * 4 + 3, xb = (x0 + 1 >= across ? across - 1 : x0 + 1) * 4 + 3;
            return 1f - (upper[xa] * (1f - tx) * (1f - ty) + upper[xb] * tx * (1f - ty) + lower[xa] * (1f - tx) * ty + lower[xb] * tx * ty) * (1f / 255f);
        }

        /// Puts layers and a picture of their clouds together, as the windows that show them do, and
        /// saves the picture: the desktop's background for as long as those layers are up.
        unsafe void Compose(Layers layers, SkyFrame frame, string file)
        {
            int width = layers.Width, height = layers.Height, scale = layers.OpenScale, across = frame.Width, rows = frame.Height;
            using (Bitmap picture = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                BitmapData data = picture.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try
                {
                    byte* clouds = (byte*)frame.Dots;
                    float step = 1f / scale;
                    for (int y = 0; y < height; y++)
                    {
                        byte* p = (byte*)data.Scan0 + (long)y * data.Stride, f = layers.Front + (long)y * width * 4, k = layers.Back + (long)y * width * 4;
                        // (the clouds' picture is smaller: each dot takes from the four of its dots around it)
                        float cy = (y + 0.5f) * step - 0.5f;
                        int y0 = (int)Math.Floor(cy);
                        float ty = cy - y0;
                        byte* upper = clouds + (long)(y0 < 0 ? 0 : (y0 >= rows ? rows - 1 : y0)) * across * 4;
                        byte* lower = clouds + (long)(y0 + 1 < 0 ? 0 : (y0 + 1 >= rows ? rows - 1 : y0 + 1)) * across * 4;
                        for (int x = 0; x < width; x++, p += 3, f += 4, k += 4)
                        {
                            int cover = f[3];
                            if (cover == 255)
                            {
                                p[0] = f[0]; p[1] = f[1]; p[2] = f[2];
                                continue;
                            }
                            float cx = (x + 0.5f) * step - 0.5f + frame.Margin;
                            int x0 = (int)cx;
                            float tx = cx - x0;
                            int xa = (x0 >= across ? across - 1 : x0) * 4, xb = (x0 + 1 >= across ? across - 1 : x0 + 1) * 4;
                            byte* a = upper + xa, b = upper + xb, c = lower + xa, d = lower + xb;
                            float wa = (1f - tx) * (1f - ty), wb = tx * (1f - ty), wc = (1f - tx) * ty, wd = tx * ty;
                            float through = 1f - (a[3] * wa + b[3] * wb + c[3] * wc + d[3] * wd) * (1f / 255f), open = 1f - cover * (1f / 255f);
                            for (int i = 0; i < 3; i++)
                            {
                                float under = a[i] * wa + b[i] * wb + c[i] * wc + d[i] * wd + through * k[i];
                                if (under > 255f) under = 255f;
                                float v = f[i] + open * under + 0.5f;
                                p[i] = v >= 255f ? (byte)255 : (byte)v;
                            }
                        }
                    }
                    // the stars, where the turning sky has them at the moment the clouds were painted for
                    if (layers.Starry)
                        Stars.Draw(layers, frame.Moment, (byte*)data.Scan0, data.Stride, delegate(int x, int y) { return Through(frame, scale, x, y); });
                }
                finally { picture.UnlockBits(data); }
                if (stop) return;
                Save(picture, file);
            }
        }
    }
}
