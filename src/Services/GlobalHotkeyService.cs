using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace MyDesktopWife.Services;

/// <summary>
/// Registers system-wide Win32 hotkeys on the host window HWND:
/// - Ctrl+Alt+M: Open / toggle Settings window
/// - Ctrl+Alt+W: Toggle Wallpaper Carousel on cursor monitor
/// - Ctrl+Alt+P: Toggle Desktop Pet visibility
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;

    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_NOREPEAT = 0x4000;

    private const uint VK_M = 0x4D;
    private const uint VK_W = 0x57;
    private const uint VK_P = 0x50;

    private const int IdMain = 9001;
    private const int IdCarousel = 9002;
    private const int IdPet = 9003;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly IntPtr _hwnd;
    private readonly HwndSource? _source;
    private bool _disposed;

    public bool IsMainHotkeyRegistered { get; }
    public bool IsCarouselHotkeyRegistered { get; }
    public bool IsPetHotkeyRegistered { get; }

    public event Action? OpenOrToggleSettingsRequested;
    public event Action? ToggleCarouselRequested;
    public event Action? TogglePetRequested;

    public GlobalHotkeyService(IntPtr hwnd)
    {
        _hwnd = hwnd;
        _source = HwndSource.FromHwnd(hwnd);
        if (_source == null) return;

        _source.AddHook(WndProc);

        const uint mods = MOD_CONTROL | MOD_ALT | MOD_NOREPEAT;
        IsMainHotkeyRegistered = RegisterHotKey(_hwnd, IdMain, mods, VK_M);
        IsCarouselHotkeyRegistered = RegisterHotKey(_hwnd, IdCarousel, mods, VK_W);
        IsPetHotkeyRegistered = RegisterHotKey(_hwnd, IdPet, mods, VK_P);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            switch (wParam.ToInt32())
            {
                case IdMain:
                    OpenOrToggleSettingsRequested?.Invoke();
                    handled = true;
                    break;
                case IdCarousel:
                    ToggleCarouselRequested?.Invoke();
                    handled = true;
                    break;
                case IdPet:
                    TogglePetRequested?.Invoke();
                    handled = true;
                    break;
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_source != null)
        {
            try { _source.RemoveHook(WndProc); } catch { }
        }

        if (_hwnd != IntPtr.Zero)
        {
            if (IsMainHotkeyRegistered)
            {
                try { UnregisterHotKey(_hwnd, IdMain); } catch { }
            }
            if (IsCarouselHotkeyRegistered)
            {
                try { UnregisterHotKey(_hwnd, IdCarousel); } catch { }
            }
            if (IsPetHotkeyRegistered)
            {
                try { UnregisterHotKey(_hwnd, IdPet); } catch { }
            }
        }
    }
}
