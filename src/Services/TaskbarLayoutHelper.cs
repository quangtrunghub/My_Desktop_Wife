using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace MyDesktopWife.Services;

public readonly record struct MonitorLayoutInfo(
    Rectangle MonitorBounds,
    Rectangle WorkArea,
    Rectangle EffectiveWork,
    double ScaleX,
    double ScaleY,
    bool IsTaskbarAutoHide);

public readonly record struct PrimaryTaskbarState(
    IntPtr TrayHwnd,
    Rectangle TrayBounds,
    Rectangle MonitorBounds,
    double ScaleX,
    double ScaleY,
    bool IsAutoHide,
    bool IsVisibleOnScreen,
    bool IsTopEdge);

/// <summary>
/// Queries live Win32 monitor bounds, WorkingArea, effective DPI scale, and Taskbar
/// geometry (Shell_TrayWnd / Shell_SecondaryTrayWnd + ABM_GETSTATE Auto-Hide flag)
/// so the Icon Dock, Visualizer, Clock, and Carousel never overlap the Taskbar and
/// never rely on stale cached Screen.WorkingArea values.
/// </summary>
public static class TaskbarLayoutHelper
{
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;

    private const uint ABM_GETSTATE = 4;
    private const uint ABM_GETTASKBARPOS = 5;
    private const uint ABS_AUTOHIDE = 1;

