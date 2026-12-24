using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace Calio
{
    public class CalendarInfo
    {
        public const string LocalId = "local";
        public string Id { get; set; }
        public string RemoteId { get; set; }
        public string Name { get; set; }
        string color = "#7986CB";
        /// <summary>Only plain hex is kept: WPF colour strings can also reference files.</summary>
        public string Color { get { return color; } set { color = Text.SafeColor(value); } }
        public string Source { get; set; }
        public string Account { get; set; }
        /// <summary>The owner's address, where the service gives one.</summary>
        public string Owner { get; set; }
        public bool Writable { get; set; }
        public bool Primary { get; set; }
        public List<int> DefaultReminders { get; set; }

        internal bool Online { get { return Source == "google" || Source == "microsoft" || Source == "caldav"; } }

        public CalendarInfo() { DefaultReminders = new List<int>(); }
        public override string ToString() { return Name; }
    }

    public class CalEvent
    {
        public string Id, CalendarId, Title, Location, Description, Color, HtmlLink, JoinUrl, RecurringId, ETag, Href;
        public DateTime Start, End;
        public bool AllDay, Recurring, HasGuests, Locked, UseDefaultReminders;
        public List<int> Reminders = new List<int>();

        public DateTime EffectiveEnd { get { return End > Start ? End : Start.AddMinutes(1); } }
        public DateTime LastDay { get { return EffectiveEnd.AddTicks(-1).Date; } }
        public bool IsOngoing(DateTime now) { return !AllDay && Start <= now && now < End; }
        public bool Covers(DateTime day) { return Start < day.AddDays(1) && EffectiveEnd > day; }

        public CalEvent Clone()
        {
            var copy = (CalEvent)MemberwiseClone();
            copy.Reminders = new List<int>(Reminders);
            return copy;
        }

        public Dictionary<string, object> ToDict()
        {
            return new Dictionary<string, object> {
                {"id", Id}, {"cal", CalendarId}, {"title", Title}, {"loc", Location}, {"desc", Description},
                {"color", Color}, {"link", HtmlLink}, {"join", JoinUrl}, {"rid", RecurringId}, {"etag", ETag}, {"href", Href},
                {"start", Start.ToString("s", CultureInfo.InvariantCulture)}, {"end", End.ToString("s", CultureInfo.InvariantCulture)},
                {"allDay", AllDay}, {"rec", Recurring}, {"guests", HasGuests}, {"locked", Locked},
                {"defRem", UseDefaultReminders}, {"rem", Reminders}
            };
        }

        public static CalEvent FromDict(Dictionary<string, object> d)
        {
            return new CalEvent {
                Id = d.Str("id"), CalendarId = d.Str("cal"), Title = d.Str("title"), Location = d.Str("loc"),
                Description = d.Str("desc"), Color = d.Str("color") == null ? null : Text.SafeColor(d.Str("color")), HtmlLink = d.Str("link"), JoinUrl = d.Str("join"),
                RecurringId = d.Str("rid"), ETag = d.Str("etag"), Href = d.Str("href"),
                Start = DateTime.Parse(d.Str("start"), CultureInfo.InvariantCulture),
                End = DateTime.Parse(d.Str("end"), CultureInfo.InvariantCulture),
                AllDay = d.Bool("allDay"), Recurring = d.Bool("rec"), HasGuests = d.Bool("guests"), Locked = d.Bool("locked"),
                UseDefaultReminders = d.Bool("defRem"), Reminders = d.List("rem").Select(Convert.ToInt32).ToList()
            };
        }
    }

    static class DictExtensions
    {
        public static object Get(this Dictionary<string, object> d, string key)
        {
            object value;
            return d != null && d.TryGetValue(key, out value) ? value : null;
        }
        public static string Str(this Dictionary<string, object> d, string key) { return d.Get(key) as string; }
        public static bool Bool(this Dictionary<string, object> d, string key) { return d.Get(key) as bool? ?? false; }
        public static Dictionary<string, object> Dict(this Dictionary<string, object> d, string key) { return d.Get(key) as Dictionary<string, object>; }
        public static IEnumerable<object> List(this Dictionary<string, object> d, string key)
        {
            var list = d.Get(key) as System.Collections.IEnumerable;
            return list == null || list is string ? Enumerable.Empty<object>() : list.Cast<object>();
        }
        public static IEnumerable<Dictionary<string, object>> Dicts(this Dictionary<string, object> d, string key)
        {
            return d.List(key).OfType<Dictionary<string, object>>();
        }
    }

    static class Text
    {
        static readonly Regex Meeting = new Regex(
            @"https://(?:meet\.google\.com/[a-z]{3}-[a-z]{4}-[a-z]{3}|teams\.microsoft\.com/(?:l/meetup-join|meet)/|teams\.live\.com/meet/|(?:[\w-]+\.)*zoom\.us/(?:j|my|w)/)[^\s""'<>\\)]*",
            RegexOptions.IgnoreCase);

        public static string SafeColor(string value)
        {
            return value != null && Regex.IsMatch(value, @"\A#(?:[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})\z") ? value : "#7986CB";
        }

        public static string Limit(string value, int length)
        {
            return value == null || value.Length <= length ? value : value.Substring(0, length) + "…";
        }

        static bool IsHost(Uri uri, string domain)
        {
            return uri.Host == domain || uri.Host.EndsWith("." + domain, StringComparison.Ordinal);
        }

        public static string FindMeeting(params string[] sources)
        {
            foreach (var source in sources)
            {
                if (string.IsNullOrEmpty(source)) continue;
                try
                {
                    var match = Meeting.Match(WebUtility.HtmlDecode(source));
                    if (match.Success) return match.Value;
                }
                catch (RegexMatchTimeoutException) { }
            }
            return null;
        }

        public static string MeetingName(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return "meeting";
            if (uri.Host == "meet.google.com") return "Google Meet";
            if (IsHost(uri, "zoom.us")) return "Zoom";
            if (uri.Host == "teams.microsoft.com" || uri.Host == "teams.live.com") return "Teams";
            return uri.Host;
        }

        public static string Plain(string html)
        {
            if (string.IsNullOrEmpty(html)) return "";
            try { return StripHtml(html); }
            catch (RegexMatchTimeoutException) { return html; }
        }

        static string StripHtml(string html)
        {
            if (!Regex.IsMatch(html, @"<[a-zA-Z/][^>]*>|&\w+;|&#\d+;")) return html.Trim();
            var text = Regex.Replace(html, @"<br\s*/?>|</p>|</div>|</li>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<li[^>]*>", "• ", RegexOptions.IgnoreCase);
            text = WebUtility.HtmlDecode(Regex.Replace(text, @"<[a-zA-Z/][^>]*>", ""));
            return Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
        }

        public static bool TryTime(string input, out TimeSpan time)
        {
            time = TimeSpan.Zero;
            var match = Regex.Match((input ?? "").Trim().ToLowerInvariant(), @"^(\d{1,2})(?:\s*[:h.]\s*(\d{2})?|(\d{2}))?\s*([ap])?\.?\s*m?\.?$");
            if (!match.Success) return false;
            int hour = int.Parse(match.Groups[1].Value);
            var minuteText = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
            int minute = minuteText == "" ? 0 : int.Parse(minuteText);
            if (match.Groups[4].Success)
            {
                if (hour < 1 || hour > 12) return false;
                hour = hour % 12 + (match.Groups[4].Value == "p" ? 12 : 0);
            }
            if (hour > 23 || minute > 59) return false;
            time = new TimeSpan(hour, minute, 0);
            return true;
        }

        public static string Reminder(int minutes)
        {
            if (minutes == 0) return "At start time";
            if (minutes % 10080 == 0) return Plural(minutes / 10080, "week") + " before";
            if (minutes % 1440 == 0) return Plural(minutes / 1440, "day") + " before";
            if (minutes % 60 == 0) return Plural(minutes / 60, "hour") + " before";
            return minutes + " min before";
        }

        static string Plural(int n, string unit) { return n + " " + unit + (n == 1 ? "" : "s"); }
    }
}
