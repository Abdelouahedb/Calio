using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace Calio
{
    /// <summary>Calendars on any CalDAV server: iCloud, Nextcloud, Fastmail and others.</summary>
    class CalDavClient : Provider
    {
        public const string ICloud = "https://caldav.icloud.com/";
        /// <summary>For the tests, which use a server on this PC.</summary>
        internal static bool AllowLocalHttp;
        static readonly XNamespace D = "DAV:", C = "urn:ietf:params:xml:ns:caldav", A = "http://apple.com/ns/ical/";
        readonly HttpClient http = NewHttp();

        class Reply { public int Status; public string Text, ETag; public Uri Url; }
        class Entry { public Uri Url; public List<XElement> Props = new List<XElement>(); public XElement Get(XName name) { return Props.FirstOrDefault(p => p.Name == name); } }

        public override string NameOf(Account account) { return account.Server == ICloud ? "iCloud" : new Uri(account.Server).Host; }

        public static string NormaliseServer(string input)
        {
            input = (input ?? "").Trim();
            if (input != "" && !input.Contains("://")) input = "https://" + input;
            Uri uri;
            if (!Uri.TryCreate(input, UriKind.Absolute, out uri) || uri.UserInfo != "") return null;
            if (uri.Scheme != "https" && !(AllowLocalHttp && uri.IsLoopback)) return null;
            var clean = uri.GetLeftPart(UriPartial.Path);
            return clean.EndsWith("/") ? clean : clean + "/";
        }

        /// <summary>The password only goes to the server the person entered, its subdomains, or iCloud's own hosts.</summary>
        internal static bool Trusted(string server, Uri target)
        {
            var home = new Uri(server);
            if (target.Scheme != home.Scheme || target.Port != home.Port) return false;
            if (target.Host == home.Host || target.Host.EndsWith("." + home.Host, StringComparison.OrdinalIgnoreCase)) return true;
            return server == ICloud && target.Host.EndsWith(".icloud.com", StringComparison.OrdinalIgnoreCase);
        }

        async Task<Reply> Send(Account account, string method, Uri url, string body = null, string depth = null, string ifMatch = null, bool create = false)
        {
            for (int hop = 0; hop < 6; hop++)
            {
                if (!Trusted(account.Server, url)) throw new FriendlyException("The calendar server points to a different site (" + url.Host + "), so Calio didn't send your password there.");
                using (var request = new HttpRequestMessage(new HttpMethod(method), url))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(account.Email + ":" + account.Password)));
                    if (depth != null) request.Headers.TryAddWithoutValidation("Depth", depth);
                    if (ifMatch != null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
                    if (create) request.Headers.TryAddWithoutValidation("If-None-Match", "*");
                    if (body != null) request.Content = new StringContent(body, Encoding.UTF8, method == "PUT" ? "text/calendar" : "application/xml");
                    using (var response = await http.SendAsync(request))
                    {
                        int status = (int)response.StatusCode;
                        if (status >= 300 && status < 400 && response.Headers.Location != null) { url = new Uri(url, response.Headers.Location); continue; }
                        if (status == 401)
                        {
                            account.NeedsSignIn = true;
                            throw new FriendlyException(account.Server == ICloud
                                ? "iCloud didn't accept that. Use an app-specific password, not your Apple Account password."
                                : NameOf(account) + " didn't accept the user name or password.", 401);
                        }
                        IEnumerable<string> tags;
                        return new Reply {
                            Status = status, Url = url, ETag = response.Headers.TryGetValues("ETag", out tags) ? tags.FirstOrDefault() : null,
                            Text = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync())
                        };
                    }
                }
            }
            throw new FriendlyException("The calendar server redirects too many times.");
        }

        Exception Failure(Account account, int status)
        {
            if (status == 412) return new FriendlyException("This event changed on " + NameOf(account) + ". It has been refreshed; please try again.", status);
            if (status == 404 || status == 410) return new FriendlyException("This event no longer exists on " + NameOf(account) + ".", status);
            if (status == 403) return new FriendlyException(NameOf(account) + " doesn't allow changes to this calendar.", status);
            return new FriendlyException(NameOf(account) + " returned error " + status + ".", status);
        }

        static List<Entry> ReadEntries(Reply reply)
        {
            XDocument doc;
            try
            {
                // No DTDs or outside references: the server's answer is untrusted input.
                using (var reader = XmlReader.Create(new StringReader(reply.Text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                    doc = XDocument.Load(reader);
            }
            catch (XmlException) { throw new FriendlyException("That address didn't answer like a calendar server."); }
            var result = new List<Entry>();
            foreach (var item in doc.Descendants(D + "response"))
            {
                Uri url;
                if (!Uri.TryCreate(reply.Url, ((string)item.Element(D + "href") ?? "").Trim(), out url)) continue;
                var entry = new Entry { Url = url };
                foreach (var stat in item.Elements(D + "propstat").Where(s => (" " + (string)s.Element(D + "status") + " ").Contains(" 200 ")))
                    entry.Props.AddRange(stat.Elements(D + "prop").Elements());
                result.Add(entry);
            }
            return result;
        }

        static string Ask(XName root, params object[] content)
        {
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + new XElement(root, new XAttribute(XNamespace.Xmlns + "d", D.NamespaceName), new XAttribute(XNamespace.Xmlns + "c", C.NamespaceName), content);
        }

        static string Props(params XName[] names) { return Ask(D + "propfind", new XElement(D + "prop", names.Select(n => new XElement(n)))); }

        static Uri LinkIn(Reply reply, XName name)
        {
            var link = ReadEntries(reply).Select(e => e.Get(name)).Where(p => p != null).Select(p => (string)p.Element(D + "href")).FirstOrDefault(h => !string.IsNullOrWhiteSpace(h));
            return link == null ? null : new Uri(reply.Url, link.Trim());
        }

        public async Task<Account> ConnectAsync(string server, string user, string password)
        {
            server = NormaliseServer(server);
            if (server == null) throw new FriendlyException("Enter the server's https:// address.");
            if (string.IsNullOrWhiteSpace(user) || string.IsNullOrEmpty(password)) throw new FriendlyException("Enter your user name and password.");
            var account = new Account { Provider = "caldav", Server = server, Email = user.Trim(), Password = password.Trim() };
            var ask = Props(D + "current-user-principal", C + "calendar-home-set");
            foreach (var path in new[] { "", "/.well-known/caldav", "/" })
            {
                var reply = await Send(account, "PROPFIND", new Uri(new Uri(server), path), ask, "0");
                if (reply.Status != 207) continue;
                var home = LinkIn(reply, C + "calendar-home-set");
                var principal = LinkIn(reply, D + "current-user-principal");
                if (home == null && principal != null)
                {
                    reply = await Send(account, "PROPFIND", principal, Props(C + "calendar-home-set"), "0");
                    if (reply.Status == 207) home = LinkIn(reply, C + "calendar-home-set");
                }
                if (home == null) continue;
                account.Home = home.AbsoluteUri;
                await GetCalendarsAsync(account);
                account.NeedsSignIn = false;
                return account;
            }
            throw new FriendlyException("No calendars were found at that address. Check your provider's CalDAV address.");
        }

        public override async Task<List<CalendarInfo>> GetCalendarsAsync(Account account)
        {
            var reply = await Send(account, "PROPFIND", new Uri(account.Home), Props(D + "displayname", D + "resourcetype", D + "current-user-privilege-set", C + "supported-calendar-component-set", A + "calendar-color"), "1");
            if (reply.Status != 207) throw Failure(account, reply.Status);
            return ReadEntries(reply).Where(e => e.Get(D + "resourcetype") != null && e.Get(D + "resourcetype").Element(C + "calendar") != null).Where(e => {
                var kinds = e.Get(C + "supported-calendar-component-set");
                return kinds == null || !kinds.HasElements || kinds.Elements(C + "comp").Any(c => (string)c.Attribute("name") == "VEVENT");
            }).Select(e => {
                var rights = e.Get(D + "current-user-privilege-set");
                var color = (string)e.Get(A + "calendar-color") ?? "";
                var name = ((string)e.Get(D + "displayname") ?? "").Trim();
                return new CalendarInfo {
                    Id = account.Key + ":" + e.Url.AbsolutePath, RemoteId = e.Url.AbsoluteUri, Source = "caldav", Account = account.Key,
                    Name = name == "" ? "Calendar" : Text.Limit(name, 100), Color = color.Trim().Length >= 7 ? color.Trim().Substring(0, 7) : "#0A84FF",
                    Writable = rights == null || rights.Descendants().Any(r => r.Name == D + "all" || r.Name == D + "write" || r.Name == D + "write-content")
                };
            }).OrderByDescending(c => c.Writable).ThenBy(c => c.Name).ToList();
        }

        static string Utc(DateTime local) { return local.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture); }

        static XElement Wanted() { return new XElement(D + "prop", new XElement(D + "getetag"), new XElement(C + "calendar-data")); }

        public override async Task<List<CalEvent>> GetEventsAsync(Account account, CalendarInfo calendar, DateTime from, DateTime to)
        {
            var url = new Uri(calendar.RemoteId);
            var query = Ask(C + "calendar-query", Wanted(), new XElement(C + "filter",
                new XElement(C + "comp-filter", new XAttribute("name", "VCALENDAR"), new XElement(C + "comp-filter", new XAttribute("name", "VEVENT"),
                    new XElement(C + "time-range", new XAttribute("start", Utc(from)), new XAttribute("end", Utc(to)))))));
            var reply = await Send(account, "REPORT", url, query, "1");
            if (reply.Status != 207) throw Failure(account, reply.Status);
            var found = await Task.Run(() => ReadEntries(reply));
            // Some servers list matches without their contents; those are fetched in batches.
            var bare = found.Where(e => e.Get(C + "calendar-data") == null && e.Get(D + "getetag") != null).ToList();
            for (int i = 0; i < bare.Count; i += 50)
            {
                var more = await Send(account, "REPORT", url, Ask(C + "calendar-multiget", Wanted(), bare.Skip(i).Take(50).Select(e => new XElement(D + "href", e.Url.AbsolutePath))), "1");
                if (more.Status == 207) found.AddRange(ReadEntries(more));
            }
            return await Task.Run(() => {
                var result = new List<CalEvent>();
                var budget = new ICal.Budget();
                foreach (var entry in found.Where(e => e.Get(C + "calendar-data") != null))
                    Expand(result, (string)entry.Get(C + "calendar-data"), entry.Url, (string)entry.Get(D + "getetag"), calendar, from, to, budget);
                return result;
            });
        }

        static void Expand(List<CalEvent> result, string text, Uri url, string etag, CalendarInfo calendar, DateTime from, DateTime to, ICal.Budget budget)
        {
            int first = result.Count;
            ICal.Expand(result, text, calendar.Id, from, to, budget);
            foreach (var ev in result.Skip(first))
            {
                ev.Href = url.AbsoluteUri;
                ev.ETag = etag;
                // Only the organiser may change a meeting, and CalDAV doesn't reliably say who that is.
                ev.Locked = !calendar.Writable || ev.HasGuests;
            }
        }

        static CalEvent Find(string text, Uri url, string etag, CalendarInfo calendar, CalEvent ev)
        {
            var list = new List<CalEvent>();
            Expand(list, text, url, etag, calendar, ev.Start.AddDays(-1), ev.End.AddDays(1), new ICal.Budget());
            return list.FirstOrDefault(e => e.RecurringId == ev.RecurringId) ?? list.FirstOrDefault();
        }

        async Task<Reply> Fetch(Account account, CalEvent ev)
        {
            var reply = await Send(account, "GET", new Uri(ev.Href));
            if (reply.Status != 200) throw Failure(account, reply.Status);
            if (ev.ETag != null && reply.ETag != null && ev.ETag != reply.ETag) throw Failure(account, 412);
            return reply;
        }

        public override async Task<CalEvent> SaveAsync(Account account, CalendarInfo calendar, CalEvent ev, CalEvent original, CalendarInfo originalCalendar)
        {
            Reply reply;
            string text;
            Uri url;
            if (original == null)
            {
                var uid = Guid.NewGuid().ToString();
                url = new Uri(new Uri(calendar.RemoteId.TrimEnd('/') + "/"), uid + ".ics");
                text = ICalText.Create(ev, uid).ToString();
                reply = await Send(account, "PUT", url, text, null, null, true);
            }
            else
            {
                url = new Uri(original.Href);
                var current = await Fetch(account, original);
                var edit = ICalText.Parse(current.Text);
                edit.Update(ev, original);
                text = edit.ToString();
                reply = await Send(account, "PUT", url, text, null, current.ETag);
            }
            if (reply.Status < 200 || reply.Status > 299) throw Failure(account, reply.Status);
            return Find(text, url, reply.ETag, calendar, ev) ?? ev;
        }

        public override async Task DeleteAsync(Account account, CalendarInfo calendar, CalEvent ev)
        {
            var url = new Uri(ev.Href);
            var current = await Fetch(account, ev);
            var edit = ICalText.Parse(current.Text);
            var reply = edit.Remove(ev) ? await Send(account, "PUT", url, edit.ToString(), null, current.ETag) : await Send(account, "DELETE", url, null, null, current.ETag);
            if (reply.Status < 200 || reply.Status > 299) throw Failure(account, reply.Status);
        }
    }
}
