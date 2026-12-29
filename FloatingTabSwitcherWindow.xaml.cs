using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Point = System.Windows.Point;

namespace imgsaver
{
    public partial class FloatingTabSwitcherWindow : Window
    {
        private readonly BrowserWindow _ownerBrowser;
        private bool _isDragging = false;
        private bool _dragMoved = false;
        private Point _dragStartScreen;
        private double _startLeft;
        private double _startTop;
        private bool _arrowFlipped = false;

        public FloatingTabSwitcherWindow(BrowserWindow owner)
        {
            InitializeComponent();
            _ownerBrowser = owner;
            Owner = owner;

            owner.LocationChanged += Owner_BoundsChanged;
            owner.SizeChanged += Owner_BoundsChanged;
            owner.StateChanged += Owner_StateChanged;
            Closed += (_, _) =>
            {
                owner.LocationChanged -= Owner_BoundsChanged;
                owner.SizeChanged -= Owner_BoundsChanged;
                owner.StateChanged -= Owner_StateChanged;
            };
        }

        public void ApplyVisualSettings(int scalePercent, int tabA, int tabB, int activeTabOneBased, double offsetX, double offsetY)
        {
            double s = Math.Clamp(scalePercent, 70, 160) / 100.0;
            PillScale.ScaleX = s;
            PillScale.ScaleY = s;

            TxtTabA.Text = tabA.ToString();
            TxtTabB.Text = tabB.ToString();

            var activeBrush = System.Windows.Media.Brushes.White;
            var mutedBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(147, 197, 253));
            TxtTabA.Foreground = activeTabOneBased == tabA ? activeBrush : mutedBrush;
            TxtTabB.Foreground = activeTabOneBased == tabB ? activeBrush : mutedBrush;

            SyncPosition(offsetX, offsetY);
        }

        public void SyncPosition(double offsetX, double offsetY)
        {
            if (!_ownerBrowser.IsLoaded || _ownerBrowser.WindowState == WindowState.Minimized) return;
            double maxX = Math.Max(10, _ownerBrowser.ActualWidth - Math.Max(80, ActualWidth));
            double maxY = Math.Max(40, _ownerBrowser.ActualHeight - Math.Max(40, ActualHeight));
            Left = _ownerBrowser.Left + Math.Clamp(offsetX, 8, maxX);
            Top = _ownerBrowser.Top + Math.Clamp(offsetY, 40, maxY);
        }

        public void AnimateSwitchArrow(bool? pointLeft = null)
        {
            _arrowFlipped = pointLeft ?? !_arrowFlipped;
            double targetAngle = _arrowFlipped ? 180.0 : 0.0;

            var rotAnim = new DoubleAnimation(targetAngle, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            ArrowRotate.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, rotAnim);
        }

        private void Owner_BoundsChanged(object? sender, EventArgs e)
        {
            _ownerBrowser.RepositionFloatingTabSwitcher();
        }

        private void Owner_StateChanged(object? sender, EventArgs e)
        {
            if (_ownerBrowser.WindowState == WindowState.Minimized)
                Hide();
            else
            {
                if (!IsVisible) Show();
                _ownerBrowser.RepositionFloatingTabSwitcher();
            }
        }

        private void Pill_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isDragging = true;
            _dragMoved = false;
            _dragStartScreen = PointToScreen(e.GetPosition(this));
            _startLeft = Left;
            _startTop = Top;
            PillBorder.CaptureMouse();
            e.Handled = true;
        }

        private void Pill_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_isDragging) return;
            Point currentScreen = PointToScreen(e.GetPosition(this));
            double dx = currentScreen.X - _dragStartScreen.X;
            double dy = currentScreen.Y - _dragStartScreen.Y;

            if (!_dragMoved && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4))
                _dragMoved = true;

            if (_dragMoved)
            {
                Left = _startLeft + dx;
                Top = _startTop + dy;
            }
        }

        private void Pill_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDragging) return;
            _isDragging = false;
            PillBorder.ReleaseMouseCapture();

            if (_dragMoved)
            {
                _ownerBrowser.SaveFloatingTabSwitcherPosition(Left - _ownerBrowser.Left, Top - _ownerBrowser.Top);
            }
            else
            {
                _ownerBrowser.TriggerQuickTabSwitch(1);
            }
            e.Handled = true;
        }

        private void Pill_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            _ownerBrowser.TriggerQuickTabSwitch(-1);
            e.Handled = true;
        }
    }
}
