using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Point = System.Windows.Point;

namespace imgsaver
{
    public partial class SnowOverlayWindow : Window
    {
        private const double StripHeight = 112.0;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out POINT lpPoint);

        private readonly Window _hostWindow;
        private readonly DispatcherTimer _timer = new();
        private double _lastHostLeft;
        private double _lastHostTop;
        private bool _hasLastHostPos;
        private POINT _lastCursor;
        private bool _hasLastCursor;
        private bool _isEnabled = true;

        public bool IsSnowEnabled => _isEnabled;

        public SnowOverlayWindow(Window hostWindow)
        {
            InitializeComponent();
            _hostWindow = hostWindow ?? throw new ArgumentNullException(nameof(hostWindow));
            Owner = _hostWindow;

            _timer.Interval = TimeSpan.FromMilliseconds(35); // ~28 FPS, ultra-lightweight
            _timer.Tick += Timer_Tick;

            _hostWindow.LocationChanged += HostWindow_LocationChanged;
            _hostWindow.SizeChanged += HostWindow_SizeChanged;
            _hostWindow.StateChanged += HostWindow_StateChanged;

            Loaded += (_, _) =>
            {
                SyncPositionToHost();
                if (_isEnabled && _hostWindow.WindowState != WindowState.Minimized)
                    _timer.Start();
            };

            Closed += (_, _) =>
            {
                _timer.Stop();
                _hostWindow.LocationChanged -= HostWindow_LocationChanged;
                _hostWindow.SizeChanged -= HostWindow_SizeChanged;
                _hostWindow.StateChanged -= HostWindow_StateChanged;
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        }

        public void SetSnowEnabled(bool enabled)
        {
            _isEnabled = enabled;
            if (enabled)
            {
                SyncPositionToHost();
                if (_hostWindow.WindowState != WindowState.Minimized)
                {
                    Show();
                    _timer.Start();
                }
            }
            else
            {
                _timer.Stop();
                Hide();
            }
        }

        private void HostWindow_LocationChanged(object? sender, EventArgs e)
        {
            if (!_isEnabled || _hostWindow.WindowState == WindowState.Minimized)
                return;

            SyncPositionToHost();

            if (_hasLastHostPos)
            {
                double dx = _hostWindow.Left - _lastHostLeft;
                double dy = _hostWindow.Top - _lastHostTop;
                double delta = Math.Sqrt(dx * dx + dy * dy);
                if (delta > 4.0)
                    SnowCanvas.ShakeSnow(delta);
            }

            _lastHostLeft = _hostWindow.Left;
            _lastHostTop = _hostWindow.Top;
            _hasLastHostPos = true;
        }

        private void HostWindow_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_isEnabled && _hostWindow.WindowState != WindowState.Minimized)
                SyncPositionToHost();
        }

        private void HostWindow_StateChanged(object? sender, EventArgs e)
        {
            if (!_isEnabled) return;

            if (_hostWindow.WindowState == WindowState.Minimized)
            {
                _timer.Stop();
                Hide();
            }
            else
            {
                SyncPositionToHost();
                Show();
                _timer.Start();
            }
        }

        private void SyncPositionToHost()
        {
            if (!_hostWindow.IsLoaded || _hostWindow.ActualWidth <= 0 || _hostWindow.ActualHeight <= 0)
                return;

            try
            {
                var source = PresentationSource.FromVisual(_hostWindow);
                if (source?.CompositionTarget != null)
                {
                    Point topLeftDev = _hostWindow.PointToScreen(new Point(0, 0));
                    Point topLeftDip = source.CompositionTarget.TransformFromDevice.Transform(topLeftDev);

                    double hostWidth = _hostWindow.ActualWidth;
                    double hostHeight = _hostWindow.ActualHeight;

                    Left = topLeftDip.X + 2;
                    Width = Math.Max(40, hostWidth - 4);
                    Height = Math.Min(StripHeight, Math.Max(40, hostHeight * 0.28));
                    Top = topLeftDip.Y + hostHeight - Height - 2;
                    return;
                }
            }
            catch
            {
                // Fallback to basic window bounds if visual is not yet connected.
            }

            Left = _hostWindow.Left + 2;
            Width = Math.Max(40, _hostWindow.ActualWidth - 4);
            Height = StripHeight;
            Top = _hostWindow.Top + _hostWindow.ActualHeight - Height - 2;
        }

        private void Timer_Tick(object? sender, EventArgs e)
        {
            if (!_isEnabled || !IsVisible)
            {
                _timer.Stop();
                return;
            }

            CheckMouseBrush();
            SnowCanvas.Step();
        }

        private void CheckMouseBrush()
        {
            if (!GetCursorPos(out POINT cursor))
                return;

            if (_hasLastCursor && cursor.X == _lastCursor.X && cursor.Y == _lastCursor.Y)
                return;

            double moveSpeed = _hasLastCursor
                ? Math.Sqrt(Math.Pow(cursor.X - _lastCursor.X, 2) + Math.Pow(cursor.Y - _lastCursor.Y, 2))
                : 4.0;

            _lastCursor = cursor;
            _hasLastCursor = true;

            try
            {
                var source = PresentationSource.FromVisual(this);
                if (source?.CompositionTarget == null) return;

                Point screenDip = source.CompositionTarget.TransformFromDevice.Transform(new Point(cursor.X, cursor.Y));
                double localX = screenDip.X - Left;
                double localY = screenDip.Y - Top;

                if (localX >= 0 && localX <= ActualWidth && localY >= 0 && localY <= ActualHeight)
                {
                    SnowCanvas.BrushSnowAt(localX, localY, moveSpeed);
                }
            }
            catch
            {
                // Ignore transient transform errors during window teardown.
            }
        }
    }
}
