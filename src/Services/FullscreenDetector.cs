using System.Runtime.InteropServices;
using System.Text;

namespace MyDesktopWife.Services;

public static class FullscreenDetector
{
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int DWMWA_CLOAKED = 14;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "ApplicationFrameWindow"
    };

    public static bool IsAnotherAppFullscreen()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;

            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == (uint)Environment.ProcessId) return false;

            var sb = _clsBuf ??= new StringBuilder(128);
            sb.Clear();
            GetClassName(hwnd, sb, sb.Capacity);
            var cls = sb.ToString();
            if (ShellClasses.Contains(cls)) return false;

            if (!GetWindowRect(hwnd, out var winRect)) return false;

            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return false;

            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref mi)) return false;

            var mon = mi.rcMonitor;
            var width = winRect.Right - winRect.Left;
            var height = winRect.Bottom - winRect.Top;
            var monW = mon.Right - mon.Left;
            var monH = mon.Bottom - mon.Top;

            return width >= monW && height >= monH
                && winRect.Left <= mon.Left + 2
                && winRect.Top <= mon.Top + 2;
        }
        catch
        {
            return false;
        }
    }

    [ThreadStatic]
    private static StringBuilder? _clsBuf;

    /// <summary>
    /// Returns true if any visible, non-minimized, non-cloaked app window covers >= 90% of the given monitor.
    /// Checks cheap Win32 bounds intersection before calling DwmGetWindowAttribute / GetClassName.
    /// </summary>
    public static bool IsMonitorCovered(System.Drawing.Rectangle monitorBounds, IntPtr ignoreHwnd)
    {
        if (monitorBounds.Width <= 0 || monitorBounds.Height <= 0) return false;
        bool covered = false;
        long monArea = (long)monitorBounds.Width * monitorBounds.Height;
        long thresholdArea = (long)(monArea * 0.90);
        uint selfPid = (uint)Environment.ProcessId;
        var sb = _clsBuf ??= new StringBuilder(128);

        try
        {
            EnumWindows((hwnd, _) =>
            {
                if (hwnd == ignoreHwnd) return true;
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;

                // Cheap bounds check first — skips 90%+ of tiny/off-monitor windows before DWM/GetClassName!
                if (!GetWindowRect(hwnd, out var r)) return true;
                int ix1 = Math.Max(monitorBounds.Left, r.Left);
                int iy1 = Math.Max(monitorBounds.Top, r.Top);
                int ix2 = Math.Min(monitorBounds.Right, r.Right);
                int iy2 = Math.Min(monitorBounds.Bottom, r.Bottom);
                if (ix2 <= ix1 || iy2 <= iy1) return true;
                if ((long)(ix2 - ix1) * (iy2 - iy1) < thresholdArea) return true;

                GetWindowThreadProcessId(hwnd, out var pid);
                if (pid == selfPid) return true;

                // Skip invisible cloaked UWP/Win11 background apps
                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                // Skip tool windows / overlays
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                if ((ex & WS_EX_TOOLWINDOW) != 0) return true;

                sb.Clear();
                GetClassName(hwnd, sb, sb.Capacity);
                var cls = sb.ToString();
                if (ShellClasses.Contains(cls)) return true;

                covered = true;
                return false;
            }, IntPtr.Zero);
        }
        catch { }

        return covered;
    }
}
