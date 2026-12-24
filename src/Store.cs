using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Calio
{
    public class Feed
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Url { get; set; }
        public string Color { get; set; }
    }

    class Vault
    {
        public string ClientId { get; set; }
        public string ClientSecret { get; set; }
        public string MicrosoftClientId { get; set; }
        public List<Account> Accounts { get; set; }
        public List<Feed> Feeds { get; set; }
        public Vault() { Accounts = new List<Account>(); Feeds = new List<Feed>(); }
    }

    /// <summary>Holds calendars and events. All state is touched on the UI thread only.</summary>
    class Store
    {
        static readonly string[] FeedColors = { "#33B679", "#F4511E", "#8E24AA", "#039BE5", "#F6BF26" };
        const int MaxFeedBytes = 32000000;

        readonly GoogleClient google = new GoogleClient();
        readonly OutlookClient outlook = new OutlookClient();
        readonly CalDavClient calDav = new CalDavClient();
        readonly HttpClient http = new HttpClient(new HttpClientHandler {
            AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        }) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = MaxFeedBytes };
        readonly Dictionary<string, List<CalEvent>> events = new Dictionary<string, List<CalEvent>>();
        readonly Dictionary<string, string> feedText = new Dictionary<string, string>();
        Dictionary<DateTime, List<CalEvent>> index = new Dictionary<DateTime, List<CalEvent>>();
        Task running;
        bool again;

        public Vault Vault = new Vault();
        public List<CalendarInfo> Calendars = new List<CalendarInfo>();
        public DateTime From, To;
        public DateTime? LastSync;
        public string Error;
        public bool Demo;
        public bool Syncing { get { return running != null; } }
        public GoogleClient Google { get { return google; } }
        public OutlookClient Outlook { get { return outlook; } }
        public event Action Changed = delegate { };

        public Store()
        {
            var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            From = month.AddMonths(-3);
            To = month.AddMonths(13);
            google.TokenChanged += SaveVault;
            outlook.TokenChanged += SaveVault;
        }

        public void Load()
        {
            var vault = Files.ReadSecret("accounts.bin");
            if (vault != null) Guarded(() => Vault = Json.Read<Vault>(vault) ?? Vault);
            else ImportOldLink();
            google.ClientId = Vault.ClientId;
            google.ClientSecret = Vault.ClientSecret;
            outlook.ClientId = string.IsNullOrEmpty(Vault.MicrosoftClientId) ? OutlookClient.BuiltInClientId : Vault.MicrosoftClientId;

            var local = Files.ReadSecret("local.bin");
            events[CalendarInfo.LocalId] = new List<CalEvent>();
            if (local != null) Guarded(() => events[CalendarInfo.LocalId] = Json.Read(local).Dicts("events").Select(CalEvent.FromDict).ToList());

            var cache = Files.ReadSecret("cache.bin");
            if (cache != null) Guarded(() => {
                var data = Json.Read(cache);
                Calendars = Json.Read<List<CalendarInfo>>(data.Str("calendars"));
                foreach (var group in data.Dicts("events").Select(CalEvent.FromDict).GroupBy(e => e.CalendarId))
                    events[group.Key] = group.ToList();
                foreach (var feed in data.Dicts("feeds")) feedText[feed.Str("id")] = feed.Str("text");
                foreach (var feed in feedText)
                    events[feed.Key] = ICal.Expand(feed.Value, feed.Key, From, To);
            });
            RebuildCalendars();
        }

        /// <summary>A damaged file must not stop Calio from starting; the next sync replaces the cache.</summary>
        static void Guarded(Action load)
        {
            try { load(); }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine("Skipped unreadable data: " + e.GetType().Name); }
        }

        /// <summary>Carries over the feed saved by the original Python app, Dayline.</summary>
        void ImportOldLink()
        {
            var url = Files.ReadSecret("calendar.bin");
            if (url == null || NormaliseFeed(url) == null) return;
            Vault.Feeds.Add(new Feed { Id = "ical:" + Guid.NewGuid().ToString("N"), Name = "Google Calendar", Url = url, Color = FeedColors[0] });
            SaveVault();
        }

        void SaveVault() { if (!Demo) Files.WriteSecret("accounts.bin", Json.Write(Vault)); }

        void SaveLocal()
        {
            if (!Demo) Files.WriteSecret("local.bin", Json.Write(new Dictionary<string, object> { { "events", events[CalendarInfo.LocalId].Select(e => e.ToDict()).ToList() } }));
        }

        async Task SaveCacheAsync()
        {
            if (Demo) return;
            var calendars = Calendars.ToList();
            var online = Calendars.Where(c => c.Online && events.ContainsKey(c.Id)).SelectMany(c => events[c.Id]).ToList();
            var feeds = feedText.ToList();
            await Task.Run(() => Files.WriteSecret("cache.bin", Json.Write(new Dictionary<string, object> {
                {"calendars", Json.Write(calendars)}, {"events", online.Select(e => e.ToDict()).ToList()},
                {"feeds", feeds.Select(f => new Dictionary<string, object> { {"id", f.Key}, {"text", f.Value} }).ToList()}
            })));
        }

        void RebuildCalendars(IEnumerable<CalendarInfo> online = null)
        {
            var keys = Vault.Accounts.Select(a => a.Key).ToList();
            var list = (online ?? Calendars.Where(c => c.Online && keys.Contains(c.Account))).ToList();
            list.AddRange(Vault.Feeds.Select(f => new CalendarInfo { Id = f.Id, Name = f.Name, Color = f.Color, Source = "ical" }));
            list.Add(new CalendarInfo { Id = CalendarInfo.LocalId, Name = "On this PC", Color = "#7986CB", Source = "local", Writable = true });
            Calendars = list;
            foreach (var id in events.Keys.Where(k => list.All(c => c.Id != k)).ToList()) events.Remove(id);
            Reindex();
        }

        public void Reindex()
        {
            const int maxEntries = 500000;
            int entries = 0;
            var next = new Dictionary<DateTime, List<CalEvent>>();
            foreach (var calendar in Calendars.Where(IsVisible))
            {
                List<CalEvent> list;
                if (!events.TryGetValue(calendar.Id, out list)) continue;
                foreach (var ev in list)
                {
                    var last = ev.LastDay < To ? ev.LastDay : To;
                    for (var day = ev.Start.Date > From ? ev.Start.Date : From; day <= last && entries < maxEntries; day = day.AddDays(1), entries++)
                    {
                        List<CalEvent> bucket;
                        if (!next.TryGetValue(day, out bucket)) next[day] = bucket = new List<CalEvent>();
                        bucket.Add(ev);
                    }
                }
            }
            foreach (var bucket in next.Values)
                bucket.Sort((a, b) => {
                    int order = b.AllDay.CompareTo(a.AllDay);
                    if (order == 0) order = a.Start.CompareTo(b.Start);
                    return order != 0 ? order : string.Compare(a.Title, b.Title, StringComparison.CurrentCulture);
                });
            index = next;
            Changed();
        }

        public bool IsVisible(CalendarInfo calendar) { return !Settings.Current.Hidden.Contains(calendar.Id); }

        public void SetVisible(CalendarInfo calendar, bool visible)
        {
            Settings.Current.Hidden.Remove(calendar.Id);
            if (!visible) Settings.Current.Hidden.Add(calendar.Id);
            Settings.Current.Save();
            Reindex();
            if (visible && !events.ContainsKey(calendar.Id)) SyncInBackground();
        }

        public List<CalEvent> On(DateTime day)
        {
            List<CalEvent> list;
            return index.TryGetValue(day.Date, out list) ? list : new List<CalEvent>();
        }

        /// <summary>Visible events containing every word, in the title, place, description or calendar name. Accents and case don't matter.</summary>
        public List<CalEvent> Search(string query)
        {
            var words = (query ?? "").Replace('\u2019', '\'').Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return new List<CalEvent>();
            var compare = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
            const System.Globalization.CompareOptions loose = System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;
            Func<string, string, bool> has = (text, word) => !string.IsNullOrEmpty(text) && compare.IndexOf(text.Replace('\u2019', '\''), word, loose) >= 0;
            var found = new List<CalEvent>();
            foreach (var calendar in Calendars.Where(IsVisible))
            {
                List<CalEvent> list;
                if (!events.TryGetValue(calendar.Id, out list)) continue;
                var rest = words.Where(w => !has(calendar.Name, w)).ToList();
                found.AddRange(list.Where(ev => rest.All(w => has(ev.Title, w) || has(ev.Location, w) || has(Text.Plain(ev.Description), w))));
            }
            return found.OrderBy(e => e.Start).ToList();
        }

        public CalendarInfo CalendarOf(CalEvent ev) { return Calendars.FirstOrDefault(c => c.Id == ev.CalendarId); }

        public string ColorOf(CalEvent ev)
        {
            var calendar = CalendarOf(ev);
            return ev.Color ?? (calendar == null ? "#7986CB" : calendar.Color);
        }

        public IEnumerable<int> RemindersOf(CalEvent ev)
        {
            var calendar = CalendarOf(ev);
            return ev.UseDefaultReminders && calendar != null ? calendar.DefaultReminders : ev.Reminders;
        }

        /// <summary>Events with a reminder that fell due after one check and by the next.</summary>
        public List<CalEvent> DueReminders(DateTime since, DateTime now)
        {
            // Google allows reminders up to four weeks ahead.
            return Enumerable.Range(0, 29).SelectMany(i => On(now.Date.AddDays(i))).Distinct()
                .Where(e => e.EffectiveEnd > now && RemindersOf(e).Any(m => e.Start.AddMinutes(-m) > since && e.Start.AddMinutes(-m) <= now)).ToList();
        }

        /// <summary>Loads months outside the cached window when the user browses that far.</summary>
        public void EnsureRange(DateTime month)
        {
            var from = month.AddMonths(-1);
            var to = month.AddMonths(2);
            if (from >= From && to <= To) return;
            if (from < From) From = from.AddMonths(-3);
            if (to > To) To = to.AddMonths(3);
            SyncInBackground();
        }

        public async void SyncInBackground()
        {
            try { await SyncAsync(); }
            catch (Exception e) { Error = Describe(e); Changed(); }
        }

        public async Task SyncAsync()
        {
            if (Demo) { LastSync = DateTime.Now; Reindex(); return; }
            again = running != null;
            if (running != null) { await running; return; }
            var done = new TaskCompletionSource<bool>();
            running = done.Task;
            Changed();
            try
            {
                do
                {
                    again = false;
                    await SyncOnce();
                } while (again);
            }
            finally
            {
                running = null;
                done.SetResult(true);
                Changed();
            }
        }

        async Task SyncOnce()
        {
            string error = null;
            var from = From;
            var to = To;
            foreach (var account in Vault.Accounts.ToList())
            {
                try
                {
                    if (account.NeedsSignIn) throw new FriendlyException(ProviderOf(account).NameOf(account) + " sign-in expired. Sign in again in Settings.");
                    var calendars = await ProviderOf(account).GetCalendarsAsync(account);
                    if (!Vault.Accounts.Contains(account)) continue;
                    RebuildCalendars(Vault.Accounts.SelectMany(a => a == account ? calendars : Calendars.Where(c => c.Online && c.Account == a.Key)).ToList());
                    foreach (var calendar in calendars.Where(IsVisible))
                    {
                        var fresh = await ProviderOf(account).GetEventsAsync(account, calendar, from, to);
                        if (again || !Vault.Accounts.Contains(account)) break;
                        events[calendar.Id] = fresh;
                    }
                }
                catch (Exception e) { error = Describe(e); }
            }
            foreach (var feed in Vault.Feeds.ToList())
            {
                try
                {
                    var text = await DownloadFeed(feed.Url);
                    var list = await Task.Run(() => ICal.Expand(text, feed.Id, from, to));
                    if (!Vault.Feeds.Contains(feed)) continue;
                    feedText[feed.Id] = text;
                    events[feed.Id] = list;
                }
                catch (Exception e) { error = feed.Name + ": " + Describe(e); }
            }
            Error = error;
            if (error == null) LastSync = DateTime.Now;
            Reindex();
            await SaveCacheAsync();
        }

        static string Describe(Exception e)
        {
            if (e is FriendlyException) return e.Message;
            if (e is HttpRequestException || e is TaskCanceledException || e is WebException) return "You're offline. Showing saved events.";
            if (e is FormatException) return "This calendar contains data Calio can't read.";
            return e.Message;
        }

        // ---- Accounts

        public Provider ProviderOf(Account account)
        {
            return account.Source == "microsoft" ? outlook : account.Source == "caldav" ? (Provider)calDav : google;
        }

        public void SetOutlookClient(string id)
        {
            outlook.ClientId = Vault.MicrosoftClientId = id.Trim();
            SaveVault();
        }

        public async Task ConnectCalDavAsync(string server, string user, string password)
        {
            Account account;
            try { account = await calDav.ConnectAsync(server, user, password); }
            catch (HttpRequestException) { throw new FriendlyException("Couldn't reach that server. Check the address and your connection."); }
            catch (TaskCanceledException) { throw new FriendlyException("The server took too long to respond."); }
            AddAccount(account);
        }

        void AddAccount(Account account)
        {
            Vault.Accounts.RemoveAll(a => a.Key == account.Key);
            Vault.Accounts.Add(account);
            SaveVault();
            // New events should now go to the connected calendar rather than stay on this PC.
            if (Settings.Current.LastCalendar == CalendarInfo.LocalId) { Settings.Current.LastCalendar = null; Settings.Current.Save(); }
            SyncInBackground();
        }

        public void SetClient(string id, string secret)
        {
            google.ClientId = Vault.ClientId = id.Trim();
            google.ClientSecret = Vault.ClientSecret = secret.Trim();
            SaveVault();
        }

        public async Task SignInAsync(OAuthProvider provider, CancellationToken cancel) { AddAccount(await provider.SignInAsync(cancel)); }

        public async Task SignOutAsync(Account account)
        {
            Vault.Accounts.Remove(account);
            SaveVault();
            RebuildCalendars();
            await SaveCacheAsync();
            try { await ProviderOf(account).RevokeAsync(account); }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
        }

        // ---- iCal feeds

        internal static string NormaliseFeed(string url)
        {
            url = (url ?? "").Trim();
            if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url.Substring(9);
            Uri uri;
            return Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.Scheme == "https" ? uri.AbsoluteUri : null;
        }

        async Task<string> DownloadFeed(string url)
        {
            for (int hop = 0; hop < 5; hop++)
                using (var response = await http.GetAsync(url))
                {
                    int status = (int)response.StatusCode;
                    if (status >= 300 && status < 400 && response.Headers.Location != null)
                    {
                        url = NormaliseFeed(new Uri(new Uri(url), response.Headers.Location).AbsoluteUri);
                        if (url == null) throw new FriendlyException("The calendar address redirects somewhere insecure.");
                        continue;
                    }
                    if (!response.IsSuccessStatusCode) throw new FriendlyException("The calendar address returned error " + status + ".");
                    var text = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync());
                    if (!ICal.LooksValid(text)) throw new FriendlyException("That address isn't an iCal calendar.");
                    return text;
                }
            throw new FriendlyException("The calendar address redirects too many times.");
        }

        public async Task AddFeedAsync(string input)
        {
            var url = NormaliseFeed(input);
            if (url == null) throw new FriendlyException("Paste an https:// iCal address.");
            if (Vault.Feeds.Any(f => f.Url == url)) throw new FriendlyException("That calendar is already added.");
            string text;
            try { text = await DownloadFeed(url); }
            catch (HttpRequestException) { throw new FriendlyException("Couldn't reach that address. Check the link and your connection."); }
            catch (TaskCanceledException) { throw new FriendlyException("The calendar took too long to respond."); }
            Vault.Feeds.Add(new Feed {
                Id = "ical:" + Guid.NewGuid().ToString("N"), Url = url,
                Name = ICal.CalendarName(text) ?? "iCal calendar", Color = FeedColors[Vault.Feeds.Count % FeedColors.Length]
            });
            SaveVault();
            RebuildCalendars();
            SyncInBackground();
        }

        public async Task RemoveFeedAsync(string id)
        {
            Vault.Feeds.RemoveAll(f => f.Id == id);
            feedText.Remove(id);
            SaveVault();
            RebuildCalendars();
            await SaveCacheAsync();
        }

        // ---- Editing

        public async Task<CalEvent> SaveEventAsync(CalEvent ev, CalEvent original)
        {
            var calendar = Calendars.First(c => c.Id == ev.CalendarId);
            CalEvent saved = ev;
            if (calendar.Online)
            {
                var account = Vault.Accounts.First(a => a.Key == calendar.Account);
                try { saved = await ProviderOf(account).SaveAsync(account, calendar, ev, original, original == null ? null : CalendarOf(original)); }
                catch (FriendlyException e)
                {
                    if (e.Status == 412 || e.Status == 404 || e.Status == 410) SyncInBackground();
                    throw;
                }
                catch (HttpRequestException) { throw new FriendlyException("You're offline. The event wasn't saved."); }
                catch (TaskCanceledException) { throw new FriendlyException(ProviderOf(account).NameOf(account) + " took too long to respond. Check the event before retrying."); }
            }
            else if (original == null) saved.Id = Guid.NewGuid().ToString("N");
            if (original != null) RemoveFromList(original);
            List<CalEvent> list;
            if (!events.TryGetValue(calendar.Id, out list)) events[calendar.Id] = list = new List<CalEvent>();
            list.Add(saved);
            ForgetVersion(saved);
            await AfterWrite(calendar);
            return saved;
        }

        /// <summary>Saves the events that aren't in the calendar yet and returns how many that was. Safe to repeat after a failure.</summary>
        public async Task<int> ImportAsync(List<CalEvent> list, CalendarInfo calendar, Action<int> progress)
        {
            if (list.Count == 0) return 0;
            List<CalEvent> existing;
            if (calendar.Online)
            {
                // Asked fresh: the saved copy may be old or not reach these dates.
                var account = Vault.Accounts.First(a => a.Key == calendar.Account);
                try { existing = await ProviderOf(account).GetEventsAsync(account, calendar, list.Min(e => e.Start).AddDays(-1), list.Max(e => e.EffectiveEnd).AddDays(1)); }
                catch (HttpRequestException) { throw new FriendlyException("You're offline. Nothing was added."); }
                catch (TaskCanceledException) { throw new FriendlyException(ProviderOf(account).NameOf(account) + " took too long to respond. Nothing was added."); }
            }
            else if (!events.TryGetValue(calendar.Id, out existing)) existing = new List<CalEvent>();
            Func<CalEvent, string> key = e => e.Start.Ticks + "|" + e.End.Ticks + "|" + e.AllDay + "|" + e.Title;
            var seen = new HashSet<string>(existing.Select(key));
            int added = 0, done = 0;
            foreach (var item in list)
            {
                if (seen.Add(key(item)))
                {
                    var ev = item.Clone();
                    ev.CalendarId = calendar.Id;
                    try { await SaveEventAsync(ev, null); }
                    catch (FriendlyException e) { throw new FriendlyException("Added " + added + " of " + list.Count + ". " + e.Message, e.Status); }
                    added++;
                }
                progress(++done);
            }
            return added;
        }

        public async Task DeleteEventAsync(CalEvent ev)
        {
            var calendar = Calendars.First(c => c.Id == ev.CalendarId);
            if (calendar.Online)
            {
                var account = Vault.Accounts.First(a => a.Key == calendar.Account);
                try { await ProviderOf(account).DeleteAsync(account, calendar, ev); }
                catch (FriendlyException e)
                {
                    if (e.Status == 412) SyncInBackground();
                    if (e.Status != 404 && e.Status != 410) throw;
                }
                catch (HttpRequestException) { throw new FriendlyException("You're offline. The event wasn't deleted."); }
                catch (TaskCanceledException) { throw new FriendlyException(ProviderOf(account).NameOf(account) + " took too long to respond."); }
            }
            RemoveFromList(ev);
            ForgetVersion(ev);
            await AfterWrite(calendar);
        }

        /// <summary>On CalDAV a whole series is one file, so changing one occurrence outdates the version of the others.</summary>
        void ForgetVersion(CalEvent ev)
        {
            if (ev.Href == null || !ev.Recurring) return;
            foreach (var other in events[ev.CalendarId].Where(e => e.Href == ev.Href)) other.ETag = null;
        }

        void RemoveFromList(CalEvent ev)
        {
            List<CalEvent> list;
            if (events.TryGetValue(ev.CalendarId, out list)) list.RemoveAll(e => e.Id == ev.Id);
        }

        async Task AfterWrite(CalendarInfo calendar)
        {
            // A sync already in flight may hold data from before this write, so make it run once more.
            if (Syncing) again = true;
            Reindex();
            if (calendar.Source == "local") SaveLocal();
            else await SaveCacheAsync();
        }

        // ---- Demo data (--demo): nothing is read from or written to disk

        public void LoadDemo()
        {
            Demo = true;
            Calendars = new List<CalendarInfo> {
                new CalendarInfo { Id = "work", Name = "Work", Color = "#4C9FFF", Source = "local", Writable = true },
                new CalendarInfo { Id = "personal", Name = "Personal", Color = "#33B679", Source = "local", Writable = true },
                new CalendarInfo { Id = "family", Name = "Family", Color = "#F4884B", Source = "local", Writable = true }
            };
            var today = DateTime.Today;
            var now = DateTime.Now;
            var live = now.Date.AddHours(Math.Min(now.Hour, 22));
            Action<string, string, DateTime, double, string, string, string> add = (cal, title, start, hours, where, join, about) => {
                List<CalEvent> list;
                if (!events.TryGetValue(cal, out list)) events[cal] = list = new List<CalEvent>();
                list.Add(new CalEvent {
                    Id = Guid.NewGuid().ToString("N"), CalendarId = cal, Title = title, Start = start, End = start.AddHours(hours),
                    AllDay = hours >= 24, Location = where, JoinUrl = join, Description = about, Reminders = { 10 }
                });
            };
            add("family", "Lina visiting", today.AddDays(-1), 72, null, null, null);
            add("work", "Morning meeting", today.AddHours(9), 1, null, "https://meet.google.com/abc-defg-hij", null);
            add("work", "Project review", live, 1.5, "Room 4B", "https://teams.microsoft.com/l/meetup-join/demo",
                "Walk through the Q4 results and agree on the scope for January.\n\n• Budget\n• Hiring plan\n• Release dates");
            add("personal", "Dinner", today.AddHours(22.5), 1, "Le Jardin, 32 Souk El Jeld", null, null);
            add("work", "Design sync", today.AddDays(1).AddHours(11), .5, null, "https://zoom.us/j/123456789", null);
            add("family", "Holiday", today.AddDays(2), 24, null, null, null);
            foreach (var offset in new[] { -20, -16, -13, -9, -6, -2, 5, 7, 8, 12 })
            {
                add("work", "Team stand-up", today.AddDays(offset).AddHours(9.5), .25, null, null, null);
                if (offset % 2 == 0) add("personal", "Gym", today.AddDays(offset).AddHours(18), 1, null, null, null);
            }
            Reindex();
        }
    }
}
