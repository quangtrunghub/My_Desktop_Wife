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
    private const int WM_SETTINGCHANGE = 0x001A;
    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int SPI_SETWORKAREA = 0x002F;

    private readonly ConfigService _configService;
    private readonly VoiceService _voiceService;
    private readonly ReminderService _reminderService;
    private readonly TrayIconService _trayService;

    private readonly DispatcherTimer _fullscreenTimer;
    private readonly DispatcherTimer _aimTrackTimer;
    private readonly DispatcherTimer _displayChangedDebounceTimer;
    private readonly DispatcherTimer _workAreaDebounceTimer;
    private readonly DispatcherTimer _sessionResumeFollowUpTimer;
    private readonly DispatcherTimer _carouselIdleTimer;
    private HwndSource? _hostHwndSource;
    private bool _isSessionLocked;
    private BulletOverlayWindow? _bulletOverlay;
    private MarianRenderForm? _renderForm;
    private HitboxWindow? _hitboxWindow;
    private readonly Dictionary<string, WallpaperHostForm> _wallpaperHosts = new(StringComparer.OrdinalIgnoreCase);
    private WallpaperHostForm[] _wallpaperHostsSnapshot = Array.Empty<WallpaperHostForm>();
    private readonly SemaphoreSlim _wallpaperSyncLock = new(1, 1);
    private readonly AudioVisualizerService _sharedVisualizer = new();
    private readonly WallpaperNamingService _namingService = new();
    private TaskbarVisualizerWindow? _taskbarVisualizerWindow;
    private DesktopIconService? _desktopIconService;
    private DesktopIconDockWindow? _iconDockWindow;
    private WallpaperCarouselForm? _carouselForm;
    private FloatingClockWindow? _floatingClockWindow;
    private DesktopClickHook? _desktopClickHook;
    private GlobalHotkeyService? _hotkeyService;
    private Task<CoreWebView2Environment>? _sharedWebViewEnvTask;

    private ManagerWindow? _managerWindow;
    private bool _userHidden;
    private bool _hiddenByFullscreen;
    private bool _exiting;
    private bool _viewerReady;
    private bool _petInitializing;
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
    public bool HasGeminiApiKey => _namingService.HasApiKey(_configService.Config.Wallpaper);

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

        _aimTrackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _aimTrackTimer.Tick += AimTrackTimer_Tick;

        _displayChangedDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _displayChangedDebounceTimer.Tick += (_, _) =>
        {
            _displayChangedDebounceTimer.Stop();
            _ = OnDisplaySettingsSettledAsync();
        };

        _workAreaDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _workAreaDebounceTimer.Tick += (_, _) =>
        {
            _workAreaDebounceTimer.Stop();
            OnWorkAreaChanged();
        };

        _sessionResumeFollowUpTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        _sessionResumeFollowUpTimer.Tick += (_, _) =>
        {
            _sessionResumeFollowUpTimer.Stop();
            HandleSessionResumedFollowUp();
        };

        _carouselIdleTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        _carouselIdleTimer.Tick += (_, _) =>
        {
            _carouselIdleTimer.Stop();
            if (_isSessionLocked) return;
            if (_carouselForm != null && !_carouselForm.IsOpen && !_carouselForm.IsOpening && !_carouselForm.IsFileDialogOpen)
            {
                try { _carouselForm.Close(); _carouselForm.Dispose(); } catch { }
                _carouselForm = null;
                ScheduleWorkingSetTrim(1500);
            }
        };

        _sharedVisualizer.SpectrumUpdated += OnSharedSpectrumUpdated;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;
        Microsoft.Win32.SystemEvents.SessionSwitch += SystemEvents_SessionSwitch;
        Microsoft.Win32.SystemEvents.PowerModeChanged += SystemEvents_PowerModeChanged;

        Closed += (_, _) => DisposeWindows();

        BuildSkinMenuItems();
        HookEvents();
        TryLoadWindowIcon();
    }

    public void PrepareForExit()
    {
        if (_exiting) return;
        _exiting = true;
        DisposeWindows();
        DesktopIconService.RestoreNativeDesktopIcons(force: true);
    }

    public void DisposeWindows()
    {
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
        Microsoft.Win32.SystemEvents.SessionSwitch -= SystemEvents_SessionSwitch;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= SystemEvents_PowerModeChanged;
        _displayChangedDebounceTimer.Stop();
        _workAreaDebounceTimer.Stop();
        _sessionResumeFollowUpTimer.Stop();
        _carouselIdleTimer.Stop();
        _fullscreenTimer.Stop();
        _aimTrackTimer.Stop();
        if (_hostHwndSource != null)
        {
            try { _hostHwndSource.RemoveHook(HostWndProc); } catch { }
            _hostHwndSource = null;
        }
        try { _sharedVisualizer.Dispose(); } catch { }
        try { _bulletOverlay?.Close(); } catch { }
        _bulletOverlay = null;
        try { _hitboxWindow?.Close(); } catch { }
        _hitboxWindow = null;
        try { _renderForm?.Close(); _renderForm?.Dispose(); } catch { }
        _renderForm = null;
        try { _desktopClickHook?.Dispose(); } catch { }
        _desktopClickHook = null;
        try { _hotkeyService?.Dispose(); } catch { }
        _hotkeyService = null;
        try { _floatingClockWindow?.Close(); } catch { }
        _floatingClockWindow = null;
        try
        {
            if (_taskbarVisualizerWindow != null)
            {
                _taskbarVisualizerWindow.AllowClose = true;
                _taskbarVisualizerWindow.Close();
            }
        }
        catch { }
        _taskbarVisualizerWindow = null;
        try { _carouselForm?.Close(); _carouselForm?.Dispose(); } catch { }
        _carouselForm = null;
        foreach (var host in _wallpaperHosts.Values.ToList())
        {
            try { host.DetachAndClose(); } catch { }
        }
        _wallpaperHosts.Clear();
        try
        {
            if (_iconDockWindow != null)
            {
                _iconDockWindow.AllowClose = true;
                _iconDockWindow.Close();
            }
        }
        catch { }
        _iconDockWindow = null;
        try { _desktopIconService?.Dispose(); } catch { }
        _desktopIconService = null;
        DesktopIconService.RestoreNativeDesktopIcons(force: true);
    }

    private void SystemEvents_DisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _displayChangedDebounceTimer.Stop();
            _displayChangedDebounceTimer.Start();
        });
    }

    private void SystemEvents_SessionSwitch(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock)
        {
            _isSessionLocked = true;
            Dispatcher.BeginInvoke(() => _carouselIdleTimer.Stop());
        }
        else if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock)
        {
            _isSessionLocked = false;
            Dispatcher.BeginInvoke(HandleSessionResumed);
        }
    }

    private void SystemEvents_PowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
        {
            _isSessionLocked = false;
            Dispatcher.BeginInvoke(HandleSessionResumed);
        }
    }

    private IntPtr HostWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_SETTINGCHANGE)
        {
            bool relevant = wParam.ToInt32() == SPI_SETWORKAREA || lParam == IntPtr.Zero;
            if (!relevant)
            {
                try
                {
                    var area = Marshal.PtrToStringAuto(lParam);
                    if (string.Equals(area, "TraySettings", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(area, "ShellState", StringComparison.OrdinalIgnoreCase))
                    {
                        relevant = true;
                    }
                }
                catch { }
            }
            if (relevant)
            {
                ScheduleWorkAreaSync();
            }
        }
        else if (msg == WM_DISPLAYCHANGE)
        {
            _displayChangedDebounceTimer.Stop();
            _displayChangedDebounceTimer.Start();
        }
        return IntPtr.Zero;
    }

    private void ScheduleWorkAreaSync()
    {
        if (_exiting) return;
        _workAreaDebounceTimer.Stop();
        _workAreaDebounceTimer.Start();
    }

    private void OnWorkAreaChanged()
    {
        if (_exiting) return;
        if (_iconDockWindow != null && _iconDockWindow.IsLoaded)
        {
            _iconDockWindow.PositionOnMonitor(ResolvePrimaryScreen(), force: true);
        }
        foreach (var host in _wallpaperHosts.Values)
        {
            if (!host.IsDisposed)
                host.PushFullConfig(animateTransition: false);
        }
        SyncFloatingClock();
        _taskbarVisualizerWindow?.RefreshTaskbarPlacement();
        if (_renderForm != null)
        {
            EnsureOnScreen();
            SyncRenderAndHitboxBounds();
        }
    }

    private void HandleSessionResumed()
    {
        if (_exiting) return;
        _desktopClickHook?.Reinstall();
        foreach (var host in _wallpaperHosts.Values)
        {
            if (!host.IsDisposed)
                host.OnSessionUnlocked();
        }
        _carouselForm?.ResetTransientStateAfterUnlock();
        if (_carouselForm != null && !_carouselForm.IsOpen && !_carouselForm.IsOpening)
        {
            _carouselIdleTimer.Stop();
            _carouselIdleTimer.Start();
        }
        OnWorkAreaChanged();

        _sessionResumeFollowUpTimer.Stop();
        _sessionResumeFollowUpTimer.Start();
    }

    private void HandleSessionResumedFollowUp()
    {
        if (_exiting || _isSessionLocked) return;
        _desktopClickHook?.Reinstall();
        foreach (var host in _wallpaperHosts.Values)
        {
            if (!host.IsDisposed)
                host.OnSessionUnlocked();
        }
        OnWorkAreaChanged();

        if (_configService.Config.WallpaperModeEnabled
            && _configService.Config.Wallpaper.ClickDesktopOpensCarousel
            && _carouselForm == null)
        {
            _ = PreWarmCarouselAfterUnlockAsync();
        }
    }

    private async Task PreWarmCarouselAfterUnlockAsync()
    {
        if (_exiting || _isSessionLocked || _carouselForm != null) return;
        try
        {
            var car = EnsureCarouselForm();
            var env = await GetSharedWebViewEnvironmentAsync();
            await car.PreWarmAsync(env);
            if (!car.IsOpen && !car.IsOpening)
            {
                _carouselIdleTimer.Stop();
                _carouselIdleTimer.Start();
            }
        }
        catch { }
    }

    private int GetPrimaryClockBottomOffsetPx()
    {
        if (_floatingClockWindow == null || !_floatingClockWindow.IsVisible) return 0;
        var wp = _configService.Config.Wallpaper;
        if (!wp.ShowClock || !wp.ClockAlwaysOnTop || wp.ClockOverlayLeft.HasValue || wp.ClockOverlayTop.HasValue)
            return 0;
        var clkRect = _floatingClockWindow.GetPhysicalBounds();
        if (clkRect.IsEmpty) return 0;
        var primary = ResolvePrimaryScreen();
        var info = TaskbarLayoutHelper.GetLiveMonitorInfo(primary);
        if (!clkRect.IntersectsWith(info.MonitorBounds)) return 0;
        return Math.Max(0, clkRect.Bottom - info.MonitorBounds.Top);
    }

    private void RefreshPrimaryWallpaperHostLayout()
    {
        foreach (var host in _wallpaperHosts.Values)
        {
            if (!host.IsDisposed && host.IsPrimaryMonitor)
            {
                host.PushFullConfig(animateTransition: false);
            }
        }
    }

    private async Task OnDisplaySettingsSettledAsync()
    {
        bool swapped = _configService.SyncPrimaryMonitorSwap(_configService.Config.Wallpaper);
        _configService.SanitizeWallpaperConfig(_configService.Config.Wallpaper);
        if (swapped)
        {
            _configService.Save();
        }
        if (_carouselForm != null)
        {
            try { _carouselForm.Close(); _carouselForm.Dispose(); } catch { }
            _carouselForm = null;
        }
        if (_renderForm != null)
        {
            EnsureOnScreen();
            SyncRenderAndHitboxBounds();
        }
        SyncFloatingClock();
        await SyncWallpaperHostsAsync();
        SyncFloatingClock();
        SyncTaskbarVisualizer();
        _managerWindow?.SyncControlsFromConfig();
        _trayService.UpdateState(_configService.Config, !_userHidden);
    }

    private void RebuildWallpaperHostsSnapshot()
    {
        _wallpaperHostsSnapshot = _wallpaperHosts.Count == 0
            ? Array.Empty<WallpaperHostForm>()
            : _wallpaperHosts.Values.ToArray();
    }

    private void OnSharedSpectrumUpdated(float[] bands)
    {
        _taskbarVisualizerWindow?.PushSpectrum(bands);
    }

    private void SyncFullscreenTimerState()
    {
        bool needTimer = _configService.Config.PetModeEnabled && _configService.Config.AutoHideFullscreen && !_userHidden;
        if (needTimer && !_fullscreenTimer.IsEnabled) _fullscreenTimer.Start();
        else if (!needTimer && _fullscreenTimer.IsEnabled) _fullscreenTimer.Stop();
    }

    private static void ScheduleWorkingSetTrim(int delayMs = 6000)
    {
        _ = Task.Delay(delayMs).ContinueWith(_ =>
        {
            try
            {
                GC.Collect(2, GCCollectionMode.Optimized, false);
                SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
            }
            catch { }
        });
    }

    private void SyncSharedVisualizerState()
    {
        bool anyNeed = _taskbarVisualizerWindow is { IsActivelyListening: true };
        if (anyNeed) _sharedVisualizer.Start();
        else _sharedVisualizer.Stop();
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
                NotifyWallpaperWidgetsChanged();
                if (_hiddenByFullscreen) return;
                var speakerSkin = ResolveActiveSpeakerSkinId();
                var res = _voiceService.PlayForSkinDetailed(speakerSkin, VoiceIntent.Water, _configService.Config);
                if (_configService.Config.PetModeEnabled && !_userHidden)
                {
                    ShowSpeechBubble($"💧 {title}", res.Caption ?? msg, "#8AB4F8", durationSeconds: 13);
                    if (!string.IsNullOrWhiteSpace(res.ExpressionAnim)) TriggerPetExpression(res.ExpressionAnim);
                    else PlayHopAnimation();
                }
            });
        };

        _reminderService.ScheduleReminderTriggered += schedule =>
        {
            Dispatcher.Invoke(() =>
            {
                NotifyWallpaperWidgetsChanged();
                if (_hiddenByFullscreen) return;
                var speakerSkin = ResolveActiveSpeakerSkinId();
                var res = _voiceService.PlayForSkinDetailed(speakerSkin, VoiceIntent.Schedule, _configService.Config);
                if (_configService.Config.PetModeEnabled)
                {
                    if (_userHidden) SetUserHidden(false);
                    var msg = $"Đến giờ rồi ({schedule.Time}):\n{schedule.Title}";
                    ShowSpeechBubble($"📅 {MarianSkins.GetCharacterName(speakerSkin)} nhắc lịch", msg, "#F0C987", durationSeconds: 19);
                    if (!string.IsNullOrWhiteSpace(res.ExpressionAnim)) TriggerPetExpression(res.ExpressionAnim);
                    else PlayHopAnimation();
                }
                _managerWindow?.RefreshScheduleList();
            });
        };

        _trayService.OpenManagerRequested += () => Dispatcher.Invoke(OpenManager);
        _trayService.TogglePetModeRequested += () => Dispatcher.Invoke(() => SetPetModeEnabled(!(_configService.Config.PetModeEnabled && !_userHidden)));
        _trayService.ToggleWallpaperModeRequested += () => Dispatcher.Invoke(() => _ = SetWallpaperModeEnabledAsync(!_configService.Config.WallpaperModeEnabled));
        _trayService.ToggleClockAlwaysOnTopRequested += () => Dispatcher.Invoke(() => ToggleClockAlwaysOnTop());
        _trayService.ToggleScheduleEnabledRequested += () => Dispatcher.Invoke(ToggleScheduleReminderEnabled);
        _trayService.ToggleWaterEnabledRequested += () => Dispatcher.Invoke(ToggleWaterReminderEnabled);
        _trayService.VisualizerStyleSelected += style => Dispatcher.Invoke(() => SetVisualizerStyle(style));
        _trayService.OpenCarouselRequested += mon => Dispatcher.Invoke(() => _ = OpenWallpaperCarouselAsync(mon));
        _trayService.TestWaterRequested += () => Dispatcher.Invoke(() => _reminderService.TriggerWaterNow());
        _trayService.VoiceLanguageSelected += lang => Dispatcher.Invoke(() => SetVoiceLanguage(lang, announce: true));
        _trayService.VolumeStepRequested += delta => Dispatcher.Invoke(() => AdjustVolume(delta));
        _trayService.ToggleMuteRequested += () => Dispatcher.Invoke(ToggleMute);
        _trayService.ExitRequested += () => Dispatcher.Invoke(() =>
        {
            PrepareForExit();
            Application.Current.Shutdown();
        });
    }

    public async void StartApp()
    {
        // Kick off shared WebView2 environment creation immediately so msedgewebview2.exe
        // warms up concurrently with WPF window / tray / clock initialization!
        if (_configService.Config.PetModeEnabled || _configService.Config.WallpaperModeEnabled)
        {
            _ = GetSharedWebViewEnvironmentAsync();
        }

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
        ApplyGlobalAccentTheme(
            _configService.Config.Wallpaper.ThemeAccentHex,
            _configService.Config.Wallpaper.ThemeAccent2Hex,
            saveConfig: false);
        SyncFloatingClock();
        SyncTaskbarVisualizer();

        if (_configService.Config.PetModeEnabled)
        {
            await InitializePetModeAsync();
        }

        if (_configService.Config.WallpaperModeEnabled)
        {
            await SetWallpaperModeEnabledAsync(true, saveConfig: false, skipSanitize: true);
        }

        // Register global hotkeys, system message hook & ensure Start Menu quick-launch shortcut (Ctrl+Alt+M)
        var hostHwnd = new WindowInteropHelper(this).EnsureHandle();
        _hostHwndSource = HwndSource.FromHwnd(hostHwnd);
        _hostHwndSource?.AddHook(HostWndProc);
        _hotkeyService = new GlobalHotkeyService(hostHwnd);
        _hotkeyService.OpenOrToggleSettingsRequested += () => Dispatcher.BeginInvoke(ToggleManagerFromHotkey);
        _hotkeyService.ToggleCarouselRequested += () => Dispatcher.BeginInvoke(ToggleCarouselFromHotkey);
        _hotkeyService.TogglePetRequested += () => Dispatcher.BeginInvoke(() => SetPetModeEnabled(!(_configService.Config.PetModeEnabled && !_userHidden)));
        _ = Task.Run(() => ShortcutService.EnsureQuickLaunchHotkey(ShortcutService.DefaultQuickLaunchHotkey));

        SyncFullscreenTimerState();
        ScheduleWorkingSetTrim(6500);
    }

    private Task<CoreWebView2Environment> GetSharedWebViewEnvironmentAsync()
    {
        if (_sharedWebViewEnvTask != null && !_sharedWebViewEnvTask.IsFaulted && !_sharedWebViewEnvTask.IsCanceled)
            return _sharedWebViewEnvTask;

        var cacheDir = Path.Combine(AppContext.BaseDirectory, "Data", "WebView2Cache");
        Directory.CreateDirectory(cacheDir);
        var envOptions = new CoreWebView2EnvironmentOptions(
            "--disable-background-networking --disable-sync --disable-extensions --disable-component-update --disable-default-apps --disable-gpu-shader-disk-cache --disable-accelerated-2d-canvas --force-gpu-mem-available-mb=256 --js-flags=--max-old-space-size=64 --disable-features=Translate,MediaRouter,OptimizationHints,CalculateNativeWinOcclusion,BackForwardCache,PaintHolding --renderer-process-limit=1");
        _sharedWebViewEnvTask = CoreWebView2Environment.CreateAsync(null, cacheDir, envOptions);
        return _sharedWebViewEnvTask;
    }

    private async Task InitializePetModeAsync()
    {
        if (_renderForm != null || _petInitializing) return;
        _petInitializing = true;
        try
        {
            _renderForm = new MarianRenderForm();
            _renderForm.Show();
            EnsureHitboxWindow();
            SyncRenderAndHitboxBounds();

            var env = await GetSharedWebViewEnvironmentAsync();
            await _renderForm.WebView.EnsureCoreWebView2Async(env);

            _renderForm.WebView.DefaultBackgroundColor = System.Drawing.Color.Transparent;

            var core = _renderForm.WebView.CoreWebView2;
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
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
            core.Navigate($"https://app.local/Spine/viewer.html?v={ConfigService.GetAssetVersionStamp(Path.Combine("Spine", "viewer.html"))}");
            _renderForm.ApplyDwmAndClickThrough();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Không khởi tạo được WebView2 Spine Viewer:\n{ex.Message}",
                "MyDesktopWife", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _petInitializing = false;
        }
    }

    public async void SetPetModeEnabled(bool enabled)
    {
        _configService.Config.PetModeEnabled = enabled;
        _userHidden = !enabled;
        _configService.Save();

        if (enabled)
        {
            _hiddenByFullscreen = false;
            if (_renderForm == null)
            {
                await InitializePetModeAsync();
            }
            else
            {
                ShowVisualLayers();
                SetViewerPaused(false);
            }
        }
        else
        {
            SetViewerPaused(true);
            HideVisualLayers();
            ScheduleWorkingSetTrim(1200);
        }

        SyncFullscreenTimerState();
        _trayService.UpdateState(_configService.Config, !_userHidden);
        _managerWindow?.SyncControlsFromConfig();
    }

    public async Task SetWallpaperModeEnabledAsync(bool enabled, bool saveConfig = true, bool skipSanitize = false)
    {
        if (saveConfig)
        {
            _configService.Config.WallpaperModeEnabled = enabled;
            _configService.Save();
        }

        await SyncWallpaperHostsAsync(skipSanitize);
        _trayService.UpdateState(_configService.Config, !_userHidden);
        _managerWindow?.SyncControlsFromConfig();
    }

    private bool IsDesktopClickSuppressed()
        => _carouselForm != null && (_carouselForm.IsOpen || _carouselForm.IsOpening || (DateTime.UtcNow - _carouselForm.LastClosedUtc).TotalMilliseconds < 70);

    private void SyncDesktopClickHook()
    {
        bool wantHook = _configService.Config.WallpaperModeEnabled && _wallpaperHosts.Count > 0;
        if (wantHook && _desktopClickHook == null)
        {
            _desktopClickHook = new DesktopClickHook(
                onMouseDownCheckOutsideCarousel: (x, y) =>
                {
                    if (_carouselForm is { IsFileDialogOpen: false }
                        && (_carouselForm.IsOpen || _carouselForm.IsOpening)
                        && !_carouselForm.VisibleCardBounds.Contains(x, y))
                    {
                        Dispatcher.BeginInvoke(() => _carouselForm?.CloseCarousel());
                        return true;
                    }
                    return false;
                },
                isSuppressed: IsDesktopClickSuppressed,
                onDesktopSingleClick: (x, y) => Dispatcher.BeginInvoke(() => HandleGlobalDesktopSingleClick(x, y)),
                isWallpaperHostParent: root =>
                {
                    var hosts = _wallpaperHostsSnapshot;
                    for (int i = 0; i < hosts.Length; i++)
                    {
                        if (!hosts[i].IsDisposed && hosts[i].DesktopParentHwnd == root)
                            return true;
                    }
                    return false;
                });
        }
        else if (!wantHook && _desktopClickHook != null)
        {
            _desktopClickHook.Dispose();
            _desktopClickHook = null;
        }
    }

    private void HandleGlobalDesktopSingleClick(int x, int y)
    {
        if (IsDesktopClickSuppressed()) return;
        var wp = _configService.Config.Wallpaper;
        foreach (var host in _wallpaperHosts.Values)
        {
            if (host.IsDisposed || !host.TargetMonitorBounds.Contains(x, y)) continue;
            var b = host.TargetMonitorBounds;
            double nx = (x - b.Left) / (double)Math.Max(1, b.Width);
            double ny = (y - b.Top) / (double)Math.Max(1, b.Height);

            // Fast-path: outside right-side schedule area -> open floating Carousel immediately (zero IPC round-trip!)
            bool anySchedVisible = wp.ShowSchedule
                && (_configService.Config.ScheduleReminderEnabled || _configService.Config.WaterReminderEnabled);
            if (anySchedVisible && nx >= 0.70 && ny >= 0.03 && ny <= 0.88)
            {
                host.HandleDesktopClickAtScreenPoint(x, y);
            }
            else if (wp.ClickDesktopOpensCarousel)
            {
                _ = OpenWallpaperCarouselAsync(host.MonitorDeviceName);
            }
            break;
        }
    }

    private WallpaperCarouselForm EnsureCarouselForm()
    {
        if (_carouselForm == null || _carouselForm.IsDisposed)
        {
            _carouselForm = new WallpaperCarouselForm(_configService);
            _carouselForm.WallpaperApplied += (monDev, _) => Dispatcher.Invoke(() =>
            {
                if (_wallpaperHosts.TryGetValue(monDev, out var h) && !h.IsDisposed)
                    h.PushFullConfig(animateTransition: true);
                _managerWindow?.SyncControlsFromConfig();
            });
            _carouselForm.GalleryChanged += () => Dispatcher.Invoke(() =>
            {
                foreach (var h in _wallpaperHosts.Values)
                {
                    if (!h.IsDisposed) h.PushFullConfig(animateTransition: false);
                }
                _managerWindow?.SyncControlsFromConfig();
            });
            _carouselForm.GalleryItemsAdded += items => Dispatcher.Invoke(() => HandleNewlyAddedWallpapers(items));
            _carouselForm.GalleryItemRenamed += (_, _) => Dispatcher.Invoke(() => _managerWindow?.SyncControlsFromConfig());
            _carouselForm.OpenSettingsRequested += () => Dispatcher.Invoke(OpenManager);
            _carouselForm.CarouselParked += () => Dispatcher.BeginInvoke(() =>
            {
                _carouselIdleTimer.Stop();
                _carouselIdleTimer.Start();
            });
        }
        return _carouselForm;
    }

    public async Task SyncWallpaperHostsAsync(bool skipSanitize = false)
    {
        await _wallpaperSyncLock.WaitAsync();
        try
        {
            if (!_configService.Config.WallpaperModeEnabled)
            {
                bool hadAny = _wallpaperHosts.Count > 0;
                foreach (var host in _wallpaperHosts.Values.ToList())
                {
                    try { host.DetachAndClose(); } catch { }
                }
                _wallpaperHosts.Clear();
                RebuildWallpaperHostsSnapshot();
                SyncDesktopClickHook();
                SyncTaskbarVisualizer();
                SyncDesktopIconDock();
                if (hadAny) ScheduleWorkingSetTrim(1500);
                return;
            }

            if (!skipSanitize)
            {
                _configService.SanitizeWallpaperConfig(_configService.Config.Wallpaper);
            }
            var screens = System.Windows.Forms.Screen.AllScreens;
            var desired = new Dictionary<string, System.Windows.Forms.Screen>(StringComparer.OrdinalIgnoreCase);
            foreach (var scr in screens)
            {
                desired[scr.DeviceName] = scr;
            }

            foreach (var key in _wallpaperHosts.Keys.ToList())
            {
                if (!desired.ContainsKey(key) || _wallpaperHosts[key].IsDisposed)
                {
                    try { _wallpaperHosts[key].DetachAndClose(); } catch { }
                    _wallpaperHosts.Remove(key);
                }
            }

            // Create & register all missing hosts first so Icon Dock + hidden desktop icons appear
            // immediately (< 0.3s) without waiting for WebView2 processes to finish initializing.
            var newHosts = new List<WallpaperHostForm>();
            foreach (var kv in desired)
            {
                var devName = kv.Key;
                if (_wallpaperHosts.TryGetValue(devName, out var existing) && !existing.IsDisposed)
                {
                    existing.RefreshMonitorAndConfig(animateTransition: false);
                    continue;
                }

                var host = new WallpaperHostForm(_configService, _reminderService, devName, getPrimaryClockBottomPx: GetPrimaryClockBottomOffsetPx);
                host.DesktopSingleClicked += srcHost => Dispatcher.Invoke(() => _ = OpenWallpaperCarouselAsync(srcHost.MonitorDeviceName));
                host.ThemePaletteChanged += (accent1, accent2) => Dispatcher.Invoke(() =>
                {
                    if (host.IsPrimaryMonitor || _wallpaperHosts.Count == 1)
                    {
                        ApplyGlobalAccentTheme(accent1, accent2, saveConfig: true);
                    }
                });
                host.ScheduleDoneToggled += id => Dispatcher.Invoke(() => ToggleScheduleDone(id));

                _wallpaperHosts[devName] = host;
                newHosts.Add(host);
            }

            RebuildWallpaperHostsSnapshot();
            SyncDesktopClickHook();
            SyncDesktopIconDock();

            if (newHosts.Count > 0)
            {
                var sharedEnv = await GetSharedWebViewEnvironmentAsync();
                var initTasks = newHosts.Select(h => h.InitializeAsync(sharedEnv)).ToArray();
                await Task.WhenAll(initTasks);
            }

            SyncTaskbarVisualizer();

            // Pre-generate thumbnails on background thread after startup settles; Carousel WebView2
            // is lazy-loaded on first click and auto-disposed after 2 minutes idle.
            _configService.EnsureAllThumbnailsBackground(delayMs: 2500);
            ScheduleWorkingSetTrim(8000);
        }
        finally
        {
            _wallpaperSyncLock.Release();
        }
    }

    private static System.Windows.Forms.Screen ResolvePrimaryScreen()
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        return System.Windows.Forms.Screen.PrimaryScreen ?? screens[0];
    }

    public void SyncDesktopIconDock()
    {
        bool wantDock = _configService.Config.WallpaperModeEnabled
            && _configService.Config.Wallpaper.DockDesktopIcons
            && _wallpaperHosts.Count > 0;

        if (!wantDock)
        {
            if (_iconDockWindow != null)
            {
                try
                {
                    _iconDockWindow.AllowClose = true;
                    _iconDockWindow.Close();
                }
                catch { }
                _iconDockWindow = null;
            }
            if (_desktopIconService != null)
            {
                try { _desktopIconService.Dispose(); } catch { }
                _desktopIconService = null;
            }
            DesktopIconService.SetNativeDesktopIconsVisible(true);
            return;
        }

        DesktopIconService.SetNativeDesktopIconsVisible(false);

        _desktopIconService ??= new DesktopIconService();
        if (_iconDockWindow == null || !_iconDockWindow.IsLoaded)
        {
            _iconDockWindow = new DesktopIconDockWindow(
                _desktopIconService,
                OpenManager,
                () => _ = OpenWallpaperCarouselAsync(),
                () => ToggleClockAlwaysOnTop(),
                style => SetVisualizerStyle(style),
                ToggleScheduleReminderEnabled,
                ToggleWaterReminderEnabled,
                () => _configService.Config.Wallpaper.DesktopIconOrder,
                order =>
                {
                    _configService.Config.Wallpaper.DesktopIconOrder = order;
                    _configService.Save();
                });
            _iconDockWindow.EffectiveWorkAreaChanged += () => Dispatcher.BeginInvoke(ScheduleWorkAreaSync);
            if (TryParseColor(_configService.Config.Wallpaper.ThemeAccentHex, out var accCol))
            {
                _iconDockWindow.ApplyAccentColor(accCol);
            }
        }

        var primaryScreen = ResolvePrimaryScreen();
        _iconDockWindow.PositionOnMonitor(primaryScreen);
        if (!_iconDockWindow.IsVisible)
        {
            _iconDockWindow.Show();
        }
        _iconDockWindow.PositionOnMonitor(primaryScreen);
        _iconDockWindow.SendToDesktopLayer();
    }

    public async Task OpenWallpaperCarouselAsync(string? monitorDeviceName = null, string? focusItemId = null)
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        var targetScreen = !string.IsNullOrWhiteSpace(monitorDeviceName)
            ? screens.FirstOrDefault(s => string.Equals(s.DeviceName, monitorDeviceName, StringComparison.OrdinalIgnoreCase))
            : null;
        targetScreen ??= ResolvePrimaryScreen();

        bool turnedOnNow = false;
        if (!_configService.Config.WallpaperModeEnabled)
        {
            _configService.Config.WallpaperModeEnabled = true;
            _configService.Save();
            await SyncWallpaperHostsAsync();
            turnedOnNow = true;
        }

        _carouselIdleTimer.Stop();
        var car = EnsureCarouselForm();
        var env = await GetSharedWebViewEnvironmentAsync();
        await car.ShowForMonitorAsync(env, targetScreen.DeviceName, focusItemId);

        if (turnedOnNow)
        {
            _trayService.UpdateState(_configService.Config, !_userHidden);
            _managerWindow?.SyncControlsFromConfig();
        }
    }

    public void ApplyGlobalAccentTheme(string? accentHex, string? accent2Hex, bool saveConfig = true)
    {
        if (!TryParseColor(accentHex, out var c1)) return;
        if (!TryParseColor(accent2Hex, out var c2)) c2 = c1;

        var res = Application.Current?.Resources;
        if (res != null)
        {
            res["ThemeAccentBrush"] = FreezeWpfBrush(c1);
            res["ThemeAccent2Brush"] = FreezeWpfBrush(c2);
            res["ThemeAccentSoftBrush"] = FreezeWpfBrush(Color.FromArgb(46, c1.R, c1.G, c1.B));
            res["ThemeAccentBorderBrush"] = FreezeWpfBrush(Color.FromArgb(132, c1.R, c1.G, c1.B));
        }

        _iconDockWindow?.ApplyAccentColor(c1);
        _trayService.ApplyAccentColor(System.Drawing.Color.FromArgb(c1.R, c1.G, c1.B));
        var h1 = $"#{c1.R:X2}{c1.G:X2}{c1.B:X2}";
        var h2 = $"#{c2.R:X2}{c2.G:X2}{c2.B:X2}";
        _carouselForm?.ApplyAccentTheme(h1, h2);
        var wpRef = _configService.Config.Wallpaper;
        _floatingClockWindow?.ApplyAppearance(wpRef.ClockStyle, wpRef.ClockOpacity, wpRef.ClockScale, c1, c2);
        _taskbarVisualizerWindow?.ApplyAppearance(wpRef.VisualizerStyle, wpRef.TargetFps, c1, c2);

        if (saveConfig)
        {
            var wp = _configService.Config.Wallpaper;
            if (!string.Equals(wp.ThemeAccentHex, h1, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(wp.ThemeAccent2Hex, h2, StringComparison.OrdinalIgnoreCase))
            {
                wp.ThemeAccentHex = h1;
                wp.ThemeAccent2Hex = h2;
                _configService.Save();
            }
        }
    }

    private static bool TryParseColor(string? hex, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        try
        {
            if (ColorConverter.ConvertFromString(hex.Trim()) is Color c)
            {
                color = c;
                return true;
            }
        }
        catch { }
        return false;
    }

    private static SolidColorBrush FreezeWpfBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public void SyncFloatingClock()
    {
        var wp = _configService.Config.Wallpaper;
        bool wantFloat = wp.ShowClock && wp.ClockAlwaysOnTop;
        if (!wantFloat)
        {
            if (_floatingClockWindow != null)
            {
                try { _floatingClockWindow.Hide(); } catch { }
            }
            return;
        }

        if (_floatingClockWindow == null || !_floatingClockWindow.IsLoaded)
        {
            _floatingClockWindow = new FloatingClockWindow();
            _floatingClockWindow.PhysicalBoundsChanged += () => Dispatcher.BeginInvoke(RefreshPrimaryWallpaperHostLayout);
            _floatingClockWindow.Closed += (_, _) => _floatingClockWindow = null;
        }

        var c1 = TryParseColor(wp.ThemeAccentHex, out var p1) ? p1 : Color.FromRgb(230, 168, 200);
        var c2 = TryParseColor(wp.ThemeAccent2Hex, out var p2) ? p2 : Color.FromRgb(138, 180, 248);
        _floatingClockWindow.ApplyAppearance(wp.ClockStyle, wp.ClockOpacity, wp.ClockScale, c1, c2);
        _floatingClockWindow.PositionOnPrimaryMonitor(wp.ClockOverlayLeft, wp.ClockOverlayTop);
        if (!_floatingClockWindow.IsVisible)
        {
            _floatingClockWindow.Show();
        }
        _floatingClockWindow.PositionOnPrimaryMonitor(wp.ClockOverlayLeft, wp.ClockOverlayTop);
        _floatingClockWindow.EnsureTopMost();
    }

    public void ToggleClockAlwaysOnTop(bool? forced = null)
    {
        var wp = _configService.Config.Wallpaper;
        wp.ClockAlwaysOnTop = forced ?? !wp.ClockAlwaysOnTop;
        if (wp.ClockAlwaysOnTop) wp.ShowClock = true;
        _configService.Save();
        ApplyWallpaperSettings(animateTransition: false);
        _trayService.UpdateState(_configService.Config, !_userHidden);
        _managerWindow?.SyncControlsFromConfig();
    }

    public void SyncTaskbarVisualizer()
    {
        var wp = _configService.Config.Wallpaper;
        bool wantViz = _configService.Config.WallpaperModeEnabled && wp.ShowVisualizer;
        if (!wantViz)
        {
            _taskbarVisualizerWindow?.SetEnabled(false);
            SyncSharedVisualizerState();
            return;
        }

        if (_taskbarVisualizerWindow == null || !_taskbarVisualizerWindow.IsLoaded)
        {
            _taskbarVisualizerWindow = new TaskbarVisualizerWindow();
            _taskbarVisualizerWindow.ListeningDemandChanged += () => Dispatcher.BeginInvoke(SyncSharedVisualizerState);
            _taskbarVisualizerWindow.Closed += (_, _) => _taskbarVisualizerWindow = null;
        }

        var c1 = TryParseColor(wp.ThemeAccentHex, out var p1) ? p1 : Color.FromRgb(230, 168, 200);
        var c2 = TryParseColor(wp.ThemeAccent2Hex, out var p2) ? p2 : Color.FromRgb(138, 180, 248);
        _taskbarVisualizerWindow.ApplyAppearance(wp.VisualizerStyle, wp.TargetFps, c1, c2);
        _taskbarVisualizerWindow.SetEnabled(true);
        SyncSharedVisualizerState();
    }

    public void SetVisualizerStyle(string style)
    {
        var normalized = WallpaperConfig.NormalizeVisualizerStyle(style);
        var wp = _configService.Config.Wallpaper;
        wp.VisualizerStyle = normalized;
        wp.ShowVisualizer = true;
        _configService.Save();
        ApplyWallpaperSettings(animateTransition: false);
        _trayService.UpdateState(_configService.Config, !_userHidden);
        _managerWindow?.SyncControlsFromConfig();
    }

    public void StartMovingFloatingClock()
    {
        var wp = _configService.Config.Wallpaper;
        if (!wp.ShowClock || !wp.ClockAlwaysOnTop)
        {
            wp.ShowClock = true;
            wp.ClockAlwaysOnTop = true;
            _configService.Save();
            ApplyWallpaperSettings(animateTransition: false);
            _trayService.UpdateState(_configService.Config, !_userHidden);
            _managerWindow?.SyncControlsFromConfig();
        }
        SyncFloatingClock();
        _floatingClockWindow?.BeginMoveMode((x, y) =>
        {
            wp.ClockOverlayLeft = x;
            wp.ClockOverlayTop = y;
            _configService.Save();
        });
    }

    public void ResetFloatingClockPosition()
    {
        var wp = _configService.Config.Wallpaper;
        wp.ClockOverlayLeft = null;
        wp.ClockOverlayTop = null;
        _configService.Save();
        SyncFloatingClock();
    }

    public void ApplyWallpaperSettings(bool animateTransition = false)
    {
        foreach (var host in _wallpaperHosts.Values)
        {
            if (!host.IsDisposed) host.PushFullConfig(animateTransition);
        }
        SyncTaskbarVisualizer();
        SyncDesktopIconDock();
        SyncFloatingClock();
    }

    public void RefreshTrayState() => _trayService.UpdateState(_configService.Config, !_userHidden);

    public void ToggleScheduleReminderEnabled()
    {
        var cfg = _configService.Config;
        cfg.ScheduleReminderEnabled = !cfg.ScheduleReminderEnabled;
        _configService.Save();
        NotifyWallpaperWidgetsChanged();
        RefreshTrayState();
        _managerWindow?.SyncControlsFromConfig();
    }

    public void ToggleWaterReminderEnabled()
    {
        var cfg = _configService.Config;
        cfg.WaterReminderEnabled = !cfg.WaterReminderEnabled;
        if (cfg.WaterReminderEnabled)
            _reminderService.ResetWaterCountdown();
        _configService.Save();
        NotifyWallpaperWidgetsChanged();
        RefreshTrayState();
        _managerWindow?.SyncControlsFromConfig();
    }

    public void NotifyWallpaperWidgetsChanged()
    {
        foreach (var host in _wallpaperHosts.Values)
        {
            if (!host.IsDisposed) host.PushWidgetData(force: true);
        }
    }

    public void ToggleScheduleDone(string scheduleId)
    {
        var item = _configService.Config.Schedules.FirstOrDefault(s => string.Equals(s.Id, scheduleId, StringComparison.Ordinal));
        if (item == null) return;
        item.IsCompletedToday = !item.IsCompletedToday;
        _configService.Save();
        NotifyWallpaperWidgetsChanged();
        _managerWindow?.RefreshScheduleList();
    }

    public string ResolveActiveSpeakerSkinId() => _configService.Config.Skin;

    private static string GetFallbackGreetingForSkin(string? skinId) => MarianSkins.GetCharacterId(skinId) switch
    {
        "guilty" => "Mừng về nhé, Cố vấn... Lại gần đây nắm tay em đi nào ♥",
        "ade"    => "Mừng Chủ nhân trở về. Hôm nay em sẽ phục vụ ngài thật chu đáo ạ ♥",
        _        => GreetingMessages[Random.Shared.Next(GreetingMessages.Length)]
    };

    private static string GetFallbackChatForSkin(string? skinId) => MarianSkins.GetCharacterId(skinId) switch
    {
        "guilty" => "Cố vấn ơi, lại gần đây nắm tay em chút nào~ ♥",
        "ade"    => "Chủ nhân cần em phục vụ gì ạ? Em luôn sẵn sàng ♥",
        _        => ChatMessages[Random.Shared.Next(ChatMessages.Length)]
    };

    public void AddGalleryFilesFromManager()
    {
        var primary = ResolvePrimaryScreen();
        using var dlg = new System.Windows.Forms.OpenFileDialog
        {
            Title = "Thêm ảnh hoặc video vào danh sách Hình nền",
            Filter = "Ảnh & Video (*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.webm)|*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.webm|Ảnh (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp|Video (*.mp4;*.webm)|*.mp4;*.webm",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK || dlg.FileNames.Length == 0) return;

        Directory.CreateDirectory(_configService.WallpapersDir);
        string? lastNewId = null;
        var addedItems = new List<(WallpaperGalleryItem Item, string OriginalName)>();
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
                var newItem = new WallpaperGalleryItem
                {
                    Id = id,
                    Name = origName,
                    FileName = fileName,
                    IsVideo = ext is ".mp4" or ".webm"
                };
                _configService.EnsureThumbnail(newItem);
                _configService.Config.Wallpaper.Gallery.Add(newItem);
                addedItems.Add((newItem, origName));
                lastNewId = id;
            }
            catch { }
        }
        if (lastNewId != null)
        {
            var st = _configService.Config.Wallpaper.GetOrCreateMonitorState(primary.DeviceName);
            st.GalleryItemId = lastNewId;
            _configService.Save();
            HandleNewlyAddedWallpapers(addedItems);
            ApplyWallpaperSettings(animateTransition: true);
            _carouselForm?.RefreshGalleryCache();
            _managerWindow?.SyncControlsFromConfig();
        }
    }

    private string? GetBestThumbPathForNaming(WallpaperGalleryItem item)
    {
        var thumbName = _configService.EnsureThumbnail(item);
        if (!string.IsNullOrEmpty(thumbName))
        {
            var tp = Path.Combine(_configService.ThumbsDir, thumbName);
            if (File.Exists(tp)) return tp;
        }
        if (!item.IsVideo)
        {
            var full = Path.Combine(_configService.WallpapersDir, item.FileName);
            if (File.Exists(full)) return full;
        }
        return null;
    }

    private void HandleNewlyAddedWallpapers(IReadOnlyList<(WallpaperGalleryItem Item, string OriginalName)> addedItems)
    {
        if (addedItems == null || addedItems.Count == 0) return;
        var wp = _configService.Config.Wallpaper;
        if (!wp.AutoNameWallpapers) return;

        bool hasKey = _namingService.HasApiKey(wp);
        if (!hasKey)
        {
            var addedIds = new HashSet<string>(addedItems.Select(a => a.Item.Id), StringComparer.OrdinalIgnoreCase);
            var existingNames = wp.Gallery
                .Where(g => !addedIds.Contains(g.Id))
                .Select(g => g.Name)
                .ToList();

            foreach (var (item, origName) in addedItems)
            {
                var thumbPath = GetBestThumbPathForNaming(item);
                var offlineName = _namingService.GenerateOfflineName(origName, thumbPath, item.IsVideo, existingNames);
                item.Name = offlineName;
                existingNames.Add(offlineName);
                _carouselForm?.UpdateItemName(item.Id, offlineName);
            }
            _configService.Save();
            _managerWindow?.SyncControlsFromConfig();
            return;
        }

        const string placeholder = "✨ Đang đặt tên...";
        var jobs = new List<(WallpaperGalleryItem Item, string OriginalName, string Placeholder)>();
        foreach (var (item, origName) in addedItems)
        {
            item.Name = placeholder;
            jobs.Add((item, origName, placeholder));
            _carouselForm?.UpdateItemName(item.Id, placeholder);
        }
        _configService.Save();

        _ = Task.Run(async () =>
        {
            for (int i = 0; i < jobs.Count; i++)
            {
                var (item, origName, expectedPlaceholder) = jobs[i];
                var thumbPath = GetBestThumbPathForNaming(item);
                List<string> otherNames = Dispatcher.Invoke(() =>
                    wp.Gallery
                        .Where(g => !string.Equals(g.Id, item.Id, StringComparison.OrdinalIgnoreCase)
                                    && !string.Equals(g.Name, placeholder, StringComparison.Ordinal))
                        .Select(g => g.Name)
                        .ToList());

                var res = await _namingService.SuggestThemeNameAsync(item, origName, thumbPath, wp, otherNames);

                Dispatcher.Invoke(() =>
                {
                    var liveItem = wp.Gallery.FirstOrDefault(g => string.Equals(g.Id, item.Id, StringComparison.OrdinalIgnoreCase));
                    if (liveItem == null) return;
                    if (!string.Equals(liveItem.Name, expectedPlaceholder, StringComparison.Ordinal)) return;

                    liveItem.Name = res.Name;
                    _configService.Save();
                    _carouselForm?.UpdateItemName(liveItem.Id, res.Name);
                    _managerWindow?.SyncControlsFromConfig();
                });

                if (i + 1 < jobs.Count)
                    await Task.Delay(180);
            }
        });
    }

    public async Task<(int Total, int AiCount, int OfflineCount, string? LastErrorDetail)> AutoNameAllWallpapersAsync(
        Action<int, int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        var wp = _configService.Config.Wallpaper;
        var snapshot = wp.Gallery.ToList();
        int total = snapshot.Count;
        int aiCount = 0;
        int offlineCount = 0;
        string? lastErrorDetail = null;

        if (total == 0) return (0, 0, 0, null);

        var assignedNames = new List<string>();
        for (int i = 0; i < total; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = snapshot[i];
            var thumbPath = await Task.Run(() => GetBestThumbPathForNaming(item), ct);
            var otherNames = wp.Gallery
                .Where(g => !string.Equals(g.Id, item.Id, StringComparison.OrdinalIgnoreCase))
                .Select(g => g.Name)
                .Concat(assignedNames)
                .ToList();

            var res = await _namingService.SuggestThemeNameAsync(item, item.Name, thumbPath, wp, otherNames, ct);
            if (res.UsedAi) aiCount++;
            else
            {
                offlineCount++;
                if (!string.IsNullOrWhiteSpace(res.Detail) && res.Detail != "no_key")
                    lastErrorDetail = res.Detail;
            }
            assignedNames.Add(res.Name);

            await Dispatcher.InvokeAsync(() =>
            {
                var liveItem = wp.Gallery.FirstOrDefault(g => string.Equals(g.Id, item.Id, StringComparison.OrdinalIgnoreCase));
                if (liveItem != null)
                {
                    liveItem.Name = res.Name;
                    _configService.Save();
                    _carouselForm?.UpdateItemName(liveItem.Id, res.Name);
                }
            });

            onProgress?.Invoke(i + 1, total, res.Name);

            if (i + 1 < total && _namingService.HasApiKey(wp))
                await Task.Delay(180, ct);
        }

        await Dispatcher.InvokeAsync(() => _managerWindow?.SyncControlsFromConfig());
        return (total, aiCount, offlineCount, lastErrorDetail);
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
                    var greetRes = _voiceService.PlayForSkinDetailed(_configService.Config.Skin, VoiceIntent.Greeting, _configService.Config);
                    var greet = greetRes.Caption ?? GetFallbackGreetingForSkin(_configService.Config.Skin);
                    ShowSpeechBubble($"♥ {MarianSkins.GetCharacterName(_configService.Config.Skin)}", greet, "#E6A8C8", durationSeconds: 12);
                    if (!string.IsNullOrWhiteSpace(greetRes.ExpressionAnim))
                    {
                        TriggerPetExpression(greetRes.ExpressionAnim);
                    }
                    ScheduleWorkingSetTrim(5000);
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
                        _voiceService.PlayForSkin(_configService.Config.Skin, VoiceIntent.Schedule, _configService.Config);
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
        var skinId = _configService.Config.Skin;
        var res = _voiceService.PlayForSkinDetailed(skinId, VoiceIntent.Chat, _configService.Config);
        var msg = res.Caption ?? GetFallbackChatForSkin(skinId);
        ShowSpeechBubble($"♥ {MarianSkins.GetCharacterName(skinId)}", msg, "#E6A8C8", durationSeconds: 12);
        if (_viewerReady && ActiveWebView != null)
        {
            if (!string.IsNullOrWhiteSpace(res.ExpressionAnim))
            {
                TriggerPetExpression(res.ExpressionAnim);
            }
            else
            {
                _ = ActiveWebView.ExecuteScriptAsync("window.marianApi && window.marianApi.triggerClick();");
            }
        }
    }

    private void TriggerPetExpression(string animName)
    {
        if (!_viewerReady || ActiveWebView == null || string.IsNullOrWhiteSpace(animName)) return;
        var animJson = JsonSerializer.Serialize(animName);
        _ = ActiveWebView.ExecuteScriptAsync($"window.marianApi && window.marianApi.triggerClick({animJson});");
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
            "last_affection_fb"  => (0.98, 1.24),
            "queen_fb"           => (1.24, 1.32),
            "guilty_bunny_fb"    => (0.94, 1.22),
            "ade_agent_bunny_fb" => (0.72, 1.22),
            _                    => (1.18, 1.04)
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
        SyncFullscreenTimerState();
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
            var speakerSkin = ResolveActiveSpeakerSkinId();
            var label = normalized == "JP"
                ? "Đã chuyển sang giọng Tiếng Nhật (JP) 🇯🇵"
                : "Đã chuyển sang giọng Tiếng Anh (EN) 🇺🇸";
            ShowSpeechBubble($"🎙️ {MarianSkins.GetCharacterName(speakerSkin)}", label, "#E6A8C8", durationSeconds: 10);
            PlayHopAnimation();
            _voiceService.PlayForSkin(speakerSkin, VoiceIntent.Greeting, _configService.Config);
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
        var speakerSkin = ResolveActiveSpeakerSkinId();
        var msg = $"Đến giờ rồi ({item.Time}):\n{item.Title}";
        ShowSpeechBubble($"📅 {MarianSkins.GetCharacterName(speakerSkin)} nhắc lịch", msg, "#F0C987", durationSeconds: 15);
        PlayHopAnimation();
        _voiceService.PlayForSkin(speakerSkin, VoiceIntent.Schedule, _configService.Config);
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
        if (!_configService.Config.PetModeEnabled || !_configService.Config.AutoHideFullscreen || _userHidden)
        {
            if (_hiddenByFullscreen)
            {
                _hiddenByFullscreen = false;
                if (_configService.Config.PetModeEnabled && !_userHidden)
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
        SetPetModeEnabled(!hidden);
    }

    public void ToggleManagerFromHotkey()
    {
        if (_managerWindow != null
            && _managerWindow.IsLoaded
            && _managerWindow.IsVisible
            && _managerWindow.WindowState != WindowState.Minimized
            && _managerWindow.IsActive)
        {
            _managerWindow.Close();
            return;
        }
        OpenManager();
    }

    public void ToggleCarouselFromHotkey()
    {
        if (_carouselForm != null && (_carouselForm.IsOpen || _carouselForm.IsOpening))
        {
            _carouselForm.CloseCarousel();
            return;
        }

        string? deviceName = null;
        if (GetCursorPos(out var pt))
        {
            try
            {
                var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y));
                deviceName = scr.DeviceName;
            }
            catch { }
        }
        _ = OpenWallpaperCarouselAsync(deviceName);
    }

    public void OpenManager()
    {
        if (_managerWindow == null || !_managerWindow.IsLoaded)
        {
            _managerWindow = new ManagerWindow(this, _configService, _voiceService, _reminderService);
            _managerWindow.Closed += (_, _) => ScheduleWorkingSetTrim(2500);
            _managerWindow.Show();
        }
        else
        {
            if (_managerWindow.WindowState == WindowState.Minimized)
                _managerWindow.WindowState = WindowState.Normal;
            if (!_managerWindow.IsVisible)
                _managerWindow.Show();
        }

        _managerWindow.Topmost = true;
        _managerWindow.Topmost = false;
        _managerWindow.Activate();
        _managerWindow.Focus();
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
        MenuWallpaperMode.IsChecked = cfg.WallpaperModeEnabled;
        MenuClockAlwaysOnTop.IsChecked = cfg.Wallpaper.ShowClock && cfg.Wallpaper.ClockAlwaysOnTop;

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
    private void MenuWallpaperMode_Click(object sender, RoutedEventArgs e) => _ = SetWallpaperModeEnabledAsync(MenuWallpaperMode.IsChecked);
    private void MenuClockAlwaysOnTop_Click(object sender, RoutedEventArgs e) => ToggleClockAlwaysOnTop(MenuClockAlwaysOnTop.IsChecked);
    private void MenuOpenCarousel_Click(object sender, RoutedEventArgs e) => _ = OpenWallpaperCarouselAsync();
    private void MenuHide_Click(object sender, RoutedEventArgs e) => SetPetModeEnabled(false);
    private void MenuExit_Click(object sender, RoutedEventArgs e)
    {
        PrepareForExit();
        Application.Current.Shutdown();
    }
}