    private const uint ABE_LEFT = 0;
    private const uint ABE_TOP = 1;
    private const uint ABE_RIGHT = 2;
    private const uint ABE_BOTTOM = 3;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("shell32.dll")]
    private static extern uint SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [ThreadStatic]
    private static StringBuilder? _clsBuf;

    public static MonitorLayoutInfo GetLiveMonitorInfo(Screen screen)
    {
        Rectangle monBounds = screen.Bounds;
        Rectangle workArea = screen.WorkingArea;
        double scaleX = 1.0;
        double scaleY = 1.0;

        try
        {
            var pt = new POINT
            {
                X = screen.Bounds.Left + screen.Bounds.Width / 2,
                Y = screen.Bounds.Top + screen.Bounds.Height / 2
            };
            IntPtr hmon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (hmon != IntPtr.Zero)
            {
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(hmon, ref mi))
                {
                    monBounds = Rectangle.FromLTRB(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);
                    workArea = Rectangle.FromLTRB(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
                }

                if (GetDpiForMonitor(hmon, MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
                {
                    scaleX = dpiX / 96.0;
                    scaleY = dpiY / 96.0;
                }
            }
        }
        catch { }

        bool isAutoHide = false;
        try
        {
            var stateData = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
            uint state = SHAppBarMessage(ABM_GETSTATE, ref stateData);
            isAutoHide = (state & ABS_AUTOHIDE) != 0;
        }
        catch { }

        int effLeft = workArea.Left;
        int effTop = workArea.Top;
        int effRight = workArea.Right;
        int effBottom = workArea.Bottom;

        try
        {
            if (screen.Primary)
            {
                IntPtr tray = FindWindow("Shell_TrayWnd", null);
                if (tray != IntPtr.Zero && IsWindowVisible(tray) && GetWindowRect(tray, out var tr))
                {
                    var trayRect = Rectangle.FromLTRB(tr.Left, tr.Top, tr.Right, tr.Bottom);
                    if (trayRect.IntersectsWith(monBounds))
                    {
                        uint edge = ResolvePrimaryTaskbarEdge(monBounds, trayRect);
                        ClampEffectiveWork(monBounds, trayRect, edge, ref effLeft, ref effTop, ref effRight, ref effBottom);
                    }
                }
            }
            else
            {
                var sb = _clsBuf ??= new StringBuilder(64);
                EnumWindows((hwnd, _) =>
                {
                    if (!IsWindowVisible(hwnd)) return true;
                    sb.Clear();
                    GetClassName(hwnd, sb, sb.Capacity);
                    if (!string.Equals(sb.ToString(), "Shell_SecondaryTrayWnd", StringComparison.Ordinal))
                        return true;
                    if (!GetWindowRect(hwnd, out var sr)) return true;
                    var secRect = Rectangle.FromLTRB(sr.Left, sr.Top, sr.Right, sr.Bottom);
                    if (!secRect.IntersectsWith(monBounds)) return true;

                    uint edge = InferEdgeFromRect(monBounds, secRect);
                    ClampEffectiveWork(monBounds, secRect, edge, ref effLeft, ref effTop, ref effRight, ref effBottom);
                    return true;
                }, IntPtr.Zero);
            }
        }
        catch { }

        Rectangle effectiveWork = (effRight - effLeft >= 200 && effBottom - effTop >= 200)
            ? Rectangle.FromLTRB(effLeft, effTop, effRight, effBottom)
            : workArea;

        return new MonitorLayoutInfo(monBounds, workArea, effectiveWork, scaleX, scaleY, isAutoHide);
    }

    public static PrimaryTaskbarState GetPrimaryTaskbarState()
    {
        var primary = Screen.PrimaryScreen ?? Screen.AllScreens[0];
        Rectangle monBounds = primary.Bounds;
        double scaleX = 1.0;
        double scaleY = 1.0;

        try
        {
            var pt = new POINT
            {
                X = primary.Bounds.Left + primary.Bounds.Width / 2,
                Y = primary.Bounds.Top + primary.Bounds.Height / 2
            };
            IntPtr hmon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (hmon != IntPtr.Zero)
            {
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(hmon, ref mi))
                {
                    monBounds = Rectangle.FromLTRB(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);
                }

                if (GetDpiForMonitor(hmon, MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
                {
                    scaleX = dpiX / 96.0;
                    scaleY = dpiY / 96.0;
                }
            }
        }
        catch { }

        bool isAutoHide = false;
        try
        {
            var stateData = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
            uint state = SHAppBarMessage(ABM_GETSTATE, ref stateData);
            isAutoHide = (state & ABS_AUTOHIDE) != 0;
        }
        catch { }

        IntPtr trayHwnd = IntPtr.Zero;
        Rectangle trayBounds = Rectangle.Empty;
        bool isVisibleOnScreen = false;
        bool isTopEdge = false;

        try
        {
            trayHwnd = FindWindow("Shell_TrayWnd", null);
            if (trayHwnd != IntPtr.Zero && IsWindowVisible(trayHwnd) && GetWindowRect(trayHwnd, out var tr))
            {
                var rect = Rectangle.FromLTRB(tr.Left, tr.Top, tr.Right, tr.Bottom);
                if (rect.Width > 0 && rect.Height > 0 && rect.Width >= rect.Height)
                {
                    trayBounds = rect;
                    uint edge = ResolvePrimaryTaskbarEdge(monBounds, rect);
                    isTopEdge = edge == ABE_TOP;

                    var inter = Rectangle.Intersect(monBounds, rect);
                    int minVisibleThickness = Math.Max(8, (int)Math.Round(12 * scaleY));
                    isVisibleOnScreen = !inter.IsEmpty && inter.Height >= minVisibleThickness && inter.Width >= 200;
                }
            }
        }
        catch { }

        return new PrimaryTaskbarState(trayHwnd, trayBounds, monBounds, scaleX, scaleY, isAutoHide, isVisibleOnScreen, isTopEdge);
    }

    private static uint ResolvePrimaryTaskbarEdge(Rectangle monBounds, Rectangle trayRect)
    {
        try
        {
            var posData = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
            if (SHAppBarMessage(ABM_GETTASKBARPOS, ref posData) != 0 && posData.uEdge <= ABE_BOTTOM)
            {
                return posData.uEdge;
            }
        }
        catch { }
        return InferEdgeFromRect(monBounds, trayRect);
    }

    private static uint InferEdgeFromRect(Rectangle monBounds, Rectangle trayRect)
    {
        bool horizontal = trayRect.Width >= trayRect.Height;
        if (horizontal)
        {
            if (Math.Abs(trayRect.Top - monBounds.Top) <= 6) return ABE_TOP;
            if (Math.Abs(trayRect.Bottom - monBounds.Bottom) <= 6) return ABE_BOTTOM;
            return (trayRect.Top + trayRect.Height / 2 < monBounds.Top + monBounds.Height / 2) ? ABE_TOP : ABE_BOTTOM;
        }
        if (Math.Abs(trayRect.Left - monBounds.Left) <= 6) return ABE_LEFT;
        if (Math.Abs(trayRect.Right - monBounds.Right) <= 6) return ABE_RIGHT;
        return (trayRect.Left + trayRect.Width / 2 < monBounds.Left + monBounds.Width / 2) ? ABE_LEFT : ABE_RIGHT;
    }

    private static void ClampEffectiveWork(
        Rectangle monBounds,
        Rectangle trayRect,
        uint edge,
        ref int effLeft,
        ref int effTop,
        ref int effRight,
        ref int effBottom)
    {
        switch (edge)
        {
            case ABE_BOTTOM:
                {
                    int thickness = monBounds.Bottom - trayRect.Top;
                    if (thickness > 8 && thickness < monBounds.Height / 2)
                        effBottom = Math.Min(effBottom, trayRect.Top);
                    break;
                }
            case ABE_TOP:
                {
                    int thickness = trayRect.Bottom - monBounds.Top;
                    if (thickness > 8 && thickness < monBounds.Height / 2)
                        effTop = Math.Max(effTop, trayRect.Bottom);
                    break;
                }
            case ABE_LEFT:
                {
                    int thickness = trayRect.Right - monBounds.Left;
                    if (thickness > 8 && thickness < monBounds.Width / 2)
                        effLeft = Math.Max(effLeft, trayRect.Right);
                    break;
                }
            case ABE_RIGHT:
                {
                    int thickness = monBounds.Right - trayRect.Left;
                    if (thickness > 8 && thickness < monBounds.Width / 2)
                        effRight = Math.Min(effRight, trayRect.Left);
                    break;
                }
        }
    }
}
