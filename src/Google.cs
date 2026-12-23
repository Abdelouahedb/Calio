using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Calio
{
    public class GoogleAccount
    {
        public string Email { get; set; }
        public string RefreshToken { get; set; }
        public bool NeedsSignIn { get; set; }
        internal string AccessToken;
        internal DateTime Expires;
    }

    class FriendlyException : Exception
    {
        public readonly int Status;
        public FriendlyException(string message, int status = 0) : base(message) { Status = status; }
    }

    static class Edge
    {
        public static void Open(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != "https") return;
            string path = null;
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
                using (var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe"))
                    if (path == null && key != null) path = key.GetValue(null) as string;
            if (path != null && File.Exists(path)) Process.Start(new ProcessStartInfo(path, "\"" + uri.AbsoluteUri.Replace("\\", "%5C") + "\"") { UseShellExecute = false });
            else Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
    }

    /// <summary>Official Google OAuth 2.0 (installed app, PKCE, loopback redirect) and Calendar API v3.</summary>
    class GoogleClient
    {
        internal static string AuthUrl = "https://accounts.google.com/o/oauth2/v2/auth";
        internal static string TokenUrl = "https://oauth2.googleapis.com/token";
        internal static string RevokeUrl = "https://oauth2.googleapis.com/revoke";
        internal static string ApiBase = "https://www.googleapis.com/calendar/v3";
        internal static Action<string> OpenBrowser = Edge.Open;
        const string Scopes = "https://www.googleapis.com/auth/calendar.events https://www.googleapis.com/auth/calendar.calendarlist.readonly";

        // Google's event palette; the API only returns these as numeric ids.
        static readonly Dictionary<string, string> EventColors = new Dictionary<string, string> {
            {"1","#7986CB"},{"2","#33B679"},{"3","#8E24AA"},{"4","#E67C73"},{"5","#F6BF26"},{"6","#F4511E"},
            {"7","#039BE5"},{"8","#616161"},{"9","#3F51B5"},{"10","#0B8043"},{"11","#D50000"}
        };

        readonly HttpClient http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) {
            Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 64000000
        };
        public string ClientId, ClientSecret;

        public bool Configured { get { return !string.IsNullOrEmpty(ClientId) && !string.IsNullOrEmpty(ClientSecret); } }

        static string Random64(int bytes)
        {
            var data = new byte[bytes];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(data);
            return Base64Url(data);
        }

        static string Base64Url(byte[] data) { return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }

        static string Query(Dictionary<string, string> values)
        {
            return string.Join("&", values.Where(p => p.Value != null).Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
        }

        public async Task<GoogleAccount> SignInAsync(CancellationToken cancel)
        {
            var verifier = Random64(48);
            var state = Random64(24);
            string challenge;
            using (var sha = SHA256.Create()) challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var redirect = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
                OpenBrowser(AuthUrl + "?" + Query(new Dictionary<string, string> {
                    {"client_id", ClientId}, {"redirect_uri", redirect}, {"response_type", "code"}, {"scope", Scopes},
                    {"code_challenge", challenge}, {"code_challenge_method", "S256"}, {"state", state},
                    {"access_type", "offline"}, {"prompt", "consent select_account"}
                }));
                string code;
                using (cancel.Register(listener.Stop))
                {
                    try { code = await WaitForCode(listener, state); }
                    catch (Exception)
                    {
                        if (cancel.IsCancellationRequested) throw new FriendlyException("Sign-in was cancelled or timed out.");
                        throw;
                    }
                }
                var token = await TokenRequest(new Dictionary<string, string> {
                    {"client_id", ClientId}, {"client_secret", ClientSecret}, {"code", code}, {"code_verifier", verifier},
                    {"grant_type", "authorization_code"}, {"redirect_uri", redirect}
                });
                if (!(token.Str("scope") ?? Scopes).Contains("calendar.events"))
                    throw new FriendlyException("Calendar access wasn't granted. Sign in again and tick both calendar permissions.");
                var account = new GoogleAccount { RefreshToken = token.Str("refresh_token") };
                if (account.RefreshToken == null) throw new FriendlyException("Google didn't return a long-term sign-in. Please try again.");
                Remember(account, token);
                var calendars = await GetCalendarsAsync(account);
                var primary = calendars.FirstOrDefault(c => c.Primary);
                account.Email = primary == null ? "Google account" : primary.RemoteId;
                return account;
            }
            finally { listener.Stop(); }
        }

        static async Task<string> WaitForCode(TcpListener listener, string state)
        {
            while (true)
                using (var client = await listener.AcceptTcpClientAsync())
                {
                    client.ReceiveTimeout = 5000;
                    var stream = client.GetStream();
                    var buffer = new byte[8192];
                    var read = stream.ReadAsync(buffer, 0, buffer.Length);
                    // Browsers open speculative connections that never send anything.
                    if (await Task.WhenAny(read, Task.Delay(3000)) != read || read.IsFaulted) continue;
                    var line = Encoding.ASCII.GetString(buffer, 0, read.Result).Split('\r')[0].Split(' ');
                    if (line.Length < 2) continue;
                    int mark = line[1].IndexOf('?');
                    var query = (mark < 0 ? "" : line[1].Substring(mark + 1)).Split('&').Select(p => p.Split('='))
                        .Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1].Replace('+', ' ')));
                    bool ours = query.ContainsKey("state") && query["state"] == state;
                    bool ok = ours && query.ContainsKey("code");
                    var body = "<!doctype html><meta charset=utf-8><title>Calio</title><body style=\"font:16px 'Segoe UI Variable','Segoe UI';display:grid;place-items:center;height:90vh;background:#202020;color:#fff\"><div><h2>"
                        + (ok ? "Calio is connected" : "Sign-in didn't finish") + "</h2><p>You can close this tab.</p></div>";
                    var bytes = Encoding.UTF8.GetBytes("HTTP/1.1 " + (ours ? "200 OK" : "404 Not Found")
                        + "\r\nContent-Type: text/html; charset=utf-8\r\nConnection: close\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n\r\n" + body);
                    await stream.WriteAsync(bytes, 0, bytes.Length);
                    if (ok) return query["code"];
                    if (ours) throw new FriendlyException("Google sign-in was declined.");
                }
        }

        async Task<Dictionary<string, object>> TokenRequest(Dictionary<string, string> form)
        {
            using (var response = await http.PostAsync(TokenUrl, new FormUrlEncodedContent(form)))
            {
                var json = SafeRead(await response.Content.ReadAsStringAsync());
                if (response.IsSuccessStatusCode) return json;
                var error = json.Str("error");
                if (error == "invalid_grant") throw new FriendlyException("Google sign-in expired. Sign in again in Settings.", 401);
                if (error == "invalid_client") throw new FriendlyException("Google rejected the client ID or secret. Check them in Settings.");
                throw new FriendlyException("Google sign-in failed (" + (error ?? ((int)response.StatusCode).ToString()) + ").", (int)response.StatusCode);
            }
        }

        static Dictionary<string, object> SafeRead(string text)
        {
            try { return Json.Read(text); }
            catch (ArgumentException) { return new Dictionary<string, object>(); }
        }

        static void Remember(GoogleAccount account, Dictionary<string, object> token)
        {
            account.AccessToken = token.Str("access_token");
            account.Expires = DateTime.UtcNow.AddSeconds(Convert.ToInt32(token.Get("expires_in") ?? 3600) - 60);
            account.NeedsSignIn = false;
        }

        public async Task RevokeAsync(GoogleAccount account)
        {
            using (await http.PostAsync(RevokeUrl, new FormUrlEncodedContent(new Dictionary<string, string> { { "token", account.RefreshToken } }))) { }
        }

        async Task<Dictionary<string, object>> Call(GoogleAccount account, HttpMethod method, string path, object body = null, string etag = null)
        {
            for (int attempt = 0; ; attempt++)
            {
                if (account.AccessToken == null || DateTime.UtcNow >= account.Expires)
                {
                    try
                    {
                        Remember(account, await TokenRequest(new Dictionary<string, string> {
                            {"client_id", ClientId}, {"client_secret", ClientSecret}, {"refresh_token", account.RefreshToken}, {"grant_type", "refresh_token"}
                        }));
                    }
                    catch (FriendlyException e)
                    {
                        if (e.Status == 401) account.NeedsSignIn = true;
                        throw;
                    }
                }
                using (var request = new HttpRequestMessage(method, ApiBase + path))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);
                    if (etag != null) request.Headers.TryAddWithoutValidation("If-Match", etag);
                    if (body != null) request.Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json");
                    using (var response = await http.SendAsync(request))
                    {
                        var text = await response.Content.ReadAsStringAsync();
                        if (response.IsSuccessStatusCode) return text == "" ? null : await Task.Run(() => SafeRead(text));
                        int status = (int)response.StatusCode;
                        if (status == 401 && attempt == 0) { account.AccessToken = null; continue; }
                        if (status == 412) throw new FriendlyException("This event changed in Google Calendar. It has been refreshed; please try again.", status);
                        if (status == 404 || status == 410) throw new FriendlyException("This event no longer exists in Google Calendar.", status);
                        var message = SafeRead(text).Dict("error").Str("message");
                        if (status == 403 && message != null && message.Contains("has not been used"))
                            throw new FriendlyException("Enable the Google Calendar API in your Google Cloud project.", status);
                        throw new FriendlyException("Google Calendar: " + (message ?? "error " + status), status);
                    }
                }
            }
        }

        async Task<List<Dictionary<string, object>>> Pages(GoogleAccount account, string path, Dictionary<string, string> query)
        {
            var items = new List<Dictionary<string, object>>();
            string page = null;
            do
            {
                query["pageToken"] = page;
                var result = await Call(account, HttpMethod.Get, path + "?" + Query(query));
                items.AddRange(result.Dicts("items"));
                page = result.Str("nextPageToken");
            } while (page != null);
            return items;
        }

        public async Task<List<CalendarInfo>> GetCalendarsAsync(GoogleAccount account)
        {
            var items = await Pages(account, "/users/me/calendarList", new Dictionary<string, string> { { "maxResults", "250" } });
            return items.Select(c => {
                var role = c.Str("accessRole");
                return new CalendarInfo {
                    Id = "google:" + account.Email + ":" + c.Str("id"), RemoteId = c.Str("id"), Source = "google", Account = account.Email,
                    Name = c.Str("summaryOverride") ?? c.Str("summary"), Color = c.Str("backgroundColor") ?? "#4285F4",
                    Primary = c.Bool("primary"), Writable = role == "owner" || role == "writer",
                    DefaultReminders = Popups(c.Dicts("defaultReminders"))
                };
            }).OrderByDescending(c => c.Primary).ThenByDescending(c => c.Writable).ThenBy(c => c.Name).ToList();
        }

        static List<int> Popups(IEnumerable<Dictionary<string, object>> reminders)
        {
            return reminders.Where(r => r.Str("method") == "popup").Select(r => Convert.ToInt32(r.Get("minutes"))).ToList();
        }

        static string Utc(DateTime local) { return local.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture); }

        static string EventsPath(CalendarInfo calendar) { return "/calendars/" + Uri.EscapeDataString(calendar.RemoteId) + "/events"; }

        public async Task<List<CalEvent>> GetEventsAsync(GoogleAccount account, CalendarInfo calendar, DateTime from, DateTime to)
        {
            var items = await Pages(account, EventsPath(calendar), new Dictionary<string, string> {
                {"singleEvents", "true"}, {"maxResults", "2500"}, {"timeMin", Utc(from)}, {"timeMax", Utc(to)}
            });
            return await Task.Run(() => items.Where(i => i.Str("status") != "cancelled" && i.Dict("start") != null).Select(i => ToEvent(i, calendar)).ToList());
        }

        internal static CalEvent ToEvent(Dictionary<string, object> item, CalendarInfo calendar)
        {
            var start = item.Dict("start");
            var end = item.Dict("end") ?? start;
            var reminders = item.Dict("reminders");
            var video = item.Dict("conferenceData").Dicts("entryPoints").FirstOrDefault(e => e.Str("entryPointType") == "video");
            var type = item.Str("eventType");
            string color;
            return new CalEvent {
                Id = item.Str("id"), CalendarId = calendar.Id, ETag = item.Str("etag"),
                Title = string.IsNullOrWhiteSpace(item.Str("summary")) ? "(No title)" : item.Str("summary").Trim(),
                Location = item.Str("location"), Description = item.Str("description"), HtmlLink = item.Str("htmlLink"),
                RecurringId = item.Str("recurringEventId"), Recurring = item.Str("recurringEventId") != null,
                AllDay = start.Str("date") != null, Start = ReadTime(start), End = ReadTime(end),
                Color = item.Str("colorId") != null && EventColors.TryGetValue(item.Str("colorId"), out color) ? color : null,
                HasGuests = item.Dicts("attendees").Any(a => !a.Bool("self")),
                Locked = !calendar.Writable || item.Bool("locked") || type == "birthday" || type == "fromGmail",
                UseDefaultReminders = reminders == null || reminders.Bool("useDefault"),
                Reminders = Popups(reminders.Dicts("overrides")),
                JoinUrl = item.Str("hangoutLink") ?? (video == null ? null : video.Str("uri"))
                    ?? Text.FindMeeting(item.Str("location"), item.Str("description"))
            };
        }

        static DateTime ReadTime(Dictionary<string, object> time)
        {
            var date = time.Str("date");
            return date != null ? DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)
                : DateTime.SpecifyKind(DateTimeOffset.Parse(time.Str("dateTime"), CultureInfo.InvariantCulture).LocalDateTime, DateTimeKind.Unspecified);
        }

        static Dictionary<string, object> WriteTime(DateTime value, bool allDay)
        {
            // The unused field is sent as null so an event can switch between timed and all-day.
            return new Dictionary<string, object> {
                {"date", allDay ? value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null},
                {"dateTime", allDay ? null : Utc(DateTime.SpecifyKind(value, DateTimeKind.Local))}
            };
        }

        public async Task<CalEvent> SaveAsync(GoogleAccount account, CalendarInfo calendar, CalEvent ev, CalEvent original, CalendarInfo originalCalendar)
        {
            var body = new Dictionary<string, object>();
            if (original == null || ev.Title != original.Title) body["summary"] = ev.Title;
            if (original == null || ev.Location != original.Location) body["location"] = ev.Location ?? "";
            if (original == null || ev.Description != original.Description) body["description"] = ev.Description ?? "";
            if (original == null || ev.Start != original.Start || ev.End != original.End || ev.AllDay != original.AllDay)
            {
                body["start"] = WriteTime(ev.Start, ev.AllDay);
                body["end"] = WriteTime(ev.End, ev.AllDay);
            }
            if (original == null || ev.UseDefaultReminders != original.UseDefaultReminders || !ev.Reminders.SequenceEqual(original.Reminders))
                body["reminders"] = new Dictionary<string, object> {
                    {"useDefault", ev.UseDefaultReminders},
                    {"overrides", ev.UseDefaultReminders ? new List<object>() : ev.Reminders.Select(m => (object)new Dictionary<string, object> { {"method", "popup"}, {"minutes", m} }).ToList()}
                };
            if (original == null) return ToEvent(await Call(account, HttpMethod.Post, EventsPath(calendar), body), calendar);
            var etag = original.ETag;
            if (calendar.Id != originalCalendar.Id)
            {
                var moved = await Call(account, HttpMethod.Post, EventsPath(originalCalendar) + "/" + Uri.EscapeDataString(ev.Id)
                    + "/move?destination=" + Uri.EscapeDataString(calendar.RemoteId), new Dictionary<string, object>());
                etag = moved.Str("etag");
                if (body.Count == 0) return ToEvent(moved, calendar);
            }
            return ToEvent(await Call(account, new HttpMethod("PATCH"), EventsPath(calendar) + "/" + Uri.EscapeDataString(ev.Id), body, etag), calendar);
        }

        public Task DeleteAsync(GoogleAccount account, CalendarInfo calendar, CalEvent ev)
        {
            return Call(account, HttpMethod.Delete, EventsPath(calendar) + "/" + Uri.EscapeDataString(ev.Id));
        }
    }
}
