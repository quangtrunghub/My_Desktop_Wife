using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MyDesktopWife.Services;

/// <summary>
/// Lightweight global WH_MOUSE_LL hook that detects clean single left-clicks on the
/// empty Windows desktop with 0ms latency and 0% CPU polling. Also dismisses the
/// floating WallpaperCarouselForm cleanly when clicking outside it.
/// </summary>
public sealed class DesktopClickHook : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const uint GA_ROOT = 2;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT pt);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    private readonly Func<int, int, bool> _onMouseDownCheckOutsideCarousel;
    private readonly Func<bool> _isSuppressed;
    private readonly Action<int, int> _onDesktopSingleClick;
    private readonly Func<IntPtr, bool>? _isWallpaperHostParent;
    private readonly LowLevelMouseProc _proc;
    private readonly StringBuilder _clsBuf = new(64);

    private IntPtr _hookId;
    private bool _armed;
    private POINT _downPt;
    private long _downTick;
    private bool _disposed;

    public bool IsInstalled => _hookId != IntPtr.Zero && !_disposed;

    public DesktopClickHook(
        Func<int, int, bool> onMouseDownCheckOutsideCarousel,
        Func<bool> isSuppressed,
        Action<int, int> onDesktopSingleClick,
        Func<IntPtr, bool>? isWallpaperHostParent = null)
    {
        _onMouseDownCheckOutsideCarousel = onMouseDownCheckOutsideCarousel;
        _isSuppressed = isSuppressed;
        _onDesktopSingleClick = onDesktopSingleClick;
        _isWallpaperHostParent = isWallpaperHostParent;
        _proc = HookCallback;

        InstallHook();
    }

    private void InstallHook()
    {
        using var curProc = Process.GetCurrentProcess();
        using var curMod = curProc.MainModule;
        IntPtr hMod = curMod != null ? GetModuleHandle(curMod.ModuleName) : IntPtr.Zero;
        _hookId = SetWindowsHookEx(WH_MOUSE_LL, _proc, hMod, 0);
    }

    public void Reinstall()
    {
        if (_disposed) return;
        _armed = false;
        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
        InstallHook();
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                var pt = info.pt;

                if (msg == WM_LBUTTONDOWN)
                {
                    if (_onMouseDownCheckOutsideCarousel(pt.X, pt.Y))
                    {
                        _armed = false;
                        return CallNextHookEx(_hookId, nCode, wParam, lParam);
                    }

                    if (!_isSuppressed() && IsDesktopSurfaceHwnd(WindowFromPoint(pt)))
                    {
                        _armed = true;
                        _downPt = pt;
                        _downTick = Environment.TickCount64;
                    }
                    else
                    {
                        _armed = false;
                    }
                }
                else if (msg == WM_LBUTTONUP && _armed)
                {
                    _armed = false;
                    if (!_isSuppressed()
                        && Math.Abs(pt.X - _downPt.X) <= 8
                        && Math.Abs(pt.Y - _downPt.Y) <= 8
                        && (Environment.TickCount64 - _downTick) <= 450
                        && IsDesktopSurfaceHwnd(WindowFromPoint(pt)))
                    {
                        _onDesktopSingleClick(pt.X, pt.Y);
                    }
                }
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private bool IsDesktopSurfaceHwnd(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        IntPtr root = GetAncestor(hwnd, GA_ROOT);
        if (root == IntPtr.Zero) root = hwnd;

        _clsBuf.Clear();
        GetClassName(root, _clsBuf, _clsBuf.Capacity);
        var rootCls = _clsBuf.ToString();

        if (rootCls == "Progman")
            return true;

        if (rootCls == "WorkerW")
        {
            if (FindWindowEx(root, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                return true;
            if (_isWallpaperHostParent != null && _isWallpaperHostParent(root))
                return true;

            _clsBuf.Clear();
            GetClassName(hwnd, _clsBuf, _clsBuf.Capacity);
            return _clsBuf.ToString() == "WorkerW";
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
    }
}
