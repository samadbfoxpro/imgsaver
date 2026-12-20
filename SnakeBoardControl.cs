using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace imgsaver
{
    public class SnakeBoardControl : FrameworkElement
    {
        private static readonly Brush BoardBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(170, 18, 20, 26)));
        private static readonly Pen GridLinePen = FreezePen(new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)), 0.6);
        private static readonly Pen BorderPen = FreezePen(new SolidColorBrush(Color.FromArgb(130, 82, 92, 115)), 1.5);

        private static readonly Brush WallBrush = Freeze(new SolidColorBrush(Color.FromArgb(230, 71, 85, 105)));
        private static readonly Brush WallHighlightBrush = Freeze(new SolidColorBrush(Color.FromArgb(140, 148, 163, 184)));

        private static readonly Brush SnakeHeadBrush = Freeze(new SolidColorBrush(Color.FromRgb(52, 211, 153)));
        private static readonly Brush SnakeBodyEvenBrush = Freeze(new SolidColorBrush(Color.FromRgb(16, 185, 129)));
        private static readonly Brush SnakeBodyOddBrush = Freeze(new SolidColorBrush(Color.FromRgb(5, 150, 105)));
        private static readonly Brush EyeBrush = Freeze(new SolidColorBrush(Color.FromRgb(15, 23, 42)));

        private static readonly Brush CoinBrush = Freeze(new SolidColorBrush(Color.FromRgb(250, 204, 21)));
        private static readonly Brush CoinCoreBrush = Freeze(new SolidColorBrush(Color.FromRgb(254, 240, 138)));

        private static readonly Brush GemBrush = Freeze(new SolidColorBrush(Color.FromRgb(56, 189, 248)));
        private static readonly Brush SlowMoBrush = Freeze(new SolidColorBrush(Color.FromRgb(167, 139, 250)));

        private static readonly Brush TrapBrush = Freeze(new SolidColorBrush(Color.FromRgb(239, 68, 68)));
        private static readonly Brush TrapCoreBrush = Freeze(new SolidColorBrush(Color.FromRgb(254, 202, 202)));

        private static readonly Pen PortalPenA = FreezePen(new SolidColorBrush(Color.FromRgb(56, 189, 248)), 2.2);
        private static readonly Pen PortalPenB = FreezePen(new SolidColorBrush(Color.FromRgb(192, 132, 252)), 2.2);

        private static readonly Brush BannerBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(190, 16, 185, 129)));
        private static readonly Brush BannerTextBrush = Freeze(new SolidColorBrush(Colors.White));

        private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }
        private static Pen FreezePen(Brush b, double thickness)
        {
            b.Freeze();
            var p = new Pen(b, thickness);
            p.Freeze();
            return p;
        }

        public SnakeGameEngine? Engine { get; set; }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 0 || h <= 0) return;

            double cellSize = Math.Min(w, h) / SnakeGameEngine.GridSize;
            double boardSize = cellSize * SnakeGameEngine.GridSize;
            double offsetX = (w - boardSize) * 0.5;
            double offsetY = (h - boardSize) * 0.5;

            var boardRect = new Rect(offsetX, offsetY, boardSize, boardSize);
            dc.DrawRoundedRectangle(BoardBgBrush, BorderPen, boardRect, 6, 6);

            // Subtle grid lines.
            for (int i = 1; i < SnakeGameEngine.GridSize; i++)
            {
                double x = offsetX + i * cellSize;
                double y = offsetY + i * cellSize;
                dc.DrawLine(GridLinePen, new Point(x, offsetY), new Point(x, offsetY + boardSize));
                dc.DrawLine(GridLinePen, new Point(offsetX, y), new Point(offsetX + boardSize, y));
            }

            if (Engine == null) return;

            // Static walls.
            foreach (var wall in Engine.Walls)
            {
                double wx = offsetX + wall.X * cellSize + 1;
                double wy = offsetY + wall.Y * cellSize + 1;
                double ws = Math.Max(2, cellSize - 2);
                dc.DrawRoundedRectangle(WallBrush, null, new Rect(wx, wy, ws, ws), 2, 2);
                dc.DrawRectangle(WallHighlightBrush, null, new Rect(wx + 1, wy + 1, Math.Max(1, ws - 2), 2));
            }

            // Portals.
            foreach (var portal in Engine.Portals)
            {
                Pen pPen = portal.ColorIndex == 0 ? PortalPenA : PortalPenB;
                DrawPortal(dc, offsetX, offsetY, cellSize, portal.A, pPen);
                DrawPortal(dc, offsetX, offsetY, cellSize, portal.B, pPen);
            }

            // Moving traps.
            foreach (var trap in Engine.MovingTraps)
            {
                double cx = offsetX + (trap.X + 0.5) * cellSize;
                double cy = offsetY + (trap.Y + 0.5) * cellSize;
                double r = cellSize * 0.36;

                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(new Point(cx, cy - r), true, true);
                    ctx.LineTo(new Point(cx + r, cy), true, false);
                    ctx.LineTo(new Point(cx, cy + r), true, false);
                    ctx.LineTo(new Point(cx - r, cy), true, false);
                }
                geo.Freeze();
                dc.DrawGeometry(TrapBrush, null, geo);
                dc.DrawEllipse(TrapCoreBrush, null, new Point(cx, cy), r * 0.32, r * 0.32);
            }

            // Normal coin.
            {
                double cx = offsetX + (Engine.Coin.X + 0.5) * cellSize;
                double cy = offsetY + (Engine.Coin.Y + 0.5) * cellSize;
                double r = cellSize * 0.34;
                dc.DrawEllipse(CoinBrush, null, new Point(cx, cy), r, r);
                dc.DrawEllipse(CoinCoreBrush, null, new Point(cx - r * 0.2, cy - r * 0.2), r * 0.35, r * 0.35);
            }

            // Bonus item.
            if (Engine.ActiveBonusType != BonusType.None)
            {
                double cx = offsetX + (Engine.BonusPoint.X + 0.5) * cellSize;
                double cy = offsetY + (Engine.BonusPoint.Y + 0.5) * cellSize;
                double r = cellSize * 0.36;
                Brush bBrush = Engine.ActiveBonusType == BonusType.GoldenGem ? GemBrush : SlowMoBrush;
                dc.DrawEllipse(bBrush, null, new Point(cx, cy), r, r);
            }

            // Snake segments (tail to head).
            for (int i = Engine.Snake.Count - 1; i >= 0; i--)
            {
                var seg = Engine.Snake[i];
                double sx = offsetX + seg.X * cellSize + 1;
                double sy = offsetY + seg.Y * cellSize + 1;
                double ss = Math.Max(2, cellSize - 2);

                if (i == 0)
                {
                    dc.DrawRoundedRectangle(SnakeHeadBrush, null, new Rect(sx, sy, ss, ss), 3.5, 3.5);
                    DrawEyes(dc, sx, sy, ss, Engine.CurrentDirection);
                }
                else
                {
                    Brush b = (i % 2 == 0) ? SnakeBodyEvenBrush : SnakeBodyOddBrush;
                    dc.DrawRoundedRectangle(b, null, new Rect(sx, sy, ss, ss), 2.5, 2.5);
                }
            }

            // Level-up toast inside board.
            if (Engine.LevelUpBannerTicks > 0)
            {
                double bw = Math.Min(160, boardSize * 0.65);
                double bh = 28;
                var rect = new Rect(offsetX + (boardSize - bw) * 0.5, offsetY + 12, bw, bh);
                dc.DrawRoundedRectangle(BannerBgBrush, null, rect, 14, 14);

                var ft = new FormattedText(
                    $"مرحله {Engine.Level}!",
                    CultureInfo.CurrentUICulture,
                    System.Windows.FlowDirection.RightToLeft,
                    new Typeface("Segoe UI"),
                    13,
                    BannerTextBrush,
                    VisualTreeHelper.GetDpi(this).PixelsPerDip);

                dc.DrawText(ft, new Point(
                    rect.X + (rect.Width + ft.Width) * 0.5,
                    rect.Y + (rect.Height - ft.Height) * 0.5));
            }
        }

        private static void DrawPortal(DrawingContext dc, double offsetX, double offsetY, double cellSize, GridPoint p, Pen pen)
        {
            double cx = offsetX + (p.X + 0.5) * cellSize;
            double cy = offsetY + (p.Y + 0.5) * cellSize;
            double r = cellSize * 0.36;
            dc.DrawEllipse(null, pen, new Point(cx, cy), r, r);
        }

        private static void DrawEyes(DrawingContext dc, double sx, double sy, double ss, SnakeDirection dir)
        {
            double er = Math.Max(1.2, ss * 0.13);
            Point e1, e2;

            switch (dir)
            {
                case SnakeDirection.Up:
                    e1 = new Point(sx + ss * 0.28, sy + ss * 0.28);
                    e2 = new Point(sx + ss * 0.72, sy + ss * 0.28);
                    break;
                case SnakeDirection.Down:
                    e1 = new Point(sx + ss * 0.28, sy + ss * 0.72);
                    e2 = new Point(sx + ss * 0.72, sy + ss * 0.72);
                    break;
                case SnakeDirection.Left:
                    e1 = new Point(sx + ss * 0.28, sy + ss * 0.28);
                    e2 = new Point(sx + ss * 0.28, sy + ss * 0.72);
                    break;
                default:
                    e1 = new Point(sx + ss * 0.72, sy + ss * 0.28);
                    e2 = new Point(sx + ss * 0.72, sy + ss * 0.72);
                    break;
            }

            dc.DrawEllipse(EyeBrush, null, e1, er, er);
            dc.DrawEllipse(EyeBrush, null, e2, er, er);
        }
    }
}
