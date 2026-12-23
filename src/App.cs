using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Calio
{
    class App : Application
    {
        readonly Store store = new Store();
        readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        readonly DispatcherTimer minute = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
        Flyout flyout;
        Native.ClockWatcher clockWatcher;
        IntPtr trayHandle;
        DateTime trayDay, lastCheck = DateTime.Now, lastAttempt;
        CalEvent notified;

        [STAThread]
        static void Main(string[] args)
        {
            // Calendar text is untrusted; no pattern may run for long on it.
            AppDomain.CurrentDomain.SetData("REGEX_DEFAULT_MATCH_TIMEOUT", TimeSpan.FromSeconds(5));
            bool demo = args.Contains("--demo");
            var name = demo ? "Calio.Demo" : "Calio";
            bool first;
            using (new Mutex(true, "Local\\" + name + ".Instance", out first))
            using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\" + name + ".Show"))
            {
                if (!first) { signal.Set(); return; }
                bool regional24 = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains("H");
                // Dates follow the Windows display language, like the rest of the interface.
                CultureInfo.DefaultThreadCurrentCulture = Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo(CultureInfo.CurrentUICulture.IsNeutralCulture
                    ? CultureInfo.CreateSpecificCulture(CultureInfo.CurrentUICulture.Name).Name : CultureInfo.CurrentUICulture.Name);
                Settings.Volatile = demo;
                if (demo) Settings.Current = new Settings { Use24Hour = regional24, Pinned = args.Contains("--pinned"), Hotkey = "" };
                else
                {
                    Files.ImportFormerData();
                    Calio.Startup.ImportFormerEntry();
                    Settings.Load(regional24);
                }
                new App().Start(demo, args.Contains("--background"), signal);
            }
        }

        void Start(bool demo, bool background, EventWaitHandle signal)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Resources.MergedDictionaries.Add((ResourceDictionary)LoadComponent(new Uri("/Calio;component/src/styles.xaml", UriKind.Relative)));
            Theme.Apply(Settings.Current);
            if (demo) store.LoadDemo(); else store.Load();
            flyout = new Flyout(store);
            flyout.HotkeyPressed += flyout.Toggle;
            flyout.Prepare();
            SettingsView.Applied += ApplySystemSettings;
            ApplySystemSettings();
            SetupTray();
            ThreadPool.RegisterWaitForSingleObject(signal, (s, t) => Dispatcher.BeginInvoke(new Action(flyout.OpenFlyout)), null, -1, false);
            SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
            minute.Tick += (s, e) => EveryHalfMinute();
            minute.Start();
            // Queued, not called: async work started before Run() would resume off the UI thread.
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, background ? new Action(EveryHalfMinute) : flyout.OpenFlyout);
            Run();
            SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
            if (clockWatcher != null) clockWatcher.Dispose();
            tray.Dispose();
        }

        void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color && e.Category != UserPreferenceCategory.VisualStyle) return;
            Dispatcher.BeginInvoke(new Action(() => { flyout.ApplySettings(); DrawTrayIcon(); }));
        }

        void ApplySystemSettings()
        {
            Hotkey.Register(flyout.Handle, Settings.Current.Hotkey);
            if (Settings.Current.ClockClick && clockWatcher == null)
                clockWatcher = new Native.ClockWatcher(() => Dispatcher.BeginInvoke(new Action(flyout.Toggle)));
            else if (!Settings.Current.ClockClick && clockWatcher != null) { clockWatcher.Dispose(); clockWatcher = null; }
        }

        void EveryHalfMinute()
        {
            var now = DateTime.Now;
            if (trayDay != now.Date) DrawTrayIcon();
            Remind(now);
            int every = Settings.Current.SyncMinutes;
            if (every > 0 && now - lastAttempt >= TimeSpan.FromMinutes(every) && (store.LastSync == null || now - store.LastSync >= TimeSpan.FromMinutes(every)))
            {
                lastAttempt = now;
                store.SyncInBackground();
            }
        }

        void Remind(DateTime now)
        {
            var since = lastCheck;
            lastCheck = now;
            if (!Settings.Current.Notifications) return;
            var seen = new HashSet<CalEvent>();
            // Google allows reminders up to four weeks ahead.
            for (int i = 0; i <= 28; i++)
                foreach (var ev in store.On(now.Date.AddDays(i)))
                {
                    if (!seen.Add(ev) || ev.EffectiveEnd <= now) continue;
                    if (!store.RemindersOf(ev).Any(m => ev.Start.AddMinutes(-m) > since && ev.Start.AddMinutes(-m) <= now)) continue;
                    notified = ev;
                    var when = ev.Start.Date == now.Date ? Fmt.Range(ev, now.Date) : Fmt.Relative(ev.Start) + ", " + Fmt.Range(ev, ev.Start.Date);
                    tray.ShowBalloonTip(10000, ev.Title, when + (string.IsNullOrWhiteSpace(ev.Location) ? "" : "\n" + ev.Location), Forms.ToolTipIcon.None);
                }
        }

        void SetupTray()
        {
            DrawTrayIcon();
            tray.Visible = true;
            tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) flyout.Toggle(); };
            tray.MouseUp += (s, e) => { if (e.Button == Forms.MouseButtons.Right) ShowMenu(); };
            tray.BalloonTipClicked += (s, e) => { if (notified != null) flyout.ShowEvent(notified); };
        }

        void ShowMenu()
        {
            var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            Action<string, string, Action, bool> add = (glyph, text, action, check) => {
                var item = new MenuItem { Header = text, Tag = glyph, IsChecked = check };
                item.Click += (s, e) => action();
                menu.Items.Add(item);
            };
            add("\uE787", "Open Calio", flyout.OpenFlyout, false);
            add("\uE895", "Sync now", store.SyncInBackground, false);
            add("\uE718", "Keep open on top", () => {
                Settings.Current.Pinned = !Settings.Current.Pinned;
                Settings.Current.Save();
                if (Settings.Current.Pinned) flyout.OpenFlyout(); else flyout.CloseFlyout();
            }, Settings.Current.Pinned);
            add("\uE713", "Settings", () => { flyout.OpenFlyout(); flyout.ShowSettings(true); }, false);
            add("\uE711", "Quit", Shutdown, false);
            menu.IsOpen = true;
            // A tray menu only closes on an outside click if its own window has focus.
            var source = PresentationSource.FromVisual(menu) as System.Windows.Interop.HwndSource;
            if (source != null) Native.ForceForeground(source.Handle);
            menu.Focus();
        }

        void DrawTrayIcon()
        {
            trayDay = DateTime.Today;
            int size = Native.GetSystemMetricsForDpi(49, Native.GetDpiForSystem());
            using (var bitmap = TrayBitmap(size, trayDay.Day, Theme.TaskbarDark ? Color.White : Color.FromArgb(0x1A, 0x1A, 0x1A)))
            {
                var old = trayHandle;
                trayHandle = bitmap.GetHicon();
                tray.Icon = Icon.FromHandle(trayHandle);
                if (old != IntPtr.Zero) Native.DestroyIcon(old);
            }
            tray.Text = "Calio\n" + trayDay.ToString("D");
        }

        /// <summary>A line-style calendar page showing today's date, matching the taskbar's own icons.</summary>
        internal static Bitmap TrayBitmap(int size, int day, Color color)
        {
            var bitmap = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bitmap))
            using (var pen = new Pen(color, Math.Max(1, (float)Math.Round(size / 16f))))
            using (var brush = new SolidBrush(color))
            using (var font = new Font("Segoe UI", size * .52f, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel))
            using (var path = new GraphicsPath())
            using (var digits = new GraphicsPath())
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                float w = pen.Width, r = size * .2f, x = w / 2, y = w / 2, s = size - w;
                path.AddArc(x, y, 2 * r, 2 * r, 180, 90);
                path.AddArc(x + s - 2 * r, y, 2 * r, 2 * r, 270, 90);
                path.AddArc(x + s - 2 * r, y + s - 2 * r, 2 * r, 2 * r, 0, 90);
                path.AddArc(x, y + s - 2 * r, 2 * r, 2 * r, 90, 90);
                path.CloseFigure();
                g.DrawPath(pen, path);
                float bar = (float)Math.Round(size * .2f);
                g.SetClip(path);
                g.FillRectangle(brush, 0, 0, size, bar);
                g.ResetClip();
                digits.AddString(day.ToString(), font.FontFamily, (int)System.Drawing.FontStyle.Bold, size * .56f, PointF.Empty, StringFormat.GenericTypographic);
                var box = digits.GetBounds();
                using (var move = new Matrix())
                {
                    move.Translate((size - box.Width) / 2 - box.X, bar + (size - w - bar - box.Height) / 2 - box.Y);
                    digits.Transform(move);
                }
                g.FillPath(brush, digits);
            }
            return bitmap;
        }
    }
}
