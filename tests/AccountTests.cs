using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Calio;

static partial class Tests
{
    class Request
    {
        public string Method, Path, Body;
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Header(string name) { string v; return Headers.TryGetValue(name, out v) ? v : null; }
    }

    class Answer { public int Status = 200; public string Body = "", Headers = ""; }

    /// <summary>A small local web server, so the real client code runs end to end.</summary>
    static string Host(Func<Request, Answer> handler, List<Request> log, List<TcpListener> open)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        open.Add(listener);
        new Thread(() => {
            while (true)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); } catch (SocketException) { return; }
                using (client)
                {
                    var stream = client.GetStream();
                    var data = new List<byte>();
                    int b;
                    while ((b = stream.ReadByte()) >= 0)
                    {
                        data.Add((byte)b);
                        int n = data.Count;
                        if (n > 3 && data[n - 1] == 10 && data[n - 2] == 13 && data[n - 3] == 10) break;
                    }
                    if (data.Count == 0) continue;
                    var head = Encoding.ASCII.GetString(data.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                    var request = new Request { Method = head[0].Split(' ')[0], Path = Uri.UnescapeDataString(head[0].Split(' ')[1]) };
                    foreach (var line in head.Skip(1)) request.Headers[line.Substring(0, line.IndexOf(':'))] = line.Substring(line.IndexOf(':') + 1).Trim();
                    if (request.Header("Expect") != null) { var go = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"); stream.Write(go, 0, go.Length); }
                    var body = new byte[int.Parse(request.Header("Content-Length") ?? "0")];
                    for (int read = 0; read < body.Length;) read += stream.Read(body, read, body.Length - read);
                    request.Body = Encoding.UTF8.GetString(body);
                    lock (log) log.Add(request);
                    var answer = handler(request);
                    var bytes = Encoding.UTF8.GetBytes(answer.Body);
                    var top = Encoding.ASCII.GetBytes("HTTP/1.1 " + answer.Status + " X\r\n" + answer.Headers + "Connection: close\r\nContent-Length: " + bytes.Length + "\r\n\r\n");
                    stream.Write(top, 0, top.Length);
                    stream.Write(bytes, 0, bytes.Length);
                }
            }
        }) { IsBackground = true }.Start();
        return "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    static async Task<string> Fails(Func<Task> action)
    {
        try { await action(); return null; } catch (FriendlyException e) { return e.Message; }
    }

    static async Task Settle(Store store) { do await Task.Delay(30); while (store.Syncing); }

    static async Task Outlook()
    {
        var log = new List<Request>();
        var open = new List<TcpListener>();
        string root = null;
        int refreshes = 0;
        bool evilLink = false;
        const string meeting = "{\"id\":\"m1\",\"@odata.etag\":\"W/\\\"1\\\"\",\"subject\":\"Budget\",\"type\":\"singleInstance\",\"start\":{\"dateTime\":\"2026-12-23T10:00:00.0000000\",\"timeZone\":\"UTC\"},\"end\":{\"dateTime\":\"2026-12-23T11:00:00.0000000\",\"timeZone\":\"UTC\"},\"isReminderOn\":true,\"reminderMinutesBeforeStart\":30,\"body\":{\"contentType\":\"text\",\"content\":\"Agenda\"},\"onlineMeeting\":{\"joinUrl\":\"https://teams.microsoft.com/l/meetup-join/x\"},\"attendees\":[{}],\"isOrganizer\":true,\"webLink\":\"https://outlook.live.com/x\"}";
        const string invited = "{\"id\":\"m2\",\"subject\":\"Invited\",\"type\":\"occurrence\",\"seriesMasterId\":\"s\",\"start\":{\"dateTime\":\"2026-12-23T12:00:00\"},\"end\":{\"dateTime\":\"2026-12-23T13:00:00\"},\"attendees\":[{}],\"isOrganizer\":false}";
        const string dayOff = "{\"id\":\"m3\",\"subject\":\"Day off\",\"isAllDay\":true,\"start\":{\"dateTime\":\"2026-12-23T23:00:00.0000000\"},\"end\":{\"dateTime\":\"2026-12-24T23:00:00.0000000\"}}";
        root = Host(r => {
            if (r.Path == "/token")
                return new Answer { Body = "{\"access_token\":\"at\",\"refresh_token\":\"ms-refresh-" + ++refreshes + "\",\"expires_in\":" + (refreshes == 1 ? 0 : 3600) + "}" };
            if (r.Path.StartsWith("/me/calendars?"))
                return new Answer { Body = "{\"value\":[{\"id\":\"c/1=\",\"name\":\"Calendar\",\"hexColor\":\"\",\"color\":\"lightGreen\",\"isDefaultCalendar\":true,\"canEdit\":true,\"owner\":{\"address\":\"me@outlook.com\"}},{\"id\":\"c2\",\"name\":\"Birthdays\",\"color\":\"auto\",\"canEdit\":false}]}" };
            if (r.Path.Contains("calendarView") && r.Path.Contains("c2")) return new Answer { Body = "{\"value\":[]}" };
            if (r.Path.Contains("calendarView"))
                return new Answer { Body = "{\"value\":[" + meeting + "," + invited + "],\"@odata.nextLink\":\"" + (evilLink ? "https://evil.example/steal" : root + "/page2") + "\"}" };
            if (r.Path == "/page2") return new Answer { Body = "{\"value\":[" + dayOff + "]}" };
            if (r.Method == "DELETE") return new Answer { Status = 204 };
            return new Answer { Status = r.Method == "POST" ? 201 : 200, Body = "{\"id\":\"n1\",\"subject\":\"Saved\",\"start\":{\"dateTime\":\"2026-12-23T15:00:00\"},\"end\":{\"dateTime\":\"2026-12-23T16:00:00\"}}" };
        }, log, open);
        OutlookClient.TokenUrl = root + "/token";
        OutlookClient.ApiBase = root;
        string opened = null;
        OAuthProvider.OpenBrowser = url => {
            opened = Uri.UnescapeDataString(url);
            var q = url.Split('?')[1].Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
            Task.Run(async () => { using (var web = new HttpClient()) await web.GetAsync(q["redirect_uri"].Replace("localhost", "127.0.0.1") + "/?code=mscode&state=" + q["state"]); });
        };
        Settings.Current.LastCalendar = CalendarInfo.LocalId;
        var store = new Store();
        store.Load();
        Check("outlook: needs an ID first", store.Outlook.Configured, OutlookClient.BuiltInClientId != "");
        store.SetOutlookClient("11111111-2222-3333-4444-555555555555");
        await store.SignInAsync(store.Outlook, CancellationToken.None);
        await Settle(store);
        Check("outlook: no error", store.Error, null);
        Check("outlook: least permission", opened.Contains("scope=offline_access https://graph.microsoft.com/Calendars.ReadWrite&") && opened.Contains("code_challenge_method=S256"), true);
        Check("outlook: localhost redirect", opened.Contains("redirect_uri=http://localhost:"), true);
        Check("outlook: no secret sent", log.Any(r => r.Body.Contains("client_secret")), false);
        Check("outlook: account", store.Vault.Accounts.Single().Email, "me@outlook.com");
        Check("outlook: new events go to the account", Settings.Current.LastCalendar, null);
        var reloaded = new Store();
        reloaded.Load();
        Check("outlook: replaced token stored", reloaded.Vault.Accounts.Single().RefreshToken, "ms-refresh-" + refreshes);
        Check("outlook: cached events", reloaded.On(new DateTime(2026, 12, 23)).Count, 2);

        var day = new DateTime(2026, 12, 23);
        var budget = store.On(day).Single(e => e.Title == "Budget");
        Check("outlook: time", budget.Start, new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc).ToLocalTime());
        Check("outlook: reminder", store.RemindersOf(budget).Single(), 30);
        Check("outlook: join link", budget.JoinUrl, "https://teams.microsoft.com/l/meetup-join/x");
        Check("outlook: own meeting editable", budget.Locked, false);
        Check("outlook: someone else's meeting locked", store.On(day).Single(e => e.Title == "Invited").Locked, true);
        Check("outlook: all-day on the right day", store.On(day.AddDays(1)).Single().Title + store.On(day.AddDays(2)).Count, "Day off0");
        Check("outlook: colour", store.ColorOf(budget), "#33B679");
        Check("outlook: read-only calendar", store.Calendars.Single(c => c.Name == "Birthdays").Writable, false);

        var renamed = budget.Clone();
        renamed.Title = "Budget 2";
        await store.SaveEventAsync(renamed, budget);
        var patch = log.Last(r => r.Method == "PATCH");
        Check("outlook: only the change is sent", patch.Body + patch.Header("If-Match"), "{\"subject\":\"Budget 2\"}W/\"1\"");
        var notes = budget.Clone();
        notes.Description = "New";
        Check("outlook: meeting details protected", (await Fails(() => store.SaveEventAsync(notes, budget))).Contains("join link"), true);
        var saved = await store.SaveEventAsync(new CalEvent { CalendarId = budget.CalendarId, Title = "Lunch", Start = day.AddHours(13), End = day.AddHours(14), Reminders = { 5 } }, null);
        var post = log.Last(r => r.Method == "POST" && r.Path.Contains("/events"));
        Check("outlook: added to the chosen calendar", post.Path, "/me/calendars/c/1=/events");
        Check("outlook: event content", post.Body.Contains("\"subject\":\"Lunch\"") && post.Body.Contains("2026-12-23T13:00:00") && post.Body.Contains(TimeZoneInfo.Local.Id) && post.Body.Contains("\"reminderMinutesBeforeStart\":5"), true);
        await store.DeleteEventAsync(saved);
        Check("outlook: delete", log.Last().Method + log.Last().Path, "DELETE/me/events/n1");
        evilLink = true;
        await store.SyncAsync();
        Check("outlook: token never follows a foreign link", store.Error, "Outlook returned an unexpected address.");
        await store.SignOutAsync(store.Vault.Accounts[0]);
        Check("outlook: sign out clears events", store.On(day).Count, 0);
        open.ForEach(l => l.Stop());
    }

    static async Task CalDav()
    {
        CalDavClient.AllowLocalHttp = true;
        var log = new List<Request>();
        var open = new List<TcpListener>();
        var files = new Dictionary<string, string>();
        var tags = new Dictionary<string, int>();
        string redirect = null;
        Action<string, string> put = (path, content) => { files[path] = content; tags[path] = tags.ContainsKey(path) ? tags[path] + 1 : 1; };
        put("/cal/home/s1.ics", Feed("BEGIN:VTIMEZONE\nTZID:Europe/Paris\nEND:VTIMEZONE\nBEGIN:VEVENT\nUID:s1\nSUMMARY:Class\nX-KEEP;A=\"b:c\":yes\nDTSTART;TZID=Europe/Paris:20261207T100000\nDTEND;TZID=Europe/Paris:20261207T110000\nRRULE:FREQ=WEEKLY;COUNT=4\nBEGIN:VALARM\nACTION:DISPLAY\nDESCRIPTION:alarm text\nTRIGGER:-PT15M\nEND:VALARM\nEND:VEVENT"));
        put("/cal/home/g.ics", Feed("BEGIN:VEVENT\nUID:g\nSUMMARY:Guests\nATTENDEE:mailto:a@b.c\nDTSTART:20261222T100000Z\nDTEND:20261222T110000Z\nEND:VEVENT"));
        const string ns = "<d:multistatus xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\" xmlns:a=\"http://apple.com/ns/ical/\">";
        Func<string, string, string> item = (href, props) => "<d:response><d:href>" + href + "</d:href><d:propstat><d:prop>" + props + "</d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>";
        var root = Host(r => {
            if (r.Header("Authorization") != "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("sam:app-pass-wörd"))) return new Answer { Status = 401 };
            if (redirect != null) return new Answer { Status = 302, Headers = "Location: " + redirect + "\r\n" };
            if (r.Path == "/bomb/") return new Answer { Status = 207, Body = "<!DOCTYPE x [<!ENTITY a SYSTEM \"file:///c:/windows/win.ini\">]>" + ns + item("/", "<d:current-user-principal><d:href>&a;</d:href></d:current-user-principal>") + "</d:multistatus>" };
            if (r.Path == "/.well-known/caldav") return new Answer { Status = 301, Headers = "Location: /dav/\r\n" };
            if (r.Path == "/dav/") return new Answer { Status = 207, Body = ns + item("/dav/", "<d:current-user-principal><d:href>/me/</d:href></d:current-user-principal>") + "</d:multistatus>" };
            if (r.Path == "/me/") return new Answer { Status = 207, Body = ns + item("/me/", "<c:calendar-home-set><d:href>/cal/</d:href></c:calendar-home-set>") + "</d:multistatus>" };
            if (r.Path == "/cal/") return new Answer { Status = 207, Body = ns
                + item("/cal/", "<d:resourcetype><d:collection/></d:resourcetype>")
                + item("/cal/home/", "<d:displayname>Home</d:displayname><d:resourcetype><d:collection/><c:calendar/></d:resourcetype><a:calendar-color>#FF2968FF</a:calendar-color><d:current-user-privilege-set><d:privilege><d:write/></d:privilege></d:current-user-privilege-set><c:supported-calendar-component-set><c:comp name=\"VEVENT\"/></c:supported-calendar-component-set>")
                + item("/cal/tasks/", "<d:displayname>Tasks</d:displayname><d:resourcetype><c:calendar/></d:resourcetype><c:supported-calendar-component-set><c:comp name=\"VTODO\"/></c:supported-calendar-component-set>") + "</d:multistatus>" };
            if (r.Method == "REPORT")
            {
                bool multi = r.Body.Contains("calendar-multiget");
                lock (files) return new Answer { Status = 207, Body = ns + string.Concat(files.Where(f => !multi || r.Body.Contains(f.Key)).Select(f => item(f.Key, "<d:getetag>\"" + tags[f.Key] + "\"</d:getetag>"
                    + (multi || f.Key != "/cal/home/g.ics" ? "<c:calendar-data>" + WebUtility.HtmlEncode(f.Value) + "</c:calendar-data>" : "")))) + "</d:multistatus>" };
            }
            lock (files)
            {
                bool exists = files.ContainsKey(r.Path);
                if (r.Method == "PUT")
                {
                    if (r.Header("If-None-Match") == "*" ? exists : !exists || r.Header("If-Match") != "\"" + tags[r.Path] + "\"") return new Answer { Status = 412 };
                    put(r.Path, r.Body);
                    return new Answer { Status = 201, Headers = "ETag: \"" + tags[r.Path] + "\"\r\n" };
                }
                if (!exists) return new Answer { Status = 404 };
                if (r.Method == "DELETE") { files.Remove(r.Path); return new Answer { Status = 204 }; }
                return new Answer { Body = files[r.Path], Headers = "ETag: \"" + tags[r.Path] + "\"\r\n" };
            }
        }, log, open);

        var store = new Store();
        store.Load();
        Check("caldav: wrong password", (await Fails(() => store.ConnectCalDavAsync(root, "sam", "nope"))).Contains("didn't accept"), true);
        Check("caldav: http refused", CalDavClient.NormaliseServer("http://example.com/"), null);
        Check("caldav: https assumed", CalDavClient.NormaliseServer("cloud.example.com/remote.php/dav"), "https://cloud.example.com/remote.php/dav/");
        await store.ConnectCalDavAsync(root, "sam", "app-pass-wörd");
        await Settle(store);
        Check("caldav: no error", store.Error, null);
        Check("caldav: found through well-known", store.Vault.Accounts.Single().Home, root + "/cal/");
        Check("caldav: task lists skipped", string.Join(",", store.Calendars.Select(c => c.Name)), "Home,On this PC");
        Check("caldav: colour", store.Calendars[0].Color, "#FF2968");
        var id = store.Calendars[0].Id;
        Check("caldav: series", string.Join(" ", Enumerable.Range(1, 31).Where(d => store.On(new DateTime(2026, 12, d)).Any(e => e.Title == "Class"))), "7 14 21 28");
        var guests = store.On(new DateTime(2026, 12, 22)).Single();
        Check("caldav: missing contents fetched, meeting locked", guests.Title + guests.Locked, "GuestsTrue");
        Check("caldav: password not in plain text", Directory.GetFiles(Files.Folder).All(f => !File.ReadAllText(f).Contains("app-pass")), true);

        // Add: this is what puts an event into the real calendar.
        var day = new DateTime(2026, 12, 23);
        var nasty = "Lunch, with; Sam\\ é😀\r\nEND:VEVENT\nX:" + new string('é', 90);
        var saved = await store.SaveEventAsync(new CalEvent { CalendarId = id, Title = nasty, Start = day.AddHours(13), End = day.AddHours(14), Reminders = { 10 } }, null);
        var made = log.Last(r => r.Method == "PUT");
        Check("caldav: added once, never overwriting", made.Header("If-None-Match") + (made.Path.StartsWith("/cal/home/") && made.Path.EndsWith(".ics")), "*True");
        Check("caldav: text can't break out of the event", Regex.Matches(made.Body, @"(?m)^END:VEVENT").Count, 1);
        Check("caldav: lines folded", made.Body.Split('\n').All(l => Encoding.UTF8.GetByteCount(l.TrimEnd('\r')) <= 75), true);
        await store.SyncAsync();
        var back = store.On(day).Single();
        Check("caldav: comes back the same", back.Title == nasty.Replace("\r", "") && back.Start == day.AddHours(13) && back.Reminders.Single() == 10 && back.Id == saved.Id, true);
        var later = back.Clone();
        later.Start = day.AddDays(1); later.End = day.AddDays(2); later.AllDay = true; later.Title = "Trip";
        later = await store.SaveEventAsync(later, back);
        await store.SyncAsync();
        Check("caldav: edited to all-day", store.On(day).Count + store.On(day.AddDays(1)).Single().Title, "0Trip");
        await store.DeleteEventAsync(store.On(day.AddDays(1)).Single());
        Check("caldav: deleted on the server", files.Count, 2);

        // One occurrence of a series.
        var second = store.On(new DateTime(2026, 12, 14)).Single();
        var moved = second.Clone();
        moved.Title = "Moved class"; moved.Start = moved.Start.AddDays(1); moved.End = moved.End.AddDays(1);
        await store.SaveEventAsync(moved, second);
        var text = files["/cal/home/s1.ics"];
        Check("caldav: exception matches the series zone", text.Contains("RECURRENCE-ID;TZID=Europe/Paris:20261214T100000"), true);
        Check("caldav: unknown data kept", Regex.Matches(text, "X-KEEP;A=\"b:c\":yes").Count + (text.Contains("BEGIN:VTIMEZONE") ? "tz" : "") + Regex.Matches(text, "RRULE").Count, "2tz1");
        // Straight after, another occurrence of the same file must still be editable.
        await store.DeleteEventAsync(store.On(new DateTime(2026, 12, 21)).Single());
        await store.SyncAsync();
        Check("caldav: only those occurrences changed", string.Join(" ", Enumerable.Range(1, 31).SelectMany(d => store.On(new DateTime(2026, 12, d)).Where(e => e.Title.Contains("lass")).Select(e => d + e.Title))), "7Class 15Moved class 28Class");
        var again = store.On(new DateTime(2026, 12, 15)).Single();
        var third = again.Clone();
        third.Title = "Moved class 2";
        await store.SaveEventAsync(third, again);
        Check("caldav: exception edited in place", Regex.Matches(files["/cal/home/s1.ics"], "RECURRENCE-ID").Count, 1);

        await store.SyncAsync();
        put("/cal/home/s1.ics", files["/cal/home/s1.ics"]);
        var stale = store.On(new DateTime(2026, 12, 28)).Single();
        var clash = stale.Clone();
        clash.Title = "Clash";
        Check("caldav: conflict reported", (await Fails(() => store.SaveEventAsync(clash, stale))).Contains("changed on"), true);
        await Settle(store);

        // Hostile servers.
        int before = log.Count;
        Check("caldav: outside entities refused", (await Fails(() => store.ConnectCalDavAsync(root + "/bomb/", "sam", "app-pass-wörd"))).Contains("didn't answer like"), true);
        redirect = "http://localhost:" + new Uri(root).Port + "/";
        Check("caldav: password not sent to another site", (await Fails(() => store.ConnectCalDavAsync(root, "sam", "app-pass-wörd"))).Contains("didn't send your password"), true);
        Check("caldav: trust rules", string.Join(",", new[] { "https://p42-caldav.icloud.com/", "https://evilicloud.com/", "http://caldav.icloud.com/", "https://icloud.com.evil.com/" }.Select(u => CalDavClient.Trusted(CalDavClient.ICloud, new Uri(u)))), "True,False,False,False");
        redirect = null;
        await store.SignOutAsync(store.Vault.Accounts[0]);
        Check("caldav: sign out clears events", store.On(new DateTime(2026, 12, 28)).Count, 0);
        open.ForEach(l => l.Stop());
    }

    static void Tray()
    {
        bool readable = true, kept = true;
        for (int i = 0; i < 4096; i++)
        {
            var color = System.Windows.Media.Color.FromRgb((byte)(i % 16 * 17), (byte)(i / 16 % 16 * 17), (byte)(i / 256 * 17));
            foreach (bool dark in new[] { false, true })
            {
                var result = Theme.Readable(color, dark);
                byte v = (byte)(dark ? 0x20 : 0xF6);
                readable &= Theme.Contrast(result, System.Windows.Media.Color.FromRgb(v, v, v)) >= 4.5;
                kept &= Theme.Readable(result, dark) == result;
            }
        }
        Check("accent: every color is readable in light and dark mode", readable, true);
        Check("accent: readable colors are left alone", kept, true);
        Check("tray: own entry", TrayIcon.IsThisApp(@"C:\Apps\calio.exe", @"C:\Apps\Calio.exe"), true);
        Check("tray: known folder entry", TrayIcon.IsThisApp(@"{6D809377-6AF0-444B-8957-A3773F02200E}\Calio\Calio.exe", @"C:\Program Files\Calio\Calio.exe"), true);
        Check("tray: other apps left alone", TrayIcon.IsThisApp(@"C:\Other\Calio.exe", @"C:\Apps\Calio.exe") || TrayIcon.IsThisApp("", @"C:\Apps\Calio.exe") || TrayIcon.IsThisApp("{x}", @"C:\Apps\Calio.exe"), false);
        foreach (int size in new[] { 16, 20, 24, 28, 32 })
            using (var icon = TrayIcon.Draw("Outline", size, 24, System.Drawing.Color.White, System.Drawing.Color.Blue))
            {
                bool same = true; int corner = size / 5;
                for (int y = 0; y < corner; y++)
                    for (int x = 0; x < corner; x++)
                    {
                        int a = icon.GetPixel(x, y).A;
                        same &= a == icon.GetPixel(size - 1 - x, y).A && a == icon.GetPixel(x, size - 1 - y).A && a == icon.GetPixel(size - 1 - x, size - 1 - y).A;
                    }
                Check("tray: outline corners match at " + size, same, true);
            }
        Check("tray: shown by default", new Settings().TrayIcon, true);
    }

    static void Reminders()
    {
        var store = new Store();
        store.Load();
        var start = DateTime.Today.AddDays(1).AddHours(9);
        store.SaveEventAsync(new CalEvent { CalendarId = CalendarInfo.LocalId, Title = "Due", Start = start, End = start.AddHours(1), Reminders = { 10 } }, null).Wait();
        var due = start.AddMinutes(-10);
        Check("reminder: not early", store.DueReminders(due.AddSeconds(-60), due.AddSeconds(-1)).Count, 0);
        Check("reminder: on time", store.DueReminders(due.AddSeconds(-1), due.AddSeconds(29)).Count, 1);
        Check("reminder: only once", store.DueReminders(due.AddSeconds(29), due.AddSeconds(59)).Count, 0);
        Check("reminder: after sleep", store.DueReminders(due.AddHours(-3), due.AddMinutes(20)).Count, 1);
        File.Delete(Files.PathOf("local.bin"));
    }
}
