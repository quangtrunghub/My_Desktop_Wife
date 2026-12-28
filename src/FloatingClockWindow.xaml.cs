using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace MyDesktopWife;

/// <summary>
/// Always-on-top click-through translucent floating clock for the Primary monitor.
/// Renders the bubbly Hyprland video sticker clock (or Outlined Neon / Clean styles)
/// using crisp vector FormattedText geometry, auto-fades when hovered so content behind
/// remains easily visible/clickable, and supports 1-click temporary drag repositioning.
/// </summary>
public partial class FloatingClockWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;

    private static readonly string[] VnDays = { "Chủ Nhật", "Thứ Hai", "Thứ Ba", "Thứ Tư", "Thứ Năm", "Thứ Sáu", "Thứ Bảy" };

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _hoverTimer;
    private IntPtr _hwnd;
    private int _topMostTickCount;
    private POINT _lastCursorPt;

    private string _clockStyle = "video";
    private double _configuredOpacity = 0.68;
    private double _clockScale = 1.0;
    private double? _savedLeft;
    private double? _savedTop;
    private bool _isRepositioning;
    private Color _accent1 = Color.FromRgb(230, 168, 200);
    private Color _accent2 = Color.FromRgb(138, 180, 248);

    private string _lastHm = "";
    private bool _colonDim;
    private bool _isHovered;
    private bool _isMoveMode;
    private Action<double, double>? _onPositionSaved;

    private readonly Typeface _roundedTypeface;
    private readonly Typeface _standardTypeface;

    public FloatingClockWindow()
    {
        InitializeComponent();

        _roundedTypeface = CreatePreferredTypeface("Arial Rounded MT Bold", "Segoe UI Variable Display", FontWeights.Bold);
        _standardTypeface = CreatePreferredTypeface("Segoe UI Variable Display", "Segoe UI", FontWeights.ExtraBold);

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock(forceRebuild: false);

        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        _hoverTimer.Tick += HoverTimer_Tick;

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            UpdateClock(forceRebuild: true);
            _clockTimer.Start();
            _hoverTimer.Start();
        };
        Closed += (_, _) =>
        {
            _clockTimer.Stop();
            _hoverTimer.Stop();
        };

        MouseLeftButtonDown += OnMoveMouseLeftButtonDown;
        MouseRightButtonDown += (_, _) => { if (_isMoveMode) ExitMoveMode(save: false); };
        KeyDown += (_, e) => { if (_isMoveMode && e.Key == Key.Escape) ExitMoveMode(save: false); };
        SizeChanged += (_, _) =>
        {
            if (!_isMoveMode && !_savedLeft.HasValue && !_savedTop.HasValue && IsVisible && !_isRepositioning)
                PositionOnPrimaryMonitor(null, null);
        };
    }

    private static (double ScaleX, double ScaleY) GetPrimaryDpiScale(System.Windows.Forms.Screen primary)
    {
        try
        {
            var pt = new POINT
            {
                X = primary.Bounds.Left + primary.Bounds.Width / 2,
                Y = primary.Bounds.Top + primary.Bounds.Height / 2
            };
            IntPtr hmon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (hmon != IntPtr.Zero && GetDpiForMonitor(hmon, MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
            {
                return (dpiX / 96.0, dpiY / 96.0);
            }
        }
        catch { }
        return (1.0, 1.0);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (!_isRepositioning)
        {
            Dispatcher.BeginInvoke(() => PositionOnPrimaryMonitor(_savedLeft, _savedTop));
        }
    }

    private static Typeface CreatePreferredTypeface(string primary, string fallback, FontWeight weight)
    {
        var fam = Fonts.SystemFontFamilies.FirstOrDefault(f =>
            string.Equals(f.Source, primary, StringComparison.OrdinalIgnoreCase))
            ?? Fonts.SystemFontFamilies.FirstOrDefault(f =>
                string.Equals(f.Source, fallback, StringComparison.OrdinalIgnoreCase))
            ?? new FontFamily("Segoe UI");
        return new Typeface(fam, FontStyles.Normal, weight, FontStretches.Normal);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        ApplyClickThrough(clickThrough: !_isMoveMode);
    }

    private void ApplyClickThrough(bool clickThrough)
    {
        if (_hwnd == IntPtr.Zero) return;
        int ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
        ex |= WS_EX_TOOLWINDOW;
        if (clickThrough)
            ex |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        else
            ex &= ~(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE);
        SetWindowLong(_hwnd, GWL_EXSTYLE, ex);
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private double GetAdaptiveScaleFactor(System.Windows.Forms.Screen primary, double scaleX, double scaleY)
    {
        double workWDip = Math.Max(360, primary.WorkingArea.Width / scaleX);
        double workHDip = Math.Max(240, primary.WorkingArea.Height / scaleY);
        double refW = Math.Min(workWDip, workHDip * 1.78);
        return Math.Clamp(refW / 1480.0, 0.76, 1.30);
    }

    private void UpdateEffectiveScale(System.Windows.Forms.Screen primary, double scaleX, double scaleY)
    {
        double eff = _clockScale * GetAdaptiveScaleFactor(primary, scaleX, scaleY);
        if (RootGrid.LayoutTransform is not ScaleTransform st
            || Math.Abs(st.ScaleX - eff) > 0.002
            || Math.Abs(st.ScaleY - eff) > 0.002)
        {
            RootGrid.LayoutTransform = new ScaleTransform(eff, eff);
        }
    }

    public void ApplyAppearance(string? clockStyle, double opacity, double scale, Color accent1, Color accent2)
    {
        _clockStyle = (clockStyle?.ToLowerInvariant()) switch
        {
            "outlined" => "outlined",
            "clean" => "clean",
            _ => "video"
        };
        _configuredOpacity = Math.Clamp(opacity <= 0 ? 0.68 : opacity, 0.20, 1.00);
        _clockScale = Math.Clamp(scale <= 0 ? 1.0 : scale, 0.60, 1.50);
        _accent1 = accent1;
        _accent2 = accent2;

        var primary = System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens[0];
        var (scaleX, scaleY) = GetPrimaryDpiScale(primary);
        UpdateEffectiveScale(primary, scaleX, scaleY);

        bool isVideo = _clockStyle == "video";
        VideoClockPanel.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
        StandardClockPanel.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;

        VideoClockGlow.Color = _accent1;
        StdClockGlow.Color = _accent1;
        StdClockGlow.Opacity = _clockStyle == "outlined" ? 0.72 : 0.35;
        StdClockGlow.BlurRadius = _clockStyle == "outlined" ? 16 : 8;
        VideoMetaPill.BorderBrush = FreezeBrush(Color.FromArgb(148, _accent1.R, _accent1.G, _accent1.B));

        if (!_isHovered && !_isMoveMode)
        {
            RootGrid.BeginAnimation(OpacityProperty, null);
            RootGrid.Opacity = _configuredOpacity;
        }

        UpdateClock(forceRebuild: true);
    }

    public void PositionOnPrimaryMonitor(double? savedLeft, double? savedTop)
    {
        if (_isRepositioning) return;
        _isRepositioning = true;
        try
        {
            _savedLeft = savedLeft;
            _savedTop = savedTop;

            var primary = System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens[0];
            var (scaleX, scaleY) = GetPrimaryDpiScale(primary);
            UpdateEffectiveScale(primary, scaleX, scaleY);
            var wa = primary.WorkingArea;
            double tlX = wa.Left / scaleX;
            double tlY = wa.Top / scaleY;
            double brX = wa.Right / scaleX;
            double brY = wa.Bottom / scaleY;
            double workWDip = Math.Max(360, wa.Width / scaleX);
            double workHDip = Math.Max(240, wa.Height / scaleY);

            if (IsLoaded) UpdateLayout();
            double w = ActualWidth > 10 ? ActualWidth : (DesiredSize.Width > 10 ? DesiredSize.Width : 220);
            double h = ActualHeight > 10 ? ActualHeight : (DesiredSize.Height > 10 ? DesiredSize.Height : 115);
            if (ActualWidth <= 10)
            {
                Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (DesiredSize.Width > 10) w = DesiredSize.Width;
                if (DesiredSize.Height > 10) h = DesiredSize.Height;
            }

            double leftDip;
            double topDip;
            if (savedLeft.HasValue && savedTop.HasValue)
            {
                leftDip = Math.Clamp(savedLeft.Value, tlX, Math.Max(tlX, brX - w));
                topDip = Math.Clamp(savedTop.Value, tlY, Math.Max(tlY, brY - h));
            }
            else
            {
                double marginRight = Math.Clamp(Math.Round(workWDip * 0.03), 24, 56);
                double marginTop = Math.Clamp(Math.Round(workHDip * 0.042), 22, 54);
                leftDip = Math.Round(brX - w - marginRight);
                topDip = Math.Round(tlY + marginTop);
            }

            Left = leftDip;
            Top = topDip;

            if (_hwnd != IntPtr.Zero)
            {
                SetWindowPos(
                    _hwnd,
                    HWND_TOPMOST,
                    (int)Math.Round(leftDip * scaleX),
                    (int)Math.Round(topDip * scaleY),
                    0,
                    0,
                    SWP_NOSIZE | SWP_NOACTIVATE);
            }
        }
        finally
        {
            _isRepositioning = false;
        }
    }

    public void BeginMoveMode(Action<double, double> onPositionSaved)
    {
        _onPositionSaved = onPositionSaved;
        _isMoveMode = true;
        _isHovered = false;

        DragHintBanner.Visibility = Visibility.Visible;
        RootBorder.Background = FreezeBrush(Color.FromArgb(46, 16, 20, 34));
        RootBorder.BorderBrush = FreezeBrush(Color.FromArgb(200, _accent1.R, _accent1.G, _accent1.B));
        RootBorder.BorderThickness = new Thickness(1.5);
        Cursor = Cursors.SizeAll;

        RootGrid.BeginAnimation(OpacityProperty, null);
        RootGrid.Opacity = Math.Max(0.88, _configuredOpacity);

        ApplyClickThrough(clickThrough: false);
        Activate();
        Focus();
    }

    private void OnMoveMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isMoveMode) return;
        try
        {
            DragMove();
        }
        catch { }
        ExitMoveMode(save: true);
    }

    private void ExitMoveMode(bool save)
    {
        _isMoveMode = false;
        DragHintBanner.Visibility = Visibility.Collapsed;
        RootBorder.Background = Brushes.Transparent;
        RootBorder.BorderBrush = Brushes.Transparent;
        RootBorder.BorderThickness = new Thickness(0);
        Cursor = Cursors.Arrow;

        if (save)
        {
            ClampInsidePrimary();
            _savedLeft = Math.Round(Left, 1);
            _savedTop = Math.Round(Top, 1);
            _onPositionSaved?.Invoke(_savedLeft.Value, _savedTop.Value);
        }

        ApplyClickThrough(clickThrough: true);
        AnimateOpacity(_configuredOpacity, 180);
    }

    private void ClampInsidePrimary()
    {
        var primary = System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens[0];
        var (scaleX, scaleY) = GetPrimaryDpiScale(primary);
        double tlX = primary.WorkingArea.Left / scaleX;
        double tlY = primary.WorkingArea.Top / scaleY;
        double brX = primary.WorkingArea.Right / scaleX;
        double brY = primary.WorkingArea.Bottom / scaleY;

        Left = Math.Clamp(Left, tlX, Math.Max(tlX, brX - ActualWidth));
        Top = Math.Clamp(Top, tlY, Math.Max(tlY, brY - ActualHeight));
    }

    private void HoverTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible || _hwnd == IntPtr.Zero) return;

        // Re-assert TopMost periodically without stealing focus
        if (++_topMostTickCount >= 20)
        {
            _topMostTickCount = 0;
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        if (_isMoveMode) return;

        if (GetCursorPos(out var pt))
        {
            if (pt.X == _lastCursorPt.X && pt.Y == _lastCursorPt.Y) return;
            _lastCursorPt = pt;
            if (GetWindowRect(_hwnd, out var rc))
            {
                bool inside = pt.X >= rc.Left - 8 && pt.X <= rc.Right + 8 && pt.Y >= rc.Top - 8 && pt.Y <= rc.Bottom + 8;
                if (inside != _isHovered)
                {
                    _isHovered = inside;
                    double target = inside ? Math.Min(_configuredOpacity, 0.16) : _configuredOpacity;
                    AnimateOpacity(target, inside ? 150 : 220);
                }
            }
        }
    }

    private void AnimateOpacity(double target, int ms)
    {
        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        RootGrid.BeginAnimation(OpacityProperty, anim);
    }

    private void UpdateClock(bool forceRebuild)
    {
        var now = DateTime.Now;
        string hh = now.ToString("HH", CultureInfo.InvariantCulture);
        string mm = now.ToString("mm", CultureInfo.InvariantCulture);
        string hm = $"{hh}:{mm}";
        string ss = now.ToString("ss", CultureInfo.InvariantCulture);
        string dayName = VnDays[(int)now.DayOfWeek];

        VideoMetaText.Text = $"{dayName} • {now.ToString("dd/MM", CultureInfo.InvariantCulture)} • {hm}:{ss}";
        StandardDateText.Text = $"{dayName}, {now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} • {ss}";

        // Clean 1-second colon blink (avoids firing a 60fps WPF composition animation every second!)
        _colonDim = !_colonDim;
        if (_clockStyle == "video")
        {
            VideoColonCanvas.Opacity = _colonDim ? 0.50 : 1.0;
        }

        if (!forceRebuild && string.Equals(hm, _lastHm, StringComparison.Ordinal)) return;
        _lastHm = hm;

        var outlineColor = DarkenColor(_accent1, 0.72);
        var pastelColor = MixWithWhite(_accent1, 0.74);

        if (_clockStyle == "video")
        {
            var digitFill = new LinearGradientBrush(
                Color.FromArgb(236, 255, 255, 255),
                Color.FromArgb(214, pastelColor.R, pastelColor.G, pastelColor.B),
                new Point(0, 0),
                new Point(0, 1));
            digitFill.Freeze();

            var strokeBrush = FreezeBrush(outlineColor);
            var colonFill = FreezeBrush(Color.FromArgb(238, _accent2.R, _accent2.G, _accent2.B));

            RenderVectorText(VideoHourCanvas, hh, _roundedTypeface, 70, digitFill, strokeBrush, 9.0, 5.0);
            RenderVectorText(VideoColonCanvas, ":", _roundedTypeface, 66, colonFill, strokeBrush, 8.0, 4.0);
            RenderVectorText(VideoMinCanvas, mm, _roundedTypeface, 70, digitFill, strokeBrush, 9.0, 5.0);
        }
        else if (_clockStyle == "outlined")
        {
            var fill = FreezeBrush(Color.FromArgb(242, 255, 255, 255));
            var stroke = FreezeBrush(outlineColor);
            RenderVectorText(StandardGlyphCanvas, hm, _standardTypeface, 68, fill, stroke, 5.6, 6.0);
        }
        else
        {
            var fill = FreezeBrush(Color.FromArgb(240, 255, 255, 255));
            RenderVectorText(StandardGlyphCanvas, hm, _standardTypeface, 68, fill, null, 0, 6.0);
        }
    }

    private void RenderVectorText(
        Canvas canvas,
        string text,
        Typeface typeface,
        double fontSize,
        Brush fill,
        Brush? stroke,
        double strokeThickness,
        double pad)
    {
        canvas.Children.Clear();
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var ft = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            Brushes.White,
            dpi);

        var geom = ft.BuildGeometry(new Point(0, 0));
        var bounds = geom.Bounds;
        if (bounds.IsEmpty) return;

        double totalPad = pad + strokeThickness * 0.5;
        double cw = Math.Ceiling(bounds.Width + totalPad * 2);
        double ch = Math.Ceiling(bounds.Height + totalPad * 2);
        canvas.Width = cw;
        canvas.Height = ch;

        var tx = -bounds.Left + totalPad;
        var ty = -bounds.Top + totalPad;
        var tg = new TranslateTransform(tx, ty);

        // Draw outer rounded stroke FIRST (paint-order: stroke fill!) so glyph interiors stay crisp & bubbly
        if (stroke != null && strokeThickness > 0.1)
        {
            var strokePath = new Path
            {
                Data = geom,
                Stroke = stroke,
                StrokeThickness = strokeThickness,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                RenderTransform = tg
            };
            canvas.Children.Add(strokePath);
        }

        var fillPath = new Path
        {
            Data = geom,
            Fill = fill,
            RenderTransform = tg
        };
        canvas.Children.Add(fillPath);
    }

    private static Color DarkenColor(Color c, double factor) =>
        Color.FromRgb(
            (byte)Math.Clamp(Math.Round(c.R * factor), 0, 255),
            (byte)Math.Clamp(Math.Round(c.G * factor), 0, 255),
            (byte)Math.Clamp(Math.Round(c.B * factor), 0, 255));

    private static Color MixWithWhite(Color c, double whiteWeight) =>
        Color.FromRgb(
            (byte)Math.Clamp(Math.Round(c.R * (1 - whiteWeight) + 255 * whiteWeight), 0, 255),
            (byte)Math.Clamp(Math.Round(c.G * (1 - whiteWeight) + 255 * whiteWeight), 0, 255),
            (byte)Math.Clamp(Math.Round(c.B * (1 - whiteWeight) + 255 * whiteWeight), 0, 255));

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
