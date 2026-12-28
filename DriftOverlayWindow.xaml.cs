using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Point = System.Windows.Point;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;

namespace imgsaver
{
    public partial class DriftOverlayWindow : Window
    {
        private bool _isClosingWithFade = false;
        private TimeSpan _lastRenderTime = TimeSpan.Zero;
        private Window? _trackedOwner;

        public DriftOverlayWindow(Window owner)
        {
            InitializeComponent();
            Owner = owner;
            _trackedOwner = owner;

            SyncToOwner();
            owner.LocationChanged += Owner_BoundsChanged;
            owner.SizeChanged += Owner_BoundsChanged;
            owner.StateChanged += Owner_StateChanged;

            Loaded += (_, _) =>
            {
                GameCanvas.ResetCar(ActualWidth * 0.5, ActualHeight * 0.5);
                _lastRenderTime = TimeSpan.Zero;
                CompositionTarget.Rendering += OnRendering;
            };

            Closed += (_, _) =>
            {
                CompositionTarget.Rendering -= OnRendering;
                if (_trackedOwner != null)
                {
                    _trackedOwner.LocationChanged -= Owner_BoundsChanged;
                    _trackedOwner.SizeChanged -= Owner_BoundsChanged;
                    _trackedOwner.StateChanged -= Owner_StateChanged;
                    _trackedOwner = null;
                }
            };
        }

        private void Owner_BoundsChanged(object? sender, EventArgs e) => SyncToOwner();

        private void Owner_StateChanged(object? sender, EventArgs e)
        {
            if (_trackedOwner == null) return;
            if (_trackedOwner.WindowState == WindowState.Minimized)
                Hide();
            else
                SyncToOwner();
        }

        private void SyncToOwner()
        {
            if (_trackedOwner == null || !_trackedOwner.IsLoaded) return;
            Left = _trackedOwner.Left;
            Top = _trackedOwner.Top;
            Width = Math.Max(320, _trackedOwner.ActualWidth);
            Height = Math.Max(240, _trackedOwner.ActualHeight);
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (_isClosingWithFade || !IsVisible) return;

            var args = (RenderingEventArgs)e;
            if (_lastRenderTime == TimeSpan.Zero)
            {
                _lastRenderTime = args.RenderingTime;
                return;
            }

            double dt = (args.RenderingTime - _lastRenderTime).TotalSeconds;
            _lastRenderTime = args.RenderingTime;
            if (dt <= 0) return;
            if (dt > 0.05) dt = 0.05;

            GameCanvas.Step(dt, ActualWidth, ActualHeight);
        }

        private void RootGrid_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            var pos = e.GetPosition(RootGrid);
            GameCanvas.SetTarget(pos.X, pos.Y, true);
        }

