using System.Windows.Threading;
using MyDesktopWife.Models;

namespace MyDesktopWife.Services;

public sealed class ReminderService : IDisposable
{
    private static readonly string[] WaterMessages =
    {
        "Chỉ huy ơi, nhớ uống một ngụm nước đi nhé~ 💧",
        "Nghỉ tay một chút rồi uống nước nào Chỉ huy! 💧",
        "Đừng mải làm việc quá mà quên uống nước đấy nhé Chỉ huy~ 💧",
        "Marian mang nước tới rồi đây! Chỉ huy uống chút cho tỉnh táo nhé 💧",
        "Chỉ huy có khát không? Nhớ giữ gìn sức khỏe và uống nước đều đặn nha 💧"
    };

    private readonly ConfigService _configService;
    private readonly DispatcherTimer _tickTimer;
    private DateTime _nextWaterReminderUtc;
    private int _lastCheckedMinuteKey = -1;

    public event Action<string, string>? WaterReminderTriggered;       // (title, message)
    public event Action<ScheduleItem>? ScheduleReminderTriggered;      // (schedule)

    public DateTime NextWaterReminderLocal => _nextWaterReminderUtc.ToLocalTime();

    public ReminderService(ConfigService configService)
    {
        _configService = configService;
        ResetWaterCountdown();

        _tickTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _tickTimer.Tick += OnTick;
        _tickTimer.Start();
    }

    public void ResetWaterCountdown()
    {
        var mins = Math.Clamp(_configService.Config.WaterIntervalMinutes, 1, 480);
        _nextWaterReminderUtc = DateTime.UtcNow.AddMinutes(mins);
    }

    public TimeSpan GetWaterRemaining()
    {
        var diff = _nextWaterReminderUtc - DateTime.UtcNow;
        return diff > TimeSpan.Zero ? diff : TimeSpan.Zero;
    }

    public void TriggerWaterNow()
    {
        var msg = WaterMessages[Random.Shared.Next(WaterMessages.Length)];
        ResetWaterCountdown();
        WaterReminderTriggered?.Invoke("Nhắc uống nước", msg);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var cfg = _configService.Config;

        // 1. Water reminder (independent timer, auto-resets, no confirmation needed)
        if (cfg.WaterReminderEnabled && DateTime.UtcNow >= _nextWaterReminderUtc)
        {
            TriggerWaterNow();
        }

        // 2. Schedule reminders (throttled to once per calendar minute)
        if (!cfg.ScheduleReminderEnabled) return;

        var now = DateTime.Now;
        int minuteKey = now.Year * 1000000 + now.DayOfYear * 10000 + now.Hour * 100 + now.Minute;
        if (minuteKey == _lastCheckedMinuteKey) return;
        _lastCheckedMinuteKey = minuteKey;

        var currentHm = now.ToString("HH:mm");
        var today = now.ToString("yyyy-MM-dd");
        var changed = false;

        foreach (var item in cfg.Schedules)
        {
            if (!item.Enabled || item.IsCompletedToday) continue;
            if (!string.Equals(item.Time?.Trim(), currentHm, StringComparison.Ordinal)) continue;
            if (string.Equals(item.LastTriggeredDate, today, StringComparison.Ordinal)) continue;

            item.LastTriggeredDate = today;
            if (!item.RepeatDaily)
            {
                item.Enabled = false;
            }
            changed = true;
            ScheduleReminderTriggered?.Invoke(item);
        }

        if (changed)
        {
            _configService.Save();
        }
    }

    public void Dispose()
    {
        _tickTimer.Stop();
    }
}
