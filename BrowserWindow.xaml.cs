using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using System.Linq;
using System.Windows.Threading;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Net.NetworkInformation;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using WpfDragDropEffects = System.Windows.DragDropEffects;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPanel = System.Windows.Controls.Panel;
using WpfPoint = System.Windows.Point;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;

namespace imgsaver
{
    public partial class BrowserWindow : Window
    {
        public BrowserProfile CurrentProfile { get; private set; }
        private readonly string _userDataFolder;
        private readonly string _permanentCacheFolder;
        private const long MaxDiskCacheItemBytes = 512L * 1024L * 1024L;
        private const long ChromiumDiskCacheBytes = 4L * 1024L * 1024L * 1024L;
        private BrowserSettings _currentSettings = null!;
        private string _typeBuffer = "";
        private DriftOverlayWindow? _driftOverlayWindow;
        private FloatingTabSwitcherWindow? _floatingTabSwitcher;
        private TabItem? _autoPinTargetTab;
        private SnowOverlayWindow? _snowOverlayWindow;
        private DispatcherTimer _statusFadeTimer = null!;
        private readonly Dictionary<TabItem, (TextBlock HeaderText, Border LoadingBadge)> _tabHeaderMap = new();
        private readonly Dictionary<TabItem, TabNetworkInfo> _tabNetworkStats = new();
        private readonly Dictionary<CoreWebView2, TabItem> _coreWebViewTabMap = new();
        private readonly Dictionary<TabItem, BrowserTabState> _tabStates = new();
        private readonly HashSet<TabItem> _internalNewTabs = new();
        private readonly HashSet<string> _handledDownloadUris = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _miniClipImportedImageUris = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _miniClipImportedImageSignatures = new(StringComparer.OrdinalIgnoreCase);
        private readonly string _miniClipImportFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "browser_mini_clip_imports");
        private readonly InputPlayer _browserRecordingPlayer = new InputPlayer();
        private readonly InputRecorder _browserInputRecorder = new InputRecorder();
        private string _lastRequestUrl = "";

        // Network Speed Monitor
        private DispatcherTimer _netTimer = null!;
        private long _lastBytesReceived = 0;
        private long _lastBytesSent = 0;

        // Auto Quick Paste Temporary Pause State
        private static bool _isAutoQuickPastePaused = false;
        public static bool IsAutoQuickPastePaused
        {
            get => _isAutoQuickPastePaused;
            set
            {
                if (_isAutoQuickPastePaused != value)
                {
                    _isAutoQuickPastePaused = value;
                    AutoQuickPastePausedChanged?.Invoke(_isAutoQuickPastePaused);
                }
            }
        }
        public static event Action<bool>? AutoQuickPastePausedChanged;

        // Environment for this profile window
        private CoreWebView2Environment? _environment;
        private readonly SemaphoreSlim _envLock = new SemaphoreSlim(1, 1);

        // Track previous proxy settings to detect changes
        private string _previousProxyAddress = "";
        private string _previousProxyPort = "";
        private string _previousProxyMode = "system";
        private string _previousProxyType = "http";

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        public static LocalProxyBridge ProxyBridge { get; } = new LocalProxyBridge();
        public BrowserSettings CurrentSettings => _currentSettings;

        public BrowserWindow(BrowserProfile? profile = null)
        {
            CurrentProfile = profile ?? ProfileManager.GetActiveProfile();

            ProfileManager.SetActiveProfile(CurrentProfile);
            _userDataFolder = ProfileManager.GetUserDataFolder(CurrentProfile);
            _permanentCacheFolder = ProfileManager.GetCacheFolder(CurrentProfile);

            ProxyBridge.Start();
            InitializeComponent();

            InitializeStatusTimer();
            StartNetMonitoring();
            RefreshSettings();
            SaveCurrentProxySettings(); // Initialize proxy tracking
            RefreshBookmarksUI();
            UpdateProfileUIBadge();
            FitWindowToWorkArea();
            PreviewKeyDown += BrowserWindow_QuickTabPreviewKeyDown;

            this.StateChanged += (s, e) =>
            {
                BrowserWindow_StateChanged(s, e);
                OnBrowserWindowStateChanged();
            };
            this.Activated += (s, e) =>
            {
                UpdateSplitViewPopupsVisibility(true);
                OnBrowserWindowVisibilityChanged(true);
            };
            this.Deactivated += (s, e) =>
            {
                UpdateSplitViewPopupsVisibility(false);
                OnBrowserWindowVisibilityChanged(false);
                if (PopShareQrCode != null) PopShareQrCode.IsOpen = false;
            };
            this.LocationChanged += (s, e) =>
            {
                RefreshSplitViewPopupsPosition();
                RepositionBaseCombinerPopup();
                if (PopShareQrCode != null && PopShareQrCode.IsOpen) PopShareQrCode.IsOpen = false;
            };
            this.SizeChanged += (s, e) =>
            {
                RefreshSplitViewPopupsPosition();
                RepositionBaseCombinerPopup();
                if (PopShareQrCode != null && PopShareQrCode.IsOpen) PopShareQrCode.IsOpen = false;
            };
            this.Closing += (s, e) =>
            {
                _netTimer?.Stop();
                if (PopInlineBaseCombiner != null) PopInlineBaseCombiner.IsOpen = false;
                if (PopShareQrCode != null) PopShareQrCode.IsOpen = false;
            };
            _browserInputRecorder.OnStopRequested += StopBrowserRecordingAndSave;

            InitializeTabs();
            this.PreviewKeyDown += BrowserWindow_PreviewKeyDown;
            this.Loaded += (s, e) =>
            {
                WindowResizingHelper.HookWindow(this);
                DwmHelper.UseImmersiveDarkMode(this);
                TryEnableRoundedWindowCorners(handle: new WindowInteropHelper(this).Handle);
                UpdateProfileUIBadge();
                InitializeCombiner();
                var handle = new WindowInteropHelper(this).Handle;
                var hwndSource = HwndSource.FromHwnd(handle);
                hwndSource?.AddHook(WndProc);
                UpdateDiagLogIndicator();
                InitializeSnowOverlay();
                ApplyBrowserTheme();
                SyncFloatingTabSwitcher();
            };

            BrowserDiagnosticLogger.StateChanged += _ => UpdateDiagLogIndicator();
        }

