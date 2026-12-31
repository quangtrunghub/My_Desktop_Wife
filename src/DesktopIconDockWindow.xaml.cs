using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MyDesktopWife.Services;

namespace MyDesktopWife;

/// <summary>
/// Compact borderless translucent dock floating above the Taskbar that holds all Windows Desktop icons
/// while Live Wallpaper Mode is active. Stays above Live Wallpaper and behind normal app windows,
/// supports Ctrl + MouseWheel horizontal glide, double-click to launch, and Del key to recycle selected item.
/// </summary>
public partial class DesktopIconDockWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const int WM_ENDSESSION = 0x0016;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private static readonly IntPtr HWND_BOTTOM = new(1);
    private static readonly IntPtr HWND_TOP = new(0);

    private const int VK_LBUTTON = 0x01;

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

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    private const double TileStride = 52.0; // 48px tile width + 4px horizontal margin

    private readonly DesktopIconService _iconService;
    private readonly Action _openSettingsAction;
    private readonly Action? _openCarouselAction;
    private readonly Action? _toggleClockTopMostAction;
    private readonly Action<string>? _setVisualizerStyleAction;
    private readonly Action? _toggleScheduleEnabledAction;
    private readonly Action? _toggleWaterEnabledAction;
    private readonly Func<IReadOnlyList<string>>? _getIconOrder;
    private readonly Action<List<string>>? _saveIconOrder;
    private readonly DispatcherTimer _zOrderTimer;
    private readonly DispatcherTimer _holdDragTimer;
    private readonly DispatcherTimer _autoScrollTimer;
    private readonly DispatcherTimer _dragWatchTimer;
    private readonly ObservableCollection<DesktopIconItem> _items = new();

    public bool AllowClose { get; set; }
    public event Action? EffectiveWorkAreaChanged;

    public readonly record struct DockLayoutMetrics(
        double DockWidthDip,
        double DockHeightDip,
        double DockScale,
        double GapAboveBottomDip,
        double ScaleX,
        double ScaleY,
        int PhysLeft,
        int PhysTop,
        int PhysWidth,
        int PhysHeight);

    private IntPtr _hwnd;
    private IntPtr _lastForegroundHwnd;
    private System.Windows.Forms.Screen? _lastScreen;
    private System.Drawing.Rectangle _lastEffectiveWork;
    private System.Drawing.Rectangle _lastAppliedPhysBounds;
    private double _lastAppliedDockScale = 1.0;
    private bool _isRepositioning;
    private readonly StringBuilder _clsBuf = new(64);
    private bool _desktopForeground;
    private bool _suppressBottomLock;

    private DesktopIconItem? _selectedItem;
    private DesktopIconItem? _pressedItem;
    private Point _pressPos;
    private DateTime _pressUtc;
    private bool _isDraggingIcon;
    private int _dragStartIndex = -1;
    private int _dragCurrentIndex = -1;
    private int _refreshVersion;
    private double _autoScrollSpeed;

    private double _targetScrollX;
    private bool _isScrollAnimating;

    public DesktopIconDockWindow(
        DesktopIconService iconService,
        Action openSettingsAction,
        Action? openCarouselAction = null,
        Action? toggleClockTopMostAction = null,
        Action<string>? setVisualizerStyleAction = null,
        Action? toggleScheduleEnabledAction = null,
        Action? toggleWaterEnabledAction = null,
        Func<IReadOnlyList<string>>? getIconOrder = null,
        Action<List<string>>? saveIconOrder = null)
    {
        InitializeComponent();
        _iconService = iconService;
        _openSettingsAction = openSettingsAction;
        _openCarouselAction = openCarouselAction;
        _toggleClockTopMostAction = toggleClockTopMostAction;
        _setVisualizerStyleAction = setVisualizerStyleAction;
        _toggleScheduleEnabledAction = toggleScheduleEnabledAction;
        _toggleWaterEnabledAction = toggleWaterEnabledAction;
        _getIconOrder = getIconOrder;
        _saveIconOrder = saveIconOrder;

        IconsItemsControl.ItemsSource = _items;

        _iconService.DesktopFilesChanged += () => Dispatcher.BeginInvoke(RefreshIcons);

        _zOrderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        _zOrderTimer.Tick += ZOrderTimer_Tick;

        _holdDragTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _holdDragTimer.Tick += HoldDragTimer_Tick;

        _autoScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(24) };
        _autoScrollTimer.Tick += AutoScrollTimer_Tick;

        _dragWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _dragWatchTimer.Tick += DragWatchTimer_Tick;

        SizeChanged += (_, _) => UpdateScrollIndicators();
        Deactivated += (_, _) =>
        {
            if (_isDraggingIcon) EndIconDrag(commit: true);
            ClearSelection();
        };
        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            RefreshIcons();
            SendToDesktopLayer();
            _zOrderTimer.Start();
        };
        Closed += (_, _) =>
        {
            _zOrderTimer.Stop();
            _holdDragTimer.Stop();
            _autoScrollTimer.Stop();
            _dragWatchTimer.Stop();
            StopScrollAnimation();
        };
    }

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        var ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
        ex |= WS_EX_TOOLWINDOW;
        SetWindowLong(_hwnd, GWL_EXSTYLE, ex);

        var src = HwndSource.FromHwnd(_hwnd);
        src?.AddHook(WndProc);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            return;
        }
        base.OnClosing(e);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_ENDSESSION && wParam != IntPtr.Zero)
        {
            DesktopIconService.RestoreNativeDesktopIcons(force: true);
        }
        else if (msg == WM_WINDOWPOSCHANGING && !_desktopForeground && !_suppressBottomLock)
        {
            var wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            if ((wp.flags & 0x0004 /* SWP_NOZORDER */) == 0)
            {
                wp.hwndInsertAfter = HWND_BOTTOM;
                Marshal.StructureToPtr(wp, lParam, false);
            }
        }
        return IntPtr.Zero;
    }

    private void ZOrderTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible || _hwnd == IntPtr.Zero) return;

        // Re-hide native desktop icons if Explorer or another process re-showed them while Dock is active
        if (!AllowClose && DesktopIconService.IsAnyNativeIconListVisible())
        {
            DesktopIconService.SetNativeDesktopIconsVisible(false);
        }

        // Track Taskbar auto-hide / position / work-area changes cleanly
        var primary = System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens[0];
        var info = TaskbarLayoutHelper.GetLiveMonitorInfo(primary);
        var desiredInterval = info.IsTaskbarAutoHide ? TimeSpan.FromMilliseconds(450) : TimeSpan.FromMilliseconds(1000);
        if (_zOrderTimer.Interval != desiredInterval)
        {
            _zOrderTimer.Interval = desiredInterval;
        }
        if (!_lastEffectiveWork.IsEmpty && info.EffectiveWork != _lastEffectiveWork)
        {
            PositionOnMonitor(primary, force: true);
            EffectiveWorkAreaChanged?.Invoke();
        }

        IntPtr fg = GetForegroundWindow();
        if (fg == _lastForegroundHwnd) return;
        _lastForegroundHwnd = fg;

        bool nowDesktopFg = IsDesktopForegroundWindow(fg);
        if (nowDesktopFg != _desktopForeground)
        {
            _desktopForeground = nowDesktopFg;
            if (_desktopForeground)
            {
                _suppressBottomLock = true;
                SetWindowPos(_hwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                _suppressBottomLock = false;
            }
            else
            {
                SendToDesktopLayer();
            }
        }
    }

    private bool IsDesktopForegroundWindow(IntPtr fg)
    {
        if (fg == IntPtr.Zero) return false;
        _clsBuf.Clear();
        GetClassName(fg, _clsBuf, _clsBuf.Capacity);
        var cls = _clsBuf.ToString();
        return cls is "Progman" or "WorkerW";
    }

    public void SendToDesktopLayer()
    {
        if (_hwnd == IntPtr.Zero) return;
        SetWindowPos(_hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_lastScreen != null && !_isRepositioning)
        {
            var screen = _lastScreen;
            Dispatcher.BeginInvoke(() => PositionOnMonitor(screen, force: true));
        }
    }

    public static DockLayoutMetrics ComputeDockLayout(System.Windows.Forms.Screen screen)
        => ComputeDockLayout(TaskbarLayoutHelper.GetLiveMonitorInfo(screen));

    internal static DockLayoutMetrics ComputeDockLayout(MonitorLayoutInfo info)
    {
        var scaleX = info.ScaleX;
        var scaleY = info.ScaleY;
        var wa = info.EffectiveWork;

        double workWDip = Math.Max(360, wa.Width / scaleX);
        double workHDip = Math.Max(240, wa.Height / scaleY);
        double refW = Math.Min(workWDip, workHDip * 1.78);
        double dockScale = Math.Round(Math.Clamp(1.0 + (refW - 1460.0) / 2900.0, 0.95, 1.30), 3);
        double dockHDip = Math.Round(60.0 * dockScale);
        double minW = Math.Min(420 * dockScale, workWDip * 0.80);
        double maxW = Math.Min(1620, workWDip * 0.75);
        double dockWDip = Math.Clamp(Math.Round(workWDip * 0.58), minW, Math.Max(minW, maxW));
        double gapAboveBottomDip = Math.Clamp(Math.Round(workHDip * 0.02), 14, 24);

        int physW = (int)Math.Round(dockWDip * scaleX);
        int physH = (int)Math.Round(dockHDip * scaleY);
        int physLeft = wa.Left + (wa.Width - physW) / 2;
        int physTop = wa.Bottom - physH - (int)Math.Round(gapAboveBottomDip * scaleY);

        return new DockLayoutMetrics(dockWDip, dockHDip, dockScale, gapAboveBottomDip, scaleX, scaleY, physLeft, physTop, physW, physH);
    }

    public void PositionOnMonitor(System.Windows.Forms.Screen screen, bool force = false)
    {
        if (_isRepositioning) return;
        _isRepositioning = true;
        try
        {
            _lastScreen = screen;
            var info = TaskbarLayoutHelper.GetLiveMonitorInfo(screen);
            var m = ComputeDockLayout(info);
            _lastEffectiveWork = info.EffectiveWork;

            var physRect = new System.Drawing.Rectangle(m.PhysLeft, m.PhysTop, m.PhysWidth, m.PhysHeight);
            if (!force && _hwnd != IntPtr.Zero && physRect == _lastAppliedPhysBounds
                && Math.Abs(m.DockScale - _lastAppliedDockScale) <= 0.002)
                return;

            if (Math.Abs(m.DockScale - _lastAppliedDockScale) > 0.002)
            {
                _lastAppliedDockScale = m.DockScale;
                var st = new ScaleTransform(m.DockScale, m.DockScale);
                st.Freeze();
                DockRoot.LayoutTransform = st;
            }

            // Set DIP bounds (works before Show() so HWND spawns directly at target monitor DPI)
            Width = m.DockWidthDip;
            Height = m.DockHeightDip;
            Left = m.PhysLeft / m.ScaleX;
            Top = m.PhysTop / m.ScaleY;

            if (_hwnd != IntPtr.Zero)
            {
                SetWindowPos(_hwnd, _desktopForeground ? HWND_TOP : HWND_BOTTOM, m.PhysLeft, m.PhysTop, m.PhysWidth, m.PhysHeight, SWP_NOACTIVATE);
            }
            _lastAppliedPhysBounds = physRect;

            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateScrollIndicators);
        }
        finally
        {
            _isRepositioning = false;
        }
    }

    public void RefreshIcons()
    {
        if (_isDraggingIcon) EndIconDrag(commit: true);
        int ver = Interlocked.Increment(ref _refreshVersion);
        var savedOrder = _getIconOrder?.Invoke()?.ToList();

        // Run on a background STA thread: Windows Shell .url shortcut icon handlers require STA!
        var worker = new Thread(() =>
        {
            try
            {
                var list = _iconService.LoadDesktopItems();
                if (savedOrder != null && savedOrder.Count > 0)
                {
                    var orderMap = new Dictionary<string, int>(savedOrder.Count, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < savedOrder.Count; i++)
                    {
                        if (!orderMap.ContainsKey(savedOrder[i]))
                            orderMap[savedOrder[i]] = i;
                    }
                    list = list
                        .Select((item, origIdx) => (Item: item, Rank: orderMap.TryGetValue(item.OrderKey, out var r) ? r : int.MaxValue, OrigIdx: origIdx))
                        .OrderBy(x => x.Rank)
                        .ThenBy(x => x.OrigIdx)
                        .Select(x => x.Item)
                        .ToList();
                }

                Dispatcher.BeginInvoke(() =>
                {
                    if (ver != Volatile.Read(ref _refreshVersion) || !IsLoaded || _isDraggingIcon) return;
                    _selectedItem = null;
                    _items.Clear();
                    foreach (var item in list)
                    {
                        _items.Add(item);
                    }
                    Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateScrollIndicators);
                });
            }
            catch { }
        })
        {
            IsBackground = true
        };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    private void Dock_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        bool isCtrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        e.Handled = true;

        if (IconScroller.ScrollableWidth <= 0.5) return;

        double multiplier = isCtrl ? 0.90 : 0.65;
        double start = _isScrollAnimating ? _targetScrollX : IconScroller.HorizontalOffset;
        _targetScrollX = Math.Clamp(start - e.Delta * multiplier, 0, IconScroller.ScrollableWidth);
        StartScrollAnimation();
    }

    private void Dock_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isDraggingIcon && e.Key == Key.Escape)
        {
            e.Handled = true;
            EndIconDrag(commit: false);
            return;
        }
        if (e.Key == Key.Delete && _selectedItem != null && !_selectedItem.IsRecycleBin)
        {
            e.Handled = true;
            if (DesktopIconService.RecycleItem(_selectedItem))
            {
                RefreshIcons();
            }
        }
    }

    private void ScrollLeft_Click(object sender, RoutedEventArgs e)
    {
        if (IconScroller.ScrollableWidth <= 0.5) return;
        double start = _isScrollAnimating ? _targetScrollX : IconScroller.HorizontalOffset;
        _targetScrollX = Math.Clamp(start - 156, 0, IconScroller.ScrollableWidth);
        StartScrollAnimation();
    }

    private void ScrollRight_Click(object sender, RoutedEventArgs e)
    {
        if (IconScroller.ScrollableWidth <= 0.5) return;
        double start = _isScrollAnimating ? _targetScrollX : IconScroller.HorizontalOffset;
        _targetScrollX = Math.Clamp(start + 156, 0, IconScroller.ScrollableWidth);
        StartScrollAnimation();
    }

    private void StartScrollAnimation()
    {
        if (_isScrollAnimating) return;
        _isScrollAnimating = true;
        CompositionTarget.Rendering += ScrollAnimation_Tick;
    }

    private void StopScrollAnimation()
    {
        if (!_isScrollAnimating) return;
        _isScrollAnimating = false;
        CompositionTarget.Rendering -= ScrollAnimation_Tick;
    }

    private void ScrollAnimation_Tick(object? sender, EventArgs e)
    {
        double cur = IconScroller.HorizontalOffset;
        double diff = _targetScrollX - cur;
        if (Math.Abs(diff) < 0.6)
        {
            IconScroller.ScrollToHorizontalOffset(_targetScrollX);
            StopScrollAnimation();
            UpdateScrollIndicators();
            return;
        }
        IconScroller.ScrollToHorizontalOffset(cur + diff * 0.24);
        UpdateScrollIndicators();
    }

    private void IconScroller_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        UpdateScrollIndicators();
    }

    private void UpdateScrollIndicators()
    {
        double scrollable = IconScroller.ScrollableWidth;
        double viewport = IconScroller.ViewportWidth;
        double extent = IconScroller.ExtentWidth;
        double offset = IconScroller.HorizontalOffset;

        bool canScroll = scrollable > 2;
        LeftArrowBtn.Visibility = canScroll ? Visibility.Visible : Visibility.Collapsed;
        RightArrowBtn.Visibility = canScroll ? Visibility.Visible : Visibility.Collapsed;
        LeftArrowBtn.Opacity = offset > 2 ? 1.0 : 0.3;
        RightArrowBtn.Opacity = offset < scrollable - 2 ? 1.0 : 0.3;

        ScrollTrack.Visibility = canScroll ? Visibility.Visible : Visibility.Collapsed;
        if (canScroll && extent > 0 && ScrollTrack.ActualWidth > 10)
        {
            double trackW = ScrollTrack.ActualWidth;
            double thumbW = Math.Clamp(trackW * (viewport / extent), 22, trackW);
            double thumbX = (trackW - thumbW) * (offset / scrollable);
            ScrollThumb.Width = thumbW;
            Canvas.SetLeft(ScrollThumb, thumbX);
        }
    }

    public void ApplyAccentColor(Color accent)
    {
        ScrollThumb.Background = FreezeBrush(Color.FromArgb(190, accent.R, accent.G, accent.B));
    }

    private void HoldDragTimer_Tick(object? sender, EventArgs e)
    {
        _holdDragTimer.Stop();
        if (_pressedItem != null && Mouse.LeftButton == MouseButtonState.Pressed)
        {
            BeginIconDrag(_pressedItem);
        }
    }

    private void AutoScrollTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isDraggingIcon || Math.Abs(_autoScrollSpeed) < 0.1 || IconScroller.ScrollableWidth <= 0.5)
        {
            _autoScrollTimer.Stop();
            return;
        }
        double nextOff = Math.Clamp(IconScroller.HorizontalOffset + _autoScrollSpeed, 0, IconScroller.ScrollableWidth);
        IconScroller.ScrollToHorizontalOffset(nextOff);
        UpdateDragAtMousePosition(Mouse.GetPosition(IconScroller));
        UpdateScrollIndicators();
    }

    private void ClearAllDraggingFlags()
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].IsDragging) _items[i].IsDragging = false;
        }
    }

    private void ClearSelection()
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].IsSelected) _items[i].IsSelected = false;
        }
        _selectedItem = null;
    }

    private void DragWatchTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isDraggingIcon)
        {
            _dragWatchTimer.Stop();
            return;
        }
        if ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0)
        {
            EndIconDrag(commit: true);
        }
    }

    private void BeginIconDrag(DesktopIconItem item)
    {
        int idx = _items.IndexOf(item);
        if (idx < 0 || _items.Count <= 1) return;

        StopScrollAnimation();
        ClearAllDraggingFlags();
        _isDraggingIcon = true;
        _dragStartIndex = idx;
        _dragCurrentIndex = idx;
        item.IsDragging = true;
        Cursor = Cursors.SizeWE;
        CaptureMouse();
        _dragWatchTimer.Start();
    }

    private void UpdateDragAtMousePosition(Point posInScroller)
    {
        if (!_isDraggingIcon || _items.Count <= 1) return;

        double contentX = IconScroller.HorizontalOffset + posInScroller.X;
        int targetIdx = Math.Clamp((int)Math.Floor(contentX / TileStride), 0, _items.Count - 1);
        if (targetIdx != _dragCurrentIndex)
        {
            _items.Move(_dragCurrentIndex, targetIdx);
            _dragCurrentIndex = targetIdx;
        }

        double speed = 0;
        if (IconScroller.ScrollableWidth > 2)
        {
            double vw = IconScroller.ViewportWidth;
            if (posInScroller.X < 40)
                speed = -Math.Clamp((40 - posInScroller.X) * 0.45, 4, 16);
            else if (posInScroller.X > vw - 40)
                speed = Math.Clamp((posInScroller.X - (vw - 40)) * 0.45, 4, 16);
        }

        _autoScrollSpeed = speed;
        if (Math.Abs(speed) > 0.1)
        {
            if (!_autoScrollTimer.IsEnabled) _autoScrollTimer.Start();
        }
        else if (_autoScrollTimer.IsEnabled)
        {
            _autoScrollTimer.Stop();
        }
    }

    private void EndIconDrag(bool commit)
    {
        _holdDragTimer.Stop();
        _autoScrollTimer.Stop();
        _dragWatchTimer.Stop();
        _autoScrollSpeed = 0;

        bool wasDragging = _isDraggingIcon;
        if (wasDragging)
        {
            _isDraggingIcon = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            Cursor = Cursors.Arrow;

            if (_pressedItem != null)
            {
                if (!commit && _dragCurrentIndex >= 0 && _dragStartIndex >= 0 && _dragCurrentIndex != _dragStartIndex)
                {
                    _items.Move(_dragCurrentIndex, _dragStartIndex);
                }
                else if (commit && _dragCurrentIndex != _dragStartIndex)
                {
                    _saveIconOrder?.Invoke(_items.Select(x => x.OrderKey).ToList());
                }
            }
        }

        ClearAllDraggingFlags();
        if (wasDragging) ClearSelection();

        _pressedItem = null;
        _dragStartIndex = -1;
        _dragCurrentIndex = -1;
    }

    private void Dock_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isDraggingIcon)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndIconDrag(commit: true);
                return;
            }
            UpdateDragAtMousePosition(e.GetPosition(IconScroller));
            return;
        }

        if (_pressedItem == null) return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _holdDragTimer.Stop();
            _pressedItem = null;
            return;
        }

        var pos = e.GetPosition(DockRoot);
        double dist = Math.Abs(pos.X - _pressPos.X) + Math.Abs(pos.Y - _pressPos.Y);
        if (dist >= 14 && (DateTime.UtcNow - _pressUtc).TotalMilliseconds >= 100)
        {
            _holdDragTimer.Stop();
            BeginIconDrag(_pressedItem);
        }
    }

    private void Dock_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressedItem != null || _isDraggingIcon)
        {
            EndIconDrag(commit: true);
        }
    }

    private void Dock_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDraggingIcon)
        {
            EndIconDrag(commit: true);
        }
    }

    private void IconTile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border border && border.Tag is DesktopIconItem item)
        {
            if (_isDraggingIcon) EndIconDrag(commit: true);
            _holdDragTimer.Stop();
            ClearSelection();
            _selectedItem = item;
            item.IsSelected = true;
            Focus();

            if (e.ClickCount == 2)
            {
                _pressedItem = null;
                e.Handled = true;
                DesktopIconService.LaunchItem(item);
                return;
            }

            _pressedItem = item;
            _pressPos = e.GetPosition(DockRoot);
            _pressUtc = DateTime.UtcNow;
            _holdDragTimer.Start();
        }
    }

    private void IconMenuOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.Tag is DesktopIconItem item)
            DesktopIconService.LaunchItem(item);
    }

    private void IconMenuLocation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.Tag is DesktopIconItem item)
            DesktopIconService.OpenItemLocation(item);
    }

    private void IconMenuDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.Tag is DesktopIconItem item && !item.IsRecycleBin)
        {
            if (DesktopIconService.RecycleItem(item))
                RefreshIcons();
        }
    }

    private void IconMenuCarousel_Click(object sender, RoutedEventArgs e) => _openCarouselAction?.Invoke();
    private void IconMenuClockTopMost_Click(object sender, RoutedEventArgs e) => _toggleClockTopMostAction?.Invoke();
    private void IconMenuToggleSchedule_Click(object sender, RoutedEventArgs e) => _toggleScheduleEnabledAction?.Invoke();
    private void IconMenuToggleWater_Click(object sender, RoutedEventArgs e) => _toggleWaterEnabledAction?.Invoke();
    private void IconMenuVizStyle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi && mi.Tag is string style)
            _setVisualizerStyleAction?.Invoke(style);
    }
    private void IconMenuRefresh_Click(object sender, RoutedEventArgs e) => RefreshIcons();
    private void IconMenuSettings_Click(object sender, RoutedEventArgs e) => _openSettingsAction();
}
