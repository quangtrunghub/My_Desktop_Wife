using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using MyDesktopWife.Models;
using MyDesktopWife.Services;

namespace MyDesktopWife;

public partial class MainWindow : Window
{
    private const double BaseCharacterHeight = 380.0;
    private const double BubbleLaneWidth = 136.0;

    private static readonly string[] ChatMessages =
    {
        "Chỉ huy ơi, em vẫn luôn ở ngay bên cạnh anh đây~ ♥",
        "Em thích nhìn nụ cười của Chỉ huy lắm. Nhớ cười nhiều lên nhé!",
        "Nơi đầu tiên em muốn quay về chính là bên cạnh Chỉ huy đấy ♥",
        "Chỉ huy vất vả rồi! Nghỉ một chút nếu thấy mệt nhé~",
        "Hihi, ngồi ở đây em có thể ngắm Chỉ huy cả ngày luôn!",
        "Chỉ huy, em thích anh nhiều lắm... thật sự rất nhiều ♥"
    };

    private static readonly string[] GreetingMessages =
    {
        "Mừng Chỉ huy quay lại! Hôm nay Marian sẽ đồng hành cùng anh nhé ♥",
        "Chào Chỉ huy! Em đã sẵn sàng nhắc uống nước và lịch trình cho anh rồi~"
    };

