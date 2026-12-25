using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Calio;

static partial class Tests
{
    static int failures;

    static void Check(string name, object actual, object expected)
    {
        bool ok = Equals(actual, expected);
        if (!ok) failures++;
        Console.WriteLine((ok ? "ok    " : "FAIL  ") + name + (ok ? "" : "\n      got      " + actual + "\n      expected " + expected));
    }

    static string Feed(string body) { return "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + body.Replace("\n", "\r\n") + "\r\nEND:VCALENDAR\r\n"; }

    static string Dates(string rule, string start, DateTime from, DateTime to, string extra = "")
    {
        var text = Feed("BEGIN:VEVENT\nUID:x\nSUMMARY:T\nDTSTART:" + start + "\nDURATION:PT1H\n" + (rule == "" ? "" : "RRULE:" + rule + "\n") + extra + "END:VEVENT");
        return string.Join(" ", ICal.Expand(text, "c", from, to).OrderBy(e => e.Start).Select(e => e.Start.ToString("yyMMdd")));
    }

    static void Calendar()
    {
        bool starts = true, months = true, aligned = true;
        for (int first = 0; first < 7; first++)
            for (var m = Weeks.First; m <= Weeks.Last; m = m.AddMonths(1))
            {
                int week = Weeks.Of(m, first);
                var start = Weeks.Start(week, first);
                starts &= (int)start.DayOfWeek == first;
                aligned &= start <= m && m < start.AddDays(7) && Weeks.Of(start, first) == week && Weeks.Of(start.AddDays(6), first) == week;
                months &= Weeks.MonthAt(week, first) == m;
            }
        Check("weeks: start on the chosen day", starts, true);
        Check("weeks: hold their own days", aligned, true);
        Check("weeks: month at the top is the one shown", months, true);
        Check("weeks: scrolling on brings the next month", Weeks.MonthAt(Weeks.Of(new DateTime(2026, 12, 1), 1) + 2, 1), new DateTime(2027, 1, 1));
        var y = new DateTime(2026, 1, 1);
        var end = new DateTime(2027, 1, 1);
        Check("daily count exdate", Dates("FREQ=DAILY;COUNT=3", "20261210T120000", y, end, "EXDATE:20261211T120000\n"), "261210 261212");
        Check("weekly byday interval", Dates("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,WE;COUNT=4", "20261207T090000", y, end), "261207 261209 261221 261223");
        Check("monthly last friday", Dates("FREQ=MONTHLY;BYDAY=-1FR;COUNT=3", "20260130T090000", y, end), "260130 260227 260327");
        Check("monthly 31st skips", Dates("FREQ=MONTHLY;COUNT=3", "20260131T090000", y, end), "260131 260331 260531");
        Check("monthly last weekday", Dates("FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1;COUNT=2", "20260130T090000", y, end), "260130 260227");
        Check("yearly nth day", Dates("FREQ=YEARLY;BYMONTH=11;BYDAY=4TH", "20241128T090000", y, end), "261126");
        Check("leap day", Dates("FREQ=YEARLY", "20240229T090000", y, new DateTime(2029, 1, 1)), "280229");
        Check("until is inclusive", Dates("FREQ=DAILY;UNTIL=20261212T120000", "20261210T120000", y, end), "261210 261211 261212");
        Check("old endless series", Dates("FREQ=DAILY", "20100101T080000", new DateTime(2026, 12, 23), new DateTime(2026, 12, 25)), "261223 261224");
        Check("rdate", Dates("", "20261201T080000", y, end, "RDATE:20261205T080000\n"), "261201 261205");

        var moved = Feed("BEGIN:VEVENT\nUID:a\nSUMMARY:Series\nDTSTART;TZID=Europe/Paris:20261207T100000\nDTEND;TZID=Europe/Paris:20261207T110000\nRRULE:FREQ=WEEKLY;COUNT=3\nEND:VEVENT\n"
            + "BEGIN:VEVENT\nUID:a\nSUMMARY:Moved\nRECURRENCE-ID;TZID=Europe/Paris:20261214T100000\nDTSTART;TZID=Europe/Paris:20261215T150000\nDTEND;TZID=Europe/Paris:20261215T160000\nEND:VEVENT\n"
            + "BEGIN:VEVENT\nUID:a\nSTATUS:CANCELLED\nRECURRENCE-ID;TZID=Europe/Paris:20261221T100000\nDTSTART;TZID=Europe/Paris:20261221T100000\nEND:VEVENT");
        var list = ICal.Expand(moved, "c", y, end).OrderBy(e => e.Start).ToList();
        Check("moved and cancelled occurrences", string.Join(",", list.Select(e => e.Title)), "Series,Moved");
        Check("time zone", list[0].Start, new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc).ToLocalTime());

        var dst = ICal.Expand(Feed("BEGIN:VEVENT\nUID:d\nDTSTART;TZID=America/New_York:20260301T090000\nDURATION:PT1H\nRRULE:FREQ=WEEKLY;COUNT=3\nEND:VEVENT"), "c", y, end).OrderBy(e => e.Start).ToList();
        Check("daylight saving shift", dst[2].Start, new DateTime(2026, 3, 15, 13, 0, 0, DateTimeKind.Utc).ToLocalTime());
        Check("standard time before", dst[0].Start, new DateTime(2026, 3, 1, 14, 0, 0, DateTimeKind.Utc).ToLocalTime());

        var trip = ICal.Expand(Feed("BEGIN:VEVENT\nUID:t\nSUMMARY:Trip\\, long\n  name\nDTSTART;VALUE=DATE:20261213\nDTEND;VALUE=DATE:20261215\nLOCATION:https://meet.google.com/abc-defg-hij\nBEGIN:VALARM\nTRIGGER:-PT30M\nEND:VALARM\nEND:VEVENT"), "c", y, end).Single();
        Check("all-day last day", trip.LastDay, new DateTime(2026, 12, 14));
        Check("folding and escapes", trip.Title, "Trip, long name");
        Check("alarm", trip.Reminders.Single(), 30);
        Check("meeting link", trip.JoinUrl, "https://meet.google.com/abc-defg-hij");
    }

