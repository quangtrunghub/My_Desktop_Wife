using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using MyDesktopWife.Models;

namespace MyDesktopWife.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly DarkModernMenuRenderer _renderer;
    private readonly ToolStripMenuItem _voiceMenu;
    private readonly ToolStripMenuItem _voiceJpItem;
    private readonly ToolStripMenuItem _voiceEnItem;
    private readonly ToolStripMenuItem _volumeLabelItem;
    private readonly ToolStripMenuItem _muteItem;
    private readonly ToolStripMenuItem _petModeItem;
    private readonly ToolStripMenuItem _wallpaperModeItem;
    private readonly ToolStripMenuItem _clockOnTopItem;
    private readonly ToolStripMenuItem _scheduleToggleItem;
    private readonly ToolStripMenuItem _waterToggleItem;
    private readonly ToolStripMenuItem _vizStyleMenu;
    private readonly ToolStripMenuItem _vizMirrorItem;
    private readonly ToolStripMenuItem _vizBarsItem;
    private readonly ToolStripMenuItem _vizWaveItem;
    private readonly ToolStripMenuItem _carouselItem;

    public event Action? OpenManagerRequested;
    public event Action? TogglePetModeRequested;
    public event Action? ToggleWallpaperModeRequested;
    public event Action? ToggleClockAlwaysOnTopRequested;
    public event Action? ToggleScheduleEnabledRequested;
    public event Action? ToggleWaterEnabledRequested;
    public event Action<string>? VisualizerStyleSelected;
    public event Action<string?>? OpenCarouselRequested;
    public event Action? TestWaterRequested;
    public event Action? CleanRamNowRequested;
    public event Action<string>? VoiceLanguageSelected;
    public event Action<double>? VolumeStepRequested;
    public event Action? ToggleMuteRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _notifyIcon = new NotifyIcon
        {
            Text = "MyDesktopWife",
            Icon = LoadTrayIcon(),
            Visible = true
        };

        _renderer = new DarkModernMenuRenderer(Color.FromArgb(230, 168, 200));
        _menu = new ContextMenuStrip
        {
            Renderer = _renderer,
            ShowImageMargin = true,
            ShowCheckMargin = false,
            BackColor = Color.FromArgb(16, 19, 32),
            ForeColor = Color.FromArgb(242, 245, 252),
            Font = new Font("Segoe UI", 9.5f),
            Padding = new Padding(4, 6, 4, 6)
        };

        var openItem = new ToolStripMenuItem("📅 Lịch trình & Cài đặt");
        openItem.Click += (_, _) => OpenManagerRequested?.Invoke();

        var waterItem = new ToolStripMenuItem("💧 Nhắc uống nước ngay");
        waterItem.Click += (_, _) => TestWaterRequested?.Invoke();

        var cleanRamItem = new ToolStripMenuItem("🧹 Dọn sâu RAM ngay");
        cleanRamItem.Click += (_, _) => CleanRamNowRequested?.Invoke();

        _voiceMenu = new ToolStripMenuItem("🎙️ Giọng nói & Âm lượng");
        _voiceJpItem = new ToolStripMenuItem("🇯🇵 Tiếng Nhật (JP)");
        _voiceJpItem.Click += (_, _) => VoiceLanguageSelected?.Invoke("JP");
        _voiceEnItem = new ToolStripMenuItem("🇺🇸 Tiếng Anh (EN)");
        _voiceEnItem.Click += (_, _) => VoiceLanguageSelected?.Invoke("EN");

        _volumeLabelItem = new ToolStripMenuItem("Âm lượng hiện tại: 75%") { Enabled = false };
        var volUpItem = new ToolStripMenuItem("🔊 Tăng âm lượng (+10%)");
        volUpItem.Click += (_, _) => VolumeStepRequested?.Invoke(0.10);
        var volDownItem = new ToolStripMenuItem("🔉 Giảm âm lượng (-10%)");
        volDownItem.Click += (_, _) => VolumeStepRequested?.Invoke(-0.10);
        _muteItem = new ToolStripMenuItem("🔇 Tắt tiếng");
        _muteItem.Click += (_, _) => ToggleMuteRequested?.Invoke();

        _voiceMenu.DropDownItems.Add(_voiceJpItem);
        _voiceMenu.DropDownItems.Add(_voiceEnItem);
        _voiceMenu.DropDownItems.Add(new ToolStripSeparator());
        _voiceMenu.DropDownItems.Add(_volumeLabelItem);
        _voiceMenu.DropDownItems.Add(volUpItem);
        _voiceMenu.DropDownItems.Add(volDownItem);
        _voiceMenu.DropDownItems.Add(_muteItem);

        _petModeItem = new ToolStripMenuItem("🐾 Chế độ Pet nổi");
        _petModeItem.Click += (_, _) => TogglePetModeRequested?.Invoke();

        _wallpaperModeItem = new ToolStripMenuItem("🖼️ Chế độ Hình nền động");
        _wallpaperModeItem.Click += (_, _) => ToggleWallpaperModeRequested?.Invoke();

        _clockOnTopItem = new ToolStripMenuItem("📌 Đồng hồ luôn nổi (Màn chính)");
        _clockOnTopItem.Click += (_, _) => ToggleClockAlwaysOnTopRequested?.Invoke();

        _scheduleToggleItem = new ToolStripMenuItem("📅 Nhắc lịch trình");
        _scheduleToggleItem.Click += (_, _) => ToggleScheduleEnabledRequested?.Invoke();

        _waterToggleItem = new ToolStripMenuItem("💧 Nhắc uống nước");
        _waterToggleItem.Click += (_, _) => ToggleWaterEnabledRequested?.Invoke();

        _vizStyleMenu = new ToolStripMenuItem("🎵 Kiểu sóng nhạc");
        _vizMirrorItem = new ToolStripMenuItem("🦋 Đối xứng từ giữa");
        _vizMirrorItem.Click += (_, _) => VisualizerStyleSelected?.Invoke("mirror");
        _vizBarsItem = new ToolStripMenuItem("📊 Cava chuẩn (Trái → Phải)");
        _vizBarsItem.Click += (_, _) => VisualizerStyleSelected?.Invoke("bars");
        _vizWaveItem = new ToolStripMenuItem("🌊 Sóng cong mượt (Lofi Wave)");
        _vizWaveItem.Click += (_, _) => VisualizerStyleSelected?.Invoke("wave");
        _vizStyleMenu.DropDownItems.Add(_vizMirrorItem);
        _vizStyleMenu.DropDownItems.Add(_vizBarsItem);
        _vizStyleMenu.DropDownItems.Add(_vizWaveItem);

        _carouselItem = new ToolStripMenuItem("🎠 Chọn Hình Nền (Carousel)");
        _carouselItem.Click += (_, _) =>
        {
            if (_carouselItem.DropDownItems.Count == 0)
                OpenCarouselRequested?.Invoke(null);
        };

        var exitItem = new ToolStripMenuItem("❌ Thoát");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.Add(openItem);
        _menu.Items.Add(waterItem);
        _menu.Items.Add(cleanRamItem);
        _menu.Items.Add(_voiceMenu);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_petModeItem);
        _menu.Items.Add(_wallpaperModeItem);
        _menu.Items.Add(_clockOnTopItem);
        _menu.Items.Add(_scheduleToggleItem);
        _menu.Items.Add(_waterToggleItem);
        _menu.Items.Add(_vizStyleMenu);
        _menu.Items.Add(_carouselItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        StyleMenuTree(_menu);

        _notifyIcon.ContextMenuStrip = _menu;
        _notifyIcon.DoubleClick += (_, _) => OpenManagerRequested?.Invoke();
    }

    public void ApplyAccentColor(Color accent)
    {
        _renderer.SetAccent(accent);
        _menu.Invalidate();
    }

    private static void StyleMenuTree(ToolStrip strip)
    {
        strip.BackColor = Color.FromArgb(16, 19, 32);
        strip.ForeColor = Color.FromArgb(242, 245, 252);
        foreach (ToolStripItem item in strip.Items)
        {
            item.ForeColor = item.Enabled ? Color.FromArgb(242, 245, 252) : Color.FromArgb(132, 142, 168);
            item.Padding = new Padding(4, 3, 8, 3);
            if (item is ToolStripDropDownItem dd && dd.HasDropDown)
            {
                dd.DropDown.BackColor = Color.FromArgb(16, 19, 32);
                dd.DropDown.ForeColor = Color.FromArgb(242, 245, 252);
                dd.DropDown.Padding = new Padding(4, 6, 4, 6);
                StyleMenuTree(dd.DropDown);
            }
        }
    }

    public void UpdateState(AppConfig config, bool isVisible)
    {
        var isJp = !string.Equals(config.VoiceLanguage, "EN", StringComparison.OrdinalIgnoreCase);
        var volPct = (int)Math.Round(config.Volume * 100);
        _voiceJpItem.Checked = isJp;
        _voiceEnItem.Checked = !isJp;
        _muteItem.Checked = config.Muted;
        _volumeLabelItem.Text = config.Muted ? "Âm lượng: Đang tắt tiếng" : $"Âm lượng hiện tại: {volPct}%";
        _voiceMenu.Text = config.Muted
            ? $"🎙️ Giọng {config.VoiceLanguage} (Tắt tiếng)"
            : $"🎙️ Giọng {config.VoiceLanguage} ({volPct}%)";
        _petModeItem.Checked = config.PetModeEnabled && isVisible;
        _petModeItem.Text = (config.PetModeEnabled && isVisible) ? "🐾 Chế độ Pet nổi (Đang bật)" : "🐾 Chế độ Pet nổi (Đang tắt)";
        _wallpaperModeItem.Checked = config.WallpaperModeEnabled;
        _wallpaperModeItem.Text = config.WallpaperModeEnabled ? "🖼️ Chế độ Hình nền động (Đang bật)" : "🖼️ Chế độ Hình nền động (Đang tắt)";
        bool clkTop = config.Wallpaper.ShowClock && config.Wallpaper.ClockAlwaysOnTop;
        _clockOnTopItem.Checked = clkTop;
        _clockOnTopItem.Text = clkTop ? "📌 Đồng hồ luôn nổi (Đang bật)" : "📌 Đồng hồ luôn nổi (Màn chính)";
        _scheduleToggleItem.Checked = config.ScheduleReminderEnabled;
        _scheduleToggleItem.Text = config.ScheduleReminderEnabled ? "📅 Nhắc lịch trình (Đang bật)" : "📅 Nhắc lịch trình (Đang tắt)";
        _waterToggleItem.Checked = config.WaterReminderEnabled;
        _waterToggleItem.Text = config.WaterReminderEnabled ? "💧 Nhắc uống nước (Đang bật)" : "💧 Nhắc uống nước (Đang tắt)";

        var vizStyle = (config.Wallpaper.VisualizerStyle ?? "mirror").ToLowerInvariant();
        _vizMirrorItem.Checked = vizStyle is not ("bars" or "wave");
        _vizBarsItem.Checked = vizStyle == "bars";
        _vizWaveItem.Checked = vizStyle == "wave";

        // Rebuild per-monitor carousel submenu whenever 2+ monitors are connected
        _carouselItem.DropDownItems.Clear();
        var screens = Screen.AllScreens;
        if (screens.Length >= 2)
        {
            for (int i = 0; i < screens.Length; i++)
            {
                var s = screens[i];
                var dev = s.DeviceName;
                var label = $"🖥️ Màn hình {i + 1}: {s.Bounds.Width}×{s.Bounds.Height}{(s.Primary ? " (Chính)" : " (Rời)")}";

                var carSub = new ToolStripMenuItem(label);
                carSub.Click += (_, _) => OpenCarouselRequested?.Invoke(dev);
                _carouselItem.DropDownItems.Add(carSub);
            }
        }
        StyleMenuTree(_menu);
    }

    private static Icon LoadTrayIcon()
    {
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Images", "marian_app.ico");
            if (File.Exists(icoPath))
            {
                return new Icon(icoPath);
            }
        }
        catch { }

        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }

    private sealed class DarkModernMenuRenderer : ToolStripProfessionalRenderer
    {
        private Color _accent;

        public DarkModernMenuRenderer(Color accent) : base(new DarkColorTable(accent))
        {
            _accent = accent;
            RoundedEdges = true;
        }

        public void SetAccent(Color accent)
        {
            _accent = accent;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, e.ToolStrip.Width, e.ToolStrip.Height);
            using var bg = new SolidBrush(Color.FromArgb(16, 19, 32));
            g.FillRectangle(bg, rect);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            using var pen = new Pen(Color.FromArgb(130, _accent.R, _accent.G, _accent.B), 1f);
            g.DrawRectangle(pen, rect);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            // Keep clean uniform dark background without jarring bright left gutter
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            using var path = RoundedRect(r, 6);
            using var fill = new SolidBrush(Color.FromArgb(48, _accent.R, _accent.G, _accent.B));
            using var pen = new Pen(Color.FromArgb(145, _accent.R, _accent.G, _accent.B), 1f);
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(e.ImageRectangle.X + 2, e.ImageRectangle.Y + 2, 14, 14);
            using var path = RoundedRect(r, 4);
            using var fill = new SolidBrush(_accent);
            g.FillPath(fill, path);
            using var pen = new Pen(Color.FromArgb(14, 16, 28), 2f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            g.DrawLines(pen, new[]
            {
                new Point(r.X + 3, r.Y + 7),
                new Point(r.X + 6, r.Y + 10),
                new Point(r.X + 11, r.Y + 4)
            });
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            var g = e.Graphics;
            int y = e.Item.Height / 2;
            using var pen = new Pen(Color.FromArgb(38, 255, 255, 255), 1f);
            g.DrawLine(pen, 10, y, e.Item.Width - 10, y);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Selected == true ? Color.White : Color.FromArgb(160, 174, 204);
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled
                ? Color.FromArgb(132, 142, 168)
                : (e.Item.Selected ? Color.White : Color.FromArgb(242, 245, 252));
            base.OnRenderItemText(e);
        }

        private static GraphicsPath RoundedRect(Rectangle b, int r)
        {
            int d = r * 2;
            var p = new GraphicsPath();
            p.AddArc(b.X, b.Y, d, d, 180, 90);
            p.AddArc(b.Right - d, b.Y, d, d, 270, 90);
            p.AddArc(b.Right - d, b.Bottom - d, d, d, 0, 90);
            p.AddArc(b.X, b.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    private sealed class DarkColorTable : ProfessionalColorTable
    {
        private readonly Color _accent;
        public DarkColorTable(Color accent) { _accent = accent; }
        public override Color ToolStripDropDownBackground => Color.FromArgb(16, 19, 32);
        public override Color ImageMarginGradientBegin => Color.FromArgb(16, 19, 32);
        public override Color ImageMarginGradientMiddle => Color.FromArgb(16, 19, 32);
        public override Color ImageMarginGradientEnd => Color.FromArgb(16, 19, 32);
        public override Color MenuBorder => Color.FromArgb(130, _accent.R, _accent.G, _accent.B);
        public override Color MenuItemBorder => _accent;
        public override Color MenuItemSelected => Color.FromArgb(48, _accent.R, _accent.G, _accent.B);
        public override Color SeparatorDark => Color.FromArgb(38, 255, 255, 255);
    }
}
