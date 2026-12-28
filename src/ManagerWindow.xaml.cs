using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MyDesktopWife.Models;
using MyDesktopWife.Services;

namespace MyDesktopWife;

public partial class ManagerWindow : Window
{
    private readonly MainWindow _mainWindow;
    private readonly ConfigService _configService;
    private readonly VoiceService _voiceService;
    private readonly ReminderService _reminderService;
    private readonly DispatcherTimer _uiTimer;

    private bool _isSyncing = true;
    private bool _isBatchRenaming;
    private bool _keyVisible;
    private string? _statusOverrideText;
    private int _ramTickCount;
    private bool _ramTaskInstalled;

    public ManagerWindow(
        MainWindow mainWindow,
        ConfigService configService,
        VoiceService voiceService,
        ReminderService reminderService)
    {
        _mainWindow = mainWindow;
        _configService = configService;
        _voiceService = voiceService;
        _reminderService = reminderService;

        InitializeComponent();

        PopulatePickers();
        LoadHeaderPortrait();
        TryLoadWindowIcon();
        SyncControlsFromConfig();
        RefreshScheduleList();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uiTimer.Tick += (_, _) =>
        {
            UpdateWaterCountdownText();
            if (++_ramTickCount >= 2)
            {
                _ramTickCount = 0;
                UpdateRamStatusText();
            }
        };
        _uiTimer.Start();

        Closed += (_, _) => _uiTimer.Stop();
    }

