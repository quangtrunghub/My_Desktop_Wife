using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Threading;
using MyDesktopWife.Models;
using MyDesktopWife.Services;
using WpfColor = System.Windows.Media.Color;

namespace MyDesktopWife;

/// <summary>
/// Pure Win32 layered-window (CreateDIBSection + UpdateLayeredWindow) audio visualizer
/// spanning horizontally across the primary Windows Taskbar (Shell_TrayWnd).
///
/// - Renders strictly BEHIND every Taskbar icon, badge, and clock glyph via an exact
///   1:1 physical pixel-indexed opacity mask captured off-thread with PrintWindow(2).
///   Zero WPF OpacityMask bounding-box squishing and zero icon shadow projection.
/// - Colors mirror the wallpaper's exact 5-swatch palette from carousel.html
///   (no chaotic rainbow cycling) with 3D volumetric depth shading.
/// - Fast, crisp envelopes with zero ghost lag trails, sleeping at 0% CPU when silent.
/// </summary>
public sealed class TaskbarVisualizerWindow
{
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOPMOST = 0x00000008;

    private const int WM_DPICHANGED = 0x02E0;
    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint GW_HWNDPREV = 3;
    private const uint PW_RENDERFULLCONTENT = 2;
    private const uint ULW_ALPHA = 2;
    private const byte AC_SRC_OVER = 0;
    private const byte AC_SRC_ALPHA = 1;
    private const uint BI_RGB = 0;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private const int BandCount = 48;
    private const int KnotCount = 96;
    private const long AudioActiveWindowMs = 420;
    private const float SilenceEpsilon = 0.002f;

    private const long MaskWakeStaleMs = 1200;
    private const long MaskHoverIntervalMs = 700;
    private const long MaskIdleIntervalMs = 2600;
    private const long MaskFgSettleMs = 220;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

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

    private readonly record struct RgbF(float R, float G, float B);

    private sealed class MaskFrame
    {
        public readonly byte[] Bytes;
        public readonly int Width;
        public readonly int Height;
        public MaskFrame(byte[] bytes, int width, int height)
        {
            Bytes = bytes;
            Width = width;
            Height = height;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd,
        IntPtr hdcDst,
        ref POINT pptDst,
        ref SIZE psize,
        IntPtr hdcSrc,
        ref POINT pptSrc,
        int crKey,
        ref BLENDFUNCTION pblend,
        uint dwFlags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFOHEADER pbmi,
        uint usage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint offset);