    static void Parsing()
    {
        foreach (var pair in new Dictionary<string, string> { {"9", "09:00"}, {"930", "09:30"}, {"14:05", "14:05"}, {"9:30 pm", "21:30"}, {"12am", "00:00"}, {"14h30", "14:30"}, {"25:00", null}, {"abc", null}, {"13pm", null} })
        {
            TimeSpan t;
            Check("time " + pair.Key, Calio.Text.TryTime(pair.Key, out t) ? t.ToString(@"hh\:mm") : null, pair.Value);
        }
        Check("zoom", Calio.Text.FindMeeting("join: <a href=\"https://us02web.zoom.us/j/123?pwd=a&amp;b=1\">"), "https://us02web.zoom.us/j/123?pwd=a&b=1");
        Check("lookalike host ignored", Calio.Text.FindMeeting("https://evilzoom.us/j/1 https://zoom.us.evil.com/j/1"), null);
        Check("html to text", Calio.Text.Plain("<b>Hi</b><br>a &amp; b"), "Hi\na & b");
        Check("webcal", Store.NormaliseFeed("webcal://x.com/a.ics"), "https://x.com/a.ics");
        Check("http refused", Store.NormaliseFeed("http://x.com/a.ics"), null);
    }

    // A stand-in for Google's servers, so the real client code runs end to end.
    static readonly ConcurrentQueue<string> Log = new ConcurrentQueue<string>();
    static readonly List<string> Events = new List<string> {
        "{\"id\":\"e1\",\"etag\":\"\\\"1\\\"\",\"summary\":\"Planning\",\"colorId\":\"11\",\"hangoutLink\":\"https://meet.google.com/aaa-bbbb-ccc\",\"start\":{\"dateTime\":\"2026-12-23T10:00:00Z\"},\"end\":{\"dateTime\":\"2026-12-23T11:00:00Z\"},\"reminders\":{\"useDefault\":true}}" };
    static bool offline, expired, conflict;

