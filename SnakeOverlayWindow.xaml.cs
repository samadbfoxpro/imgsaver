using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace imgsaver
{
    public partial class SnakeOverlayWindow : Window
    {
        private readonly SnakeGameEngine _engine = new();
        private readonly DispatcherTimer _timer = new();
        private SnakeSavedData _savedData;
        private bool _isPaused = true;
        private bool _isCompact;
        private bool _isInitializing = true;

        public SnakeOverlayWindow()
        {
            InitializeComponent();

            _savedData = SnakeGameStorage.Load();
            _engine.SetRecords(_savedData.HighScore, _savedData.HighestLevel);

            BoardControl.Engine = _engine;

            _timer.Tick += GameTimer_Tick;

            Opacity = _savedData.Opacity;
            SldOpacity.Value = _savedData.Opacity;

            Loaded += SnakeOverlayWindow_Loaded;
            Closing += SnakeOverlayWindow_Closing;
            _isInitializing = false;
        }

        private void SnakeOverlayWindow_Loaded(object sender, RoutedEventArgs e)
        {
            PositionWindow();

            if (_savedData.SavedSession != null &&
                !_savedData.SavedSession.IsGameOver &&
                _engine.RestoreFromSnapshot(_savedData.SavedSession, _savedData.HighScore, _savedData.HighestLevel))
            {
                _isPaused = true;
                UpdateHud();
                BoardControl.InvalidateVisual();
                ShowOverlay(
                    "ادامه بازی قبلی؟",
                    $"مرحله {_engine.Level}  |  امتیاز: {_engine.Score}\nرکورد کل: {_engine.HighScore}",
                    "ادامه",
                    showRestart: true);
            }
            else
            {
                StartFreshGame(autoStart: true);
            }
        }

        private void PositionWindow()
        {
            if (_savedData.WindowLeft.HasValue && _savedData.WindowTop.HasValue)
            {
                var workArea = SystemParameters.WorkArea;
                double left = Math.Clamp(_savedData.WindowLeft.Value, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width));
                double top = Math.Clamp(_savedData.WindowTop.Value, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height));
                Left = left;
                Top = top;
                return;
            }

            if (Owner != null)
            {
                Left = Owner.Left + Math.Max(20, Owner.ActualWidth - Width - 28);
                Top = Owner.Top + 110;
            }
            else
            {
                var workArea = SystemParameters.WorkArea;
                Left = workArea.Right - Width - 28;
                Top = workArea.Top + 110;
            }
        }

        public void PrepareForShow()
        {
            if (!IsLoaded) return;

            if (!_engine.IsGameOver && _engine.Snake.Count > 0 && _isPaused)
            {
                ShowOverlay(
                    "توقف بازی",
                    $"مرحله {_engine.Level}  |  امتیاز: {_engine.Score}",
                    "ادامه",
                    showRestart: true);
            }
        }

        private void StartFreshGame(bool autoStart)
        {
            _engine.StartNewGame();
            _isPaused = !autoStart;
            UpdateHud();
            BoardControl.InvalidateVisual();

            if (autoStart)
            {
                HideOverlay();
                StartTimer();
            }
            else
            {
                _timer.Stop();
                ShowOverlay("آماده شروع", "برای شروع کلید ادامه را بزنید", "شروع", showRestart: false);
            }

            SaveStateToDisk();
        }

        private void StartTimer()
        {
            _timer.Interval = TimeSpan.FromMilliseconds(_engine.CurrentTickIntervalMs);
            _timer.Start();
            BtnPauseResume.Content = "⏸";
        }

        private void PauseGame(bool showOverlayCard = true)
        {
            _isPaused = true;
            _timer.Stop();
            BtnPauseResume.Content = "▶";

            if (showOverlayCard && !_engine.IsGameOver)
            {
                ShowOverlay(
                    "توقف موقت",
                    $"مرحله {_engine.Level}  |  امتیاز: {_engine.Score}",
                    "ادامه (Space)",
                    showRestart: true);
            }

            SaveStateToDisk();
        }

        private void ResumeGame()
        {
            if (_engine.IsGameOver)
            {
                StartFreshGame(autoStart: true);
                return;
            }

            _isPaused = false;
            HideOverlay();
            StartTimer();
            Focus();
        }

        private void GameTimer_Tick(object? sender, EventArgs e)
        {
            if (_isPaused || _engine.IsGameOver)
            {
                _timer.Stop();
                return;
            }

            var result = _engine.Step();

            int targetMs = _engine.CurrentTickIntervalMs;
            if ((int)_timer.Interval.TotalMilliseconds != targetMs)
                _timer.Interval = TimeSpan.FromMilliseconds(targetMs);

            UpdateHud();
            BoardControl.InvalidateVisual();

            if (result.HighScoreBeaten || result.LeveledUp)
                SaveStateToDisk();

            if (result.GameOver)
            {
                _timer.Stop();
                _isPaused = true;
                BtnPauseResume.Content = "▶";
                SaveStateToDisk();

                string recordText = _engine.Score >= _engine.HighScore && _engine.Score > 0
                    ? "🏆 رکورد جدید ثبت شد!"
                    : $"رکورد کل: {_engine.HighScore}";

                ShowOverlay(
                    "پایان بازی!",
                    $"امتیاز: {_engine.Score}  |  مرحله: {_engine.Level}\n{recordText}",
                    "بازی دوباره",
                    showRestart: false);
            }
        }

        private void UpdateHud()
        {
            TxtScore.Text = $"امتیاز: {_engine.Score}";
            TxtLevel.Text = $"مرحله: {_engine.Level}";
            TxtHighScore.Text = $"رکورد: {_engine.HighScore}";

            ProgLevel.Maximum = _engine.CoinsTarget;
            ProgLevel.Value = _engine.CoinsInLevel;

            BadgeSlowMo.Visibility = _engine.SlowMoTicksRemaining > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowOverlay(string title, string subtitle, string primaryText, bool showRestart)
        {
            TxtOverlayTitle.Text = title;
            TxtOverlaySubtitle.Text = subtitle;
            BtnOverlayPrimary.Content = primaryText;
            BtnOverlayRestart.Visibility = showRestart ? Visibility.Visible : Visibility.Collapsed;
            StateOverlay.Visibility = Visibility.Visible;
        }

        private void HideOverlay()
        {
            StateOverlay.Visibility = Visibility.Collapsed;
        }

        private void SaveStateToDisk()
        {
            _savedData.HighScore = Math.Max(_savedData.HighScore, _engine.HighScore);
            _savedData.HighestLevel = Math.Max(_savedData.HighestLevel, _engine.HighestLevel);
            _savedData.Opacity = Opacity;
            _savedData.WindowLeft = Left;
            _savedData.WindowTop = Top;
            _savedData.SavedSession = _engine.IsGameOver ? null : _engine.CreateSnapshot();

            SnakeGameStorage.Save(_savedData);
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
                DragMove();
        }

        private void SldOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isInitializing) return;
            Opacity = Math.Clamp(e.NewValue, 0.30, 0.98);
        }

        private void BtnPauseResume_Click(object sender, RoutedEventArgs e)
        {
            if (_isPaused)
                ResumeGame();
            else
                PauseGame();
        }

        private void BtnSizeToggle_Click(object sender, RoutedEventArgs e)
        {
            _isCompact = !_isCompact;
            if (_isCompact)
            {
                Width = 284;
                Height = 368;
            }
            else
            {
                Width = 356;
                Height = 448;
            }
        }

        public void PauseAndHide()
        {
            PauseGame(showOverlayCard: false);
            Hide();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            PauseAndHide();
        }

        private void BtnOverlayPrimary_Click(object sender, RoutedEventArgs e)
        {
            if (_engine.IsGameOver)
                StartFreshGame(autoStart: true);
            else
                ResumeGame();
        }

        private void BtnOverlayRestart_Click(object sender, RoutedEventArgs e)
        {
            StartFreshGame(autoStart: true);
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Up:
                case Key.W:
                    if (!_isPaused) _engine.EnqueueDirection(SnakeDirection.Up);
                    e.Handled = true;
                    break;
                case Key.Down:
                case Key.S:
                    if (!_isPaused) _engine.EnqueueDirection(SnakeDirection.Down);
                    e.Handled = true;
                    break;
                case Key.Left:
                case Key.A:
                    if (!_isPaused) _engine.EnqueueDirection(SnakeDirection.Left);
                    e.Handled = true;
                    break;
                case Key.Right:
                case Key.D:
                    if (!_isPaused) _engine.EnqueueDirection(SnakeDirection.Right);
                    e.Handled = true;
                    break;
                case Key.Space:
                case Key.P:
                    if (_engine.IsGameOver)
                        StartFreshGame(autoStart: true);
                    else if (_isPaused)
                        ResumeGame();
                    else
                        PauseGame();
                    e.Handled = true;
                    break;
                case Key.Enter:
                    if (_engine.IsGameOver || _isPaused)
                    {
                        ResumeGame();
                        e.Handled = true;
                    }
                    break;
                case Key.Escape:
                    PauseAndHide();
                    e.Handled = true;
                    break;
            }
        }

        public void ForceSaveAndShutdown()
        {
            _timer.Stop();
            SaveStateToDisk();
        }

        private void SnakeOverlayWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            _timer.Stop();
            SaveStateToDisk();
        }
    }
}
