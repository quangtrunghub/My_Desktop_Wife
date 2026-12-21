using System.Drawing;
using System.IO;
using System.Windows.Forms;
using MyDesktopWife.Models;

namespace MyDesktopWife.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _voiceMenu;
    private readonly ToolStripMenuItem _voiceJpItem;
    private readonly ToolStripMenuItem _voiceEnItem;
    private readonly ToolStripMenuItem _volumeLabelItem;
    private readonly ToolStripMenuItem _muteItem;
    private readonly ToolStripMenuItem _toggleVisibilityItem;

    public event Action? OpenManagerRequested;
    public event Action? ToggleVisibilityRequested;
    public event Action? TestWaterRequested;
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

        var menu = new ContextMenuStrip();

        var openItem = new ToolStripMenuItem("📅 Lịch trình & Cài đặt");
        openItem.Click += (_, _) => OpenManagerRequested?.Invoke();

        var waterItem = new ToolStripMenuItem("💧 Nhắc uống nước ngay");
        waterItem.Click += (_, _) => TestWaterRequested?.Invoke();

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

        _toggleVisibilityItem = new ToolStripMenuItem("👁️ Tạm ẩn Marian");
        _toggleVisibilityItem.Click += (_, _) => ToggleVisibilityRequested?.Invoke();

        var exitItem = new ToolStripMenuItem("❌ Thoát");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(openItem);
        menu.Items.Add(waterItem);
        menu.Items.Add(_voiceMenu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_toggleVisibilityItem);
        menu.Items.Add(exitItem);

        _notifyIcon.ContextMenuStrip = menu;
        _notifyIcon.DoubleClick += (_, _) => OpenManagerRequested?.Invoke();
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
        _toggleVisibilityItem.Text = isVisible ? "👁️ Tạm ẩn Marian" : "✨ Hiện Marian";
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
}
