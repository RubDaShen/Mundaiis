using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Forms;

namespace Mundaiis
{
    /// A window that plays the living wallpaper's whole day in one minute, over and over, with the time of
    /// day shown in a corner: a quick look at what the desktop will show through the day. A thread of its own
    /// paints small pictures one after another; the window shows each stretched to its size. It paints about
    /// sixteen a second while it is the window in front, a few a second behind other windows, and none while
    /// the window is minimized. To keep up, those pictures are a little plainer than the desktop's (their
    /// shadows have hard edges). Space stops and starts the clock: stopped, the moment is painted once more
    /// in full, at the window's own size, exactly as the desktop would show it. The arrow keys move the
    /// clock, a quarter of an hour left or right and an hour up or down. Escape closes.
    ///
    /// It shows one of the living wallpaper's scenes (see Scenes), or a land it is given: one read from a
    /// layout file.
    internal sealed class DayPreview : Form
    {
        const int Across = 640, Down = 360;             // the size the pictures are painted at
        const double StartHour = 5.0, HoursASecond = 24.0 / 60.0;

        readonly object gate = new object();
        readonly Stopwatch clock = new Stopwatch();
        Bitmap showing = new Bitmap(Across, Down, PixelFormat.Format24bppRgb);      // the picture in the window
        Bitmap next = new Bitmap(Across, Down, PixelFormat.Format24bppRgb);         // the one being painted
        Bitmap sharp;                                   // while the clock is stopped: the picture in full, shown in their place
        double shownHour = StartHour;
        double moved;                                   // how many hours the arrow keys have moved the clock on (or back)
        Thread worker;
        Blockland given;                                // the land to show, if it was handed over ready...
        readonly string scene = Scenes.Meadow;          // ...or else which of the scenes: the painting thread opens it
        LandPainter painter;
        /// Which course the sun and the moon take (see Daylight). It can be changed while the window is
        /// open: the pictures follow.
        public volatile int Course = Daylight.Across;
        Size wanted;                                    // the size the picture's part of the window should be
        volatile bool closing;
        IntPtr window;                                  // this window's handle, for the painting thread to ask about

        /// (`scene`: which of the scenes to show, by its name.)
        public DayPreview(string scene) : this(null, string.IsNullOrEmpty(scene) ? null : scene)
        {
            this.scene = scene ?? Scenes.Meadow;
        }

        static string Title(string name)
        {
            return (name != null ? name + "  \u00B7  " : "") + Words.Of("Mundaiis: a whole day in one minute", "Mundaiis: un día entero en un minuto");
        }