    private sealed class OverlayNativeWindow : NativeWindow
    {
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DPICHANGED)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_WINDOWPOSCHANGING)
            {
                var wp = Marshal.PtrToStructure<WINDOWPOS>(m.LParam);
                if ((wp.flags & SWP_NOZORDER) == 0 && wp.hwndInsertAfter != HWND_TOPMOST)
                {
                    wp.hwndInsertAfter = HWND_TOPMOST;
                    Marshal.StructureToPtr(wp, m.LParam, false);
                }
            }
            base.WndProc(ref m);
        }
    }

    private readonly Dispatcher _dispatcher;
    private readonly OverlayNativeWindow _overlay = new();
    private readonly DispatcherTimer _renderTimer;
    private readonly DispatcherTimer _trackTimer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    // Thread-safe zero-allocation staging buffer filled from NAudio capture thread
    private readonly object _stagingLock = new();
    private readonly float[] _staging = new float[BandCount];
    private long _lastSpectrumTickMs;
    private int _hasNewSpectrum;
    private int _renderLoopAwake;
    private readonly Action _wakeAction;

    // Responsive audio dynamics (zero sluggish _lag ghost trails!)
    private readonly float[] _target = new float[BandCount];
    private readonly float[] _disp = new float[BandCount];
    private readonly float[] _sharp = new float[BandCount];
    private float _bassEnergy;
    private float _midEnergy;
    private float _highEnergy;
    private float _prevBass;
    private float _beatPulse;
    private double _lastRenderSec;
    private double _phase;
    private double _colorDrift;
    private double _lastLutDrift = -999.0;

    // GDI top-down 32-bit premultiplied DIB surface
    private IntPtr _memDc;
    private IntPtr _dibHandle;
    private IntPtr _oldBitmap;
    private IntPtr _dibBits;
    private int[] _frameBuf = Array.Empty<int>();
    private int _surfW;
    private int _surfH;

    // Per-column Catmull-Rom curve & gradient LUT buffers
    private readonly float[] _knot0 = new float[KnotCount];
    private readonly float[] _knot1 = new float[KnotCount];
    private readonly float[] _knot2 = new float[KnotCount];
    private readonly float[] _knotBot0 = new float[KnotCount];
    private readonly float[] _knotBot1 = new float[KnotCount];
    private readonly float[] _knotBot2 = new float[KnotCount];
    private readonly float[] _knotEnv = new float[KnotCount];

    private float[] _y0 = Array.Empty<float>();
    private float[] _y1 = Array.Empty<float>();
    private float[] _y2 = Array.Empty<float>();
    private float[] _bot0 = Array.Empty<float>();
    private float[] _bot1 = Array.Empty<float>();
    private float[] _bot2 = Array.Empty<float>();
    private float[] _invSlope1 = Array.Empty<float>();
    private float[] _invSlope2 = Array.Empty<float>();

    private RgbF[] _lutBack = Array.Empty<RgbF>();
    private RgbF[] _lutMid = Array.Empty<RgbF>();
    private RgbF[] _lutFront = Array.Empty<RgbF>();
    private RgbF[] _lutRimMid = Array.Empty<RgbF>();
    private RgbF[] _lutRimFront = Array.Empty<RgbF>();

    // Exact 5-color wallpaper palette (mirrors carousel.html dots & gradient pill)
    private bool _paletteDirty = true;
    private RgbF _sw1;
    private RgbF _sw2;
    private RgbF _sw3;
    private RgbF _sw4;
    private RgbF _sw5;
    private RgbF _swDeep;
    private RgbF _rim1;
    private RgbF _rim3;

    // Off-thread double-buffered 1:1 Taskbar occlusion mask
    private readonly object _captureLock = new();
    private System.Drawing.Bitmap? _captureBmp;
    private byte[]? _srcBytes;
    private readonly int[] _hist32k = new int[32768];
    private byte[]? _rawAlpha;
    private byte[]? _erodedAlpha;
    private byte[]? _scratchAlpha;
    private MaskFrame? _maskBufA;
    private MaskFrame? _maskBufB;
    private MaskFrame? _activeMaskFrame;
    private int _maskBufW;
    private int _maskBufH;
    private int _maskCaptureBusy;
    private long _lastMaskCaptureMs;

    private IntPtr _lastFgHwnd;
    private long _fgChangedAtMs;
    private bool _fgMaskRefreshed = true;

    private IntPtr _trayHwnd;
    private bool _enabled;
    private bool _isVisible;
    private bool _isActivelyListening;
    private volatile bool _isClosed;
    private string _style = "wave";
    private int _targetFps = 60;
    private WpfColor _accent1 = WpfColor.FromRgb(134, 202, 244);
    private WpfColor _accent2 = WpfColor.FromRgb(221, 156, 146);
    private System.Drawing.Rectangle _lastAppliedPhysBounds;
    private bool _isTopEdge;
    private int _zOrderReassertCounter;

    public bool AllowClose { get; set; }
    public bool IsLoaded => !_isClosed;
    public bool IsActivelyListening => _isActivelyListening;
    public event Action? ListeningDemandChanged;
    public event EventHandler? Closed;

    public TaskbarVisualizerWindow()
    {
        _dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _wakeAction = WakeRenderLoop;

        var cp = new CreateParams
        {
            Caption = "MyDesktopWifeTaskbarVisualizer",
            Style = WS_POPUP,
            ExStyle = WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
            X = 0,
            Y = 0,
            Width = 1,
            Height = 1
        };
        _overlay.CreateHandle(cp);

        for (int i = 0; i < KnotCount; i++)
        {
            _knotEnv[i] = EdgeEnvelope(i / (float)(KnotCount - 1));
        }

        _renderTimer = new DispatcherTimer(DispatcherPriority.Render, _dispatcher)
        {
            Interval = ResolveRenderInterval(_targetFps)
        };
        _renderTimer.Tick += RenderTimer_Tick;

        _trackTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(750)
        };
        _trackTimer.Tick += (_, _) => RefreshTaskbarPlacement();
    }

    public void Close()
    {
        if (_isClosed) return;
        if (!AllowClose) return;
        _isClosed = true;
        _enabled = false;
        _isActivelyListening = false;

        _renderTimer.Stop();
        _trackTimer.Stop();

        ReleaseDib();

        if (_overlay.Handle != IntPtr.Zero)
        {
            try { _overlay.DestroyHandle(); } catch { }
        }

        lock (_captureLock)
        {
            try { _captureBmp?.Dispose(); } catch { }
            _captureBmp = null;
            _srcBytes = null;
            _rawAlpha = null;
            _erodedAlpha = null;
            _scratchAlpha = null;
            _maskBufA = null;
            _maskBufB = null;
            Volatile.Write(ref _activeMaskFrame, null);
        }

        Closed?.Invoke(this, EventArgs.Empty);
    }

    private static TimeSpan ResolveRenderInterval(int fps) => fps switch
    {
        >= 55 => TimeSpan.FromMilliseconds(22),
        >= 28 => TimeSpan.FromMilliseconds(33),
        _ => TimeSpan.FromMilliseconds(41)
    };

    public void SetEnabled(bool enabled)
    {
        if (_isClosed) return;
        _enabled = enabled;
        if (!enabled)
        {
            _trackTimer.Stop();
            StopAndClear();
            SetActivelyListening(false);
            HideOverlay();
            return;
        }

        if (!_trackTimer.IsEnabled) _trackTimer.Start();
        RefreshTaskbarPlacement();
    }

    public void ApplyAppearance(string? style, int targetFps, WpfColor accent1, WpfColor accent2)
    {
        if (_isClosed) return;
        _style = WallpaperConfig.NormalizeVisualizerStyle(style);
        _targetFps = targetFps is 24 or 30 or 60 ? targetFps : 60;
        _accent1 = accent1;
        _accent2 = accent2;

        _renderTimer.Interval = ResolveRenderInterval(_targetFps);
        _paletteDirty = true;
        _lastLutDrift = -999.0;

        if (_isActivelyListening && _isVisible && Volatile.Read(ref _renderLoopAwake) != 0)
        {
            RenderAndPresent();
        }
    }

    public void RefreshTaskbarPlacement()
    {
        if (_isClosed || !_enabled)
        {
            SetActivelyListening(false);
            HideOverlay();
            return;
        }

        var state = TaskbarLayoutHelper.GetPrimaryTaskbarState();
        _trayHwnd = state.TrayHwnd;

        var desiredTrack = state.IsAutoHide ? TimeSpan.FromMilliseconds(350) : TimeSpan.FromMilliseconds(750);
        if (_trackTimer.Interval != desiredTrack)
        {
            _trackTimer.Interval = desiredTrack;
        }

        bool coveredByFullscreen = state.IsVisibleOnScreen
            && FullscreenDetector.IsTaskbarCoveredByFullscreen(state.MonitorBounds, state.TrayBounds, _overlay.Handle);

        if (!state.IsVisibleOnScreen || coveredByFullscreen)
        {
            StopAndClear();
            SetActivelyListening(false);
            HideOverlay();
            return;
        }

        bool edgeChanged = state.IsTopEdge != _isTopEdge;
        if (edgeChanged)
        {
            _isTopEdge = state.IsTopEdge;
            Volatile.Write(ref _lastMaskCaptureMs, 0);
        }

        bool sizeChanged = state.TrayBounds.Width != _lastAppliedPhysBounds.Width
            || state.TrayBounds.Height != _lastAppliedPhysBounds.Height;
        bool boundsChanged = state.TrayBounds != _lastAppliedPhysBounds;

        if (!_isVisible || boundsChanged)
        {
            EnsureSurfaceSize(state.TrayBounds.Width, state.TrayBounds.Height);
            _lastAppliedPhysBounds = state.TrayBounds;

            if (_overlay.Handle != IntPtr.Zero)
            {
                SetWindowPos(
                    _overlay.Handle,
                    HWND_TOPMOST,
                    state.TrayBounds.Left,
                    state.TrayBounds.Top,
                    state.TrayBounds.Width,
                    state.TrayBounds.Height,
                    SWP_NOACTIVATE);

                if (!_isVisible)
                {
                    PresentClearFrame();
                    ShowWindow(_overlay.Handle, SW_SHOWNOACTIVATE);
                    _isVisible = true;
                }
            }

            if (sizeChanged || edgeChanged)
            {
                Volatile.Write(ref _lastMaskCaptureMs, 0);
                if (Volatile.Read(ref _renderLoopAwake) != 0)
                    RequestMaskUpdate();
            }
        }
        else if (_overlay.Handle != IntPtr.Zero)
        {
            bool needRaise = (++_zOrderReassertCounter >= 4) || IsTrayAboveOverlay(_overlay.Handle, state.TrayHwnd);
            if (needRaise)
            {
                _zOrderReassertCounter = 0;
                SetWindowPos(_overlay.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
        }

        SetActivelyListening(true);
    }

    private void HideOverlay()
    {
        if (!_isVisible) return;
        _isVisible = false;
        if (_overlay.Handle != IntPtr.Zero)
        {
            ShowWindow(_overlay.Handle, SW_HIDE);
        }
    }

    private static bool IsTrayAboveOverlay(IntPtr overlayHwnd, IntPtr trayHwnd)
    {
        if (overlayHwnd == IntPtr.Zero || trayHwnd == IntPtr.Zero) return false;
        IntPtr prev = GetWindow(overlayHwnd, GW_HWNDPREV);
        int guard = 0;
        while (prev != IntPtr.Zero && guard++ < 48)
        {
            if (prev == trayHwnd) return true;
            prev = GetWindow(prev, GW_HWNDPREV);
        }
        return false;
    }

    private void EnsureSurfaceSize(int w, int h)
    {
        if (w < 16 || h < 8) return;
        if (_surfW == w && _surfH == h && _memDc != IntPtr.Zero && _dibBits != IntPtr.Zero) return;

        ReleaseDib();

        var dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return;

        var bmi = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = w,
            biHeight = -h, // top-down scanlines matching y=0 top
            biPlanes = 1,
            biBitCount = 32,
            biCompression = BI_RGB
        };

        var dib = CreateDIBSection(dc, ref bmi, 0, out var bits, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero || bits == IntPtr.Zero)
        {
            if (dib != IntPtr.Zero) DeleteObject(dib);
            DeleteDC(dc);
            return;
        }

        _memDc = dc;
        _dibHandle = dib;
        _oldBitmap = SelectObject(dc, dib);
        _dibBits = bits;
        _surfW = w;
        _surfH = h;

        _frameBuf = new int[w * h];
        _y0 = new float[w];
        _y1 = new float[w];
        _y2 = new float[w];
        _bot0 = new float[w];
        _bot1 = new float[w];
        _bot2 = new float[w];
        _invSlope1 = new float[w];
        _invSlope2 = new float[w];

        _lutBack = new RgbF[w];
        _lutMid = new RgbF[w];
        _lutFront = new RgbF[w];
        _lutRimMid = new RgbF[w];
        _lutRimFront = new RgbF[w];

        _paletteDirty = true;
        _lastLutDrift = -999.0;
    }

    private void ReleaseDib()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero)
            {
                SelectObject(_memDc, _oldBitmap);
                _oldBitmap = IntPtr.Zero;
            }
            if (_dibHandle != IntPtr.Zero)
            {
                DeleteObject(_dibHandle);
                _dibHandle = IntPtr.Zero;
            }
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
        _dibBits = IntPtr.Zero;
        _surfW = 0;
        _surfH = 0;
    }

    private void PresentFrameBuffer()
    {
        if (_isClosed || _overlay.Handle == IntPtr.Zero || _memDc == IntPtr.Zero || _dibBits == IntPtr.Zero)
            return;

        int w = _surfW;
        int h = _surfH;
        if (w <= 0 || h <= 0) return;

        Marshal.Copy(_frameBuf, 0, _dibBits, w * h);

        var ptDst = new POINT { X = _lastAppliedPhysBounds.Left, Y = _lastAppliedPhysBounds.Top };
        var sz = new SIZE { cx = w, cy = h };
        var ptSrc = new POINT { X = 0, Y = 0 };
        var blend = new BLENDFUNCTION
        {
            BlendOp = AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = 255,
            AlphaFormat = AC_SRC_ALPHA
        };

        UpdateLayeredWindow(_overlay.Handle, IntPtr.Zero, ref ptDst, ref sz, _memDc, ref ptSrc, 0, ref blend, ULW_ALPHA);
    }

    private void PresentClearFrame()
    {
        if (_frameBuf.Length == 0) return;
        Array.Clear(_frameBuf, 0, _frameBuf.Length);
        PresentFrameBuffer();
    }

    private void SetActivelyListening(bool active)
    {
        if (_isActivelyListening == active) return;
        _isActivelyListening = active;
        ListeningDemandChanged?.Invoke();
    }

    /// <summary>
    /// Thread-safe, zero-allocation entry point called from the NAudio WASAPI capture thread.
    /// </summary>
    public void PushSpectrum(float[] bands)
    {
        if (_isClosed || !_isActivelyListening || bands == null || bands.Length == 0) return;

        float maxV = 0f;
        int len = Math.Min(BandCount, bands.Length);
        lock (_stagingLock)
        {
            for (int i = 0; i < len; i++)
            {
                float v = bands[i];
                if (v < 0f) v = 0f;
                else if (v > 1f) v = 1f;
                _staging[i] = v;
                if (v > maxV) maxV = v;
            }
            for (int i = len; i < BandCount; i++) _staging[i] = 0f;
        }

        if (maxV > 0.001f)
        {
            Volatile.Write(ref _lastSpectrumTickMs, Environment.TickCount64);
            Volatile.Write(ref _hasNewSpectrum, 1);
            if (Volatile.Read(ref _renderLoopAwake) == 0 && !_dispatcher.HasShutdownStarted)
            {
                _dispatcher.BeginInvoke(DispatcherPriority.Render, _wakeAction);
            }
        }
    }

    private void WakeRenderLoop()
    {
        if (_isClosed || !_isActivelyListening || !_isVisible) return;
        if (Interlocked.Exchange(ref _renderLoopAwake, 1) != 0) return;
        _lastRenderSec = _clock.Elapsed.TotalSeconds;

        var active = Volatile.Read(ref _activeMaskFrame);
        long nowMs = Environment.TickCount64;
        if (active == null
            || active.Width != _surfW
            || active.Height != _surfH
            || (nowMs - Volatile.Read(ref _lastMaskCaptureMs)) > MaskWakeStaleMs)
        {
            RequestMaskUpdate();
        }
        _renderTimer.Start();
    }

    private void StopAndClear()
    {
        _renderTimer.Stop();
        Volatile.Write(ref _renderLoopAwake, 0);
        Volatile.Write(ref _hasNewSpectrum, 0);
        Array.Clear(_target, 0, BandCount);
        Array.Clear(_disp, 0, BandCount);
        Array.Clear(_sharp, 0, BandCount);
        _bassEnergy = 0f;
        _midEnergy = 0f;
        _highEnergy = 0f;
        _prevBass = 0f;
        _beatPulse = 0f;
        if (_isVisible) PresentClearFrame();
    }

    private void RequestMaskUpdate()
    {
        if (_isClosed || !_isActivelyListening) return;
        IntPtr trayHwnd = _trayHwnd;
        int w = _lastAppliedPhysBounds.Width;
        int h = _lastAppliedPhysBounds.Height;
        bool isTopEdge = _isTopEdge;
        if (trayHwnd == IntPtr.Zero || w < 100 || h < 16) return;

        if (Interlocked.Exchange(ref _maskCaptureBusy, 1) != 0) return;
        Volatile.Write(ref _lastMaskCaptureMs, Environment.TickCount64);

        _ = Task.Run(() =>
        {
            try
            {
                if (_isClosed) return;
                lock (_captureLock)
                {
                    if (_isClosed) return;
                    int count = w * h;
                    if (_captureBmp == null || _maskBufW != w || _maskBufH != h)
                    {
                        try { _captureBmp?.Dispose(); } catch { }
                        _captureBmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        _srcBytes = new byte[count * 4];
                        _rawAlpha = new byte[count];
                        _erodedAlpha = new byte[count];
                        _scratchAlpha = new byte[count];
                        _maskBufA = new MaskFrame(new byte[count], w, h);
                        _maskBufB = new MaskFrame(new byte[count], w, h);
                        _maskBufW = w;
                        _maskBufH = h;
                    }

                    bool captured;
                    using (var g = System.Drawing.Graphics.FromImage(_captureBmp))
                    {
                        IntPtr hdc = g.GetHdc();
                        try
                        {
                            captured = PrintWindow(trayHwnd, hdc, PW_RENDERFULLCONTENT);
                        }
                        finally
                        {
                            g.ReleaseHdc(hdc);
                        }
                    }

                    if (!captured) return;

                    var rect = new System.Drawing.Rectangle(0, 0, w, h);
                    var data = _captureBmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        int byteLen = count * 4;
                        if (data.Stride == w * 4)
                        {
                            Marshal.Copy(data.Scan0, _srcBytes!, 0, byteLen);
                        }
                        else
                        {
                            int rowBytes = w * 4;
                            for (int y = 0; y < h; y++)
                            {
                                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), _srcBytes!, y * rowBytes, rowBytes);
                            }
                        }
                    }
                    finally
                    {
                        _captureBmp.UnlockBits(data);
                    }

                    var currentActive = Volatile.Read(ref _activeMaskFrame);
                    var targetFrame = ReferenceEquals(currentActive, _maskBufA) ? _maskBufB! : _maskBufA!;
                    if (!BuildOcclusionMaskBytes(_srcBytes!, w, h, isTopEdge, _hist32k, _rawAlpha!, _erodedAlpha!, _scratchAlpha!, targetFrame.Bytes))
                        return;

                    // Atomic lock-free swap of completed 1:1 physical mask frame
                    Volatile.Write(ref _activeMaskFrame, targetFrame);
                }
            }
            catch
            {
                // Ignore transient desktop/lock capture failures
            }
            finally
            {
                Volatile.Write(ref _maskCaptureBusy, 0);
            }
        });
    }

    private static bool BuildOcclusionMaskBytes(
        byte[] src,
        int w,
        int h,
        bool isTopEdge,
        int[] hist,
        byte[] rawAlpha,
        byte[] eroded,
        byte[] scratch,
        byte[] outAlpha)
    {
        Array.Clear(hist, 0, hist.Length);
        int validSamples = 0;
        int totalSamples = 0;
        int bestBucket = 0;
        int bestCount = 0;

        int yStart = Math.Min(4, h - 1);
        int yEnd = Math.Max(yStart + 1, h - 4);
        int xStart = Math.Min(8, w - 1);
        int xEnd = Math.Max(xStart + 1, w - 8);

        for (int y = yStart; y < yEnd; y += 2)
        {
            int rowOff = y * w * 4;
            for (int x = xStart; x < xEnd; x += 8)
            {
                int i = rowOff + x * 4;
                int b = src[i];
                int g = src[i + 1];
                int r = src[i + 2];
                int a = src[i + 3];
                totalSamples++;
                if (a > 0 || (r | g | b) != 0)
                {
                    validSamples++;
                    int bucket = ((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3);
                    int c = ++hist[bucket];
                    if (c > bestCount)
                    {
                        bestCount = c;
                        bestBucket = bucket;
                    }
                }
            }
        }

        if (totalSamples == 0 || validSamples < totalSamples / 3 || bestCount < 8)
            return false;

        int br5 = (bestBucket >> 10) & 31;
        int bg5 = (bestBucket >> 5) & 31;
        int bb5 = bestBucket & 31;

        long sumR = 0, sumG = 0, sumB = 0, sumN = 0;
        for (int y = yStart; y < yEnd; y += 2)
        {
            int rowOff = y * w * 4;
            for (int x = xStart; x < xEnd; x += 8)
            {
                int i = rowOff + x * 4;
                int b = src[i];
                int g = src[i + 1];
                int r = src[i + 2];
                if (Math.Abs((r >> 3) - br5) <= 1
                    && Math.Abs((g >> 3) - bg5) <= 1
                    && Math.Abs((b >> 3) - bb5) <= 1)
                {
                    sumR += r;
                    sumG += g;
                    sumB += b;
                    sumN++;
                }
            }
        }

        int bgR = sumN > 0 ? (int)(sumR / sumN) : (br5 << 3) + 4;
        int bgG = sumN > 0 ? (int)(sumG / sumN) : (bg5 << 3) + 4;
        int bgB = sumN > 0 ? (int)(sumB / sumN) : (bb5 << 3) + 4;
        int bgChroma = Math.Max(bgR, Math.Max(bgG, bgB)) - Math.Min(bgR, Math.Min(bgG, bgB));
        bool isDarkBg = (bgR + bgG + bgB) < 384;

        // Classify each pixel: 0 = behind opaque icon/text, 255 = open glass
        for (int y = 0; y < h; y++)
        {
            int edgeDist = isTopEdge ? (h - 1 - y) : y;
            float rimFactor;
            if (edgeDist <= 1) rimFactor = 0f;
            else if (edgeDist <= 6) rimFactor = (edgeDist - 1) / 6f;
            else rimFactor = 1f;

            int rowPx = y * w;
            if (rimFactor <= 0f)
            {
                Array.Clear(rawAlpha, rowPx, w);
                continue;
            }

            int rowByte = rowPx * 4;
            for (int x = 0; x < w; x++)
            {
                int bi = rowByte + x * 4;
                int b = src[bi];
                int g = src[bi + 1];
                int r = src[bi + 2];

                int dr = r - bgR;
                int dg = g - bgG;
                int db = b - bgB;
                int l1 = Math.Abs(dr) + Math.Abs(dg) + Math.Abs(db);

                int a;
                if (l1 <= 13)
                {
                    a = 255;
                }
                else
                {
                    int maxC = Math.Max(r, Math.Max(g, b));
                    int minC = Math.Min(r, Math.Min(g, b));
                    int dChroma = Math.Abs((maxC - minC) - bgChroma);
                    int signedLum = dr + dg + db;

                    if (dChroma >= 10 || (isDarkBg && signedLum <= -13) || (!isDarkBg && signedLum >= 13))
                    {
                        int score = Math.Max(l1, dChroma * 2);
                        if (score >= 28) a = 0;
                        else a = 255 - (score - 13) * 255 / 15;
                    }
                    else
                    {
                        // Neutral gray pill vs white glyph/text
                        if (l1 < 36)
                            a = 255 - (l1 - 13) * (255 - 112) / 23;
                        else if (l1 < 85)
                            a = 112 - (l1 - 36) * (112 - 48) / 49;
                        else if (l1 < 120)
                            a = 48 - (l1 - 85) * (48 - 36) / 35;
                        else if (l1 < 160)
                            a = 36 - (l1 - 120) * 36 / 40;
                        else
                            a = 0;
                    }
                }

                if (rimFactor < 1f) a = (int)(a * rimFactor);
                rawAlpha[rowPx + x] = (byte)Math.Clamp(a, 0, 255);
            }
        }

        // Separable 1D 3-tap erosion for crisp 1px zero-bleed icon halo
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int xm = x > 0 ? x - 1 : 0;
                int xp = x < w - 1 ? x + 1 : w - 1;
                int m = rawAlpha[row + x];
                if (rawAlpha[row + xm] < m) m = rawAlpha[row + xm];
                if (rawAlpha[row + xp] < m) m = rawAlpha[row + xp];
                scratch[row + x] = (byte)m;
            }
        }
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            int y0 = (y > 0 ? y - 1 : 0) * w;
            int y1 = (y < h - 1 ? y + 1 : h - 1) * w;
            for (int x = 0; x < w; x++)
            {
                int m = scratch[row + x];
                if (scratch[y0 + x] < m) m = scratch[y0 + x];
                if (scratch[y1 + x] < m) m = scratch[y1 + x];
                eroded[row + x] = (byte)m;
            }
        }

        // Separable 1D [1,2,1] feather blur -> final 1-byte alpha mask
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int xm = x > 0 ? x - 1 : 0;
                int xp = x < w - 1 ? x + 1 : w - 1;
                scratch[row + x] = (byte)((eroded[row + xm] + (eroded[row + x] << 1) + eroded[row + xp]) >> 2);
            }
        }
        for (int y = 0; y < h; y++)
        {
            int edgeDist = isTopEdge ? (h - 1 - y) : y;
            int row = y * w;
            if (edgeDist <= 1)
            {
                Array.Clear(outAlpha, row, w);
                continue;
            }
            int ym = (y > 0 ? y - 1 : 0) * w;
            int yp = (y < h - 1 ? y + 1 : h - 1) * w;
            for (int x = 0; x < w; x++)
            {
                outAlpha[row + x] = (byte)((scratch[ym + x] + (scratch[row + x] << 1) + scratch[yp + x]) >> 2);
            }
        }

        return true;
    }

    private void RenderTimer_Tick(object? sender, EventArgs e)
    {
        if (_isClosed || !_isActivelyListening || !_isVisible)
        {
            StopAndClear();
            return;
        }

        double nowSec = _clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Clamp(nowSec - _lastRenderSec, 0.001, 0.050);
        _lastRenderSec = nowSec;

        long nowMs = Environment.TickCount64;
        if (Interlocked.Exchange(ref _hasNewSpectrum, 0) != 0)
        {
            lock (_stagingLock)
            {
                Array.Copy(_staging, _target, BandCount);
            }
        }

        // Trigger off-thread taskbar icon mask updates during playback
        bool triggerMask = false;
        IntPtr fg = GetForegroundWindow();
        if (fg != _lastFgHwnd)
        {
            _lastFgHwnd = fg;
            _fgChangedAtMs = nowMs;
            _fgMaskRefreshed = false;
        }
        else if (!_fgMaskRefreshed && (nowMs - _fgChangedAtMs) >= MaskFgSettleMs)
        {
            _fgMaskRefreshed = true;
            triggerMask = true;
        }

        if (!triggerMask)
        {
            long interval = MaskIdleIntervalMs;
            if (GetCursorPos(out var pt) && _lastAppliedPhysBounds.Contains(pt.X, pt.Y))
                interval = MaskHoverIntervalMs;
            if ((nowMs - Volatile.Read(ref _lastMaskCaptureMs)) >= interval)
                triggerMask = true;
        }
        if (triggerMask) RequestMaskUpdate();

        // Punchy attack & clean elastic release (zero sluggish trailing ghost!)
        bool hasAudio = (nowMs - Volatile.Read(ref _lastSpectrumTickMs)) < AudioActiveWindowMs;
        float attackK = 1f - MathF.Exp(-36f * dt);
        float releaseK = 1f - MathF.Exp(-15f * dt);

        float maxAny = 0f;
        float bassSum = 0f, midSum = 0f, highSum = 0f;
        for (int i = 0; i < BandCount; i++)
        {
            float tgt = hasAudio ? _target[i] : 0f;
            float cur = _disp[i];
            float next = cur + (tgt - cur) * (tgt > cur ? attackK : releaseK);
            if (next < SilenceEpsilon) next = 0f;
            _disp[i] = next;
            if (next > maxAny) maxAny = next;

            if (i < 12) bassSum += next;
            else if (i < 30) midSum += next;
            else highSum += next;
        }

        // Local contrast enhancement for crisp foreground articulation
        for (int i = 0; i < BandCount; i++)
        {
            int n0 = Math.Max(0, i - 2);
            int n1 = Math.Min(BandCount - 1, i + 2);
            float sum = 0f;
            int cnt = 0;
            for (int k = n0; k <= n1; k++) { sum += _disp[k]; cnt++; }
            float avg = sum / Math.Max(1, cnt);
            float v = _disp[i];
            float lifted = v > 0f ? MathF.Pow(v, 0.88f) : 0f;
            _sharp[i] = Math.Clamp(lifted + MathF.Max(0f, v - avg) * 0.85f, 0f, 1.15f);
        }

        _bassEnergy = bassSum / 12f;
        _midEnergy = midSum / 18f;
        _highEnergy = highSum / 18f;

        float bassDelta = MathF.Max(0f, _bassEnergy - _prevBass);
        _prevBass = _bassEnergy;
        if (bassDelta > 0.045f)
            _beatPulse = MathF.Min(1f, _beatPulse + bassDelta * 3.5f);
        else
            _beatPulse = MathF.Max(0f, _beatPulse * MathF.Exp(-9.5f * dt));

        _phase += dt * (1.35 + _midEnergy * 2.6 + _bassEnergy * 1.7 + _beatPulse * 1.2);
        if (_phase > 10000.0) _phase -= 10000.0;

        _colorDrift += dt * 0.35;
        if (_colorDrift > 10000.0) _colorDrift -= 10000.0;

        if (!hasAudio && maxAny <= SilenceEpsilon)
        {
            PresentClearFrame();
            _renderTimer.Stop();
            Volatile.Write(ref _renderLoopAwake, 0);
            return;
        }

        RenderAndPresent();
    }

    private void EnsurePaletteAndLuts()
    {
        int w = _surfW;
        if (w <= 0) return;

        bool rebuildLuts = _paletteDirty || Math.Abs(_colorDrift - _lastLutDrift) >= 0.06;
        if (!rebuildLuts) return;

        if (_paletteDirty)
        {
            _paletteDirty = false;
            var (h1, s1, _) = RgbToHsl(_accent1);
            var (h2, s2, _) = RgbToHsl(_accent2);

            if (s1 < 0.10) { h1 = 210.0; s1 = 0.45; }
            else s1 = Math.Clamp(s1, 0.28, 0.86);

            if (s2 < 0.10) { h2 = NormalizeHue(h1 + 38.0); s2 = s1 * 0.88; }
            else s2 = Math.Clamp(s2, 0.25, 0.84);

            // Exact 5 swatches matching carousel.html dots & gradient pill (Screenshot 2)
            _sw1 = HslToRgbF(h1, s1, 0.75);
            _sw2 = HslToRgbF((h1 + 18.0) % 360.0, s1 * 0.90, 0.65);
            _sw3 = HslToRgbF(h2, s2, 0.73);
            _sw4 = HslToRgbF((h2 + 22.0) % 360.0, s2 * 0.85, 0.55);
            _sw5 = HslToRgbF(h1, s1 * 0.58, 0.38);
            _swDeep = HslToRgbF(h1, s1 * 0.62, 0.19);
            _rim1 = HslToRgbF(h1, s1 * 0.72, 0.87);
            _rim3 = HslToRgbF(h2, s2 * 0.72, 0.86);
        }

        _lastLutDrift = _colorDrift;
        // Very gentle slow horizontal breathing drift (±0.07) — NO rainbow cycling!
        float drift = 0.07f * MathF.Sin((float)_colorDrift);

        RgbF sw2Dark = LerpRgb(_swDeep, _sw2, 0.62f);
        RgbF sw4Dark = LerpRgb(_swDeep, _sw4, 0.62f);

        for (int x = 0; x < w; x++)
        {
            float u = w > 1 ? x / (float)(w - 1) : 0f;
            float ub = Math.Clamp(u + drift * 0.6f, 0f, 1f);
            float um = Math.Clamp(u - drift * 0.8f, 0f, 1f);
            float uf = Math.Clamp(u + drift, 0f, 1f);

            // Back layer: deep cool-warm shadow sweep (Sw5 -> Sw2(dark) -> Sw5 -> Sw4(dark) -> Sw5)
            _lutBack[x] = SampleStops5(_sw5, sw2Dark, _sw5, sw4Dark, _sw5, ub);

            // Mid layer: warm-to-cool counterpoint (Sw4 -> Sw3 -> Sw2 -> Sw3 -> Sw4)
            _lutMid[x] = SampleStops5(_sw4, _sw3, _sw2, _sw3, _sw4, um);

            // Front layer: exact 5-swatch gradient bar (Sw1 -> Sw2 -> Sw3 -> Sw4 -> Sw2 -> Sw1)
            _lutFront[x] = SampleStops6(_sw1, _sw2, _sw3, _sw4, _sw2, _sw1, uf);

            // Soft tinted rim highlights
            _lutRimMid[x] = SampleStops5(_sw3, _rim3, _sw1, _rim3, _sw3, um);
            _lutRimFront[x] = SampleStops6(_rim1, _sw1, _rim3, _sw3, _sw1, _rim1, uf);
        }
    }

    private void RenderAndPresent()
    {
        int w = _surfW;
        int h = _surfH;
        if (w <= 0 || h <= 0 || _frameBuf.Length < w * h) return;

        EnsurePaletteAndLuts();
        Array.Clear(_frameBuf, 0, _frameBuf.Length);

        var maskFrame = Volatile.Read(ref _activeMaskFrame);
        byte[]? mask = (maskFrame != null && maskFrame.Width == w && maskFrame.Height == h)
            ? maskFrame.Bytes
            : null;

        if (_style == "ribbon")
        {
            BuildRibbonKnots(h);
            UpsampleCatmullRom(_knot0, _y0, w, 1.0f, h - 1.5f);
            UpsampleCatmullRom(_knotBot0, _bot0, w, 1.5f, h - 1.0f);
            UpsampleCatmullRom(_knot1, _y1, w, 1.0f, h - 1.5f);
            UpsampleCatmullRom(_knotBot1, _bot1, w, 1.5f, h - 1.0f);
            UpsampleCatmullRom(_knot2, _y2, w, 1.0f, h - 1.5f);
            UpsampleCatmullRom(_knotBot2, _bot2, w, 1.5f, h - 1.0f);
            RasterizeRibbons(w, h, mask);
        }
        else
        {
            bool isAurora = _style == "aurora";
            BuildWaveKnots(h, isAurora);
            UpsampleCatmullRom(_knot0, _y0, w, 1.5f, h - 1.0f);
            UpsampleCatmullRom(_knot1, _y1, w, 1.5f, h - 1.0f);
            UpsampleCatmullRom(_knot2, _y2, w, 1.5f, h - 1.0f);
            ComputeInvSlope(_y1, _invSlope1, w);
            ComputeInvSlope(_y2, _invSlope2, w);
            RasterizeVolumetricWaves(w, h, mask, isAurora);
        }

        PresentFrameBuffer();
    }

    private void BuildWaveKnots(int h, bool isAurora)
    {
        float baseY = h - 0.5f;
        float maxH = h - 4.0f;
        float p = (float)_phase;
        float beat = 1f + _beatPulse * 0.14f;

        if (isAurora)
        {
            // Expressive counter-propagating harmonic interference waves (zero blurry blobs, zero ghost lag!)
            for (int i = 0; i < KnotCount; i++)
            {
                float u = i / (float)(KnotCount - 1);
                float env = _knotEnv[i];

                float bass = SampleFoldedRange(_disp, 0, 17, u, 2.2f, 0.05f) * env;
                float mid = SampleFoldedRange(_disp, 10, 33, u, 3.4f, 0.40f) * env;
                float front = SampleFoldedRange(_sharp, 3, 46, u, 4.4f, 0.12f) * env;

                float w0 = 0.62f + 0.38f * MathF.Sin(u * 14.0f - p * 1.10f);
                float w1 = 0.54f + 0.46f * MathF.Sin(u * 23.0f + p * 1.25f)
                    * (0.72f + 0.28f * MathF.Cos(u * 9.0f - p * 0.70f));
                float w2 = 0.50f + 0.50f * MathF.Cos(u * 30.0f - p * 1.45f)
                    * (0.70f + 0.30f * MathF.Sin(u * 13.0f + p * 0.90f));

                float h0 = Math.Clamp(bass * (0.58f + 0.42f * w0) * beat, 0f, 1.0f) * maxH * 0.90f;
                float h1 = Math.Clamp(mid * (0.52f + 0.48f * w1) * (1f + _beatPulse * 0.08f), 0f, 1.0f) * maxH * 0.88f;
                float h2 = Math.Clamp(front * (0.48f + 0.52f * w2) * beat, 0f, 1.0f) * maxH * 0.96f;

                _knot0[i] = baseY - h0;
                _knot1[i] = baseY - h1;
                _knot2[i] = baseY - h2;
            }
        }
        else
        {
            // Calm flowing liquid ocean waves (Lofi Wave)
            for (int i = 0; i < KnotCount; i++)
            {
                float u = i / (float)(KnotCount - 1);
                float env = _knotEnv[i];

                float bass = SampleFoldedRange(_disp, 0, 17, u, 2.5f, 0.20f) * env;
                float mid = SampleFoldedRange(_disp, 10, 33, u, 3.5f, 0.55f) * env;
                float front = SampleFoldedRange(_sharp, 3, 46, u, 4.5f, 0.0f) * env;

                float r0 = 0.74f + 0.26f * MathF.Sin(u * 13.0f - p * 0.78f);
                float r1 = 0.68f + 0.32f * MathF.Cos(u * 20.0f + p * 1.02f);
                float r2 = 0.64f + 0.36f * MathF.Sin(u * 27.0f - p * 1.24f);

                float h0 = Math.Clamp(bass * r0 * beat, 0f, 1.0f) * maxH * 0.86f;
                float h1 = Math.Clamp(mid * r1, 0f, 1.0f) * maxH * 0.82f;
                float h2 = Math.Clamp(front * r2 * beat, 0f, 1.0f) * maxH * 0.95f;

                _knot0[i] = baseY - h0;
                _knot1[i] = baseY - h1;
                _knot2[i] = baseY - h2;
            }
        }
    }

    private void BuildRibbonKnots(int h)
    {
        float midY = h * 0.55f;
        float maxHalf = h * 0.34f;
        float p = (float)_phase;

        for (int i = 0; i < KnotCount; i++)
        {
            float u = i / (float)(KnotCount - 1);
            float env = _knotEnv[i];

            float v0 = SampleFoldedRange(_disp, 0, 17, u, 2.2f, 0.10f) * env;
            float v1 = SampleFoldedRange(_disp, 10, 33, u, 3.2f, 0.42f) * env;
            float v2 = SampleFoldedRange(_sharp, 3, 46, u, 4.0f, 0.74f) * env;

            // Braided counter-phase 3D paths
            float d0 = MathF.Sin(u * 11.5f - p * 0.85f) * (2.5f + v0 * 7.5f + _bassEnergy * 2.5f);
            float h0 = 1.4f + v0 * maxHalf * 0.92f;
            _knot0[i] = Math.Clamp(midY + d0 - h0, 2.0f, h - 2.0f);
            _knotBot0[i] = Math.Clamp(midY + d0 + h0 * 0.88f, 2.5f, h - 1.5f);

            float d1 = MathF.Sin(u * 15.5f + p * 1.15f + 2.1f) * (2.2f + v1 * 8.2f);
            float h1 = 1.1f + v1 * maxHalf * 0.76f;
            _knot1[i] = Math.Clamp(midY + d1 - h1, 2.0f, h - 2.0f);
            _knotBot1[i] = Math.Clamp(midY + d1 + h1 * 0.80f, 2.5f, h - 1.5f);

            float d2 = MathF.Cos(u * 19.5f - p * 1.42f + 0.8f) * (1.8f + v2 * 8.8f);
            float h2 = 0.85f + v2 * maxHalf * 0.56f;
            _knot2[i] = Math.Clamp(midY + d2 - h2, 2.0f, h - 2.0f);
            _knotBot2[i] = Math.Clamp(midY + d2 + h2 * 0.74f, 2.5f, h - 1.5f);
        }
    }

    private void RasterizeVolumetricWaves(int w, int h, byte[]? mask, bool isAurora)
    {
        float baseY = h - 0.5f;
        float bedH = h * 0.28f;
        float bedStart = h - bedH;
        float bedAlphaBase = Math.Clamp(0.06f + _bassEnergy * 0.14f + _beatPulse * 0.05f, 0f, 0.24f);
        bool topEdge = _isTopEdge;

        float a0Max = isAurora ? 0.48f : 0.50f;
        float a1Max = isAurora ? 0.58f : 0.58f;
        float a2Max = isAurora ? 0.66f : 0.72f;
        float invBedH = 1f / Math.Max(1f, bedH);

        for (int x = 0; x < w; x++)
        {
            float cy0 = _y0[x];
            float cy1 = _y1[x];
            float cy2 = _y2[x];
            float invS1 = _invSlope1[x];
            float invS2 = _invSlope2[x];

            float minActiveLy = MathF.Min(bedStart, MathF.Min(cy0, MathF.Min(cy1, cy2)) - 4.0f);
            int lyStart = Math.Max(0, (int)MathF.Floor(minActiveLy));

            RgbF backC = _lutBack[x];
            RgbF midC = _lutMid[x];
            RgbF frontC = _lutFront[x];
            RgbF rim1C = _lutRimMid[x];
            RgbF rim2C = _lutRimFront[x];

            float span0 = MathF.Max(1.0f, baseY - cy0);
            float span1 = MathF.Max(1.0f, baseY - cy1);
            float span2 = MathF.Max(1.0f, baseY - cy2);
            float invSpan0 = 1f / span0;
            float invSpan1 = 1f / span1;
            float invSpan2 = 1f / span2;

            bool hasMidRim = isAurora || span1 > 5f;
            float midRimStrength = isAurora ? 0.72f : 0.40f;

            for (int ly = lyStart; ly < h; ly++)
            {
                int sy = topEdge ? (h - 1 - ly) : ly;
                int idx = sy * w + x;
                byte maskA = mask != null ? mask[idx] : (byte)255;
                if (maskA == 0) continue;

                float yf = ly + 0.5f;
                float accR = 0f, accG = 0f, accB = 0f, accA = 0f;

                // Subtle bottom ambient floor bed blending waves into Taskbar glass
                if (yf >= bedStart && bedAlphaBase > 0.004f)
                {
                    float bt = (yf - bedStart) * invBedH;
                    float ba = bedAlphaBase * bt * bt;
                    accR = _swDeep.R * ba + frontC.R * (ba * 0.45f);
                    accG = _swDeep.G * ba + frontC.G * (ba * 0.45f);
                    accB = _swDeep.B * ba + frontC.B * (ba * 0.45f);
                    accA = ba;
                }

                // Plane 0: Far Deep Ocean / Petrol Shadow Base (recedes into depth)
                float d0 = yf - cy0;
                if (d0 >= -1.0f)
                {
                    float cov0 = Clamp01(d0 + 0.5f);
                    float t0 = Clamp01(d0 * invSpan0);
                    float shade0 = 1f - t0 * 0.70f;
                    float sa = cov0 * a0Max * (0.72f + 0.28f * shade0);
                    float sr = Lerp(backC.R, _swDeep.R, t0 * 0.80f);
                    float sg = Lerp(backC.G, _swDeep.G, t0 * 0.80f);
                    float sb = Lerp(backC.B, _swDeep.B, t0 * 0.80f);
                    float inv = 1f - sa;
                    accR = sr * sa + accR * inv;
                    accG = sg * sa + accG * inv;
                    accB = sb * sa + accB * inv;
                    accA = sa + accA * inv;
                }

                // Plane 1: Mid Warm Current / Counter-Phase Facet
                float d1 = yf - cy1;
                if (d1 >= -2.5f)
                {
                    if (d1 >= -1.0f)
                    {
                        float cov1 = Clamp01(d1 + 0.5f);
                        float t1 = Clamp01(d1 * invSpan1);
                        float sa = cov1 * a1Max * (0.94f - t1 * 0.34f);
                        // Bright warm body near top fading deep into _swDeep at bottom
                        float bodyMix = t1 * t1 * 0.75f + t1 * 0.12f;
                        float sr = Lerp(midC.R, _swDeep.R, bodyMix);
                        float sg = Lerp(midC.G, _swDeep.G, bodyMix);
                        float sb = Lerp(midC.B, _swDeep.B, bodyMix);
                        float inv = 1f - sa;
                        accR = sr * sa + accR * inv;
                        accG = sg * sa + accG * inv;
                        accB = sb * sa + accB * inv;
                        accA = sa + accA * inv;
                    }

                    if (hasMidRim && span1 > 3.5f)
                    {
                        float perp1 = MathF.Abs(d1) * invS1;
                        if (perp1 < 2.2f)
                        {
                            float ridge1 = MathF.Max(0f, 1f - perp1 / 1.25f) * midRimStrength;
                            if (ridge1 > 0.005f)
                            {
                                float inv = 1f - ridge1;
                                accR = rim1C.R * ridge1 + accR * inv;
                                accG = rim1C.G * ridge1 + accG * inv;
                                accB = rim1C.B * ridge1 + accB * inv;
                                accA = ridge1 + accA * inv;
                            }
                        }
                    }
                }

                // Plane 2: Front Focal Volumetric Wave + Crisp Specular Ridge + Tight Optical Glow
                float d2 = yf - cy2;
                if (d2 >= -3.6f)
                {
                    if (d2 >= -1.0f)
                    {
                        float cov2 = Clamp01(d2 + 0.5f);
                        float t2 = Clamp01(d2 * invSpan2);
                        float sa = cov2 * a2Max * (0.96f - t2 * 0.24f);

                        // 3D volumetric vertical gradient: luminous crest -> rich 5-swatch body -> deep shadow floor
                        float sr, sg, sb;
                        if (t2 < 0.40f)
                        {
                            float u2 = t2 * 2.5f;
                            sr = Lerp(rim2C.R, frontC.R, u2);
                            sg = Lerp(rim2C.G, frontC.G, u2);
                            sb = Lerp(rim2C.B, frontC.B, u2);
                        }
                        else
                        {
                            float u2 = (t2 - 0.40f) * 1.6667f;
                            float dm = u2 * u2 * 0.55f + u2 * 0.30f;
                            sr = Lerp(frontC.R, _swDeep.R, dm);
                            sg = Lerp(frontC.G, _swDeep.G, dm);
                            sb = Lerp(frontC.B, _swDeep.B, dm);
                        }
                        float inv = 1f - sa;
                        accR = sr * sa + accR * inv;
                        accG = sg * sa + accG * inv;
                        accB = sb * sa + accB * inv;
                        accA = sa + accA * inv;
                    }

                    if (span2 > 3.0f)
                    {
                        float perp2 = MathF.Abs(d2) * invS2;
                        if (perp2 < 3.2f)
                        {
                            float glow = MathF.Exp(-perp2 * perp2 * 0.55f) * 0.24f;
                            float ridge = MathF.Max(0f, 1f - perp2 / 1.45f) * 0.86f;
                            float ra = MathF.Min(1f, glow + ridge);
                            if (ra > 0.005f)
                            {
                                float inv = 1f - ra;
                                accR = rim2C.R * ra + accR * inv;
                                accG = rim2C.G * ra + accG * inv;
                                accB = rim2C.B * ra + accB * inv;
                                accA = ra + accA * inv;
                            }
                        }
                    }
                }

                if (accA > 0.002f)
                {
                    float mf = maskA * (1f / 255f);
                    int outA = (int)(accA * mf * 255f + 0.5f);
                    int outR = (int)(accR * mf * 255f + 0.5f);
                    int outG = (int)(accG * mf * 255f + 0.5f);
                    int outB = (int)(accB * mf * 255f + 0.5f);
                    if (outA > 255) outA = 255;
                    if (outR > outA) outR = outA;
                    if (outG > outA) outG = outA;
                    if (outB > outA) outB = outA;
                    _frameBuf[idx] = (outA << 24) | (outR << 16) | (outG << 8) | outB;
                }
            }
        }
    }

    private void RasterizeRibbons(int w, int h, byte[]? mask)
    {
        bool topEdge = _isTopEdge;

        for (int x = 0; x < w; x++)
        {
            float t0 = _y0[x], b0 = _bot0[x];
            float t1 = _y1[x], b1 = _bot1[x];
            float t2 = _y2[x], b2 = _bot2[x];

            int lyStart = Math.Max(0, (int)MathF.Floor(MathF.Min(t0, MathF.Min(t1, t2)) - 2.0f));
            int lyEnd = Math.Min(h, (int)MathF.Ceiling(MathF.Max(b0, MathF.Max(b1, b2)) + 2.5f));

            RgbF backC = _lutBack[x];
            RgbF midC = _lutMid[x];
            RgbF frontC = _lutFront[x];
            RgbF rimMid = _lutRimMid[x];
            RgbF rimFront = _lutRimFront[x];

            float invH0 = 1f / MathF.Max(1.0f, b0 - t0);
            float invH1 = 1f / MathF.Max(1.0f, b1 - t1);
            float invH2 = 1f / MathF.Max(1.0f, b2 - t2);

            for (int ly = lyStart; ly < lyEnd; ly++)
            {
                int sy = topEdge ? (h - 1 - ly) : ly;
                int idx = sy * w + x;
                byte maskA = mask != null ? mask[idx] : (byte)255;
                if (maskA == 0) continue;

                float yf = ly + 0.5f;
                float accR = 0f, accG = 0f, accB = 0f, accA = 0f;

                // Ribbon 0: Deep muted shadow band receding behind the front two
                if (yf >= t0 - 1.2f && yf <= b0 + 1.2f)
                {
                    float cov = MathF.Min(Clamp01(yf - t0 + 0.6f), Clamp01(b0 - yf + 0.6f));
                    if (cov > 0.004f)
                    {
                        float vt = Clamp01((yf - t0) * invH0);
                        float cyl = 0.55f + 0.45f * MathF.Sin(vt * MathF.PI);
                        float sr = Lerp(_swDeep.R, backC.R, cyl);
                        float sg = Lerp(_swDeep.G, backC.G, cyl);
                        float sb = Lerp(_swDeep.B, backC.B, cyl);
                        float sa = cov * 0.46f;
                        float inv = 1f - sa;
                        accR = sr * sa + accR * inv;
                        accG = sg * sa + accG * inv;
                        accB = sb * sa + accB * inv;
                        accA = sa + accA * inv;
                    }
                }

                // Ribbon 1: Mid warm satin cylinder (Sw3/Sw4)
                if (yf >= t1 - 1.8f && yf <= b1 + 1.8f)
                {
                    float cov = MathF.Min(Clamp01(yf - t1 + 0.6f), Clamp01(b1 - yf + 0.6f));
                    if (cov > 0.004f)
                    {
                        float vt = Clamp01((yf - t1) * invH1);
                        float sr, sg, sb;
                        if (vt < 0.24f)
                        {
                            float spec = 1f - vt / 0.24f;
                            sr = Lerp(midC.R, rimMid.R, spec * 0.85f);
                            sg = Lerp(midC.G, rimMid.G, spec * 0.85f);
                            sb = Lerp(midC.B, rimMid.B, spec * 0.85f);
                        }
                        else if (vt < 0.60f)
                        {
                            sr = midC.R; sg = midC.G; sb = midC.B;
                        }
                        else
                        {
                            float fold = (vt - 0.60f) * 2.5f;
                            float dm = fold * 0.72f;
                            sr = Lerp(midC.R, _swDeep.R, dm);
                            sg = Lerp(midC.G, _swDeep.G, dm);
                            sb = Lerp(midC.B, _swDeep.B, dm);
                        }

                        // Soft shadow occlusion directly underneath edge for 3D overlap separation
                        float sa = cov * 0.62f;
                        float inv = 1f - sa;
                        accR = sr * sa + accR * inv;
                        accG = sg * sa + accG * inv;
                        accB = sb * sa + accB * inv;
                        accA = sa + accA * inv;
                    }
                }

                // Ribbon 2: Front cool luminous satin cylinder (Sw1/Sw2)
                if (yf >= t2 - 2.0f && yf <= b2 + 2.0f)
                {
                    // Subtle contact shadow onto ribbons behind it when crossing
                    float belowDist = yf - b2;
                    if (belowDist > 0f && belowDist < 2.2f && accA > 0.05f)
                    {
                        float sh = (1f - belowDist / 2.2f) * 0.35f;
                        float keep = 1f - sh;
                        accR *= keep;
                        accG *= keep;
                        accB *= keep;
                    }

                    float cov = MathF.Min(Clamp01(yf - t2 + 0.65f), Clamp01(b2 - yf + 0.65f));
                    if (cov > 0.004f)
                    {
                        float vt = Clamp01((yf - t2) * invH2);
                        float sr, sg, sb;
                        if (vt < 0.22f)
                        {
                            float spec = 1f - vt / 0.22f;
                            sr = Lerp(frontC.R, rimFront.R, spec * 0.92f);
                            sg = Lerp(frontC.G, rimFront.G, spec * 0.92f);
                            sb = Lerp(frontC.B, rimFront.B, spec * 0.92f);
                        }
                        else if (vt < 0.56f)
                        {
                            sr = frontC.R; sg = frontC.G; sb = frontC.B;
                        }
                        else
                        {
                            float fold = (vt - 0.56f) / 0.44f;
                            float dm = fold * 0.70f;
                            sr = Lerp(frontC.R, _swDeep.R, dm);
                            sg = Lerp(frontC.G, _swDeep.G, dm);
                            sb = Lerp(frontC.B, _swDeep.B, dm);
                        }

                        float sa = cov * 0.78f;
                        float inv = 1f - sa;
                        accR = sr * sa + accR * inv;
                        accG = sg * sa + accG * inv;
                        accB = sb * sa + accB * inv;
                        accA = sa + accA * inv;
                    }
                }

                if (accA > 0.002f)
                {
                    float mf = maskA * (1f / 255f);
                    int outA = (int)(accA * mf * 255f + 0.5f);
                    int outR = (int)(accR * mf * 255f + 0.5f);
                    int outG = (int)(accG * mf * 255f + 0.5f);
                    int outB = (int)(accB * mf * 255f + 0.5f);
                    if (outA > 255) outA = 255;
                    if (outR > outA) outR = outA;
                    if (outG > outA) outG = outA;
                    if (outB > outA) outB = outA;
                    _frameBuf[idx] = (outA << 24) | (outR << 16) | (outG << 8) | outB;
                }
            }
        }
    }

    private static void UpsampleCatmullRom(float[] knots, float[] dst, int w, float minY, float maxY)
    {
        int n = knots.Length;
        if (w <= 0 || n < 4) return;
        float invWm1 = w > 1 ? (n - 1) / (float)(w - 1) : 0f;

        for (int x = 0; x < w; x++)
        {
            float pos = x * invWm1;
            int i1 = (int)pos;
            if (i1 >= n - 1) { dst[x] = Math.Clamp(knots[n - 1], minY, maxY); continue; }
            float t = pos - i1;
            float p0 = knots[i1 > 0 ? i1 - 1 : 0];
            float p1 = knots[i1];
            float p2 = knots[i1 + 1];
            float p3 = knots[i1 + 2 < n ? i1 + 2 : n - 1];

            float t2 = t * t;
            float t3 = t2 * t;
            float val = 0.5f * (
                (2f * p1) +
                (-p0 + p2) * t +
                (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
                (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
            dst[x] = Math.Clamp(val, minY, maxY);
        }
    }

    private static void ComputeInvSlope(float[] ys, float[] invSlope, int w)
    {
        if (w <= 1) { if (w == 1) invSlope[0] = 1f; return; }
        invSlope[0] = 1f / MathF.Sqrt(1f + (ys[1] - ys[0]) * (ys[1] - ys[0]));
        for (int x = 1; x < w - 1; x++)
        {
            float dy = (ys[x + 1] - ys[x - 1]) * 0.5f;
            invSlope[x] = 1f / MathF.Sqrt(1f + dy * dy);
        }
        invSlope[w - 1] = 1f / MathF.Sqrt(1f + (ys[w - 1] - ys[w - 2]) * (ys[w - 1] - ys[w - 2]));
    }

    private static float SampleFoldedRange(float[] arr, int b0, int b1, float u, float folds, float offset)
    {
        float p = (u * folds + offset) % 2f;
        if (p < 0f) p += 2f;
        float tri = p <= 1f ? p : (2f - p);
        float f = b0 + tri * (b1 - b0);
        int i0 = Math.Clamp((int)f, b0, b1);
        int i1 = Math.Min(b1, i0 + 1);
        float t = f - i0;
        float s = t * t * (3f - 2f * t);
        return arr[i0] * (1f - s) + arr[i1] * s;
    }

    private static float EdgeEnvelope(float u)
    {
        float left = u < 0.025f ? SmoothStep(0f, 0.025f, u) : 1f;
        float right = u > 0.975f ? 1f - SmoothStep(0.975f, 1f, u) : 1f;
        float traySoft = u > 0.88f ? 1f - 0.18f * SmoothStep(0.88f, 0.99f, u) : 1f;
        return left * right * traySoft;
    }

    private static float SmoothStep(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / Math.Max(0.0001f, e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static RgbF LerpRgb(RgbF a, RgbF b, float t)
        => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);

    private static RgbF SampleStops5(RgbF s0, RgbF s1, RgbF s2, RgbF s3, RgbF s4, float t)
    {
        float p = Math.Clamp(t, 0f, 1f) * 4f;
        if (p <= 1f) return LerpRgb(s0, s1, p);
        if (p <= 2f) return LerpRgb(s1, s2, p - 1f);
        if (p <= 3f) return LerpRgb(s2, s3, p - 2f);
        return LerpRgb(s3, s4, p - 3f);
    }

    private static RgbF SampleStops6(RgbF s0, RgbF s1, RgbF s2, RgbF s3, RgbF s4, RgbF s5, float t)
    {
        float p = Math.Clamp(t, 0f, 1f) * 5f;
        if (p <= 1f) return LerpRgb(s0, s1, p);
        if (p <= 2f) return LerpRgb(s1, s2, p - 1f);
        if (p <= 3f) return LerpRgb(s2, s3, p - 2f);
        if (p <= 4f) return LerpRgb(s3, s4, p - 3f);
        return LerpRgb(s4, s5, p - 4f);
    }

    private static double NormalizeHue(double h)
    {
        double r = h % 360.0;
        return r < 0 ? r + 360.0 : r;
    }

    private static (double H, double S, double L) RgbToHsl(WpfColor c)
    {
        double r = c.R / 255.0;
        double g = c.G / 255.0;
        double b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) * 0.5;
        if (Math.Abs(max - min) < 1e-5) return (210.0, 0.0, l);

        double d = max - min;
        double s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        double h;
        if (max == r) h = ((g - b) / d + (g < b ? 6.0 : 0.0)) * 60.0;
        else if (max == g) h = ((b - r) / d + 2.0) * 60.0;
        else h = ((r - g) / d + 4.0) * 60.0;
        return (NormalizeHue(h), s, l);
    }

    private static RgbF HslToRgbF(double h, double s, double l)
    {
        h = NormalizeHue(h);
        s = Math.Clamp(s, 0.0, 1.0);
        l = Math.Clamp(l, 0.0, 1.0);
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = l - c * 0.5;
        double r1 = 0, g1 = 0, b1 = 0;
        if (h < 60) { r1 = c; g1 = x; }
        else if (h < 120) { r1 = x; g1 = c; }
        else if (h < 180) { g1 = c; b1 = x; }
        else if (h < 240) { g1 = x; b1 = c; }
        else if (h < 300) { r1 = x; b1 = c; }
        else { r1 = c; b1 = x; }
        return new RgbF(
            (float)Math.Clamp(r1 + m, 0.0, 1.0),
            (float)Math.Clamp(g1 + m, 0.0, 1.0),
            (float)Math.Clamp(b1 + m, 0.0, 1.0));
    }
}