        private void BtnDiagLogIndicator_Click(object? sender, RoutedEventArgs e)
        {
            BrowserDiagnosticLogger.OpenLogFile();
        }

        public void UpdateDiagLogIndicator()
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (BtnDiagLogIndicator != null)
                {
                    BtnDiagLogIndicator.Visibility = BrowserDiagnosticLogger.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
                }
            });
        }

        private async void UpdateProfileUIBadge()
        {
            try
            {
                if (CurrentProfile != null && BtnAccountProfile != null)
                {
                    bool hasCustomImg = !string.IsNullOrWhiteSpace(CurrentProfile.CustomImagePath) && System.IO.File.Exists(CurrentProfile.CustomImagePath);
                    if (hasCustomImg && UserProfileAvatarImage != null)
                    {
                        try
                        {
                            string imgPath = CurrentProfile.CustomImagePath!;
                            var bi = await Task.Run(() =>
                            {
                                var img = new System.Windows.Media.Imaging.BitmapImage();
                                img.BeginInit();
                                img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                                img.UriSource = new Uri(imgPath);
                                img.EndInit();
                                img.Freeze();
                                return img;
                            });
                            UserProfileAvatarImage.Source = bi;
                            UserProfileAvatarImage.Visibility = Visibility.Visible;
                            if (UserProfileAvatarPath != null) UserProfileAvatarPath.Visibility = Visibility.Collapsed;
                        }
                        catch
                        {
                            hasCustomImg = false;
                        }
                    }

                    if (!hasCustomImg)
                    {
                        if (UserProfileAvatarImage != null)
                        {
                            UserProfileAvatarImage.Source = null;
                            UserProfileAvatarImage.Visibility = Visibility.Collapsed;
                        }
                        if (UserProfileAvatarPath != null)
                        {
                            UserProfileAvatarPath.Visibility = Visibility.Visible;
                            UserProfileAvatarPath.Data = ProfileVectorHelper.GetGeometry(CurrentProfile.Icon);
                        }
                    }

                    if (TxtProfileName != null)
                    {
                        TxtProfileName.Text = string.IsNullOrWhiteSpace(CurrentProfile.Name) ? "Account" : CurrentProfile.Name;
                    }

                    if (UserProfileAvatarBorder != null && !string.IsNullOrEmpty(CurrentProfile.ColorHex))
                    {
                        try
                        {
                            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(CurrentProfile.ColorHex);
                            UserProfileAvatarBorder.Background = new System.Windows.Media.SolidColorBrush(color);
                        }
                        catch { }
                    }

                    BtnAccountProfile.ToolTip = $"Active Account Profile: {CurrentProfile.Name}\nClick to switch or launch another account profile.";
                }
            }
            catch { }
        }

        private void BtnAccountProfile_Click(object sender, RoutedEventArgs e)
        {
            var selector = new ProfileSelectionWindow();
            if (selector.ShowDialog() == true && selector.SelectedProfile != null)
            {
                if (selector.SelectedProfile.Id == CurrentProfile.Id)
                {
                    // Update in-place if the current profile was edited
                    CurrentProfile = selector.SelectedProfile;
                    UpdateProfileUIBadge();
                    return;
                }

                var newBrowser = new BrowserWindow(selector.SelectedProfile);
                newBrowser.Show();
            }
        }

        private void BrowserWindow_StateChanged(object? sender, EventArgs e)
        {
            if (this.WindowState == WindowState.Minimized)
            {
                UpdateSplitViewPopupsVisibility(false);
            }
            else
            {
                if (this.IsActive) UpdateSplitViewPopupsVisibility(true);
                RefreshSplitViewPopupsPosition();
            }

            if (this.WindowState == WindowState.Maximized) 
            {
                this.MaxHeight = double.PositiveInfinity;
                this.MaxWidth = double.PositiveInfinity;
                var resizeThickness = SystemParameters.WindowResizeBorderThickness;
                MainBorder.Margin = new Thickness(resizeThickness.Left, resizeThickness.Top, resizeThickness.Right, resizeThickness.Bottom);
                MainBorder.CornerRadius = new CornerRadius(0);
                MainBorder.BorderThickness = new Thickness(0);
                if (TitleBarBorder != null) TitleBarBorder.CornerRadius = new CornerRadius(0);
                if (MaximizeIconPath != null) MaximizeIconPath.Data = (Geometry)FindResource("IconRestore");
                if (BtnMaximize != null) BtnMaximize.ToolTip = "بازگردانی";
            }
            else 
            {
                this.MaxHeight = double.PositiveInfinity;
                this.MaxWidth = double.PositiveInfinity;
                MainBorder.Margin = new Thickness(0);
                MainBorder.CornerRadius = new CornerRadius(8);
                MainBorder.BorderThickness = new Thickness(1);
                if (TitleBarBorder != null) TitleBarBorder.CornerRadius = new CornerRadius(8, 8, 0, 0);
                if (MaximizeIconPath != null) MaximizeIconPath.Data = (Geometry)FindResource("IconMaximize");
                if (BtnMaximize != null) BtnMaximize.ToolTip = "بزرگ کردن";
            }
        }

        private void FitWindowToWorkArea()
        {
            var workArea = SystemParameters.WorkArea;
            if (workArea.Width <= 0 || workArea.Height <= 0) return;

            this.MinWidth = Math.Min(700, Math.Max(480, workArea.Width - 24));
            this.MinHeight = Math.Min(500, Math.Max(360, workArea.Height - 24));

            double maxFitW = Math.Max(this.MinWidth, workArea.Width - 16);
            double maxFitH = Math.Max(this.MinHeight, workArea.Height - 16);

            if (this.Width > maxFitW) this.Width = maxFitW;
            if (this.Height > maxFitH) this.Height = maxFitH;

            this.Left = Math.Max(workArea.Left, workArea.Left + (workArea.Width - this.Width) / 2);
            this.Top = Math.Max(workArea.Top, workArea.Top + (workArea.Height - this.Height) / 2);
        }

        private void InitializeStatusTimer()
        {
            _statusFadeTimer = new DispatcherTimer();
            _statusFadeTimer.Interval = TimeSpan.FromSeconds(2);
            _statusFadeTimer.Tick += (s, e) => HideStatus();
        }

        private void StartNetMonitoring()
        {
            _netTimer = new DispatcherTimer();
            _netTimer.Interval = TimeSpan.FromSeconds(2);
            _netTimer.Tick += NetTimer_Tick;

            var startupDelay = new DispatcherTimer();
            startupDelay.Interval = TimeSpan.FromSeconds(3);
            startupDelay.Tick += (s, e) =>
            {
                startupDelay.Stop();
                _netTimer.Start();
            };
            startupDelay.Start();
        }

        private string FormatSpeed(long bytes)
        {
            double kb = bytes / 1024.0;
            if (kb < 1024) return $"{kb:F1} KB";
            else return $"{(kb / 1024.0):F1} MB";
        }

        private void NetTimer_Tick(object? sender, EventArgs e)
        {
            Task.Run(() =>
            {
                try
                {
                    long currentReceived = 0;
                    long currentSent = 0;
                    var interfaces = NetworkInterface.GetAllNetworkInterfaces();
                    foreach (var ni in interfaces)
                    {
                        if (ni.OperationalStatus == OperationalStatus.Up &&
                            (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet || ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211))
                        {
                            var stats = ni.GetIPStatistics();
                            currentReceived += stats.BytesReceived;
                            currentSent += stats.BytesSent;
                        }
                    }

                    if (_lastBytesReceived > 0)
                    {
                        long diffReceived = currentReceived - _lastBytesReceived;
                        long diffSent = currentSent - _lastBytesSent;

                        Dispatcher.InvokeAsync(() =>
                        {
                            if (TxtDownloadSpeed != null) TxtDownloadSpeed.Text = FormatSpeed(diffReceived);
                            if (TxtUploadSpeed != null) TxtUploadSpeed.Text = FormatSpeed(diffSent);
                        });
                    }

                    _lastBytesReceived = currentReceived;
                    _lastBytesSent = currentSent;
                }
                catch { }
            });
        }

        public void RefreshSettings()
        {
            _currentSettings = BrowserSettings.Load(CurrentProfile);
            SyncDownloadProxySettings();
            ApplyBrowserTheme();
            if (CombinerBar != null)
            {
                bool showCombiner = _currentSettings.EnableCombinerBar;
                CombinerBar.Visibility = showCombiner ? Visibility.Visible : Visibility.Collapsed;
                if (showCombiner)
                {
                    InitializeCombiner();
                }
            }
            if (_currentSettings.AutoHideStatus)
            {
                StatusOverlay.Visibility = Visibility.Collapsed;
                StatusOverlay.Opacity = 0;
                _statusFadeTimer?.Stop();
            }
            else
            {
                StatusOverlay.Visibility = Visibility.Visible;
                StatusOverlay.Opacity = 1;
                _statusFadeTimer?.Stop();
            }

            UpdateAutoQuickPasteToggleUI();
            SyncFloatingTabSwitcher();
            BrowserDiagnosticLogger.SetLogging(_currentSettings.RecordDiagnosticLog, this);
            UpdateDiagLogIndicator();

            // Re-apply settings and reinject helper scripts to all active webviews
            try
            {
                if (BrowserTabs != null)
                {
                    foreach (TabItem tab in BrowserTabs.Items)
                    {
                        if (TryGetTabState(tab, out var state) && state.PrimaryWebView != null)
                        {
                            ApplyBrowserSettingsTo(state.PrimaryWebView);
                        }
                    }
                }
            }
            catch { }
        }

        private void UpdateAutoQuickPasteToggleUI()
        {
            if (BtnToggleAutoQuickPaste == null) return;

            bool isEnabledInSettings = _currentSettings?.EnableAutoQuickPaste == true;
            BtnToggleAutoQuickPaste.Visibility = isEnabledInSettings ? Visibility.Visible : Visibility.Collapsed;

            if (isEnabledInSettings)
            {
                if (IsAutoQuickPastePaused)
                {
                    if (IconAutoQuickPasteActive != null) IconAutoQuickPasteActive.Visibility = Visibility.Collapsed;
                    if (IconAutoQuickPastePaused != null) IconAutoQuickPastePaused.Visibility = Visibility.Visible;
                    BtnToggleAutoQuickPaste.ToolTip = "پیست و کلیک خودکار: موقتاً متوقف شد (برای ادامه کلیک کنید)";
                }
                else
                {
                    if (IconAutoQuickPasteActive != null) IconAutoQuickPasteActive.Visibility = Visibility.Visible;
                    if (IconAutoQuickPastePaused != null) IconAutoQuickPastePaused.Visibility = Visibility.Collapsed;
                    BtnToggleAutoQuickPaste.ToolTip = "پیست و کلیک خودکار: فعال (برای توقف موقت کلیک کنید)";
                }
            }
        }

        public void ReapplySettingsToAllWebViews()
        {
            try
            {
                if (BrowserTabs != null)
                {
                    foreach (TabItem tab in BrowserTabs.Items)
                    {
                        if (TryGetTabState(tab, out var state))
                        {
                            if (state.PrimaryWebView != null) ApplyBrowserSettingsTo(state.PrimaryWebView);
                            if (state.SecondaryWebView != null) ApplyBrowserSettingsTo(state.SecondaryWebView);
                        }
                    }
                }
            }
            catch { }
        }

        public static void ToggleAutoQuickPasteGlobally()
        {
            var settings = BrowserSettings.Load();
            if (!settings.EnableAutoQuickPaste)
            {
                settings.EnableAutoQuickPaste = true;
                settings.Save();
                IsAutoQuickPastePaused = false;
            }
            else
            {
                IsAutoQuickPastePaused = !IsAutoQuickPastePaused;
            }

            foreach (System.Windows.Window win in System.Windows.Application.Current.Windows)
            {
                if (win is BrowserWindow bw && bw.IsLoaded)
                {
                    if (bw._currentSettings != null) bw._currentSettings.EnableAutoQuickPaste = true;
                    bw.UpdateAutoQuickPasteToggleUI();
                    bw.ReapplySettingsToAllWebViews();
                }
            }

            AppLogManager.Log("Browser", 
                IsAutoQuickPastePaused ? "توقف موقت پیست و کلیک خودکار" : "فعال‌سازی پیست و کلیک خودکار",
                IsAutoQuickPastePaused ? "قابلیت AutoQuickPaste موقتاً متوقف شد." : "قابلیت AutoQuickPaste مجدداً فعال شد.",
                IsAutoQuickPastePaused ? "WARN" : "SUCCESS");
        }

        private void BtnToggleAutoQuickPaste_Click(object sender, RoutedEventArgs e)
        {
            ToggleAutoQuickPasteGlobally();
        }

        private void BtnLockAutoPinTab_Click(object sender, RoutedEventArgs e)
        {
            if (BrowserTabs.SelectedItem is not TabItem current) return;

            if (_autoPinTargetTab == current)
            {
                _autoPinTargetTab = null;
                if (TxtLockAutoPinTabIcon != null) TxtLockAutoPinTabIcon.Opacity = 0.45;
                if (BtnLockAutoPinTab != null) BtnLockAutoPinTab.ToolTip = "قفل پین ۱ و ۲ روی این تب (غیرفعال)";
            }
            else
            {
                _autoPinTargetTab = current;
                if (TxtLockAutoPinTabIcon != null) TxtLockAutoPinTabIcon.Opacity = 1.0;
                if (BtnLockAutoPinTab != null) BtnLockAutoPinTab.ToolTip = $"پین ۱ و ۲ قفل شد روی تب: {current.Header}";
            }
        }

        public WebView2? GetAutoPinTargetBrowser()
        {
            if (_autoPinTargetTab != null && BrowserTabs.Items.Contains(_autoPinTargetTab) && TryGetTabState(_autoPinTargetTab, out var state))
            {
                return state.ActiveWebView ?? state.PrimaryWebView;
            }
            _autoPinTargetTab = null;
            if (TxtLockAutoPinTabIcon != null) TxtLockAutoPinTabIcon.Opacity = 0.45;

            int targetTabNum = _currentSettings?.AutoPinTargetTabNumber ?? 0;
            if (targetTabNum > 0 && targetTabNum <= BrowserTabs.Items.Count)
            {
                if (BrowserTabs.Items[targetTabNum - 1] is TabItem numTab && TryGetTabState(numTab, out var numState))
                    return numState.ActiveWebView ?? numState.PrimaryWebView;
            }

            return GetCurrentBrowser();
        }

        public void SyncFloatingTabSwitcher()
        {
            if (_currentSettings == null || !_currentSettings.ShowFloatingTabSwitcher || !IsLoaded || !IsVisible)
            {
                if (_floatingTabSwitcher != null)
                {
                    _floatingTabSwitcher.Close();
                    _floatingTabSwitcher = null;
                }
                return;
            }

            if (_floatingTabSwitcher == null || !_floatingTabSwitcher.IsLoaded)
            {
                _floatingTabSwitcher = new FloatingTabSwitcherWindow(this);
                _floatingTabSwitcher.Closed += (_, _) => _floatingTabSwitcher = null;
                _floatingTabSwitcher.Show();
            }

            _floatingTabSwitcher.ApplyVisualSettings(
                _currentSettings.FloatingTabSwitcherScale,
                _currentSettings.QuickSwitchTabA,
                _currentSettings.QuickSwitchTabB,
                BrowserTabs.SelectedIndex + 1,
                _currentSettings.FloatingTabSwitcherOffsetX,
                _currentSettings.FloatingTabSwitcherOffsetY);
        }

        public void RepositionFloatingTabSwitcher()
        {
            if (_floatingTabSwitcher == null || _currentSettings == null) return;
            _floatingTabSwitcher.SyncPosition(_currentSettings.FloatingTabSwitcherOffsetX, _currentSettings.FloatingTabSwitcherOffsetY);
        }

        public void SaveFloatingTabSwitcherPosition(double offsetX, double offsetY)
        {
            if (_currentSettings == null) return;
            _currentSettings.FloatingTabSwitcherOffsetX = Math.Max(8, offsetX);
            _currentSettings.FloatingTabSwitcherOffsetY = Math.Max(40, offsetY);
            _currentSettings.Save(CurrentProfile);
        }

        public void TriggerQuickTabSwitch(int direction)
        {
            int count = BrowserTabs.Items.Count;
            if (count <= 1) return;

            int tabA = _currentSettings?.QuickSwitchTabA ?? 1;
            int tabB = _currentSettings?.QuickSwitchTabB ?? 2;
            int currentOneBased = BrowserTabs.SelectedIndex + 1;

            if (tabA >= 1 && tabA <= count && tabB >= 1 && tabB <= count && tabA != tabB)
            {
                int targetOneBased = (currentOneBased == tabA) ? tabB : tabA;
                BrowserTabs.SelectedIndex = targetOneBased - 1;
                _floatingTabSwitcher?.AnimateSwitchArrow(targetOneBased == tabA);
            }
            else
            {
                int next = (BrowserTabs.SelectedIndex + direction + count) % count;
                BrowserTabs.SelectedIndex = next;
                _floatingTabSwitcher?.AnimateSwitchArrow(direction < 0);
            }

            if (_currentSettings != null && _floatingTabSwitcher != null)
            {
                _floatingTabSwitcher.ApplyVisualSettings(
                    _currentSettings.FloatingTabSwitcherScale,
                    tabA, tabB,
                    BrowserTabs.SelectedIndex + 1,
                    _currentSettings.FloatingTabSwitcherOffsetX,
                    _currentSettings.FloatingTabSwitcherOffsetY);
            }
        }

        private void BrowserWindow_QuickTabPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (e.Key == Key.Right)
                {
                    TriggerQuickTabSwitch(1);
                    e.Handled = true;
                }
                else if (e.Key == Key.Left)
                {
                    TriggerQuickTabSwitch(-1);
                    e.Handled = true;
                }
            }
        }

        private bool ProxySettingsChanged()
        {
            return (_currentSettings.ProxyMode ?? "system") != _previousProxyMode ||
                   _currentSettings.ProxyAddress != _previousProxyAddress ||
                   _currentSettings.ProxyPort != _previousProxyPort ||
                   _currentSettings.ProxyType != _previousProxyType;
        }

        private void SaveCurrentProxySettings()
        {
            _previousProxyMode = _currentSettings.ProxyMode ?? "system";
            _previousProxyAddress = _currentSettings.ProxyAddress;
            _previousProxyPort = _currentSettings.ProxyPort;
            _previousProxyType = _currentSettings.ProxyType ?? "http";
        }

        private void TitleBar_MouseLeftButtonDown(object? sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) BtnMaximize_Click(sender, e);
            else if (e.LeftButton == MouseButtonState.Pressed) this.DragMove();
        }

        private void BtnOpenMainMiniClip_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                MiniClipboardWindow? miniClip = null;
                foreach (Window w in System.Windows.Application.Current.Windows)
                {
                    if (w is MiniClipboardWindow mc && mc.IsLoaded)
                    {
                        miniClip = mc;
                        break;
                    }
                }

                if (miniClip == null)
                {
                    miniClip = new MiniClipboardWindow();
                    miniClip.Show();
                }
                else
                {
                    if (miniClip.WindowState == WindowState.Minimized)
                    {
                        miniClip.WindowState = WindowState.Normal;
                    }
                    miniClip.Show();
                    miniClip.Activate();
                }
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show("Error opening Mini Clip: " + ex.Message, "Error");
            }
        }

        private void BtnClose_Click(object? sender, RoutedEventArgs e) => this.Close();
        protected override void OnClosed(EventArgs e)
        {
            _browserInputRecorder.OnStopRequested -= StopBrowserRecordingAndSave;
            _browserInputRecorder.Dispose();
            _browserRecordingPlayer.Stop();
            if (_driftOverlayWindow != null)
            {
                _driftOverlayWindow.Close();
                _driftOverlayWindow = null;
            }
            if (_floatingTabSwitcher != null)
            {
                _floatingTabSwitcher.Close();
                _floatingTabSwitcher = null;
            }
            if (_snowOverlayWindow != null)
            {
                _snowOverlayWindow.Close();
                _snowOverlayWindow = null;
            }
            base.OnClosed(e);
        }

        private void BtnMinimize_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void BtnMaximize_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void BtnSplitView_Click(object? sender, RoutedEventArgs e)
        {
            ToggleSplitView();
        }

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private static void TryEnableRoundedWindowCorners(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;
            try
            {
                const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
                int preference = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
            }
            catch { }
        }

        private void ApplyBrowserTheme()
        {
            bool isFrost = (_currentSettings?.BrowserTheme ?? "winter_frost") != "default";

            if (FrostTitleOverlay != null)
                FrostTitleOverlay.Visibility = isFrost ? Visibility.Visible : Visibility.Collapsed;

            if (isFrost)
            {
                InitializeSnowOverlay();
                if (TxtSnowToggleIcon != null)
                {
                    TxtSnowToggleIcon.Visibility = Visibility.Visible;
                    TxtSnowToggleIcon.Opacity = _snowOverlayWindow?.IsSnowEnabled == false ? 0.35 : 1.0;
                }
            }
            else
            {
                if (_snowOverlayWindow != null)
                {
                    _snowOverlayWindow.Close();
                    _snowOverlayWindow = null;
                }
                if (TxtSnowToggleIcon != null)
                    TxtSnowToggleIcon.Visibility = Visibility.Collapsed;
            }

            if (isFrost)
            {
                var frostOuterBorder = new LinearGradientBrush(
                    WpfColor.FromRgb(125, 211, 252),
                    WpfColor.FromRgb(56, 189, 248),
                    45);
                frostOuterBorder.Freeze();

                var frostTitleBg = new LinearGradientBrush(
                    WpfColor.FromRgb(11, 22, 38),
                    WpfColor.FromRgb(20, 42, 68),
                    0);
                frostTitleBg.Freeze();

                var frostNavBg = new LinearGradientBrush(
                    WpfColor.FromRgb(17, 34, 56),
                    WpfColor.FromRgb(22, 44, 70),
                    90);
                frostNavBg.Freeze();

                var frostBookmarksBg = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(15, 29, 47));
                frostBookmarksBg.Freeze();

                var frostHairline = new System.Windows.Media.SolidColorBrush(WpfColor.FromArgb(115, 125, 211, 252));
                frostHairline.Freeze();

                var frostOmniboxBg = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(11, 24, 41));
                frostOmniboxBg.Freeze();

                var frostOmniboxBorder = new System.Windows.Media.SolidColorBrush(WpfColor.FromArgb(135, 125, 211, 252));
                frostOmniboxBorder.Freeze();

                var frostStatusBg = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(12, 24, 38));
                frostStatusBg.Freeze();

                var frostTitleFg = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(224, 242, 254));
                frostTitleFg.Freeze();

                var frostAccentFg = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(125, 211, 252));
                frostAccentFg.Freeze();

                var frostCloseFg = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(254, 205, 211));
                frostCloseFg.Freeze();

                if (MainBorder != null)
                {
                    MainBorder.BorderBrush = frostOuterBorder;
                    MainBorder.BorderThickness = new Thickness(1.5);
                    MainBorder.CornerRadius = new CornerRadius(10);
                }
                if (TitleBarBorder != null)
                {
                    TitleBarBorder.Background = frostTitleBg;
                    TitleBarBorder.CornerRadius = new CornerRadius(10, 10, 0, 0);
                }
                if (TitleGlobeIcon != null) TitleGlobeIcon.Fill = frostAccentFg;
                if (TxtTitleHeader != null) TxtTitleHeader.Foreground = frostTitleFg;

                var frostCapStyle = TryFindResource("FrostCaptionBtnStyle") as Style;
                var frostCloseStyle = TryFindResource("FrostCaptionCloseBtnStyle") as Style;
                if (frostCapStyle != null)
                {
                    if (BtnAppLock != null) BtnAppLock.Style = frostCapStyle;
                    if (BtnMinimize != null) BtnMinimize.Style = frostCapStyle;
                    if (BtnMaximize != null) BtnMaximize.Style = frostCapStyle;
                }
                if (frostCloseStyle != null && BtnClose != null)
                    BtnClose.Style = frostCloseStyle;

                if (MinimizeIconPath != null) MinimizeIconPath.Fill = frostTitleFg;
                if (MaximizeIconPath != null) MaximizeIconPath.Fill = frostTitleFg;
                if (CloseIconPath != null) CloseIconPath.Fill = frostCloseFg;
                if (LockIconPath != null) LockIconPath.Fill = frostCloseFg;

                if (NavBarBorder != null)
                {
                    NavBarBorder.Background = frostNavBg;
                    NavBarBorder.BorderBrush = frostHairline;
                }
                if (OmniboxBorder != null)
                {
                    OmniboxBorder.Background = frostOmniboxBg;
                    OmniboxBorder.BorderBrush = frostOmniboxBorder;
                    OmniboxBorder.BorderThickness = new Thickness(1.2);
                }
                if (BookmarksBorder != null)
                {
                    BookmarksBorder.Background = frostBookmarksBg;
                    BookmarksBorder.BorderBrush = frostHairline;
                }
                if (StatusOverlay != null)
                {
                    StatusOverlay.Background = frostStatusBg;
                    StatusOverlay.BorderBrush = frostHairline;
                }
                if (CombinerBar != null)
                {
                    CombinerBar.Background = frostBookmarksBg;
                    CombinerBar.BorderBrush = frostHairline;
                }

                UpdateTabThemeResources(
                    stripBg: WpfColor.FromRgb(11, 21, 36),
                    hoverBg: WpfColor.FromRgb(24, 49, 79),
                    selectedBg: WpfColor.FromRgb(28, 58, 92),
                    selectedBorder: WpfColor.FromRgb(125, 211, 252),
                    fg: WpfColor.FromRgb(147, 197, 253),
                    selectedFg: WpfColor.FromRgb(240, 249, 255));
            }
            else
            {
                var defaultTitleBg = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(0x18, 0x19, 0x1C));
                defaultTitleBg.Freeze();
                var defaultNavBg = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(0x2B, 0x2D, 0x30));
                defaultNavBg.Freeze();
                var defaultHairline = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(0x36, 0x39, 0x3E));
                defaultHairline.Freeze();
                var defaultOmniboxBg = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(0x25, 0x27, 0x2B));
                defaultOmniboxBg.Freeze();
                var defaultStatusBg = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(0x13, 0x14, 0x17));
                defaultStatusBg.Freeze();
                var defaultMutedFg = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(0x94, 0x9B, 0xA4));
                defaultMutedFg.Freeze();
                var defaultLockFg = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(0xF8, 0x71, 0x71));
                defaultLockFg.Freeze();

                if (MainBorder != null)
                {
                    MainBorder.ClearValue(Border.BorderBrushProperty);
                    MainBorder.BorderThickness = new Thickness(1);
                    MainBorder.CornerRadius = new CornerRadius(8);
                }
                if (TitleBarBorder != null)
                {
                    TitleBarBorder.Background = defaultTitleBg;
                    TitleBarBorder.CornerRadius = new CornerRadius(8, 8, 0, 0);
                }
                if (TitleGlobeIcon != null) TitleGlobeIcon.Fill = defaultMutedFg;
                if (TxtTitleHeader != null) TxtTitleHeader.Foreground = defaultMutedFg;

                var defCapStyle = TryFindResource("CaptionBtnStyle") as Style;
                var defCloseStyle = TryFindResource("CaptionCloseBtnStyle") as Style;
                if (defCapStyle != null)
                {
                    if (BtnAppLock != null) BtnAppLock.Style = defCapStyle;
                    if (BtnMinimize != null) BtnMinimize.Style = defCapStyle;
                    if (BtnMaximize != null) BtnMaximize.Style = defCapStyle;
                }
                if (defCloseStyle != null && BtnClose != null)
                    BtnClose.Style = defCloseStyle;

                if (MinimizeIconPath != null) MinimizeIconPath.Fill = defaultMutedFg;
                if (MaximizeIconPath != null) MaximizeIconPath.Fill = defaultMutedFg;
                if (CloseIconPath != null) CloseIconPath.Fill = defaultMutedFg;
                if (LockIconPath != null) LockIconPath.Fill = defaultLockFg;

                if (NavBarBorder != null)
                {
                    NavBarBorder.Background = defaultNavBg;
                    NavBarBorder.BorderBrush = defaultHairline;
                }
                if (OmniboxBorder != null)
                {
                    OmniboxBorder.Background = defaultOmniboxBg;
                    OmniboxBorder.BorderBrush = defaultHairline;
                    OmniboxBorder.BorderThickness = new Thickness(1);
                }
                if (BookmarksBorder != null)
                {
                    BookmarksBorder.Background = defaultNavBg;
                    BookmarksBorder.BorderBrush = defaultHairline;
                }
                if (StatusOverlay != null)
                {
                    StatusOverlay.Background = defaultStatusBg;
                    StatusOverlay.BorderBrush = new System.Windows.Media.SolidColorBrush(WpfColor.FromRgb(0x22, 0x25, 0x2B));
                }
                if (CombinerBar != null)
                {
                    CombinerBar.Background = defaultNavBg;
                    CombinerBar.BorderBrush = defaultHairline;
                }

                UpdateTabThemeResources(
                    stripBg: WpfColor.FromRgb(0x12, 0x13, 0x16),
                    hoverBg: WpfColor.FromRgb(0x25, 0x27, 0x2B),
                    selectedBg: WpfColor.FromRgb(0x2B, 0x2D, 0x30),
                    selectedBorder: WpfColor.FromRgb(0x36, 0x39, 0x3E),
                    fg: WpfColor.FromRgb(0x94, 0x9B, 0xA4),
                    selectedFg: WpfColor.FromRgb(0xF2, 0xF3, 0xF5));
            }
        }

        private void UpdateTabThemeResources(
            WpfColor stripBg,
            WpfColor hoverBg,
            WpfColor selectedBg,
            WpfColor selectedBorder,
            WpfColor fg,
            WpfColor selectedFg)
        {
            SetFrozenBrushResource("TabStripBgBrush", stripBg);
            SetFrozenBrushResource("TabHoverBgBrush", hoverBg);
            SetFrozenBrushResource("TabSelectedBgBrush", selectedBg);
            SetFrozenBrushResource("TabSelectedBorderBrush", selectedBorder);
            SetFrozenBrushResource("TabFgBrush", fg);
            SetFrozenBrushResource("TabSelectedFgBrush", selectedFg);
        }

        private void SetFrozenBrushResource(string key, WpfColor color)
        {
            var brush = new System.Windows.Media.SolidColorBrush(color);
            brush.Freeze();
            Resources[key] = brush;
        }

        private void InitializeSnowOverlay()
        {
            bool isFrost = (_currentSettings?.BrowserTheme ?? "winter_frost") != "default";
            if (!isFrost || !this.IsLoaded || !this.IsVisible) return;
            if (_snowOverlayWindow != null) return;
            _snowOverlayWindow = new SnowOverlayWindow(this);
            _snowOverlayWindow.Show();
        }

        private void BtnSnowToggle_Click(object? sender, RoutedEventArgs e)
        {
            if (_snowOverlayWindow == null)
            {
                InitializeSnowOverlay();
                if (TxtSnowToggleIcon != null) TxtSnowToggleIcon.Opacity = 1.0;
                return;
            }

            bool nextState = !_snowOverlayWindow.IsSnowEnabled;
            _snowOverlayWindow.SetSnowEnabled(nextState);
            if (TxtSnowToggleIcon != null)
                TxtSnowToggleIcon.Opacity = nextState ? 1.0 : 0.35;
        }

        private void BtnDriftGame_Click(object? sender, RoutedEventArgs e)
        {
            if (_driftOverlayWindow == null || !_driftOverlayWindow.IsLoaded)
            {
                _driftOverlayWindow = new DriftOverlayWindow(this);
                _driftOverlayWindow.Closed += (_, _) => _driftOverlayWindow = null;
                _driftOverlayWindow.Show();
                _driftOverlayWindow.Focus();
                return;
            }

            if (_driftOverlayWindow.IsVisible)
            {
                _driftOverlayWindow.Close();
                _driftOverlayWindow = null;
            }
            else
            {
                _driftOverlayWindow.Show();
                _driftOverlayWindow.Focus();
            }
        }

        private async void BrowserWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            // Ctrl+L for Quick App Security Lock
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && e.Key == Key.L)
            {
                if (SecurityManager.IsPasswordConfigured())
                {
                    e.Handled = true;
                    AppLockManager.LockApp();
                    return;
                }
            }

            // Ctrl+F5, Shift+F5, Ctrl+Shift+R or Ctrl+R for Hard Reload (Force Refresh & Clear Storage Cache)
            if ((e.Key == Key.F5 && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) ||
                (e.Key == Key.R && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift)) ||
                (e.Key == Key.R && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && (Keyboard.Modifiers & ModifierKeys.Alt) != 0))
            {
                e.Handled = true;
                HardReloadCurrentTab();
            }
            else if (e.Key == Key.F5)
            {
                e.Handled = true;
                GetCurrentBrowser()?.Reload();
            }
            else if (e.Key == System.Windows.Input.Key.S && 
                (System.Windows.Input.Keyboard.Modifiers & (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift)) == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift))
            {
                e.Handled = true;
                ToggleSplitView();
            }
            else if (e.Key == System.Windows.Input.Key.D && 
                (System.Windows.Input.Keyboard.Modifiers & (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt)) == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt))
            {
                e.Handled = true;
                await DumpCurrentPageSourceAsync();
            }
        }

        private async Task DumpCurrentPageSourceAsync()
        {
            try
            {
                var browser = GetCurrentBrowser();
                if (browser == null || browser.CoreWebView2 == null) return;

                string url = browser.Source?.ToString() ?? "unknown";
                string html = await browser.CoreWebView2.ExecuteScriptAsync("document.documentElement.outerHTML");

                try
                {
                    html = Newtonsoft.Json.JsonConvert.DeserializeObject<string>(html) ?? html;
                }
                catch { }

                var uriObj = new Uri(url);

                // 1) Download and inline Stylesheets and Scripts
                using (var client = new System.Net.Http.HttpClient())
                {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
                    
                    var cssMatches = Regex.Matches(html, @"<link[^>]+href=[""']([^""']+)[""']", RegexOptions.IgnoreCase);
                    foreach (Match m in cssMatches)
                    {
                        string href = m.Groups[1].Value;
                        if (href.Contains(".css") || m.Value.Contains("stylesheet"))
                        {
                            string absUrl = href.StartsWith("http") ? href : new Uri(uriObj, href).AbsoluteUri;
                            try
                            {
                                string cssContent = await client.GetStringAsync(absUrl);
                                string styleTag = $"<style id=\"inlined_{Guid.NewGuid().ToString("N")}\">/* Inlined from {absUrl} */\n{cssContent}\n</style>";
                                html = html.Replace(m.Value, styleTag);
                            }
                            catch { }
                        }
                    }

                    // 2) Download and inline Scripts
                    var jsMatches = Regex.Matches(html, @"<script[^>]+src=[""']([^""']+)[""']", RegexOptions.IgnoreCase);
                    foreach (Match m in jsMatches)
                    {
                        string src = m.Groups[1].Value;
                        string absUrl = src.StartsWith("http") ? src : new Uri(uriObj, src).AbsoluteUri;
                        try
                        {
                            string jsContent = await client.GetStringAsync(absUrl);
                            if (jsContent.Length < 10 * 1024 * 1024)
                            {
                                string scriptTag = $"<script id=\"inlined_{Guid.NewGuid().ToString("N")}\">/* Inlined from {absUrl} */\n{jsContent}\n</script>";
                                html = html.Replace(m.Value, scriptTag);
                            }
                        }
                        catch { }
                    }
                }

                string dataDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "dom_dumps");
                Directory.CreateDirectory(dataDir);

                string host = uriObj.Host;
                string filename = $"{host}_FULL_{DateTime.Now:yyyyMMdd_HHmmss}.html";
                string filepath = Path.Combine(dataDir, filename);

                File.WriteAllText(filepath, html, Encoding.UTF8);

                UpdateStatus($"Full page code dumped to: {filename}", "Success");
                System.Windows.MessageBox.Show($"Current page DOM and all linked JS/CSS scripts have been fully inlined and saved successfully to:\n\n{filepath}", "Full DOM Dump Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                UpdateStatus($"Full dump failed: {ex.Message}", "Error");
                System.Windows.MessageBox.Show($"Failed to dump full page DOM: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private const int WM_GETMINMAXINFO = 0x0024;
        private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr handle, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public int dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_GETMINMAXINFO)
            {
                WmGetMinMaxInfo(hwnd, lParam);
                handled = true;
            }
            return IntPtr.Zero;
        }

        private static void WmGetMinMaxInfo(IntPtr hwnd, IntPtr lParam)
        {
            try
            {
                MINMAXINFO mmi = (MINMAXINFO)Marshal.PtrToStructure(lParam, typeof(MINMAXINFO))!;
                IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor != IntPtr.Zero)
                {
                    MONITORINFO monitorInfo = new MONITORINFO();
                    monitorInfo.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                    if (GetMonitorInfo(monitor, ref monitorInfo))
                    {
                        RECT rcWorkArea = monitorInfo.rcWork;
                        RECT rcMonitorArea = monitorInfo.rcMonitor;
                        mmi.ptMaxPosition.x = Math.Abs(rcWorkArea.left - rcMonitorArea.left);
                        mmi.ptMaxPosition.y = Math.Abs(rcWorkArea.top - rcMonitorArea.top);
                        mmi.ptMaxSize.x = Math.Abs(rcWorkArea.right - rcWorkArea.left);
                        mmi.ptMaxSize.y = Math.Abs(rcWorkArea.bottom - rcWorkArea.top);
                    }
                }
                Marshal.StructureToPtr(mmi, lParam, true);
            }
            catch { }
        }

        private void BtnAppLock_Click(object sender, RoutedEventArgs e)
        {
            if (SecurityManager.IsPasswordConfigured())
            {
                AppLockManager.LockApp();
            }
            else
            {
                CustomMessageBox.Show("رمز عبور اصلی هنوز تعریف نشده است. لطفاً از بخش تنظیمات برنامه ابتدا رمز عبور تعیین کنید.", "امنیت برنامه", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
    }
}
