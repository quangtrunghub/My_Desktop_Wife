using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
    public string WallpapersDir { get; }
    public string ThumbsDir { get; }
    public AppConfig Config { get; private set; }

    public ConfigService()
    {
        var dataDir = Path.Combine(AppContext.BaseDirectory, "Data");
        Directory.CreateDirectory(dataDir);
        WallpapersDir = Path.Combine(dataDir, "Wallpapers");
        Directory.CreateDirectory(WallpapersDir);
        ThumbsDir = Path.Combine(WallpapersDir, ".thumbs");
        Directory.CreateDirectory(ThumbsDir);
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
                    cfg.AutoCleanRamIntervalMinutes = Math.Clamp(cfg.AutoCleanRamIntervalMinutes <= 0 ? 20 : cfg.AutoCleanRamIntervalMinutes, 5, 240);
                    cfg.AutoCleanRamMinUsagePercent = cfg.AutoCleanRamMinUsagePercent <= 0 ? 0 : Math.Clamp(cfg.AutoCleanRamMinUsagePercent, 40, 95);
                    cfg.Scale = Math.Clamp(cfg.Scale, 0.35, 1.8);
                    cfg.BubbleScale = Math.Clamp(cfg.BubbleScale <= 0 ? 1.0 : cfg.BubbleScale, 0.6, 1.6);
                    cfg.BubbleOffsetX = Math.Clamp(cfg.BubbleOffsetX, -60, 220);
                    cfg.BubbleOffsetY = Math.Clamp(cfg.BubbleOffsetY, -20, 180);
                    cfg.Volume = Math.Clamp(cfg.Volume, 0.0, 1.0);
                    cfg.VoiceLanguage = string.Equals(cfg.VoiceLanguage, "EN", StringComparison.OrdinalIgnoreCase) ? "EN" : "JP";
                    cfg.HitboxScale = Math.Clamp(cfg.HitboxScale <= 0 ? 0.35 : cfg.HitboxScale, 0.20, 0.85);
                    cfg.HitboxOffsetX = Math.Clamp(cfg.HitboxOffsetX, -80, 80);
                    cfg.HitboxOffsetY = Math.Clamp(cfg.HitboxOffsetY, -80, 80);

                    cfg.Wallpaper ??= WallpaperConfig.CreateDefault();
                    SanitizeWallpaperConfig(cfg.Wallpaper);
                    return cfg;
                }
            }
        }
        catch
        {
            // Fall back to default config if file is corrupted
        }

        var defaultCfg = new AppConfig();
        SanitizeWallpaperConfig(defaultCfg.Wallpaper);
        Save(defaultCfg);
        return defaultCfg;
    }

    public void SanitizeWallpaperConfig(WallpaperConfig wp)
    {
        wp.TargetFps = wp.TargetFps is 24 or 30 or 60 ? wp.TargetFps : 30;
        wp.BackgroundDim = Math.Clamp(wp.BackgroundDim, 0.0, 0.70);
        wp.ClockStyle = wp.ClockStyle?.ToLowerInvariant() switch
        {
            "outlined" => "outlined",
            "clean" => "clean",
            _ => "video"
        };
        wp.VisualizerStyle = wp.VisualizerStyle?.ToLowerInvariant() switch
        {
            "bars" => "bars",
            "wave" => "wave",
            _ => "mirror"
        };
        wp.ClockOpacity = Math.Clamp(wp.ClockOpacity <= 0 ? 0.68 : wp.ClockOpacity, 0.20, 1.00);
        wp.ClockScale = Math.Clamp(wp.ClockScale <= 0 ? 1.0 : wp.ClockScale, 0.60, 1.50);
        wp.ThemeAccentHex = string.IsNullOrWhiteSpace(wp.ThemeAccentHex) ? "#E6A8C8" : wp.ThemeAccentHex;
        wp.ThemeAccent2Hex = string.IsNullOrWhiteSpace(wp.ThemeAccent2Hex) ? "#8AB4F8" : wp.ThemeAccent2Hex;
        wp.GeminiApiKey = (wp.GeminiApiKey ?? "").Trim();
        wp.DesktopIconOrder ??= new List<string>();
        wp.DesktopIconOrder = wp.DesktopIconOrder
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        wp.Gallery ??= new List<WallpaperGalleryItem>();
        wp.Gallery = wp.Gallery
            .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Id) && !string.IsNullOrWhiteSpace(g.FileName)
                && File.Exists(Path.Combine(WallpapersDir, g.FileName)))
            .GroupBy(g => g.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        var validIds = new HashSet<string>(wp.Gallery.Select(g => g.Id), StringComparer.OrdinalIgnoreCase);

        wp.Monitors ??= new List<MonitorWallpaperState>();
        wp.Monitors = wp.Monitors
            .Where(m => m != null && !string.IsNullOrWhiteSpace(m.DeviceName))
            .GroupBy(m => m.DeviceName.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        foreach (var m in wp.Monitors)
        {
            m.DeviceName = m.DeviceName.Trim();
            if (string.IsNullOrWhiteSpace(m.GalleryItemId) || !validIds.Contains(m.GalleryItemId))
            {
                m.GalleryItemId = "";
            }
        }

        foreach (var scr in System.Windows.Forms.Screen.AllScreens)
        {
            var st = wp.GetOrCreateMonitorState(scr.DeviceName);
            if (!string.IsNullOrWhiteSpace(st.GalleryItemId) && !validIds.Contains(st.GalleryItemId))
            {
                st.GalleryItemId = "";
            }
        }

        PruneOrphanThumbnails(validIds);
    }

    private void PruneOrphanThumbnails(HashSet<string> validIds)
    {
        try
        {
            if (!Directory.Exists(ThumbsDir)) return;
            foreach (var path in Directory.EnumerateFiles(ThumbsDir, "*.jpg"))
            {
                var id = Path.GetFileNameWithoutExtension(path);
                if (!validIds.Contains(id))
                {
                    try { File.Delete(path); } catch { }
                }
            }
        }
        catch { }
    }

    private const int ThumbMaxW = 480;
    private const int ThumbMaxH = 300;
    private const long ThumbJpegQuality = 82L;

    [Flags]
    private enum SIIGBF
    {
        SIIGBF_RESIZETOFIT = 0x00000000,
        SIIGBF_BIGGERSIZEOK = 0x00000001,
        SIIGBF_MEMORYONLY = 0x00000002,
        SIIGBF_ICONONLY = 0x00000004,
        SIIGBF_THUMBNAILONLY = 0x00000008,
        SIIGBF_INCACHEONLY = 0x00000010,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int cx;
        public int cy;
        public NativeSize(int cx, int cy) { this.cx = cx; this.cy = cy; }
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, SIIGBF flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    public string? EnsureThumbnail(WallpaperGalleryItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.FileName))
            return null;

        try
        {
            Directory.CreateDirectory(ThumbsDir);
            var thumbName = $"{item.Id}.jpg";
            var thumbPath = Path.Combine(ThumbsDir, thumbName);
            if (File.Exists(thumbPath)) return thumbName;

            var srcPath = Path.Combine(WallpapersDir, item.FileName);
            if (!File.Exists(srcPath)) return null;

            var ext = Path.GetExtension(item.FileName).ToLowerInvariant();
            bool created = false;

            if (!item.IsVideo && ext is ".jpg" or ".jpeg" or ".png")
            {
                created = TryCreateThumbnailGdi(srcPath, thumbPath);
                if (!created)
                    created = TryCreateThumbnailWic(srcPath, thumbPath);
            }
            else if (!item.IsVideo && ext == ".webp")
            {
                created = TryCreateThumbnailWic(srcPath, thumbPath);
                if (!created)
                    created = TryCreateThumbnailShell(srcPath, thumbPath);
            }
            else
            {
                created = TryCreateThumbnailShell(srcPath, thumbPath);
                if (!created && !item.IsVideo)
                    created = TryCreateThumbnailWic(srcPath, thumbPath);
            }

            return created && File.Exists(thumbPath) ? thumbName : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryCreateThumbnailGdi(string srcPath, string thumbPath)
    {
        try
        {
            using var fs = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var srcImg = Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: true);
            SaveScaledJpeg(srcImg, thumbPath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryCreateThumbnailWic(string srcPath, string thumbPath)
    {
        try
        {
            using var fs = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return false;
            var frame = decoder.Frames[0];
            if (frame.PixelWidth < 1 || frame.PixelHeight < 1) return false;

            double ratio = Math.Min(ThumbMaxW / (double)frame.PixelWidth, ThumbMaxH / (double)frame.PixelHeight);
            if (ratio > 1.0) ratio = 1.0;

            BitmapSource source = frame;
            if (ratio < 0.999)
            {
                var transformed = new TransformedBitmap(frame, new ScaleTransform(ratio, ratio));
                transformed.Freeze();
                source = transformed;
            }

            var encoder = new JpegBitmapEncoder { QualityLevel = (int)ThumbJpegQuality };
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var outFs = new FileStream(thumbPath, FileMode.Create, FileAccess.Write, FileShare.None);
            encoder.Save(outFs);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryCreateThumbnailShell(string srcPath, string thumbPath)
    {
        bool ok = false;

        void RunCom()
        {
            IShellItemImageFactory? factory = null;
            IntPtr hBitmap = IntPtr.Zero;
            try
            {
                var iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
                int hr = SHCreateItemFromParsingName(srcPath, IntPtr.Zero, iid, out factory);
                if (hr != 0 || factory == null) return;

                hr = factory.GetImage(
                    new NativeSize(ThumbMaxW, ThumbMaxH),
                    SIIGBF.SIIGBF_BIGGERSIZEOK | SIIGBF.SIIGBF_THUMBNAILONLY,
                    out hBitmap);
                if (hr != 0 || hBitmap == IntPtr.Zero) return;

                using var rawBmp = Image.FromHbitmap(hBitmap);
                SaveScaledJpeg(rawBmp, thumbPath);
                ok = true;
            }
            catch
            {
                ok = false;
            }
            finally
            {
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (factory != null && Marshal.IsComObject(factory))
                {
                    try { Marshal.ReleaseComObject(factory); } catch { }
                }
            }
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            RunCom();
        }
        else
        {
            var t = new Thread(RunCom) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(4000);
        }

        return ok;
    }

    private static void SaveScaledJpeg(Image srcImg, string thumbPath)
    {
        double ratio = Math.Min(ThumbMaxW / (double)Math.Max(1, srcImg.Width), ThumbMaxH / (double)Math.Max(1, srcImg.Height));
        if (ratio > 1.0) ratio = 1.0;
        int tw = Math.Max(2, (int)Math.Round(srcImg.Width * ratio));
        int th = Math.Max(2, (int)Math.Round(srcImg.Height * ratio));

        using var bmp = new Bitmap(tw, th, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.Black);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.DrawImage(srcImg, 0, 0, tw, th);
        }

        var jpegCodec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
        if (jpegCodec != null)
        {
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(Encoder.Quality, ThumbJpegQuality);
            bmp.Save(thumbPath, jpegCodec, ep);
        }
        else
        {
            bmp.Save(thumbPath, ImageFormat.Jpeg);
        }
    }

    public void DeleteThumbnail(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        try
        {
            var thumbPath = Path.Combine(ThumbsDir, $"{id}.jpg");
            if (File.Exists(thumbPath)) File.Delete(thumbPath);
        }
        catch { }
    }

    public void EnsureAllThumbnailsBackground()
    {
        var items = Config.Wallpaper.Gallery?.ToList();
        if (items == null || items.Count == 0) return;
        _ = Task.Run(() =>
        {
            foreach (var item in items)
            {
                EnsureThumbnail(item);
            }
        });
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
