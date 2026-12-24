using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Calio
{
    public partial class SettingsView : UserControl
    {
        class Option
        {
            public string Name;
            public object Value;
            public override string ToString() { return Name; }
        }

        Flyout flyout;
        Store store;
        bool loading, editingClient;
        string form;
        CancellationTokenSource signIn;

        public static event Action Applied = delegate { };
        public bool CapturingHotkey { get { return HotkeyBox.IsKeyboardFocused; } }

        public SettingsView() { InitializeComponent(); }

        internal void Attach(Flyout owner, Store data)
        {
            flyout = owner;
            store = data;
            loading = true;
            BuildChooser();
            Bind(ThemeBox, () => Settings.Current.Theme, v => Settings.Current.Theme = (string)v, "Use system", "System", "Light", "Light", "Dark", "Dark");
            Bind(BackdropBox, () => Settings.Current.Backdrop, v => Settings.Current.Backdrop = (string)v, "Strong (Acrylic)", "Acrylic", "Soft (Mica)", "Mica", "Off", "Off");
            Bind(FirstDayBox, () => Settings.Current.FirstDay, v => Settings.Current.FirstDay = (int)v, "Monday", 1, "Sunday", 0, "Saturday", 6);
            Bind(SyncBox, () => Settings.Current.SyncMinutes, v => Settings.Current.SyncMinutes = (int)v,
                "Every 5 min", 5, "Every 15 min", 15, "Every 30 min", 30, "Every hour", 60, "Manually", 0);
            Bind(Use24, () => Settings.Current.Use24Hour, v => Settings.Current.Use24Hour = v);
            Bind(Seconds, () => Settings.Current.ShowSeconds, v => Settings.Current.ShowSeconds = v);
            Bind(Notify, () => Settings.Current.Notifications, v => Settings.Current.Notifications = v);
            Bind(PinBox, () => Settings.Current.Pinned, v => Settings.Current.Pinned = v);
            Bind(ClockBox, () => Settings.Current.ClockClick, v => Settings.Current.ClockClick = v);
            Bind(TrayBox, () => !Settings.Current.TrayIcon ? "Off" : TrayIcon.NextToClock ? "Clock" : "Menu", v => {
                Settings.Current.TrayIcon = (string)v != "Off";
                if (Settings.Current.TrayIcon && !store.Demo) TrayIcon.NextToClock = (string)v == "Clock";
            }, "Next to the clock", "Clock", "In the ^ menu", "Menu", "Off", "Off");
            Bind(TrayStyleBox, () => Settings.Current.TrayStyle == "Outline" || Settings.Current.TrayStyle == "Page" ? Settings.Current.TrayStyle : "Tile", v => Settings.Current.TrayStyle = (string)v, "Color date", "Tile", "Outline", "Outline", "Calendar page", "Page");
            OnToggle(StartupBox, on => { if (!store.Demo) Startup.Enabled = on; });
            OpacitySlider.ValueChanged += (s, e) => { if (!loading) { Settings.Current.Opacity = (int)OpacitySlider.Value; Commit(); } };
            About.Text = "Calio " + typeof(SettingsView).Assembly.GetName().Version.ToString(2) + ". No ads, no telemetry. Your calendar data stays on this PC, encrypted for your Windows account.";
            store.Changed += () => { if (IsVisible) RefreshCalendars(); };
            loading = false;
        }

        void Bind(ComboBox box, Func<object> get, Action<object> set, params object[] pairs)
        {
            var options = Enumerable.Range(0, pairs.Length / 2).Select(i => new Option { Name = (string)pairs[i * 2], Value = pairs[i * 2 + 1] }).ToList();
            box.ItemsSource = options;
            box.Tag = new Action(() => box.SelectedItem = options.FirstOrDefault(o => o.Value.Equals(get())));
            box.SelectionChanged += (s, e) => { if (!loading && box.SelectedItem != null) { set(((Option)box.SelectedItem).Value); Commit(); } };
        }

        /// <summary>Checked events rather than Click, so switches also work when toggled by assistive technology.</summary>
        void OnToggle(CheckBox box, Action<bool> changed)
        {
            RoutedEventHandler handler = (s, e) => { if (!loading) changed(box.IsChecked == true); };
            box.Checked += handler;
            box.Unchecked += handler;
        }

        void Bind(CheckBox box, Func<bool> get, Action<bool> set)
        {
            box.Tag = new Action(() => box.IsChecked = get());
            OnToggle(box, on => { set(on); Commit(); });
        }

        void Commit()
        {
            Settings.Current.Save();
            OpacityRow.IsEnabled = Settings.Current.Backdrop != "Off";
            OpacityRow.Opacity = OpacityRow.IsEnabled ? 1 : .5;
            ShowTrayOptions();
            flyout.ApplySettings();
            Applied();
        }

        void ShowTrayOptions()
        {
            Show(TrayStyleRow, Settings.Current.TrayIcon);
            Show(TrayNote, !Settings.Current.TrayIcon);
        }

        public void Refresh()
        {
            loading = true;
            foreach (var box in new Control[] { ThemeBox, BackdropBox, FirstDayBox, SyncBox, Use24, Seconds, Notify, PinBox, ClockBox, TrayBox, TrayStyleBox }) ((Action)box.Tag)();
            ShowTrayOptions();
            OpacitySlider.Value = Settings.Current.Opacity;
            StartupBox.IsChecked = Startup.Enabled;
            HotkeyBox.Text = Settings.Current.Hotkey ?? "";
            loading = false;
            Scroll.ScrollToTop();
            RefreshAccents();
            if (signIn == null) SetForm(store.Vault.Accounts.Count == 0 && store.Vault.Feeds.Count == 0 ? "" : null);
            RefreshCalendars();
        }

        void BackClick(object sender, RoutedEventArgs e) { flyout.ShowSettings(false); }

        static void Say(TextBlock target, string message, bool error = false)
        {
            target.Text = message ?? "";
            target.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            target.SetResourceReference(TextBlock.ForegroundProperty, error ? "Danger" : "TextSecondary");
        }

        // ---- Accounts

        void RefreshAccounts()
        {
            Accounts.Children.Clear();
            foreach (var account in store.Vault.Accounts.ToList())
            {
                var current = account;
                var row = new DockPanel { MinHeight = 34 };
                var remove = new Button { Content = "Sign out", Style = (Style)FindResource("Subtle"), VerticalAlignment = VerticalAlignment.Center };
                remove.Click += async (s, e) => { remove.IsEnabled = false; await store.SignOutAsync(current); RefreshAccounts(); RefreshCalendars(); };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(new TextBlock { Text = account.Email + (account.NeedsSignIn ? " (sign in again)" : ""), ToolTip = store.ProviderOf(account).NameOf(account) + ": " + account.Email, VerticalAlignment = VerticalAlignment.Center });
                Accounts.Children.Add(row);
            }
            AddAccountButton.Content = form == null ? "Add account" : "Cancel";
            bool busy = signIn != null;
            AddAccountButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            Show(Chooser, form == "");
            Show(FormHead, !string.IsNullOrEmpty(form) && !busy);
            Show(GoogleForm, form == "google");
            Show(OutlookForm, form == "outlook");
            Show(CalDavForm, form == "icloud" || form == "caldav");
            Show(FeedForm, form == "ical");
            var kind = Kinds.FirstOrDefault(k => (string)k.Value == form);
            FormTitle.Text = kind == null ? "" : kind.Name;

            bool setup = !store.Google.Configured || editingClient;
            Show(ClientPanel, setup);
            Show(SignInRow, !setup);
            SignInButton.Content = busy ? "Cancel sign-in" : "Sign in with Google";
            bool outlookSetup = !store.Outlook.Configured || editingClient;
            Show(OutlookClientPanel, outlookSetup);
            Show(OutlookSignInRow, !outlookSetup);
            OutlookSignInButton.Content = busy ? "Cancel sign-in" : "Sign in with Microsoft";

            bool apple = form == "icloud";
            CalDavNote.Text = apple
                ? "Use an app-specific password from your Apple Account, not your normal password. Apple requires two-factor authentication for this."
                : "For Nextcloud, Fastmail and other CalDAV services. If your provider offers app passwords, use one.";
            Show(DavServer, !apple);
            Show(AppleButton, apple);
            DavUser.Tag = apple ? "Apple Account email" : "User name";
            DavHint.Text = apple ? "App-specific password" : "Password";
            AutomationProperties.SetName(DavUser, (string)DavUser.Tag);
            AutomationProperties.SetName(DavPassword, DavHint.Text);
        }

        static readonly Option[] Kinds = {
            new Option { Name = "Google Calendar", Value = "google" }, new Option { Name = "Outlook or Microsoft 365", Value = "outlook" },
            new Option { Name = "iCloud", Value = "icloud" }, new Option { Name = "Other (CalDAV)", Value = "caldav" },
            new Option { Name = "iCal link (read-only)", Value = "ical" }
        };

        static void Show(UIElement element, bool show) { element.Visibility = show ? Visibility.Visible : Visibility.Collapsed; }

        void BuildChooser()
        {
            foreach (var kind in Kinds)
            {
                var value = (string)kind.Value;
                var button = new Button { Content = kind.Name, Style = (Style)FindResource("Subtle"), Height = 34, HorizontalContentAlignment = HorizontalAlignment.Left };
                button.Click += (s, e) => SetForm(value);
                Chooser.Children.Add(button);
            }
        }

        /// <summary>null shows only the accounts, "" the list of account types, anything else that type's form.</summary>
        void SetForm(string value)
        {
            form = value;
            editingClient = false;
            DavPassword.Password = ClientSecret.Password = FeedUrl.Password = "";
            Say(AccountMessage, null);
            RefreshAccounts();
        }

        void AddAccountClick(object sender, RoutedEventArgs e) { SetForm(form == null ? "" : null); }
        void FormBackClick(object sender, RoutedEventArgs e) { SetForm(""); }

        void Connected(string message)
        {
            SetForm(null);
            Say(AccountMessage, message);
            RefreshCalendars();
        }

        void SecretChanged(object sender, RoutedEventArgs e)
        {
            Show(SecretHint, ClientSecret.Password == "");
            Show(FeedHint, FeedUrl.Password == "");
            Show(DavHint, DavPassword.Password == "");
        }

        void SaveClientClick(object sender, RoutedEventArgs e) { SaveClient(ClientId.Text, ClientSecret.Password); }

        void SaveClient(string id, string secret)
        {
            if (!(id ?? "").Trim().EndsWith(".apps.googleusercontent.com") || string.IsNullOrWhiteSpace(secret))
            {
                Say(AccountMessage, "The client ID ends in .apps.googleusercontent.com, and the secret can't be empty.", true);
                return;
            }
            store.SetClient(id, secret);
            ClientId.Text = "";
            SetForm("google");
            Say(AccountMessage, "Key saved. You can sign in now.");
        }

        void ImportClick(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Google client file (*.json)|*.json", Title = "Choose the JSON file from Google Cloud" };
            flyout.HoldOpen = true;
            try
            {
                if (dialog.ShowDialog(flyout) != true) return;
                var json = Json.Read(File.ReadAllText(dialog.FileName)).Dict("installed");
                if (json == null) Say(AccountMessage, "That file isn't a desktop app key. In Google Cloud, choose the application type Desktop app.", true);
                else SaveClient(json.Str("client_id"), json.Str("client_secret"));
            }
            catch (ArgumentException) { Say(AccountMessage, "That file couldn't be read as JSON.", true); }
            catch (IOException error) { Say(AccountMessage, error.Message, true); }
            finally { flyout.HoldOpen = false; }
        }

        void ChangeClientClick(object sender, RoutedEventArgs e) { editingClient = true; RefreshAccounts(); }

        void OpenGuide(string file)
        {
            var guide = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, file);
            if (File.Exists(guide)) System.Diagnostics.Process.Start(System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe"), "\"" + guide + "\"");
        }

        void GuideClick(object sender, RoutedEventArgs e)
        {
            OpenGuide("Google Calendar setup.md");
            flyout.OpenWeb("https://console.cloud.google.com/auth/overview/personal");
        }

        void OutlookGuideClick(object sender, RoutedEventArgs e)
        {
            OpenGuide("Outlook and iCloud setup.md");
            flyout.OpenWeb("https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade");
        }

        void SaveOutlookClick(object sender, RoutedEventArgs e)
        {
            Guid id;
            if (!Guid.TryParse(OutlookId.Text.Trim(), out id)) { Say(AccountMessage, "The application ID looks like 00000000-0000-0000-0000-000000000000.", true); return; }
            store.SetOutlookClient(id.ToString());
            OutlookId.Text = "";
            SetForm("outlook");
            Say(AccountMessage, "ID saved. You can sign in now.");
        }

        void GoogleSignInClick(object sender, RoutedEventArgs e) { SignIn(store.Google, "Google"); }
        void OutlookSignInClick(object sender, RoutedEventArgs e) { SignIn(store.Outlook, "Microsoft"); }

        async void SignIn(OAuthProvider provider, string company)
        {
            if (signIn != null) { signIn.Cancel(); return; }
            signIn = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            RefreshAccounts();
            Say(AccountMessage, "Finish signing in using Microsoft Edge.");
            string failure = null;
            flyout.HoldOpen = true;
            try { await store.SignInAsync(provider, signIn.Token); }
            catch (Exception error) { failure = error is System.Net.Http.HttpRequestException ? "Couldn't reach " + company + ". Check your connection." : error.Message; }
            flyout.HoldOpen = false;
            signIn = null;
            if (failure == null) Connected("Connected. New events can now go to this account.");
            else { RefreshAccounts(); Say(AccountMessage, failure, true); }
            flyout.OpenFlyout();
        }

        void AppleClick(object sender, RoutedEventArgs e) { flyout.OpenWeb("https://account.apple.com/account/manage"); }
        void DavKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter && DavButton.IsEnabled) DavClick(null, null); }

        async void DavClick(object sender, RoutedEventArgs e)
        {
            DavButton.IsEnabled = false;
            Say(AccountMessage, "Connecting");
            string failure = null;
            try { await store.ConnectCalDavAsync(form == "icloud" ? CalDavClient.ICloud : DavServer.Text, DavUser.Text, DavPassword.Password); }
            catch (FriendlyException error) { failure = error.Message; }
            finally { DavButton.IsEnabled = true; }
            if (failure != null) { Say(AccountMessage, failure, true); return; }
            DavServer.Text = DavUser.Text = "";
            Connected("Connected. New events can now go to this account.");
        }

        // ---- Feeds and calendars

        void FeedKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) AddFeedClick(null, null); }

        async void AddFeedClick(object sender, RoutedEventArgs e)
        {
            AddFeedButton.IsEnabled = false;
            Say(AccountMessage, "Checking the link");
            try
            {
                await store.AddFeedAsync(FeedUrl.Password);
                Connected("Calendar added.");
            }
            catch (FriendlyException error) { Say(AccountMessage, error.Message, true); }
            finally { AddFeedButton.IsEnabled = true; }
            RefreshCalendars();
        }

        void RefreshCalendars()
        {
            CalendarList.Children.Clear();
            foreach (var calendar in store.Calendars)
            {
                var current = calendar;
                var row = new DockPanel();
                if (calendar.Source == "ical")
                {
                    var remove = new Button { Content = "\uE74D", Style = (Style)FindResource("IconButton"), Height = 28 };
                    AutomationProperties.SetName(remove, "Remove " + calendar.Name);
                    remove.Click += async (s, e) => { await store.RemoveFeedAsync(current.Id); RefreshCalendars(); };
                    DockPanel.SetDock(remove, Dock.Right);
                    row.Children.Add(remove);
                }
                var box = new CheckBox { Content = new TextBlock { Text = calendar.Name }, IsChecked = store.IsVisible(calendar), Background = Theme.Brush(calendar.Color), Style = (Style)FindResource("ColorCheck") };
                AutomationProperties.SetName(box, calendar.Name);
                OnToggle(box, on => store.SetVisible(current, on));
                row.Children.Add(box);
                CalendarList.Children.Add(row);
            }
        }

        // ---- Accent

        void RefreshAccents()
        {
            AccentList.Children.Clear();
            foreach (var color in new[] { (string)null }.Concat(Theme.Accents))
            {
                var value = color;
                bool active = (Settings.Current.Accent ?? "") == (value ?? "");
                var face = new Grid { Width = 26, Height = 26 };
                var fill = new Ellipse { Margin = new Thickness(3) };
                if (value == null)
                {
                    fill.SetResourceReference(Shape.StrokeProperty, "ControlEdge");
                    face.Children.Add(fill);
                    face.Children.Add(new TextBlock { Text = "A", FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                }
                else { fill.Fill = Theme.Brush(value); face.Children.Add(fill); }
                if (active)
                {
                    var ring = new Ellipse { StrokeThickness = 1.5 };
                    ring.SetResourceReference(Shape.StrokeProperty, "TextPrimary");
                    face.Children.Add(ring);
                }
                var button = new Button { Content = face, Style = (Style)FindResource("Subtle"), Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 6), ToolTip = value ?? "Windows accent color" };
                AutomationProperties.SetName(button, value == null ? "Windows accent color" : "Accent " + value);
                button.Click += (s, e) => { Settings.Current.Accent = value; Commit(); RefreshAccents(); };
                AccentList.Children.Add(button);
            }
        }

        // ---- Shortcut

        void HotkeyFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            Native.UnregisterHotKey(flyout.Handle, 1);
            HotkeyBox.Text = "";
            HotkeyBox.Tag = "Press keys";
        }

        void HotkeyBlur(object sender, KeyboardFocusChangedEventArgs e)
        {
            HotkeyBox.Tag = "None";
            HotkeyBox.Text = Settings.Current.Hotkey ?? "";
            Applied();
        }

        void HotkeyKey(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab) return;
            e.Handled = true;
            if (new[] { Key.LeftCtrl, Key.RightCtrl, Key.LeftAlt, Key.RightAlt, Key.LeftShift, Key.RightShift, Key.LWin, Key.RWin }.Contains(key)) return;
            if (key == Key.Escape) { Scroll.Focusable = true; Scroll.Focus(); Scroll.Focusable = false; return; }
            if (key == Key.Back || key == Key.Delete) { SetHotkey(""); return; }
            var modifiers = Keyboard.Modifiers;
            if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) modifiers |= ModifierKeys.Windows;
            if ((modifiers & ~ModifierKeys.Shift) == 0) { Say(HotkeyMessage, "Include Ctrl, Alt or Win.", true); return; }
            SetHotkey(Hotkey.Format(modifiers, key));
        }

        void SetHotkey(string text)
        {
            if (!Hotkey.Register(flyout.Handle, text)) { Say(HotkeyMessage, text + " is already used by Windows or another app.", true); return; }
            Settings.Current.Hotkey = text;
            Settings.Current.Save();
            HotkeyBox.Text = text;
            Say(HotkeyMessage, text == "" ? "Shortcut turned off." : "Shortcut saved.");
        }
    }
}
