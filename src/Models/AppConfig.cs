using System.Text.Json.Serialization;

namespace MyDesktopWife.Models;

public sealed class ScheduleItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Time { get; set; } = "09:00"; // HH:mm
    public string Title { get; set; } = "";
    public bool RepeatDaily { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public string? LastTriggeredDate { get; set; }
    public string? CompletedDate { get; set; }

    [JsonIgnore]
    public bool IsCompletedToday
    {
        get => string.Equals(CompletedDate, DateTime.Today.ToString("yyyy-MM-dd"), StringComparison.Ordinal);
        set => CompletedDate = value ? DateTime.Today.ToString("yyyy-MM-dd") : null;
    }

    [JsonIgnore]
    public string RepeatLabel => RepeatDaily ? "Hằng ngày" : "Một lần";
}

public sealed class AppConfig
{
    public string VoiceLanguage { get; set; } = "JP"; // "JP" or "EN"
    public double Volume { get; set; } = 0.75; // 0.0 - 1.0
    public bool Muted { get; set; } = false;

    public string Skin { get; set; } = "last_affection_cover";
    public double Scale { get; set; } = 0.72;
    public bool FlipHorizontal { get; set; } = false;
    public bool LockPosition { get; set; } = false;
    public bool AutoHideFullscreen { get; set; } = true;

    // Điều chỉnh ô thoại (Text Box)
    public double BubbleScale { get; set; } = 1.0;
    public double BubbleOffsetX { get; set; } = 78;
    public double BubbleOffsetY { get; set; } = 8;

    // Điều chỉnh Hitbox tương tác (tâm ở vùng bụng Marian; ngoài hitbox bấm xuyên 100%)
    public double HitboxScale { get; set; } = 0.35; // 0.20 - 0.85
    public double HitboxOffsetX { get; set; } = 0;  // -80 .. +80 px
    public double HitboxOffsetY { get; set; } = 0;  // -80 .. +80 px

    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }

    // Nhắc uống nước (riêng biệt, không cần bấm xác nhận đã uống)
    public bool WaterReminderEnabled { get; set; } = true;
    public int WaterIntervalMinutes { get; set; } = 20;

    // Bật / Tắt toàn bộ nhắc lịch trình
    public bool ScheduleReminderEnabled { get; set; } = true;

    // Tự động dọn sâu RAM (chu kỳ tùy chỉnh qua Windows Scheduled Task)
    public bool AutoCleanRamEnabled { get; set; } = false;
    public int AutoCleanRamIntervalMinutes { get; set; } = 20;   // 5..240 phút
    public int AutoCleanRamMinUsagePercent { get; set; } = 0;    // 0 = luôn dọn, hoặc 60/70/80/85%
    public bool AutoCleanRamSkipFullscreen { get; set; } = true;

    // 2 chế độ chạy song song, bật/tắt độc lập tùy ý
    public bool PetModeEnabled { get; set; } = true;
    public bool WallpaperModeEnabled { get; set; } = false;
    public WallpaperConfig Wallpaper { get; set; } = WallpaperConfig.CreateDefault();

    // Danh sách lịch trình
    public List<ScheduleItem> Schedules { get; set; } = new()
    {
        new ScheduleItem { Time = "09:00", Title = "Bắt đầu ngày mới nào Chỉ huy!", RepeatDaily = true, Enabled = true },
        new ScheduleItem { Time = "12:00", Title = "Đến giờ ăn trưa và nghỉ ngơi rồi!", RepeatDaily = true, Enabled = true },
        new ScheduleItem { Time = "23:00", Title = "Khuya rồi, chuẩn bị đi ngủ sớm nhé Chỉ huy~", RepeatDaily = true, Enabled = true },
    };
}

public sealed class WallpaperGalleryItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public string FileName { get; set; } = "";
    public bool IsVideo { get; set; } = false;
}

public sealed class MonitorWallpaperState
{
    public string DeviceName { get; set; } = "";
    public string GalleryItemId { get; set; } = ""; // empty = dark obsidian
}

