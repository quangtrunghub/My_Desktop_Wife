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
        _uiTimer.Tick += (_, _) => UpdateWaterCountdownText();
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

            // Water
            WaterEnabledCheck.IsChecked = cfg.WaterReminderEnabled;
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

        ScheduleTitleBox.Clear();
        RefreshScheduleList();
    }

    private void DeleteScheduleItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is ScheduleItem item)
        {
            _configService.Config.Schedules.RemoveAll(s => s.Id == item.Id);
            _configService.Save();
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
    }

    // --- Water Handlers ---
    private void WaterSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncing) return;
        _configService.Config.WaterReminderEnabled = WaterEnabledCheck.IsChecked == true;
        _configService.Save();
        if (_configService.Config.WaterReminderEnabled)
            _reminderService.ResetWaterCountdown();
        UpdateWaterCountdownText();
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
        var cat = VoiceService.GetChatCategoryForSkin(_configService.Config.Skin);
        _voiceService.PlayRandom(cat, _configService.Config);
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
}