    static void Serve(TcpListener listener)
    {
        while (true)
        {
            TcpClient client;
            try { client = listener.AcceptTcpClient(); } catch (SocketException) { return; }
            using (client)
            {
                var stream = client.GetStream();
                var data = new List<byte>();
                int split;
                string head;
                while (true)
                {
                    data.Add((byte)stream.ReadByte());
                    head = Encoding.ASCII.GetString(data.ToArray(), Math.Max(0, data.Count - 4), Math.Min(4, data.Count));
                    if (head == "\r\n\r\n") { head = Encoding.ASCII.GetString(data.ToArray()); break; }
                }
                if (offline) continue;
                var length = head.Split('\n').Where(l => l.StartsWith("Content-Length", StringComparison.OrdinalIgnoreCase)).Select(l => int.Parse(l.Split(':')[1])).FirstOrDefault();
                if (head.Contains("100-continue")) { var go = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"); stream.Write(go, 0, go.Length); }
                var buffer = new byte[length];
                for (split = 0; split < length;) split += stream.Read(buffer, split, length - split);
                var body = Encoding.UTF8.GetString(buffer);
                var line = head.Split('\r')[0].Split(' ');
                Log.Enqueue(line[0] + " " + line[1] + " " + body + (head.Contains("If-Match") ? " IFMATCH" : ""));
                int status = 200;
                string reply;
                if (line[1] == "/token")
                {
                    if (expired) { status = 400; reply = "{\"error\":\"invalid_grant\"}"; }
                    else reply = "{\"access_token\":\"at\",\"refresh_token\":\"rt\",\"expires_in\":3600,\"scope\":\"https://www.googleapis.com/auth/calendar.events\"}";
                }
                else if (line[1].Contains("calendarList"))
                    reply = "{\"items\":[{\"id\":\"me@x.com\",\"summary\":\"Me\",\"primary\":true,\"accessRole\":\"owner\",\"backgroundColor\":\"#123456\",\"defaultReminders\":[{\"method\":\"popup\",\"minutes\":10}]},{\"id\":\"hol\",\"summary\":\"Holidays\",\"accessRole\":\"reader\"}]}";
                else if (line[0] == "GET") reply = line[1].Contains("/hol/") ? "{\"items\":[]}" : line[1].Contains("pageToken=2")
                    ? "{\"items\":[{\"id\":\"e2\",\"summary\":\"Day off\",\"start\":{\"date\":\"2026-12-24\"},\"end\":{\"date\":\"2026-12-25\"}}]}"
                    : "{\"nextPageToken\":\"2\",\"items\":[" + string.Join(",", Events) + "]}";
                else if (line[0] == "DELETE") { status = 204; reply = ""; }
                else if (conflict) { status = 412; reply = "{\"error\":{\"message\":\"Precondition Failed\"}}"; }
                else reply = "{\"id\":\"new1\",\"etag\":\"\\\"9\\\"\",\"summary\":\"Saved\",\"start\":{\"dateTime\":\"2026-12-23T15:00:00Z\"},\"end\":{\"dateTime\":\"2026-12-23T16:00:00Z\"}}";
                var bytes = Encoding.UTF8.GetBytes(reply);
                var top = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + " X\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: " + bytes.Length + "\r\n\r\n");
                stream.Write(top, 0, top.Length);
                stream.Write(bytes, 0, bytes.Length);
            }
        }
    }

    static async Task Google()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        new Thread(() => Serve(listener)) { IsBackground = true }.Start();
        var root = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
        GoogleClient.TokenUrl = root + "/token";
        GoogleClient.RevokeUrl = root + "/revoke";
        GoogleClient.ApiBase = root;
        string opened = null;
        OAuthProvider.OpenBrowser = url => {
            opened = url;
            var q = url.Split('?')[1].Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
            Task.Run(async () => {
                using (var web = new HttpClient())
                {
                    var bad = await web.GetAsync(q["redirect_uri"] + "/?code=stolen&state=wrong");
                    Check("forged state rejected", (int)bad.StatusCode, 404);
                    await web.GetAsync(q["redirect_uri"] + "/?code=c0de&state=" + q["state"]);
                }
            });
        };