public sealed class WallpaperConfig
{
    public int TargetFps { get; set; } = 30;               // 24, 30, or 60
    public bool AutoPauseWhenCovered { get; set; } = true;
    public bool DockDesktopIcons { get; set; } = true;
    public bool ClickDesktopOpensCarousel { get; set; } = true;
    public bool DynamicThemeEnabled { get; set; } = true;
    public string ClockStyle { get; set; } = "video";      // "video" | "outlined" | "clean"
    public bool ClockAlwaysOnTop { get; set; } = false;    // Toggle Normal (on wallpaper) vs Always-on-Top (Primary monitor)
    public double ClockOpacity { get; set; } = 0.68;       // 0.20 - 1.00
    public double ClockScale { get; set; } = 1.0;          // 0.60 - 1.50
    public double? ClockOverlayLeft { get; set; }          // Saved DIP left on Primary monitor (null = default top-right)
    public double? ClockOverlayTop { get; set; }           // Saved DIP top on Primary monitor (null = default top-right)
    public bool ShowClock { get; set; } = true;
    public bool ShowSchedule { get; set; } = true;
    public bool ShowVisualizer { get; set; } = true;
    public string VisualizerStyle { get; set; } = "mirror"; // "mirror" | "bars" | "wave"
    public double BackgroundDim { get; set; } = 0.14;      // 0.0 - 0.70
    public string ThemeAccentHex { get; set; } = "#E6A8C8";
    public string ThemeAccent2Hex { get; set; } = "#8AB4F8";
    public bool AutoNameWallpapers { get; set; } = true;
    public string GeminiApiKey { get; set; } = "";
    public List<string> DesktopIconOrder { get; set; } = new();
    public List<WallpaperGalleryItem> Gallery { get; set; } = new();
    public List<MonitorWallpaperState> Monitors { get; set; } = new();

    public MonitorWallpaperState GetOrCreateMonitorState(string? deviceName)
    {
        Monitors ??= new List<MonitorWallpaperState>();
        var key = string.IsNullOrWhiteSpace(deviceName)
            ? (System.Windows.Forms.Screen.PrimaryScreen?.DeviceName ?? @"\\.\DISPLAY1")
            : deviceName.Trim();
        var existing = Monitors.FirstOrDefault(m => string.Equals(m.DeviceName, key, StringComparison.OrdinalIgnoreCase));
        if (existing != null) return existing;
        var created = new MonitorWallpaperState { DeviceName = key, GalleryItemId = "" };
        Monitors.Add(created);
        return created;
    }

    public static WallpaperConfig CreateDefault() => new();
}

public static class MarianSkins
{
    public sealed record SkinInfo(string Id, string DisplayName, string FileName);

    public static readonly IReadOnlyList<SkinInfo> All = new List<SkinInfo>
    {
        new("last_affection_cover", "Marian: Last Affection — Váy cưới (Ngồi • Giữ chuột để bắn)", "last_affection_cover.png"),
        new("queen_cover", "Marian: Queen — Mặc định (Ngồi • Giữ chuột để bắn)", "queen_cover.png"),
        new("last_affection_fb", "Marian: Last Affection — Váy cưới (Đứng • Động như Lobby)", "last_affection_fb.png"),
        new("queen_fb", "Marian: Queen — Mặc định (Đứng • Động như Lobby)", "queen_fb.png"),
        new("guilty_bunny_fb", "Guilty: Mighty Bunny — Đứng (Bấm đổi tư thế & giữ nguyên)", "guilty_bunny_fb.png"),
        new("ade_agent_bunny_fb", "Ade: Agent Bunny — Thỏ Đặc Vụ (Đứng • Động như Lobby)", "ade_agent_bunny_fb.png"),
    };

    public static string GetCharacterId(string? id)
    {
        if (string.Equals(id, "guilty_bunny_fb", StringComparison.OrdinalIgnoreCase))
            return "guilty";
        if (string.Equals(id, "ade_agent_bunny_fb", StringComparison.OrdinalIgnoreCase))
            return "ade";
        return "marian";
    }

    public static string GetCharacterName(string? id)
    {
        return GetCharacterId(id) switch
        {
            "guilty" => "Guilty",
            "ade" => "Ade",
            _ => "Marian"
        };
    }

    public static SkinInfo GetOrDefault(string? id)
    {
        return All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];
    }
}
