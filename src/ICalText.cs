using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Calio
{
    /// <summary>Edits one iCalendar resource line by line, so properties Calio doesn't know about survive.</summary>
    class ICalText
    {
        readonly List<string> lines;

        ICalText(IEnumerable<string> source) { lines = source.ToList(); }

        public static ICalText Parse(string text)
        {
            return new ICalText(Regex.Replace(text, @"\r?\n[ \t]", "").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l != ""));
        }

        public static ICalText Create(CalEvent ev, string uid)
        {
            var result = new ICalText(new[] { "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Calio//Calio//EN", "BEGIN:VEVENT", "UID:" + uid, "END:VEVENT", "END:VCALENDAR" });
            var block = result.Blocks()[0];
            result.Write(block, ev, null);
            result.Set(block, "CREATED", "CREATED:" + Now());
            return result;
        }

        public bool Empty { get { return Blocks().Count == 0; } }

        class Block { public int Start, End; }

        List<Block> Blocks()
        {
            var result = new List<Block>();
            for (int i = 0; i < lines.Count; i++)
                if (lines[i] == "BEGIN:VEVENT") result.Add(new Block { Start = i });
                else if (lines[i] == "END:VEVENT" && result.Count > 0 && result[result.Count - 1].End == 0) result[result.Count - 1].End = i;
            return result.Where(b => b.End > 0).ToList();
        }

        static string NameOf(string line)
        {
            int end = line.IndexOfAny(new[] { ';', ':' });
            return end < 0 ? "" : line.Substring(0, end).ToUpperInvariant();
        }

        /// <summary>Finds a property of the event itself, not of an alarm inside it.</summary>
        int Find(Block block, string name)
        {
            int depth = 0;
            for (int i = block.Start + 1; i < block.End; i++)
            {
                if (lines[i].StartsWith("BEGIN:")) depth++;
                else if (lines[i].StartsWith("END:")) depth--;
                else if (depth == 0 && NameOf(lines[i]) == name) return i;
            }
            return -1;
        }

        void Insert(Block block, string line) { lines.Insert(block.Start + 1, line); block.End++; }

        void Set(Block block, string name, string line)
        {
            for (int i = Find(block, name); i >= 0; i = Find(block, name)) { lines.RemoveAt(i); block.End--; }
            if (line != null) Insert(block, line);
        }

        string Value(Block block, string name)
        {
            int i = Find(block, name);
            return i < 0 ? null : lines[i].Substring(ICal.ColonOf(lines[i]) + 1).Trim();
        }

        Block Master() { return Blocks().FirstOrDefault(b => Find(b, "RECURRENCE-ID") < 0); }
        Block Override(string id) { return Blocks().FirstOrDefault(b => Value(b, "RECURRENCE-ID") == id); }

        /// <summary>A date in the same form as the series start, as the standard requires for exceptions.</summary>
        string LikeStart(Block master, string name, string value)
        {
            var start = lines[Find(master, "DTSTART")];
            return name + start.Substring("DTSTART".Length, ICal.ColonOf(start) - "DTSTART".Length) + ":" + value;
        }

        public void Update(CalEvent ev, CalEvent original)
        {
            if (!original.Recurring)
            {
                var only = Blocks().FirstOrDefault();
                if (only == null) throw Missing();
                Write(only, ev, original);
                return;
            }
            var existing = Override(original.RecurringId);
            if (existing != null) { Write(existing, ev, original); return; }
            var master = Master();
            if (master == null || original.RecurringId == null) throw Missing();
            var id = LikeStart(master, "RECURRENCE-ID", original.RecurringId);
            var copy = lines.GetRange(master.Start, master.End - master.Start + 1);
            lines.InsertRange(master.End + 1, copy);
            var block = new Block { Start = master.End + 1, End = master.End + copy.Count };
            foreach (var name in new[] { "RRULE", "RDATE", "EXDATE", "EXRULE" }) Set(block, name, null);
            Set(block, "RECURRENCE-ID", id);
            WriteTimes(block, ev);
            Write(block, ev, original);
        }

        /// <summary>Removes one occurrence. Returns false when nothing is left, so the resource itself should go.</summary>
        public bool Remove(CalEvent ev)
        {
            if (!ev.Recurring) return false;
            var existing = Override(ev.RecurringId);
            if (existing != null) lines.RemoveRange(existing.Start, existing.End - existing.Start + 1);
            var master = Master();
            if (master != null && ev.RecurringId != null)
            {
                Insert(master, LikeStart(master, "EXDATE", ev.RecurringId));
                Touch(master);
            }
            else if (existing == null) throw Missing();
            return !Empty;
        }

        static FriendlyException Missing() { return new FriendlyException("This event no longer exists on the server.", 404); }

        void Write(Block block, CalEvent ev, CalEvent original)
        {
            if (original == null || ev.Title != original.Title) Set(block, "SUMMARY", "SUMMARY:" + Escape(ev.Title));
            if (original == null || ev.Location != original.Location) Set(block, "LOCATION", string.IsNullOrEmpty(ev.Location) ? null : "LOCATION:" + Escape(ev.Location));
            if (original == null || ev.Description != original.Description)
            {
                Set(block, "DESCRIPTION", string.IsNullOrEmpty(ev.Description) ? null : "DESCRIPTION:" + Escape(ev.Description));
                Set(block, "X-ALT-DESC", null);
            }
            if (original == null || ev.Start != original.Start || ev.End != original.End || ev.AllDay != original.AllDay) WriteTimes(block, ev);
            if (original == null || !ev.Reminders.SequenceEqual(original.Reminders)) WriteAlarms(block, ev);
            Touch(block);
        }

        void WriteTimes(Block block, CalEvent ev)
        {
            Set(block, "DURATION", null);
            Set(block, "DTEND", "DTEND" + Stamp(ev.End, ev.AllDay));
            Set(block, "DTSTART", "DTSTART" + Stamp(ev.Start, ev.AllDay));
        }

        void WriteAlarms(Block block, CalEvent ev)
        {
            for (int i = block.Start + 1; i < block.End; i++)
            {
                if (lines[i] != "BEGIN:VALARM") continue;
                int end = lines.IndexOf("END:VALARM", i);
                if (end < 0 || end > block.End) break;
                lines.RemoveRange(i, end - i + 1);
                block.End -= end - i + 1;
                i--;
            }
            foreach (var minutes in ev.Reminders)
            {
                var alarm = new[] { "BEGIN:VALARM", "ACTION:DISPLAY", "DESCRIPTION:Reminder", "TRIGGER:-PT" + minutes + "M", "END:VALARM" };
                lines.InsertRange(block.End, alarm);
                block.End += alarm.Length;
            }
        }

        void Touch(Block block)
        {
            int sequence;
            int.TryParse(Value(block, "SEQUENCE") ?? "-1", out sequence);
            Set(block, "SEQUENCE", "SEQUENCE:" + (sequence + 1));
            Set(block, "LAST-MODIFIED", "LAST-MODIFIED:" + Now());
            Set(block, "DTSTAMP", "DTSTAMP:" + Now());
        }

        static string Now() { return DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture); }

        static string Stamp(DateTime value, bool allDay)
        {
            return allDay ? ";VALUE=DATE:" + value.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
                : ":" + DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        }

        static string Escape(string value)
        {
            value = (value ?? "").Replace("\r\n", "\n").Replace("\r", "\n");
            // Control characters could otherwise break out of the line.
            value = Regex.Replace(value, @"[\x00-\x08\x0B-\x1F\x7F]", "");
            return value.Replace("\\", "\\\\").Replace("\n", "\\n").Replace(";", "\\;").Replace(",", "\\,");
        }

        public override string ToString()
        {
            var text = new StringBuilder();
            foreach (var line in lines)
            {
                int bytes = 0;
                for (int i = 0; i < line.Length; i++)
                {
                    int count = char.IsHighSurrogate(line[i]) && i + 1 < line.Length ? 2 : 1;
                    int size = Encoding.UTF8.GetByteCount(line.Substring(i, count));
                    if (bytes + size > 74) { text.Append("\r\n "); bytes = 1; }
                    text.Append(line, i, count);
                    bytes += size;
                    i += count - 1;
                }
                text.Append("\r\n");
            }
            return text.ToString();
        }
    }
}
