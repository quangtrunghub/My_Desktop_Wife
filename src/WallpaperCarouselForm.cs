using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using MyDesktopWife.Models;
using MyDesktopWife.Services;
using WinFormsWebView2 = Microsoft.Web.WebView2.WinForms.WebView2;

namespace MyDesktopWife;

/// <summary>
/// Floating rounded Hyprland-style Curved Wallpaper Carousel popup that opens centered
/// on whichever monitor the user single-clicks on the desktop. Uses DWM per-pixel alpha
/// transparency WITHOUT click-through so the rounded card floats cleanly over the live desktop.
/// </summary>
public sealed class WallpaperCarouselForm : Form
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const uint LWA_ALPHA = 0x00000002;
    private const int DWMWA_NCRENDERING_POLICY = 2;
    private const int DWMNCRP_DISABLED = 1;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWA_BORDER_COLOR = 34;
    private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const int WM_DPICHANGED = 0x02E0;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS margins);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    private const uint GA_ROOT = 2;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private const int PadX = 28;
    private const int PadTop = 44;
    private const int PadBottom = 64;

    private readonly ConfigService _configService;
    private readonly WinFormsWebView2 _webView;
    private TaskCompletionSource<bool>? _readyTcs;
    private bool _initialized;
    private bool _ready;
    private bool _dwmApplied;
    private bool _isOpen;
    private bool _isClosing;
    private bool _gallerySyncedToJs;
    private bool _isFileDialogOpen;
    private bool _isOpening;
    private bool _isPreWarming;
    private int _animToken;
    private int _lastWidth;
    private int _lastHeight;
    private Rectangle _targetBounds;
    private int _curPadX = PadX;
    private int _curPadTop = PadTop;
    private int _curPadBottom = PadBottom;
    private double _currentMonitorDpiScale = 1.0;
    private DateTime _openingGuardUntilUtc = DateTime.MinValue;
    private string _targetMonitorDeviceName = "";

    public bool IsOpen => _isOpen && !IsDisposed;
    public bool IsOpening => _isOpening && !IsDisposed;
    public bool IsClosing => _isClosing && !IsDisposed;
    public bool IsFileDialogOpen => _isFileDialogOpen;
    public DateTime LastClosedUtc { get; private set; } = DateTime.MinValue;
    public Rectangle VisibleCardBounds
    {
        get
        {
            Rectangle b = _targetBounds;
            if (IsHandleCreated && GetWindowRect(Handle, out var rc))
            {
                b = Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
            }
            return new Rectangle(
                b.Left + _curPadX,
                b.Top + _curPadTop,
                Math.Max(1, b.Width - _curPadX * 2),
                Math.Max(1, b.Height - _curPadTop - _curPadBottom));
        }
    }

    public event Action<string, string>? WallpaperApplied;
    public event Action? GalleryChanged;
    public event Action<IReadOnlyList<(WallpaperGalleryItem Item, string OriginalName)>>? GalleryItemsAdded;
    public event Action<string, string>? GalleryItemRenamed;
    public event Action? OpenSettingsRequested;
    public event Action? CarouselParked;

    protected override bool ShowWithoutActivation => !_isOpen && !_isOpening;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    public WallpaperCarouselForm(ConfigService configService)
    {
        _configService = configService;

        AutoScaleMode = AutoScaleMode.None;
        Text = "MyDesktopWifeCarousel";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.Black;

        _webView = new WinFormsWebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.Transparent
        };
        Controls.Add(_webView);

        Deactivate += (_, _) =>
        {
            if ((!_isOpen && !_isOpening) || _isFileDialogOpen || _isPreWarming || DateTime.UtcNow < _openingGuardUntilUtc)
                return;
            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero && (fg == Handle || GetAncestor(fg, GA_ROOT) == Handle))
                return;
            CloseCarousel();
        };
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_DPICHANGED)
        {
            // Prevent .NET 10 WinForms from rescaling physical bounds when moving across mixed-DPI monitors
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    private void ApplyExactPhysicalBounds(int x, int y, int w, int h, bool showTopMost)
    {
        _targetBounds = new Rectangle(x, y, w, h);
        _lastWidth = w;
        _lastHeight = h;

        if (!IsHandleCreated) return;
        IntPtr insertAfter = showTopMost ? HWND_TOPMOST : IntPtr.Zero;
        uint flags = showTopMost ? SWP_SHOWWINDOW : (SWP_NOACTIVATE | SWP_NOZORDER);
        SetWindowPos(Handle, insertAfter, x, y, w, h, flags);

        if (GetWindowRect(Handle, out var actual)
            && (actual.Left != x || actual.Top != y || (actual.Right - actual.Left) != w || (actual.Bottom - actual.Top) != h))
        {
            SetWindowPos(Handle, insertAfter, x, y, w, h, flags);
        }

        _webView.Bounds = new Rectangle(0, 0, w, h);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDwmTransparencyOnce();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Color.FromArgb(0, 0, 0, 0));
    }

    private void ApplyDwmTransparencyOnce()
    {
        if (_dwmApplied || !IsHandleCreated) return;
        _dwmApplied = true;
        var h = Handle;

        int ncrp = DWMNCRP_DISABLED;
        DwmSetWindowAttribute(h, DWMWA_NCRENDERING_POLICY, ref ncrp, sizeof(int));

        int corner = DWMWCP_DONOTROUND;
        DwmSetWindowAttribute(h, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        uint borderNone = DWMWA_COLOR_NONE;
        DwmSetWindowAttribute(h, DWMWA_BORDER_COLOR, ref borderNone, sizeof(uint));

        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(h, ref margins);

        var ex = GetWindowLong(h, GWL_EXSTYLE);
        ex |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        SetWindowLong(h, GWL_EXSTYLE, ex);
        SetLayeredWindowAttributes(h, 0, 0, LWA_ALPHA);
    }

    private static void ForceForeground(IntPtr hwnd)
    {
        IntPtr fg = GetForegroundWindow();
        uint curThread = GetCurrentThreadId();
        uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
        bool attached = false;
        try
        {
            if (fgThread != 0 && fgThread != curThread)
                attached = AttachThreadInput(curThread, fgThread, true);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(curThread, fgThread, false);
        }
    }

    private static (int Width, int Height, int PadX, int PadTop, int PadBottom) ComputePopupBounds(MonitorLayoutInfo info)
    {
        var wa = info.EffectiveWork;
        var sx = info.ScaleX;
        var sy = info.ScaleY;
        double workWDip = Math.Max(360, wa.Width / sx);
        double workHDip = Math.Max(260, wa.Height / sy);

        double minCardWDip = Math.Min(680, workWDip * 0.90);
        double maxCardWDip = Math.Min(1160, workWDip * 0.70);
        double cardWDip = Math.Clamp(Math.Round(workWDip * 0.58), minCardWDip, Math.Max(minCardWDip, maxCardWDip));

        double minCardHDip = Math.Min(390, workHDip * 0.80);
        double maxCardHDip = Math.Min(560, workHDip * 0.60);
        double cardHDip = Math.Clamp(Math.Round(cardWDip * 0.52), minCardHDip, Math.Max(minCardHDip, maxCardHDip));

        int padX = (int)Math.Round(PadX * sx);
        int padTop = (int)Math.Round(PadTop * sy);
        int padBottom = (int)Math.Round(PadBottom * sy);
        int w = Math.Min(wa.Width, (int)Math.Round(cardWDip * sx) + padX * 2);
        int h = Math.Min(wa.Height, (int)Math.Round(cardHDip * sy) + padTop + padBottom);
        return (w, h, padX, padTop, padBottom);
    }

    public async Task PreWarmAsync(CoreWebView2Environment env)
    {
        if (_initialized || IsDisposed) return;
        _isPreWarming = true;
        try
        {
            var primary = Screen.PrimaryScreen ?? Screen.AllScreens[0];
            _targetMonitorDeviceName = primary.DeviceName;
            var info = TaskbarLayoutHelper.GetLiveMonitorInfo(primary);
            _currentMonitorDpiScale = info.ScaleX;
            var (w, h, padX, padTop, padBottom) = ComputePopupBounds(info);
            _curPadX = padX;
            _curPadTop = padTop;
            _curPadBottom = padBottom;
            _targetBounds = new Rectangle(-32000, -32000, w, h);
            _lastWidth = w;
            _lastHeight = h;

            Bounds = new Rectangle(-32000, -32000, w, h);
            Show();
            ApplyDwmTransparencyOnce();
            SetLayeredWindowAttributes(Handle, 0, 0, LWA_ALPHA);
            _webView.Bounds = new Rectangle(0, 0, w, h);

            await EnsureWebViewInitializedAsync(env);
            if (_readyTcs != null)
            {
                await Task.WhenAny(_readyTcs.Task, Task.Delay(8000));
            }
            if (_ready && !_isOpening && !_isOpen)
            {
                // Pre-decode all cached thumbnails & palettes offscreen so Click #1 is instant!
                PushOpenState(focusItemId: null, animate: false);
                _gallerySyncedToJs = true;
            }
        }
        finally
        {
            _isPreWarming = false;
            if (!_isOpening && !_isOpen && IsHandleCreated && !IsDisposed)
            {
                try
                {
                    if (_webView.CoreWebView2 != null)
                        _webView.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                }
                catch { }
                SetWindowPos(Handle, IntPtr.Zero, -32000, -32000, _lastWidth, _lastHeight,
                    SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
                SetLayeredWindowAttributes(Handle, 0, 0, LWA_ALPHA);
            }
        }
    }

    public void ResetTransientStateAfterUnlock()
    {
        if (IsDisposed || !IsHandleCreated || _isOpen || _isOpening) return;
        _isClosing = false;
        int ex = GetWindowLong(Handle, GWL_EXSTYLE);
        ex |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        SetWindowLong(Handle, GWL_EXSTYLE, ex);
        SetLayeredWindowAttributes(Handle, 0, 0, LWA_ALPHA);
        SetWindowPos(Handle, IntPtr.Zero, -32000, -32000, _lastWidth, _lastHeight,
            SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
    }

    private async Task EnsureWebViewInitializedAsync(CoreWebView2Environment env)
    {
        if (_initialized) return;
        _initialized = true;
        _readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await _webView.EnsureCoreWebView2Async(env);
            _webView.DefaultBackgroundColor = Color.Transparent;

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
            core.Navigate($"https://app.local/Spine/carousel.html?v={ConfigService.GetAssetVersionStamp(Path.Combine("Spine", "carousel.html"))}");
            ApplyDwmTransparencyOnce();
        }
        catch (Exception ex)
        {
            LogError($"Carousel WebView2 init failed: {ex}");
            _readyTcs.TrySetResult(false);
        }
    }

    public async Task ShowForMonitorAsync(CoreWebView2Environment env, string monitorDeviceName, string? focusItemId = null)
    {
        _animToken++;
        _isClosing = false;
        _isOpening = true;
        _isPreWarming = false;
        _openingGuardUntilUtc = DateTime.UtcNow.AddMilliseconds(220);
        try
        {
            var screens = Screen.AllScreens;
            var target = screens.FirstOrDefault(s => string.Equals(s.DeviceName, monitorDeviceName, StringComparison.OrdinalIgnoreCase))
                         ?? Screen.PrimaryScreen
                         ?? screens[0];
            _targetMonitorDeviceName = target.DeviceName;

            var info = TaskbarLayoutHelper.GetLiveMonitorInfo(target);
            _currentMonitorDpiScale = info.ScaleX;
            var wa = info.EffectiveWork;
            var (w, h, padX, padTop, padBottom) = ComputePopupBounds(info);
            _curPadX = padX;
            _curPadTop = padTop;
            _curPadBottom = padBottom;
            int x = Math.Clamp(wa.Left + (wa.Width - w) / 2, wa.Left, Math.Max(wa.Left, wa.Right - w));
            int y = Math.Clamp(wa.Top + (wa.Height - h) / 2 + (padBottom - padTop) / 2, wa.Top, Math.Max(wa.Top, wa.Bottom - h));

            if (!IsHandleCreated)
            {
                _targetBounds = new Rectangle(x, y, w, h);
                _lastWidth = w;
                _lastHeight = h;
                Bounds = _targetBounds;
                Show();
                ApplyDwmTransparencyOnce();
            }

            if (!_initialized)
            {
                await EnsureWebViewInitializedAsync(env);
            }

            if (!_ready && _readyTcs != null)
            {
                var finished = await Task.WhenAny(_readyTcs.Task, Task.Delay(8000));
                if (finished != _readyTcs.Task || !_ready) return;
            }

            // Snap window onscreen first (card starts at opacity:0) so 100% of the springy rise plays visibly
            int ex = GetWindowLong(Handle, GWL_EXSTYLE);
            ex &= ~(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE);
            SetWindowLong(Handle, GWL_EXSTYLE, ex);

            ApplyExactPhysicalBounds(x, y, w, h, showTopMost: true);
            SetLayeredWindowAttributes(Handle, 0, 255, LWA_ALPHA);
            _isOpen = true;
            try
            {
                if (_webView.CoreWebView2 != null)
                    _webView.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            }
            catch { }

            if (_gallerySyncedToJs)
            {
                PushFastShowState(focusItemId);
            }
            else
            {
                PushOpenState(focusItemId, animate: true);
                _gallerySyncedToJs = true;
            }

            _openingGuardUntilUtc = DateTime.UtcNow.AddMilliseconds(220);
            ForceForeground(Handle);
            Activate();
            _webView.Focus();
        }
        finally
        {
            _isOpening = false;
        }
    }

    public void CloseCarousel()
    {
        if ((!_isOpen && !_isOpening) || IsDisposed) return;
        _isOpen = false;
        _isClosing = true;
        LastClosedUtc = DateTime.UtcNow;
        int token = ++_animToken;

        // Immediately make window click-through so desktop/app clicks underneath never wait for sink animation
        if (IsHandleCreated)
        {
            int ex = GetWindowLong(Handle, GWL_EXSTYLE);
            ex |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
            SetWindowLong(Handle, GWL_EXSTYLE, ex);
        }

        try
        {
            if (_ready && _webView.CoreWebView2 != null)
            {
                _ = _webView.CoreWebView2.ExecuteScriptAsync($"window.carouselApi && window.carouselApi.animateClose({token});");
            }
        }
        catch { }

        _ = ParkOffscreenFallbackAsync(token);
    }

    private async Task ParkOffscreenFallbackAsync(int token)
    {
        await Task.Delay(260);
        ParkOffscreenIfStillClosing(token);
    }

    private void ParkOffscreenIfStillClosing(int token)
    {
        if (token != _animToken || !_isClosing || _isOpen || _isOpening || IsDisposed || !IsHandleCreated) return;
        _isClosing = false;
        try
        {
            if (_ready && _webView.CoreWebView2 != null)
            {
                _ = _webView.CoreWebView2.ExecuteScriptAsync("window.carouselApi && window.carouselApi.prepareHidden();");
                _webView.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            }
        }
        catch { }

        // Keep DComp surface warm offscreen at alpha=0 & click-through so next click is instant
        SetLayeredWindowAttributes(Handle, 0, 0, LWA_ALPHA);
        int ex = GetWindowLong(Handle, GWL_EXSTYLE);
        ex |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        SetWindowLong(Handle, GWL_EXSTYLE, ex);
        SetWindowPos(Handle, IntPtr.Zero, -32000, -32000, _lastWidth, _lastHeight,
            SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
        CarouselParked?.Invoke();
    }

    public void RefreshGalleryCache()
    {
        _gallerySyncedToJs = false;
        if (!_ready || _webView.CoreWebView2 == null || IsDisposed) return;
        PushOpenState(focusItemId: null, animate: _isOpen);
        _gallerySyncedToJs = true;
    }

    public void UpdateItemName(string id, string name)
    {
        if (!_ready || _webView.CoreWebView2 == null || IsDisposed) return;
        var idJson = JsonSerializer.Serialize(id);
        var nameJson = JsonSerializer.Serialize(name);
        _ = _webView.CoreWebView2.ExecuteScriptAsync($"window.carouselApi && window.carouselApi.updateItemName({idJson},{nameJson});");
    }

    public void ApplyAccentTheme(string accentHex, string accent2Hex)
    {
        if (!_ready || _webView.CoreWebView2 == null || IsDisposed) return;
        var a1 = JsonSerializer.Serialize(accentHex);
        var a2 = JsonSerializer.Serialize(accent2Hex);
        _ = _webView.CoreWebView2.ExecuteScriptAsync($"window.carouselApi && window.carouselApi.setPalette({a1},{a2});");
    }

    private string GetMonitorLabel(string deviceName)
    {
        var screens = Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
        {
            if (string.Equals(screens[i].DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                return $"Màn {i + 1} • {screens[i].Bounds.Width}×{screens[i].Bounds.Height}{(screens[i].Primary ? " (Chính)" : " (Rời)")}";
            }
        }
        return deviceName;
    }

    private void PushFastShowState(string? focusItemId = null)
    {
        if (!_ready || _webView.CoreWebView2 == null) return;
        var wp = _configService.Config.Wallpaper;
        var monState = wp.GetOrCreateMonitorState(_targetMonitorDeviceName);
        var payload = JsonSerializer.Serialize(new
        {
            monitorLabel = GetMonitorLabel(_targetMonitorDeviceName),
            activeItemId = monState.GalleryItemId ?? "",
            focusItemId = focusItemId ?? "",
            monitorDpiScale = _currentMonitorDpiScale,
            accent = wp.ThemeAccentHex,
            accent2 = wp.ThemeAccent2Hex,
            dynamicThemeEnabled = wp.DynamicThemeEnabled
        }, JsonOpts);
        _ = _webView.CoreWebView2.ExecuteScriptAsync($"window.carouselApi && window.carouselApi.showFast({payload});");
    }

    private void PushOpenState(string? focusItemId = null, bool animate = true)
    {
        if (!_ready || _webView.CoreWebView2 == null) return;
        var wp = _configService.Config.Wallpaper;
        var monState = wp.GetOrCreateMonitorState(_targetMonitorDeviceName);

        bool missingAnyThumb = false;
        var galleryPayload = wp.Gallery.Select(g =>
        {
            string thumbUrl = "";
            var thumbPath = Path.Combine(_configService.ThumbsDir, $"{g.Id}.jpg");
            if (File.Exists(thumbPath))
            {
                thumbUrl = $"https://gallery.local/.thumbs/{Uri.EscapeDataString($"{g.Id}.jpg")}";
            }
            else
            {
                missingAnyThumb = true;
            }

            return new
            {
                id = g.Id,
                name = g.Name,
                isVideo = g.IsVideo,
                url = $"https://gallery.local/{Uri.EscapeDataString(g.FileName)}",
                thumbUrl
            };
        }).ToList();

        if (missingAnyThumb)
        {
            _configService.EnsureAllThumbnailsBackground(delayMs: 200);
        }

        var payload = JsonSerializer.Serialize(new
        {
            monitorLabel = GetMonitorLabel(_targetMonitorDeviceName),
            activeItemId = monState.GalleryItemId ?? "",
            focusItemId = focusItemId ?? "",
            gallery = galleryPayload,
            monitorDpiScale = _currentMonitorDpiScale,
            accent = wp.ThemeAccentHex,
            accent2 = wp.ThemeAccent2Hex,
            dynamicThemeEnabled = wp.DynamicThemeEnabled,
            animate
        }, JsonOpts);

        _ = _webView.CoreWebView2.ExecuteScriptAsync($"window.carouselApi && window.carouselApi.open({payload});");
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
                case "carouselReady":
                    _ready = true;
                    _readyTcs?.TrySetResult(true);
                    break;

                case "closeCarousel":
                    BeginInvoke(CloseCarousel);
                    break;

                case "openSettings":
                    BeginInvoke(() =>
                    {
                        CloseCarousel();
                        OpenSettingsRequested?.Invoke();
                    });
                    break;

                case "carouselClosed":
                    {
                        int tok = root.TryGetProperty("token", out var tokEl) && tokEl.TryGetInt32(out var tv) ? tv : _animToken;
                        BeginInvoke(() => ParkOffscreenIfStillClosing(tok));
                    }
                    break;

                case "addGalleryFiles":
                    BeginInvoke(AddGalleryFilesFromDialog);
                    break;

                case "removeGalleryItem":
                    if (root.TryGetProperty("id", out var ridEl))
                    {
                        var rid = ridEl.GetString();
                        if (!string.IsNullOrWhiteSpace(rid))
                            BeginInvoke(() => RemoveGalleryItem(rid));
                    }
                    break;

                case "applyGalleryItem":
                    {
                        var gid = root.TryGetProperty("id", out var gidEl) ? (gidEl.GetString() ?? "") : "";
                        BeginInvoke(() => ApplyGalleryItem(gid));
                    }
                    break;

                case "renameGalleryItem":
                    {
                        var gid = root.TryGetProperty("id", out var gidEl) ? (gidEl.GetString() ?? "") : "";
                        var gname = root.TryGetProperty("name", out var gnameEl) ? (gnameEl.GetString() ?? "") : "";
                        if (!string.IsNullOrWhiteSpace(gid) && !string.IsNullOrWhiteSpace(gname))
                            BeginInvoke(() => RenameGalleryItem(gid, gname));
                    }
                    break;

                case "jsError":
                    LogError($"Carousel JS: {root.GetProperty("message").GetString()}");
                    break;
            }
        }
        catch (Exception ex)
        {
            LogError($"Carousel message error: {ex}");
        }
    }

    private void AddGalleryFilesFromDialog()
    {
        _isFileDialogOpen = true;
        string? lastNewId = null;
        var addedItems = new List<(WallpaperGalleryItem Item, string OriginalName)>();
        try
        {
            using var dlg = new OpenFileDialog
            {
                Title = "Thêm ảnh hoặc video vào danh sách Hình nền",
                Filter = "Ảnh & Video (*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.webm)|*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.webm|Ảnh (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp|Video (*.mp4;*.webm)|*.mp4;*.webm",
                Multiselect = true,
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) != DialogResult.OK || dlg.FileNames.Length == 0) return;

            Directory.CreateDirectory(_configService.WallpapersDir);
            foreach (var srcPath in dlg.FileNames)
            {
                try
                {
                    var ext = Path.GetExtension(srcPath).ToLowerInvariant();
                    if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".mp4" or ".webm")) continue;
                    var id = Guid.NewGuid().ToString("N")[..10];
                    var fileName = $"{id}{ext}";
                    var origName = Path.GetFileNameWithoutExtension(srcPath);
                    File.Copy(srcPath, Path.Combine(_configService.WallpapersDir, fileName), overwrite: true);
                    var item = new WallpaperGalleryItem
                    {
                        Id = id,
                        Name = origName,
                        FileName = fileName,
                        IsVideo = ext is ".mp4" or ".webm"
                    };
                    _configService.EnsureThumbnail(item);
                    _configService.Config.Wallpaper.Gallery.Add(item);
                    addedItems.Add((item, origName));
                    lastNewId = id;
                }
                catch (Exception ex)
                {
                    LogError($"Add gallery file failed ({srcPath}): {ex.Message}");
                }
            }
        }
        finally
        {
            _isFileDialogOpen = false;
        }

        if (lastNewId != null)
        {
            _configService.Save();
            _gallerySyncedToJs = false;
            GalleryItemsAdded?.Invoke(addedItems);
            GalleryChanged?.Invoke();
            Activate();
            Focus();
            _webView.Focus();
            PushOpenState(lastNewId);
            _gallerySyncedToJs = true;
        }
        else if (Visible)
        {
            Activate();
        }
    }

    private void RenameGalleryItem(string id, string rawName)
    {
        var cleanName = rawName.Trim();
        if (cleanName.Length == 0) return;
        if (cleanName.Length > 48) cleanName = cleanName[..48].Trim();

        var item = _configService.Config.Wallpaper.Gallery
            .FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase));
        if (item == null || string.Equals(item.Name, cleanName, StringComparison.Ordinal)) return;

        item.Name = cleanName;
        _configService.Save();
        GalleryItemRenamed?.Invoke(id, cleanName);
    }

    private void RemoveGalleryItem(string id)
    {
        var wp = _configService.Config.Wallpaper;
        var item = wp.Gallery.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase));
        if (item == null) return;

        wp.Gallery.Remove(item);
        _configService.DeleteThumbnail(item.Id);
        try
        {
            var full = Path.Combine(_configService.WallpapersDir, item.FileName);
            if (File.Exists(full)) File.Delete(full);
        }
        catch (Exception ex)
        {
            LogError($"Delete gallery file failed: {ex.Message}");
        }

        var affectedMonitors = wp.Monitors
            .Where(m => string.Equals(m.GalleryItemId, id, StringComparison.OrdinalIgnoreCase))
            .Select(m => m.DeviceName)
            .ToList();
        foreach (var m in wp.Monitors)
        {
            if (string.Equals(m.GalleryItemId, id, StringComparison.OrdinalIgnoreCase))
                m.GalleryItemId = "";
        }

        _configService.Save();
        _gallerySyncedToJs = false;
        GalleryChanged?.Invoke();
        foreach (var mon in affectedMonitors)
        {
            WallpaperApplied?.Invoke(mon, "");
        }
        PushOpenState();
        _gallerySyncedToJs = true;
    }

    private void ApplyGalleryItem(string galleryItemId)
    {
        var wp = _configService.Config.Wallpaper;
        string cleanId = "";
        if (!string.IsNullOrWhiteSpace(galleryItemId))
        {
            var item = wp.Gallery.FirstOrDefault(g => string.Equals(g.Id, galleryItemId, StringComparison.OrdinalIgnoreCase));
            if (item == null) return;
            cleanId = item.Id;
        }

        var st = wp.GetOrCreateMonitorState(_targetMonitorDeviceName);
        st.GalleryItemId = cleanId;
        _configService.Save();

        WallpaperApplied?.Invoke(_targetMonitorDeviceName, cleanId);
        PushFastShowState(cleanId);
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