        var store = new Store();
        store.Load();
        store.SetClient("id.apps.googleusercontent.com", "shh");
        await store.SignInAsync(store.Google, CancellationToken.None);
        while (store.Syncing) await Task.Delay(20);
        Check("PKCE used", opened.Contains("code_challenge_method=S256"), true);
        Check("code exchanged", Log.Any(l => l.Contains("code=c0de") && l.Contains("code_verifier=")), true);
        Check("account email", store.Vault.Accounts.Single().Email, "me@x.com");
        Check("no sync error", store.Error, null);
        var day = new DateTime(2026, 12, 23);
        var planning = store.On(day).Single();
        Check("event colour", store.ColorOf(planning), "#D50000");
        Check("default reminder", store.RemindersOf(planning).Single(), 10);
        Check("second page", store.On(day.AddDays(1)).Single().Title, "Day off");
        Check("read-only calendar", store.Calendars.Single(c => c.Name == "Holidays").Writable, false);

        var edited = planning.Clone();
        edited.Title = "Planning 2";
        await store.SaveEventAsync(edited, planning);
        var patch = Log.Last(l => l.StartsWith("PATCH"));
        Check("patch sends only the change", patch.Contains("\"summary\":\"Planning 2\"") && !patch.Contains("start") && patch.EndsWith("IFMATCH"), true);

        var fresh = new CalEvent { CalendarId = planning.CalendarId, Title = "New", Start = day.AddHours(16), End = day.AddHours(17), Reminders = { 5 } };
        var saved = await store.SaveEventAsync(fresh, null);
        Check("insert", Log.Any(l => l.StartsWith("POST /calendars/me%40x.com/events ") && l.Contains("\"minutes\":5")), true);
        await store.DeleteEventAsync(saved);
        Check("delete", Log.Last().StartsWith("DELETE /calendars/me%40x.com/events/new1"), true);
        Check("gone from the agenda", store.On(day).Any(e => e.Id == "new1"), false);

        int repeating;
        var file = ICal.ReadFile(SampleFile, out repeating);
        Check("file events", string.Join("|", file.Select(e => e.Title)), "Réunion d’équipe|Holiday");
        Check("file repeats skipped", repeating, 1);
        Check("file times", file[0].Start, new DateTime(2026, 12, 29, 7, 30, 0, DateTimeKind.Utc).ToLocalTime());
        Check("file reminder", file[0].Reminders.Single() + " " + file[0].UseDefaultReminders + " " + file[1].UseDefaultReminders, "60 False True");
        Check("file all-day end", file[1].End, new DateTime(2027, 1, 2));
        Check("file events editable", file.Any(e => e.Locked || e.HasGuests), false);
        Check("not a calendar file", await Fails(() => { ICal.ReadFile("hello", out repeating); return Task.FromResult(0); }), "That file isn't a calendar file.");
        var target = store.Calendars.Single(c => c.Id == planning.CalendarId);
        int posts = Log.Count(l => l.StartsWith("POST /calendars/"));
        Check("file imported", await store.ImportAsync(file, target, n => { }), 2);
        var sent = Log.Where(l => l.StartsWith("POST /calendars/me%40x.com/events ")).Skip(posts).ToList();
        Check("file event sent", sent[0].Contains("2026-12-29T07:30:00Z") && sent[0].Contains("2026-12-29T09:00:00Z") && sent[0].Contains("Room 3") && sent[0].Contains("\"minutes\":60"), true);
        Check("no guests sent", sent.Any(s => s.Contains("attendees")), false);
        var before = Events.ToList();
        Events.Add("{\"id\":\"x1\",\"summary\":\"Réunion d’équipe\",\"start\":{\"dateTime\":\"2026-12-29T07:30:00Z\"},\"end\":{\"dateTime\":\"2026-12-29T09:00:00Z\"}}");
        Events.Add("{\"id\":\"x2\",\"summary\":\"Holiday\",\"start\":{\"date\":\"2027-01-01\"},\"end\":{\"date\":\"2027-01-02\"}}");
        Check("same file adds nothing twice", await store.ImportAsync(file, target, n => { }), 0);
        Events.Clear();
        Events.AddRange(before);
        offline = true;
        Check("import offline", await Fails(() => store.ImportAsync(file, target, n => { })), "You're offline. Nothing was added.");
        offline = false;

