using System.IO;
using System.Runtime.InteropServices;

namespace MyDesktopWife.Services;

/// <summary>
/// Manages the Windows Start Menu quick-launch shortcut hotkey (e.g. Ctrl+Alt+M)
/// using late-bound WScript.Shell COM so Windows Explorer can launch MyDesktopWife
/// even when the app is not currently running, while avoiding duplicate hotkey owners
/// on the Desktop shortcut.
/// </summary>
public static class ShortcutService
{
    public const string DefaultQuickLaunchHotkey = "Ctrl+Alt+M";
    private const string StartMenuShortcutName = "MyDesktopWife.lnk";
    private const string DesktopShortcutName = "My Desktop Wife.lnk";

    public static void EnsureQuickLaunchHotkey(string hotkey = DefaultQuickLaunchHotkey)
    {
        if (string.IsNullOrWhiteSpace(hotkey)) return;

        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                var fallback = Path.Combine(AppContext.BaseDirectory, "MyDesktopWife.exe");
                if (!File.Exists(fallback)) return;
                exePath = fallback;
            }

            var workDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
            var icoPath = Path.Combine(workDir, "Assets", "Images", "marian_app.ico");
            var iconLocation = File.Exists(icoPath) ? $"{icoPath},0" : $"{exePath},0";
            var description = $"MyDesktopWife ({hotkey})";

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;

            object? shell = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                if (shell == null) return;

                // 1. Ensure Start Menu shortcut owns the quick-launch hotkey unambiguously
                var programsDir = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                if (!string.IsNullOrWhiteSpace(programsDir))
                {
                    Directory.CreateDirectory(programsDir);
                    var startMenuLnk = Path.Combine(programsDir, StartMenuShortcutName);
                    EnsureShortcut(shell, startMenuLnk, exePath, workDir, iconLocation, hotkey, description);
                }

                // 2. Clear any conflicting hotkey on the Desktop shortcut if it exists
                var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!string.IsNullOrWhiteSpace(desktopDir))
                {
                    var desktopLnk = Path.Combine(desktopDir, DesktopShortcutName);
                    if (File.Exists(desktopLnk))
                    {
                        ClearShortcutHotkeyIfSet(shell, desktopLnk);
                    }
                }
            }
            finally
            {
                if (shell != null && Marshal.IsComObject(shell))
                {
                    try { Marshal.FinalReleaseComObject(shell); } catch { }
                }
            }
        }
        catch
        {
            // Shortcut registration is best-effort and must never break app startup
        }
    }

    private static void EnsureShortcut(
        object shell,
        string lnkPath,
        string exePath,
        string workDir,
        string iconLocation,
        string hotkey,
        string description)
    {
        object? shortcut = null;
        try
        {
            dynamic wsh = shell;
            shortcut = wsh.CreateShortcut(lnkPath);
            dynamic s = shortcut;

            string curTarget = (string?)s.TargetPath ?? string.Empty;
            string curWorkDir = (string?)s.WorkingDirectory ?? string.Empty;
            string curHotkey = (string?)s.Hotkey ?? string.Empty;
            string curIcon = (string?)s.IconLocation ?? string.Empty;
            string curDesc = (string?)s.Description ?? string.Empty;

            bool alreadyMatches =
                File.Exists(lnkPath)
                && string.Equals(curTarget, exePath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(curWorkDir, workDir, StringComparison.OrdinalIgnoreCase)
                && HotkeyEquals(curHotkey, hotkey)
                && string.Equals(curIcon, iconLocation, StringComparison.OrdinalIgnoreCase)
                && string.Equals(curDesc, description, StringComparison.Ordinal);

            if (alreadyMatches) return;

            s.TargetPath = exePath;
            s.WorkingDirectory = workDir;
            s.IconLocation = iconLocation;
            s.Hotkey = hotkey;
            s.Description = description;
            s.Save();
        }
        finally
        {
            if (shortcut != null && Marshal.IsComObject(shortcut))
            {
                try { Marshal.FinalReleaseComObject(shortcut); } catch { }
            }
        }
    }

    private static bool HotkeyEquals(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        static string Normalize(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            var parts = s.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Array.Sort(parts, StringComparer.OrdinalIgnoreCase);
            return string.Join("+", parts);
        }
        return string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
    }

    private static void ClearShortcutHotkeyIfSet(object shell, string lnkPath)
    {
        object? shortcut = null;
        try
        {
            dynamic wsh = shell;
            shortcut = wsh.CreateShortcut(lnkPath);
            dynamic s = shortcut;

            string curHotkey = (string?)s.Hotkey ?? string.Empty;
            if (string.IsNullOrWhiteSpace(curHotkey)) return;

            s.Hotkey = string.Empty;
            s.Save();
        }
        finally
        {
            if (shortcut != null && Marshal.IsComObject(shortcut))
            {
                try { Marshal.FinalReleaseComObject(shortcut); } catch { }
            }
        }
    }
}
