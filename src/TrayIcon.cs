using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using Microsoft.Win32;

namespace Calio
{
    /// <summary>Draws the taskbar icon and controls whether Windows keeps it next to the clock.</summary>
    static class TrayIcon
    {
        const string Key = @"Control Panel\NotifyIconSettings";

        /// <summary>
        /// Windows' own per-app switch, the one under Taskbar settings, Other system tray icons.
        /// It exists only once the icon has been shown.
        /// </summary>
        public static bool NextToClock
        {
            get { return Entries(false, key => Equals(key.GetValue("IsPromoted"), 1)); }
            set { Entries(true, key => { key.SetValue("IsPromoted", value ? 1 : 0, RegistryValueKind.DWord); return false; }); }
        }

        /// <summary>Visits this exe's entries until one returns true.</summary>
        static bool Entries(bool write, Func<RegistryKey, bool> visit)
        {
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(Key))
                {
                    if (root == null) return false;
                    foreach (var name in root.GetSubKeyNames())
                        using (var key = root.OpenSubKey(name, write))
                            if (key != null && IsThisApp(key.GetValue("ExecutablePath") as string, System.Reflection.Assembly.GetExecutingAssembly().Location) && visit(key)) return true;
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            return false;
        }

        /// <summary>Windows stores some folders as an ID, such as {6D809377-...}\Calio\Calio.exe for Program Files.</summary>
        internal static bool IsThisApp(string stored, string path)
        {
            if (string.IsNullOrEmpty(stored)) return false;
            int end = stored.StartsWith("{") ? stored.IndexOf('}') : -1;
            return end > 0 && end + 1 < stored.Length ? path.EndsWith(stored.Substring(end + 1), StringComparison.OrdinalIgnoreCase)
                : string.Equals(stored, path, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Tile: today's date on the accent colour. Outline: a plain calendar like Windows' own icons. Page: a calendar page.
        /// Edges sit on whole pixels so they stay sharp at 16 to 32 pixels.
        /// </summary>
        internal static Bitmap Draw(string style, int size, int day, Color ink, Color accent)
        {
            var bitmap = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                if (style == "Outline") DrawOutline(bitmap, g, size, ink);
                else if (style == "Page") DrawPage(g, size, day, accent);
                else DrawTile(g, size, day, accent);
            }
            return bitmap;
        }

        static void DrawTile(Graphics g, int size, int day, Color accent)
        {
            bool light = accent.R * .299 + accent.G * .587 + accent.B * .114 > 150;
            using (var tile = Round(0, 0, size, size, size * .26f))
            using (var fill = new LinearGradientBrush(new RectangleF(0, -1, size, size + 2), Mix(accent, Color.White, .18f), Mix(accent, Color.Black, .16f), 90f))
            using (var digits = Digits(day, size * .74f, new RectangleF(0, 0, size, size)))
            using (var text = new SolidBrush(light ? Mix(accent, Color.Black, .85f) : Color.White))
            {
                g.FillPath(fill, tile);
                g.FillPath(text, digits);
            }
        }

        static void DrawPage(Graphics g, int size, int day, Color accent)
        {
            float bar = (float)Math.Round(size * .3f);
            using (var page = Round(0, 0, size, size, size * .24f))
            using (var paper = new SolidBrush(Color.FromArgb(0xFA, 0xFA, 0xFC)))
            using (var header = new SolidBrush(accent))
            using (var text = new SolidBrush(Color.FromArgb(0x1E, 0x1E, 0x22)))
            using (var digits = Digits(day, size * .62f, new RectangleF(0, bar, size, size - bar)))
            {
                // Each part is clipped rather than layered, so no accent colour shows around the lower corners.
                g.SetClip(new RectangleF(0, 0, size, bar));
                g.FillPath(header, page);
                g.SetClip(new RectangleF(0, bar, size, size - bar));
                g.FillPath(paper, page);
                g.ResetClip();
                g.FillPath(text, digits);
            }
        }

        static void DrawOutline(Bitmap bitmap, Graphics g, int size, Color ink)
        {
            float line = Math.Max(1, (float)Math.Round(size / 18f)), edge = Math.Max(1, (float)Math.Round(size / 20f));
            float side = size - 2 * edge, header = edge + (float)Math.Round(side * .26f);
            float dot = Math.Max(2, (float)Math.Round(size * .1f)), gap = dot;
            float left = (float)Math.Floor((size - 3 * dot - 2 * gap) / 2);
            float top = header + line + (float)Math.Round((size - edge - line - header - line - 2 * dot - gap) / 2);
            DrawFrame(bitmap, edge, line, (float)Math.Round(size * .16f), ink);
            using (var brush = new SolidBrush(ink))
            {
                g.FillRectangle(brush, edge + line, header, side - 2 * line, line);
                for (int i = 0; i < 5; i++) g.FillRectangle(brush, left + i % 3 * (dot + gap), top + i / 3 * (dot + gap), dot, dot);
            }
        }

        /// <summary>
        /// A rounded square outline, measured pixel by pixel. GDI+ draws thin curves faint and shades each corner differently.
        /// A one-pixel line is made a little thicker on the curves, so they look as bright as the sides.
        /// </summary>
        static void DrawFrame(Bitmap bitmap, float edge, float line, float radius, Color ink)
        {
            const int steps = 8;
            float middle = bitmap.Width / 2f, outer = middle - edge, inner = line > 1 ? radius - line : radius;
            for (int y = 0; y < bitmap.Height; y++)
                for (int x = 0; x < bitmap.Width; x++)
                {
                    int hits = 0;
                    for (int i = 0; i < steps * steps; i++)
                    {
                        float dx = Math.Abs(x + (i % steps + .5f) / steps - middle), dy = Math.Abs(y + (i / steps + .5f) / steps - middle);
                        if (InSquare(dx, dy, outer, radius) && !InSquare(dx, dy, outer - line, inner)) hits++;
                    }
                    if (hits > 0) bitmap.SetPixel(x, y, Color.FromArgb(hits * 255 / (steps * steps), ink));
                }
        }

        /// <summary>Whether a point, given by its distance from the centre, is inside a rounded square.</summary>
        static bool InSquare(float dx, float dy, float half, float radius)
        {
            if (dx > half || dy > half) return false;
            float cx = dx - (half - radius), cy = dy - (half - radius);
            return cx <= 0 || cy <= 0 || cx * cx + cy * cy <= radius * radius;
        }

        static Color Mix(Color from, Color to, float amount)
        {
            return Color.FromArgb((int)(from.R + (to.R - from.R) * amount), (int)(from.G + (to.G - from.G) * amount), (int)(from.B + (to.B - from.B) * amount));
        }

        static GraphicsPath Round(float x, float y, float width, float height, float radius)
        {
            var path = new GraphicsPath();
            float d = 2 * radius;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + width - d, y, d, d, 270, 90);
            path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
            path.AddArc(x, y + height - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        static GraphicsPath Digits(int day, float height, RectangleF box)
        {
            var path = new GraphicsPath();
            using (var family = new FontFamily("Segoe UI"))
                path.AddString(day.ToString(), family, (int)FontStyle.Bold, height, PointF.Empty, StringFormat.GenericTypographic);
            var bounds = path.GetBounds();
            using (var move = new Matrix())
            {
                // The baseline sits on a whole pixel; half-pixel digits look blurred at this size.
                float bottom = (float)Math.Round(box.Y + (box.Height + bounds.Height) / 2);
                move.Translate(box.X + (box.Width - bounds.Width) / 2 - bounds.X, bottom - bounds.Bottom);
                path.Transform(move);
            }
            return path;
        }
    }
}
