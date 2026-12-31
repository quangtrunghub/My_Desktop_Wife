using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace MyDesktopWife.Services;

public sealed class DesktopIconItem : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isDragging;

    public required string DisplayName { get; init; }
    public required string TargetPath { get; init; }
    public bool IsRecycleBin { get; init; }
    public BitmapSource? Icon { get; init; }

    public string OrderKey => IsRecycleBin ? "shell:RecycleBinFolder" : TargetPath.Trim();

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public bool IsDragging
    {
        get => _isDragging;
        set
        {
            if (_isDragging == value) return;
            _isDragging = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsDragging)));
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// Safely hides/restores native Windows desktop icons (SysListView32 inside SHELLDLL_DefView)
/// without modifying the registry or moving any files, and loads crisp high-res Windows shell
/// icons for User Desktop, Public Desktop, and Recycle Bin.
/// </summary>
public sealed class DesktopIconService : IDisposable
{
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;
    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const uint SHGFI_SYSICONINDEX = 0x000004000;
    private const uint SHGSI_ICON = 0x000000100;
    private const uint SHGSI_LARGEICON = 0x000000000;
    private const uint SIID_RECYCLER = 31;
    private const uint SIID_RECYCLERFULL = 32;
    private const int SHIL_EXTRALARGE = 0x2; // 48x48 crisp shell icons!
    private const int ILD_TRANSPARENT = 0x00000001;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHSTOCKICONINFO
    {
        public uint cbSize;
        public IntPtr hIcon;
        public int iSysImageIndex;
        public int iIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szPath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [ComImport]
    [Guid("46EB5926-582E-4017-9FDF-E8998DAA0950")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageList
    {
        int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
        int ReplaceIcon(int i, IntPtr hicon, ref int pi);
        int SetOverlayImage(int iImage, int iOverlay);
        int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
        int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
        int Draw(IntPtr pimldp);
        int Remove(int i);
        int GetIcon(int i, int flags, out IntPtr picon);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

    [DllImport("user32.dll")]
    private static extern bool UpdateWindow(IntPtr hWnd);

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint RDW_INVALIDATE = 0x0001;
    private const uint RDW_ERASE = 0x0004;
    private const uint RDW_UPDATENOW = 0x0100;
    private const uint RDW_FRAME = 0x0400;
    private const uint RDW_ALLCHILDREN = 0x0080;

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("shell32.dll")]
    private static extern int SHGetImageList(int iImageList, ref Guid riid, out IImageList ppv);

    [DllImport("shell32.dll")]
    private static extern int SHGetStockIconInfo(uint siid, uint uFlags, ref SHSTOCKICONINFO psii);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    private static readonly string HiddenMarkerPath =
        Path.Combine(AppContext.BaseDirectory, "Data", "desktop_icons_hidden.flag");

    private static bool _nativeIconsHiddenByUs;
    private static IntPtr _cachedLvHwnd;
    private readonly List<FileSystemWatcher> _watchers = new();
    private CancellationTokenSource? _debounceCts;

    public event Action? DesktopFilesChanged;

    public static bool HasHiddenMarkerFile()
    {
        try { return File.Exists(HiddenMarkerPath); }
        catch { return false; }
    }

    private static void WriteHiddenMarkerFile()
    {
        try
        {
            var dir = Path.GetDirectoryName(HiddenMarkerPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(HiddenMarkerPath, DateTime.UtcNow.ToString("O"));
        }
        catch { }
    }

    private static void DeleteHiddenMarkerFile()
    {
        try
        {
            if (File.Exists(HiddenMarkerPath)) File.Delete(HiddenMarkerPath);
        }
        catch { }
    }

    public static bool IsUserDesktopIconsEnabledInRegistry()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", writable: false);
            var val = key?.GetValue("HideIcons");
            if (val is int hideInt) return hideInt != 1;
            if (val is long hideLong) return hideLong != 1L;
            return true;
        }
        catch
        {
            return true;
        }
    }

    public DesktopIconService()
    {
        SetupWatchers();
    }

    private void SetupWatchers()
    {
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        };

        foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            try
            {
                var fsw = new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    EnableRaisingEvents = true
                };
                fsw.Created += OnFsChanged;
                fsw.Deleted += OnFsChanged;
                fsw.Renamed += OnFsChanged;
                _watchers.Add(fsw);
            }
            catch { }
        }
    }

    private void OnFsChanged(object sender, FileSystemEventArgs e)
    {
        if (string.Equals(e.Name, "desktop.ini", StringComparison.OrdinalIgnoreCase)) return;
        var prev = Interlocked.Exchange(ref _debounceCts, new CancellationTokenSource());
        try { prev?.Cancel(); prev?.Dispose(); } catch { }
        var cts = _debounceCts!;
        _ = Task.Delay(450, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) DesktopFilesChanged?.Invoke();
        }, TaskScheduler.Default);
    }

    public static List<(IntPtr Root, IntPtr DefView, IntPtr ListView)> FindAllDesktopIconHosts()
    {
        var results = new List<(IntPtr Root, IntPtr DefView, IntPtr ListView)>();
        var seenLv = new HashSet<IntPtr>();

        void TryAdd(IntPtr root)
        {
            if (root == IntPtr.Zero) return;
            IntPtr defView = FindWindowEx(root, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView == IntPtr.Zero) return;
            IntPtr lv = FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
            if (lv != IntPtr.Zero && seenLv.Add(lv))
            {
                results.Add((root, defView, lv));
            }
        }

        TryAdd(FindWindow("Progman", null));

        EnumWindows((top, _) =>
        {
            TryAdd(top);
            return true;
        }, IntPtr.Zero);

        _cachedLvHwnd = results.Count > 0 ? results[0].ListView : IntPtr.Zero;
        return results;
    }

    public static IntPtr FindDesktopListViewHwnd()
    {
        var hosts = FindAllDesktopIconHosts();
        return hosts.Count > 0 ? hosts[0].ListView : IntPtr.Zero;
    }

    public static void SetNativeDesktopIconsVisible(bool visible)
    {
        try
        {
            var hosts = FindAllDesktopIconHosts();
            if (!visible)
            {
                foreach (var (_, _, lv) in hosts)
                {
                    ShowWindow(lv, SW_HIDE);
                }
                _nativeIconsHiddenByUs = true;
                WriteHiddenMarkerFile();
            }
            else
            {
                foreach (var (root, defView, lv) in hosts)
                {
                    ShowWindow(defView, SW_SHOW);
                    ShowWindow(lv, SW_SHOW);
                    if (!IsWindowVisible(lv))
                    {
                        ShowWindowAsync(lv, SW_SHOW);
                    }
                    SetWindowPos(lv, IntPtr.Zero, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED);
                    InvalidateRect(lv, IntPtr.Zero, true);
                    RedrawWindow(lv, IntPtr.Zero, IntPtr.Zero,
                        RDW_INVALIDATE | RDW_ERASE | RDW_UPDATENOW | RDW_FRAME | RDW_ALLCHILDREN);
                    UpdateWindow(lv);
                    RedrawWindow(defView, IntPtr.Zero, IntPtr.Zero,
                        RDW_INVALIDATE | RDW_ERASE | RDW_UPDATENOW | RDW_ALLCHILDREN);
                    RedrawWindow(root, IntPtr.Zero, IntPtr.Zero,
                        RDW_INVALIDATE | RDW_ERASE | RDW_UPDATENOW | RDW_ALLCHILDREN);
                }
                _nativeIconsHiddenByUs = false;
                DeleteHiddenMarkerFile();
            }
        }
        catch { }
    }

    public static bool IsAnyNativeIconListVisible()
    {
        try
        {
            var cached = _cachedLvHwnd;
            if (cached != IntPtr.Zero && IsWindow(cached))
            {
                return IsWindowVisible(cached);
            }
            foreach (var (_, _, lv) in FindAllDesktopIconHosts())
            {
                if (IsWindowVisible(lv)) return true;
            }
        }
        catch { }
        return false;
    }

    public static void RestoreNativeDesktopIcons(bool force = false)
    {
        if (_nativeIconsHiddenByUs || HasHiddenMarkerFile() || (force && IsUserDesktopIconsEnabledInRegistry()))
        {
            SetNativeDesktopIconsVisible(true);
        }
    }

    public static void RestoreNativeDesktopIconsIfHidden()
    {
        RestoreNativeDesktopIcons(force: false);
    }

    public List<DesktopIconItem> LoadDesktopItems()
    {
        var items = new List<DesktopIconItem>();

        // 1. Recycle Bin first (matches standard Windows desktop)
        items.Add(new DesktopIconItem
        {
            DisplayName = "Recycle Bin",
            TargetPath = "shell:RecycleBinFolder",
            IsRecycleBin = true,
            Icon = ExtractRecycleBinIcon()
        });

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<(string Name, string FullPath, bool IsDir)>();

        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        };

        foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            try
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(dir))
                {
                    if (!seenPaths.Add(path)) continue;
                    var attr = File.GetAttributes(path);
                    if ((attr & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;

                    var fileName = Path.GetFileName(path);
                    if (string.Equals(fileName, "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

                    bool isDir = (attr & FileAttributes.Directory) != 0;
                    string display = fileName;
                    if (!isDir)
                    {
                        var ext = Path.GetExtension(fileName);
                        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                            || ext.Equals(".url", StringComparison.OrdinalIgnoreCase)
                            || ext.Equals(".appref-ms", StringComparison.OrdinalIgnoreCase))
                        {
                            display = Path.GetFileNameWithoutExtension(fileName);
                        }
                    }

                    entries.Add((display, path, isDir));
                }
            }
            catch { }
        }

        // Keep clean predictable order: folders first, then shortcuts/files alphabetically
        foreach (var e in entries.OrderByDescending(x => x.IsDir).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            items.Add(new DesktopIconItem
            {
                DisplayName = e.Name,
                TargetPath = e.FullPath,
                IsRecycleBin = false,
                Icon = ExtractExtraLargeIcon(e.FullPath)
            });
        }

        return items;
    }

    public static void LaunchItem(DesktopIconItem item)
    {
        try
        {
            if (item.IsRecycleBin)
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true });
                return;
            }
            Process.Start(new ProcessStartInfo(item.TargetPath) { UseShellExecute = true });
        }
        catch { }
    }

    public static void OpenItemLocation(DesktopIconItem item)
    {
        try
        {
            if (item.IsRecycleBin)
            {
                LaunchItem(item);
                return;
            }
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.TargetPath}\"") { UseShellExecute = true });
        }
        catch { }
    }

    /// <summary>
    /// Safely moves a Desktop file/folder/shortcut to the Windows Recycle Bin (undoable!).
    /// Never deletes the Recycle Bin itself.
    /// </summary>
    public static bool RecycleItem(DesktopIconItem item)
    {
        if (item.IsRecycleBin || string.IsNullOrWhiteSpace(item.TargetPath)) return false;
        if (!File.Exists(item.TargetPath) && !Directory.Exists(item.TargetPath)) return false;
        try
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = item.TargetPath + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
            };
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
        }
        catch
        {
            return false;
        }
    }

    private static BitmapSource? ExtractRecycleBinIcon()
    {
        try
        {
            var rb = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            bool hasItems = SHQueryRecycleBin(null, ref rb) == 0 && rb.i64NumItems > 0;
            var sii = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
            if (SHGetStockIconInfo(hasItems ? SIID_RECYCLERFULL : SIID_RECYCLER, SHGSI_ICON | SHGSI_LARGEICON, ref sii) == 0
                && sii.hIcon != IntPtr.Zero)
            {
                try
                {
                    var bmp = Imaging.CreateBitmapSourceFromHIcon(sii.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bmp.Freeze();
                    return bmp;
                }
                finally
                {
                    DestroyIcon(sii.hIcon);
                }
            }
        }
        catch { }
        return null;
    }

    private static BitmapSource? ExtractExtraLargeIcon(string path)
    {
        try
        {
            var shfi = new SHFILEINFO();
            IntPtr res = SHGetFileInfo(path, 0, ref shfi, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_SYSICONINDEX);
            if (res != IntPtr.Zero)
            {
                var iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
                if (SHGetImageList(SHIL_EXTRALARGE, ref iid, out var imgList) == 0 && imgList != null)
                {
                    try
                    {
                        if (imgList.GetIcon(shfi.iIcon, ILD_TRANSPARENT, out IntPtr hIcon) == 0 && hIcon != IntPtr.Zero)
                        {
                            try
                            {
                                var bmp = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                                bmp.Freeze();
                                return bmp;
                            }
                            finally
                            {
                                DestroyIcon(hIcon);
                            }
                        }
                    }
                    finally
                    {
                        if (Marshal.IsComObject(imgList))
                        {
                            try { Marshal.ReleaseComObject(imgList); } catch { }
                        }
                    }
                }
            }

            // Fallback to 32x32 large shell icon
            var shfi2 = new SHFILEINFO();
            SHGetFileInfo(path, 0, ref shfi2, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_LARGEICON);
            if (shfi2.hIcon != IntPtr.Zero)
            {
                try
                {
                    var bmp = Imaging.CreateBitmapSourceFromHIcon(shfi2.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bmp.Freeze();
                    return bmp;
                }
                finally
                {
                    DestroyIcon(shfi2.hIcon);
                }
            }
        }
        catch { }
        return null;
    }

    public void Dispose()
    {
        var prev = Interlocked.Exchange(ref _debounceCts, null);
        try { prev?.Cancel(); prev?.Dispose(); } catch { }
        foreach (var w in _watchers)
        {
            try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
        }
        _watchers.Clear();
    }
}
