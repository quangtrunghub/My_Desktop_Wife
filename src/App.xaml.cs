using System.IO;
using System.Threading;
using System.Windows;
using MyDesktopWife.Services;

namespace MyDesktopWife;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private ConfigService? _configService;
    private VoiceService? _voiceService;
    private ReminderService? _reminderService;
    private TrayIconService? _trayService;
    private MainWindow? _mainWindow;

    private static void LogError(string msg)
    {
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "Data");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}{Environment.NewLine}");
        }
        catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Any(a => string.Equals(a, "--restore-icons", StringComparison.OrdinalIgnoreCase)))
        {
            DesktopIconService.RestoreNativeDesktopIcons(force: true);
            Shutdown(0);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--install-ram-task", StringComparison.OrdinalIgnoreCase)))
        {
            int mins = 20;
            int idx = Array.FindIndex(e.Args, a => string.Equals(a, "--install-ram-task", StringComparison.OrdinalIgnoreCase));
            if (idx >= 0 && idx + 1 < e.Args.Length && int.TryParse(e.Args[idx + 1], out var parsed))
                mins = parsed;
            bool ok = MemoryCleanerService.InstallOrUpdateScheduledTaskElevatedCore(mins);
            Shutdown(ok ? 0 : 1);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--remove-ram-task", StringComparison.OrdinalIgnoreCase)))
        {
            bool ok = MemoryCleanerService.RemoveScheduledTaskElevatedCore();
            Shutdown(ok ? 0 : 1);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--clean-ram", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                bool hasForceArg = e.Args.Any(a => string.Equals(a, "--force", StringComparison.OrdinalIgnoreCase));
                bool force = hasForceArg || MemoryCleanerService.ConsumeForceFlag();
                var cfgSvc = new ConfigService();
                var cfg = cfgSvc.Config;
                MemoryCleanerService.ExecuteDeepClean(
                    skipFullscreen: !force && cfg.AutoCleanRamSkipFullscreen,
                    minUsagePercent: force ? 0 : cfg.AutoCleanRamMinUsagePercent);
            }
            catch { }
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            DesktopIconService.RestoreNativeDesktopIconsIfHidden();
            LogError($"DispatcherUnhandledException: {args.Exception}");
            MessageBox.Show($"Lỗi: {args.Exception.Message}\n\nChi tiết đã lưu tại Data\\error.log", "MyDesktopWife", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
            Shutdown();
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            DesktopIconService.RestoreNativeDesktopIconsIfHidden();
            LogError($"UnhandledException: {args.ExceptionObject}");
        };

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            DesktopIconService.RestoreNativeDesktopIconsIfHidden();
        };

        SessionEnding += OnSessionEnding;
        Microsoft.Win32.SystemEvents.SessionEnding += SystemEvents_SessionEnding;

        try
        {
            base.OnStartup(e);

            _singleInstanceMutex = new Mutex(true, "MyDesktopWife_SingleInstance_Mutex", out var createdNew);
            if (!createdNew)
            {
                MessageBox.Show("MyDesktopWife đang chạy ngầm rồi nhé Chỉ huy! Hãy kiểm tra khay hệ thống (góc dưới bên phải).",
                    "MyDesktopWife", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            _configService = new ConfigService();
            if (DesktopIconService.HasHiddenMarkerFile()
                && !(_configService.Config.WallpaperModeEnabled && _configService.Config.Wallpaper.DockDesktopIcons))
            {
                DesktopIconService.RestoreNativeDesktopIcons(force: true);
            }
            _voiceService = new VoiceService();
            _reminderService = new ReminderService(_configService);
            _trayService = new TrayIconService();

            _mainWindow = new MainWindow(_configService, _voiceService, _reminderService, _trayService);
            _mainWindow.StartApp();
        }
        catch (Exception ex)
        {
            LogError($"Startup exception: {ex}");
            MessageBox.Show($"Không thể khởi động MyDesktopWife:\n{ex.Message}", "MyDesktopWife", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    private void OnSessionEnding(object? sender, SessionEndingCancelEventArgs e)
    {
        _mainWindow?.PrepareForExit();
        DesktopIconService.RestoreNativeDesktopIcons(force: true);
    }

    private void SystemEvents_SessionEnding(object? sender, Microsoft.Win32.SessionEndingEventArgs e)
    {
        _mainWindow?.PrepareForExit();
        DesktopIconService.RestoreNativeDesktopIcons(force: true);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SessionEnding -= OnSessionEnding;
        Microsoft.Win32.SystemEvents.SessionEnding -= SystemEvents_SessionEnding;
        _mainWindow?.PrepareForExit();
        DesktopIconService.RestoreNativeDesktopIcons(force: true);
        _reminderService?.Dispose();
        _voiceService?.Dispose();
        _trayService?.Dispose();
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