        /// (`land`: the land to show, which this window then owns; `name`: what to call it in the title.)
        public DayPreview(Blockland land, string name)
        {
            given = land;
            Text = Title(name);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.Black;
            KeyPreview = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            // about half as wide as the screen, but not so large that the small pictures look coarse
            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            double scale = Math.Max(1.0, Math.Min(3.0, Math.Min(area.Width * 0.5 / Across, area.Height * 0.7 / Down)));
            wanted = new Size((int)(Across * scale), (int)(Down * scale));
            ClientSize = wanted;
            try { Icon = IconArt.MakeIcon(Math.Max(16, Native.GetSystemMetrics(Native.SM_CXSMICON))); }
            catch (Exception) { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Fit();
            window = Handle;
            worker = new Thread(Run);
            worker.IsBackground = true;
            worker.Priority = ThreadPriority.BelowNormal;
            worker.Name = "Mundaiis day preview";
            worker.Start();
        }

        /// Brings the picture's part of the window back to the size it should be. (On a screen whose scale is
        /// not the main screen's, Windows gives the title bar another height once the window is there, which
        /// leaves that part a little too tall or too short.)
        void Fit()
        {
            if (IsDisposed || WindowState != FormWindowState.Normal) return;
            Size off = ClientSize - wanted;
            if (!off.IsEmpty) Size = Size - off;
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            const int WM_DPICHANGED = 0x02E0;           // moved to a screen with another scale
            if (m.Msg == WM_DPICHANGED && IsHandleCreated)
            {
                try { BeginInvoke((MethodInvoker)Fit); }
                catch (Exception) { }
            }
        }

        /// The painting thread: one picture after another, each for the hour the clock has reached.
        void Run()
        {
            try
            {
                Blockland land = given;
                given = null;                           // (the painter's now, and gone with it)
                if (land == null && !string.IsNullOrEmpty(scene))
                {
                    try { land = Scenes.Open(scene); }
                    catch (Exception e)
                    {
                        // (it cannot be opened: the meadow is shown instead, under its own name)
                        ErrorLog.Write(e);
                        try { BeginInvoke((MethodInvoker)delegate { Text = Title(null); }); }
                        catch (Exception) { }
                    }
                }
                painter = new LandPainter(land ?? new Blockland(), new BlockArt());
                int workers = Math.Max(1, Math.Min(6, Environment.ProcessorCount - 2)), allWorkers = Math.Max(1, Math.Min(16, Environment.ProcessorCount - 2));
                var took = new Stopwatch();
                double painted = double.NaN;            // the moment on the clock the last picture was painted for
                bool paintedStill = false;              // ...and whether it was one in full, for a stopped clock
                int paintedCourse = -1;                 // ...and the course the sun and moon were on in it
                clock.Start();
                while (!closing)
                {
                    took.Restart();
                    double shift;
                    lock (gate) shift = moved;
                    bool still = !clock.IsRunning;
                    double hours = clock.Elapsed.TotalSeconds * HoursASecond + shift, hour = ((StartHour + hours) % 24.0 + 24.0) % 24.0;
                    bool front = Native.GetForegroundWindow() == window, away = Native.IsIconic(window);
                    int course = Course;
                    if ((hours != painted || still != paintedStill || course != paintedCourse) && !away)       // (not again for the same moment: the clock may be stopped)
                    {
                        painted = hours; paintedStill = still; paintedCourse = course;
                        Daylight light = new Daylight(hour, hours * Daylight.CloudPace, painter.Sunrise, painter.Tilt, course);
                        if (still)
                        {
                            // The clock is stopped: there is time for the picture in full, as large as the
                            // window, with everything the desktop's picture has.
                            Bitmap fresh = new Bitmap(wanted.Width, wanted.Height, PixelFormat.Format24bppRgb);
                            bool kept = false;
                            try
                            {
                                BitmapData data = fresh.LockBits(new Rectangle(0, 0, fresh.Width, fresh.Height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                                try
                                {
                                    painter.Quick = false;
                                    painter.Paint(data.Scan0, data.Stride, fresh.Width, fresh.Height, light, allWorkers, ThreadPriority.BelowNormal);
                                }
                                finally { fresh.UnlockBits(data); }
                                if (closing) break;
                                lock (gate)
                                {
                                    Bitmap old = sharp;
                                    sharp = fresh; kept = true;
                                    shownHour = hour;
                                    if (old != null) old.Dispose();
                                }
                            }
                            finally { if (!kept) fresh.Dispose(); }
                        }
                        else
                        {
                            BitmapData data = next.LockBits(new Rectangle(0, 0, Across, Down), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                            try
                            {
                                painter.Quick = true;       // (plainer, to keep up with the running clock)
                                painter.Paint(data.Scan0, data.Stride, Across, Down, light, workers, ThreadPriority.BelowNormal);
                            }
                            finally { next.UnlockBits(data); }
                            if (closing) break;
                            lock (gate)
                            {
                                Bitmap swap = showing; showing = next; next = swap;
                                shownHour = hour;
                                if (sharp != null) { sharp.Dispose(); sharp = null; }
                            }
                        }
                        try { BeginInvoke((MethodInvoker)Invalidate); }
                        catch (Exception) { }                                       // (the window is going away)
                    }
                    // about sixteen pictures a second while this is the window in front, four behind other
                    // windows (nobody is watching closely); and a rest while there is nothing new to paint
                    int rest = (front ? 60 : 250) - (int)took.ElapsedMilliseconds;
                    Thread.Sleep(clock.IsRunning && !away ? Math.Max(1, rest) : 40);
                }
            }
            catch (Exception e) { ErrorLog.Write(e); }
            finally
            {
                LandPainter mine = painter;             // (this thread was the only one painting from the land)
                if (mine != null) mine.Dispose();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            double hour;
            lock (gate)
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                // the picture fills the window and keeps its shape: were the window not quite that shape, a
                // sliver is cut off two of its sides
                Bitmap picture = sharp ?? showing;
                int cw = ClientSize.Width, ch = ClientSize.Height, across = picture.Width, down = picture.Height;
                double scale = Math.Max(cw / (double)across, ch / (double)down);
                int w = (int)Math.Ceiling(across * scale), h = (int)Math.Ceiling(down * scale);
                using (var whole = new ImageAttributes())
                {
                    whole.SetWrapMode(WrapMode.TileFlipXY);            // (no dark fringe along the picture's edges)
                    g.DrawImage(picture, new Rectangle((cw - w) / 2, (ch - h) / 2, w, h), 0, 0, across, down, GraphicsUnit.Pixel, whole);
                }
                hour = shownHour;
            }
            // the time of day, in a dark tab at the bottom left
            int minutes = (int)(hour * 60.0) % 1440;
            string time = (minutes / 60).ToString("00") + ":" + (minutes % 60).ToString("00")
                + (clock.IsRunning ? "" : "  \u00B7  " + Words.Of("paused  \u00B7  \u2190 \u2192 move the time", "en pausa  \u00B7  \u2190 \u2192 mueven la hora"));
            float size = Math.Max(12f, ClientSize.Height / 22f);
            using (Font font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Brush back = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
            {
                SizeF box = g.MeasureString(time, font);
                float pad = size * 0.45f, x = size * 0.8f, y = ClientSize.Height - box.Height - pad * 2f - size * 0.8f;
                g.FillRectangle(back, x, y, box.Width + pad * 2f, box.Height + pad * 2f);
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.DrawString(time, font, Brushes.White, x + pad, y + pad);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) Close();
            else if (e.KeyCode == Keys.Space)
            {
                if (clock.IsRunning) clock.Stop(); else clock.Start();
                Invalidate();
            }
        }

        /// The arrow keys move the clock: a quarter of an hour left or right, an hour up or down.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            double by = keyData == Keys.Left ? -0.25 : (keyData == Keys.Right ? 0.25 : (keyData == Keys.Up ? 1.0 : (keyData == Keys.Down ? -1.0 : 0.0)));
            if (by == 0.0) return base.ProcessCmdKey(ref msg, keyData);
            lock (gate) moved += by;
            return true;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StopPainting();
            base.OnFormClosed(e);
            LiveWallpaper.HandBack();       // (what the painting left behind is cleared out now, not whenever)
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void StopPainting()
        {
            closing = true;
            LandPainter busy = painter;
            if (busy != null) busy.Stop = true;
            if (worker != null) worker.Join(3000);
            // (the land's memory goes back to Windows at once; were the thread somehow still painting from
            // it, it is left to be cleared up later instead)
            if (busy != null && (worker == null || !worker.IsAlive)) busy.Dispose();
            painter = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && (worker == null || !worker.IsAlive))
            {
                showing.Dispose();
                next.Dispose();
                if (sharp != null) sharp.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
