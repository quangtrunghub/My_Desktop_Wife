using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MyDesktopWife;

public sealed class BattleSurface : FrameworkElement
{
    internal Action<DrawingContext>? RenderCallback;

    protected override void OnRender(DrawingContext dc)
    {
        RenderCallback?.Invoke(dc);
    }
}

public partial class BulletOverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private struct Bullet
    {
        public Point Start, End;
        public double Age, Duration;
        public bool IsSpear;
    }

    private struct Spark
    {
        public double X, Y, Vx, Vy, Size, Age, Duration;
        public byte ColorType;
    }

    private struct Shockwave
    {
        public double Cx, Cy, MaxRadius, Age, Duration;
        public bool IsBoss;
    }

    private sealed class DamagePop
    {
        public required FormattedText Text;
        public double X, Y, Vy, Age, Duration;
    }

    private sealed class EnemyEntity
    {
        public BitmapImage? Sprite;
        public bool IsBoss;
        public required FormattedText NameLabel;
        public double MaxHp, Hp;
        public double Width, Height;
        public double BaseX, BaseY, X, Y;
        public double Phase, DriftSpeed, DriftAmpX, DriftAmpY;
        public double ShakeTime, SpawnFade;
        public bool Alive = true;
    }

    private static readonly Typeface UiBoldTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.ExtraBold, FontStretches.Normal);
    private static readonly Dictionary<string, BitmapImage> SpriteCache = new(StringComparer.OrdinalIgnoreCase);

    // Pre-built unit-length frozen bolt geometries (zero per-frame StreamGeometry allocations!)
    private static readonly StreamGeometry UnitMgGlowGeo = BuildUnitTaperedBolt(halfWidth: 3.4, tipRatio: 0.88);
    private static readonly StreamGeometry UnitMgCoreGeo = BuildUnitTaperedBolt(halfWidth: 1.4, tipRatio: 0.90);
    private static readonly StreamGeometry UnitSpearGlowGeo = BuildUnitTaperedBolt(halfWidth: 6.2, tipRatio: 0.78);
    private static readonly StreamGeometry UnitSpearCoreGeo = BuildUnitTaperedBolt(halfWidth: 2.6, tipRatio: 0.82);

    private readonly List<Bullet> _bullets = new(32);
    private readonly List<Spark> _sparks = new(96);
    private readonly List<Shockwave> _shockwaves = new(8);
    private readonly List<DamagePop> _damagePops = new(24);
    private readonly List<EnemyEntity> _enemies = new(3);

    // Cached frozen brushes/pens (zero per-frame brush/pen allocations!)
    private Color _primaryColor;
    private Color _secondaryColor;
    private Color _coreColor;
    private SolidColorBrush _primaryBrush = Brushes.SkyBlue;
    private SolidColorBrush _coreBrush = Brushes.White;
    private SolidColorBrush _hitBrush = Brushes.Orange;
    private SolidColorBrush _hpBgBrush = Brushes.Black;
    private SolidColorBrush _hpNormalBrush = Brushes.OrangeRed;
    private SolidColorBrush _hpBossBrush = Brushes.Crimson;
    private LinearGradientBrush _mgGlowBrush = new();
    private LinearGradientBrush _mgCoreBrush = new();
    private LinearGradientBrush _spearGlowBrush = new();
    private LinearGradientBrush _spearCoreBrush = new();
    private Pen _crosshairPen = new(Brushes.SkyBlue, 1.8);
    private Pen _crosshairLockPen = new(Brushes.Red, 2.2);
    private Pen _lockRingPen = new(Brushes.Red, 1.6);
    private Pen _hpBorderPen = new(Brushes.IndianRed, 1.0);
    private Pen _shockwaveNormalPen = new(Brushes.SkyBlue, 2.5);
    private Pen _shockwaveBossPen = new(Brushes.OrangeRed, 4.0);
    private BitmapImage? _muzzleSprite;
    private BitmapImage? _orbSprite;

    private bool _isFiring;
    private bool _isRenderingHooked;
    private bool _isClosingFade;
    private bool _waveSpawned;
    private double _closeFade = 1.0;
    private DateTime _lastTickUtc;
    private double _fireElapsed;
    private double _fireCooldown;
    private double _spearCooldown = 1.15;
    private double _recoilPulse;
    private double _muzzleFlash;
    private double _muzzleAngle;
    private double _dpiScale = 1.0;

    private Point _muzzleLocal;
    private Point _targetLocal;

    public BulletOverlayWindow(Rect monitorBoundsDip)
    {
        InitializeComponent();

        Left = monitorBoundsDip.Left;
        Top = monitorBoundsDip.Top;
        Width = Math.Max(320, monitorBoundsDip.Width);
        Height = Math.Max(240, monitorBoundsDip.Height);

        EnsureSpritesLoaded();
        InitStaticBrushes();
        Surface.RenderCallback = RenderFrame;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            ex |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            SetWindowLong(hwnd, GWL_EXSTYLE, ex);

            var src = PresentationSource.FromVisual(this);
            _dpiScale = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        };
    }

    private static StreamGeometry BuildUnitTaperedBolt(double halfWidth, double tipRatio)
    {
        var geo = new StreamGeometry();
        using var ctx = geo.Open();
        ctx.BeginFigure(new Point(0, 0), true, true);
        ctx.LineTo(new Point(tipRatio, -halfWidth), false, false);
        ctx.LineTo(new Point(1.0, 0), false, false);
        ctx.LineTo(new Point(tipRatio, halfWidth), false, false);
        geo.Freeze();
        return geo;
    }

    private void InitStaticBrushes()
    {
        _hitBrush = Freeze(new SolidColorBrush(Color.FromRgb(255, 195, 95)));
        _hpBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(205, 18, 20, 30)));
        _hpNormalBrush = Freeze(new SolidColorBrush(Color.FromRgb(255, 100, 82)));
        _hpBossBrush = Freeze(new SolidColorBrush(Color.FromRgb(245, 50, 88)));
        _crosshairLockPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(255, 86, 102))), 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        _lockRingPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(205, 255, 86, 102))), 1.7));
        _hpBorderPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(200, 255, 110, 115))), 1.0));
        _shockwaveBossPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(255, 110, 85))), 4.0));
    }

    private static T Freeze<T>(T obj) where T : Freezable
    {
        if (obj.CanFreeze) obj.Freeze();
        return obj;
    }

    private static void EnsureSpritesLoaded()
    {
        if (SpriteCache.Count > 0) return;

        var imgRoot = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Images");
        var list = new[]
        {
            ("chatterbox", System.IO.Path.Combine(imgRoot, "Enemies", "chatterbox.png")),
            ("rapture_1",  System.IO.Path.Combine(imgRoot, "Enemies", "rapture_1.png")),
            ("rapture_2",  System.IO.Path.Combine(imgRoot, "Enemies", "rapture_2.png")),
            ("muzzle_la",  System.IO.Path.Combine(imgRoot, "Fx", "muzzle_la.png")),
            ("orb_la",     System.IO.Path.Combine(imgRoot, "Fx", "orb_la.png")),
            ("muzzle_q",   System.IO.Path.Combine(imgRoot, "Fx", "muzzle_queen.png")),
            ("orb_q",      System.IO.Path.Combine(imgRoot, "Fx", "orb_queen.png")),
        };

        foreach (var (key, path) in list)
        {
            if (!File.Exists(path)) continue;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                SpriteCache[key] = bmp;
            }
            catch { }
        }
    }

    public void SetTheme(string skinId)
    {
        bool isQueen = string.Equals(skinId, "queen_cover", StringComparison.OrdinalIgnoreCase);
        if (isQueen)
        {
            _primaryColor = Color.FromRgb(215, 95, 255);
            _secondaryColor = Color.FromRgb(175, 90, 255);
            _coreColor = Color.FromRgb(255, 238, 255);
            SpriteCache.TryGetValue("muzzle_q", out _muzzleSprite);
            SpriteCache.TryGetValue("orb_q", out _orbSprite);
        }
        else
        {
            _primaryColor = Color.FromRgb(125, 208, 255);
            _secondaryColor = Color.FromRgb(245, 212, 145);
            _coreColor = Color.FromRgb(255, 253, 240);
            SpriteCache.TryGetValue("muzzle_la", out _muzzleSprite);
            SpriteCache.TryGetValue("orb_la", out _orbSprite);
        }

        _primaryBrush = Freeze(new SolidColorBrush(_primaryColor));
        _coreBrush = Freeze(new SolidColorBrush(_coreColor));
        _crosshairPen = Freeze(new Pen(_primaryBrush, 1.9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        _shockwaveNormalPen = Freeze(new Pen(_primaryBrush, 2.5));

        _mgGlowBrush = Freeze(new LinearGradientBrush(
            Color.FromArgb(0, _primaryColor.R, _primaryColor.G, _primaryColor.B),
            Color.FromArgb(215, _primaryColor.R, _primaryColor.G, _primaryColor.B),
            new Point(0, 0.5), new Point(1, 0.5)));

        _mgCoreBrush = Freeze(new LinearGradientBrush(
            Color.FromArgb(0, _coreColor.R, _coreColor.G, _coreColor.B),
            _coreColor,
            new Point(0, 0.5), new Point(1, 0.5)));

        _spearGlowBrush = Freeze(new LinearGradientBrush(
            Color.FromArgb(0, _primaryColor.R, _primaryColor.G, _primaryColor.B),
            _primaryColor,
            new Point(0, 0.5), new Point(1, 0.5)));

        _spearCoreBrush = Freeze(new LinearGradientBrush(
            Color.FromArgb(0, _coreColor.R, _coreColor.G, _coreColor.B),
            _coreColor,
            new Point(0, 0.5), new Point(1, 0.5)));
    }

    public void PrepareBattle(Point muzzleScreenDip, Point targetScreenDip, string skinId)
    {
        SetTheme(skinId);
        UpdatePositions(muzzleScreenDip, targetScreenDip);

        _isClosingFade = false;
        _closeFade = 1.0;

        // Spawn exactly 2 mini Raptures + 1 mini Chatterbox once per hold (no respawn after cleared!)
        if (!_waveSpawned)
        {
            _waveSpawned = true;
            SpawnSingleTrio();
        }

        if (!IsVisible) Show();
        HookRendering();
    }

    public void StartFiring(Point muzzleScreenDip, Point targetScreenDip, string skinId)
    {
        PrepareBattle(muzzleScreenDip, targetScreenDip, skinId);
        _isFiring = true;
        _fireElapsed = 0;
        _fireCooldown = 0;
        _spearCooldown = 1.15;
    }

    public void UpdatePositions(Point muzzleScreenDip, Point targetScreenDip)
    {
        _muzzleLocal = new Point(muzzleScreenDip.X - Left, muzzleScreenDip.Y - Top);
        _targetLocal = new Point(targetScreenDip.X - Left, targetScreenDip.Y - Top);
    }

    public void StopFiring()
    {
        if (!_isFiring && _isClosingFade) return;
        _isFiring = false;
        _isClosingFade = true;
        _muzzleFlash = 0;
    }

    private void SpawnSingleTrio()
    {
        // Clean 3-enemy formation: Rapture Left + Mini Chatterbox Boss Center + Rapture Right
        var yMid = Height * 0.28;
        SpawnEnemy(false, "RAPTURE • ARMSTRONG", "rapture_1", Width * 0.22, yMid + Height * 0.06, 92, 92, 110);
        SpawnEnemy(true,  "⚠ BOSS • CHATTERBOX", "chatterbox", Width * 0.45, yMid - Height * 0.03, 134, 134, 240);
        SpawnEnemy(false, "RAPTURE • BOW TIE",   "rapture_2", Width * 0.68, yMid + Height * 0.05, 92, 92, 110);
    }

    private void SpawnEnemy(bool isBoss, string name, string spriteKey, double cx, double cy, double w, double h, double maxHp)
    {
        SpriteCache.TryGetValue(spriteKey, out var bmp);
        var brush = Freeze(new SolidColorBrush(isBoss ? Color.FromRgb(255, 110, 120) : Color.FromRgb(255, 205, 155)));
        var ft = new FormattedText(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiBoldTypeface, isBoss ? 10.5 : 9.0, brush, _dpiScale);

        _enemies.Add(new EnemyEntity
        {
            Sprite = bmp,
            IsBoss = isBoss,
            NameLabel = ft,
            MaxHp = maxHp,
            Hp = maxHp,
            Width = w,
            Height = h,
            BaseX = cx,
            BaseY = cy,
            X = cx,
            Y = cy,
            Phase = Random.Shared.NextDouble() * Math.PI * 2,
            DriftSpeed = isBoss ? 1.15 : (1.45 + Random.Shared.NextDouble() * 0.5),
            DriftAmpX = isBoss ? 36 : 26,
            DriftAmpY = isBoss ? 14 : 18
        });
    }

    private EnemyEntity? FindHitEnemy(Point target)
    {
        foreach (var e in _enemies)
        {
            if (!e.Alive) continue;
            var dx = (target.X - e.X) / (e.Width * 0.56);
            var dy = (target.Y - e.Y) / (e.Height * 0.56);
            if (dx * dx + dy * dy <= 1.0) return e;
        }
        return null;
    }

    private void SpawnDamagePop(double x, double y, int dmg, bool crit, bool isSpear)
    {
        var displayVal = dmg * Random.Shared.Next(920, 1150);
        var text = isSpear ? $"✦ SPEAR {displayVal:N0}!!" : (crit ? $"CRIT {displayVal:N0}!" : $"{displayVal:N0}");
        var col = isSpear
            ? _secondaryColor
            : (crit ? Color.FromRgb(255, 224, 96) : Color.FromRgb(245, 250, 255));
        var size = isSpear ? 15.5 : (crit ? 13.5 : 11.0);

        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiBoldTypeface, size, Freeze(new SolidColorBrush(col)), _dpiScale);
        _damagePops.Add(new DamagePop
        {
            Text = ft,
            X = x - ft.Width / 2 + (Random.Shared.NextDouble() - 0.5) * 22,
            Y = y - 10,
            Vy = isSpear ? -78 : (crit ? -64 : -46),
            Age = 0,
            Duration = isSpear ? 0.72 : (crit ? 0.55 : 0.42)
        });
    }

    private void TriggerExplosion(EnemyEntity e)
    {
        e.Alive = false;

        _shockwaves.Add(new Shockwave
        {
            Cx = e.X,
            Cy = e.Y,
            MaxRadius = e.IsBoss ? 115 : 76,
            Age = 0,
            Duration = 0.34,
            IsBoss = e.IsBoss
        });

        int count = e.IsBoss ? 20 : 12;
        for (int i = 0; i < count; i++)
        {
            var angle = Random.Shared.NextDouble() * Math.PI * 2;
            var speed = 110 + Random.Shared.NextDouble() * (e.IsBoss ? 220 : 160);
            _sparks.Add(new Spark
            {
                X = e.X,
                Y = e.Y,
                Vx = Math.Cos(angle) * speed,
                Vy = Math.Sin(angle) * speed,
                Size = 3.5 + Random.Shared.NextDouble() * 4.5,
                Age = 0,
                Duration = 0.28 + Random.Shared.NextDouble() * 0.20,
                ColorType = (byte)(i % 3)
            });
        }

        var labelText = e.IsBoss ? "★ BOSS ELIMINATED! ★" : "TARGET DOWN!";
        var col = e.IsBoss ? Color.FromRgb(255, 224, 102) : Color.FromRgb(145, 235, 255);
        var ft = new FormattedText(labelText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiBoldTypeface, e.IsBoss ? 15 : 12.5, Freeze(new SolidColorBrush(col)), _dpiScale);
        _damagePops.Add(new DamagePop
        {
            Text = ft,
            X = e.X - ft.Width / 2,
            Y = e.Y - 16,
            Vy = -34,
            Age = 0,
            Duration = 0.85
        });
    }

    private void SpawnShot(bool isSpear)
    {
        var spread = isSpear ? 6.0 : 17.0;
        var start = new Point(
            _muzzleLocal.X + (Random.Shared.NextDouble() - 0.5) * 6,
            _muzzleLocal.Y + (Random.Shared.NextDouble() - 0.5) * 6);
        var end = new Point(
            _targetLocal.X + (Random.Shared.NextDouble() - 0.5) * spread,
            _targetLocal.Y + (Random.Shared.NextDouble() - 0.5) * spread);

        _bullets.Add(new Bullet
        {
            Start = start,
            End = end,
            Age = 0,
            Duration = isSpear ? 0.21 : 0.13,
            IsSpear = isSpear
        });

        var hitEnemy = FindHitEnemy(_targetLocal);
        if (hitEnemy != null)
        {
            bool crit = isSpear || Random.Shared.NextDouble() < 0.25;
            var dmg = isSpear ? Random.Shared.Next(52, 72) : (crit ? Random.Shared.Next(18, 25) : Random.Shared.Next(10, 15));
            hitEnemy.Hp = Math.Max(0, hitEnemy.Hp - dmg);
            hitEnemy.ShakeTime = isSpear ? 0.18 : 0.09;

            SpawnDamagePop(end.X, end.Y - 10, dmg, crit, isSpear);

            if (isSpear)
            {
                _shockwaves.Add(new Shockwave
                {
                    Cx = end.X,
                    Cy = end.Y,
                    MaxRadius = 46,
                    Age = 0,
                    Duration = 0.24,
                    IsBoss = false
                });
            }

            if (hitEnemy.Hp <= 0)
            {
                TriggerExplosion(hitEnemy);
            }
        }

        int sparkCnt = isSpear ? 9 : (hitEnemy != null ? 4 : 2);
        for (int i = 0; i < sparkCnt; i++)
        {
            var angle = Random.Shared.NextDouble() * Math.PI * 2;
            var speed = (isSpear ? 110 : 70) + Random.Shared.NextDouble() * 140;
            _sparks.Add(new Spark
            {
                X = end.X,
                Y = end.Y,
                Vx = Math.Cos(angle) * speed,
                Vy = Math.Sin(angle) * speed,
                Size = (isSpear ? 4.0 : 2.6) + Random.Shared.NextDouble() * 2.6,
                Age = 0,
                Duration = 0.15 + Random.Shared.NextDouble() * 0.10,
                ColorType = (byte)(hitEnemy != null && i % 2 == 0 ? 2 : (i % 2))
            });
        }

        _recoilPulse = isSpear ? 9.0 : 5.5;
        _muzzleFlash = isSpear ? 1.35 : 0.95;
        _muzzleAngle += 37;
    }

    private void HookRendering()
    {
        if (_isRenderingHooked) return;
        _isRenderingHooked = true;
        _lastTickUtc = DateTime.UtcNow;
        CompositionTarget.Rendering += OnTick;
    }

    private void UnhookRendering()
    {
        if (!_isRenderingHooked) return;
        _isRenderingHooked = false;
        CompositionTarget.Rendering -= OnTick;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - _lastTickUtc).TotalSeconds, 0.001, 0.05);
        _lastTickUtc = now;

        for (int i = _enemies.Count - 1; i >= 0; i--)
        {
            var en = _enemies[i];
            if (!en.Alive) { _enemies.RemoveAt(i); continue; }

            en.Phase += dt * en.DriftSpeed;
            en.SpawnFade = Math.Min(1.0, en.SpawnFade + dt * 4.5);

            double sx = 0, sy = 0;
            if (en.ShakeTime > 0)
            {
                en.ShakeTime = Math.Max(0, en.ShakeTime - dt);
                sx = (Random.Shared.NextDouble() - 0.5) * 10;
                sy = (Random.Shared.NextDouble() - 0.5) * 10;
            }
            en.X = en.BaseX + Math.Sin(en.Phase) * en.DriftAmpX + sx;
            en.Y = en.BaseY + Math.Cos(en.Phase * 1.4) * en.DriftAmpY + sy;
        }

        if (_isFiring)
        {
            _fireElapsed += dt;

            // MG spin-up ramp: 0.11s/shot -> 0.062s/shot
            var ramp = Math.Min(1.0, _fireElapsed / 0.75);
            var shotInterval = 0.11 - ramp * 0.048;

            _fireCooldown -= dt;
            if (_fireCooldown <= 0)
            {
                SpawnShot(isSpear: false);
                _fireCooldown = shotInterval;
            }

            _spearCooldown -= dt;
            if (_spearCooldown <= 0)
            {
                SpawnShot(isSpear: true);
                _spearCooldown = 1.35;
            }
        }
        else if (_isClosingFade)
        {
            _closeFade = Math.Max(0, _closeFade - dt * 3.5);
        }

        if (_recoilPulse > 0) _recoilPulse = Math.Max(0, _recoilPulse - dt * 36);
        if (_muzzleFlash > 0) _muzzleFlash = Math.Max(0, _muzzleFlash - dt * 9.5);
        _muzzleAngle += dt * 160;

        for (int i = _bullets.Count - 1; i >= 0; i--)
        {
            var b = _bullets[i];
            b.Age += dt;
            if (b.Age >= b.Duration) _bullets.RemoveAt(i);
            else _bullets[i] = b;
        }

        for (int i = _sparks.Count - 1; i >= 0; i--)
        {
            var s = _sparks[i];
            s.Age += dt;
            if (s.Age >= s.Duration) { _sparks.RemoveAt(i); continue; }
            s.X += s.Vx * dt;
            s.Y += s.Vy * dt;
            s.Vx *= 0.90;
            s.Vy *= 0.90;
            _sparks[i] = s;
        }

        for (int i = _shockwaves.Count - 1; i >= 0; i--)
        {
            var sw = _shockwaves[i];
            sw.Age += dt;
            if (sw.Age >= sw.Duration) _shockwaves.RemoveAt(i);
            else _shockwaves[i] = sw;
        }

        for (int i = _damagePops.Count - 1; i >= 0; i--)
        {
            var dp = _damagePops[i];
            dp.Age += dt;
            if (dp.Age >= dp.Duration) { _damagePops.RemoveAt(i); continue; }
            dp.Y += dp.Vy * dt;
            dp.Vy *= 0.94;
        }

        if (!_isFiring && _closeFade <= 0.02 && _bullets.Count == 0 && _sparks.Count == 0 && _shockwaves.Count == 0 && _damagePops.Count == 0)
        {
            UnhookRendering();
            Close();
            return;
        }

        Surface.InvalidateVisual();
    }

    private void RenderFrame(DrawingContext dc)
    {
        if (_closeFade < 0.999) dc.PushOpacity(_closeFade);

        var hovered = _isFiring ? FindHitEnemy(_targetLocal) : null;

        // 1. Enemies (2 Raptures + 1 Chatterbox)
        foreach (var en in _enemies)
        {
            if (!en.Alive) continue;
            if (en.SpawnFade < 0.999) dc.PushOpacity(en.SpawnFade);

            if (ReferenceEquals(en, hovered))
            {
                dc.DrawEllipse(null, _lockRingPen, new Point(en.X, en.Y), en.Width * 0.47, en.Height * 0.47);
            }

            if (en.Sprite != null)
            {
                dc.DrawImage(en.Sprite, new Rect(en.X - en.Width / 2, en.Y - en.Height / 2, en.Width, en.Height));
            }

            var topY = en.Y - en.Height / 2 - 14;
            dc.DrawText(en.NameLabel, new Point(en.X - en.NameLabel.Width / 2, topY - en.NameLabel.Height - 2));

            var barW = en.IsBoss ? 116.0 : 78.0;
            var barH = en.IsBoss ? 7.0 : 5.5;
            var barX = en.X - barW / 2;
            dc.DrawRoundedRectangle(_hpBgBrush, _hpBorderPen, new Rect(barX, topY, barW, barH), 3, 3);

            var fillW = Math.Max(0, (barW - 2) * (en.Hp / en.MaxHp));
            if (fillW > 0.5)
            {
                dc.DrawRoundedRectangle(en.IsBoss ? _hpBossBrush : _hpNormalBrush, null, new Rect(barX + 1, topY + 1, fillW, barH - 2), 2, 2);
            }

            if (en.SpawnFade < 0.999) dc.Pop();
        }

        // 2. Real Marian muzzle FX halo
        if (_muzzleFlash > 0.02 && _muzzleSprite != null)
        {
            var sz = 36 + _muzzleFlash * 28;
            dc.PushOpacity(Math.Min(1.0, _muzzleFlash));
            dc.PushTransform(new RotateTransform(_muzzleAngle, _muzzleLocal.X, _muzzleLocal.Y));
            dc.DrawImage(_muzzleSprite, new Rect(_muzzleLocal.X - sz / 2, _muzzleLocal.Y - sz / 2, sz, sz));
            dc.Pop();
            dc.Pop();
        }

        // 3. Tapered MG bullets & Spears using pre-frozen geometries & brushes (zero per-frame brush/geometry alloc!)
        foreach (var b in _bullets)
        {
            var t = b.Age / b.Duration;
            var headT = Math.Min(1.0, t * (b.IsSpear ? 1.35 : 1.55));
            var tailT = Math.Max(0.0, headT - (b.IsSpear ? 0.52 : 0.46));

            var tx = b.Start.X + (b.End.X - b.Start.X) * tailT;
            var ty = b.Start.Y + (b.End.Y - b.Start.Y) * tailT;
            var hx = b.Start.X + (b.End.X - b.Start.X) * headT;
            var hy = b.Start.Y + (b.End.Y - b.Start.Y) * headT;

            var dx = hx - tx;
            var dy = hy - ty;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 2) continue;

            var opacity = 1.0 - Math.Pow(t, 1.7);
            var cos = dx / len;
            var sin = dy / len;

            // Matrix maps (x in 0..1, y in -h..+h) -> scaled length along (dx,dy) + rotated + translated to (tx,ty)
            var mat = new Matrix(len * cos, len * sin, -sin, cos, tx, ty);

            dc.PushOpacity(opacity);
            dc.PushTransform(new MatrixTransform(mat));
            if (b.IsSpear)
            {
                dc.DrawGeometry(_spearGlowBrush, null, UnitSpearGlowGeo);
                dc.DrawGeometry(_spearCoreBrush, null, UnitSpearCoreGeo);
            }
            else
            {
                dc.DrawGeometry(_mgGlowBrush, null, UnitMgGlowGeo);
                dc.DrawGeometry(_mgCoreBrush, null, UnitMgCoreGeo);
            }
            dc.Pop();

            if (_orbSprite != null)
            {
                var orbSz = b.IsSpear ? 24.0 : 12.0;
                dc.DrawImage(_orbSprite, new Rect(hx - orbSz / 2, hy - orbSz / 2, orbSz, orbSz));
            }
            dc.Pop();
        }

        // 4. Shockwaves (using pre-frozen pens!)
        foreach (var sw in _shockwaves)
        {
            var t = sw.Age / sw.Duration;
            var r = sw.MaxRadius * (1.0 - Math.Pow(1.0 - t, 2.2));
            dc.PushOpacity(1.0 - t);
            dc.DrawEllipse(null, sw.IsBoss ? _shockwaveBossPen : _shockwaveNormalPen, new Point(sw.Cx, sw.Cy), r, r);
            dc.Pop();
        }

        // 5. Sparks
        foreach (var sp in _sparks)
        {
            dc.PushOpacity(1.0 - (sp.Age / sp.Duration));
            var brush = sp.ColorType switch { 0 => _coreBrush, 2 => _hitBrush, _ => _primaryBrush };
            var r = sp.Size * 0.5;
            dc.DrawEllipse(brush, null, new Point(sp.X, sp.Y), r, r);
            dc.Pop();
        }

        // 6. Floating damage & elimination numbers
        foreach (var dp in _damagePops)
        {
            var t = dp.Age / dp.Duration;
            dc.PushOpacity(t < 0.65 ? 1.0 : (1.0 - (t - 0.65) / 0.35));
            dc.DrawText(dp.Text, new Point(dp.X, dp.Y));
            dc.Pop();
        }

        // 7. NIKKE crosshair
        if (!_isClosingFade)
        {
            var pen = hovered != null ? _crosshairLockPen : _crosshairPen;
            var cx = _targetLocal.X;
            var cy = _targetLocal.Y;
            var r = 18.0 + _recoilPulse;
            var inner = 11.0 + _recoilPulse;
            var outer = 24.0 + _recoilPulse;

            dc.DrawEllipse(null, pen, new Point(cx, cy), r, r);
            dc.DrawLine(pen, new Point(cx, cy - inner), new Point(cx, cy - outer));
            dc.DrawLine(pen, new Point(cx, cy + inner), new Point(cx, cy + outer));
            dc.DrawLine(pen, new Point(cx - inner, cy), new Point(cx - outer, cy));
            dc.DrawLine(pen, new Point(cx + inner, cy), new Point(cx + outer, cy));
            dc.DrawEllipse(hovered != null ? _hitBrush : _coreBrush, null, new Point(cx, cy), 2.8, 2.8);
        }

        if (_closeFade < 0.999) dc.Pop();
    }
}
