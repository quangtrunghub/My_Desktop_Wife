using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using MyDesktopWife.Models;
using MyDesktopWife.Services;
using WinFormsWebView2 = Microsoft.Web.WebView2.WinForms.WebView2;

namespace MyDesktopWife;

/// <summary>
/// Permanently embedded Live Wallpaper host sitting behind Windows desktop icons
/// (supports Windows 11 24H2/25H2/26H2 Raised Desktop Progman->SHELLDLL_DefView layering
/// and legacy Windows 10/11 WorkerW sibling layering).
/// Never detaches from the desktop and keeps Win32 input disabled (EnableWindow=false)
/// so desktop clicks/drag/selection are never blocked on any monitor.
/// Detects clean single-clicks on empty desktop to pop up the floating WallpaperCarouselForm.
/// </summary>
public sealed class WallpaperHostForm : Form
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_VISIBLE = 0x10000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const int WM_DPICHANGED = 0x02E0;
    private const uint GW_HWNDPREV = 3;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint RDW_INVALIDATE = 0x0001;
    private const uint RDW_ERASE = 0x0004;
    private const uint RDW_ALLCHILDREN = 0x0080;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern bool EnableWindow(IntPtr hWnd, bool bEnable);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll")]
    private static extern int MapWindowPoints(IntPtr hWndFrom, IntPtr hWndTo, ref POINT lpPoints, uint cPoints);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly ConfigService _configService;
    private readonly ReminderService _reminderService;
    private readonly Func<int>? _getPrimaryClockBottomPx;
    private readonly WinFormsWebView2 _webView;
    private readonly System.Windows.Forms.Timer _coverCheckTimer;
    private readonly System.Windows.Forms.Timer _widgetSyncTimer;

    private bool _viewerReady;
    private bool _isPaused;
    private string? _lastWidgetPayload;
    private Rectangle _targetMonitorBounds;
    private IntPtr _desktopParentHwnd;
    private IntPtr _defViewHwnd;
    private bool _isRaisedDesktop;

    public string MonitorDeviceName { get; }
    public bool IsPrimaryMonitor { get; private set; }
    public Rectangle TargetMonitorBounds => _targetMonitorBounds;
    public IntPtr DesktopParentHwnd => _desktopParentHwnd;

    public event Action<WallpaperHostForm>? DesktopSingleClicked;
    public event Action<string>? ScheduleDoneToggled;
    public event Action<string, string>? ThemePaletteChanged;

    protected override bool ShowWithoutActivation => true;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_DPICHANGED)
        {
            // Keep exact physical monitor bounds managed by AttachToDesktop()
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == WM_WINDOWPOSCHANGING && _isRaisedDesktop && _defViewHwnd != IntPtr.Zero)
        {
            var wp = Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
            if ((wp.flags & SWP_NOZORDER) == 0 && wp.hwndInsertAfter == IntPtr.Zero)
            {
                wp.hwndInsertAfter = _defViewHwnd;
                Marshal.StructureToPtr(wp, m.LParam, false);
            }
        }
        base.WndProc(ref m);
    }

    private void EnsureBelowDefView()
    {
        if (!_isRaisedDesktop || _defViewHwnd == IntPtr.Zero || !IsHandleCreated) return;
        IntPtr prev = GetWindow(Handle, GW_HWNDPREV);
        int guard = 0;
        while (prev != IntPtr.Zero && guard++ < 32)
        {
            if (prev == _defViewHwnd) return;
            prev = GetWindow(prev, GW_HWNDPREV);
        }
        SetWindowPos(Handle, _defViewHwnd, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public WallpaperHostForm(
        ConfigService configService,
        ReminderService reminderService,
        string monitorDeviceName,
        Func<int>? getPrimaryClockBottomPx = null)
    {
        _configService = configService;
        _reminderService = reminderService;
        _getPrimaryClockBottomPx = getPrimaryClockBottomPx;
        MonitorDeviceName = monitorDeviceName;

        AutoScaleMode = AutoScaleMode.None;
        Text = $"MyDesktopWifeWallpaper [{monitorDeviceName}]";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(11, 13, 21);

        _webView = new WinFormsWebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(11, 13, 21)
        };
        Controls.Add(_webView);

        _coverCheckTimer = new System.Windows.Forms.Timer { Interval = 3500 };
        _coverCheckTimer.Tick += (_, _) =>
        {
            EnsureBelowDefView();
            UpdateAutoPauseState();
        };

        _widgetSyncTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        _widgetSyncTimer.Tick += (_, _) => PushWidgetData();
    }

    public async Task InitializeAsync(CoreWebView2Environment sharedEnv)
    {
        _targetMonitorBounds = ResolveTargetMonitorBounds();
        if (_targetMonitorBounds.IsEmpty) return;

        Bounds = new Rectangle(-32000, -32000, _targetMonitorBounds.Width, _targetMonitorBounds.Height);
        Show();

        try
        {
            await _webView.EnsureCoreWebView2Async(sharedEnv);

            var core = _webView.CoreWebView2;
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsStatusBarEnabled = false;

            var assetsDir = Path.Combine(AppContext.BaseDirectory, "Assets");
            core.SetVirtualHostNameToFolderMapping("app.local", assetsDir, CoreWebView2HostResourceAccessKind.Allow);

            Directory.CreateDirectory(_configService.WallpapersDir);
            core.SetVirtualHostNameToFolderMapping("gallery.local", _configService.WallpapersDir, CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += Core_WebMessageReceived;
            core.Navigate($"https://app.local/Spine/wallpaper.html?v={ConfigService.GetAssetVersionStamp(Path.Combine("Spine", "wallpaper.html"))}");

            AttachToDesktop();

            _coverCheckTimer.Start();
            SyncActiveTimers();
        }
        catch (Exception ex)
        {
            LogError($"Wallpaper WebView2 init failed: {ex}");
        }
    }

    public Rectangle ResolveTargetMonitorBounds()
    {
        var match = Screen.AllScreens.FirstOrDefault(s =>
            string.Equals(s.DeviceName, MonitorDeviceName, StringComparison.OrdinalIgnoreCase));
        if (match != null)
        {
            IsPrimaryMonitor = match.Primary;
            return match.Bounds;
        }
        return Rectangle.Empty;
    }

    private (IntPtr ParentHwnd, IntPtr DefViewHwnd, bool RaisedDesktop) ResolveDesktopHost()
    {
        IntPtr progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return (IntPtr.Zero, IntPtr.Zero, false);

        SendMessageTimeout(progman, 0x052C, new UIntPtr(0xD), new IntPtr(0x1), 0, 1000, out _);

        IntPtr defViewChild = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defViewChild != IntPtr.Zero)
        {
            return (progman, defViewChild, true);
        }

        IntPtr workerW = IntPtr.Zero;
        EnumWindows((topHandle, _) =>
        {
            IntPtr p = FindWindowEx(topHandle, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (p != IntPtr.Zero)
            {
                workerW = FindWindowEx(IntPtr.Zero, topHandle, "WorkerW", null);
                return false;
            }
            return true;
        }, IntPtr.Zero);

        return (workerW != IntPtr.Zero ? workerW : progman, IntPtr.Zero, false);
    }

    public void AttachToDesktop()
    {
        if (!IsHandleCreated) return;
        _targetMonitorBounds = ResolveTargetMonitorBounds();
        if (_targetMonitorBounds.IsEmpty) return;

        var (parent, defView, raised) = ResolveDesktopHost();
        _desktopParentHwnd = parent;
        _defViewHwnd = defView;
        _isRaisedDesktop = raised;

        if (parent == IntPtr.Zero) return;

        TopMost = false;

        uint style = unchecked((uint)GetWindowLong(Handle, GWL_STYLE));
        style = (style & ~WS_POPUP) | WS_CHILD | WS_VISIBLE;
        SetWindowLong(Handle, GWL_STYLE, unchecked((int)style));

        int ex = GetWindowLong(Handle, GWL_EXSTYLE);
        ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT;
        SetWindowLong(Handle, GWL_EXSTYLE, ex);

        // Permanently disable Win32 input so desktop icons/clicks/drag NEVER get swallowed on any monitor
        EnableWindow(Handle, false);

        SetParent(Handle, parent);

        var pt = new POINT { X = _targetMonitorBounds.Left, Y = _targetMonitorBounds.Top };
        MapWindowPoints(IntPtr.Zero, parent, ref pt, 1);

        IntPtr insertAfter = (_isRaisedDesktop && defView != IntPtr.Zero) ? defView : IntPtr.Zero;
        SetWindowPos(
            Handle,
            insertAfter,
            pt.X,
            pt.Y,
            _targetMonitorBounds.Width,
            _targetMonitorBounds.Height,
            SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED);

        _webView.Bounds = new Rectangle(0, 0, _targetMonitorBounds.Width, _targetMonitorBounds.Height);
        PerformLayout();
        EnsureBelowDefView();
        try { BeginInvoke(EnsureBelowDefView); } catch { }
        UpdateAutoPauseState();
    }

    public void OnSessionUnlocked()
    {
        if (IsDisposed || !IsHandleCreated) return;
        bool parentInvalid = _desktopParentHwnd == IntPtr.Zero || !IsWindow(_desktopParentHwnd);
        bool defViewInvalid = _isRaisedDesktop && (_defViewHwnd == IntPtr.Zero || !IsWindow(_defViewHwnd));
        if (parentInvalid || defViewInvalid)
        {
            AttachToDesktop();
        }
        else
        {
            EnsureBelowDefView();
            UpdateAutoPauseState();
        }
    }

    public void RefreshMonitorAndConfig(bool animateTransition = false)
    {
        AttachToDesktop();
        PushFullConfig(animateTransition);
        PushWidgetData(force: true);
    }

    public void PushFullConfig(bool animateTransition = false)
    {
        if (!_viewerReady || _webView.CoreWebView2 == null) return;
        var wp = _configService.Config.Wallpaper;
        var monState = wp.GetOrCreateMonitorState(MonitorDeviceName);
        var item = !string.IsNullOrWhiteSpace(monState.GalleryItemId)
            ? wp.Gallery.FirstOrDefault(g => string.Equals(g.Id, monState.GalleryItemId, StringComparison.OrdinalIgnoreCase))
            : null;

        var screenMatch = Screen.AllScreens.FirstOrDefault(s =>
            string.Equals(s.DeviceName, MonitorDeviceName, StringComparison.OrdinalIgnoreCase));
        Rectangle monBounds = _targetMonitorBounds;
        Rectangle wa = _targetMonitorBounds;
        double monitorDpiScale = 1.0;
        DesktopIconDockWindow.DockLayoutMetrics dockLayout = default;
        if (screenMatch != null)
        {
            var info = TaskbarLayoutHelper.GetLiveMonitorInfo(screenMatch);
            monBounds = info.MonitorBounds;
            wa = info.EffectiveWork;
            monitorDpiScale = info.ScaleX;
            dockLayout = DesktopIconDockWindow.ComputeDockLayout(info);
        }
        bool hasIconDock = IsPrimaryMonitor && wp.DockDesktopIcons;
        bool showClock = IsPrimaryMonitor && wp.ShowClock && !wp.ClockAlwaysOnTop;
        bool reserveClockSpace = IsPrimaryMonitor && wp.ShowClock
            && (!wp.ClockAlwaysOnTop || (!wp.ClockOverlayLeft.HasValue && !wp.ClockOverlayTop.HasValue));
        int clockBottomPx = (IsPrimaryMonitor && reserveClockSpace && wp.ClockAlwaysOnTop)
            ? (_getPrimaryClockBottomPx?.Invoke() ?? 0)
            : 0;

        int dockTopFromBottomPx = screenMatch != null
            ? Math.Max(0, monBounds.Bottom - dockLayout.PhysTop)
            : Math.Max(0, monBounds.Bottom - wa.Bottom);

        string? bgUrl = null;
        if (item != null)
        {
            if (!item.IsVideo)
            {
                var cachedScaled = _configService.TryGetCachedDisplayScaledWallpaper(item, monBounds.Width, monBounds.Height);
                if (!string.IsNullOrEmpty(cachedScaled))
                {
                    bgUrl = $"https://gallery.local/.scaled/{Uri.EscapeDataString(cachedScaled)}";
                }
                else
                {
                    // Serve original immediately (0ms UI latency, Chromium applies EXIF natively)
                    // and pre-generate the display-scaled cache in the background for next launch!
                    bgUrl = $"https://gallery.local/{Uri.EscapeDataString(item.FileName)}";
                    var bgItem = item;
                    int tw = monBounds.Width;
                    int th = monBounds.Height;
                    _ = Task.Run(() => _configService.EnsureDisplayScaledWallpaper(bgItem, tw, th));
                }
            }
            else
            {
                bgUrl = $"https://gallery.local/{Uri.EscapeDataString(item.FileName)}";
            }
        }

        var payload = JsonSerializer.Serialize(new
        {
            fps = wp.TargetFps,
            bgUrl,
            isVideo = item?.IsVideo ?? false,
            dim = wp.BackgroundDim,
            isPrimary = IsPrimaryMonitor,
            showClock,
            reserveClockSpace,
            clockStyle = wp.ClockStyle,
            clockOpacity = wp.ClockOpacity,
            clockScale = wp.ClockScale,
            showSchedule = wp.ShowSchedule,
            hasIconDock,
            monitorWidthPx = monBounds.Width,
            monitorHeightPx = monBounds.Height,
            monitorDpiScale,
            clockBottomPx,
            workLeftPx = wa.Left - monBounds.Left,
            workTopPx = wa.Top - monBounds.Top,
            workRightInsetPx = Math.Max(0, monBounds.Right - wa.Right),
            workBottomInsetPx = Math.Max(0, monBounds.Bottom - wa.Bottom),
            workWidthPx = wa.Width,
            workHeightPx = wa.Height,
            dockTopFromBottomPx,
            dynamicThemeEnabled = wp.DynamicThemeEnabled,
            animate = animateTransition
        }, JsonOpts);

        _ = _webView.CoreWebView2.ExecuteScriptAsync($"window.wallpaperApi && window.wallpaperApi.applyState({payload});");
        SyncActiveTimers();
    }

    public void PushWidgetData(bool force = false)
    {
        if (!_viewerReady || _webView.CoreWebView2 == null) return;
        if (!force && (_isPaused || !_configService.Config.Wallpaper.ShowSchedule)) return;

        var cfg = _configService.Config;
        var rem = _reminderService.GetWaterRemaining();
        var waterText = cfg.WaterReminderEnabled
            ? $"Uống nước sau {(int)rem.TotalMinutes:D2}:{rem.Seconds:D2}"
            : "Nhắc uống nước: Đang tắt";

        var upcoming = cfg.ScheduleReminderEnabled
            ? cfg.Schedules
                .Where(s => s.Enabled)
                .OrderBy(s => s.Time, StringComparer.Ordinal)
                .Take(8)
                .Select(s => new { id = s.Id, time = s.Time, title = s.Title, done = s.IsCompletedToday })
                .ToList()
            : new();

        var payload = JsonSerializer.Serialize(new
        {
            scheduleEnabled = cfg.ScheduleReminderEnabled,
            waterEnabled = cfg.WaterReminderEnabled,
            waterText,
            schedules = upcoming
        }, JsonOpts);

        if (!force && string.Equals(payload, _lastWidgetPayload, StringComparison.Ordinal)) return;
        _lastWidgetPayload = payload;

        _webView.CoreWebView2.PostWebMessageAsString("W:" + payload);
    }

    private void UpdateAutoPauseState()
    {
        if (!_configService.Config.Wallpaper.AutoPauseWhenCovered)
        {
            SetPaused(false);
            return;
        }
        bool covered = FullscreenDetector.IsMonitorCovered(_targetMonitorBounds, Handle);
        SetPaused(covered);
    }

    private void SyncActiveTimers()
    {
        if (IsDisposed) return;
        var cfg = _configService.Config;
        bool anyWidgetActive = cfg.ScheduleReminderEnabled || cfg.WaterReminderEnabled;
        bool wantWidgets = !_isPaused && cfg.Wallpaper.ShowSchedule && anyWidgetActive;
        _widgetSyncTimer.Interval = cfg.WaterReminderEnabled
            ? (IsPrimaryMonitor ? 5000 : 10000)
            : 30000;
        if (_widgetSyncTimer.Enabled != wantWidgets) _widgetSyncTimer.Enabled = wantWidgets;
    }

    private void SetPaused(bool paused)
    {
        if (_isPaused == paused) return;
        _isPaused = paused;
        if (_viewerReady && _webView.CoreWebView2 != null)
        {
            _ = _webView.CoreWebView2.ExecuteScriptAsync($"window.wallpaperApi && window.wallpaperApi.setPaused({(paused ? "true" : "false")});");
        }
        SyncActiveTimers();
        if (!paused) PushWidgetData();
    }

    public void HandleDesktopClickAtScreenPoint(int screenX, int screenY)
    {
        if (_isPaused) UpdateAutoPauseState();
        if (_isPaused || !_viewerReady || _webView.CoreWebView2 == null) return;
        if (!_targetMonitorBounds.Contains(screenX, screenY)) return;
        double nx = Math.Clamp((screenX - _targetMonitorBounds.Left) / (double)Math.Max(1, _targetMonitorBounds.Width), 0.0, 1.0);
        double ny = Math.Clamp((screenY - _targetMonitorBounds.Top) / (double)Math.Max(1, _targetMonitorBounds.Height), 0.0, 1.0);
        _ = _webView.CoreWebView2.ExecuteScriptAsync(
            string.Create(CultureInfo.InvariantCulture, $"window.wallpaperApi&&window.wallpaperApi.desktopClick({nx:F3},{ny:F3});"));
    }

    private void Core_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var tp)) return;
            var type = tp.GetString();

            switch (type)
            {
                case "wallpaperReady":
                    _viewerReady = true;
                    EnsureBelowDefView();
                    PushFullConfig(animateTransition: false);
                    PushWidgetData(force: true);
                    UpdateAutoPauseState();
                    break;

                case "openCarouselFromDesktop":
                    if (_configService.Config.Wallpaper.ClickDesktopOpensCarousel)
                    {
                        BeginInvoke(() => DesktopSingleClicked?.Invoke(this));
                    }
                    break;

                case "toggleScheduleDone":
                    if (root.TryGetProperty("id", out var sidEl))
                    {
                        var sid = sidEl.GetString();
                        if (!string.IsNullOrWhiteSpace(sid))
                            ScheduleDoneToggled?.Invoke(sid);
                    }
                    break;

                case "themePaletteChanged":
                    {
                        var acc1 = root.TryGetProperty("accent", out var a1El) ? (a1El.GetString() ?? "") : "";
                        var acc2 = root.TryGetProperty("accent2", out var a2El) ? (a2El.GetString() ?? "") : "";
                        if (!string.IsNullOrWhiteSpace(acc1))
                            ThemePaletteChanged?.Invoke(acc1, string.IsNullOrWhiteSpace(acc2) ? acc1 : acc2);
                    }
                    break;

                case "jsError":
                    LogError($"Wallpaper JS: {root.GetProperty("message").GetString()}");
                    break;
            }
        }
        catch (Exception ex)
        {
            LogError($"Wallpaper message error: {ex}");
        }
    }

    public void DetachAndClose()
    {
        _coverCheckTimer.Stop();
        _widgetSyncTimer.Stop();

        try
        {
            if (IsHandleCreated)
            {
                EnableWindow(Handle, true);
                SetParent(Handle, IntPtr.Zero);
            }
            if (_desktopParentHwnd != IntPtr.Zero)
            {
                RedrawWindow(_desktopParentHwnd, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN);
            }
        }
        catch { }

        try { _webView.Dispose(); } catch { }
        try { Close(); } catch { }
        try { Dispose(); } catch { }
    }

    private static void LogError(string msg)
    {
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "Data");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}{Environment.NewLine}");
        }
        catch { }
    }
}