    private void PopulatePickers()
    {
        for (int h = 0; h < 24; h++) HourCombo.Items.Add(h.ToString("D2"));
        for (int m = 0; m < 60; m++) MinuteCombo.Items.Add(m.ToString("D2"));

        var next = DateTime.Now.AddMinutes(10);
        HourCombo.SelectedIndex = next.Hour;
        MinuteCombo.SelectedIndex = next.Minute;

        SkinCombo.ItemsSource = MarianSkins.All;
        SkinCombo.DisplayMemberPath = nameof(MarianSkins.SkinInfo.DisplayName);
        SkinCombo.SelectedValuePath = nameof(MarianSkins.SkinInfo.Id);

        // Clock style picker (Video Sticker / Outlined Neon / Clean minimal)
        WpClockStyleCombo.ItemsSource = new[]
        {
            new KeyValuePair<string, string>("video", "🎀 Theo Video (Bo tròn viền dày nổi bật)"),
            new KeyValuePair<string, string>("outlined", "✨ Viền Neon phát sáng"),
            new KeyValuePair<string, string>("clean", "🌙 Tối giản không viền")
        };
        WpClockStyleCombo.DisplayMemberPath = "Value";
        WpClockStyleCombo.SelectedValuePath = "Key";

        WpVizStyleCombo.ItemsSource = new[]
        {
            new KeyValuePair<string, string>("mirror", "🦋 Đối xứng từ giữa (Khuyên dùng)"),
            new KeyValuePair<string, string>("bars", "📊 Cava chuẩn (Trái → Phải)"),
            new KeyValuePair<string, string>("wave", "🌊 Sóng cong mượt (Lofi Wave)")
        };
        WpVizStyleCombo.DisplayMemberPath = "Value";
        WpVizStyleCombo.SelectedValuePath = "Key";

        WpFpsCombo.ItemsSource = new[]
        {
            new KeyValuePair<int, string>(24, "24 FPS (Siêu nhẹ)"),
            new KeyValuePair<int, string>(30, "30 FPS (Cân bằng)"),
            new KeyValuePair<int, string>(60, "60 FPS (Mượt tối đa)")
        };
        WpFpsCombo.DisplayMemberPath = "Value";
        WpFpsCombo.SelectedValuePath = "Key";

        RamThresholdCombo.ItemsSource = new[]
        {
            new KeyValuePair<int, string>(0, "Luôn dọn theo chu kỳ"),
            new KeyValuePair<int, string>(60, "Chỉ dọn khi ≥ 60%"),
            new KeyValuePair<int, string>(70, "Chỉ dọn khi ≥ 70%"),
            new KeyValuePair<int, string>(80, "Chỉ dọn khi ≥ 80%"),
            new KeyValuePair<int, string>(85, "Chỉ dọn khi ≥ 85%")
        };
        RamThresholdCombo.DisplayMemberPath = "Value";
        RamThresholdCombo.SelectedValuePath = "Key";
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

    private void LoadHeaderPortrait()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Images", "last_affection_burst.png");
            if (!File.Exists(path))
                path = Path.Combine(AppContext.BaseDirectory, "Assets", "Images", "avatar_icon.png");

            if (File.Exists(path))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                HeaderPortrait.Source = bmp;
            }
        }
        catch { }
    }

    public void SyncControlsFromConfig()
    {
        _isSyncing = true;
        try
        {
            var cfg = _configService.Config;

            // Voice buttons styling
            var isJp = !string.Equals(cfg.VoiceLanguage, "EN", StringComparison.OrdinalIgnoreCase);
            StyleVoiceButton(HeaderBtnJp, isJp);
            StyleVoiceButton(HeaderBtnEn, !isJp);
            StyleVoiceButton(VoiceCardJpBtn, isJp);
            StyleVoiceButton(VoiceCardEnBtn, !isJp);

            VolumeSlider.Value = Math.Round(cfg.Volume * 100);
            VolumePercentText.Text = $"{Math.Round(cfg.Volume * 100)}%";
            MuteCheck.IsChecked = cfg.Muted;

            // Schedule & Water master toggles
            ScheduleEnabledToggle.IsChecked = cfg.ScheduleReminderEnabled;
            ScheduleEnabledToggle.Content = cfg.ScheduleReminderEnabled ? "Đang bật" : "Đang tắt";
            ScheduleListControl.Opacity = cfg.ScheduleReminderEnabled ? 1.0 : 0.55;

            WaterEnabledCheck.IsChecked = cfg.WaterReminderEnabled;
            WaterEnabledCheck.Content = cfg.WaterReminderEnabled ? "Đang bật" : "Đang tắt";
            WaterMinutesBox.Text = cfg.WaterIntervalMinutes.ToString();
            UpdateWaterCountdownText();

            // Display
            SkinCombo.SelectedValue = MarianSkins.GetOrDefault(cfg.Skin).Id;
            ScaleSlider.Value = Math.Round(cfg.Scale * 100);
            ScalePercentText.Text = $"{Math.Round(cfg.Scale * 100)}%";

            // Bubble controls
            var bPct = Math.Round((cfg.BubbleScale <= 0 ? 1.0 : cfg.BubbleScale) * 100);
            BubbleScaleSlider.Value = Math.Clamp(bPct, 60, 160);
            BubbleScaleText.Text = $"{BubbleScaleSlider.Value:0}%";
            BubbleOffsetXSlider.Value = Math.Clamp(cfg.BubbleOffsetX, -60, 220);
            BubbleOffsetXText.Text = $"{BubbleOffsetXSlider.Value:0} px";
            BubbleOffsetYSlider.Value = Math.Clamp(cfg.BubbleOffsetY, -20, 180);
            BubbleOffsetYText.Text = $"{BubbleOffsetYSlider.Value:0} px";

            // Hitbox controls
            var hbPct = Math.Round((cfg.HitboxScale <= 0 ? 0.35 : cfg.HitboxScale) * 100);
            HitboxScaleSlider.Value = Math.Clamp(hbPct, 20, 85);
            HitboxScaleText.Text = $"{HitboxScaleSlider.Value:0}%";
            HitboxOffsetXSlider.Value = Math.Clamp(cfg.HitboxOffsetX, -80, 80);
            HitboxOffsetXText.Text = $"{HitboxOffsetXSlider.Value:0} px";
            HitboxOffsetYSlider.Value = Math.Clamp(cfg.HitboxOffsetY, -80, 80);
            HitboxOffsetYText.Text = $"{HitboxOffsetYSlider.Value:0} px";
            ShowHitboxOutlineCheck.IsChecked = _mainWindow.ShowHitboxOutline;

            FlipCheck.IsChecked = cfg.FlipHorizontal;
            LockCheck.IsChecked = cfg.LockPosition;
            AutoHideFsCheck.IsChecked = cfg.AutoHideFullscreen;
            StartWithWindowsCheck.IsChecked = StartupService.IsEnabled();

            // Auto Deep RAM Cleaner
            _ramTaskInstalled = MemoryCleanerService.IsScheduledTaskInstalled();
            AutoCleanRamCheck.IsChecked = cfg.AutoCleanRamEnabled || _ramTaskInstalled;
            AutoCleanRamSkipFsCheck.IsChecked = cfg.AutoCleanRamSkipFullscreen;
            RamIntervalBox.Text = cfg.AutoCleanRamIntervalMinutes.ToString();
            RamThresholdCombo.SelectedValue = cfg.AutoCleanRamMinUsagePercent;
            UpdateRamStatusText();

            // Dual mode & Hyprland Live Wallpaper controls
            PetModeCheck.IsChecked = cfg.PetModeEnabled;
            WallpaperModeCheck.IsChecked = cfg.WallpaperModeEnabled;

            var wp = cfg.Wallpaper;
            WpClickDesktopCheck.IsChecked = wp.ClickDesktopOpensCarousel;
            WpDynamicThemeCheck.IsChecked = wp.DynamicThemeEnabled;
            WpClockStyleCombo.SelectedValue = wp.ClockStyle?.ToLowerInvariant() switch
            {
                "outlined" => "outlined",
                "clean" => "clean",
                _ => "video"
            };
            WpVizStyleCombo.SelectedValue = wp.VisualizerStyle?.ToLowerInvariant() switch
            {
                "bars" => "bars",
                "wave" => "wave",
                _ => "mirror"
            };
            WpClockTopMostCheck.IsChecked = wp.ClockAlwaysOnTop;
            var clkOpPct = Math.Round(Math.Clamp(wp.ClockOpacity <= 0 ? 0.68 : wp.ClockOpacity, 0.20, 1.00) * 100);
            WpClockOpacitySlider.Value = clkOpPct;
            WpClockOpacityText.Text = $"{clkOpPct:0}%";
            var clkScPct = Math.Round(Math.Clamp(wp.ClockScale <= 0 ? 1.0 : wp.ClockScale, 0.60, 1.50) * 100);
            WpClockScaleSlider.Value = clkScPct;
            WpClockScaleText.Text = $"{clkScPct:0}%";
            WpClockPosRow.IsEnabled = wp.ClockAlwaysOnTop && wp.ShowClock;
            WpClockPosRow.Opacity = (wp.ClockAlwaysOnTop && wp.ShowClock) ? 1.0 : 0.45;
            var dimPct = Math.Round(Math.Clamp(wp.BackgroundDim, 0.0, 0.70) * 100);
            WpDimSlider.Value = dimPct;
            WpDimText.Text = $"{dimPct:0}%";

            WpBgStatusText.Text = wp.Gallery.Count > 0
                ? $"Danh sách: {wp.Gallery.Count} ảnh/video"
                : "Danh sách đang trống";

            WpClockCheck.IsChecked = wp.ShowClock;
            WpScheduleCheck.IsChecked = wp.ShowSchedule;
            WpVizCheck.IsChecked = wp.ShowVisualizer;
            WpFpsCombo.SelectedValue = wp.TargetFps;
            WpAutoPauseCheck.IsChecked = wp.AutoPauseWhenCovered;
            WpDockIconsCheck.IsChecked = wp.DockDesktopIcons;

            // Gemini AI Auto-Naming
            WpAutoNameCheck.IsChecked = wp.AutoNameWallpapers;
            var apiKey = wp.GeminiApiKey ?? "";
            if (!WpGeminiKeyBox.IsFocused && !WpGeminiKeyPlainBox.IsFocused)
            {
                WpGeminiKeyBox.Password = apiKey;
                WpGeminiKeyPlainBox.Text = apiKey;
            }
            WpRenameAllBtn.IsEnabled = !_isBatchRenaming && wp.Gallery.Count > 0;
            UpdateAutoNameStatusText();
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private static void StyleVoiceButton(Button btn, bool active)
    {
        if (active)
        {
            btn.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D98FB6"));
            btn.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#11131D"));
            btn.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EAA6C9"));
            btn.FontWeight = FontWeights.Bold;
        }
        else
        {
            btn.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#252B42"));
            btn.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#C9D2EE"));
            btn.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#374061"));
            btn.FontWeight = FontWeights.Normal;
        }
    }

    public void RefreshScheduleList()
    {
        var ordered = _configService.Config.Schedules
            .OrderBy(s => s.Time, StringComparer.Ordinal)
            .ToList();
        ScheduleListControl.ItemsSource = null;
        ScheduleListControl.ItemsSource = ordered;
        ScheduleCountText.Text = $"Danh sách lịch trình ({ordered.Count})";
    }

    private void UpdateWaterCountdownText()
    {
        if (!_configService.Config.WaterReminderEnabled)
        {
            WaterCountdownText.Text = "Nhắc uống nước đang tắt.";
            return;
        }

        var rem = _reminderService.GetWaterRemaining();
        WaterCountdownText.Text = $"Lần nhắc tiếp theo: còn {(int)rem.TotalMinutes} phút {rem.Seconds:D2} giây";
    }

    // --- Schedule Handlers ---
    private void AddSchedule_Click(object sender, RoutedEventArgs e) => AddSchedule();

    private void ScheduleTitleBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) AddSchedule();
    }

    private void AddSchedule()
    {
        var title = ScheduleTitleBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            MessageBox.Show("Bạn hãy nhập nội dung lịch cần Marian nhắc nhé!", "Thiếu nội dung",
                MessageBoxButton.OK, MessageBoxImage.Information);
            ScheduleTitleBox.Focus();
            return;
        }

        var hour = HourCombo.SelectedItem?.ToString() ?? "09";
        var min = MinuteCombo.SelectedItem?.ToString() ?? "00";

        var item = new ScheduleItem
        {
            Time = $"{hour}:{min}",
            Title = title,
            RepeatDaily = RepeatDailyCheck.IsChecked == true,
            Enabled = true
        };

        _configService.Config.Schedules.Add(item);
        _configService.Save();
        _mainWindow.NotifyWallpaperWidgetsChanged();

        ScheduleTitleBox.Clear();
        RefreshScheduleList();
    }

    private void DeleteScheduleItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is ScheduleItem item)
        {
            _configService.Config.Schedules.RemoveAll(s => s.Id == item.Id);
            _configService.Save();
            _mainWindow.NotifyWallpaperWidgetsChanged();
            RefreshScheduleList();
        }
    }

    private void TestScheduleItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is ScheduleItem item)
        {
            _mainWindow.TestScheduleReminder(item);
        }
    }

    private void ScheduleEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        _configService.Save();
        _mainWindow.NotifyWallpaperWidgetsChanged();
    }

    private void ScheduleCompletedChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        _configService.Save();
        _mainWindow.NotifyWallpaperWidgetsChanged();
    }

    private void ScheduleMasterToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        bool enabled = ScheduleEnabledToggle.IsChecked == true;
        _configService.Config.ScheduleReminderEnabled = enabled;
        ScheduleEnabledToggle.Content = enabled ? "Đang bật" : "Đang tắt";
        ScheduleListControl.Opacity = enabled ? 1.0 : 0.55;
        _configService.Save();
        _mainWindow.NotifyWallpaperWidgetsChanged();
        _mainWindow.RefreshTrayState();
    }

    // --- Water Handlers ---
    private void WaterSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        bool enabled = WaterEnabledCheck.IsChecked == true;
        _configService.Config.WaterReminderEnabled = enabled;
        WaterEnabledCheck.Content = enabled ? "Đang bật" : "Đang tắt";
        _configService.Save();
        if (enabled)
            _reminderService.ResetWaterCountdown();
        UpdateWaterCountdownText();
        _mainWindow.NotifyWallpaperWidgetsChanged();
        _mainWindow.RefreshTrayState();
    }

    private void WaterPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out var mins))
        {
            ApplyWaterInterval(mins);
        }
    }

    private void WaterMinutesBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        if (int.TryParse(WaterMinutesBox.Text.Trim(), out var mins))
        {
            ApplyWaterInterval(mins);
        }
        else
        {
            WaterMinutesBox.Text = _configService.Config.WaterIntervalMinutes.ToString();
        }
    }

    private void ApplyWaterInterval(int mins)
    {
        mins = Math.Clamp(mins, 1, 480);
        _configService.Config.WaterIntervalMinutes = mins;
        _configService.Save();
        WaterMinutesBox.Text = mins.ToString();
        _reminderService.ResetWaterCountdown();
        UpdateWaterCountdownText();
    }

    private void TestWaterNow_Click(object sender, RoutedEventArgs e)
    {
        _reminderService.TriggerWaterNow();
        UpdateWaterCountdownText();
    }

    // --- Voice Handlers ---
    private void VoiceJp_Click(object sender, RoutedEventArgs e) => _mainWindow.SetVoiceLanguage("JP", announce: true);
    private void VoiceEn_Click(object sender, RoutedEventArgs e) => _mainWindow.SetVoiceLanguage("EN", announce: true);

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncing || _configService == null || VolumePercentText == null) return;
        var val = Math.Round(VolumeSlider.Value);
        VolumePercentText.Text = $"{val}%";
        _configService.Config.Volume = val / 100.0;
        if (val > 0 && _configService.Config.Muted)
        {
            _configService.Config.Muted = false;
            MuteCheck.IsChecked = false;
        }
        _configService.Save();
        _voiceService.UpdateLiveVolume(_configService.Config.Muted ? 0f : (float)_configService.Config.Volume);
    }

    private void VolumeUpBtn_Click(object sender, RoutedEventArgs e) => _mainWindow.AdjustVolume(0.10);
    private void VolumeDownBtn_Click(object sender, RoutedEventArgs e) => _mainWindow.AdjustVolume(-0.10);

    private void MuteCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        _configService.Config.Muted = MuteCheck.IsChecked == true;
        if (_configService.Config.Muted) _voiceService.Stop();
        _configService.Save();
    }

    private void TestVoice_Click(object sender, RoutedEventArgs e)
    {
        _voiceService.PlayForSkin(_mainWindow.ResolveActiveSpeakerSkinId(), VoiceIntent.Chat, _configService.Config);
    }

    private void OpenVoicesFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = _voiceService.VoicesRootPath;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch { }
    }

    // --- Display Handlers ---
    private void SkinCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncing) return;
        if (SkinCombo.SelectedValue is string skinId)
        {
            _configService.Config.Skin = skinId;
            _configService.Save();
            _mainWindow.ApplyVisualConfig();
        }
    }

    private void ScaleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncing || _configService == null || ScalePercentText == null) return;
        var pct = Math.Round(ScaleSlider.Value);
        ScalePercentText.Text = $"{pct}%";
        _configService.Config.Scale = pct / 100.0;
        _configService.Save();
        _mainWindow.ApplyVisualConfig();
    }

    private void BubbleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncing || _configService == null || BubbleScaleText == null || BubbleOffsetXText == null || BubbleOffsetYText == null) return;

        var bPct = Math.Round(BubbleScaleSlider.Value);
        var ox = Math.Round(BubbleOffsetXSlider.Value);
        var oy = Math.Round(BubbleOffsetYSlider.Value);

        BubbleScaleText.Text = $"{bPct:0}%";
        BubbleOffsetXText.Text = $"{ox:0} px";
        BubbleOffsetYText.Text = $"{oy:0} px";

        _configService.Config.BubbleScale = bPct / 100.0;
        _configService.Config.BubbleOffsetX = ox;
        _configService.Config.BubbleOffsetY = oy;
        _configService.Save();

        _mainWindow.ApplyVisualConfig();
        _mainWindow.PreviewBubblePosition();
    }

    public void SyncHitboxOutlineCheck(bool visible)
    {
        if (ShowHitboxOutlineCheck == null) return;
        _isSyncing = true;
        try
        {
            ShowHitboxOutlineCheck.IsChecked = visible;
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void ShowHitboxOutline_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncing || _mainWindow == null) return;
        _mainWindow.SetHitboxOutlineVisible(ShowHitboxOutlineCheck.IsChecked == true);
    }

    private void HitboxSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncing || _configService == null || HitboxScaleText == null || HitboxOffsetXText == null || HitboxOffsetYText == null) return;

        var hbPct = Math.Round(HitboxScaleSlider.Value);
        var ox = Math.Round(HitboxOffsetXSlider.Value);
        var oy = Math.Round(HitboxOffsetYSlider.Value);

        HitboxScaleText.Text = $"{hbPct:0}%";
        HitboxOffsetXText.Text = $"{ox:0} px";
        HitboxOffsetYText.Text = $"{oy:0} px";

        _configService.Config.HitboxScale = hbPct / 100.0;
        _configService.Config.HitboxOffsetX = ox;
        _configService.Config.HitboxOffsetY = oy;
        _configService.Save();

        _mainWindow.UpdateHitboxFromSettings(flashPreview: true);
    }

    private void ResetHitbox_Click(object sender, RoutedEventArgs e)
    {
        _configService.Config.HitboxScale = 0.35;
        _configService.Config.HitboxOffsetX = 0;
        _configService.Config.HitboxOffsetY = 0;
        _configService.Save();
        SyncControlsFromConfig();
        _mainWindow.UpdateHitboxFromSettings(flashPreview: true);
    }

    private void ResetBubble_Click(object sender, RoutedEventArgs e)
    {
        _configService.Config.BubbleScale = 1.0;
        _configService.Config.BubbleOffsetX = 78;
        _configService.Config.BubbleOffsetY = 8;
        _configService.Save();
        SyncControlsFromConfig();
        _mainWindow.ApplyVisualConfig();
        _mainWindow.PreviewBubblePosition();
    }

    private void DisplayToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        _configService.Config.FlipHorizontal = FlipCheck.IsChecked == true;
        _configService.Config.LockPosition = LockCheck.IsChecked == true;
        _configService.Config.AutoHideFullscreen = AutoHideFsCheck.IsChecked == true;
        _configService.Save();
        _mainWindow.ApplyVisualConfig();
    }

    private void StartupCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        StartupService.SetEnabled(StartWithWindowsCheck.IsChecked == true);
    }

    private void ResetPosition_Click(object sender, RoutedEventArgs e)
    {
        _mainWindow.SnapToTaskbarCorner();
    }

    // --- Auto Deep RAM Cleaner Handlers ---
    public void UpdateRamStatusText()
    {
        if (RamLiveStatusText == null || RamLastCleanText == null) return;
        var snap = MemoryCleanerService.GetMemorySnapshot();
        RamLiveStatusText.Text = $"RAM: {snap.UsagePercent}% • Còn trống {snap.AvailableMb:N0} MB / {snap.TotalMb:N0} MB";

        if (RamAdminStatusText != null)
        {
            if (_ramTaskInstalled)
            {
                RamAdminStatusText.Text = $"✅ Đã kích hoạt quyền Admin (tự dọn sâu mỗi {_configService.Config.AutoCleanRamIntervalMinutes}p & bấm tay không hỏi UAC)";
                RamAdminStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#7BE4B5"));
            }
            else
            {
                RamAdminStatusText.Text = "⚠️ Chưa kích hoạt quyền Admin — tích bật hoặc bấm Dọn sâu ngay để duyệt UAC đúng 1 lần duy nhất";
                RamAdminStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F0C987"));
            }
        }

        var last = MemoryCleanerService.LoadLastReport();
        if (last == null || string.IsNullOrWhiteSpace(last.Timestamp))
        {
            RamLastCleanText.Text = "Chưa dọn lần nào";
        }
        else if (last.Skipped)
        {
            RamLastCleanText.Text = $"Lần cuối ({last.Timestamp}): Bỏ qua ({last.Reason})";
        }
        else
        {
            var mode = last.PurgedStandby ? "Dọn sâu" : "Dọn nhẹ";
            RamLastCleanText.Text = $"Lần cuối ({last.Timestamp}): {mode} • +{last.FreedMb:N0} MB ({last.BeforePercent}% → {last.AfterPercent}%)";
        }
    }

    private int ReadRamIntervalMinutes()
    {
        if (int.TryParse(RamIntervalBox.Text.Trim(), out var mins))
            return Math.Clamp(mins, 5, 240);
        return Math.Clamp(_configService.Config.AutoCleanRamIntervalMinutes, 5, 240);
    }

    private void AutoCleanRamCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        bool enable = AutoCleanRamCheck.IsChecked == true;
        int mins = ReadRamIntervalMinutes();
        _configService.Config.AutoCleanRamIntervalMinutes = mins;
        RamIntervalBox.Text = mins.ToString();

        bool ok = enable
            ? MemoryCleanerService.InstallOrUpdateScheduledTask(mins)
            : MemoryCleanerService.RemoveScheduledTask();

        if (ok)
        {
            _ramTaskInstalled = enable;
            _configService.Config.AutoCleanRamEnabled = enable;
            _configService.Save();
        }
        else
        {
            _isSyncing = true;
            AutoCleanRamCheck.IsChecked = _ramTaskInstalled;
            _isSyncing = false;
        }
        UpdateRamStatusText();
    }

    private void AutoCleanRamOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        _configService.Config.AutoCleanRamSkipFullscreen = AutoCleanRamSkipFsCheck.IsChecked == true;
        _configService.Save();
    }

    private void RamPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out var mins))
        {
            RamIntervalBox.Text = mins.ToString();
            _configService.Config.AutoCleanRamIntervalMinutes = mins;
            _configService.Save();
            if (_ramTaskInstalled && MemoryCleanerService.InstallOrUpdateScheduledTask(mins))
                UpdateRamStatusText();
        }
    }

    private void RamIntervalBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        int mins = ReadRamIntervalMinutes();
        RamIntervalBox.Text = mins.ToString();
        _configService.Config.AutoCleanRamIntervalMinutes = mins;
        _configService.Save();
    }

    private void RamApplyTask_Click(object sender, RoutedEventArgs e)
    {
        int mins = ReadRamIntervalMinutes();
        RamIntervalBox.Text = mins.ToString();
        _configService.Config.AutoCleanRamIntervalMinutes = mins;
        _configService.Save();

        if (MemoryCleanerService.InstallOrUpdateScheduledTask(mins))
        {
            _ramTaskInstalled = true;
            _configService.Config.AutoCleanRamEnabled = true;
            _configService.Save();
            _isSyncing = true;
            AutoCleanRamCheck.IsChecked = true;
            _isSyncing = false;
        }
        UpdateRamStatusText();
    }

    private void RamThresholdCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncing || _configService == null) return;
        if (RamThresholdCombo.SelectedValue is int pct)
        {
            _configService.Config.AutoCleanRamMinUsagePercent = pct;
            _configService.Save();
        }
    }

    private async void RamCleanNow_Click(object sender, RoutedEventArgs e)
    {
        RamCleanNowBtn.IsEnabled = false;
        try
        {
            await _mainWindow.CleanRamNowFromUiAsync();
        }
        finally
        {
            _ramTaskInstalled = MemoryCleanerService.IsScheduledTaskInstalled();
            _isSyncing = true;
            AutoCleanRamCheck.IsChecked = _ramTaskInstalled;
            _isSyncing = false;
            RamCleanNowBtn.IsEnabled = true;
            UpdateRamStatusText();
        }
    }

    // --- Dual Mode & Live Wallpaper Handlers ---
    private async void DualModeCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        if (ReferenceEquals(sender, PetModeCheck))
        {
            _mainWindow.SetPetModeEnabled(PetModeCheck.IsChecked == true);
        }
        else if (ReferenceEquals(sender, WallpaperModeCheck))
        {
            await _mainWindow.SetWallpaperModeEnabledAsync(WallpaperModeCheck.IsChecked == true);
        }
    }

    private async void OpenWallpaperCarousel_Click(object sender, RoutedEventArgs e)
    {
        await _mainWindow.OpenWallpaperCarouselAsync();
    }

    private void WpAddGallery_Click(object sender, RoutedEventArgs e)
    {
        _mainWindow.AddGalleryFilesFromManager();
        SyncControlsFromConfig();
    }

    private void WpQuickSetting_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncing || _configService == null) return;
        var wp = _configService.Config.Wallpaper;

        if (ReferenceEquals(sender, WpClockStyleCombo) && WpClockStyleCombo.SelectedValue is string clockStyle)
        {
            wp.ClockStyle = clockStyle;
        }
        else if (ReferenceEquals(sender, WpVizStyleCombo) && WpVizStyleCombo.SelectedValue is string vizStyle)
        {
            wp.VisualizerStyle = vizStyle;
        }
        else if (ReferenceEquals(sender, WpFpsCombo) && WpFpsCombo.SelectedValue is int fps)
        {
            wp.TargetFps = fps;
        }

        _configService.Save();
        _mainWindow.ApplyWallpaperSettings(animateTransition: false);
    }

    private void WpDimSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncing || _configService == null || WpDimText == null) return;
        var pct = Math.Round(WpDimSlider.Value);
        WpDimText.Text = $"{pct:0}%";
        _configService.Config.Wallpaper.BackgroundDim = pct / 100.0;
        _configService.Save();
        _mainWindow.ApplyWallpaperSettings(animateTransition: false);
    }

    private void WpClockSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncing || _configService == null || WpClockOpacityText == null || WpClockScaleText == null) return;
        var wp = _configService.Config.Wallpaper;
        var opPct = Math.Round(WpClockOpacitySlider.Value);
        var scPct = Math.Round(WpClockScaleSlider.Value);
        WpClockOpacityText.Text = $"{opPct:0}%";
        WpClockScaleText.Text = $"{scPct:0}%";
        wp.ClockOpacity = opPct / 100.0;
        wp.ClockScale = scPct / 100.0;
        _configService.Save();
        _mainWindow.ApplyWallpaperSettings(animateTransition: false);
    }

    private void WpMoveClock_Click(object sender, RoutedEventArgs e)
    {
        _mainWindow.StartMovingFloatingClock();
    }

    private void WpResetClockPos_Click(object sender, RoutedEventArgs e)
    {
        _mainWindow.ResetFloatingClockPosition();
    }

    private void WpQuickToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncing || _configService == null) return;
        var wp = _configService.Config.Wallpaper;

        wp.ClickDesktopOpensCarousel = WpClickDesktopCheck.IsChecked == true;
        wp.DynamicThemeEnabled = WpDynamicThemeCheck.IsChecked == true;
        wp.ClockAlwaysOnTop = WpClockTopMostCheck.IsChecked == true;
        wp.ShowClock = WpClockCheck.IsChecked == true;
        wp.ShowSchedule = WpScheduleCheck.IsChecked == true;
        wp.ShowVisualizer = WpVizCheck.IsChecked == true;
        wp.AutoPauseWhenCovered = WpAutoPauseCheck.IsChecked == true;
        wp.DockDesktopIcons = WpDockIconsCheck.IsChecked == true;
        wp.AutoNameWallpapers = WpAutoNameCheck.IsChecked == true;

        WpClockPosRow.IsEnabled = wp.ClockAlwaysOnTop && wp.ShowClock;
        WpClockPosRow.Opacity = (wp.ClockAlwaysOnTop && wp.ShowClock) ? 1.0 : 0.45;

        _configService.Save();
        _mainWindow.ApplyWallpaperSettings(animateTransition: false);
    }

    private void UpdateAutoNameStatusText()
    {
        if (WpAutoNameStatusText == null) return;
        if (_isBatchRenaming) return;
        if (!string.IsNullOrWhiteSpace(_statusOverrideText))
        {
            WpAutoNameStatusText.Text = _statusOverrideText;
            return;
        }

        if (_mainWindow.HasGeminiApiKey)
        {
            WpAutoNameStatusText.Text = "✅ Gemini AI sẵn sàng (gemini-3.5-flash-lite)";
        }
        else
        {
            WpAutoNameStatusText.Text = "Chế độ Offline (chưa nhập API Key)";
        }
    }

    private string ReadCurrentKeyInput()
        => (_keyVisible ? WpGeminiKeyPlainBox.Text : WpGeminiKeyBox.Password).Trim();

    private void SaveGeminiKey(bool showSavedMessage)
    {
        if (_isSyncing || _configService == null) return;
        var key = ReadCurrentKeyInput();
        var changed = !string.Equals(_configService.Config.Wallpaper.GeminiApiKey, key, StringComparison.Ordinal);
        _configService.Config.Wallpaper.GeminiApiKey = key;
        WpGeminiKeyBox.Password = key;
        WpGeminiKeyPlainBox.Text = key;
        if (changed || showSavedMessage)
        {
            _configService.Save();
        }

        if (showSavedMessage)
        {
            _statusOverrideText = string.IsNullOrWhiteSpace(key)
                ? "ℹ️ Đã xóa API Key — chuyển về chế độ Offline thông minh."
                : "✅ Đã lưu Gemini API Key cục bộ trong Data\\config.json!";
            UpdateAutoNameStatusText();
            _statusOverrideText = null;
        }
        else
        {
            _statusOverrideText = null;
            UpdateAutoNameStatusText();
        }
    }

    private void WpToggleKeyVisBtn_Click(object sender, RoutedEventArgs e)
    {
        _keyVisible = !_keyVisible;
        if (_keyVisible)
        {
            WpGeminiKeyPlainBox.Text = WpGeminiKeyBox.Password;
            WpGeminiKeyBox.Visibility = Visibility.Collapsed;
            WpGeminiKeyPlainBox.Visibility = Visibility.Visible;
            WpToggleKeyVisBtn.Content = "🙈";
        }
        else
        {
            WpGeminiKeyBox.Password = WpGeminiKeyPlainBox.Text;
            WpGeminiKeyPlainBox.Visibility = Visibility.Collapsed;
            WpGeminiKeyBox.Visibility = Visibility.Visible;
            WpToggleKeyVisBtn.Content = "👁";
        }
    }

    private void WpSaveKey_Click(object sender, RoutedEventArgs e) => SaveGeminiKey(showSavedMessage: true);

    private void WpGeminiKey_LostFocus(object sender, RoutedEventArgs e) => SaveGeminiKey(showSavedMessage: false);

    private void WpOpenAiStudio_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://aistudio.google.com/apikey") { UseShellExecute = true });
        }
        catch { }
    }

    private async void WpRenameAll_Click(object sender, RoutedEventArgs e)
    {
        if (_isBatchRenaming) return;
        SaveGeminiKey(showSavedMessage: false);

        var count = _configService.Config.Wallpaper.Gallery.Count;
        if (count == 0)
        {
            WpAutoNameStatusText.Text = "Danh sách hình nền đang trống.";
            return;
        }

        _isBatchRenaming = true;
        _statusOverrideText = null;
        WpRenameAllBtn.IsEnabled = false;
        WpAutoNameStatusText.Text = $"✨ Đang chuẩn bị đặt tên cho {count} hình nền...";

        try
        {
            var (total, aiCount, offlineCount, lastErr) = await _mainWindow.AutoNameAllWallpapersAsync(
                (done, tot, name) => Dispatcher.BeginInvoke(() =>
                {
                    WpAutoNameStatusText.Text = $"✨ Đang phân tích {done}/{tot}: {name}...";
                }));

            var reasonSuffix = lastErr switch
            {
                "invalid_key" => " • API Key không hợp lệ nên đã dùng Offline",
                "rate_limit" => " • Chạm giới hạn tốc độ Gemini nên một số ảnh dùng Offline",
                "filtered" => " • Một số ảnh được fallback sang Offline",
                "timeout" or "error" => " • Lỗi mạng tạm thời nên đã fallback Offline",
                _ => ""
            };

            _statusOverrideText = $"✅ Đã đặt tên {total}/{total} hình nền (Gemini AI: {aiCount}, Offline: {offlineCount}){reasonSuffix}";
        }
        catch (Exception ex)
        {
            _statusOverrideText = $"⚠️ Có lỗi khi đặt tên hàng loạt: {ex.Message}";
        }
        finally
        {
            _isBatchRenaming = false;
            WpRenameAllBtn.IsEnabled = _configService.Config.Wallpaper.Gallery.Count > 0;
            UpdateAutoNameStatusText();
            _statusOverrideText = null;
        }
    }
}
