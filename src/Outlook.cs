using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace Calio
{
    /// <summary>Outlook.com and Microsoft 365 calendars through Microsoft Graph.</summary>
    class OutlookClient : OAuthProvider
    {
        /// <summary>
        /// Calio's own Microsoft application ID. It is public, not a secret. While it is empty, people paste one in Settings.
        /// </summary>
        internal const string BuiltInClientId = "";

        internal static string AuthUrl = "https://login.microsoftonline.com/common/oauth2/v2.0/authorize";
        internal static string TokenUrl = "https://login.microsoftonline.com/common/oauth2/v2.0/token";
        internal static string ApiBase = "https://graph.microsoft.com/v1.0";
        const string Prefer = "outlook.timezone=\"UTC\", outlook.body-content-type=\"text\"";
        const string Fields = "id,subject,start,end,isAllDay,location,body,isReminderOn,reminderMinutesBeforeStart,onlineMeeting,onlineMeetingUrl,webLink,type,seriesMasterId,attendees,isOrganizer,isCancelled";

        static readonly Dictionary<string, string> Colors = new Dictionary<string, string> {
            {"lightBlue","#4C9FFF"},{"lightGreen","#33B679"},{"lightOrange","#F4884B"},{"lightGray","#8A8A8A"},{"lightYellow","#F6BF26"},
            {"lightTeal","#1AA6A6"},{"lightPink","#E667A8"},{"lightBrown","#A1745B"},{"lightRed","#E05252"}
        };

        public override bool Configured { get { return !string.IsNullOrEmpty(ClientId); } }
        protected override string Service { get { return "Outlook"; } }
        protected override string SourceName { get { return "microsoft"; } }
        protected override string AuthAddress { get { return AuthUrl; } }
        protected override string TokenAddress { get { return TokenUrl; } }
        protected override string Scopes { get { return "offline_access https://graph.microsoft.com/Calendars.ReadWrite"; } }
        // Microsoft ignores the port only for "localhost", not for 127.0.0.1.
        protected override string RedirectHost { get { return "localhost"; } }
        protected override Dictionary<string, string> AuthExtras { get { return new Dictionary<string, string> { {"prompt", "select_account"}, {"response_mode", "query"} }; } }
        protected override string AddressOf(CalendarInfo primary) { return primary == null ? null : primary.Owner; }
        protected override string Declined { get { return "Outlook sign-in was declined. A work or school account may need approval from its administrator."; } }

        protected override Exception Failure(int status, Dictionary<string, object> reply)
        {
            return new FriendlyException("Outlook: " + (reply.Dict("error").Str("message") ?? "error " + status), status);
        }

        async Task<List<Dictionary<string, object>>> Pages(Account account, string url)
        {
            var items = new List<Dictionary<string, object>>();
            while (url != null)
            {
                var result = await Call(account, HttpMethod.Get, url, null, null, Prefer);
                items.AddRange(result.Dicts("value"));
                url = result.Str("@odata.nextLink");
                // The access token must never follow a link to another site.
                if (url != null && !url.StartsWith(ApiBase + "/", StringComparison.OrdinalIgnoreCase)) throw new FriendlyException("Outlook returned an unexpected address.");
            }
            return items;
        }

        public override async Task<List<CalendarInfo>> GetCalendarsAsync(Account account)
        {
            var items = await Pages(account, ApiBase + "/me/calendars?$top=100");
            return items.Select(c => {
                string color;
                var hex = c.Str("hexColor");
                if (string.IsNullOrEmpty(hex) && !Colors.TryGetValue(c.Str("color") ?? "", out color)) color = "#0F6CBD";
                else color = string.IsNullOrEmpty(hex) ? Colors[c.Str("color")] : hex;
                return new CalendarInfo {
                    Id = "microsoft:" + account.Email + ":" + c.Str("id"), RemoteId = c.Str("id"), Source = "microsoft", Account = account.Key,
                    Name = c.Str("name"), Color = color, Primary = c.Bool("isDefaultCalendar"), Writable = c.Bool("canEdit"), Owner = c.Dict("owner").Str("address")
                };
            }).OrderByDescending(c => c.Primary).ThenByDescending(c => c.Writable).ThenBy(c => c.Name).ToList();
        }

        static string Utc(DateTime local) { return local.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture); }

        public override async Task<List<CalEvent>> GetEventsAsync(Account account, CalendarInfo calendar, DateTime from, DateTime to)
        {
            var items = await Pages(account, ApiBase + "/me/calendars/" + Uri.EscapeDataString(calendar.RemoteId) + "/calendarView?startDateTime=" + Utc(from)
                + "&endDateTime=" + Utc(to) + "&$top=500&$select=" + Fields);
            return items.Where(i => !i.Bool("isCancelled") && i.Dict("start") != null && i.Dict("end") != null).Select(i => ToEvent(i, calendar)).ToList();
        }

        internal static CalEvent ToEvent(Dictionary<string, object> item, CalendarInfo calendar)
        {
            bool allDay = item.Bool("isAllDay");
            var type = item.Str("type");
            var location = item.Dict("location").Str("displayName");
            var description = Text.Limit(item.Dict("body").Str("content"), 10000);
            bool guests = item.Dicts("attendees").Any();
            var result = new CalEvent {
                Id = item.Str("id"), CalendarId = calendar.Id, ETag = item.Str("@odata.etag"),
                Title = string.IsNullOrWhiteSpace(item.Str("subject")) ? "(No title)" : item.Str("subject").Trim(),
                Location = location, Description = description == null ? null : description.Trim(), HtmlLink = item.Str("webLink"),
                RecurringId = item.Str("seriesMasterId"), Recurring = type == "occurrence" || type == "exception",
                AllDay = allDay, Start = ReadTime(item.Dict("start"), allDay), End = ReadTime(item.Dict("end"), allDay),
                HasGuests = guests,
                // Only the organiser's changes reach the other guests.
                Locked = !calendar.Writable || (guests && item.Get("isOrganizer") as bool? == false),
                JoinUrl = SecureLink(item.Dict("onlineMeeting").Str("joinUrl")) ?? SecureLink(item.Str("onlineMeetingUrl")) ?? Text.FindMeeting(location, description)
            };
            if (item.Bool("isReminderOn")) result.Reminders.Add(Convert.ToInt32(item.Get("reminderMinutesBeforeStart") ?? 15));
            return result;
        }

        static string SecureLink(string url) { return url != null && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url : null; }

        static DateTime ReadTime(Dictionary<string, object> time, bool allDay)
        {
            var value = DateTime.Parse(time.Str("dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            // An all-day event is midnight in its own time zone, which can be up to half a day away from UTC midnight.
            return allDay ? DateTime.SpecifyKind(value.AddHours(12).Date, DateTimeKind.Unspecified) : DateTime.SpecifyKind(value.ToLocalTime(), DateTimeKind.Unspecified);
        }

        static Dictionary<string, object> WriteTime(DateTime value, bool allDay)
        {
            return allDay
                ? new Dictionary<string, object> { {"dateTime", value.ToString("yyyy-MM-dd'T'00:00:00", CultureInfo.InvariantCulture)}, {"timeZone", "UTC"} }
                : new Dictionary<string, object> { {"dateTime", value.ToString("s", CultureInfo.InvariantCulture)}, {"timeZone", TimeZoneInfo.Local.Id} };
        }

        public override async Task<CalEvent> SaveAsync(Account account, CalendarInfo calendar, CalEvent ev, CalEvent original, CalendarInfo originalCalendar)
        {
            var body = new Dictionary<string, object>();
            if (original == null || ev.Title != original.Title) body["subject"] = ev.Title;
            if (original == null || ev.Location != original.Location) body["location"] = new Dictionary<string, object> { {"displayName", ev.Location ?? ""} };
            if (original == null || ev.Description != original.Description)
            {
                // Outlook keeps the meeting details inside the description, so replacing it would break the meeting.
                if (original != null && original.JoinUrl != null) throw new FriendlyException("Edit this meeting's description in Outlook, so its join link isn't lost.");
                body["body"] = new Dictionary<string, object> { {"contentType", "text"}, {"content", ev.Description ?? ""} };
            }
            if (original == null || ev.Start != original.Start || ev.End != original.End || ev.AllDay != original.AllDay)
            {
                body["isAllDay"] = ev.AllDay;
                body["start"] = WriteTime(ev.Start, ev.AllDay);
                body["end"] = WriteTime(ev.End, ev.AllDay);
            }
            if (original == null || ev.UseDefaultReminders != original.UseDefaultReminders || !ev.Reminders.SequenceEqual(original.Reminders))
            {
                bool on = ev.UseDefaultReminders || ev.Reminders.Count > 0;
                body["isReminderOn"] = on;
                if (on) body["reminderMinutesBeforeStart"] = ev.UseDefaultReminders ? 15 : ev.Reminders[0];
            }
            var result = original == null
                ? await Call(account, HttpMethod.Post, ApiBase + "/me/calendars/" + Uri.EscapeDataString(calendar.RemoteId) + "/events", body, null, Prefer)
                : await Call(account, new HttpMethod("PATCH"), EventPath(ev), body, original.ETag, Prefer);
            return ToEvent(result, calendar);
        }

        static string EventPath(CalEvent ev) { return ApiBase + "/me/events/" + Uri.EscapeDataString(ev.Id); }

        public override Task DeleteAsync(Account account, CalendarInfo calendar, CalEvent ev) { return Call(account, HttpMethod.Delete, EventPath(ev)); }
    }
}
