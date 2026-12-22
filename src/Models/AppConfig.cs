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

    // Danh sách lịch trình
    public List<ScheduleItem> Schedules { get; set; } = new()
    {
        new ScheduleItem { Time = "09:00", Title = "Bắt đầu ngày mới nào Chỉ huy!", RepeatDaily = true, Enabled = true },
        new ScheduleItem { Time = "12:00", Title = "Đến giờ ăn trưa và nghỉ ngơi rồi!", RepeatDaily = true, Enabled = true },
        new ScheduleItem { Time = "23:00", Title = "Khuya rồi, chuẩn bị đi ngủ sớm nhé Chỉ huy~", RepeatDaily = true, Enabled = true },
    };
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
    };

    public static string GetCharacterName(string? id)
    {
        if (string.Equals(id, "guilty_bunny_fb", StringComparison.OrdinalIgnoreCase))
            return "Guilty";
        return "Marian";
    }

    public static SkinInfo GetOrDefault(string? id)
    {
        return All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];
    }
}
