using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32.SafeHandles;

namespace Hajimi
{
    internal struct Bounds
    {
        internal int X, Y, W, H, Dpi;
        internal double Scale { get { return Dpi / 96.0; } }

        internal double Fit(double width, double height)
        {
            return Math.Min(308.0 * Scale / Portrait.Edge, Math.Min(W / width, H / height));
        }

        internal static double Clamp(double value)
        {
            return Math.Max(0, Math.Min(1, value));
        }

        internal static double Snap(double ratio, int length, int side)
        {
            double center = ratio * (length - side) + side * 0.5;
            if (center < length * 0.25) return 0;
            if (center > length * 0.75) return 1;
            // Preserve edge snapping in very small windows too.
            return ratio < 0.02 ? 0 : ratio > 0.98 ? 1 : ratio;
        }
    }

    internal sealed class Host
    {
        private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        private const int SWP_NOACTIVATE = 0x0010, SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004;
        private const int WS_EX_TOPMOST = 0x0008;
        private const uint QueryLimitedInformation = 0x1000;
        private const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
        private const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONDBLCLK = 0x203;

        [StructLayout(LayoutKind.Sequential)]
        internal struct XY { internal int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { internal int L, T, R, B; }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref XY point);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { internal int size; internal RECT monitor, work; internal int flags; }
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after,
            int x, int y, int w, int h, int flags);
        [DllImport("user32.dll")] internal static extern bool GetCursorPos(out XY point);
        [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int size);

        private readonly IntPtr hwnd;
        private readonly int self;
        private IntPtr active;
        private int activePid;
        private readonly ForegroundIdentity identity = new ForegroundIdentity();
        private int placedX = int.MinValue, placedY = int.MinValue;

        internal Host(Window overlay)
        {
            hwnd = new WindowInteropHelper(overlay).EnsureHandle();
            SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
            HwndSource.FromHwnd(hwnd).AddHook(Filter);
            using (var p = Process.GetCurrentProcess()) self = p.Id;
        }

        private XY pressPoint;
        private bool hasPressPoint;

        internal bool TakePressPoint(out XY point)
        {
            if (!hasPressPoint) return GetCursorPos(out point);
            hasPressPoint = false;
            point = pressPoint;
            return true;
        }

        private IntPtr Filter(IntPtr h, int message, IntPtr a, IntPtr b, ref bool handled)
        {
            // Sample the coordinates carried by the actual button message. A
            // fast drag may already have ended by the time WPF raises Press.
            if (message == WM_LBUTTONDOWN || message == WM_LBUTTONDBLCLK)
            {
                int packed = unchecked((int)b.ToInt64());
                pressPoint = new XY { X = (short)packed, Y = (short)(packed >> 16) };
                hasPressPoint = ClientToScreen(h, ref pressPoint);
            }
            if (message != WM_MOUSEACTIVATE) return IntPtr.Zero;
            handled = true;
            return (IntPtr)MA_NOACTIVATE;
        }

        // The foreground window belongs to this interactive session. Inspect only
        // its executable name, never the window title or the app's UI tree.
        internal static bool? IsAntigravity(int pid)
        {
            if (pid <= 0) return null;
            using (var process = OpenProcess(QueryLimitedInformation, false, pid))
            {
                if (!process.IsInvalid)
                {
                    var path = new StringBuilder(1024);
                    int size = path.Capacity;
                    if (QueryFullProcessImageName(process, 0, path, ref size))
                        return string.Equals(Path.GetFileName(path.ToString()), "Antigravity.exe",
                            StringComparison.OrdinalIgnoreCase);
                }
            }
            // ProcessName on .NET Framework can also be obtained from the
            // process list when direct access to the host is restricted.
            try
            {
                using (var process = Process.GetProcessById(pid))
                    return string.Equals(process.ProcessName, "Antigravity", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            return null;
        }

        // Do not turn a transient lookup failure into a permanent negative cache.
        internal sealed class ForegroundIdentity
        {
            private IntPtr lastWindow;
            private int lastPid;
            private bool? match;
            private long retry;

            internal bool Matches(IntPtr window, int pid, long now, Func<int, bool?> identify)
            {
                if (window == IntPtr.Zero || pid <= 0) return false;
                if (window != lastWindow || pid != lastPid || (!match.HasValue && now >= retry))
                {
                    match = identify(pid);
                    lastWindow = window;
                    lastPid = pid;
                    retry = now + 750;
                }
                return match == true;
            }
        }

        private static readonly Func<int, bool?> Identify = IsAntigravity;
        private readonly Stopwatch age = Stopwatch.StartNew();

        private bool HasActiveWindow()
        {
            int pid;
            return active != IntPtr.Zero && GetWindowThreadProcessId(active, out pid) != 0 && pid == activePid;
        }

        internal bool TryGetFrame(out Bounds frame)
        {
            frame = new Bounds();
            IntPtr front = GetForegroundWindow();
            int pid;
            if (front == IntPtr.Zero || GetWindowThreadProcessId(front, out pid) == 0) return false;
            if (pid != self)
            {
                if (!identity.Matches(front, pid, age.ElapsedMilliseconds, Identify)) return false;
                active = front;
                activePid = pid;
            }
            else if (!HasActiveWindow()) return false;
            return Measure(active, out frame);
        }

        internal static bool Measure(IntPtr target, out Bounds frame)
        {
            frame = new Bounds();
            RECT area;
            XY origin = new XY();
            if (target == IntPtr.Zero || !IsWindowVisible(target) || IsIconic(target)
                || !GetClientRect(target, out area) || !ClientToScreen(target, ref origin)) return false;
            int dpi = (int)GetDpiForWindow(target);
            frame = new Bounds { X = origin.X, Y = origin.Y, W = area.R - area.L, H = area.B - area.T,
                Dpi = dpi > 0 ? dpi : 96 };
            return Math.Min(frame.W, frame.H) >= 180 * frame.Scale;
        }

        // Use the work area of the last Antigravity monitor for brief background
        // notifications, even when the app is minimized. Leave the taskbar clear.
        internal Bounds WorkArea()
        {
            var info = new MonitorInfo { size = Marshal.SizeOf(typeof(MonitorInfo)) };
            uint dpi = GetDpiForWindow(active != IntPtr.Zero ? active : hwnd);
            if (!GetMonitorInfo(MonitorFromWindow(active, 1), ref info)) return new Bounds();
            return new Bounds { X = info.work.L, Y = info.work.T, W = info.work.R - info.work.L,
                H = info.work.B - info.work.T, Dpi = dpi == 0 ? 96 : (int)dpi };
        }

        internal void Place(int x, int y, bool force)
        {
            // Only touch the overlay. Native ownership of a higher-integrity
            // host may be denied, and is not necessary for a foreground pet.
            bool restore = (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0;
            if (!force && !restore && placedX == x && placedY == y) return;
            if (SetWindowPos(hwnd, restore ? new IntPtr(-1) : IntPtr.Zero, x, y, 0, 0,
                SWP_NOACTIVATE | SWP_NOSIZE | (restore ? 0 : SWP_NOZORDER)))
            {
                placedX = x;
                placedY = y;
            }
        }

        internal bool IsAppOpen()
        {
            if (HasActiveWindow()) return true;
            var processes = Process.GetProcessesByName("Antigravity");
            foreach (var p in processes) p.Dispose();
            return processes.Length > 0;
        }
    }
}