        await store.SyncAsync();
        conflict = true;
        var current = store.On(day).Single();
        var clash = current.Clone();
        clash.Title = "Clash";
        string message = null;
        try { await store.SaveEventAsync(clash, current); } catch (FriendlyException e) { message = e.Message; }
        Check("conflict reported", message != null && message.Contains("changed in Google"), true);
        while (store.Syncing) await Task.Delay(20);

        Check("tokens not in plain text", Directory.GetFiles(Files.Folder).All(f => !File.ReadAllText(f).Contains("\"rt\"")), true);
        offline = true;
        var again = new Store();
        again.Load();
        Check("cached events load", again.On(day).Single().Title, "Planning");
        await again.SyncAsync();
        Check("offline keeps events", again.On(day).Count, 1);
        Check("offline message", again.Error, "You're offline. Showing saved events.");
        offline = false;
        expired = true;
        await again.SyncAsync();
        Check("expired sign-in flagged", again.Vault.Accounts[0].NeedsSignIn, true);
        expired = false;

        var local = new CalEvent { CalendarId = CalendarInfo.LocalId, Title = "Mine", Start = day.AddHours(1), End = day.AddHours(2) };
        await again.SaveEventAsync(local, null);
        var course = new CalEvent { CalendarId = CalendarInfo.LocalId, Title = "Cours de Français", Location = "Room 3", Description = "<b>Module</b> d\u2019anglais", Start = day.AddHours(-30), End = day.AddHours(-29) };
        await again.SaveEventAsync(course, null);
        Func<string, string> find = q => string.Join("|", again.Search(q).Select(e => e.Title));
        Check("search ignores accents and case", find("FRANCAIS"), course.Title);
        Check("search needs every word", find("cours room") + "/" + find("cours dentist"), course.Title + "/");
        Check("search description", find("module d'anglais"), course.Title);
        Check("search skips markup", find("<b>"), "");
        Check("search calendar name in date order", find("this pc"), course.Title + "|Mine");
        Check("empty search", find("  "), "");
        again.SetVisible(again.Calendars.Single(c => c.Id == CalendarInfo.LocalId), false);
        Check("search skips hidden calendars", find("cours"), "");
        again.SetVisible(again.Calendars.Single(c => c.Id == CalendarInfo.LocalId), true);
        await again.DeleteEventAsync(again.Search("cours").Single());

