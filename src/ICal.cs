using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Calio
{
    /// <summary>Reads iCalendar text and expands recurring events into local-time occurrences.</summary>
    static class ICal
    {
        // Feeds are untrusted input, so the work and memory one feed can cost is bounded.
        const int MaxEvents = 50000, MaxSteps = 3000000, MaxRuleLength = 500;

        internal class Budget
        {
            int left = MaxSteps;
            public void Spend() { if (--left < 0) throw new FriendlyException("This calendar is too large for Calio."); }
        }

        class Prop
        {
            public string Name, Value;
            public Dictionary<string, string> Params = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        class Item
        {
            public List<Prop> Props = new List<Prop>();
            public List<int> Alarms = new List<int>();
            public Prop Get(string name) { return Props.FirstOrDefault(p => p.Name == name); }
            public string Value(string name) { var p = Get(name); return p == null ? null : p.Value; }
            public string Text(string name) { var v = Value(name); return v == null ? null : Unescape(v); }
        }

        struct Stamp
        {
            public DateTime Wall;
            public bool DateOnly, Utc;
            public TimeZoneInfo Zone;
            public DateTime ToLocal(DateTime wall)
            {
                if (DateOnly) return wall;
                if (Utc) return DateTime.SpecifyKind(wall, DateTimeKind.Utc).ToLocalTime();
                if (Zone == null) return wall;
                if (Zone.IsInvalidTime(wall)) wall = wall.AddHours(1);
                return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(wall, DateTimeKind.Unspecified), Zone, TimeZoneInfo.Local);
            }
        }

        public static bool LooksValid(string text) { return text.Contains("BEGIN:VCALENDAR") && text.Contains("END:VCALENDAR"); }

        public static string CalendarName(string text)
        {
            var match = Regex.Match(text, @"^X-WR-CALNAME[^:]*:(.+?)\r?$", RegexOptions.Multiline);
            return match.Success ? Unescape(match.Groups[1].Value).Trim() : null;
        }

        public static List<CalEvent> Expand(string text, string calendarId, DateTime from, DateTime to)
        {
            var result = new List<CalEvent>();
            Expand(result, text, calendarId, from, to, new Budget());
            return result;
        }

        public static void Expand(List<CalEvent> result, string text, string calendarId, DateTime from, DateTime to, Budget budget)
        {
            foreach (var group in Parse(text).Where(i => i.Get("DTSTART") != null).GroupBy(i => i.Value("UID") ?? Guid.NewGuid().ToString()))
            {
                try { AddGroup(result, group, calendarId, from, to, budget); }
                catch (FormatException) { } // skip a malformed event, keep the rest
                catch (OverflowException) { }
                catch (ArgumentException) { }
            }
        }

        /// <summary>The single events in a file, ready to be saved as new ones. Repeating events are only counted.</summary>
        public static List<CalEvent> ReadFile(string text, out int repeating)
        {
            if (!LooksValid(text)) throw new FriendlyException("That file isn't a calendar file.");
            var result = new List<CalEvent>();
            var budget = new Budget();
            repeating = 0;
            foreach (var group in Parse(text).Where(i => i.Get("DTSTART") != null).GroupBy(i => i.Value("UID") ?? Guid.NewGuid().ToString()))
            {
                if (group.Any(i => i.Get("RRULE") != null || i.Get("RDATE") != null || i.Get("RECURRENCE-ID") != null)) { repeating++; continue; }
                try { AddGroup(result, group, null, DateTime.MinValue, DateTime.MaxValue, budget); }
                catch (FormatException) { }
                catch (OverflowException) { }
                catch (ArgumentException) { }
            }
            foreach (var ev in result)
            {
                ev.Id = null;
                ev.Locked = ev.HasGuests = false; // guests in the file are never invited
                if (ev.AllDay && ev.End <= ev.Start) ev.End = ev.Start.AddDays(1);
                // Google accepts up to five reminders, at most four weeks ahead.
                ev.Reminders = ev.Reminders.Where(m => m <= 40320).Take(5).ToList();
                ev.UseDefaultReminders = ev.Reminders.Count == 0;
            }
            return result.OrderBy(e => e.Start).ToList();
        }

        static void AddGroup(List<CalEvent> result, IEnumerable<Item> group, string calendarId, DateTime from, DateTime to, Budget budget)
        {
            var overrides = new Dictionary<DateTime, Item>();
            foreach (var item in group.Where(i => i.Get("RECURRENCE-ID") != null))
            {
                var id = ParseStamp(item.Get("RECURRENCE-ID"));
                overrides[id.ToLocal(id.Wall)] = item;
            }
            foreach (var item in group.Where(i => i.Get("RECURRENCE-ID") == null))
                AddSeries(result, item, overrides, calendarId, from, to, budget);
            foreach (var item in overrides.Values)
            {
                var start = ParseStamp(item.Get("DTSTART"));
                Add(result, item, start, start.Wall, calendarId, from, to, item.Value("RECURRENCE-ID").Trim());
            }
        }

        static void AddSeries(List<CalEvent> result, Item item, Dictionary<DateTime, Item> overrides, string calendarId, DateTime from, DateTime to, Budget budget)
        {
            var start = ParseStamp(item.Get("DTSTART"));
            var rule = item.Value("RRULE");
            if (rule != null && rule.Length > MaxRuleLength) return;
            var skip = new HashSet<DateTime>(Stamps(item, "EXDATE", start));
            var starts = new SortedSet<DateTime> { start.Wall };
            foreach (var extra in item.Props.Where(p => p.Name == "RDATE").SelectMany(p => Split(p)).Select(ParseStamp))
                starts.Add(InZone(extra, start));
            bool recurring = rule != null || starts.Count > 1;
            if (rule != null)
                foreach (var date in Recurrence.Expand(rule, start.Wall, until => InZone(until, start), to.AddDays(2), budget))
                    starts.Add(date);
            foreach (var wall in starts)
            {
                var local = start.ToLocal(wall);
                if (skip.Contains(local) || overrides.ContainsKey(local)) continue;
                Add(result, item, start, wall, calendarId, from, to, !recurring ? null
                    : wall.ToString(start.DateOnly ? "yyyyMMdd" : "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture) + (start.Utc ? "Z" : ""));
            }
        }

        static IEnumerable<Prop> Split(Prop p)
        {
            return p.Value.Split(',').Select(v => new Prop { Name = p.Name, Value = v.Split('/')[0], Params = p.Params });
        }

        static IEnumerable<DateTime> Stamps(Item item, string name, Stamp series)
        {
            foreach (var part in item.Props.Where(p => p.Name == name).SelectMany(p => Split(p)))
            {
                var stamp = ParseStamp(part);
                yield return stamp.DateOnly && !series.DateOnly ? series.ToLocal(stamp.Wall + series.Wall.TimeOfDay) : stamp.ToLocal(stamp.Wall);
            }
        }

        static DateTime InZone(Stamp value, Stamp target)
        {
            if (target.DateOnly) return value.Wall.Date;
            if (value.DateOnly) return value.Wall.AddDays(1).AddSeconds(-1);
            if (!value.Utc) return value.Wall;
            if (target.Utc) return value.Wall;
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(value.Wall, DateTimeKind.Utc), target.Zone ?? TimeZoneInfo.Local);
        }

        static void Add(List<CalEvent> result, Item item, Stamp start, DateTime wall, string calendarId, DateTime from, DateTime to, string recurringId)
        {
            if (string.Equals(item.Value("STATUS"), "CANCELLED", StringComparison.OrdinalIgnoreCase)) return;
            var localStart = start.ToLocal(wall);
            DateTime localEnd;
            var endProp = item.Get("DTEND");
            if (endProp != null)
            {
                var end = ParseStamp(endProp);
                localEnd = start.DateOnly
                    ? localStart + (end.Wall - start.Wall)
                    : localStart + (end.ToLocal(end.Wall) - start.ToLocal(start.Wall));
            }
            else localEnd = item.Value("DURATION") != null ? localStart + Duration(item.Value("DURATION")) : start.DateOnly ? localStart.AddDays(1) : localStart;
            if (localEnd < localStart) localEnd = localStart;
            if (localStart >= to || localEnd < from || (localEnd == from && localEnd != localStart)) return;
            if (result.Count >= MaxEvents) throw new FriendlyException("This calendar is too large for Calio.");
            var description = Calio.Text.Limit(item.Text("DESCRIPTION"), 10000);
            var location = Calio.Text.Limit(item.Text("LOCATION"), 1000);
            var title = Calio.Text.Limit((item.Text("SUMMARY") ?? "").Trim(), 500);
            result.Add(new CalEvent {
                Id = (item.Value("UID") ?? "") + "@" + localStart.ToString("s", CultureInfo.InvariantCulture),
                CalendarId = calendarId, Title = title == "" ? "Busy" : title,
                Location = location, Description = description, Start = localStart, End = localEnd, AllDay = start.DateOnly,
                Recurring = recurringId != null, RecurringId = recurringId, HasGuests = item.Get("ATTENDEE") != null, Locked = true, Reminders = item.Alarms.ToList(),
                JoinUrl = Text.FindMeeting(item.Text("X-GOOGLE-CONFERENCE"), item.Text("URL"), location, description)
            });
        }

        static List<Item> Parse(string text)
        {
            var items = new List<Item>();
            Item current = null;
            bool alarm = false;
            foreach (var line in Regex.Replace(text, @"\r?\n[ \t]", "").Split('\n'))
            {
                var trimmed = line.TrimEnd('\r');
                if (trimmed == "BEGIN:VEVENT") { current = new Item(); continue; }
                if (current == null) continue;
                if (trimmed == "END:VEVENT") { items.Add(current); current = null; alarm = false; continue; }
                if (trimmed == "BEGIN:VALARM") { alarm = true; continue; }
                if (trimmed == "END:VALARM") { alarm = false; continue; }
                var prop = ParseLine(trimmed);
                if (prop == null) continue;
                if (!alarm) current.Props.Add(prop);
                else if (prop.Name == "TRIGGER" && Regex.IsMatch(prop.Value, @"^-?P") && !prop.Params.ContainsKey("RELATED"))
                {
                    var before = -(int)Duration(prop.Value).TotalMinutes;
                    if (before >= 0 && !current.Alarms.Contains(before)) current.Alarms.Add(before);
                }
            }
            return items;
        }

        /// <summary>The colon that ends the property name and its parameters; quoted parameters may contain others.</summary>
        internal static int ColonOf(string line)
        {
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '"') quoted = !quoted;
                else if (line[i] == ':' && !quoted) return i;
            }
            return -1;
        }

        static Prop ParseLine(string line)
        {
            int colon = ColonOf(line);
            if (colon < 0) return null;
            var head = Regex.Matches(line.Substring(0, colon), @"(?:[^;""]|""[^""]*"")+").Cast<Match>().Select(m => m.Value).ToList();
            if (head.Count == 0) return null;
            var prop = new Prop { Name = head[0].ToUpperInvariant(), Value = line.Substring(colon + 1) };
            foreach (var part in head.Skip(1))
            {
                int eq = part.IndexOf('=');
                if (eq > 0) prop.Params[part.Substring(0, eq)] = part.Substring(eq + 1).Trim('"');
            }
            return prop;
        }

        static string Unescape(string value)
        {
            return Regex.Replace(value, @"\\(.)", m => m.Groups[1].Value == "n" || m.Groups[1].Value == "N" ? "\n" : m.Groups[1].Value);
        }

        static Stamp ParseStamp(Prop prop)
        {
            var value = prop.Value.Trim();
            if (value.Length == 8)
                return new Stamp { Wall = DateTime.ParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture), DateOnly = true };
            bool utc = value.EndsWith("Z");
            var wall = DateTime.ParseExact(value.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
            string tzid;
            return new Stamp { Wall = wall, Utc = utc, Zone = !utc && prop.Params.TryGetValue("TZID", out tzid) ? Zone(tzid) : null };
        }

        static TimeSpan Duration(string value)
        {
            var m = Regex.Match(value, @"^([+-])?P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$");
            Func<int, int> n = i => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0;
            var span = new TimeSpan(n(2) * 7 + n(3), n(4), n(5), n(6));
            return m.Groups[1].Value == "-" ? span.Negate() : span;
        }

        static readonly Dictionary<string, TimeZoneInfo> Zones = new Dictionary<string, TimeZoneInfo>();

        internal static TimeZoneInfo Zone(string id)
        {
            lock (Zones)
            {
                TimeZoneInfo zone;
                if (Zones.TryGetValue(id, out zone)) return zone;
                var buffer = new char[128];
                int status = 0, length = 0;
                try { length = ucal_getWindowsTimeZoneID(id, id.Length, buffer, buffer.Length, ref status); }
                catch (DllNotFoundException) { }
                var name = status <= 0 && length > 0 ? new string(buffer, 0, length) : id;
                try { zone = TimeZoneInfo.FindSystemTimeZoneById(name); }
                catch (Exception) { zone = null; }
                return Zones[id] = zone;
            }
        }

        [DllImport("icu.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        static extern int ucal_getWindowsTimeZoneID(string id, int len, [Out] char[] winid, int capacity, ref int status);

        static class Recurrence
        {
            static readonly string[] DayNames = { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };

            public static IEnumerable<DateTime> Expand(string rule, DateTime start, Func<Stamp, DateTime> until, DateTime limit, Budget budget)
            {
                var parts = rule.Split(';').Select(p => p.Split('=')).Where(p => p.Length == 2)
                    .GroupBy(p => p[0].ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First()[1].ToUpperInvariant());
                Func<string, List<int>> numbers = key => parts.ContainsKey(key) ? parts[key].Split(',').Select(int.Parse).ToList() : new List<int>();
                string freq = parts.ContainsKey("FREQ") ? parts["FREQ"] : "";
                int interval = parts.ContainsKey("INTERVAL") ? Math.Max(1, Math.Min(10000, int.Parse(parts["INTERVAL"]))) : 1;
                int count = parts.ContainsKey("COUNT") ? int.Parse(parts["COUNT"]) : int.MaxValue;
                if (parts.ContainsKey("UNTIL"))
                {
                    var end = until(ParseStamp(new Prop { Value = parts["UNTIL"] }));
                    if (end < limit) limit = end.AddTicks(1);
                }
                var byDay = parts.ContainsKey("BYDAY")
                    ? parts["BYDAY"].Split(',').Select(d => new KeyValuePair<int, DayOfWeek>(
                        d.Length > 2 ? int.Parse(d.Substring(0, d.Length - 2)) : 0,
                        (DayOfWeek)Array.IndexOf(DayNames, d.Substring(d.Length - 2)))).ToList()
                    : new List<KeyValuePair<int, DayOfWeek>>();
                var byMonth = numbers("BYMONTH");
                var byMonthDay = numbers("BYMONTHDAY");
                var bySetPos = numbers("BYSETPOS");
                var weekStart = parts.ContainsKey("WKST") ? (DayOfWeek)Array.IndexOf(DayNames, parts["WKST"]) : DayOfWeek.Monday;

                int produced = 0;
                for (int step = 0; step < 100000; step++)
                {
                    budget.Spend();
                    DateTime period;
                    IEnumerable<DateTime> days;
                    int n = step * interval;
                    if (freq == "DAILY")
                    {
                        period = start.Date.AddDays(n);
                        days = new[] { period }.Where(d => Matches(d, byMonth, byMonthDay, byDay));
                    }
                    else if (freq == "WEEKLY")
                    {
                        period = start.Date.AddDays(-(((int)start.DayOfWeek - (int)weekStart + 7) % 7) + 7 * n);
                        var wanted = byDay.Count > 0 ? byDay.Select(d => d.Value).ToList() : new List<DayOfWeek> { start.DayOfWeek };
                        var first = period;
                        days = Enumerable.Range(0, 7).Select(i => first.AddDays(i)).Where(d => wanted.Contains(d.DayOfWeek) && Matches(d, byMonth, byMonthDay, null));
                    }
                    else if (freq == "MONTHLY")
                    {
                        period = new DateTime(start.Year, start.Month, 1).AddMonths(n);
                        days = byMonth.Count > 0 && !byMonth.Contains(period.Month) ? new DateTime[0] : InMonth(period, start.Day, byMonthDay, byDay);
                    }
                    else if (freq == "YEARLY")
                    {
                        period = new DateTime(start.Year + n, 1, 1);
                        var year = period;
                        if (byMonth.Count == 0 && byMonthDay.Count == 0 && byDay.Count > 0)
                            days = InRange(year, year.AddYears(1), byDay);
                        else
                            days = (byMonth.Count > 0 ? byMonth : byMonthDay.Count > 0 ? Enumerable.Range(1, 12).ToList() : new List<int> { start.Month })
                                .OrderBy(m => m).SelectMany(m => InMonth(new DateTime(year.Year, m, 1), start.Day, byMonthDay, byDay));
                    }
                    else yield break;

                    if (period >= limit) yield break;
                    var ordered = days.Distinct().OrderBy(d => d).ToList();
                    if (bySetPos.Count > 0)
                        ordered = bySetPos.Select(p => p > 0 ? p - 1 : ordered.Count + p).Where(i => i >= 0 && i < ordered.Count)
                            .Distinct().OrderBy(i => i).Select(i => ordered[i]).ToList();
                    foreach (var day in ordered)
                    {
                        var date = day + start.TimeOfDay;
                        if (date < start) continue;
                        if (date >= limit || produced >= count) yield break;
                        produced++;
                        yield return date;
                    }
                    if (produced >= count) yield break;
                }
            }

            static bool Matches(DateTime d, List<int> months, List<int> monthDays, List<KeyValuePair<int, DayOfWeek>> weekDays)
            {
                int last = DateTime.DaysInMonth(d.Year, d.Month);
                return (months.Count == 0 || months.Contains(d.Month))
                    && (monthDays.Count == 0 || monthDays.Any(m => (m > 0 ? m : last + 1 + m) == d.Day))
                    && (weekDays == null || weekDays.Count == 0 || weekDays.Any(w => w.Value == d.DayOfWeek));
            }

            static IEnumerable<DateTime> InMonth(DateTime month, int startDay, List<int> monthDays, List<KeyValuePair<int, DayOfWeek>> weekDays)
            {
                int last = DateTime.DaysInMonth(month.Year, month.Month);
                if (monthDays.Count > 0)
                    return monthDays.Select(m => m > 0 ? m : last + 1 + m).Where(m => m >= 1 && m <= last).Select(m => month.AddDays(m - 1))
                        .Where(d => weekDays.Count == 0 || weekDays.Any(w => w.Value == d.DayOfWeek));
                if (weekDays.Count > 0) return InRange(month, month.AddMonths(1), weekDays);
                return startDay <= last ? new[] { month.AddDays(startDay - 1) } : new DateTime[0];
            }

            static IEnumerable<DateTime> InRange(DateTime from, DateTime to, List<KeyValuePair<int, DayOfWeek>> weekDays)
            {
                foreach (var rule in weekDays)
                {
                    var all = Enumerable.Range(0, (to - from).Days).Select(i => from.AddDays(i)).Where(d => d.DayOfWeek == rule.Value).ToList();
                    if (rule.Key == 0) { foreach (var d in all) yield return d; continue; }
                    int index = rule.Key > 0 ? rule.Key - 1 : all.Count + rule.Key;
                    if (index >= 0 && index < all.Count) yield return all[index];
                }
            }
        }
    }
}
