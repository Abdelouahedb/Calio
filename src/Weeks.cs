using System;

namespace Calio
{
    /// <summary>Numbers every week in one long list, so the month view can scroll through them.</summary>
    static class Weeks
    {
        public const int Shown = 6;
        public static readonly DateTime First = new DateTime(1900, 1, 1), Last = new DateTime(2200, 12, 1);

        /// <summary>The first day of a week. firstDay is the day weeks start on, 0 for Sunday.</summary>
        public static DateTime Start(int week, int firstDay)
        {
            return First.AddDays(7 * week - ((int)First.DayOfWeek - firstDay + 7) % 7);
        }

        public static int Of(DateTime day, int firstDay)
        {
            return (int)Math.Floor((day.Date - Start(0, firstDay)).TotalDays / 7);
        }

        /// <summary>The month that fills most of the view when this week is at the top.</summary>
        public static DateTime MonthAt(int week, int firstDay)
        {
            var middle = Start(week, firstDay).AddDays(20);
            return Clamp(new DateTime(middle.Year, middle.Month, 1));
        }

        public static DateTime Clamp(DateTime month) { return month < First ? First : month > Last ? Last : month; }
    }
}