        private void RootGrid_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            GameCanvas.SetTarget(0, 0, false);
        }

        private void RootGrid_MouseDown(object sender, MouseButtonEventArgs e)
        {
            FadeOutAndClose();
        }

        private void FadeOutAndClose()
        {
            if (_isClosingWithFade) return;
            _isClosingWithFade = true;
            CompositionTarget.Rendering -= OnRendering;

            var fade = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            fade.Completed += (_, _) =>
            {
                try { Close(); } catch { }
            };
            BeginAnimation(OpacityProperty, fade);
        }

        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
                FadeOutAndClose();
        }
    }

    public class DriftCanvas : FrameworkElement
    {
        private struct SkidSegment
        {
            public Point P1;
            public Point P2;
            public double Alpha;
            public double Width;
        }

        private struct SmokePuff
        {
            public double X;
            public double Y;
            public double Vx;
            public double Vy;
            public double Radius;
            public double MaxRadius;
            public double Alpha;
            public double Life;
            public double MaxLife;
        }

        private struct CollectibleItem
        {
            public double X;
            public double Y;
            public double Phase;
            public double Radius;
            public int Kind; // 0 = gold star, 1 = cyan gem
        }

        private struct BurstParticle
        {
            public double X;
            public double Y;
            public double Vx;
            public double Vy;
            public double Life;
            public double MaxLife;
            public double Size;
            public bool IsGold;
        }

        public event Action<int>? ScoreChanged;

        private readonly List<SkidSegment> _skids = new(1024);
        private readonly List<SmokePuff> _smoke = new(512);
        private readonly List<CollectibleItem> _items = new(8);
        private readonly List<BurstParticle> _bursts = new(128);
        private readonly Random _rng = new();

        private double _carX = 300;
        private double _carY = 250;
        private double _vx = 0;
        private double _vy = 0;
        private double _angle = -Math.PI / 2; // radians
        private double _targetX = 300;
        private double _targetY = 250;
        private bool _hasTarget = false;
        private double _slipAmount = 0;
        private double _smokeAccumulator = 0;
        private double _spawnTimer = 0.8;
        private int _score = 0;
        private bool _hasPrevRear = false;
        private Point _prevRearLeft;
        private Point _prevRearRight;

        private const int MaxSkids = 420;
        private const int MaxSmoke = 220;

        private static readonly Brush ShadowBrush;
        private static readonly Brush BodyBrush;
        private static readonly Pen BodyBorderPen;
        private static readonly Brush RoofBrush;
        private static readonly Brush GlassBrush;
        private static readonly Brush StripeBrush;
        private static readonly Brush TireBrush;
        private static readonly Brush HeadlightBeamBrush;
        private static readonly Brush HeadlightBrush;
        private static readonly Brush TailLightBrush;
        private static readonly Brush BrakeLightBrush;
        private static readonly RadialGradientBrush SmokeBrushTemplate;

        static DriftCanvas()
        {
            ShadowBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(110, 0, 0, 0));
            ShadowBrush.Freeze();

            BodyBorderPen = new Pen(new SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 23, 42)), 2.2)
            {
                LineJoin = PenLineJoin.Round
            };
            BodyBorderPen.Freeze();

            var bodyFlat = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
            bodyFlat.Freeze();
            BodyBrush = bodyFlat;

            var roofFlat = new SolidColorBrush(System.Windows.Media.Color.FromRgb(224, 242, 254));
            roofFlat.Freeze();
            RoofBrush = roofFlat;

            GlassBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59));
            GlassBrush.Freeze();

            StripeBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(215, 240, 249, 255));
            StripeBrush.Freeze();

            TireBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(17, 24, 39));
            TireBrush.Freeze();

            var beam = new LinearGradientBrush(
                System.Windows.Media.Color.FromArgb(95, 254, 249, 195),
                System.Windows.Media.Color.FromArgb(0, 254, 249, 195),
                new Point(0, 0), new Point(1, 0));
            beam.Freeze();
            HeadlightBeamBrush = beam;

            HeadlightBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(254, 249, 195));
            HeadlightBrush.Freeze();

            TailLightBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(190, 239, 68, 68));
            TailLightBrush.Freeze();

            BrakeLightBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 70, 70));
            BrakeLightBrush.Freeze();

            SmokeBrushTemplate = new RadialGradientBrush(
                System.Windows.Media.Color.FromArgb(145, 226, 232, 240),
                System.Windows.Media.Color.FromArgb(0, 203, 213, 225));
            SmokeBrushTemplate.Freeze();
        }

        public void ResetCar(double x, double y)
        {
            _carX = x;
            _carY = y;
            _targetX = x;
            _targetY = y;
            _vx = 0;
            _vy = 0;
            _hasPrevRear = false;
            _skids.Clear();
            _smoke.Clear();
            _items.Clear();
            _bursts.Clear();
            _score = 0;
            _spawnTimer = 0.6;
            ScoreChanged?.Invoke(0);
        }

        public void SetTarget(double x, double y, bool active)
        {
            _hasTarget = active;
            if (active)
            {
                _targetX = x;
                _targetY = y;
            }
        }

        public void Step(double dt, double width, double height)
        {
            if (width <= 0 || height <= 0) return;

            double forwardX = Math.Cos(_angle);
            double forwardY = Math.Sin(_angle);
            double rightX = -forwardY;
            double rightY = forwardX;

            if (!_hasTarget)
            {
                // Immediately damp to a full stop when mouse leaves
                _vx *= Math.Exp(-14.0 * dt);
                _vy *= Math.Exp(-14.0 * dt);
                _carX += _vx * dt;
                _carY += _vy * dt;
                _slipAmount = 0;
            }
            else
            {
                double dx = _targetX - _carX;
                double dy = _targetY - _carY;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                const double followGap = 38.0;

                double desiredAngle = Math.Atan2(dy, dx);
                double angleDiff = NormalizeAngle(desiredAngle - _angle);

                // Always face toward the mouse directly & crisply
                double turnFactor = Math.Min(1.0, dt * 14.0);
                _angle = NormalizeAngle(_angle + angleDiff * turnFactor);

                forwardX = Math.Cos(_angle);
                forwardY = Math.Sin(_angle);
                rightX = -forwardY;
                rightY = forwardX;

                if (dist > followGap)
                {
                    // Direct chase toward mouse: faster when far, smoothly slows to a complete stop at followGap
                    double gapDist = dist - followGap;
                    double targetVx = (dx / dist) * Math.Min(650.0, gapDist * 5.8);
                    double targetVy = (dy / dist) * Math.Min(650.0, gapDist * 5.8);

                    double blend = Math.Min(1.0, dt * 10.5);
                    _vx += (targetVx - _vx) * blend;
                    _vy += (targetVy - _vy) * blend;
                }
                else
                {
                    // Inside the follow gap: come cleanly to a stop (never wander on its own)
                    double stopDamp = Math.Exp(-16.0 * dt);
                    _vx *= stopDamp;
                    _vy *= stopDamp;
                    if (Math.Abs(_vx) < 2) _vx = 0;
                    if (Math.Abs(_vy) < 2) _vy = 0;
                }

                _carX += _vx * dt;
                _carY += _vy * dt;

                // Keep car safely inside the visible browser window (never flies off-screen)
                _carX = Math.Clamp(_carX, 24, Math.Max(24, width - 24));
                _carY = Math.Clamp(_carY, 24, Math.Max(24, height - 24));

                double speedNow = Math.Sqrt(_vx * _vx + _vy * _vy);
                double latVelNow = _vx * rightX + _vy * rightY;
                // Drift intensity comes from sharp angle difference or sideways slide while moving
                _slipAmount = speedNow > 35
                    ? Math.Clamp((Math.Abs(latVelNow) / 95.0) + (Math.Abs(angleDiff) * 0.45), 0.0, 1.0)
                    : 0.0;
            }

            double speed = Math.Sqrt(_vx * _vx + _vy * _vy);

            // Rear wheel world positions (small pseudo-3D car: length ~42, width ~22)
            double rearOffset = -13.0;
            double trackHalf = 8.5;
            var rearLeft = new Point(
                _carX + forwardX * rearOffset - rightX * trackHalf,
                _carY + forwardY * rearOffset - rightY * trackHalf);
            var rearRight = new Point(
                _carX + forwardX * rearOffset + rightX * trackHalf,
                _carY + forwardY * rearOffset + rightY * trackHalf);

            // Add fading tire skid marks when drifting
            if (_hasPrevRear && speed > 45 && _slipAmount > 0.12)
            {
                double skidAlpha = Math.Clamp(_slipAmount * 0.62, 0.12, 0.55);
                double skidWidth = 2.6 + _slipAmount * 1.4;
                _skids.Add(new SkidSegment { P1 = _prevRearLeft, P2 = rearLeft, Alpha = skidAlpha, Width = skidWidth });
                _skids.Add(new SkidSegment { P1 = _prevRearRight, P2 = rearRight, Alpha = skidAlpha, Width = skidWidth });
                while (_skids.Count > MaxSkids) _skids.RemoveAt(0);
            }
            _prevRearLeft = rearLeft;
            _prevRearRight = rearRight;
            _hasPrevRear = true;

            // Spawn soft layered drift smoke from rear tires
            if (speed > 40 && _slipAmount > 0.15)
            {
                _smokeAccumulator += dt * (24.0 + _slipAmount * 48.0);
                while (_smokeAccumulator >= 1.0)
                {
                    _smokeAccumulator -= 1.0;
                    SpawnSmoke(rearLeft.X, rearLeft.Y, -_vx * 0.08, -_vy * 0.08, _slipAmount);
                    SpawnSmoke(rearRight.X, rearRight.Y, -_vx * 0.08, -_vy * 0.08, _slipAmount);
                }
            }

            // Fade out old skid marks progressively so the screen stays clean
            for (int i = _skids.Count - 1; i >= 0; i--)
            {
                var s = _skids[i];
                s.Alpha -= dt * 0.12;
                if (s.Alpha <= 0.01)
                    _skids.RemoveAt(i);
                else
                    _skids[i] = s;
            }

            // Update smoke puffs
            for (int i = _smoke.Count - 1; i >= 0; i--)
            {
                var p = _smoke[i];
                p.Life += dt;
                if (p.Life >= p.MaxLife)
                {
                    _smoke.RemoveAt(i);
                    continue;
                }
                double progress = p.Life / p.MaxLife;
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                p.Vx *= Math.Exp(-1.8 * dt);
                p.Vy *= Math.Exp(-1.8 * dt);
                p.Radius = 4.5 + (p.MaxRadius - 4.5) * Math.Sqrt(progress);
                p.Alpha = (1.0 - progress) * (1.0 - progress) * 0.55;
                _smoke[i] = p;
            }

            // Spawn collectible items gently inside viewport
            _spawnTimer -= dt;
            if (_spawnTimer <= 0 && _items.Count < 4 && width > 120 && height > 120)
            {
                _spawnTimer = 1.6 + _rng.NextDouble() * 1.4;
                _items.Add(new CollectibleItem
                {
                    X = 60 + _rng.NextDouble() * (width - 120),
                    Y = 80 + _rng.NextDouble() * (height - 140),
                    Phase = _rng.NextDouble() * Math.PI * 2,
                    Radius = 11,
                    Kind = _rng.Next(2)
                });
            }

            // Animate items & check pickup collision
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                var item = _items[i];
                item.Phase += dt * 4.2;
                double idx = item.X - _carX;
                double idy = item.Y - _carY;
                if (idx * idx + idy * idy <= 34 * 34)
                {
                    SpawnPickupBurst(item.X, item.Y, item.Kind == 0);
                    _items.RemoveAt(i);
                    _score += item.Kind == 0 ? 10 : 20;
                    ScoreChanged?.Invoke(_score);
                    DriftSoundEffects.PlayPickup(item.Kind == 0);
                }
                else
                {
                    _items[i] = item;
                }
            }

            // Update pickup burst particles
            for (int i = _bursts.Count - 1; i >= 0; i--)
            {
                var b = _bursts[i];
                b.Life += dt;
                if (b.Life >= b.MaxLife)
                {
                    _bursts.RemoveAt(i);
                    continue;
                }
                b.X += b.Vx * dt;
                b.Y += b.Vy * dt;
                b.Vx *= Math.Exp(-3.5 * dt);
                b.Vy *= Math.Exp(-3.5 * dt);
                _bursts[i] = b;
            }

            InvalidateVisual();
        }

        private void SpawnPickupBurst(double x, double y, bool isGold)
        {
            for (int i = 0; i < 16; i++)
            {
                double ang = (Math.PI * 2.0 * i) / 16.0 + (_rng.NextDouble() - 0.5) * 0.25;
                double spd = 65 + _rng.NextDouble() * 140;
                _bursts.Add(new BurstParticle
                {
                    X = x,
                    Y = y,
                    Vx = Math.Cos(ang) * spd,
                    Vy = Math.Sin(ang) * spd,
                    Life = 0,
                    MaxLife = 0.42 + _rng.NextDouble() * 0.22,
                    Size = 2.5 + _rng.NextDouble() * 2.8,
                    IsGold = isGold
                });
            }
        }

        private void SpawnSmoke(double x, double y, double baseVx, double baseVy, double slip)
        {
            if (_smoke.Count >= MaxSmoke) _smoke.RemoveAt(0);
            double jitterX = (_rng.NextDouble() - 0.5) * 32.0;
            double jitterY = (_rng.NextDouble() - 0.5) * 32.0;
            _smoke.Add(new SmokePuff
            {
                X = x + (_rng.NextDouble() - 0.5) * 3.0,
                Y = y + (_rng.NextDouble() - 0.5) * 3.0,
                Vx = baseVx + jitterX,
                Vy = baseVy + jitterY,
                Radius = 4.5,
                MaxRadius = 15.0 + slip * 18.0 + _rng.NextDouble() * 6.0,
                Alpha = 0.45,
                Life = 0,
                MaxLife = 0.65 + _rng.NextDouble() * 0.45
            });
        }

        private static double NormalizeAngle(double a)
        {
            while (a > Math.PI) a -= Math.PI * 2;
            while (a < -Math.PI) a += Math.PI * 2;
            return a;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            // 1. Render fading dual-tone tire skid marks (visible on both dark and light backgrounds)
            for (int i = 0; i < _skids.Count; i++)
            {
                var s = _skids[i];
                byte aOuter = (byte)Math.Clamp(s.Alpha * 165, 0, 255);
                byte aInner = (byte)Math.Clamp(s.Alpha * 145, 0, 255);

                var outerPen = new Pen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(aOuter, 241, 245, 249)), s.Width + 1.4)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                var innerPen = new Pen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(aInner, 30, 41, 59)), s.Width * 0.65)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                dc.DrawLine(outerPen, s.P1, s.P2);
                dc.DrawLine(innerPen, s.P1, s.P2);
            }

            // 2. Render drifting smoke puffs
            for (int i = 0; i < _smoke.Count; i++)
            {
                var p = _smoke[i];
                dc.PushOpacity(p.Alpha);
                dc.DrawEllipse(SmokeBrushTemplate, null, new Point(p.X, p.Y), p.Radius, p.Radius);
                dc.Pop();
            }

            // 2.5. Render collectible items (cartoon pulsing gold stars & cyan gems)
            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                double pulse = 1.0 + Math.Sin(item.Phase) * 0.14;
                double r = item.Radius * pulse;
                var fillColor = item.Kind == 0
                    ? System.Windows.Media.Color.FromRgb(250, 204, 21)
                    : System.Windows.Media.Color.FromRgb(56, 189, 248);
                var glowColor = item.Kind == 0
                    ? System.Windows.Media.Color.FromArgb(95, 253, 224, 71)
                    : System.Windows.Media.Color.FromArgb(95, 125, 211, 252);
                var itemBrush = new SolidColorBrush(fillColor);
                var glowBrush = new SolidColorBrush(glowColor);
                dc.DrawEllipse(glowBrush, null, new Point(item.X, item.Y), r + 6, r + 6);
                dc.DrawEllipse(itemBrush, BodyBorderPen, new Point(item.X, item.Y), r, r);
                dc.DrawEllipse(System.Windows.Media.Brushes.White, null, new Point(item.X - r * 0.28, item.Y - r * 0.28), r * 0.24, r * 0.24);
            }

            // 2.6. Render pickup burst particles
            for (int i = 0; i < _bursts.Count; i++)
            {
                var b = _bursts[i];
                double a = Math.Clamp(1.0 - (b.Life / b.MaxLife), 0.0, 1.0);
                var col = b.IsGold
                    ? System.Windows.Media.Color.FromArgb((byte)(a * 255), 253, 224, 71)
                    : System.Windows.Media.Color.FromArgb((byte)(a * 255), 125, 211, 252);
                dc.DrawEllipse(new SolidColorBrush(col), null, new Point(b.X, b.Y), b.Size * a, b.Size * a);
            }

            // 3. Render playful flat 2D cartoon top-down car
            dc.PushTransform(new TranslateTransform(_carX, _carY));
            dc.PushTransform(new RotateTransform(_angle * 180.0 / Math.PI));

            // Headlight cones (subtle cartoon glow)
            dc.DrawRectangle(HeadlightBeamBrush, null, new Rect(18, -9, 34, 5.5));
            dc.DrawRectangle(HeadlightBeamBrush, null, new Rect(18, 3.5, 34, 5.5));

            // Cartoon wheels with crisp dark outline
            dc.DrawRoundedRectangle(TireBrush, null, new Rect(8, -12.5, 9, 4), 1.8, 1.8);
            dc.DrawRoundedRectangle(TireBrush, null, new Rect(8, 8.5, 9, 4), 1.8, 1.8);
            dc.DrawRoundedRectangle(TireBrush, null, new Rect(-16, -12.5, 9.5, 4), 1.8, 1.8);
            dc.DrawRoundedRectangle(TireBrush, null, new Rect(-16, 8.5, 9.5, 4), 1.8, 1.8);

            // Flat cartoon body with thick rounded outline
            dc.DrawRoundedRectangle(BodyBrush, BodyBorderPen, new Rect(-20, -10.5, 40, 21), 8, 8);

            // Center racing stripe
            dc.DrawRectangle(StripeBrush, null, new Rect(-19, -1.8, 38, 3.6));

            // Cute dark windshields
            dc.DrawRoundedRectangle(GlassBrush, null, new Rect(2.5, -7.5, 7.5, 15), 3, 3);
            dc.DrawRoundedRectangle(GlassBrush, null, new Rect(-13.5, -7, 4.5, 14), 2.2, 2.2);

            // Flat cartoon roof
            dc.DrawRoundedRectangle(RoofBrush, BodyBorderPen, new Rect(-9, -6.5, 12, 13), 4, 4);

            // Rear spoiler
            dc.DrawRoundedRectangle(TireBrush, null, new Rect(-21.5, -9.5, 3.5, 19), 1.5, 1.5);

            // Headlights
            dc.DrawRoundedRectangle(HeadlightBrush, BodyBorderPen, new Rect(17.5, -8.2, 3.2, 4.4), 1.5, 1.5);
            dc.DrawRoundedRectangle(HeadlightBrush, BodyBorderPen, new Rect(17.5, 3.8, 3.2, 4.4), 1.5, 1.5);

            // Tail / Brake lights
            var tailBrush = _slipAmount > 0.2 ? BrakeLightBrush : TailLightBrush;
            dc.DrawRoundedRectangle(tailBrush, null, new Rect(-20.8, -8.2, 2.4, 4.0), 1.2, 1.2);
            dc.DrawRoundedRectangle(tailBrush, null, new Rect(-20.8, 4.2, 2.4, 4.0), 1.2, 1.2);

            dc.Pop();
            dc.Pop();
        }
    }

    internal static class DriftSoundEffects
    {
        private static readonly object _playLock = new();
        private static readonly byte[] _goldWav = GeneratePickupWav(true);
        private static readonly byte[] _gemWav = GeneratePickupWav(false);
        private static SoundPlayer? _activePlayer;
        private static MemoryStream? _activeStream;

        public static void PlayPickup(bool isGold)
        {
            byte[] bytes = isGold ? _goldWav : _gemWav;
            _ = Task.Run(() =>
            {
                try
                {
                    lock (_playLock)
                    {
                        try { _activePlayer?.Stop(); } catch { }
                        try { _activePlayer?.Dispose(); } catch { }
                        try { _activeStream?.Dispose(); } catch { }
                        _activeStream = new MemoryStream(bytes, writable: false);
                        _activePlayer = new SoundPlayer(_activeStream);
                        _activePlayer.Load();
                        _activePlayer.Play();
                    }
                }
                catch { }
            });
        }

        private static byte[] GeneratePickupWav(bool isGold)
        {
            const int sr = 44100;
            const double dur = 0.48;
            const int trailingSilence = sr / 20; // 50ms pure zero tail
            int count = (int)(sr * dur);
            short[] samples = new short[count + trailingSilence];
            double f1 = isGold ? 783.99 : 880.0;   // G5 / A5
            double f2 = isGold ? 1174.66 : 1318.51; // D6 / E6
            double f3 = isGold ? 1567.98 : 1760.0;  // G6 / A6
            double amp = 0.28 * short.MaxValue;

            for (int i = 0; i < count; i++)
            {
                double t = (double)i / sr;
                double n1 = Math.Sin(2 * Math.PI * f1 * t) * Math.Exp(-10.0 * t) * 0.45;
                double n2 = t >= 0.065
                    ? Math.Sin(2 * Math.PI * f2 * (t - 0.065)) * Math.Exp(-9.0 * (t - 0.065)) * 0.35
                    : 0;
                double n3 = t >= 0.130
                    ? Math.Sin(2 * Math.PI * f3 * (t - 0.130)) * Math.Exp(-8.0 * (t - 0.130)) * 0.25
                    : 0;

                // Pure raised-cosine fade-in (10ms) and fade-out (80ms) — zero clipping, zero distortion
                double env = 1.0;
                if (t < 0.010)
                    env = 0.5 * (1.0 - Math.Cos(Math.PI * (t / 0.010)));
                else if (t > dur - 0.080)
                    env = 0.5 * (1.0 - Math.Cos(Math.PI * Math.Clamp((dur - t) / 0.080, 0, 1)));

                double val = (n1 + n2 + n3) * env;
                samples[i] = (short)Math.Clamp(val * amp, short.MinValue, short.MaxValue);
            }
            return WrapWav(samples, sr);
        }

        private static byte[] WrapWav(short[] samples, int sampleRate)
        {
            using var ms = new MemoryStream(44 + samples.Length * 2);
            using var bw = new BinaryWriter(ms);
            int dataSize = samples.Length * 2;
            bw.Write(new[] { 'R', 'I', 'F', 'F' });
            bw.Write(36 + dataSize);
            bw.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
            bw.Write(16);
            bw.Write((short)1);
            bw.Write((short)1);
            bw.Write(sampleRate);
            bw.Write(sampleRate * 2);
            bw.Write((short)2);
            bw.Write((short)16);
            bw.Write(new[] { 'd', 'a', 't', 'a' });
            bw.Write(dataSize);
            foreach (short s in samples) bw.Write(s);
            return ms.ToArray();
        }
    }
}
