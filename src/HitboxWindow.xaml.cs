using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MyDesktopWife;

public partial class HitboxWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int VK_LBUTTON = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static readonly SolidColorBrush InvisibleHitBrush = FreezeBrush(Color.FromArgb(1, 0, 0, 0));
    private static readonly SolidColorBrush PreviewFillBrush = FreezeBrush(Color.FromArgb(46, 230, 168, 200));
    private static readonly SolidColorBrush PreviewStrokeBrush = FreezeBrush(Color.FromArgb(220, 238, 176, 210));

    private readonly MainWindow _mainWindow;
    private readonly DispatcherTimer _holdTimer;
    private readonly DispatcherTimer _flashTimer;

    private bool _persistentOutline;
    private bool _temporaryFlash;

    private bool _mouseDown;
    private bool _isDragging;
    private bool _isForceDrag;
    private bool _isShootingHold;
    private Point _startCursorDip;
    private Point _lastCursorDip;

    public HitboxWindow(MainWindow mainWindow)
    {
        InitializeComponent();
        _mainWindow = mainWindow;

        _holdTimer = new DispatcherTimer();
        _holdTimer.Tick += HoldTimer_Tick;

        _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _flashTimer.Tick += (_, _) =>
        {
            _flashTimer.Stop();
            _temporaryFlash = false;
            ApplyOutlineVisual();
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            exStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
        };

        Closed += (_, _) =>
        {
            _holdTimer.Stop();
            _flashTimer.Stop();
        };
    }

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public void UpdateBounds(double centerDipX, double centerDipY, double widthDip, double heightDip)
    {
        var w = Math.Max(34, Math.Round(widthDip));
        var h = Math.Max(34, Math.Round(heightDip));
        Width = w;
        Height = h;
        Left = Math.Round(centerDipX - w * 0.5);
        Top = Math.Round(centerDipY - h * 0.5);
    }

    public void SetPersistentOutline(bool visible)
    {
        _persistentOutline = visible;
        ApplyOutlineVisual();
    }

    public void FlashOutlineTemporarily()
    {
        _temporaryFlash = true;
        ApplyOutlineVisual();
        _flashTimer.Stop();
        _flashTimer.Start();
    }

    public void ForceResetPointerState()
    {
        _mouseDown = false;
        _isDragging = false;
        _isShootingHold = false;
        _holdTimer.Stop();
        if (HitboxEllipse.IsMouseCaptured)
        {
            HitboxEllipse.ReleaseMouseCapture();
        }
    }

    private void ApplyOutlineVisual()
    {
        var show = _persistentOutline || _temporaryFlash;
        if (show)
        {
            HitboxEllipse.Fill = PreviewFillBrush;
            HitboxEllipse.Stroke = PreviewStrokeBrush;
            CenterDot.Visibility = Visibility.Visible;
        }
        else
        {
            HitboxEllipse.Fill = InvisibleHitBrush;
            HitboxEllipse.Stroke = Brushes.Transparent;
            CenterDot.Visibility = Visibility.Collapsed;
        }
    }

    private Point GetCursorDip()
    {
        if (!GetCursorPos(out var pt)) return new Point(Left + Width * 0.5, Top + Height * 0.5);
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget != null)
        {
            return src.CompositionTarget.TransformFromDevice.Transform(new Point(pt.X, pt.Y));
        }
        return new Point(pt.X, pt.Y);
    }

    private void HoldTimer_Tick(object? sender, EventArgs e)
    {
        _holdTimer.Stop();
        if (_mouseDown && !_isDragging && _mainWindow.IsCurrentSkinCombat)
        {
            _isShootingHold = true;
            _mainWindow.BeginHoldShootFromHitbox();
        }
    }

    private void HitboxEllipse_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _mouseDown = true;
        _isDragging = false;
        _isShootingHold = false;
        _isForceDrag = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        _startCursorDip = _lastCursorDip = GetCursorDip();
        HitboxEllipse.CaptureMouse();

        if (_isForceDrag)
        {
            _isDragging = true;
            return;
        }

        if (_mainWindow.IsCurrentSkinCombat)
        {
            var holdMs = _mainWindow.IsPositionLocked ? 140 : 340;
            _holdTimer.Stop();
            _holdTimer.Interval = TimeSpan.FromMilliseconds(holdMs);
            _holdTimer.Start();
        }
    }

    private void HitboxEllipse_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_mouseDown || _isShootingHold) return;

        if (!_mainWindow.IsPositionLocked || _isForceDrag)
        {
            var cur = GetCursorDip();
            if (!_isDragging && (Math.Abs(cur.X - _startCursorDip.X) > 4 || Math.Abs(cur.Y - _startCursorDip.Y) > 4))
            {
                _isDragging = true;
                _holdTimer.Stop();
            }

            if (_isDragging)
            {
                var dx = cur.X - _lastCursorDip.X;
                var dy = cur.Y - _lastCursorDip.Y;
                _lastCursorDip = cur;
                if (Math.Abs(dx) > 0.01 || Math.Abs(dy) > 0.01)
                {
                    _mainWindow.ApplyDragDeltaFromHitbox(dx, dy, _isForceDrag);
                }
            }
        }
    }

    private void HitboxEllipse_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        FinishLeftPointer();
    }

    private void HitboxEllipse_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_mouseDown) return;
        // During active shooting, ignore focus/capture jitter while left button is still held
        if (_isShootingHold && (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0)
        {
            return;
        }
        FinishLeftPointer();
    }

    private void FinishLeftPointer()
    {
        if (!_mouseDown) return;
        _mouseDown = false;
        _holdTimer.Stop();

        if (HitboxEllipse.IsMouseCaptured)
        {
            HitboxEllipse.ReleaseMouseCapture();
        }

        if (_isShootingHold)
        {
            _isShootingHold = false;
            _mainWindow.EndHoldShootFromHitbox();
        }
        else if (_isDragging)
        {
            _isDragging = false;
            _mainWindow.EndDragFromHitbox();
        }
        else
        {
            _mainWindow.TriggerQuickClickFromHitbox();
        }
    }

    private void HitboxEllipse_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _mainWindow.OpenContextMenuFromHitbox(this);
    }

    private void HitboxEllipse_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        _mainWindow.HandleWheelFromHitbox(e.Delta);
    }
}