    // Win32 interop for borderless DWM glass transparency + per-pixel click-through
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;
    private const int WS_BORDER = 0x00800000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int DWMWA_NCRENDERING_POLICY = 2;
    private const int DWMNCRP_DISABLED = 1;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWA_BORDER_COLOR = 34;
    private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;
    private const int RGN_OR = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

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
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect);

    [DllImport("gdi32.dll")]
    private static extern int CombineRgn(IntPtr hrgnDest, IntPtr hrgnSrc1, IntPtr hrgnSrc2, int fnCombineMode);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

    private const int VK_LBUTTON = 0x01;

    private readonly ConfigService _configService;
    private readonly VoiceService _voiceService;
    private readonly ReminderService _reminderService;
    private readonly TrayIconService _trayService;

    private readonly DispatcherTimer _fullscreenTimer;
    private readonly DispatcherTimer _aimTrackTimer;
    private BulletOverlayWindow? _bulletOverlay;

    private ManagerWindow? _managerWindow;
    private bool _userHidden;
    private bool _hiddenByFullscreen;
    private bool _viewerReady;
    private bool _isUnclippedForAction;
    private bool _isFiringActive;
    private IntPtr _hwnd;
    private DateTime _lastShootVoiceUtc = DateTime.MinValue;
    private Point _muzzleLocalDip = new(320, 120);
    private Rect _cachedMonitorBounds = Rect.Empty;
    private double _lastSentAimX = -1;
    private double _lastSentAimY = -1;

    // Hitmap data sent from WebView2 (in CSS/WPF DIPs relative to window)
    private string _hitMode = "box";
    private Rect _charHitRect = new(136, 0, 320, 300);
    private int _hitGridW;
    private int _hitGridH;
    private string _hitGridData = "";

    private bool _bubbleVisible;
    private Rect _bubbleHitRect = Rect.Empty;

    public MainWindow(
        ConfigService configService,
        VoiceService voiceService,
        ReminderService reminderService,
        TrayIconService trayService)
    {
        InitializeComponent();

        _configService = configService;
        _voiceService = voiceService;
        _reminderService = reminderService;
        _trayService = trayService;

        _fullscreenTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _fullscreenTimer.Tick += FullscreenTimer_Tick;
        _fullscreenTimer.Start();

        _aimTrackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _aimTrackTimer.Tick += AimTrackTimer_Tick;

        Closed += (_, _) =>
        {
            _aimTrackTimer.Stop();
            _bulletOverlay?.Close();
            _bulletOverlay = null;
        };

        BuildSkinMenuItems();
        HookEvents();
        TryLoadWindowIcon();

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        var source = HwndSource.FromHwnd(_hwnd);
        if (source?.CompositionTarget != null)
        {
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
        }

        // Remove border/caption styles & hide from Alt+Tab
        var style = GetWindowLong(_hwnd, GWL_STYLE);
        style &= ~(WS_CAPTION | WS_THICKFRAME | WS_BORDER);
        SetWindowLong(_hwnd, GWL_STYLE, style);

        var exStyle = GetWindowLong(_hwnd, GWL_EXSTYLE);
        exStyle |= WS_EX_TOOLWINDOW;
        SetWindowLong(_hwnd, GWL_EXSTYLE, exStyle);

        // Disable DWM non-client border/shadow/rounding on Windows 11 and extend full glass sheet
        int ncrp = DWMNCRP_DISABLED;
        DwmSetWindowAttribute(_hwnd, DWMWA_NCRENDERING_POLICY, ref ncrp, sizeof(int));

        int corner = DWMWCP_DONOTROUND;
        DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        uint borderNone = DWMWA_COLOR_NONE;
        DwmSetWindowAttribute(_hwnd, DWMWA_BORDER_COLOR, ref borderNone, sizeof(uint));

        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(_hwnd, ref margins);
    }

    private void TryLoadWindowIcon()
    {
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Images", "marian_app.ico");
            if (File.Exists(icoPath))
            {
                Icon = BitmapFrame.Create(new Uri(icoPath, UriKind.Absolute));
            }
        }
        catch { }
    }

    private void HookEvents()
    {
        _reminderService.WaterReminderTriggered += (title, msg) =>
        {
            Dispatcher.Invoke(() =>
            {
                if (_hiddenByFullscreen || _userHidden) return;
                var synced = _voiceService.PlayRandom("water", _configService.Config);
                ShowSpeechBubble($"💧 {title}", synced ?? msg, "#8AB4F8", durationSeconds: 13);
                PlayHopAnimation();
            });
        };

        _reminderService.ScheduleReminderTriggered += schedule =>
        {
            Dispatcher.Invoke(() =>
            {
                if (_hiddenByFullscreen) return;
                if (_userHidden) SetUserHidden(false);
                var msg = $"Đến giờ rồi Chỉ huy ({schedule.Time}):\n{schedule.Title}";
                ShowSpeechBubble("📅 Nhắc lịch trình", msg, "#F0C987", durationSeconds: 19);
                PlayHopAnimation();
                _voiceService.PlayRandom("schedule", _configService.Config);
                _managerWindow?.RefreshScheduleList();
            });
        };

        _trayService.OpenManagerRequested += () => Dispatcher.Invoke(OpenManager);
        _trayService.ToggleVisibilityRequested += () => Dispatcher.Invoke(() => SetUserHidden(!_userHidden));
        _trayService.TestWaterRequested += () => Dispatcher.Invoke(() => _reminderService.TriggerWaterNow());
        _trayService.VoiceLanguageSelected += lang => Dispatcher.Invoke(() => SetVoiceLanguage(lang, announce: true));
        _trayService.VolumeStepRequested += delta => Dispatcher.Invoke(() => AdjustVolume(delta));
        _trayService.ToggleMuteRequested += () => Dispatcher.Invoke(ToggleMute);
        _trayService.ExitRequested += () => Dispatcher.Invoke(() => Application.Current.Shutdown());
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateWindowBoundsForScale(anchorBottomRight: false);

        if (_configService.Config.WindowLeft.HasValue && _configService.Config.WindowTop.HasValue)
        {
            Left = _configService.Config.WindowLeft.Value;
            Top = _configService.Config.WindowTop.Value;
            EnsureOnScreen();
        }
        else
        {
            SnapToTaskbarCorner();
        }

        _trayService.UpdateState(_configService.Config, !_userHidden);

        try
        {
            var cacheDir = Path.Combine(AppContext.BaseDirectory, "Data", "WebView2Cache");
            Directory.CreateDirectory(cacheDir);

            var envOptions = new CoreWebView2EnvironmentOptions(
                "--disable-background-networking --disable-sync --disable-extensions --disable-component-update --disable-default-apps --disable-features=Translate,MediaRouter,OptimizationHints,CalculateNativeWinOcclusion --renderer-process-limit=1");
            var env = await CoreWebView2Environment.CreateAsync(null, cacheDir, envOptions);
            await SpineWebView.EnsureCoreWebView2Async(env);

            SpineWebView.DefaultBackgroundColor = System.Drawing.Color.Transparent;

            var core = SpineWebView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsStatusBarEnabled = false;

            var assetsDir = Path.Combine(AppContext.BaseDirectory, "Assets");
            core.SetVirtualHostNameToFolderMapping(
                "app.local",
                assetsDir,
                CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += Core_WebMessageReceived;
            core.Navigate($"https://app.local/Spine/viewer.html?v={DateTime.UtcNow.Ticks}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Không khởi tạo được WebView2 Spine Viewer:\n{ex.Message}",
                "MyDesktopWife", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Core_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp)) return;
            var type = typeProp.GetString();

            switch (type)
            {
                case "viewerReady":
                    _viewerReady = true;
                    PushConfigToViewer();
                    var syncedGreet = _voiceService.PlayRandom("greeting", _configService.Config);
                    var greet = syncedGreet ?? GreetingMessages[Random.Shared.Next(GreetingMessages.Length)];
                    ShowSpeechBubble("♥ Marian", greet, "#E6A8C8", durationSeconds: 12);
                    _ = Task.Delay(5000).ContinueWith(_ =>
                    {
                        try
                        {
                            GC.Collect(2, GCCollectionMode.Optimized, false);
                            SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
                        }
                        catch { }
                    });
                    break;

                case "hitmap":
                    _hitMode = root.GetProperty("mode").GetString() ?? "box";
                    _charHitRect = new Rect(
                        root.GetProperty("x").GetDouble(),
                        root.GetProperty("y").GetDouble(),
                        root.GetProperty("w").GetDouble(),
                        root.GetProperty("h").GetDouble());
                    if (_hitMode == "grid")
                    {
                        _hitGridW = root.GetProperty("gw").GetInt32();
                        _hitGridH = root.GetProperty("gh").GetInt32();
                        _hitGridData = root.GetProperty("data").GetString() ?? "";
                    }
                    UpdateWindowRegion();
                    break;

                case "bubbleRect":
                    _bubbleVisible = root.GetProperty("visible").GetBoolean();
                    _bubbleHitRect = _bubbleVisible
                        ? new Rect(
                            root.GetProperty("x").GetDouble(),
                            root.GetProperty("y").GetDouble(),
                            root.GetProperty("w").GetDouble(),
                            root.GetProperty("h").GetDouble())
                        : Rect.Empty;
                    UpdateWindowRegion();
                    break;

                case "dragStart":
                    break;

                case "dragMove":
                    {
                        var forceDrag = root.TryGetProperty("force", out var fp) && fp.GetBoolean();
                        if (!_configService.Config.LockPosition || forceDrag)
                        {
                            var dx = root.GetProperty("dx").GetDouble();
                            var dy = root.GetProperty("dy").GetDouble();
                            Left += dx;
                            Top += dy;
                        }
                    }
                    break;

                case "dragEnd":
                    SavePosition();
                    break;

                case "shootStart":
                    _isUnclippedForAction = true;
                    UpdateWindowRegion();
                    _cachedMonitorBounds = GetCurrentMonitorDipBounds();
                    _lastSentAimX = -1;
                    _lastSentAimY = -1;
                    _aimTrackTimer.Start();
                    {
                        var targetDip = GetCursorDip();
                        var muzzleDip = GetCurrentMuzzleDip();
                        EnsureBulletOverlay().PrepareBattle(muzzleDip, targetDip, _configService.Config.Skin);
                    }
                    if ((DateTime.UtcNow - _lastShootVoiceUtc).TotalSeconds >= 4.0)
                    {
                        _lastShootVoiceUtc = DateTime.UtcNow;
                        _voiceService.PlayRandom("schedule", _configService.Config);
                    }
                    break;

                case "firingActive":
                    _isFiringActive = root.GetProperty("active").GetBoolean();
                    if (_isFiringActive)
                    {
                        var targetDip = GetCursorDip();
                        var muzzleDip = GetCurrentMuzzleDip();
                        EnsureBulletOverlay().StartFiring(muzzleDip, targetDip, _configService.Config.Skin);
                    }
                    else
                    {
                        _bulletOverlay?.StopFiring();
                    }
                    break;

                case "muzzle":
                    _muzzleLocalDip = new Point(
                        root.GetProperty("x").GetDouble(),
                        root.GetProperty("y").GetDouble());
                    break;

                case "shootEnd":
                    _isFiringActive = false;
                    _aimTrackTimer.Stop();
                    _bulletOverlay?.StopFiring();
                    break;

                case "actionStart":
                    _isUnclippedForAction = true;
                    UpdateWindowRegion();
                    break;

                case "coverSettled":
                    _isUnclippedForAction = false;
                    UpdateWindowRegion();
                    break;

                case "click":
                    var costumeCat = VoiceService.GetChatCategoryForSkin(_configService.Config.Skin);
                    var activeCat = _voiceService.HasAudioInCategory(costumeCat, _configService.Config) ? costumeCat : "chat";
                    var syncedChat = _voiceService.PlayRandom(activeCat, _configService.Config);
                    var msg = syncedChat ?? ChatMessages[Random.Shared.Next(ChatMessages.Length)];
                    ShowSpeechBubble("♥ Marian", msg, "#E6A8C8", durationSeconds: 12);
                    PlayHopAnimation();
                    break;

                case "wheel":
                    var wheelDelta = root.GetProperty("delta").GetDouble();
                    HandleScaleStep(wheelDelta < 0 ? 0.05 : -0.05);
                    break;

                case "contextMenu":
                    MarianContextMenu.PlacementTarget = this;
                    MarianContextMenu.Placement = PlacementMode.MousePoint;
                    MarianContextMenu.IsOpen = true;
                    break;

                case "jsError":
                    var errMsg = root.GetProperty("message").GetString();
                    LogMainError($"JS: {errMsg}");
                    break;
            }
        }
        catch (Exception ex)
        {
            LogMainError($"WebMessage error: {ex}");
        }
    }

    private static void LogMainError(string msg)
    {
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "Data");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}{Environment.NewLine}");
        }
        catch { }
    }

    private Point GetCursorDip()
    {
        if (!GetCursorPos(out var pt)) return new Point(Left + Width / 2, Top);
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget != null)
        {
            var m = src.CompositionTarget.TransformFromDevice;
            return m.Transform(new Point(pt.X, pt.Y));
        }
        return new Point(pt.X, pt.Y);
    }

    private Rect GetCurrentMonitorDipBounds()
    {
        try
        {
            var src = PresentationSource.FromVisual(this);
            var toDevice = src?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            var fromDevice = src?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;

            var centerDev = toDevice.Transform(new Point(Left + Width * 0.65, Top + Height * 0.5));
            var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)centerDev.X, (int)centerDev.Y));
            var b = scr.Bounds;
            var tl = fromDevice.Transform(new Point(b.Left, b.Top));
            var br = fromDevice.Transform(new Point(b.Right, b.Bottom));
            return new Rect(tl, br);
        }
        catch
        {
            return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        }
    }

    private Point GetCurrentMuzzleDip()
    {
        if (_muzzleLocalDip.X > 10 && _muzzleLocalDip.Y > 10)
            return new Point(Left + _muzzleLocalDip.X, Top + _muzzleLocalDip.Y);
        return new Point(Left + Width * 0.68, Top + Height * 0.42);
    }

    private BulletOverlayWindow EnsureBulletOverlay()
    {
        if (_bulletOverlay == null || !_bulletOverlay.IsLoaded)
        {
            var bounds = _cachedMonitorBounds.IsEmpty ? GetCurrentMonitorDipBounds() : _cachedMonitorBounds;
            _bulletOverlay = new BulletOverlayWindow(bounds);
            _bulletOverlay.Closed += (_, _) => _bulletOverlay = null;
        }
        return _bulletOverlay;
    }

    private void AimTrackTimer_Tick(object? sender, EventArgs e)
    {
        // Failsafe: if left mouse button was released anywhere on screen, stop shooting cleanly!
        if ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0)
        {
            _isFiringActive = false;
            _aimTrackTimer.Stop();
            _bulletOverlay?.StopFiring();
            if (_viewerReady && SpineWebView.CoreWebView2 != null)
            {
                _ = SpineWebView.CoreWebView2.ExecuteScriptAsync("window.marianApi && window.marianApi.forceStopShooting();");
            }
            return;
        }

        var cursorDip = GetCursorDip();
        var mon = _cachedMonitorBounds.IsEmpty ? GetCurrentMonitorDipBounds() : _cachedMonitorBounds;

        var nx = Math.Clamp((cursorDip.X - mon.Left) / Math.Max(1, mon.Width), 0.0, 1.0);
        if (_configService.Config.FlipHorizontal) nx = 1.0 - nx;
        var ny = Math.Clamp(1.0 - ((cursorDip.Y - mon.Top) / Math.Max(1, mon.Height)), 0.0, 1.0);

        if (_viewerReady && SpineWebView.CoreWebView2 != null
            && (Math.Abs(nx - _lastSentAimX) >= 0.003 || Math.Abs(ny - _lastSentAimY) >= 0.003))
        {
            _lastSentAimX = nx;
            _lastSentAimY = ny;
            _ = SpineWebView.CoreWebView2.ExecuteScriptAsync(
                string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"window.marianApi && window.marianApi.setAim({nx:F3},{ny:F3});"));
        }

        if (_bulletOverlay != null && _bulletOverlay.IsVisible)
        {
            var muzzleDip = GetCurrentMuzzleDip();
            _bulletOverlay.UpdatePositions(muzzleDip, cursorDip);
        }
    }

    /// <summary>
    /// Shapes the native Win32 window region tightly around Marian's visible alpha silhouette
    /// plus the active speech bubble (when shown). Every transparent pixel outside this region
    /// natively passes clicks through to underlying windows with ZERO polling CPU!
    /// </summary>
    private void UpdateWindowRegion()
    {
        if (_hwnd == IntPtr.Zero) return;

        // While aiming/reloading, temporarily unclip so Marian's raised stance never clips
        if (_isUnclippedForAction)
        {
            SetWindowRgn(_hwnd, IntPtr.Zero, true);
            return;
        }

        var src = PresentationSource.FromVisual(this);
        var scaleX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        var scaleY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        IntPtr combined = CreateRectRgn(0, 0, 0, 0);

        void UnionDipRect(double x, double y, double w, double h)
        {
            if (w <= 0 || h <= 0) return;
            int l = (int)Math.Floor(x * scaleX);
            int t = (int)Math.Floor(y * scaleY);
            int r = (int)Math.Ceiling((x + w) * scaleX);
            int b = (int)Math.Ceiling((y + h) * scaleY);
            IntPtr part = CreateRectRgn(l, t, r, b);
            CombineRgn(combined, combined, part, RGN_OR);
            DeleteObject(part);
        }

        // 1. Add Marian's visible alpha silhouette (horizontal run-length merged for speed!)
        if (_hitMode == "grid" && _hitGridW > 0 && _hitGridH > 0 && _hitGridData.Length >= _hitGridW * _hitGridH)
        {
            double cellW = _charHitRect.Width / _hitGridW;
            double cellH = _charHitRect.Height / _hitGridH;
            double pad = 6.0; // generous 6px anti-alias & soft-veil buffer so hands/veil never clip!

            for (int gy = 0; gy < _hitGridH; gy++)
            {
                int runStart = -1;
                for (int gx = 0; gx <= _hitGridW; gx++)
                {
                    bool solid = gx < _hitGridW && _hitGridData[gy * _hitGridW + gx] == '1';
                    if (solid && runStart < 0)
                    {
                        runStart = gx;
                    }
                    else if (!solid && runStart >= 0)
                    {
                        UnionDipRect(
                            _charHitRect.X + runStart * cellW - pad,
                            _charHitRect.Y + gy * cellH - pad,
                            (gx - runStart) * cellW + pad * 2,
                            cellH + pad * 2);
                        runStart = -1;
                    }
                }
            }
        }
        else if (_charHitRect.Width > 0 && _charHitRect.Height > 0)
        {
            UnionDipRect(_charHitRect.X, _charHitRect.Y, _charHitRect.Width, _charHitRect.Height);
        }

        // 2. Add visible oval speech bubble rect (excluded completely when hidden!)
        if (_bubbleVisible && _bubbleHitRect.Width > 0 && _bubbleHitRect.Height > 0)
        {
            UnionDipRect(_bubbleHitRect.X - 4, _bubbleHitRect.Y - 4, _bubbleHitRect.Width + 8, _bubbleHitRect.Height + 8);
        }

        // Windows takes ownership of 'combined' after SetWindowRgn succeeds
        if (SetWindowRgn(_hwnd, combined, true) == 0)
        {
            DeleteObject(combined);
        }
    }

    private void UpdateWindowBoundsForScale(bool anchorBottomRight)
    {
        var cfg = _configService.Config;
        var baseH = BaseCharacterHeight * Math.Clamp(cfg.Scale, 0.35, 1.8);

        (double aspectW, double aspectH) = cfg.Skin?.ToLowerInvariant() switch
        {
            "last_affection_fb" => (0.96, 1.15),
            "queen_fb"          => (1.24, 1.15),
            _                   => (1.18, 1.04)
        };

        var charW = Math.Round(baseH * aspectW);
        var charH = Math.Round(baseH * aspectH);

        var newW = BubbleLaneWidth + charW + 16;
        var newH = Math.Max(140, charH + 16);

        if (anchorBottomRight && Width > 0 && Height > 0)
        {
            Left -= (newW - Width);
            Top -= (newH - Height);
        }

        Width = newW;
        Height = newH;
    }

    private void PushConfigToViewer()
    {
        if (!_viewerReady || SpineWebView.CoreWebView2 == null) return;
        var cfg = _configService.Config;
        var payload = JsonSerializer.Serialize(new
        {
            skin = MarianSkins.GetOrDefault(cfg.Skin).Id,
            scale = Math.Clamp(cfg.Scale, 0.35, 1.8),
            flip = cfg.FlipHorizontal,
            lockPosition = cfg.LockPosition,
            bubbleScale = Math.Clamp(cfg.BubbleScale <= 0 ? 1.0 : cfg.BubbleScale, 0.6, 1.6),
            bubbleOffsetX = Math.Clamp(cfg.BubbleOffsetX, -60, 220),
            bubbleOffsetY = Math.Clamp(cfg.BubbleOffsetY, -20, 180),
            lang = cfg.VoiceLanguage
        });
        _ = SpineWebView.CoreWebView2.ExecuteScriptAsync($"window.marianApi && window.marianApi.applyConfig({payload});");
    }

    public void ApplyVisualConfig()
    {
        UpdateWindowBoundsForScale(anchorBottomRight: true);
        PushConfigToViewer();
        _trayService.UpdateState(_configService.Config, !_userHidden);
    }

    public void PreviewBubblePosition()
    {
        if (_userHidden) SetUserHidden(false);
        if (!_viewerReady || SpineWebView.CoreWebView2 == null) return;
        var langJson = JsonSerializer.Serialize(_configService.Config.VoiceLanguage);
        _ = SpineWebView.CoreWebView2.ExecuteScriptAsync($"window.marianApi && window.marianApi.previewBubble({langJson});");
    }

    public void SetVoiceLanguage(string lang, bool announce)
    {
        var normalized = string.Equals(lang, "EN", StringComparison.OrdinalIgnoreCase) ? "EN" : "JP";
        _configService.Config.VoiceLanguage = normalized;
        _configService.Save();
        PushConfigToViewer();
        _trayService.UpdateState(_configService.Config, !_userHidden);
        _managerWindow?.SyncControlsFromConfig();

        if (announce)
        {
            var label = normalized == "JP"
                ? "Đã chuyển sang giọng Tiếng Nhật (JP) 🇯🇵"
                : "Đã chuyển sang giọng Tiếng Anh (EN) 🇺🇸";
            ShowSpeechBubble("🎙️ Giọng nói", label, "#E6A8C8", durationSeconds: 10);
            PlayHopAnimation();
            _voiceService.PlayRandom("greeting", _configService.Config);
        }
    }

    public void AdjustVolume(double delta)
    {
        var cfg = _configService.Config;
        if (delta > 0 && cfg.Muted) cfg.Muted = false;

        cfg.Volume = Math.Round(Math.Clamp(cfg.Volume + delta, 0.0, 1.0), 2);
        if (cfg.Volume <= 0.001) cfg.Muted = true;

        _configService.Save();
        _voiceService.UpdateLiveVolume(cfg.Muted ? 0f : (float)cfg.Volume);
        _trayService.UpdateState(cfg, !_userHidden);
        _managerWindow?.SyncControlsFromConfig();

        var pct = (int)Math.Round(cfg.Volume * 100);
        var text = cfg.Muted ? "Đã tắt tiếng 🔇" : $"Âm lượng hiện tại: {pct}%";
        ShowSpeechBubble("🔊 Âm lượng", text, "#E6A8C8", durationSeconds: 5);
    }

    public void ToggleMute()
    {
        var cfg = _configService.Config;
        cfg.Muted = !cfg.Muted;
        if (cfg.Muted) _voiceService.Stop();
        _configService.Save();
        _trayService.UpdateState(cfg, !_userHidden);
        _managerWindow?.SyncControlsFromConfig();

        var pct = (int)Math.Round(cfg.Volume * 100);
        ShowSpeechBubble("🔊 Âm lượng", cfg.Muted ? "Đã tắt tiếng 🔇" : $"Đã bật tiếng ({pct}%) 🔊", "#E6A8C8", durationSeconds: 5);
    }

    public void TestScheduleReminder(ScheduleItem item)
    {
        if (_userHidden) SetUserHidden(false);
        var msg = $"Đến giờ rồi Chỉ huy ({item.Time}):\n{item.Title}";
        ShowSpeechBubble("📅 Nhắc lịch trình", msg, "#F0C987", durationSeconds: 15);
        PlayHopAnimation();
        _voiceService.PlayRandom("schedule", _configService.Config);
    }

    public void SnapToTaskbarCorner()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 4;
        Top = area.Bottom - Height + 8;
        SavePosition();
    }

    private void EnsureOnScreen()
    {
        var vLeft = SystemParameters.VirtualScreenLeft;
        var vTop = SystemParameters.VirtualScreenTop;
        var vRight = vLeft + SystemParameters.VirtualScreenWidth;
        var vBottom = vTop + SystemParameters.VirtualScreenHeight;

        if (Left < vLeft - 240 || Left > vRight - 120 || Top < vTop - 100 || Top > vBottom - 100)
        {
            SnapToTaskbarCorner();
        }
    }

    private void SavePosition()
    {
        _configService.Config.WindowLeft = Left;
        _configService.Config.WindowTop = Top;
        _configService.Save();
    }

    private void HandleScaleStep(double delta)
    {
        var newScale = Math.Clamp(_configService.Config.Scale + delta, 0.35, 1.8);
        if (Math.Abs(newScale - _configService.Config.Scale) < 0.001) return;

        _configService.Config.Scale = Math.Round(newScale, 2);
        _configService.Save();
        ApplyVisualConfig();
        SavePosition();
        _managerWindow?.SyncControlsFromConfig();
    }

    private void PlayHopAnimation()
    {
        if (!_viewerReady || SpineWebView.CoreWebView2 == null) return;
        _ = SpineWebView.CoreWebView2.ExecuteScriptAsync("window.marianApi && window.marianApi.hop();");
    }

    public void ShowSpeechBubble(string badge, string message, string accentHex, int durationSeconds = 13)
    {
        if (!_viewerReady || SpineWebView.CoreWebView2 == null) return;
        var b = JsonSerializer.Serialize(badge);
        var m = JsonSerializer.Serialize(message);
        var a = JsonSerializer.Serialize(accentHex);
        var l = JsonSerializer.Serialize(_configService.Config.VoiceLanguage);
        _ = SpineWebView.CoreWebView2.ExecuteScriptAsync($"window.marianApi && window.marianApi.showBubble({b},{m},{a},{l},{durationSeconds});");
    }

    private void SetViewerPaused(bool paused)
    {
        if (!_viewerReady || SpineWebView.CoreWebView2 == null) return;
        _ = SpineWebView.CoreWebView2.ExecuteScriptAsync($"window.marianApi && window.marianApi.setPaused({(paused ? "true" : "false")});");
    }

    private void FullscreenTimer_Tick(object? sender, EventArgs e)
    {
        if (!_configService.Config.AutoHideFullscreen || _userHidden)
        {
            if (_hiddenByFullscreen)
            {
                _hiddenByFullscreen = false;
                if (!_userHidden)
                {
                    Show();
                    SetViewerPaused(false);
                }
            }
            return;
        }

        var isFs = FullscreenDetector.IsAnotherAppFullscreen();
        if (isFs && !_hiddenByFullscreen)
        {
            _hiddenByFullscreen = true;
            SetViewerPaused(true);
            Hide();
        }
        else if (!isFs && _hiddenByFullscreen)
        {
            _hiddenByFullscreen = false;
            Show();
            SetViewerPaused(false);
        }
    }

    private void SetUserHidden(bool hidden)
    {
        _userHidden = hidden;
        if (hidden)
        {
            SetViewerPaused(true);
            Hide();
        }
        else
        {
            _hiddenByFullscreen = false;
            Show();
            SetViewerPaused(false);
        }
        _trayService.UpdateState(_configService.Config, !_userHidden);
    }

    public void OpenManager()
    {
        if (_managerWindow == null || !_managerWindow.IsLoaded)
        {
            _managerWindow = new ManagerWindow(this, _configService, _voiceService, _reminderService);
            _managerWindow.Show();
        }
        else
        {
            if (_managerWindow.WindowState == WindowState.Minimized)
                _managerWindow.WindowState = WindowState.Normal;
            _managerWindow.Activate();
        }
    }

    private void BuildSkinMenuItems()
    {
        MenuSkinsRoot.Items.Clear();
        foreach (var skin in MarianSkins.All)
        {
            var mi = new MenuItem
            {
                Header = skin.DisplayName,
                Tag = skin.Id,
                IsCheckable = true
            };
            mi.Click += (s, _) =>
            {
                if (s is MenuItem item && item.Tag is string skinId)
                {
                    _configService.Config.Skin = skinId;
                    _configService.Save();
                    ApplyVisualConfig();
                    SavePosition();
                    _managerWindow?.SyncControlsFromConfig();
                }
            };
            MenuSkinsRoot.Items.Add(mi);
        }
    }

    private void MarianContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        var cfg = _configService.Config;
        var pct = (int)Math.Round(cfg.Volume * 100);
        MenuVoiceRoot.Header = cfg.Muted
            ? $"🎙️ Giọng {cfg.VoiceLanguage} (Tắt tiếng)"
            : $"🎙️ Giọng {cfg.VoiceLanguage} ({pct}%)";
        MenuVoiceJp.IsChecked = !string.Equals(cfg.VoiceLanguage, "EN", StringComparison.OrdinalIgnoreCase);
        MenuVoiceEn.IsChecked = string.Equals(cfg.VoiceLanguage, "EN", StringComparison.OrdinalIgnoreCase);
        MenuMute.IsChecked = cfg.Muted;
        MenuFlip.IsChecked = cfg.FlipHorizontal;
        MenuLock.IsChecked = cfg.LockPosition;

        foreach (var obj in MenuSkinsRoot.Items)
        {
            if (obj is MenuItem mi && mi.Tag is string id)
            {
                mi.IsChecked = string.Equals(id, cfg.Skin, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private void MenuOpenManager_Click(object sender, RoutedEventArgs e) => OpenManager();
    private void MenuTestWater_Click(object sender, RoutedEventArgs e) => _reminderService.TriggerWaterNow();
    private void MenuVoiceJp_Click(object sender, RoutedEventArgs e) => SetVoiceLanguage("JP", announce: true);
    private void MenuVoiceEn_Click(object sender, RoutedEventArgs e) => SetVoiceLanguage("EN", announce: true);
    private void MenuVolumeUp_Click(object sender, RoutedEventArgs e) => AdjustVolume(0.10);
    private void MenuVolumeDown_Click(object sender, RoutedEventArgs e) => AdjustVolume(-0.10);

    private void MenuMute_Click(object sender, RoutedEventArgs e)
    {
        _configService.Config.Muted = MenuMute.IsChecked;
        if (_configService.Config.Muted) _voiceService.Stop();
        _configService.Save();
        _trayService.UpdateState(_configService.Config, !_userHidden);
        _managerWindow?.SyncControlsFromConfig();
    }

    private void MenuFlip_Click(object sender, RoutedEventArgs e)
    {
        _configService.Config.FlipHorizontal = MenuFlip.IsChecked;
        _configService.Save();
        ApplyVisualConfig();
        _managerWindow?.SyncControlsFromConfig();
    }

    private void MenuLock_Click(object sender, RoutedEventArgs e)
    {
        _configService.Config.LockPosition = MenuLock.IsChecked;
        _configService.Save();
        _managerWindow?.SyncControlsFromConfig();
    }

    private void MenuResetPos_Click(object sender, RoutedEventArgs e) => SnapToTaskbarCorner();
    private void MenuHide_Click(object sender, RoutedEventArgs e) => SetUserHidden(true);
    private void MenuExit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();
}
