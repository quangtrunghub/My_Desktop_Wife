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

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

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
    private MarianRenderForm? _renderForm;
    private HitboxWindow? _hitboxWindow;

    private ManagerWindow? _managerWindow;
    private bool _userHidden;
    private bool _hiddenByFullscreen;
    private bool _viewerReady;
    private bool _isFiringActive;
    private bool _showHitboxOutline;
    private DateTime _lastShootVoiceUtc = DateTime.MinValue;
    private Point _muzzleLocalDip = new(320, 120);
    private Rect _cachedMonitorBounds = Rect.Empty;
    private double _lastSentAimX = -1;
    private double _lastSentAimY = -1;

    // Logical bounds of the Marian display window in WPF DIPs
    private double _winLeft;
    private double _winTop;
    private double _winWidth = 480;
    private double _winHeight = 310;

    // Belly anchor reported from WebView2 (in CSS/WPF DIPs relative to MarianRenderForm)
    private double _bellyLocalX = 290;
    private double _bellyLocalY = 175;
    private double _bellyCharW = 300;
    private double _bellyCharH = 285;
    private bool _hasBellyAnchor;

    private CoreWebView2? ActiveWebView => _renderForm?.WebView.CoreWebView2;

    public bool ShowHitboxOutline => _showHitboxOutline;
    public bool IsPositionLocked => _configService.Config.LockPosition;
    public bool IsCurrentSkinCombat => !(_configService.Config.Skin?.EndsWith("_fb", StringComparison.OrdinalIgnoreCase) ?? false);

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

        Closed += (_, _) => DisposeWindows();

        BuildSkinMenuItems();
        HookEvents();
        TryLoadWindowIcon();
    }

    public void DisposeWindows()
    {
        _fullscreenTimer.Stop();
        _aimTrackTimer.Stop();
        try { _bulletOverlay?.Close(); } catch { }
        _bulletOverlay = null;
        try { _hitboxWindow?.Close(); } catch { }
        _hitboxWindow = null;
        try { _renderForm?.Close(); _renderForm?.Dispose(); } catch { }
        _renderForm = null;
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

    public async void StartApp()
    {
        UpdateWindowBoundsForScale(anchorBottomRight: false);

        if (_configService.Config.WindowLeft.HasValue && _configService.Config.WindowTop.HasValue)
        {
            _winLeft = _configService.Config.WindowLeft.Value;
            _winTop = _configService.Config.WindowTop.Value;
            EnsureOnScreen();
        }
        else
        {
            SnapToTaskbarCorner();
        }

        _trayService.UpdateState(_configService.Config, !_userHidden);

        _renderForm = new MarianRenderForm();
        _renderForm.Show();
        EnsureHitboxWindow();
        SyncRenderAndHitboxBounds();

        try
        {
            var cacheDir = Path.Combine(AppContext.BaseDirectory, "Data", "WebView2Cache");
            Directory.CreateDirectory(cacheDir);

            var envOptions = new CoreWebView2EnvironmentOptions(
                "--disable-background-networking --disable-sync --disable-extensions --disable-component-update --disable-default-apps --disable-features=Translate,MediaRouter,OptimizationHints,CalculateNativeWinOcclusion --renderer-process-limit=1");
            var env = await CoreWebView2Environment.CreateAsync(null, cacheDir, envOptions);
            await _renderForm.WebView.EnsureCoreWebView2Async(env);

            _renderForm.WebView.DefaultBackgroundColor = System.Drawing.Color.Transparent;

            var core = _renderForm.WebView.CoreWebView2;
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
            _renderForm.ApplyDwmAndClickThrough();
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
                    _renderForm?.ApplyDwmAndClickThrough();
                    PushConfigToViewer();
                    var greetCat = string.Equals(_configService.Config.Skin, "guilty_bunny_fb", StringComparison.OrdinalIgnoreCase)
                        ? "guilty_bunny_chat"
                        : "greeting";
                    var syncedGreet = _voiceService.PlayRandom(greetCat, _configService.Config);
                    var greet = syncedGreet ?? GreetingMessages[Random.Shared.Next(GreetingMessages.Length)];
                    ShowSpeechBubble($"♥ {MarianSkins.GetCharacterName(_configService.Config.Skin)}", greet, "#E6A8C8", durationSeconds: 12);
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

                case "bellyAnchor":
                    _bellyLocalX = root.GetProperty("x").GetDouble();
                    _bellyLocalY = root.GetProperty("y").GetDouble();
                    _bellyCharW = root.GetProperty("charW").GetDouble();
                    _bellyCharH = root.GetProperty("charH").GetDouble();
                    _hasBellyAnchor = true;
                    SyncHitboxBounds();
                    break;

                case "shootStart":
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
                case "coverSettled":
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

    private (double ScaleX, double ScaleY) GetDpiScale()
    {
        if (_hitboxWindow != null)
        {
            var src = PresentationSource.FromVisual(_hitboxWindow);
            if (src?.CompositionTarget != null)
            {
                return (src.CompositionTarget.TransformToDevice.M11, src.CompositionTarget.TransformToDevice.M22);
            }
        }
        return (1.0, 1.0);
    }

    private Point GetCursorDip()
    {
        if (!GetCursorPos(out var pt)) return new Point(_winLeft + _winWidth / 2, _winTop);
        var (sx, sy) = GetDpiScale();
        return new Point(pt.X / sx, pt.Y / sy);
    }

    private Rect GetCurrentMonitorDipBounds()
    {
        try
        {
            var (sx, sy) = GetDpiScale();
            var centerDevX = (int)Math.Round((_winLeft + _winWidth * 0.65) * sx);
            var centerDevY = (int)Math.Round((_winTop + _winHeight * 0.5) * sy);
            var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(centerDevX, centerDevY));
            var b = scr.Bounds;
            return new Rect(b.Left / sx, b.Top / sy, b.Width / sx, b.Height / sy);
        }
        catch
        {
            return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        }
    }

    private Point GetCurrentMuzzleDip()
    {
        if (_muzzleLocalDip.X > 10 && _muzzleLocalDip.Y > 10)
            return new Point(_winLeft + _muzzleLocalDip.X, _winTop + _muzzleLocalDip.Y);
        return new Point(_winLeft + _winWidth * 0.68, _winTop + _winHeight * 0.42);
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
            _hitboxWindow?.ForceResetPointerState();
            if (_viewerReady && ActiveWebView != null)
            {
                _ = ActiveWebView.ExecuteScriptAsync("window.marianApi && window.marianApi.forceStopShooting();");
            }
            return;
        }

        var cursorDip = GetCursorDip();
        var mon = _cachedMonitorBounds.IsEmpty ? GetCurrentMonitorDipBounds() : _cachedMonitorBounds;

        var nx = Math.Clamp((cursorDip.X - mon.Left) / Math.Max(1, mon.Width), 0.0, 1.0);
        if (_configService.Config.FlipHorizontal) nx = 1.0 - nx;
        var ny = Math.Clamp(1.0 - ((cursorDip.Y - mon.Top) / Math.Max(1, mon.Height)), 0.0, 1.0);

        if (_viewerReady && ActiveWebView != null
            && (Math.Abs(nx - _lastSentAimX) >= 0.003 || Math.Abs(ny - _lastSentAimY) >= 0.003))
        {
            _lastSentAimX = nx;
            _lastSentAimY = ny;
            _ = ActiveWebView.ExecuteScriptAsync(
                string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"window.marianApi && window.marianApi.setAim({nx:F3},{ny:F3});"));
        }

        if (_bulletOverlay != null && _bulletOverlay.IsVisible)
        {
            var muzzleDip = GetCurrentMuzzleDip();
            _bulletOverlay.UpdatePositions(muzzleDip, cursorDip);
        }
    }

    private void EnsureHitboxWindow()
    {
        if (_hitboxWindow != null && _hitboxWindow.IsLoaded) return;
        _hitboxWindow = new HitboxWindow(this);
        if (_renderForm != null && _renderForm.IsHandleCreated)
        {
            new WindowInteropHelper(_hitboxWindow).Owner = _renderForm.Handle;
        }
        _hitboxWindow.SetPersistentOutline(_showHitboxOutline);
        if (!_userHidden && !_hiddenByFullscreen)
        {
            _hitboxWindow.Show();
        }
    }

    private void SyncRenderAndHitboxBounds()
    {
        if (_renderForm != null)
        {
            var (sx, sy) = GetDpiScale();
            _renderForm.SetPhysicalBounds(
                (int)Math.Round(_winLeft * sx),
                (int)Math.Round(_winTop * sy),
                (int)Math.Round(_winWidth * sx),
                (int)Math.Round(_winHeight * sy));
        }
        SyncHitboxBounds();
    }

    public void SyncHitboxBounds()
    {
        if (_hitboxWindow == null) return;
        var cfg = _configService.Config;

        double anchorX = _hasBellyAnchor ? _bellyLocalX : (BubbleLaneWidth + (_winWidth - BubbleLaneWidth) * 0.50);
        double anchorY = _hasBellyAnchor ? _bellyLocalY : (_winHeight * 0.56);
        double refSize = _hasBellyAnchor
            ? Math.Min(_bellyCharW, _bellyCharH)
            : Math.Min(Math.Max(100, _winWidth - BubbleLaneWidth - 16), Math.Max(100, _winHeight - 16));

        double hbScale = Math.Clamp(cfg.HitboxScale <= 0 ? 0.35 : cfg.HitboxScale, 0.20, 0.85);
        double hbW = Math.Max(34, refSize * hbScale * 0.90);
        double hbH = Math.Max(34, refSize * hbScale * 1.05);

        double cx = _winLeft + anchorX + Math.Clamp(cfg.HitboxOffsetX, -80, 80);
        double cy = _winTop + anchorY + Math.Clamp(cfg.HitboxOffsetY, -80, 80);

        _hitboxWindow.UpdateBounds(cx, cy, hbW, hbH);
    }

    public void SetHitboxOutlineVisible(bool visible)
    {
        _showHitboxOutline = visible;
        EnsureHitboxWindow();
        _hitboxWindow?.SetPersistentOutline(visible);
        _managerWindow?.SyncHitboxOutlineCheck(visible);
    }

    public void UpdateHitboxFromSettings(bool flashPreview)
    {
        EnsureHitboxWindow();
        SyncHitboxBounds();
        if (flashPreview)
        {
            _hitboxWindow?.FlashOutlineTemporarily();
        }
    }

    internal void ApplyDragDeltaFromHitbox(double dx, double dy, bool force)
    {
        if (_configService.Config.LockPosition && !force) return;
        _winLeft += dx;
        _winTop += dy;
        SyncRenderAndHitboxBounds();
    }

    internal void EndDragFromHitbox()
    {
        SavePosition();
    }

    internal void BeginHoldShootFromHitbox()
    {
        if (!_viewerReady || ActiveWebView == null) return;
        _ = ActiveWebView.ExecuteScriptAsync("window.marianApi && window.marianApi.startShooting();");
    }

    internal void EndHoldShootFromHitbox()
    {
        if (!_viewerReady || ActiveWebView == null) return;
        _ = ActiveWebView.ExecuteScriptAsync("window.marianApi && window.marianApi.stopShooting();");
    }

    internal void TriggerQuickClickFromHitbox()
    {
        var costumeCat = VoiceService.GetChatCategoryForSkin(_configService.Config.Skin);
        var activeCat = _voiceService.HasAudioInCategory(costumeCat, _configService.Config) ? costumeCat : "chat";
        var syncedChat = _voiceService.PlayRandom(activeCat, _configService.Config);
        var msg = syncedChat ?? ChatMessages[Random.Shared.Next(ChatMessages.Length)];
        ShowSpeechBubble($"♥ {MarianSkins.GetCharacterName(_configService.Config.Skin)}", msg, "#E6A8C8", durationSeconds: 12);
        if (_viewerReady && ActiveWebView != null)
        {
            _ = ActiveWebView.ExecuteScriptAsync("window.marianApi && window.marianApi.triggerClick();");
        }
    }

    internal void OpenContextMenuFromHitbox(HitboxWindow source)
    {
        MarianContextMenu.PlacementTarget = source;
        MarianContextMenu.Placement = PlacementMode.MousePoint;
        MarianContextMenu.IsOpen = true;
    }

    internal void HandleWheelFromHitbox(int delta)
    {
        HandleScaleStep(delta > 0 ? 0.05 : -0.05);
    }

    private void UpdateWindowBoundsForScale(bool anchorBottomRight)
    {
        var cfg = _configService.Config;
        var baseH = BaseCharacterHeight * Math.Clamp(cfg.Scale, 0.35, 1.8);

        (double aspectW, double aspectH) = cfg.Skin?.ToLowerInvariant() switch
        {
            "last_affection_fb" => (0.96, 1.15),
            "queen_fb"          => (1.24, 1.15),
            "guilty_bunny_fb"   => (0.84, 1.18),
            _                   => (1.18, 1.04)
        };

        var charW = Math.Round(baseH * aspectW);
        var charH = Math.Round(baseH * aspectH);

        var newW = BubbleLaneWidth + charW + 16;
        var newH = Math.Max(140, charH + 16);

        if (anchorBottomRight && _winWidth > 0 && _winHeight > 0)
        {
            _winLeft -= (newW - _winWidth);
            _winTop -= (newH - _winHeight);
        }

        _winWidth = newW;
        _winHeight = newH;
        SyncRenderAndHitboxBounds();
    }

    private void PushConfigToViewer()
    {
        if (!_viewerReady || ActiveWebView == null) return;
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
        _ = ActiveWebView.ExecuteScriptAsync($"window.marianApi && window.marianApi.applyConfig({payload});");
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
        if (!_viewerReady || ActiveWebView == null) return;
        var langJson = JsonSerializer.Serialize(_configService.Config.VoiceLanguage);
        _ = ActiveWebView.ExecuteScriptAsync($"window.marianApi && window.marianApi.previewBubble({langJson});");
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
        _winLeft = area.Right - _winWidth - 4;
        _winTop = area.Bottom - _winHeight + 8;
        SyncRenderAndHitboxBounds();
        SavePosition();
    }

    private void EnsureOnScreen()
    {
        var vLeft = SystemParameters.VirtualScreenLeft;
        var vTop = SystemParameters.VirtualScreenTop;
        var vRight = vLeft + SystemParameters.VirtualScreenWidth;
        var vBottom = vTop + SystemParameters.VirtualScreenHeight;

        if (_winLeft < vLeft - 240 || _winLeft > vRight - 120 || _winTop < vTop - 100 || _winTop > vBottom - 100)
        {
            SnapToTaskbarCorner();
        }
    }

    private void SavePosition()
    {
        _configService.Config.WindowLeft = _winLeft;
        _configService.Config.WindowTop = _winTop;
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
        if (!_viewerReady || ActiveWebView == null) return;
        _ = ActiveWebView.ExecuteScriptAsync("window.marianApi && window.marianApi.hop();");
    }

    public void ShowSpeechBubble(string badge, string message, string accentHex, int durationSeconds = 13)
    {
        if (!_viewerReady || ActiveWebView == null) return;
        var b = JsonSerializer.Serialize(badge);
        var m = JsonSerializer.Serialize(message);
        var a = JsonSerializer.Serialize(accentHex);
        var l = JsonSerializer.Serialize(_configService.Config.VoiceLanguage);
        _ = ActiveWebView.ExecuteScriptAsync($"window.marianApi && window.marianApi.showBubble({b},{m},{a},{l},{durationSeconds});");
    }

    private void SetViewerPaused(bool paused)
    {
        if (!_viewerReady || ActiveWebView == null) return;
        _ = ActiveWebView.ExecuteScriptAsync($"window.marianApi && window.marianApi.setPaused({(paused ? "true" : "false")});");
    }

    private void ShowVisualLayers()
    {
        _renderForm?.Show();
        _renderForm?.ApplyDwmAndClickThrough();
        _hitboxWindow?.Show();
        SyncRenderAndHitboxBounds();
    }

    private void HideVisualLayers()
    {
        _hitboxWindow?.Hide();
        _renderForm?.Hide();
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
                    ShowVisualLayers();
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
            HideVisualLayers();
        }
        else if (!isFs && _hiddenByFullscreen)
        {
            _hiddenByFullscreen = false;
            ShowVisualLayers();
            SetViewerPaused(false);
        }
    }

    private void SetUserHidden(bool hidden)
    {
        _userHidden = hidden;
        if (hidden)
        {
            SetViewerPaused(true);
            HideVisualLayers();
        }
        else
        {
            _hiddenByFullscreen = false;
            ShowVisualLayers();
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
        MenuShowHitbox.IsChecked = _showHitboxOutline;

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

    private void MenuShowHitbox_Click(object sender, RoutedEventArgs e)
    {
        SetHitboxOutlineVisible(MenuShowHitbox.IsChecked);
    }

    private void MenuResetPos_Click(object sender, RoutedEventArgs e) => SnapToTaskbarCorner();
    private void MenuHide_Click(object sender, RoutedEventArgs e) => SetUserHidden(true);
    private void MenuExit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();
}
