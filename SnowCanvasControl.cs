using System;
using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace imgsaver
{
    public class SnowCanvasControl : FrameworkElement
    {
        private const int FlakeCount = 60;
        private const int MaxScatterParticles = 48;
        private const int ColumnCount = 180;
        private const float MaxSnowHeight = 24f;

        private struct Snowflake
        {
            public double X;
            public double Y;
            public double Vy;
            public double Vx;
            public double Radius;
            public double Phase;
            public double PhaseSpeed;
            public int Tier; // 0..3 opacity tier
        }

        private struct ScatterParticle
        {
            public bool Active;
            public double X;
            public double Y;
            public double Vx;
            public double Vy;
            public double Radius;
            public int Life;
            public int MaxLife;
        }

        private static readonly Brush[] FlakeCoreBrushes =
        {
            Freeze(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255))),
            Freeze(new SolidColorBrush(Color.FromArgb(165, 255, 255, 255))),
            Freeze(new SolidColorBrush(Color.FromArgb(205, 255, 255, 255))),
            Freeze(new SolidColorBrush(Color.FromArgb(235, 240, 248, 255)))
        };

        private static readonly Brush FlakeGlowBrush = Freeze(new SolidColorBrush(Color.FromArgb(42, 224, 242, 254)));
        private static readonly Brush ScatterBrush = Freeze(new SolidColorBrush(Color.FromArgb(190, 255, 255, 255)));

        private static readonly Brush SnowBankFill = FreezeGradient(
            Color.FromArgb(215, 248, 250, 252),
            Color.FromArgb(235, 226, 232, 240));

        private static readonly Pen SnowBankRimPen = FreezePen(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), 1.2);

        private readonly Random _rng = new();
        private readonly Snowflake[] _flakes = new Snowflake[FlakeCount];
        private readonly ScatterParticle[] _scatter = new ScatterParticle[MaxScatterParticles];
        private readonly float[] _snowDepth = new float[ColumnCount];
        private readonly float[] _smoothBuffer = new float[ColumnCount];
        private bool _initialized;
        private int _scatterCursor;

        private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

        private static Brush FreezeGradient(Color top, Color bottom)
        {
            var g = new LinearGradientBrush(top, bottom, 90);
            g.Freeze();
            return g;
        }

        private static Pen FreezePen(Brush b, double thickness)
        {
            b.Freeze();
            var p = new Pen(b, thickness);
            p.Freeze();
            return p;
        }

        private void EnsureInitialized(double width, double height)
        {
            if (_initialized || width <= 0 || height <= 0) return;
            _initialized = true;

            for (int i = 0; i < FlakeCount; i++)
            {
                _flakes[i] = CreateFlake(width, _rng.NextDouble() * height);
            }
        }

        private Snowflake CreateFlake(double width, double startY)
        {
            double radius = 0.75 + _rng.NextDouble() * 1.15;
            return new Snowflake
            {
                X = _rng.NextDouble() * Math.Max(10, width),
                Y = startY,
                Vy = 0.40 + _rng.NextDouble() * 0.65 + radius * 0.12,
                Vx = (_rng.NextDouble() - 0.5) * 0.20,
                Radius = radius,
                Phase = _rng.NextDouble() * Math.PI * 2.0,
                PhaseSpeed = 0.025 + _rng.NextDouble() * 0.035,
                Tier = _rng.Next(0, FlakeCoreBrushes.Length)
            };
        }

        public void Step(double dtScale = 1.0)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 0 || h <= 0) return;

            EnsureInitialized(w, h);

            // 1. Update falling snowflakes.
            for (int i = 0; i < FlakeCount; i++)
            {
                ref var f = ref _flakes[i];
                f.Phase += f.PhaseSpeed * dtScale;
                f.X += (f.Vx + Math.Sin(f.Phase) * 0.35) * dtScale;
                f.Y += f.Vy * dtScale;

                if (f.X < -6) f.X = w + 5;
                else if (f.X > w + 6) f.X = -5;

                int col = Math.Clamp((int)(f.X / w * ColumnCount), 0, ColumnCount - 1);
                double surfaceY = h - _snowDepth[col];

                if (f.Y >= surfaceY)
                {
                    if (_snowDepth[col] < MaxSnowHeight)
                    {
                        float add = (float)(0.12 * f.Radius);
                        _snowDepth[col] = Math.Min(MaxSnowHeight, _snowDepth[col] + add);
                        if (col > 0)
                            _snowDepth[col - 1] = Math.Min(MaxSnowHeight, _snowDepth[col - 1] + add * 0.55f);
                        if (col < ColumnCount - 1)
                            _snowDepth[col + 1] = Math.Min(MaxSnowHeight, _snowDepth[col + 1] + add * 0.55f);
                    }

                    f = CreateFlake(w, -4 - _rng.NextDouble() * 14);
                }
            }

            // 2. Gentle drift smoothing so snow forms soft natural hills.
            for (int i = 0; i < ColumnCount; i++)
            {
                float prev = i > 0 ? _snowDepth[i - 1] : _snowDepth[i];
                float curr = _snowDepth[i];
                float next = i < ColumnCount - 1 ? _snowDepth[i + 1] : _snowDepth[i];
                _smoothBuffer[i] = curr * 0.86f + (prev + next) * 0.07f;
            }
            Array.Copy(_smoothBuffer, _snowDepth, ColumnCount);

            // 3. Update scatter particles.
            for (int i = 0; i < MaxScatterParticles; i++)
            {
                ref var p = ref _scatter[i];
                if (!p.Active) continue;

                p.X += p.Vx * dtScale;
                p.Y += p.Vy * dtScale;
                p.Vy += 0.14 * dtScale; // gravity
                p.Vx *= 0.97;
                p.Life++;

                if (p.Life >= p.MaxLife || p.Y > h + 4)
                    p.Active = false;
            }

            InvalidateVisual();
        }

        public void BrushSnowAt(double localX, double localY, double speedFactor)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 0 || h <= 0) return;

            int centerCol = Math.Clamp((int)(localX / w * ColumnCount), 0, ColumnCount - 1);
            int brushCols = Math.Clamp((int)(10 + speedFactor * 0.35), 8, 22);

            bool clearedAny = false;
            for (int c = Math.Max(0, centerCol - brushCols); c <= Math.Min(ColumnCount - 1, centerCol + brushCols); c++)
            {
                double dist = Math.Abs(c - centerCol) / (double)brushCols;
                float surfaceY = (float)(h - _snowDepth[c]);
                if (localY < surfaceY - 22) continue;

                float factor = (float)(1.0 - dist * dist);
                float removed = _snowDepth[c] * Math.Min(0.95f, 0.55f * factor + 0.25f);
                if (removed > 0.35f)
                {
                    _snowDepth[c] = Math.Max(0f, _snowDepth[c] - removed);
                    clearedAny = true;

                    if (_rng.NextDouble() < 0.32)
                    {
                        double px = (c + 0.5) / ColumnCount * w;
                        SpawnScatter(px, h - _snowDepth[c] - 2, (_rng.NextDouble() - 0.5) * 3.4, -1.2 - _rng.NextDouble() * 2.2);
                    }
                }
            }

            // Also blow nearby falling flakes away from cursor.
            if (clearedAny || localY >= h - MaxSnowHeight - 30)
            {
                for (int i = 0; i < FlakeCount; i++)
                {
                    double dx = _flakes[i].X - localX;
                    double dy = _flakes[i].Y - localY;
                    if (dx * dx + dy * dy < 1400)
                    {
                        _flakes[i].Vx += Math.Sign(dx == 0 ? 1 : dx) * 0.55;
                        _flakes[i].Vy = Math.Max(0.4, _flakes[i].Vy - 0.25);
                    }
                }
            }
        }

        public void ShakeSnow(double intensity)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 0 || h <= 0) return;

            float dropFactor = (float)Math.Clamp(intensity * 0.032, 0.08, 0.85);
            for (int i = 0; i < ColumnCount; i++)
            {
                if (_snowDepth[i] > 0.8f)
                {
                    float lost = _snowDepth[i] * dropFactor;
                    _snowDepth[i] = Math.Max(0f, _snowDepth[i] - lost);

                    if (lost > 0.8f && _rng.NextDouble() < 0.14)
                    {
                        double px = (i + 0.5) / ColumnCount * w;
                        SpawnScatter(px, h - _snowDepth[i] - 3, (_rng.NextDouble() - 0.5) * 4.2, -1.5 - _rng.NextDouble() * 2.5);
                    }
                }
            }
        }

        private void SpawnScatter(double x, double y, double vx, double vy)
        {
            _scatter[_scatterCursor] = new ScatterParticle
            {
                Active = true,
                X = x,
                Y = y,
                Vx = vx,
                Vy = vy,
                Radius = 1.2 + _rng.NextDouble() * 1.6,
                Life = 0,
                MaxLife = 16 + _rng.Next(0, 14)
            };
            _scatterCursor = (_scatterCursor + 1) % MaxScatterParticles;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 0 || h <= 0) return;

            // 1. Render falling snowflakes (soft fade-in near top).
            for (int i = 0; i < FlakeCount; i++)
            {
                ref readonly var f = ref _flakes[i];
                if (f.Y < 0 || f.Y > h) continue;

                // Softly skip drawing if above top fade zone.
                double topFade = Math.Clamp(f.Y / 22.0, 0.0, 1.0);
                if (topFade <= 0.05) continue;

                var pt = new Point(f.X, f.Y);
                if (f.Radius > 2.1 && topFade > 0.5)
                    dc.DrawEllipse(FlakeGlowBrush, null, pt, f.Radius * 1.65, f.Radius * 1.65);

                dc.DrawEllipse(FlakeCoreBrushes[f.Tier], null, pt, f.Radius * topFade, f.Radius * topFade);
            }

            // 2. Render scatter particles.
            for (int i = 0; i < MaxScatterParticles; i++)
            {
                ref readonly var p = ref _scatter[i];
                if (!p.Active) continue;

                double scale = 1.0 - (p.Life / (double)p.MaxLife);
                dc.DrawEllipse(ScatterBrush, null, new Point(p.X, p.Y), p.Radius * scale, p.Radius * scale);
            }

            // 3. Render accumulated snow bank as a smooth curve along the bottom.
            bool hasSnow = false;
            for (int i = 0; i < ColumnCount; i++)
            {
                if (_snowDepth[i] > 0.25f)
                {
                    hasSnow = true;
                    break;
                }
            }

            if (!hasSnow) return;

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(0, h), true, true);
                ctx.LineTo(new Point(0, h - _snowDepth[0]), true, false);

                double colW = w / (ColumnCount - 1);
                for (int i = 0; i < ColumnCount - 1; i++)
                {
                    double x1 = i * colW;
                    double y1 = h - _snowDepth[i];
                    double x2 = (i + 1) * colW;
                    double y2 = h - _snowDepth[i + 1];
                    double midX = (x1 + x2) * 0.5;
                    double midY = (y1 + y2) * 0.5;

                    ctx.QuadraticBezierTo(new Point(x1, y1), new Point(midX, midY), true, false);
                }

                ctx.LineTo(new Point(w, h - _snowDepth[ColumnCount - 1]), true, false);
                ctx.LineTo(new Point(w, h), true, false);
            }
            geo.Freeze();

            dc.DrawGeometry(SnowBankFill, SnowBankRimPen, geo);
        }
    }
}
