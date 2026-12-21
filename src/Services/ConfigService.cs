using System.IO;
using System.Text.Json;
using MyDesktopWife.Models;

namespace MyDesktopWife.Services;

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _configPath;
    public AppConfig Config { get; private set; }

    public ConfigService()
    {
        var dataDir = Path.Combine(AppContext.BaseDirectory, "Data");
        Directory.CreateDirectory(dataDir);
        _configPath = Path.Combine(dataDir, "config.json");
        Config = Load();
    }

    private AppConfig Load()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var json = File.ReadAllText(_configPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (cfg != null)
                {
                    cfg.Schedules ??= new List<ScheduleItem>();
                    cfg.WaterIntervalMinutes = Math.Clamp(cfg.WaterIntervalMinutes, 1, 480);
                    cfg.Scale = Math.Clamp(cfg.Scale, 0.35, 1.8);
                    cfg.BubbleScale = Math.Clamp(cfg.BubbleScale <= 0 ? 1.0 : cfg.BubbleScale, 0.6, 1.6);
                    cfg.BubbleOffsetX = Math.Clamp(cfg.BubbleOffsetX, -60, 220);
                    cfg.BubbleOffsetY = Math.Clamp(cfg.BubbleOffsetY, -20, 180);
                    cfg.Volume = Math.Clamp(cfg.Volume, 0.0, 1.0);
                    cfg.VoiceLanguage = string.Equals(cfg.VoiceLanguage, "EN", StringComparison.OrdinalIgnoreCase) ? "EN" : "JP";
                    return cfg;
                }
            }
        }
        catch
        {
            // Fall back to default config if file is corrupted
        }

        var defaultCfg = new AppConfig();
        Save(defaultCfg);
        return defaultCfg;
    }

    public void Save(AppConfig? config = null)
    {
        if (config != null) Config = config;
        try
        {
            var json = JsonSerializer.Serialize(Config, JsonOptions);
            File.WriteAllText(_configPath, json);
        }
        catch
        {
            // Ignore transient IO failures
        }
    }
}
