using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Calio
{
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        struct MARGINS { public int Left, Right, Top, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO { public int Size; public RECT Monitor, Work; public int Flags; }
        [StructLayout(LayoutKind.Sequential)]
        struct APPBARDATA { public int Size; public IntPtr Hwnd; public int Message, Edge; public RECT Rect; public IntPtr LParam; }
        [StructLayout(LayoutKind.Sequential)]
        struct MSLLHOOKSTRUCT { public POINT Point; public int Data, Flags, Time; public IntPtr Extra; }
        public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT point);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT point, int flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        [DllImport("shell32.dll")] static extern IntPtr SHAppBarMessage(int message, ref APPBARDATA data);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
        [DllImport("user32.dll")] public static extern IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr process);
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, int flags, IntPtr extra);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr icon);
        [DllImport("user32.dll")] public static extern int GetSystemMetricsForDpi(int index, uint dpi);
        [DllImport("user32.dll")] public static extern uint GetDpiForSystem();

        static void Dwm(IntPtr hwnd, int attribute, int value) { DwmSetWindowAttribute(hwnd, attribute, ref value, 4); }

        public static void PrepareFlyout(IntPtr hwnd)
        {
            const int ExStyle = -20, ToolWindow = 0x80;
            SetWindowLongPtr(hwnd, ExStyle, new IntPtr(GetWindowLongPtr(hwnd, ExStyle).ToInt64() | ToolWindow));
            var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
            Dwm(hwnd, 33, 2); // DWMWA_WINDOW_CORNER_PREFERENCE = round
            Dwm(hwnd, 3, 1);  // no built-in transition; the flyout animates itself
        }

        public static void SetBackdrop(IntPtr hwnd, string kind, bool dark)
        {
            Dwm(hwnd, 20, dark ? 1 : 0);
            // Resetting first matters: a backdrop chosen while the window was hidden stays stuck on its solid fallback.
            Dwm(hwnd, 38, 1);
            Dwm(hwnd, 38, kind == "Acrylic" ? 3 : kind == "Mica" ? 2 : 1);
        }

        public static void Cloak(IntPtr hwnd, bool hidden) { Dwm(hwnd, 13, hidden ? 1 : 0); }

        public static void ForceForeground(IntPtr hwnd)
        {
            // Windows only lets the process that received the last input take focus; an unassigned key counts as input.
            keybd_event(0xE8, 0, 0, IntPtr.Zero);
            keybd_event(0xE8, 0, 2, IntPtr.Zero);
            SetForegroundWindow(hwnd);
            var front = GetForegroundWindow();
            if (front == hwnd || front == IntPtr.Zero) return;
            // Still refused: borrow the foreground thread's input state for the switch.
            uint other = GetWindowThreadProcessId(front, IntPtr.Zero), self = GetCurrentThreadId();
            if (other == self || !AttachThreadInput(self, other, true)) return;
            SetForegroundWindow(hwnd);
            AttachThreadInput(self, other, false);
        }

        public class Placement { public RECT Work; public double Scale; public int Edge; }

        public static Placement PlacementAtCursor()
        {
            POINT cursor;
            GetCursorPos(out cursor);
            var monitor = MonitorFromPoint(cursor, 2);
            var info = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
            GetMonitorInfo(monitor, ref info);
            uint dpiX, dpiY;
            if (GetDpiForMonitor(monitor, 0, out dpiX, out dpiY) != 0) dpiX = 96;
            var bar = new APPBARDATA { Size = Marshal.SizeOf(typeof(APPBARDATA)) };
            SHAppBarMessage(5, ref bar);
            int edge = bar.Edge;
            var work = info.Work;
            if (work.Top > info.Monitor.Top) edge = 1;
            else if (work.Left > info.Monitor.Left) edge = 0;
            else if (work.Right < info.Monitor.Right) edge = 2;
            else if (work.Bottom < info.Monitor.Bottom) edge = 3;
            else if ((SHAppBarMessage(4, ref bar).ToInt64() & 1) != 0)
            {
                int reserve = (int)(48 * dpiX / 96.0);
                if (edge == 0) work.Left += reserve; else if (edge == 1) work.Top += reserve;
                else if (edge == 2) work.Right -= reserve; else work.Bottom -= reserve;
            }
            return new Placement { Work = work, Scale = dpiX / 96.0, Edge = edge };
        }

        /// <summary>
        /// Opt-in: opens Calio when the taskbar clock is left-clicked. Uses UI Automation to find the clock and a
        /// low-level mouse hook to catch the click; no system file, setting or Explorer process is modified.
        /// </summary>
        public class ClockWatcher : IDisposable
        {
            readonly Action clicked;
            readonly Thread thread;
            readonly Timer refresh;
            readonly HookProc proc;
            volatile Rect[] clocks = new Rect[0];
            Dispatcher dispatcher;
            IntPtr hook;
            bool swallowUp;

            public ClockWatcher(Action clicked)
            {
                this.clicked = clicked;
                proc = OnMouse;
                thread = new Thread(() => {
                    dispatcher = Dispatcher.CurrentDispatcher;
                    hook = SetWindowsHookEx(14, proc, GetModuleHandle(null), 0);
                    Dispatcher.Run();
                    UnhookWindowsHookEx(hook);
                }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                refresh = new Timer(s => Locate(), null, 0, 30000);
            }

            void Locate()
            {
                try { clocks = FindClocks(); }
                catch (ElementNotAvailableException) { }
                catch (COMException) { }
            }

            public static Rect[] FindClocks()
            {
                var found = new List<Rect>();
                foreach (var cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
                    for (var bar = FindWindowEx(IntPtr.Zero, IntPtr.Zero, cls, null); bar != IntPtr.Zero; bar = FindWindowEx(IntPtr.Zero, bar, cls, null))
                    {
                        var clock = AutomationElement.FromHandle(bar).FindFirst(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.ClassNameProperty, "SystemTray.OmniButtonLeft"));
                        if (clock != null && !clock.Current.BoundingRectangle.IsEmpty) found.Add(clock.Current.BoundingRectangle);
                    }
                return found.ToArray();
            }

            IntPtr OnMouse(int code, IntPtr message, IntPtr data)
            {
                const int Down = 0x201, Up = 0x202;
                int msg = message.ToInt32();
                if (code >= 0 && (msg == Down || msg == Up))
                {
                    if (msg == Up && swallowUp) { swallowUp = false; return new IntPtr(1); }
                    var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(data, typeof(MSLLHOOKSTRUCT));
                    if (msg == Down && clocks.Any(c => c.Contains(info.Point.X, info.Point.Y)))
                    {
                        swallowUp = true;
                        clicked();
                        return new IntPtr(1);
                    }
                }
                return CallNextHookEx(hook, code, message, data);
            }

            public void Dispose()
            {
                refresh.Dispose();
                if (dispatcher != null) dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            }
        }
    }

    static class Hotkey
    {
        public static string Format(ModifierKeys modifiers, Key key)
        {
            var parts = new List<string>();
            if ((modifiers & ModifierKeys.Windows) != 0) parts.Add("Win");
            if ((modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
            if ((modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
            if ((modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
            parts.Add(key >= Key.D0 && key <= Key.D9 ? key.ToString().Substring(1) : key.ToString());
            return string.Join("+", parts);
        }

        public static bool TryParse(string text, out ModifierKeys modifiers, out Key key)
        {
            modifiers = ModifierKeys.None;
            key = Key.None;
            if (string.IsNullOrEmpty(text)) return false;
            var parts = text.Split('+');
            foreach (var part in parts.Take(parts.Length - 1))
                modifiers |= part == "Win" ? ModifierKeys.Windows : part == "Ctrl" ? ModifierKeys.Control : part == "Alt" ? ModifierKeys.Alt : ModifierKeys.Shift;
            var name = parts.Last();
            return Enum.TryParse(name.Length == 1 && char.IsDigit(name[0]) ? "D" + name : name, out key);
        }

        public static bool Register(IntPtr hwnd, string text)
        {
            Native.UnregisterHotKey(hwnd, 1);
            if (string.IsNullOrEmpty(text)) return true;
            ModifierKeys modifiers;
            Key key;
            const uint NoRepeat = 0x4000;
            return TryParse(text, out modifiers, out key)
                && Native.RegisterHotKey(hwnd, 1, (uint)modifiers | NoRepeat, (uint)KeyInterop.VirtualKeyFromKey(key));
        }
    }
}
