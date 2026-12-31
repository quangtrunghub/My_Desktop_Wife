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
using MyDesktopWife.Services;

namespace MyDesktopWife;

/// <summary>
/// Always-on-top click-through crystal-clear floating clock for the Primary monitor.
/// Renders digits, weekday/date/year, and seconds using razor-sharp outer-only vector
/// contours (CombinedGeometry Exclude — zero dark bleed into the sheer transparent
/// interior and zero DropShadowEffect blur). Enforces HWND_TOPMOST via WM_WINDOWPOSCHANGING
/// and foreground-switch guards so work windows cannot hide it.
/// </summary>
public partial class FloatingClockWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const uint GW_HWNDPREV = 3;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    private static readonly string[] VnDays = { "Chủ Nhật", "Thứ Hai", "Thứ Ba", "Thứ Tư", "Thứ Năm", "Thứ Sáu", "Thứ Bảy" };

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    private sealed record CachedGlyph(Geometry OuterRing, Geometry Glyph, TranslateTransform Offset, double Width, double Height);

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

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _hoverTimer;
    private IntPtr _hwnd;
    private IntPtr _lastFgHwnd;
    private int _postSwitchRaiseTicks;
    private int _topMostTickCount;
    private bool _allowNonTopMost;
    private POINT _lastCursorPt;

    private string _clockStyle = "video";
    private double _configuredOpacity = 0.68;
    private double _clockScale = 1.0;
    private double? _savedLeft;
    private double? _savedTop;
    private bool _isRepositioning;
    private Color _accent1 = Color.FromRgb(230, 168, 200);
    private Color _accent2 = Color.FromRgb(138, 180, 248);

    // Cached crystal brushes
    private Brush _digitFillBrush = Brushes.Transparent;
    private Brush _colonFillBrush = Brushes.Transparent;
    private Brush _dateFillBrush = Brushes.Transparent;
    private Brush _outerContourBrush = Brushes.Black;
    private Brush _rimBrush = Brushes.White;
    private Brush _colonRimBrush = Brushes.White;

    // Zero-allocation persistent 3-layer Path elements for 1Hz seconds
    private Path? _videoSecOuterPath;
    private Path? _videoSecFillPath;
    private Path? _videoSecRimPath;
    private Path? _stdSecOuterPath;
    private Path? _stdSecFillPath;
    private Path? _stdSecRimPath;

    // Lazy 60-entry seconds geometry cache (fixed max width avoids 1Hz SizeChanged jitter)
    private readonly CachedGlyph?[] _secCache = new CachedGlyph?[60];
    private string _secCacheStyle = "";
    private double _secCacheDpi = -1;
    private double _secMaxWidth = 42;
    private double _secHeight = 22;

    private string _lastHm = "";
    private int _lastDayKey = -1;
    private string _cachedDatePrefix = "";
    private bool _colonDim;
    private bool _isHovered;
    private bool _isMoveMode;
    private Action<double, double>? _onPositionSaved;
    private System.Drawing.Rectangle _lastReportedPhysRect;
    private Size _lastObservedSize;

    public event Action? PhysicalBoundsChanged;

    private readonly Typeface _roundedTypeface;
    private readonly Typeface _standardTypeface;

    public FloatingClockWindow()
    {
        InitializeComponent();

        _roundedTypeface = CreatePreferredTypeface("Arial Rounded MT Bold", "Segoe UI Variable Display", FontWeights.Bold);
        _standardTypeface = CreatePreferredTypeface("Segoe UI Variable Display", "Segoe UI", FontWeights.ExtraBold);

        InitSecondsPaths();

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock(forceRebuild: false);

        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
        _hoverTimer.Tick += HoverTimer_Tick;

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            RebuildBrushes();
            UpdateClock(forceRebuild: true);
            SyncTimers();
            EnsureTopMost();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, NotifyIfPhysicalBoundsChanged);
        };
        IsVisibleChanged += (_, _) =>
        {
            SyncTimers();
            if (IsVisible) EnsureTopMost();
        };
        Closed += (_, _) =>
        {
            _clockTimer.Stop();
            _hoverTimer.Stop();
        };

        MouseLeftButtonDown += OnMoveMouseLeftButtonDown;
        MouseRightButtonDown += (_, _) => { if (_isMoveMode) ExitMoveMode(save: false); };
        KeyDown += (_, e) => { if (_isMoveMode && e.Key == Key.Escape) ExitMoveMode(save: false); };
        SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - _lastObservedSize.Width) < 1.0
                && Math.Abs(e.NewSize.Height - _lastObservedSize.Height) < 1.0)
            {
                return;
            }
            _lastObservedSize = e.NewSize;

            if (!_isMoveMode && !_savedLeft.HasValue && !_savedTop.HasValue && IsVisible && !_isRepositioning)
                PositionOnPrimaryMonitor(null, null);
            else if (IsVisible && !_isRepositioning)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, NotifyIfPhysicalBoundsChanged);
        };
    }

    private void InitSecondsPaths()
    {
        _videoSecOuterPath = new Path();
        _videoSecFillPath = new Path();
        _videoSecRimPath = new Path { StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        VideoDateSecCanvas.Children.Add(_videoSecOuterPath);
        VideoDateSecCanvas.Children.Add(_videoSecFillPath);
        VideoDateSecCanvas.Children.Add(_videoSecRimPath);

        _stdSecOuterPath = new Path();
        _stdSecFillPath = new Path();
        _stdSecRimPath = new Path { StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        StandardDateSecCanvas.Children.Add(_stdSecOuterPath);
        StandardDateSecCanvas.Children.Add(_stdSecFillPath);
        StandardDateSecCanvas.Children.Add(_stdSecRimPath);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateSecondsCache();
        if (!_isRepositioning)
        {
            Dispatcher.BeginInvoke(() =>
            {
                UpdateClock(forceRebuild: true);
                PositionOnPrimaryMonitor(_savedLeft, _savedTop);
            });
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
        var src = HwndSource.FromHwnd(_hwnd);
        src?.AddHook(WndProc);
        ApplyClickThrough(clickThrough: !_isMoveMode);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_WINDOWPOSCHANGING && !_allowNonTopMost)
        {
            var wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            if ((wp.flags & SWP_NOZORDER) == 0 && wp.hwndInsertAfter != HWND_TOPMOST)
            {
                wp.hwndInsertAfter = HWND_TOPMOST;
                Marshal.StructureToPtr(wp, lParam, false);
            }
        }
        return IntPtr.Zero;
    }

    public void EnsureTopMost(bool forceReband = false)
    {
        if (_hwnd == IntPtr.Zero) return;
        bool lostTopMost = (GetWindowLong(_hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0;
        if (lostTopMost || forceReband)
        {
            _allowNonTopMost = true;
            SetWindowPos(_hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            _allowNonTopMost = false;
        }
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private static bool IsWindowAboveClock(IntPtr clockHwnd, IntPtr otherHwnd)
    {
        if (clockHwnd == IntPtr.Zero || otherHwnd == IntPtr.Zero || clockHwnd == otherHwnd) return false;
        IntPtr prev = GetWindow(clockHwnd, GW_HWNDPREV);
        int guard = 0;
        while (prev != IntPtr.Zero && guard++ < 32)
        {
            if (prev == otherHwnd) return true;
            prev = GetWindow(prev, GW_HWNDPREV);
        }
        return false;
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
        EnsureTopMost();
    }

    private double GetAdaptiveScaleFactor(MonitorLayoutInfo info)
    {
        double workWDip = Math.Max(360, info.EffectiveWork.Width / info.ScaleX);
        double workHDip = Math.Max(240, info.EffectiveWork.Height / info.ScaleY);
        double refW = Math.Min(workWDip, workHDip * 1.78);
        return Math.Clamp(refW / 1480.0, 0.76, 1.30);
    }

    private void UpdateEffectiveScale(MonitorLayoutInfo info)
    {
        double eff = _clockScale * GetAdaptiveScaleFactor(info);
        if (RootGrid.LayoutTransform is not ScaleTransform st
            || Math.Abs(st.ScaleX - eff) > 0.002
            || Math.Abs(st.ScaleY - eff) > 0.002)
        {
            RootGrid.LayoutTransform = new ScaleTransform(eff, eff);
        }
    }

    private void RebuildBrushes()
    {
        double op = Math.Clamp(_configuredOpacity, 0.20, 1.00);
        var pastel = MixWithWhite(_accent1, 0.74);

        // Bold, rich deep-saturated outer contour (sharp contrast even on bright white windows!)
        var contourBase = BuildBoldOutlineColor(_accent1);
        byte contourA = (byte)Math.Round(Math.Clamp(158 + op * 86, 168, 246));
        _outerContourBrush = FreezeBrush(Color.FromArgb(contourA, contourBase.R, contourBase.G, contourBase.B));

        // Crisp luminous inner crystal rim (razor-sharp definition even on dark IDEs/wallpapers!)
        var rimBase = MixWithWhite(_accent1, 0.62);
        byte rimA = (byte)Math.Round(Math.Clamp(162 + op * 84, 170, 248));
        _rimBrush = FreezeBrush(Color.FromArgb(rimA, rimBase.R, rimBase.G, rimBase.B));

        var colonRimBase = MixWithWhite(_accent2, 0.45);
        _colonRimBrush = FreezeBrush(Color.FromArgb(rimA, colonRimBase.R, colonRimBase.G, colonRimBase.B));

        // Ultra-clear crystal interior fill for HH:mm (~90% transparent glass at default op=0.68!)
        byte topA = (byte)Math.Round(Math.Clamp(8 + op * 30, 10, 42));
        byte botA = (byte)Math.Round(Math.Clamp(5 + op * 22, 6, 30));
        var digitFill = new LinearGradientBrush(
            Color.FromArgb(topA, 255, 255, 255),
            Color.FromArgb(botA, pastel.R, pastel.G, pastel.B),
            new Point(0, 0),
            new Point(0, 1));
        digitFill.Freeze();
        _digitFillBrush = digitFill;

        // Matching crystal fill for colon in video sticker style
        byte colonTopA = (byte)Math.Round(Math.Clamp(18 + op * 40, 22, 62));
        byte colonBotA = (byte)Math.Round(Math.Clamp(12 + op * 30, 16, 48));
        var colonFill = new LinearGradientBrush(
            Color.FromArgb(colonTopA, colonRimBase.R, colonRimBase.G, colonRimBase.B),
            Color.FromArgb(colonBotA, _accent2.R, _accent2.G, _accent2.B),
            new Point(0, 0),
            new Point(0, 1));
        colonFill.Freeze();
        _colonFillBrush = colonFill;

        // Matching crystal fill for weekday/date/year & seconds (exact same palette, slightly clearer at small size)
        byte dTopA = (byte)Math.Round(Math.Clamp(26 + op * 52, 32, 84));
        byte dBotA = (byte)Math.Round(Math.Clamp(18 + op * 42, 22, 68));
        var dateFill = new LinearGradientBrush(
            Color.FromArgb(dTopA, 255, 255, 255),
            Color.FromArgb(dBotA, pastel.R, pastel.G, pastel.B),
            new Point(0, 0),
            new Point(0, 1));
        dateFill.Freeze();
        _dateFillBrush = dateFill;

        VideoMetaPill.BorderBrush = FreezeBrush(Color.FromArgb(175, rimBase.R, rimBase.G, rimBase.B));
    }

    public void ApplyAppearance(string? clockStyle, double opacity, double scale, Color accent1, Color accent2)
    {
        string nextStyle = (clockStyle?.ToLowerInvariant()) switch
        {
            "outlined" => "outlined",
            "clean" => "clean",
            _ => "video"
        };
        bool styleChanged = !string.Equals(nextStyle, _clockStyle, StringComparison.Ordinal);
        _clockStyle = nextStyle;
        _configuredOpacity = Math.Clamp(opacity <= 0 ? 0.68 : opacity, 0.20, 1.00);
        _clockScale = Math.Clamp(scale <= 0 ? 1.0 : scale, 0.60, 1.50);
        _accent1 = accent1;
        _accent2 = accent2;

        if (styleChanged) InvalidateSecondsCache();

        var primary = System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens[0];
        var info = TaskbarLayoutHelper.GetLiveMonitorInfo(primary);
        UpdateEffectiveScale(info);

        bool isVideo = _clockStyle == "video";
        VideoClockPanel.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
        StandardClockPanel.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;

        RebuildBrushes();

        // Keep RootGrid at 1.0 when unhovered so contours stay razor-sharp while interiors stay ultra-clear
        if (!_isHovered && !_isMoveMode)
        {
            RootGrid.BeginAnimation(OpacityProperty, null);
            RootGrid.Opacity = 1.0;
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
            var info = TaskbarLayoutHelper.GetLiveMonitorInfo(primary);
            var scaleX = info.ScaleX;
            var scaleY = info.ScaleY;
            UpdateEffectiveScale(info);
            var wa = info.EffectiveWork;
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
                NotifyIfPhysicalBoundsChanged();
            }
        }
        finally
        {
            _isRepositioning = false;
        }
    }

    public System.Drawing.Rectangle GetPhysicalBounds()
    {
        if (_hwnd != IntPtr.Zero && IsVisible && GetWindowRect(_hwnd, out var rc))
        {
            return System.Drawing.Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
        }
        return System.Drawing.Rectangle.Empty;
    }

    private void NotifyIfPhysicalBoundsChanged()
    {
        var rect = GetPhysicalBounds();
        if (rect.IsEmpty || rect == _lastReportedPhysRect) return;
        _lastReportedPhysRect = rect;
        PhysicalBoundsChanged?.Invoke();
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
        RootGrid.Opacity = 1.0;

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
        AnimateOpacity(1.0, 180);
    }

    private void ClampInsidePrimary()
    {
        var primary = System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens[0];
        var info = TaskbarLayoutHelper.GetLiveMonitorInfo(primary);
        double tlX = info.EffectiveWork.Left / info.ScaleX;
        double tlY = info.EffectiveWork.Top / info.ScaleY;
        double brX = info.EffectiveWork.Right / info.ScaleX;
        double brY = info.EffectiveWork.Bottom / info.ScaleY;

        Left = Math.Clamp(Left, tlX, Math.Max(tlX, brX - ActualWidth));
        Top = Math.Clamp(Top, tlY, Math.Max(tlY, brY - ActualHeight));
    }

    private void HoverTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible || _hwnd == IntPtr.Zero) return;

        // Immediately defend TopMost across foreground/app switches and Alt-Tab transitions
        IntPtr fg = GetForegroundWindow();
        if (fg != _lastFgHwnd)
        {
            _lastFgHwnd = fg;
            _postSwitchRaiseTicks = 3;
            EnsureTopMost();
        }
        else if (_postSwitchRaiseTicks > 0)
        {
            _postSwitchRaiseTicks--;
            EnsureTopMost();
        }
        else if (fg != IntPtr.Zero && fg != _hwnd && IsWindowAboveClock(_hwnd, fg))
        {
            EnsureTopMost(forceReband: true);
        }
        else if (++_topMostTickCount >= 8)
        {
            _topMostTickCount = 0;
            EnsureTopMost();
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
                    AnimateOpacity(inside ? 0.15 : 1.0, inside ? 150 : 220);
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

    private void SyncTimers()
    {
        bool run = IsLoaded && IsVisible;
        if (run)
        {
            UpdateClock(forceRebuild: false);
            if (!_clockTimer.IsEnabled) _clockTimer.Start();
            if (!_hoverTimer.IsEnabled) _hoverTimer.Start();
        }
        else
        {
            if (_clockTimer.IsEnabled) _clockTimer.Stop();
            if (_hoverTimer.IsEnabled) _hoverTimer.Stop();
        }
    }

    private (double Outer, double Rim, double DateSize, double DateOuter, double DateRim, Typeface DateFace) GetStyleMetrics()
    {
        return _clockStyle switch
        {
            "video" => (4.4, 1.25, 13.5, 1.65, 0.55, _roundedTypeface),
            "outlined" => (3.1, 1.15, 15.0, 1.50, 0.55, _standardTypeface),
            _ => (1.45, 0.75, 15.0, 0.95, 0.45, _standardTypeface)
        };
    }

    private void InvalidateSecondsCache()
    {
        Array.Clear(_secCache, 0, _secCache.Length);
        _secCacheStyle = "";
        _secCacheDpi = -1;
    }

    private CachedGlyph GetCachedSecondsGlyph(int second, double dpi)
    {
        var m = GetStyleMetrics();
        if (!string.Equals(_secCacheStyle, _clockStyle, StringComparison.Ordinal) || Math.Abs(_secCacheDpi - dpi) > 0.01)
        {
            InvalidateSecondsCache();
            _secCacheStyle = _clockStyle;
            _secCacheDpi = dpi;

            // Compute one fixed constant width from widest digits so seconds never cause SizeChanged jitter
            var g00 = BuildCrystalGeometry(" • 00", m.DateFace, m.DateSize, m.DateOuter, 2.0, dpi);
            var g88 = BuildCrystalGeometry(" • 88", m.DateFace, m.DateSize, m.DateOuter, 2.0, dpi);
            _secMaxWidth = Math.Ceiling(Math.Max(g00?.Width ?? 40, g88?.Width ?? 40));
            _secHeight = Math.Ceiling(Math.Max(g00?.Height ?? 22, g88?.Height ?? 22));
            _secCache[0] = g00;
        }

        int idx = Math.Clamp(second, 0, 59);
        var entry = _secCache[idx];
        if (entry == null)
        {
            entry = BuildCrystalGeometry($" • {idx:D2}", m.DateFace, m.DateSize, m.DateOuter, 2.0, dpi);
            _secCache[idx] = entry;
        }
        return entry!;
    }

    private void UpdateSecondsDisplay(int second, double dpi, bool updateBrushes)
    {
        var g = GetCachedSecondsGlyph(second, dpi);
        if (g == null) return;

        var m = GetStyleMetrics();
        if (_clockStyle == "video")
        {
            if (Math.Abs(VideoDateSecCanvas.Width - _secMaxWidth) > 0.1) VideoDateSecCanvas.Width = _secMaxWidth;
            if (Math.Abs(VideoDateSecCanvas.Height - _secHeight) > 0.1) VideoDateSecCanvas.Height = _secHeight;
            if (_videoSecOuterPath != null && _videoSecFillPath != null && _videoSecRimPath != null)
            {
                _videoSecOuterPath.Data = g.OuterRing;
                _videoSecOuterPath.RenderTransform = g.Offset;
                _videoSecFillPath.Data = g.Glyph;
                _videoSecFillPath.RenderTransform = g.Offset;
                _videoSecRimPath.Data = g.Glyph;
                _videoSecRimPath.RenderTransform = g.Offset;
                if (updateBrushes)
                {
                    _videoSecOuterPath.Fill = _outerContourBrush;
                    _videoSecFillPath.Fill = _dateFillBrush;
                    _videoSecRimPath.Stroke = _rimBrush;
                    _videoSecRimPath.StrokeThickness = m.DateRim;
                }
            }
        }
        else
        {
            if (Math.Abs(StandardDateSecCanvas.Width - _secMaxWidth) > 0.1) StandardDateSecCanvas.Width = _secMaxWidth;
            if (Math.Abs(StandardDateSecCanvas.Height - _secHeight) > 0.1) StandardDateSecCanvas.Height = _secHeight;
            if (_stdSecOuterPath != null && _stdSecFillPath != null && _stdSecRimPath != null)
            {
                _stdSecOuterPath.Data = g.OuterRing;
                _stdSecOuterPath.RenderTransform = g.Offset;
                _stdSecFillPath.Data = g.Glyph;
                _stdSecFillPath.RenderTransform = g.Offset;
                _stdSecRimPath.Data = g.Glyph;
                _stdSecRimPath.RenderTransform = g.Offset;
                if (updateBrushes)
                {
                    _stdSecOuterPath.Fill = _outerContourBrush;
                    _stdSecFillPath.Fill = _dateFillBrush;
                    _stdSecRimPath.Stroke = _rimBrush;
                    _stdSecRimPath.StrokeThickness = m.DateRim;
                }
            }
        }
    }

    private void UpdateClock(bool forceRebuild)
    {
        var now = DateTime.Now;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var m = GetStyleMetrics();

        int dayKey = now.Year * 10000 + now.Month * 100 + now.Day;
        bool dayChanged = dayKey != _lastDayKey;
        if (dayChanged)
        {
            _lastDayKey = dayKey;
            string dayName = VnDays[(int)now.DayOfWeek];
            _cachedDatePrefix = $"{dayName}, {now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}";
        }

        if (_clockStyle == "video")
        {
            _colonDim = !_colonDim;
            VideoColonCanvas.Opacity = _colonDim ? 0.50 : 1.0;
        }

        // Zero-allocation in-place seconds update (constant width -> zero SizeChanged jitter)
        UpdateSecondsDisplay(now.Second, dpi, updateBrushes: forceRebuild);

        if (dayChanged || forceRebuild)
        {
            if (_clockStyle == "video")
            {
                RenderCrystalText(VideoDatePrefixCanvas, _cachedDatePrefix, m.DateFace, m.DateSize, _dateFillBrush, _outerContourBrush, m.DateOuter, _rimBrush, m.DateRim, 2.0, dpi);
            }
            else
            {
                RenderCrystalText(StandardDatePrefixCanvas, _cachedDatePrefix, m.DateFace, m.DateSize, _dateFillBrush, _outerContourBrush, m.DateOuter, _rimBrush, m.DateRim, 2.0, dpi);
            }
        }

        string hh = now.ToString("HH", CultureInfo.InvariantCulture);
        string mm = now.ToString("mm", CultureInfo.InvariantCulture);
        string hm = $"{hh}:{mm}";
        if (!forceRebuild && string.Equals(hm, _lastHm, StringComparison.Ordinal)) return;
        _lastHm = hm;

        if (_clockStyle == "video")
        {
            RenderCrystalText(VideoHourCanvas, hh, _roundedTypeface, 70, _digitFillBrush, _outerContourBrush, m.Outer, _rimBrush, m.Rim, 3.0, dpi);
            RenderCrystalText(VideoColonCanvas, ":", _roundedTypeface, 66, _colonFillBrush, _outerContourBrush, 3.8, _colonRimBrush, 1.15, 2.5, dpi);
            RenderCrystalText(VideoMinCanvas, mm, _roundedTypeface, 70, _digitFillBrush, _outerContourBrush, m.Outer, _rimBrush, m.Rim, 3.0, dpi);
        }
        else
        {
            RenderCrystalText(StandardGlyphCanvas, hm, _standardTypeface, 68, _digitFillBrush, _outerContourBrush, m.Outer, _rimBrush, m.Rim, 3.0, dpi);
        }
    }

    private static CachedGlyph? BuildCrystalGeometry(
        string text,
        Typeface typeface,
        double fontSize,
        double outerThicknessDip,
        double pad,
        double dpi)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            Brushes.White,
            dpi);

        var glyphGeom = ft.BuildGeometry(new Point(0, 0));
        var bounds = glyphGeom.Bounds;
        if (bounds.IsEmpty) return null;
        if (glyphGeom.CanFreeze) glyphGeom.Freeze();

        var widenPen = new Pen(Brushes.Black, Math.Max(0.2, outerThicknessDip * 2.0))
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        widenPen.Freeze();

        var widened = glyphGeom.GetWidenedPathGeometry(widenPen, 0.12, ToleranceType.Absolute);
        var outerRing = new CombinedGeometry(GeometryCombineMode.Exclude, widened, glyphGeom);
        if (outerRing.CanFreeze) outerRing.Freeze();

        double totalPad = pad + outerThicknessDip;
        double cw = Math.Ceiling(bounds.Width + totalPad * 2);
        double ch = Math.Ceiling(bounds.Height + totalPad * 2);
        var tg = new TranslateTransform(-bounds.Left + totalPad, -bounds.Top + totalPad);
        tg.Freeze();

        return new CachedGlyph(outerRing, glyphGeom, tg, cw, ch);
    }

    private static void RenderCrystalText(
        Canvas canvas,
        string text,
        Typeface typeface,
        double fontSize,
        Brush fill,
        Brush outerContour,
        double outerThicknessDip,
        Brush rimBrush,
        double rimThicknessDip,
        double pad,
        double dpi)
    {
        canvas.Children.Clear();
        var g = BuildCrystalGeometry(text, typeface, fontSize, outerThicknessDip, pad, dpi);
        if (g == null) return;

        canvas.Width = g.Width;
        canvas.Height = g.Height;

        // 1. Pure outer-only bold contour (zero dark bleed into transparent glyph interior!)
        canvas.Children.Add(new Path
        {
            Data = g.OuterRing,
            Fill = outerContour,
            RenderTransform = g.Offset
        });

        // 2. Ultra-clear sheer crystal interior fill
        canvas.Children.Add(new Path
        {
            Data = g.Glyph,
            Fill = fill,
            RenderTransform = g.Offset
        });

        // 3. Crisp inner crystal edge rim highlight
        if (rimThicknessDip > 0.05)
        {
            canvas.Children.Add(new Path
            {
                Data = g.Glyph,
                Stroke = rimBrush,
                StrokeThickness = rimThicknessDip,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                RenderTransform = g.Offset
            });
        }
    }

    private static Color BuildBoldOutlineColor(Color c)
    {
        double r = c.R / 255.0;
        double g = c.G / 255.0;
        double b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) * 0.5;
        double h = 210.0;
        double s = 0.0;
        if (Math.Abs(max - min) > 1e-5)
        {
            double d = max - min;
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            if (max == r) h = ((g - b) / d + (g < b ? 6.0 : 0.0)) * 60.0;
            else if (max == g) h = ((b - r) / d + 2.0) * 60.0;
            else h = ((r - g) / d + 4.0) * 60.0;
            if (h < 0) h += 360.0;
        }

        double outS = Math.Clamp(Math.Max(s, 0.48) * 1.15, 0.48, 0.88);
        const double outL = 0.27;
        double ch = (1.0 - Math.Abs(2.0 * outL - 1.0)) * outS;
        double x = ch * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = outL - ch * 0.5;
        double r1 = 0, g1 = 0, b1 = 0;
        if (h < 60) { r1 = ch; g1 = x; }
        else if (h < 120) { r1 = x; g1 = ch; }
        else if (h < 180) { g1 = ch; b1 = x; }
        else if (h < 240) { g1 = x; b1 = ch; }
        else if (h < 300) { r1 = x; b1 = ch; }
        else { r1 = ch; b1 = x; }
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round((r1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((g1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((b1 + m) * 255.0), 0, 255));
    }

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
