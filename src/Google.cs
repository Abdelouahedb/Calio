using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace Calio
{
    /// <summary>Official Google OAuth 2.0 (installed app, PKCE, loopback redirect) and Calendar API v3.</summary>
    class GoogleClient : OAuthProvider
    {
        internal static string AuthUrl = "https://accounts.google.com/o/oauth2/v2/auth";
        internal static string TokenUrl = "https://oauth2.googleapis.com/token";
        internal static string RevokeUrl = "https://oauth2.googleapis.com/revoke";
        internal static string ApiBase = "https://www.googleapis.com/calendar/v3";
        const string CalendarScopes = "https://www.googleapis.com/auth/calendar.events https://www.googleapis.com/auth/calendar.calendarlist.readonly";

        // Google's event palette; the API only returns these as numeric ids.
        static readonly Dictionary<string, string> EventColors = new Dictionary<string, string> {
            {"1","#7986CB"},{"2","#33B679"},{"3","#8E24AA"},{"4","#E67C73"},{"5","#F6BF26"},{"6","#F4511E"},
            {"7","#039BE5"},{"8","#616161"},{"9","#3F51B5"},{"10","#0B8043"},{"11","#D50000"}
        };

        public override bool Configured { get { return !string.IsNullOrEmpty(ClientId) && !string.IsNullOrEmpty(ClientSecret); } }
        protected override string Service { get { return "Google"; } }
        protected override string SourceName { get { return "google"; } }
        protected override string AuthAddress { get { return AuthUrl; } }
        protected override string TokenAddress { get { return TokenUrl; } }
        protected override string Scopes { get { return CalendarScopes; } }
        protected override string RedirectHost { get { return "127.0.0.1"; } }
        protected override Dictionary<string, string> AuthExtras
        {
            get { return new Dictionary<string, string> { {"access_type", "offline"}, {"prompt", "consent select_account"} }; }
        }

        protected override string AddressOf(CalendarInfo primary) { return primary == null || !primary.Primary ? null : primary.RemoteId; }

        protected override void CheckGranted(Dictionary<string, object> token)
        {
            if (!(token.Str("scope") ?? Scopes).Contains("calendar.events"))
                throw new FriendlyException("Calendar access wasn't granted. Sign in again and tick both calendar permissions.");
        }

        public override Task RevokeAsync(Account account)
        {
            return Post(RevokeUrl, new Dictionary<string, string> { { "token", account.RefreshToken } });
        }

        protected override Exception Failure(int status, Dictionary<string, object> reply)
        {
            var message = reply.Dict("error").Str("message");
            if (status == 403 && message != null && message.Contains("has not been used"))
                return new FriendlyException("Enable the Google Calendar API in your Google Cloud project.", status);
            return new FriendlyException("Google Calendar: " + (message ?? "error " + status), status);
        }

        async Task<List<Dictionary<string, object>>> Pages(Account account, string path, Dictionary<string, string> query)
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

        public override async Task<List<CalendarInfo>> GetCalendarsAsync(Account account)
        {
            var items = await Pages(account, ApiBase + "/users/me/calendarList", new Dictionary<string, string> { { "maxResults", "250" } });
            return items.Select(c => {
                var role = c.Str("accessRole");
                return new CalendarInfo {
                    Id = "google:" + account.Email + ":" + c.Str("id"), RemoteId = c.Str("id"), Source = "google", Account = account.Key,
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

        static string EventsPath(CalendarInfo calendar) { return ApiBase + "/calendars/" + Uri.EscapeDataString(calendar.RemoteId) + "/events"; }

        public override async Task<List<CalEvent>> GetEventsAsync(Account account, CalendarInfo calendar, DateTime from, DateTime to)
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

        public override async Task<CalEvent> SaveAsync(Account account, CalendarInfo calendar, CalEvent ev, CalEvent original, CalendarInfo originalCalendar)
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

        public override Task DeleteAsync(Account account, CalendarInfo calendar, CalEvent ev)
        {
            return Call(account, HttpMethod.Delete, EventsPath(calendar) + "/" + Uri.EscapeDataString(ev.Id));
        }
    }
}
