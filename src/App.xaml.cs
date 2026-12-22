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
        DispatcherUnhandledException += (_, args) =>
        {
            LogError($"DispatcherUnhandledException: {args.Exception}");
            MessageBox.Show($"Lỗi: {args.Exception.Message}\n\nChi tiết đã lưu tại Data\\error.log", "MyDesktopWife", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
            Shutdown();
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            LogError($"UnhandledException: {args.ExceptionObject}");
        };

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

    protected override void OnExit(ExitEventArgs e)
    {
        _mainWindow?.DisposeWindows();
        _reminderService?.Dispose();
        _voiceService?.Dispose();
        _trayService?.Dispose();
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
