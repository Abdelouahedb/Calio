using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Calio
{
    public class DayCell : INotifyPropertyChanged
    {
        public DateTime Date;
        public string Number { get; set; }
        public string Label { get; set; }
        public bool InMonth { get; set; }
        public bool Today { get; set; }
        public bool Selected { get; set; }
        /// <summary>False for the spare row, so Tab skips it.</summary>
        public bool Reachable { get; set; }
        public Brush[] Dots { get; set; }
        public event PropertyChangedEventHandler PropertyChanged;
        public void Refresh() { if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(null)); }
    }

    public class PickCell
    {
        public DateTime Date;
        public string Text { get; set; }
        public bool Current { get; set; }
    }

    public class AgendaHeading { public string Text { get; set; } }

    public class AgendaItem
    {
        public CalEvent Event;
        public string Title { get; set; }
        public string Time { get; set; }
        public string Status { get; set; }
        public string Location { get; set; }
        public string JoinTip { get; set; }
        public string Label { get; set; }
        public Brush Bar { get; set; }
        public bool Ongoing { get; set; }
        public double Fade { get; set; }
    }

    public partial class Flyout : Window
    {
        const double FlyoutWidth = 372, Gap = 12, CalendarHeight = 308, HeaderHeight = 83, AgendaHeight = 290, EditorHeight = 330, RowHeight = 39, WeeksPerNotch = 2;
        const uint NoZOrder = 4, NoActivate = 0x10, NoSize = 1;

        readonly Store store;
        readonly DispatcherTimer clock = new DispatcherTimer(DispatcherPriority.Normal);
        readonly ObservableCollection<DayCell> cells = new ObservableCollection<DayCell>();
        DateTime month, selected, today;
        DateTime pickerAnchor;
        // The week at the top of the month view, where it is heading, and the one the cells were last filled from.
        double week, weekTarget, lastWheel, lastFrame;
        int topWeek;
        bool scrolling, wheeling;
        readonly Stopwatch scrollWatch = Stopwatch.StartNew();
        bool pickingYear, collapsed, editorCollapsed, confirmDelete, open;
        CalEvent detail, original;
        DateTime editStart, editEnd;
        Button dateTarget;
        IntPtr handle;
        Native.Placement placement;
        double currentHeight;
        EventHandler frame;
        DateTime hiddenAt;

        /// <summary>Set while a system dialog or the sign-in browser is in front, so losing focus doesn't close the flyout.</summary>
        public bool HoldOpen;
        public event Action HotkeyPressed = delegate { };

        internal Flyout(Store store)
        {
            this.store = store;
            InitializeComponent();
            CalendarBox.SelectionChanged += (s, e) => UpdateMore();
            today = selected = DateTime.Today;
            month = FirstOf(today);
            week = weekTarget = Weeks.Of(month, Settings.Current.FirstDay);
            collapsed = Settings.Current.CalendarCollapsed;
            for (int i = 0; i < 7 * (Weeks.Shown + 1); i++) cells.Add(new DayCell { Reachable = i < 7 * Weeks.Shown });
            Days.ItemsSource = cells;
            for (int i = 0; i < 7; i++)
                WeekDays.Children.Add(new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
            foreach (TextBlock t in WeekDays.Children) t.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            clock.Tick += (s, e) => Tick();
            store.Changed += () => { RefreshDays(); RefreshAgenda(); RefreshSync(); if (Searching) RefreshSearch(); };
            searchDelay.Tick += (s, e) => RefreshSearch();
            RoutedEventHandler allDay = (s, e) => { if (Editing) ReadTimes(true); ShowEditDates(); };
            AllDayBox.Checked += allDay;
            AllDayBox.Unchecked += allDay;
            SettingsPage.Attach(this, store);
            MouseLeftButtonDown += DragWhenPinned;
        }

        static DateTime FirstOf(DateTime day) { return new DateTime(day.Year, day.Month, 1); }
        public IntPtr Handle { get { return handle; } }
        public bool IsOpen { get { return open; } }

        // ---- Window

        public void Prepare()
        {
            handle = new WindowInteropHelper(this).EnsureHandle();
            var source = HwndSource.FromHwnd(handle);
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
            source.AddHook(OnMessage);
            Native.PrepareFlyout(handle);
            ApplySettings();
            // Render once while cloaked so the first real opening is immediate.
            Native.Cloak(handle, true);
            ShowActivated = false;
            Show();
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => {
                if (!open) Hide();
                Native.Cloak(handle, false);
                ShowActivated = true;
            }));
        }

        IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x86) // WM_NCACTIVATE: always draw as active so Acrylic doesn't turn solid when focus leaves
            {
                handled = true;
                return Native.DefWindowProc(hwnd, msg, new IntPtr(1), new IntPtr(-1));
            }
            if (msg == 0x312) { handled = true; HotkeyPressed(); }
            return IntPtr.Zero;
        }

        public void ApplySettings()
        {
            Theme.Apply(Settings.Current);
            Native.SetBackdrop(handle, Settings.Current.Backdrop, Theme.Dark);
            UpdateClock();
            GoToMonth(month, false); // the first day of the week may have changed
        }

        public void Toggle()
        {
            // Clicking the tray icon first deactivates (and hides) the flyout, then arrives here.
            if (open) CloseFlyout();
            else if ((DateTime.UtcNow - hiddenAt).TotalMilliseconds > 250) OpenFlyout();
        }

        public void OpenFlyout()
        {
            if (open) { Native.ForceForeground(handle); return; }
            open = true;
            today = DateTime.Today;
            if (!Editing && !Importing)
            {
                ShowPane(AgendaView, false);
                Select(today, false);
            }
            placement = Native.PlacementAtCursor();
            currentHeight = TargetHeight();
            CalendarHost.Height = CalendarShown ? CalendarHeight : 0;
            UpdateCollapseButton();
            Tick();
            clock.Start();
            // Two passes: moving to a monitor with another DPI makes WPF rescale the window.
            Place(currentHeight, 0);
            Place(currentHeight, 0);
            Root.Opacity = SystemParameters.ClientAreaAnimation ? 0 : 1;
            Show();
            Native.SetBackdrop(handle, Settings.Current.Backdrop, Theme.Dark);
            Place(currentHeight, 0);
            Native.ForceForeground(handle);
            Activate();
            if (SystemParameters.ClientAreaAnimation)
            {
                Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)));
                Run(190, t => Place(currentHeight, 28 * (1 - t)));
            }
            if (Settings.Current.SyncMinutes > 0 && (store.LastSync == null || DateTime.Now - store.LastSync > TimeSpan.FromMinutes(2))) store.SyncInBackground();
        }

        public void CloseFlyout()
        {
            if (!open) return;
            open = false;
            hiddenAt = DateTime.UtcNow;
            clock.Stop();
            Stop();
            if (scrolling) FinishScroll();
            Hide();
            if (SettingsPage.Visibility == Visibility.Visible) ShowSettings(false);
            ClosePicker();
        }

        protected override void OnDeactivated(EventArgs e)
        {
            base.OnDeactivated(e);
            if (open && !Settings.Current.Pinned && !HoldOpen) CloseFlyout();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            e.Cancel = !Dispatcher.HasShutdownStarted; // Alt+F4 only hides it
            CloseFlyout();
        }

        void DragWhenPinned(object sender, MouseButtonEventArgs e)
        {
            if (Settings.Current.Pinned && e.ButtonState == MouseButtonState.Pressed && Header.IsMouseOver) DragMove();
        }

        double MaxHeightDip { get { return (placement.Work.Bottom - placement.Work.Top) / placement.Scale - 2 * Gap; } }
        bool Editing { get { return EditorView.Visibility == Visibility.Visible; } }
        bool Searching { get { return SearchView.Visibility == Visibility.Visible; } }
        bool Importing { get { return ImportView.Visibility == Visibility.Visible; } }
        bool CalendarShown { get { return Searching ? false : Editing ? !editorCollapsed : !collapsed; } }

        double TargetHeight()
        {
            double lower = Searching ? CalendarHeight + AgendaHeight : Editing ? EditorHeight : AgendaHeight;
            return Math.Min(MaxHeightDip, HeaderHeight + (CalendarShown ? CalendarHeight : 0) + lower);
        }

        void Place(double height, double slide)
        {
            var work = placement.Work;
            double s = placement.Scale;
            int w = (int)Math.Round(FlyoutWidth * s), h = (int)Math.Round(height * s), gap = (int)Math.Round(Gap * s), off = (int)Math.Round(slide * s);
            int x = work.Right - w - gap, y = work.Bottom - h - gap;
            if (placement.Edge == 0) { x = work.Left + gap - off; }
            else if (placement.Edge == 1) { y = work.Top + gap - off; }
            else if (placement.Edge == 2) { x += off; }
            else y += off;
            Native.SetWindowPos(handle, IntPtr.Zero, x, y, w, h, NoZOrder | NoActivate);
        }

        void Run(double milliseconds, Action<double> step, Action done = null)
        {
            Stop();
            var watch = Stopwatch.StartNew();
            frame = (s, e) => {
                double t = Math.Min(1, watch.ElapsedMilliseconds / milliseconds);
                step(1 - Math.Pow(1 - t, 3));
                if (t < 1) return;
                Stop();
                if (done != null) done();
            };
            CompositionTarget.Rendering += frame;
        }

        void Stop()
        {
            if (frame != null) CompositionTarget.Rendering -= frame;
            frame = null;
        }

        void AnimateLayout()
        {
            UpdateCollapseButton();
            if (!open) return;
            double fromHeight = currentHeight, toHeight = TargetHeight();
            double fromCalendar = CalendarHost.Height, toCalendar = CalendarShown ? CalendarHeight : 0;
            if (fromHeight == toHeight && fromCalendar == toCalendar) return;
            Run(SystemParameters.ClientAreaAnimation ? 200 : 1, t => {
                CalendarHost.Height = fromCalendar + (toCalendar - fromCalendar) * t;
                currentHeight = fromHeight + (toHeight - fromHeight) * t;
                Place(currentHeight, 0);
            });
        }

        void UpdateCollapseButton()
        {
            CollapseButton.Content = CalendarShown ? "\uE70E" : "\uE70D";
            AutomationProperties.SetName(CollapseButton, CalendarShown ? "Hide calendar" : "Show calendar");
        }

        void CollapseClick(object sender, RoutedEventArgs e)
        {
            if (Editing) editorCollapsed = !editorCollapsed;
            else
            {
                collapsed = !collapsed;
                Settings.Current.CalendarCollapsed = collapsed;
                Settings.Current.Save();
            }
            AnimateLayout();
        }

        // ---- Clock

        void Tick()
        {
            var now = DateTime.Now;
            if (now.Date != today)
            {
                bool follow = selected == today;
                today = now.Date;
                if (follow && !Editing) Select(today, false); else { RefreshDays(); RefreshAgenda(); }
            }
            else if (now.Second == 0) RefreshAgenda();
            UpdateClock();
            // Wake just after the next change rather than polling.
            clock.Interval = Settings.Current.ShowSeconds
                ? TimeSpan.FromMilliseconds(1005 - now.Millisecond) : TimeSpan.FromMilliseconds(60005 - now.Second * 1000 - now.Millisecond);
        }

        void UpdateClock()
        {
            var now = DateTime.Now;
            bool h24 = Settings.Current.Use24Hour;
            ClockMain.Text = now.ToString(h24 ? "HH:mm" : "h:mm", CultureInfo.InvariantCulture);
            ClockSeconds.Text = Settings.Current.ShowSeconds ? now.ToString(":ss") : "";
            ClockSuffix.Text = h24 ? "" : " " + now.ToString("tt", CultureInfo.InvariantCulture);
            DateText.Text = Fmt.Capital(now.ToString("D"));
        }

        // ---- Calendar

        /// <summary>Selects a day. The view moves only if it has to, so a day clicked after scrolling stays where it is.</summary>
        void Select(DateTime day, bool animate)
        {
            selected = day.Date;
            double row = Weeks.Of(day, Settings.Current.FirstDay) - weekTarget;
            if (!animate || FirstOf(day) != month || row < 0 || row > Weeks.Shown - 1) { GoToMonth(FirstOf(day), animate); return; }
            RefreshDays();
            RefreshAgenda();
        }

        void GoToToday()
        {
            selected = today;
            GoToMonth(FirstOf(today), true);
        }

        void GoToMonth(DateTime target, bool animate)
        {
            month = Weeks.Clamp(target);
            wheeling = false;
            weekTarget = Weeks.Of(month, Settings.Current.FirstDay);
            ClosePicker();
            RefreshAgenda();
            store.EnsureRange(month);
            if (animate && open && SystemParameters.ClientAreaAnimation)
            {
                // A far jump slides in from close by instead of racing through years.
                week = Math.Max(weekTarget - 8, Math.Min(weekTarget + 8, week));
                RefreshDays();
                StartScroll();
            }
            else FinishScroll();
        }

        /// <summary>Glides towards weekTarget. The wheel moves the target; touchpads move it by small steps.</summary>
        void StartScroll()
        {
            if (scrolling) return;
            scrolling = true;
            Days.IsHitTestVisible = false; // rows are reused while moving, so hover and clicks would land on the wrong day
            lastFrame = scrollWatch.Elapsed.TotalMilliseconds;
            CompositionTarget.Rendering += ScrollFrame;
        }

        void ScrollFrame(object sender, EventArgs e)
        {
            double now = scrollWatch.Elapsed.TotalMilliseconds, passed = now - lastFrame;
            lastFrame = now;
            if (wheeling && now - lastWheel > 140) weekTarget = Math.Round(weekTarget);
            week += (weekTarget - week) * (1 - Math.Exp(-passed / 70));
            if (Math.Abs(weekTarget - week) < .01 && weekTarget == Math.Round(weekTarget)) FinishScroll();
            else ShowWeek();
        }

        void FinishScroll()
        {
            CompositionTarget.Rendering -= ScrollFrame;
            scrolling = false;
            Days.IsHitTestVisible = true;
            week = weekTarget = Math.Round(weekTarget);
            if (wheeling)
            {
                wheeling = false;
                month = Weeks.MonthAt((int)week, Settings.Current.FirstDay);
                store.EnsureRange(month);
            }
            RefreshDays();
        }

        /// <summary>Moves the rows, and refills them only when another week reaches the top or the month changes.</summary>
        void ShowWeek()
        {
            var shown = wheeling ? Weeks.MonthAt((int)Math.Round(week), Settings.Current.FirstDay) : month;
            if ((int)Math.Floor(week) != topWeek || shown != month) { month = shown; RefreshDays(); }
            else DaysOffset.Y = (topWeek - week) * RowHeight;
        }

        void RefreshDays()
        {
            var culture = CultureInfo.CurrentCulture;
            int first = Settings.Current.FirstDay;
            for (int i = 0; i < 7; i++)
            {
                var name = culture.DateTimeFormat.ShortestDayNames[(first + i) % 7];
                ((TextBlock)WeekDays.Children[i]).Text = Fmt.Capital(name.Length > 2 ? name.Substring(0, 2) : name);
            }
            topWeek = (int)Math.Floor(week);
            DaysOffset.Y = (topWeek - week) * RowHeight;
            var start = Weeks.Start(topWeek, first);
            for (int i = 0; i < cells.Count; i++)
            {
                var cell = cells[i];
                var day = cell.Date = start.AddDays(i);
                var events = store.On(day);
                cell.Number = day.Day.ToString();
                cell.InMonth = day.Month == month.Month;
                cell.Today = day == today;
                cell.Selected = day == selected;
                cell.Dots = events.Select(store.ColorOf).Distinct().Take(3).Select(Theme.Brush).ToArray();
                cell.Label = day.ToString("D") + (events.Count == 0 ? "" : ", " + events.Count + (events.Count == 1 ? " event" : " events"));
                cell.Refresh();
            }
            if (Picker.Visibility != Visibility.Visible) MonthTitle.Content = Fmt.Capital(month.ToString("MMMM yyyy"));
            TodayButton.Visibility = month == FirstOf(today) && selected == today && weekTarget == Weeks.Of(month, first) ? Visibility.Collapsed : Visibility.Visible;
        }

        void DayClick(object sender, RoutedEventArgs e)
        {
            var day = ((DayCell)((FrameworkElement)sender).DataContext).Date;
            if (Editing) SetEditDate(day);
            else if (!Importing || ImportAdd.IsEnabled) ShowPane(AgendaView, false);
            Select(day, true);
        }

        void DayDoubleClick(object sender, MouseButtonEventArgs e) { if (!Editing) BeginEdit(null); }
        void TodayClick(object sender, RoutedEventArgs e) { GoToToday(); if (Editing) SetEditDate(today); }
        void PreviousClick(object sender, RoutedEventArgs e) { Page(-1); }
        void NextClick(object sender, RoutedEventArgs e) { Page(1); }
        void CalendarWheel(object sender, MouseWheelEventArgs e) 
        {
            e.Handled = true;
            if (Picker.Visibility == Visibility.Visible) { Page(e.Delta > 0 ? -1 : 1); return; }
            int first = Settings.Current.FirstDay;
            weekTarget = Math.Max(0, Math.Min(Weeks.Of(Weeks.Last, first), weekTarget - e.Delta / 120.0 * WeeksPerNotch));
            wheeling = true;
            lastWheel = scrollWatch.Elapsed.TotalMilliseconds;
            if (SystemParameters.ClientAreaAnimation) StartScroll(); else FinishScroll();
        }

        void Page(int step)
        {
            if (Picker.Visibility != Visibility.Visible) { GoToMonth(month.AddMonths(step), true); return; }
            int year = pickerAnchor.Year + step * (pickingYear ? 12 : 1);
            if (year < 1900 || year > 2200) return;
            pickerAnchor = new DateTime(year, 1, 1);
            FillPicker();
        }

        void MonthTitleClick(object sender, RoutedEventArgs e)
        {
            if (Picker.Visibility != Visibility.Visible) { pickerAnchor = month; pickingYear = false; }
            else if (!pickingYear) { pickingYear = true; pickerAnchor = pickerAnchor.AddYears(-5); }
            else { ClosePicker(); RefreshDays(); return; }
            FillPicker();
            MonthView.Visibility = Visibility.Collapsed;
            Picker.Visibility = Visibility.Visible;
            if (SystemParameters.ClientAreaAnimation) Picker.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        }

        void FillPicker()
        {
            Picker.ItemsSource = Enumerable.Range(0, 12).Select(i => {
                var date = pickingYear ? new DateTime(pickerAnchor.Year + i, 1, 1) : new DateTime(pickerAnchor.Year, i + 1, 1);
                return new PickCell {
                    Date = date, Text = Fmt.Capital(date.ToString(pickingYear ? "yyyy" : "MMM")),
                    Current = pickingYear ? date.Year == today.Year : date == FirstOf(today)
                };
            }).ToList();
            MonthTitle.Content = pickingYear ? pickerAnchor.Year + " – " + (pickerAnchor.Year + 11) : pickerAnchor.Year.ToString();
        }

        void PickClick(object sender, RoutedEventArgs e)
        {
            var date = ((PickCell)((FrameworkElement)sender).DataContext).Date;
            if (pickingYear) { pickingYear = false; pickerAnchor = date; FillPicker(); }
            else GoToMonth(date, true);
        }

        void ClosePicker()
        {
            Picker.Visibility = Visibility.Collapsed;
            MonthView.Visibility = Visibility.Visible;
        }

        // ---- Agenda

        void ShowPane(FrameworkElement pane, bool animate = true)
        {
            bool wasSearching = Searching;
            foreach (var view in new FrameworkElement[] { AgendaView, DetailView, SearchView, ImportView, EditorView })
                view.Visibility = view == pane ? Visibility.Visible : Visibility.Collapsed;
            if (wasSearching != Searching)
            {
                CollapseButton.Visibility = Searching ? Visibility.Hidden : Visibility.Visible;
                if (open) AnimateLayout();
            }
            if (animate && SystemParameters.ClientAreaAnimation)
                pane.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        }

        AgendaItem ItemFor(CalEvent ev, DateTime day, bool withDay)
        {
            var now = DateTime.Now;
            bool ongoing = ev.IsOngoing(now) && day == today;
            var item = new AgendaItem {
                Event = ev, Title = ev.Title, Bar = Theme.Brush(store.ColorOf(ev)), Ongoing = ongoing,
                Time = (withDay ? Fmt.Relative(day) + ", " : "") + (withDay && ev.AllDay ? "all day" : Fmt.Range(ev, day)),
                Location = string.IsNullOrWhiteSpace(ev.Location) || ev.Location == ev.JoinUrl ? null : ev.Location.Trim().Replace("\n", ", "),
                JoinTip = ev.JoinUrl == null || ev.EffectiveEnd < now ? null : "Join with " + Text.MeetingName(ev.JoinUrl),
                Fade = ev.EffectiveEnd <= now ? .55 : 1
            };
            if (ongoing) item.Status = "  Now, " + Span(ev.End - now) + " left";
            else if (!ev.AllDay && ev.Start > now && ev.Start - now <= TimeSpan.FromMinutes(60)) item.Status = "  In " + Span(ev.Start - now);
            item.Label = ev.Title + ", " + item.Time + item.Status;
            return item;
        }

        static string Span(TimeSpan span)
        {
            int minutes = (int)Math.Ceiling(span.TotalMinutes);
            return minutes < 60 ? minutes + " min" : minutes / 60 + " h" + (minutes % 60 == 0 ? "" : " " + minutes % 60 + " min");
        }

        void RefreshAgenda()
        {
            AgendaTitle.Text = Fmt.Relative(selected);
            var items = store.On(selected).Select(ev => (object)ItemFor(ev, selected, false)).ToList();
            bool empty = items.Count == 0;
            if (selected == today)
            {
                var upcoming = Enumerable.Range(1, 7).Select(i => today.AddDays(i))
                    .SelectMany(day => store.On(day).Where(ev => ev.Start.Date == day).Select(ev => (object)ItemFor(ev, day, true))).Take(4).ToList();
                if (upcoming.Count > 0) items.Add(new AgendaHeading { Text = "Upcoming" });
                items.AddRange(upcoming);
            }
            Agenda.ItemsSource = items;
            bool connected = store.Demo || store.Vault.Accounts.Count + store.Vault.Feeds.Count > 0;
            EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Text = connected || selected != today ? "Nothing planned" : "Connect a calendar to see your day";
            ConnectButton.Visibility = connected || selected != today ? Visibility.Collapsed : Visibility.Visible;
        }

        static AgendaItem ItemOf(object sender) { return (AgendaItem)((FrameworkElement)sender).DataContext; }

        void JoinEvent(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            OpenWeb(ItemOf(sender).Event.JoinUrl);
        }

        void OpenEvent(object sender, RoutedEventArgs e)
        {
            var ev = ItemOf(sender).Event;
            fromSearch = Searching;
            if (fromSearch) Select(ev.Start.Date, false);
            ShowDetail(ev);
        }

        // ---- Search

        readonly DispatcherTimer searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        bool fromSearch;

        void SearchClick(object sender, RoutedEventArgs e) { OpenSearch(true); }
        void SearchCloseClick(object sender, RoutedEventArgs e) { ShowPane(AgendaView); }

        void OpenSearch(bool clear)
        {
            // Never drop an event being typed or a file being added.
            if (Editing || (Importing && !ImportAdd.IsEnabled)) return;
            if (clear && !Searching) SearchBox.Text = "";
            RefreshSearch();
            if (!Searching) ShowPane(SearchView);
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { SearchBox.Focus(); if (clear) SearchBox.SelectAll(); }));
        }

        void SearchChanged(object sender, TextChangedEventArgs e) { searchDelay.Stop(); searchDelay.Start(); }

        void RefreshSearch()
        {
            const int most = 50;
            searchDelay.Stop();
            var now = DateTime.Now;
            var found = store.Search(SearchBox.Text);
            var coming = found.Where(ev => ev.EffectiveEnd > now).ToList();
            var past = found.Where(ev => ev.EffectiveEnd <= now).Reverse().ToList();
            var items = new List<object>();
            if (coming.Count > 0) items.Add(new AgendaHeading { Text = "Upcoming" });
            items.AddRange(coming.Take(most).Select(ev => ItemFor(ev, ev.Start.Date, true)));
            if (past.Count > 0) items.Add(new AgendaHeading { Text = "Earlier" });
            items.AddRange(past.Take(most).Select(ev => ItemFor(ev, ev.Start.Date, true)));
            SearchResults.ItemsSource = items;
            var range = store.From.ToString("MMMM yyyy") + " to " + store.To.AddDays(-1).ToString("MMMM yyyy");
            SearchNote.Text = SearchBox.Text.Trim() == "" ? "Search by title, place, description or calendar, from " + range + "."
                : found.Count == 0 ? "No events found from " + range + "."
                : coming.Count > most || past.Count > most ? "Showing the nearest of " + found.Count + " events. Add a word to narrow it down." : Count(found.Count);
        }

        public void ShowEvent(CalEvent ev)
        {
            OpenFlyout();
            if (Editing) return;
            fromSearch = false;
            Select(ev.Start.Date < today ? today : ev.Start.Date, false);
            ShowDetail(ev);
        }

        public void OpenWeb(string url)
        {
            Edge.Open(url);
            if (!Settings.Current.Pinned && !HoldOpen) CloseFlyout();
        }

        void RefreshSync()
        {
            var tip = store.Syncing ? "Syncing" : store.LastSync == null ? "Sync now" : "Synced at " + Fmt.Time(store.LastSync.Value);
            SyncButton.ToolTip = tip;
            StatusText.Text = store.Error ?? "";
            StatusText.Visibility = store.Error == null ? Visibility.Collapsed : Visibility.Visible;
            var rotate = (RotateTransform)SyncIcon.RenderTransform;
            if (store.Syncing && open && SystemParameters.ClientAreaAnimation)
                rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever });
            else rotate.BeginAnimation(RotateTransform.AngleProperty, null);
        }

        void SyncClick(object sender, RoutedEventArgs e) { store.SyncInBackground(); }

        // ---- Details

        void AddDetail(string glyph, string text, bool primary = false)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var row = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
            var icon = new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 14, Text = glyph, Width = 26, TextAlignment = TextAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            var body = new TextBox {
                Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                MinHeight = 0, Padding = new Thickness(0), FontSize = 13, Template = (ControlTemplate)FindResource("PlainText")
            };
            body.SetResourceReference(ForegroundProperty, primary ? "TextPrimary" : "TextSecondary");
            row.Children.Add(icon);
            row.Children.Add(body);
            Detail.Children.Add(row);
        }

        void ShowDetail(CalEvent ev)
        {
            detail = ev;
            confirmDelete = false;
            DetailError.Visibility = Visibility.Collapsed;
            Detail.Children.Clear();
            var title = new DockPanel();
            title.Children.Add(new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 3, 12, 2), Background = Theme.Brush(store.ColorOf(ev)) });
            title.Children.Add(new TextBlock { Text = ev.Title, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, FontFamily = (FontFamily)FindResource("DisplayFont") });
            Detail.Children.Add(title);
            AddDetail("\uE823", Fmt.FullRange(ev), true);
            if (ev.JoinUrl != null)
            {
                var join = new Button { Content = "Join with " + Text.MeetingName(ev.JoinUrl), Style = (Style)FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(26, 10, 0, 3) };
                join.Click += (s, e) => OpenWeb(ev.JoinUrl);
                Detail.Children.Add(join);
            }
            AddDetail("\uE707", ev.Location == ev.JoinUrl ? null : ev.Location);
            AddDetail("\uE8EE", ev.Recurring ? (ev.Locked ? "Repeats" : "Repeats. Changes here affect only this occurrence.") : null);
            AddDetail("\uEA8F", string.Join(", ", store.RemindersOf(ev).OrderBy(m => m).Select(Text.Reminder)));
            AddDetail("\uE716", GuestNote(ev));
            var calendar = store.CalendarOf(ev);
            AddDetail("\uE787", calendar == null ? null : calendar.Name + (ev.Locked ? " (read-only)" : ""));
            AddDetail("\uE8E4", Text.Plain(ev.Description));
            EditButton.Visibility = DeleteButton.Visibility = ev.Locked ? Visibility.Collapsed : Visibility.Visible;
            WebButton.Visibility = calendar != null && (ev.HtmlLink != null || IsGoogle(calendar)) ? Visibility.Visible : Visibility.Collapsed;
            UpdateDeleteButton();
            ShowPane(DetailView);
        }

        string GuestNote(CalEvent ev)
        {
            if (!ev.HasGuests) return null;
            var calendar = store.CalendarOf(ev);
            if (ev.Locked || calendar == null) return "Has guests";
            return calendar.Source == "microsoft" ? "Has guests. Outlook emails them about changes." : "Has guests. Calio doesn't email them about changes.";
        }

        bool IsGoogle(CalendarInfo calendar)
        {
            if (calendar.Source == "google") return true;
            var feed = store.Vault.Feeds.FirstOrDefault(f => f.Id == calendar.Id);
            return feed != null && feed.Url.StartsWith("https://calendar.google.com/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>More details opens the service's own page: for a new event that only works with Google.</summary>
        void UpdateMore()
        {
            var calendar = CalendarBox.SelectedItem as CalendarInfo;
            bool show = original != null ? original.HtmlLink != null
                : calendar != null && (calendar.Source == "google" || store.Demo || (calendar.Source == "local" && store.Calendars.Any(IsGoogle)));
            MoreButton.Visibility = show ? Visibility.Visible : Visibility.Hidden;
        }

        void UpdateDeleteButton()
        {
            DeleteButton.Content = confirmDelete ? (object)"Delete event?" : new TextBlock { Style = (Style)FindResource("Icon"), FontSize = 14, Text = "\uE74D" };
            DeleteButton.SetResourceReference(ForegroundProperty, confirmDelete ? "Danger" : "TextPrimary");
        }

        void BackClick(object sender, RoutedEventArgs e) { LeaveDetail(); }

        void LeaveDetail() { if (fromSearch) OpenSearch(false); else ShowPane(AgendaView); }
        void EditClick(object sender, RoutedEventArgs e) { BeginEdit(detail); }

        void WebClick(object sender, RoutedEventArgs e)
        {
            OpenWeb(detail.HtmlLink ?? GoogleUrl("r/day/" + detail.Start.ToString("yyyy/M/d", CultureInfo.InvariantCulture), null));
        }

        async void DeleteClick(object sender, RoutedEventArgs e)
        {
            if (!confirmDelete) { confirmDelete = true; UpdateDeleteButton(); return; }
            DeleteButton.IsEnabled = false;
            try { await store.DeleteEventAsync(detail); LeaveDetail(); }
            catch (FriendlyException error)
            {
                DetailError.Text = error.Message;
                DetailError.Visibility = Visibility.Visible;
                confirmDelete = false;
                UpdateDeleteButton();
            }
            finally { DeleteButton.IsEnabled = true; }
        }

        // ---- Editor

        class ReminderChoice
        {
            public string Name;
            public bool Default;
            public List<int> Minutes = new List<int>();
            public override string ToString() { return Name; }
        }

        void NewClick(object sender, RoutedEventArgs e) { BeginEdit(null); }

        void BeginEdit(CalEvent ev)
        {
            original = ev;
            EditorTitle.Text = ev == null ? "New event" : ev.Recurring ? "Edit this occurrence" : "Edit event";
            EditorError.Visibility = Visibility.Collapsed;
            if (ev == null)
            {
                var hour = selected == today ? DateTime.Now.Hour + 1 : 9;
                editStart = selected.AddHours(Math.Min(hour, 23));
                editEnd = editStart.AddHours(1);
            }
            else
            {
                editStart = ev.Start;
                editEnd = ev.AllDay ? ev.LastDay : ev.End;
            }
            TitleBox.Text = ev == null ? "" : ev.Title;
            LocationBox.Text = ev == null ? "" : ev.Location ?? "";
            DescriptionBox.Text = ev == null ? "" : Text.Plain(ev.Description);
            AllDayBox.IsChecked = ev != null && ev.AllDay;

            var calendar = ev == null ? null : store.CalendarOf(ev);
            var choices = store.Calendars.Where(c => c.Writable && (calendar == null || c.Id == calendar.Id
                || (!ev.Recurring && (c.Source == "google" || c.Source == "local") && c.Source == calendar.Source && c.Account == calendar.Account))).ToList();
            CalendarBox.ItemsSource = choices;
            CalendarBox.SelectedItem = calendar ?? choices.FirstOrDefault(c => c.Id == Settings.Current.LastCalendar) ?? choices.FirstOrDefault();
            CalendarBox.IsEnabled = choices.Count > 1;

            var reminders = new List<ReminderChoice> {
                new ReminderChoice { Name = "Default reminder", Default = true }, new ReminderChoice { Name = "No reminder" }
            };
            reminders.AddRange(new[] { 0, 5, 10, 15, 30, 60, 1440 }.Select(m => new ReminderChoice { Name = Text.Reminder(m), Minutes = { m } }));
            if (ev != null && !ev.UseDefaultReminders && !reminders.Any(r => !r.Default && r.Minutes.SequenceEqual(ev.Reminders)))
                reminders.Add(new ReminderChoice { Name = string.Join(", ", ev.Reminders.Select(Text.Reminder)), Minutes = ev.Reminders.ToList() });
            ReminderBox.ItemsSource = reminders;
            ReminderBox.SelectedItem = ev == null ? reminders[4] : reminders.First(r => ev.UseDefaultReminders ? r.Default : !r.Default && r.Minutes.SequenceEqual(ev.Reminders));

            var times = Enumerable.Range(0, 48).Select(i => Fmt.Time(DateTime.Today.AddMinutes(i * 30))).ToList();
            StartTime.ItemsSource = times;
            EndTime.ItemsSource = times;
            dateTarget = StartDate;
            ShowEditDates();
            UpdateMore();
            // On short screens the form needs the calendar's space.
            editorCollapsed = collapsed || MaxHeightDip < HeaderHeight + CalendarHeight + EditorHeight - 20;
            ShowPane(EditorView);
            AnimateLayout();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { TitleBox.Focus(); TitleBox.SelectAll(); }));
        }

        void ShowEditDates()
        {
            StartDate.Content = Fmt.ShortDay(editStart);
            EndDate.Content = Fmt.ShortDay(editEnd);
            StartTime.Text = Fmt.Time(editStart);
            EndTime.Text = Fmt.Time(editEnd);
            bool allDay = AllDayBox.IsChecked == true;
            StartTime.Visibility = EndTime.Visibility = allDay ? Visibility.Collapsed : Visibility.Visible;
            foreach (var button in new[] { StartDate, EndDate })
                button.SetResourceReference(BorderBrushProperty, button == dateTarget ? "Accent" : "ControlStroke");
        }

        /// <summary>Reads typed times into editStart and editEnd. Keeps the length when only the start moved.</summary>
        bool ReadTimes(bool evenIfAllDay = false)
        {
            if (AllDayBox.IsChecked == true && !evenIfAllDay) return true;
            TimeSpan start, end;
            if (!Text.TryTime(StartTime.Text, out start) || !Text.TryTime(EndTime.Text, out end)) return false;
            var length = editEnd - editStart;
            bool endTyped = end != editEnd.TimeOfDay;
            bool startMoved = start != editStart.TimeOfDay;
            editStart = editStart.Date + start;
            editEnd = startMoved && !endTyped ? editStart + length : editEnd.Date + end;
            return true;
        }

        void SetEditDate(DateTime day)
        {
            ReadTimes();
            if (dateTarget == EndDate) editEnd = day + editEnd.TimeOfDay;
            else
            {
                var length = editEnd - editStart;
                editStart = day + editStart.TimeOfDay;
                editEnd = editStart + length;
            }
            ShowEditDates();
        }

        void DateTargetClick(object sender, RoutedEventArgs e)
        {
            ReadTimes();
            dateTarget = (Button)sender;
            ShowEditDates();
            Select(dateTarget == EndDate ? editEnd : editStart, true);
            if (editorCollapsed) { editorCollapsed = false; AnimateLayout(); }
        }

        void EndEdit()
        {
            ShowPane(AgendaView);
            AnimateLayout();
        }

        void CancelClick(object sender, RoutedEventArgs e)
        {
            if (original != null) { ShowDetail(original); AnimateLayout(); }
            else EndEdit();
        }

        void EditorFail(string message)
        {
            EditorError.Text = message;
            EditorError.Visibility = Visibility.Visible;
        }

        async void SaveClick(object sender, RoutedEventArgs e) { await SaveEvent(); }

        async System.Threading.Tasks.Task SaveEvent()
        {
            if (!SaveButton.IsEnabled) return;
            if (!ReadTimes()) { EditorFail("Enter times like 9:30 or 14:00."); return; }
            bool allDay = AllDayBox.IsChecked == true;
            var start = allDay ? editStart.Date : editStart;
            var end = allDay ? editEnd.Date.AddDays(1) : editEnd;
            ShowEditDates();
            if (end < start || (allDay && end == start)) { EditorFail("The end needs to be after the start."); return; }
            var ev = original == null ? new CalEvent() : original.Clone();
            var calendar = (CalendarInfo)CalendarBox.SelectedItem;
            var reminder = (ReminderChoice)ReminderBox.SelectedItem;
            ev.CalendarId = calendar.Id;
            ev.Title = TitleBox.Text.Trim() == "" ? "(No title)" : TitleBox.Text.Trim();
            ev.Start = start;
            ev.End = end;
            ev.AllDay = allDay;
            ev.UseDefaultReminders = reminder.Default;
            ev.Reminders = reminder.Default ? new List<int>() : reminder.Minutes.ToList();
            if (original == null || LocationBox.Text != (original.Location ?? "")) ev.Location = LocationBox.Text.Trim();
            // Leave formatted Google descriptions untouched unless the text was actually edited.
            if (original == null || DescriptionBox.Text != Text.Plain(original.Description)) ev.Description = DescriptionBox.Text.Trim();
            if (calendar.Source == "local") ev.JoinUrl = Text.FindMeeting(ev.Location, ev.Description);
            SaveButton.IsEnabled = false;
            SaveButton.Content = "Saving";
            try
            {
                await store.SaveEventAsync(ev, original);
                Settings.Current.LastCalendar = calendar.Id;
                Settings.Current.Save();
                EndEdit();
                Select(start, false);
            }
            catch (FriendlyException error) { EditorFail(error.Message); }
            finally
            {
                SaveButton.IsEnabled = true;
                SaveButton.Content = "Save";
            }
        }

        string GoogleUrl(string path, Dictionary<string, string> query)
        {
            query = query ?? new Dictionary<string, string>();
            var account = store.Vault.Accounts.Where(a => a.Source == "google").Select(a => a.Email).FirstOrDefault();
            if (account != null) query["authuser"] = account;
            return "https://calendar.google.com/calendar/" + path + (query.Count == 0 ? "" : "?" + string.Join("&", query.Select(q => q.Key + "=" + Uri.EscapeDataString(q.Value))));
        }

        void MoreClick(object sender, RoutedEventArgs e)
        {
            if (original != null && original.HtmlLink != null) { OpenWeb(original.HtmlLink); return; }
            if (!ReadTimes()) { EditorFail("Enter times like 9:30 or 14:00."); return; }
            bool allDay = AllDayBox.IsChecked == true;
            const string stamp = "yyyyMMdd'T'HHmmss'Z'";
            var dates = allDay ? editStart.ToString("yyyyMMdd") + "/" + editEnd.AddDays(1).ToString("yyyyMMdd")
                : editStart.ToUniversalTime().ToString(stamp, CultureInfo.InvariantCulture) + "/" + editEnd.ToUniversalTime().ToString(stamp, CultureInfo.InvariantCulture);
            OpenWeb(GoogleUrl("r/eventedit", new Dictionary<string, string> {
                {"text", TitleBox.Text}, {"dates", dates}, {"location", LocationBox.Text}, {"details", DescriptionBox.Text}
            }));
            EndEdit();
        }

        // ---- Importing a calendar file

        List<CalEvent> importing;
        bool imported;

        void ImportFileClick(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Calendar file (*.ics)|*.ics", Title = "Choose a calendar file" };
            HoldOpen = true;
            try { if (dialog.ShowDialog(this) == true) ShowImport(dialog.FileName); }
            finally { HoldOpen = false; }
        }

        void ShowImport(string path)
        {
            const int maxBytes = 5000000, maxEvents = 500;
            importing = new List<CalEvent>();
            imported = false;
            int repeating = 0;
            string problem = null;
            try
            {
                if (new System.IO.FileInfo(path).Length > maxBytes) throw new FriendlyException("That file is too large to import.");
                importing = ICal.ReadFile(System.IO.File.ReadAllText(path), out repeating);
                if (importing.Count > maxEvents) { importing.Clear(); throw new FriendlyException("That file has more than " + maxEvents + " events, too many to import."); }
            }
            catch (FriendlyException error) { problem = error.Message; }
            catch (System.IO.IOException error) { problem = error.Message; }
            catch (UnauthorizedAccessException error) { problem = error.Message; }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { problem = "That file couldn't be read."; }

            ImportTitle.Text = "Import " + Count(importing.Count);
            ImportList.ItemsSource = importing.Select(ev => new AgendaItem {
                Title = ev.Title, Time = Fmt.ShortDay(ev.Start) + (ev.Start.Year == today.Year ? "" : " " + ev.Start.Year) + ", " + Fmt.Range(ev, ev.Start.Date)
            }).ToList();
            var choices = store.Calendars.Where(c => c.Writable).ToList();
            ImportCalendar.ItemsSource = choices;
            ImportCalendar.SelectedItem = choices.FirstOrDefault(c => c.Online && c.Id == Settings.Current.LastCalendar) ?? choices.FirstOrDefault(c => c.Online) ?? choices.FirstOrDefault();
            ImportCalendar.IsEnabled = choices.Count > 1;
            ImportCalendar.Visibility = ImportCancel.Visibility = Visibility.Visible;
            ImportAdd.Content = "Add";
            ImportAdd.IsEnabled = true;
            ImportAdd.Visibility = importing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var note = repeating == 0 ? null : Count(repeating) + (repeating == 1 ? " repeats" : " repeat") + " and can't be imported by Calio.";
            ImportSay(problem ?? note ?? (importing.Count == 0 ? "There are no events in that file." : null), problem != null);
            ShowPane(ImportView);
        }

        static string Count(int events) { return events + (events == 1 ? " event" : " events"); }

        void ImportSay(string message, bool bad)
        {
            ImportMessage.Text = message ?? "";
            ImportMessage.SetResourceReference(TextBlock.ForegroundProperty, bad ? "Danger" : "TextSecondary");
            ImportMessage.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        }

        void ImportCancelClick(object sender, RoutedEventArgs e) { ShowPane(AgendaView); }

        async void ImportAddClick(object sender, RoutedEventArgs e)
        {
            if (imported) { ShowPane(AgendaView); Select(importing[0].Start.Date, true); return; }
            var calendar = (CalendarInfo)ImportCalendar.SelectedItem;
            int total = importing.Count;
            ImportAdd.IsEnabled = ImportCancel.IsEnabled = ImportCalendar.IsEnabled = false;
            ImportSay("Adding to " + calendar.Name + "…", false);
            try
            {
                int added = await store.ImportAsync(importing, calendar, done => ImportSay("Adding " + done + " of " + total + "…", false));
                imported = true;
                ImportSay(added == total ? "Added " + Count(added) + " to " + calendar.Name + "."
                    : added == 0 ? "Already in " + calendar.Name + ". Nothing was added."
                    : "Added " + Count(added) + " to " + calendar.Name + ". " + (total - added) + " already there.", false);
                ImportAdd.Content = "Done";
                ImportCalendar.Visibility = ImportCancel.Visibility = Visibility.Collapsed;
            }
            catch (FriendlyException error) { ImportSay(error.Message, true); }
            finally
            {
                ImportAdd.IsEnabled = ImportCancel.IsEnabled = true;
                ImportCalendar.IsEnabled = ImportCalendar.Items.Count > 1;
            }
        }

        // ---- Settings and keyboard

        void SettingsClick(object sender, RoutedEventArgs e) { ShowSettings(true); }

        public void ShowSettings(bool show)
        {
            if (show) SettingsPage.Refresh();
            MainView.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            SettingsPage.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!open) return;
            double from = currentHeight;
            double to = show ? Math.Min(MaxHeightDip, HeaderHeight + CalendarHeight + AgendaHeight) : TargetHeight();
            if (from != to) Run(SystemParameters.ClientAreaAnimation ? 180 : 1, t => { currentHeight = from + (to - from) * t; Place(currentHeight, 0); });
            if (SystemParameters.ClientAreaAnimation)
                (show ? (UIElement)SettingsPage : MainView).BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        }

        protected override async void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Handled || SettingsPage.CapturingHotkey) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (StartTime.IsDropDownOpen || EndTime.IsDropDownOpen || CalendarBox.IsDropDownOpen || ReminderBox.IsDropDownOpen || ImportCalendar.IsDropDownOpen) return;
            if (key == Key.Escape)
            {
                e.Handled = true;
                if (SettingsPage.Visibility == Visibility.Visible) ShowSettings(false);
                else if (Editing) CancelClick(null, null);
                else if (Searching) ShowPane(AgendaView);
                else if (Importing) { if (ImportAdd.IsEnabled) ShowPane(AgendaView); }
                else if (Picker.Visibility == Visibility.Visible) { ClosePicker(); RefreshDays(); }
                else CloseFlyout();
                return;
            }
            if (SettingsPage.Visibility == Visibility.Visible) return;
            if (key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; OpenSearch(true); return; }
            if (Searching)
            {
                if (key != Key.Enter || !SearchBox.IsKeyboardFocused) return;
                e.Handled = true;
                RefreshSearch();
                var first = SearchResults.Items.OfType<AgendaItem>().FirstOrDefault();
                if (first != null) { fromSearch = true; Select(first.Event.Start.Date, false); ShowDetail(first.Event); }
                return;
            }
            if (Editing)
            {
                if (key == Key.Enter && (Keyboard.Modifiers == ModifierKeys.Control || (Keyboard.Modifiers == ModifierKeys.None && TitleBox.IsKeyboardFocused)))
                {
                    e.Handled = true;
                    await SaveEvent();
                }
                return;
            }
            if (Importing) return;
            if (Keyboard.Modifiers != ModifierKeys.None || Picker.Visibility == Visibility.Visible) return;
            int days = key == Key.Left ? -1 : key == Key.Right ? 1 : key == Key.Up ? -7 : key == Key.Down ? 7 : 0;
            if (days != 0) { ShowPane(AgendaView, false); Select(selected.AddDays(days), true); }
            else if (key == Key.PageUp) Page(-1);
            else if (key == Key.PageDown) Page(1);
            else if (key == Key.Home) GoToToday();
            else if (key == Key.N) BeginEdit(null);
            else return;
            e.Handled = true;
        }
    }
}