        var third = new Store();
        third.Load();
        Check("local event persists", third.On(day).Any(e => e.Title == "Mine"), true);
        await third.SignOutAsync(third.Vault.Accounts[0]);
        Check("sign out clears events", third.On(day).Count, 1);
        listener.Stop();
    }

    static void Hostile()
    {
        var y = new DateTime(2026, 1, 1);
        var end = new DateTime(2027, 1, 1);
        const string good = "BEGIN:VEVENT\nUID:g\nSUMMARY:Good\nDTSTART:20260505T090000\nEND:VEVENT";
        foreach (var bad in new[] { "DTSTART:garbage", "DTSTART:20260101T090000\nRRULE:FREQ=DAILY;INTERVAL=99999999999999", "DTSTART:20260101T090000\nRRULE:FREQ=WEEKLY;BYDAY=XX,", "DTSTART:20260101T090000\nDURATION:P99999999W", "DTSTART:20260101T090000\nRRULE:FREQ=YEARLY;BYMONTH=99" })
            Check("malformed event skipped: " + bad.Replace("\n", " "), ICal.Expand(Feed("BEGIN:VEVENT\nUID:b\n" + bad + "\nEND:VEVENT\n" + good), "c", y, end).Any(e => e.Title == "Good"), true);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        string message = null;
        var flood = Feed(string.Join("\n", Enumerable.Range(0, 2000).Select(i => "BEGIN:VEVENT\nUID:" + i + "\nDTSTART:18000101T000000\nRRULE:FREQ=DAILY;BYMONTH=2;BYMONTHDAY=30\nEND:VEVENT")));
        try { ICal.Expand(flood, "c", y, end); } catch (FriendlyException e) { message = e.Message; }
        Check("flood stopped", message, "This calendar is too large for Calio.");
        Check("flood stopped quickly", watch.Elapsed < TimeSpan.FromSeconds(20), true);

        Check("colour with a file reference refused", new CalendarInfo { Color = "ContextColor file://evil/x.icc 1.0,0.0" }.Color, "#7986CB");
        Check("normal colour kept", new CalendarInfo { Color = "#123abc" }.Color, "#123abc");
        Check("lookalike Meet named by host", Calio.Text.MeetingName("https://evilgoogle.com/x"), "evilgoogle.com");
        Check("lookalike Teams named by host", Calio.Text.MeetingName("https://teams.evil.com/x"), "teams.evil.com");
        Check("real Zoom", Calio.Text.MeetingName("https://us02web.zoom.us/j/1"), "Zoom");
        Check("system libraries only", typeof(ICal).Assembly.GetCustomAttributes(typeof(System.Runtime.InteropServices.DefaultDllImportSearchPathsAttribute), false).Length, 1);

        foreach (var name in new[] { "accounts.bin", "local.bin", "cache.bin" }) Files.WriteSecret(name, "{broken");
        var store = new Store();
        store.Load();
        Check("damaged files don't stop startup", store.Calendars.Count, 1);
        foreach (var name in new[] { "accounts.bin", "local.bin", "cache.bin" }) File.Delete(Files.PathOf(name));
    }

    static void Rename()
    {
        var keep = Files.Folder;
        var root = Path.Combine(keep, "rename");
        Directory.CreateDirectory(Path.Combine(root, "Dayline"));
        File.WriteAllText(Path.Combine(root, "Dayline", "settings.json"), "old");
        Files.Folder = Path.Combine(root, "Calio");
        Files.ImportFormerData();
        Check("former data copied", File.ReadAllText(Files.PathOf("settings.json")), "old");
        File.WriteAllText(Files.PathOf("settings.json"), "new");
        Files.ImportFormerData();
        Check("newer data not overwritten", File.ReadAllText(Files.PathOf("settings.json")), "new");
        Check("former data kept", File.ReadAllText(Path.Combine(root, "Dayline", "settings.json")), "old");
        Files.Folder = keep;
    }

    const string SampleFile = "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:a\r\nDTSTART:20261229T073000Z\r\nDTEND:20261229T090000Z\r\nSUMMARY:Réunion d’équipe\r\nLOCATION:Room 3\r\nATTENDEE:mailto:someone@x.com\r\n"
        + "BEGIN:VALARM\r\nTRIGGER:-PT1H\r\nEND:VALARM\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nUID:b\r\nDTSTART;VALUE=DATE:20270101\r\nDTEND;VALUE=DATE:20270101\r\nSUMMARY:Holiday\r\nEND:VEVENT\r\n"
        + "BEGIN:VEVENT\r\nUID:c\r\nDTSTART:20270104T080000Z\r\nRRULE:FREQ=DAILY\r\nSUMMARY:Daily\r\nEND:VEVENT\r\nEND:VCALENDAR";

    static int Main()
    {
        Files.Folder = Path.Combine(Path.GetTempPath(), "calio-tests-" + Guid.NewGuid().ToString("N"));
        Settings.Volatile = true;
        try
        {
            Calendar();
            Parsing();
            Rename();
            Hostile();
            Tray();
            Reminders();
            Outlook().Wait();
            CalDav().Wait();
            Google().Wait();
        }
        finally { if (Directory.Exists(Files.Folder)) Directory.Delete(Files.Folder, true); }
        Console.WriteLine(failures == 0 ? "All tests passed" : failures + " failed");
        return failures;
    }
}
