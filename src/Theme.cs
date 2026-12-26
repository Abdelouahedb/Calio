using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Calio
{
    static class Theme
    {
        const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        public static readonly string[] Accents = { "#0078D4", "#0099BC", "#018574", "#107C10", "#CA5010", "#E3008C", "#8764B8", "#6B69D6" };
        const double SoftFill = .15;
        static readonly Dictionary<string, Brush> Cache = new Dictionary<string, Brush>();

        public static bool Dark { get; private set; }
        public static Color AccentColor { get; private set; }
        public static bool TaskbarDark { get { return ReadFlag("SystemUsesLightTheme") == 0; } }

        static int ReadFlag(string name)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(Personalize))
                return key == null ? 1 : key.GetValue(name) as int? ?? 1;
        }

        public static Color Parse(string hex)
        {
            try { return (Color)ColorConverter.ConvertFromString(hex); }
            catch (FormatException) { return Color.FromRgb(0x79, 0x86, 0xCB); }
        }

        public static Brush Brush(string hex)
        {
            Brush brush;
            if (!Cache.TryGetValue(hex, out brush))
            {
                brush = new SolidColorBrush(Parse(hex));
                brush.Freeze();
                Cache[hex] = brush;
            }
            return brush;
        }

        static Color Mix(Color a, Color b, double t)
        {
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }

        static Color Accent(string custom)
        {
            if (!string.IsNullOrEmpty(custom))
                return Dark ? Mix(Parse(custom), Colors.White, .42) : Mix(Parse(custom), Colors.Black, .12);
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
            {
                var palette = key == null ? null : key.GetValue("AccentPalette") as byte[];
                if (palette == null || palette.Length < 32) return Parse(Dark ? "#60CDFF" : "#005FB8");
                int i = (Dark ? 1 : 4) * 4; // same shades WinUI uses: light 2 on dark, dark 1 on light
                return Color.FromRgb(palette[i], palette[i + 1], palette[i + 2]);
            }
        }

        static Color SurfaceOf(bool dark) { return dark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xF6, 0xF6, 0xF6); }

        /// <summary>
        /// Darkens a pale accent in light mode, or lightens a deep one in dark mode, until text in it is easy to read:
        /// at least 4.5 to 1, also on the soft accent fill behind the current event. Other accents are returned unchanged.
        /// </summary>
        internal static Color Readable(Color accent, bool dark)
        {
            var color = accent;
            for (int i = 1; i <= 50 && Contrast(color, Mix(SurfaceOf(dark), color, SoftFill)) < 4.5; i++)
                color = Mix(accent, dark ? Colors.White : Colors.Black, i / 50.0);
            return color;
        }

        /// <summary>The WCAG contrast ratio, from 1 (same) to 21 (black on white).</summary>
        internal static double Contrast(Color a, Color b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
        }

        static double Luminance(Color c) { return .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B); }

        static double Linear(byte channel)
        {
            double v = channel / 255.0;
            return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        }

        public static void Apply(Settings settings)
        {
            Dark = settings.Theme == "Dark" || (settings.Theme != "Light" && ReadFlag("AppsUseLightTheme") == 0);
            var accent = AccentColor = Readable(Accent(settings.Accent), Dark);
            double opacity = settings.Backdrop == "Off" ? 1 : settings.Opacity / 100.0;
            var surface = SurfaceOf(Dark);
            Set("Surface", Color.FromArgb((byte)(opacity * 255), surface.R, surface.G, surface.B));
            Set("Popup", Dark ? "#FF2C2C2C" : "#FFF9F9F9");
            Set("PopupStroke", Dark ? "#33FFFFFF" : "#1F000000");
            Set("TextPrimary", Dark ? "#FFFFFFFF" : "#FF1A1A1A");
            Set("TextSecondary", Dark ? "#C8FFFFFF" : "#FF4D4D4D");
            Set("TextTertiary", Dark ? "#8BFFFFFF" : "#FF666666");
            Set("TextDisabled", Dark ? "#5DFFFFFF" : "#FF8C8C8C");
            Set("Hover", Dark ? "#12FFFFFF" : "#0D000000");
            Set("Pressed", Dark ? "#0AFFFFFF" : "#07000000");
            Set("Control", Dark ? "#12FFFFFF" : "#B3FFFFFF");
            Set("ControlHover", Dark ? "#1BFFFFFF" : "#D9FFFFFF");
            Set("ControlStroke", Dark ? "#18FFFFFF" : "#1A000000");
            Set("ControlEdge", Dark ? "#8AFFFFFF" : "#72000000");
            Set("Divider", Dark ? "#15FFFFFF" : "#14000000");
            Set("Danger", Dark ? "#FFFF99A4" : "#FFC42B1C");
            Set("Accent", accent);
            Set("AccentHover", Color.FromArgb(0xE6, accent.R, accent.G, accent.B));
            Set("AccentSoft", Color.FromArgb((byte)(SoftFill * 255), accent.R, accent.G, accent.B));
            double light = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255;
            Set("OnAccent", light > .55 ? "#FF000000" : "#FFFFFFFF");
        }

        static void Set(string name, string hex) { Set(name, Parse(hex)); }

        static void Set(string name, Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            Application.Current.Resources[name] = brush;
        }
    }

    static class Fmt
    {
        public static string Time(DateTime value)
        {
            return value.ToString(Settings.Current.Use24Hour ? "HH:mm" : "h:mm tt", CultureInfo.InvariantCulture);
        }

        public static string Range(CalEvent ev, DateTime day)
        {
            if (ev.AllDay)
                return ev.LastDay == ev.Start.Date ? "All day" : "All day, until " + ShortDay(ev.LastDay);
            if (ev.Start.Date == ev.LastDay)
                return ev.End == ev.Start ? Time(ev.Start) : Time(ev.Start) + " – " + Time(ev.End);
            if (day == ev.Start.Date) return Time(ev.Start) + " – " + ShortDay(ev.End) + ", " + Time(ev.End);
            return day == ev.LastDay ? "Until " + Time(ev.End) : "All day, until " + ShortDay(ev.End);
        }

        public static string FullRange(CalEvent ev)
        {
            if (ev.AllDay) return ev.LastDay == ev.Start.Date ? LongDay(ev.Start) : ShortDay(ev.Start) + " – " + ShortDay(ev.LastDay);
            if (ev.Start.Date == ev.LastDay) return LongDay(ev.Start) + "\n" + Range(ev, ev.Start.Date);
            return ShortDay(ev.Start) + ", " + Time(ev.Start) + " – " + ShortDay(ev.End) + ", " + Time(ev.End);
        }

        public static string LongDay(DateTime day)
        {
            // Culture's own long date, minus the year when it's the current one.
            var pattern = CultureInfo.CurrentCulture.DateTimeFormat.LongDatePattern;
            if (day.Year == DateTime.Today.Year) pattern = pattern.Replace(", yyyy", "").Replace(" yyyy", "");
            return Capital(day.ToString(pattern));
        }

        public static string ShortDay(DateTime day)
        {
            var monthDay = CultureInfo.CurrentCulture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM");
            return Capital(day.ToString("ddd") + ", " + day.ToString(monthDay));
        }

        public static string Relative(DateTime day)
        {
            int offset = (day.Date - DateTime.Today).Days;
            return offset == 0 ? "Today" : offset == 1 ? "Tomorrow" : offset == -1 ? "Yesterday" : LongDay(day);
        }

        public static string Capital(string text) { return text.Length == 0 ? text : char.ToUpper(text[0]) + text.Substring(1); }
    }
}
