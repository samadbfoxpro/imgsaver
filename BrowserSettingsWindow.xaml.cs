using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace imgsaver
{
    public class CachedSiteItem
    {
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public long SizeBytes { get; set; }
        public int FileCount { get; set; }
        public string SizeText => BrowserSettingsWindow.FormatBytes(SizeBytes);
        public string Info => $"{SizeText} - {FileCount} files";
    }

    public partial class BrowserSettingsWindow : Window
    {
        public bool RequestClearData { get; private set; }
        public bool RequestDeleteLoginData => ChkDeleteLoginData.IsChecked == true && RequestClearData;

        private readonly BrowserProfile _currentProfile;
        private readonly string _permanentCacheFolder = ProfileManager.SharedCacheFolder;
        private readonly List<CachedSiteItem> _cachedSites = new();
        private FrameworkElement? _activePanel;
        private System.Windows.Controls.Button? _activeNavButton;
        private bool _isPersianLanguage = false;

        public BrowserSettingsWindow(BrowserProfile? profile = null)
        {
            _currentProfile = profile ?? ProfileManager.GetActiveProfile();
            InitializeComponent();
            LoadCurrentSettings();
            LoadCachedSites();
            CmbCacheSort.SelectedIndex = 0;
            ShowPanel(GeneralPanel, BtnNavGeneral, false);
            ApplyLanguage();
        }

        private void BtnLangEN_Click(object sender, RoutedEventArgs e)
        {
            _isPersianLanguage = false;
            ApplyLanguage();
        }

        private void BtnLangFA_Click(object sender, RoutedEventArgs e)
        {
            _isPersianLanguage = true;
            ApplyLanguage();
        }

        private void ApplyLanguage()
        {
            var activeBrush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#0E639C"));
            var activeForeground = System.Windows.Media.Brushes.White;
            var inactiveBrush = System.Windows.Media.Brushes.Transparent;
            var inactiveForeground = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#AAAAAA"));

            if (_isPersianLanguage)
            {
                BtnLangFA.Background = activeBrush;
                BtnLangFA.Foreground = activeForeground;
                BtnLangEN.Background = inactiveBrush;
                BtnLangEN.Foreground = inactiveForeground;

                TxtTitleBarHeader.Text = "تنظیمات مرورگر";
                TxtSidebarHeader.Text = "تنظیمات";
                TxtSidebarSubHeader.Text = "پیکربندی مرورگر و مدیریت حافظه";

                TxtNavGeneral.Text = "عمومی";
                TxtNavProxy.Text = "پراکسی";
                TxtNavSiteRules.Text = "قوانین سایت‌ها";
                TxtNavCache.Text = "مدیریت حافظه کش";

                TxtSectionGeneralTitle.Text = "عمومی";
                TxtSectionGeneralDesc.Text = "بارگیری محتوا و رفتار مرورگر.";

                ChkLoadImages.Content = "بارگیری تصاویر";
                ChkLoadMedia.Content = "بارگیری ویدیو و صوت";
                ChkEnableJS.Content = "فعال‌سازی جاوا اسکریپت";
                ChkMuteAudio.Content = "بی‌صدا کردن صدای مرورگر";
                ChkDisableCache.Content = "غیرفعال‌سازی کش مرورگر (بارگیری مجدد همه فایل‌ها)";
                ChkCacheMediaOnly.Content = "کش فقط برای رسانه و فونت‌ها (لود اسکریپت‌ها از سرور)";
                ChkCacheComfyUiSharedPath.Content = "کش مشترک ComfyUI برای کولب و تانل (بارگذاری سریع‌تر و مصرف کمتر)";
                ChkBlockComfyUiTemplates.Content = "مسدودسازی پیش‌نمایش تمپلیت‌های ComfyUI (عکس و ویدیو)";
                ChkRestoreSessionOnStartup.Content = "بازیابی تب‌ها و آخرین آدرس در شروع مرورگر";
                ChkAutoImportImagesToMiniClip.Content = "ایمپورت خودکار تصاویر مرورگر به مینی کلیپ";
                ChkShowMiniClipImageImportButtons.Content = "نمایش دکمه ایمپورت مینی کلیپ روی تصاویر بزرگ";
                ChkReplaceMiniClipImageOnImport.Content = "جایگزینی تصویر فعلی مینی کلیپ هنگام ایمپورت از مرورگر";
                ChkShowFloatingRecordPlayer.Content = "نمایش پلیر شناور ضبط ویدیو مرورگر";
                ChkShowQuickPasteButton.Content = "نمایش دکمه پیست BR روی کادرهای ورودی";
                ChkEnableAutoQuickPaste.Content = "فعال‌سازی پیست و لمس خودکار از کلیپ‌بورد (Auto Quick Paste)";
                ChkShowAutoPastePins.Content = "نمایش پین‌های شناور تنظیم موقعیت (فیلد ۱ و اقدام ۲)";
                TxtPinsOpacityLabel.Text = "میزان شفافیت پین‌ها:";
                ChkEnableCombinerBar.Content = "فعال‌سازی نوار ترکیب هوشمند پرامپت (Combiner) در پایین مرورگر";
                ChkAutoFocusMiniClip.Content = "فوکوس اتوماتیک به پنجره اصلی مینی کلیپ هنگام دریافت داده‌ها";
                ChkAutoHideStatus.Content = "مخفی کردن نوار وضعیت پایین مرورگر";

                TxtNavDiagnostic.Text = "عیب‌یابی و لاگ";
                TxtSectionDiagTitle.Text = "عیب‌یابی و لاگ عمیق";
                TxtSectionDiagDesc.Text = "ثبت اطلاعات عیب‌یابی ناوبری، فریم‌ها، خطاهای شبکه و کنسول DevTools در فایل متنی.";
                ChkRecordDiagnosticLog.Content = "شروع / توقف ضبط لاگ (Record Diagnostic Log)";
                BtnOpenLogFile.Content = "باز کردن فایل لاگ";
                BtnClearLogFile.Content = "پاک کردن لاگ";
            }
            else
            {
                BtnLangEN.Background = activeBrush;
                BtnLangEN.Foreground = activeForeground;
                BtnLangFA.Background = inactiveBrush;
                BtnLangFA.Foreground = inactiveForeground;

                TxtTitleBarHeader.Text = "Browser Settings";
                TxtSidebarHeader.Text = "Settings";
                TxtSidebarSubHeader.Text = "Browser configuration and storage controls";

                TxtNavGeneral.Text = "General";
                TxtNavProxy.Text = "Proxy";
                TxtNavSiteRules.Text = "Site Rules";
                TxtNavCache.Text = "Cache Management";
                TxtNavDiagnostic.Text = "Diagnostic Logging";

                TxtSectionGeneralTitle.Text = "General";
                TxtSectionGeneralDesc.Text = "Content loading and browser behavior.";

                ChkLoadImages.Content = "Load Images";
                ChkLoadMedia.Content = "Load Video and Audio Media";
                ChkEnableJS.Content = "Enable JavaScript";
                ChkMuteAudio.Content = "Mute Browser Audio";
                ChkDisableCache.Content = "Disable Browser Cache (Always load from network)";
                ChkCacheMediaOnly.Content = "Cache Media & Fonts Only (Scripts/Buttons load from server)";
                ChkCacheComfyUiSharedPath.Content = "Shared ComfyUI Cache for Colab/Tunnel (faster reload, less data)";
                ChkBlockComfyUiTemplates.Content = "Block ComfyUI Template Previews (images/videos)";
                ChkRestoreSessionOnStartup.Content = "Restore previous tabs and URL on startup";
                ChkAutoImportImagesToMiniClip.Content = "Automatically import browser images to Mini Clip";
                ChkShowMiniClipImageImportButtons.Content = "Show Mini Clip import button on large images";
                ChkReplaceMiniClipImageOnImport.Content = "Replace current Mini Clip image when importing from browser";
                ChkShowFloatingRecordPlayer.Content = "Show floating browser recording player";
                ChkShowQuickPasteButton.Content = "Show BR Paste button on input fields";
                ChkEnableAutoQuickPaste.Content = "Enable Auto Quick Paste & Action from Clipboard";
                ChkShowAutoPastePins.Content = "Show floating location pins (Input 1 & Action 2)";
                TxtPinsOpacityLabel.Text = "Pins Opacity:";
                ChkEnableCombinerBar.Content = "Enable Smart Prompt Combiner toolbar at bottom of browser";
                ChkAutoFocusMiniClip.Content = "Automatically focus main Mini Clip window when capturing data";
                ChkAutoHideStatus.Content = "Hide Status Bar";

                TxtSectionDiagTitle.Text = "Diagnostic Logging";
                TxtSectionDiagDesc.Text = "Record deep diagnostic trace of navigation, frames, network errors, CORS/CSP, and DevTools console to a log file.";
                ChkRecordDiagnosticLog.Content = "Record Diagnostic Log (On-Demand)";
                BtnOpenLogFile.Content = "Open Log File";
                BtnClearLogFile.Content = "Clear Log";
            }
        }

        private void LoadCurrentSettings()
        {
            var settings = BrowserSettings.Load(_currentProfile);
            ChkLoadImages.IsChecked = settings.LoadImages;
            ChkLoadMedia.IsChecked = settings.LoadMedia;
            ChkEnableJS.IsChecked = settings.EnableJavaScript;
            ChkMuteAudio.IsChecked = settings.MuteAudio;
            ChkDisableCache.IsChecked = settings.DisableBrowserCache;
            ChkCacheMediaOnly.IsChecked = settings.CacheMediaOnly;
            ChkCacheComfyUiSharedPath.IsChecked = settings.CacheComfyUiSharedPath;
            ChkBlockComfyUiTemplates.IsChecked = settings.BlockComfyUiTemplates;
            ChkRestoreSessionOnStartup.IsChecked = settings.RestoreSessionOnStartup;
            ChkAutoImportImagesToMiniClip.IsChecked = settings.AutoImportImagesToMiniClip;
            ChkShowMiniClipImageImportButtons.IsChecked = settings.ShowMiniClipImageImportButtons;
            ChkReplaceMiniClipImageOnImport.IsChecked = settings.ReplaceMiniClipImageOnImport;
            ChkShowFloatingRecordPlayer.IsChecked = settings.ShowFloatingRecordPlayer;
            ChkShowQuickPasteButton.IsChecked = settings.ShowQuickPasteButton;
            ChkEnableAutoQuickPaste.IsChecked = settings.EnableAutoQuickPaste;
            ChkShowAutoPastePins.IsChecked = settings.ShowAutoPastePins;
            SldPinsOpacity.Value = Math.Max(0, Math.Min(100, settings.AutoPastePinsOpacity));
            TxtPinsOpacityValue.Text = $"{(int)SldPinsOpacity.Value}%";
            ChkEnableCombinerBar.IsChecked = settings.EnableCombinerBar;
            ChkAutoFocusMiniClip.IsChecked = settings.AutoFocusMiniClip;
            ChkAutoHideStatus.IsChecked = settings.AutoHideStatus;
            ChkRecordDiagnosticLog.IsChecked = settings.RecordDiagnosticLog;
            UpdateDiagStatusUI(settings.RecordDiagnosticLog);

            TxtProxyAddress.Text = settings.ProxyAddress;
            TxtProxyPort.Text = settings.ProxyPort;

            string mode = settings.ProxyMode ?? "system";
            int selectedIndex = 0;
            if (mode == "custom") selectedIndex = 1;
            else if (mode == "off") selectedIndex = 2;
            CmbProxyMode.SelectedIndex = selectedIndex;

            CmbProxyType.SelectedIndex = settings.ProxyType == "socks5" ? 1 : 0;
            LstNoCacheSites.ItemsSource = new List<string>(settings.NoCacheHosts ?? new List<string>());
            UpdateProxyFieldsState();
        }

        private void LoadCachedSites()
        {
            _cachedSites.Clear();

            try
            {
                if (Directory.Exists(_permanentCacheFolder))
                {
                    foreach (string dir in Directory.GetDirectories(_permanentCacheFolder))
                    {
                        var dirInfo = new DirectoryInfo(dir);
                        if (dirInfo.Name.Equals("chromium_internal", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var files = dirInfo.GetFiles("*", SearchOption.AllDirectories);
                        _cachedSites.Add(new CachedSiteItem
                        {
                            Name = dirInfo.Name,
                            Path = dir,
                            FileCount = files.Length,
                            SizeBytes = files.Sum(file => SafeFileLength(file))
                        });
                    }
                }
            }
            catch { }

            ApplyCacheSort();
            UpdateCacheSummary();
        }

        private void ApplyCacheSort()
        {
            string sort = (CmbCacheSort.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "name";
            var ordered = sort == "size"
                ? _cachedSites.OrderByDescending(site => site.SizeBytes).ThenBy(site => site.Name).ToList()
                : _cachedSites.OrderBy(site => site.Name).ToList();

            LstCachedSites.ItemsSource = ordered;
        }

        private void UpdateCacheSummary()
        {
            TxtTotalCacheSize.Text = FormatBytes(_cachedSites.Sum(site => site.SizeBytes));
            TxtCachedSiteCount.Text = _cachedSites.Count.ToString();
            TxtCachedFileCount.Text = _cachedSites.Sum(site => site.FileCount).ToString();
            BtnClearSelectedSite.IsEnabled = _cachedSites.Count > 0;
            BtnClearData.IsEnabled = _cachedSites.Count > 0 || ChkDeleteLoginData.IsChecked == true;
        }

        private static long SafeFileLength(FileInfo file)
        {
            try { return file.Length; }
            catch { return 0; }
        }

        public static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unitIndex = 0;
            while (value >= 1024 && unitIndex < units.Length - 1)
            {
                value /= 1024;
                unitIndex++;
            }

            return unitIndex == 0 ? $"{bytes} {units[unitIndex]}" : $"{value:0.##} {units[unitIndex]}";
        }

        private void SidebarNav_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.Button button || button.Tag is not string panelName) return;
            if (FindName(panelName) is FrameworkElement panel)
                ShowPanel(panel, button, true);
        }

        private void ShowPanel(FrameworkElement panel, System.Windows.Controls.Button navButton, bool animate)
        {
            if (_activePanel == panel) return;

            foreach (FrameworkElement child in ContentHost.Children.OfType<FrameworkElement>())
            {
                child.Visibility = child == panel ? Visibility.Visible : Visibility.Collapsed;
                if (child != panel) child.Opacity = 0;
            }

            ResetNavButton(_activeNavButton);
            navButton.Background = FindResource("SelectedBrush") as System.Windows.Media.Brush;
            navButton.BorderBrush = FindResource("AccentBrush") as System.Windows.Media.Brush;

            _activePanel = panel;
            _activeNavButton = navButton;

            if (!animate)
            {
                panel.Opacity = 1;
                return;
            }

            panel.Opacity = 0;
            panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        }

        private void ResetNavButton(System.Windows.Controls.Button? button)
        {
            if (button == null) return;
            button.ClearValue(BackgroundProperty);
            button.ClearValue(BorderBrushProperty);
        }

        private void BtnRefreshCache_Click(object? sender, RoutedEventArgs e)
        {
            LoadCachedSites();
        }

        private void CmbCacheSort_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (LstCachedSites == null) return;
            ApplyCacheSort();
        }

        private void ChkDeleteLoginData_Changed(object? sender, RoutedEventArgs e)
        {
            if (BtnClearData == null) return;
            UpdateCacheSummary();
        }

        private void BtnDeleteSiteCache_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button button && button.Tag is CachedSiteItem site)
                DeleteSiteCache(site);
        }

        private void BtnClearSelectedSite_Click(object? sender, RoutedEventArgs e)
        {
            if (LstCachedSites.SelectedItem is CachedSiteItem selected)
                DeleteSiteCache(selected);
            else
                CustomMessageBox.Show("Please select a site from the list first.", "No Selection");
        }

        private void DeleteSiteCache(CachedSiteItem selected)
        {
            if (CustomMessageBox.Show($"Delete cached files for {selected.Name}? Login sessions and cookies will be kept.", "Delete Site Cache", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            try
            {
                if (Directory.Exists(selected.Path))
                {
                    DeleteDirectoryContents(selected.Path);
                    try { Directory.Delete(selected.Path, true); } catch { }
                }

                LoadCachedSites();
                CustomMessageBox.Show($"Cache for {selected.Name} cleared.", "Success");
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show($"Error clearing cache: {ex.Message}", "Error");
            }
        }

        private void BtnClearData_Click(object? sender, RoutedEventArgs e)
        {
            bool deleteLoginData = ChkDeleteLoginData.IsChecked == true;
            string message = deleteLoginData
                ? "Delete all cached files and also clear login data, cookies, and browser storage? You may be logged out of websites."
                : "Delete all cached files? Login sessions, cookies, and account data will be kept.";

            if (CustomMessageBox.Show(message, "Delete Browser Cache", MessageBoxButton.YesNo, deleteLoginData ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            try
            {
                DeleteDirectoryContents(_permanentCacheFolder);
                LoadCachedSites();
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show($"Error clearing cache: {ex.Message}", "Error");
                return;
            }

            if (deleteLoginData)
            {
                RequestClearData = true;
                DialogResult = true;
                Close();
                return;
            }

            CustomMessageBox.Show("All cached files have been cleared.", "Success");
        }

        private void BtnClose_Click(object? sender, RoutedEventArgs e)
        {
            Close();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            SaveCurrentSettings();
            base.OnClosing(e);
        }

        private void SaveCurrentSettings()
        {
            try
            {
                var settings = BrowserSettings.Load(_currentProfile);
                settings.LoadImages = ChkLoadImages.IsChecked == true;
                settings.LoadMedia = ChkLoadMedia.IsChecked == true;
                settings.EnableJavaScript = ChkEnableJS.IsChecked == true;
                settings.MuteAudio = ChkMuteAudio.IsChecked == true;
                settings.DisableBrowserCache = ChkDisableCache.IsChecked == true;
                settings.CacheMediaOnly = ChkCacheMediaOnly.IsChecked == true;
                settings.CacheComfyUiSharedPath = ChkCacheComfyUiSharedPath.IsChecked == true;
                settings.BlockComfyUiTemplates = ChkBlockComfyUiTemplates.IsChecked == true;
                settings.RestoreSessionOnStartup = ChkRestoreSessionOnStartup.IsChecked == true;
                settings.AutoImportImagesToMiniClip = ChkAutoImportImagesToMiniClip.IsChecked == true;
                settings.ShowMiniClipImageImportButtons = ChkShowMiniClipImageImportButtons.IsChecked == true;
                settings.ReplaceMiniClipImageOnImport = ChkReplaceMiniClipImageOnImport.IsChecked == true;
                settings.ShowFloatingRecordPlayer = ChkShowFloatingRecordPlayer.IsChecked == true;
                settings.ShowQuickPasteButton = ChkShowQuickPasteButton.IsChecked == true;
                settings.EnableAutoQuickPaste = ChkEnableAutoQuickPaste.IsChecked == true;
                settings.ShowAutoPastePins = ChkShowAutoPastePins.IsChecked == true;
                settings.AutoPastePinsOpacity = (int)SldPinsOpacity.Value;
                settings.EnableCombinerBar = ChkEnableCombinerBar.IsChecked == true;
                settings.AutoFocusMiniClip = ChkAutoFocusMiniClip.IsChecked == true;
                settings.AutoHideStatus = ChkAutoHideStatus.IsChecked == true;

                settings.ProxyMode = (CmbProxyMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "system";
                settings.ProxyEnabled = (settings.ProxyMode == "custom");
                settings.ProxyAddress = TxtProxyAddress.Text.Trim();
                settings.ProxyPort = TxtProxyPort.Text.Trim();
                settings.ProxyType = (CmbProxyType.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "http";
                settings.NoCacheHosts = new List<string>(LstNoCacheSites.Items.Cast<string>());
                settings.RecordDiagnosticLog = ChkRecordDiagnosticLog.IsChecked == true;
                BrowserDiagnosticLogger.SetLogging(settings.RecordDiagnosticLog);

                settings.Save(_currentProfile);
            }
            catch { }
        }

        private void ChkRecordDiagnosticLog_Changed(object sender, RoutedEventArgs e)
        {
            bool enabled = ChkRecordDiagnosticLog.IsChecked == true;
            UpdateDiagStatusUI(enabled);
            BrowserDiagnosticLogger.SetLogging(enabled);
        }

        private void UpdateDiagStatusUI(bool enabled)
        {
            if (ElpDiagStatus != null && TxtDiagStatus != null)
            {
                if (enabled)
                {
                    ElpDiagStatus.Fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68));
                    TxtDiagStatus.Text = _isPersianLanguage ? "وضعیت: در حال ضبط لاگ عیب‌یابی... (Recording Active)" : "Status: Recording Active";
                    TxtDiagStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68));
                }
                else
                {
                    ElpDiagStatus.Fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(109, 115, 123));
                    TxtDiagStatus.Text = _isPersianLanguage ? "وضعیت: غیرفعال (بدون بار اضافی)" : "Status: Idle (Zero overhead)";
                    TxtDiagStatus.Foreground = (System.Windows.Media.Brush)FindResource("ForegroundMutedBrush");
                }
            }
        }

        private void BtnOpenLogFile_Click(object sender, RoutedEventArgs e)
        {
            BrowserDiagnosticLogger.OpenLogFile();
        }

        private void BtnClearLogFile_Click(object sender, RoutedEventArgs e)
        {
            if (CustomMessageBox.Show(_isPersianLanguage ? "آیا مایلید فایل لاگ عیب‌یابی پاک شود؟" : "Are you sure you want to clear the diagnostic log file?", "Clear Log", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                BrowserDiagnosticLogger.ClearLog();
                CustomMessageBox.Show(_isPersianLanguage ? "فایل لاگ با موفقیت پاک شد." : "Diagnostic log file cleared.", "Success");
            }
        }

        private void SldPinsOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtPinsOpacityValue != null)
            {
                TxtPinsOpacityValue.Text = $"{(int)e.NewValue}%";
            }
        }

        private void BtnAddNoCacheSite_Click(object? sender, RoutedEventArgs e)
        {
            string site = TxtNewNoCacheSite.Text.Trim();
            if (string.IsNullOrWhiteSpace(site))
            {
                CustomMessageBox.Show("Please enter a site name (e.g., example.com)", "Empty Input");
                return;
            }

            var items = LstNoCacheSites.Items.Cast<string>().ToList();
            if (items.Contains(site, StringComparer.OrdinalIgnoreCase))
            {
                CustomMessageBox.Show("This site is already in the no-cache list.", "Duplicate");
                return;
            }

            items.Add(site);
            LstNoCacheSites.ItemsSource = items;
            TxtNewNoCacheSite.Clear();

            try
            {
                string siteCacheDir = Path.Combine(_permanentCacheFolder, SanitizeHostForCache(site));
                if (Directory.Exists(siteCacheDir))
                    Directory.Delete(siteCacheDir, true);
                LoadCachedSites();
            }
            catch { }

            TxtNewNoCacheSite.Focus();
        }

        private void BtnRemoveNoCacheSite_Click(object? sender, RoutedEventArgs e)
        {
            if (LstNoCacheSites.SelectedItem is string selected)
            {
                var items = LstNoCacheSites.Items.Cast<string>().ToList();
                items.Remove(selected);
                LstNoCacheSites.ItemsSource = items;
            }
            else
            {
                CustomMessageBox.Show("Please select a site to remove.", "No Selection");
            }
        }

        private string SanitizeHostForCache(string host)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                host = host.Replace(c, '_');
            return host;
        }

        private void DeleteDirectoryContents(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
            SafeDeleteDirectoryRecursive(folder);
        }

        private void SafeDeleteDirectoryRecursive(string targetDir)
        {
            try
            {
                string[] files;
                try
                {
                    files = Directory.GetFiles(targetDir);
                }
                catch
                {
                    return;
                }

                foreach (var file in files)
                {
                    try
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                        File.Delete(file);
                    }
                    catch
                    {
                    }
                }

                string[] subDirs;
                try
                {
                    subDirs = Directory.GetDirectories(targetDir);
                }
                catch
                {
                    return;
                }

                foreach (var subDir in subDirs)
                {
                    if (Path.GetFileName(subDir).Equals("chromium_internal", StringComparison.OrdinalIgnoreCase))
                        continue;

                    SafeDeleteDirectoryRecursive(subDir);
                    try
                    {
                        if (Directory.Exists(subDir) && !Directory.EnumerateFileSystemEntries(subDir).Any())
                        {
                            Directory.Delete(subDir, false);
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        private void TitleBar_MouseLeftButtonDown(object? sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        }

        private void TextBox_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is System.Windows.Controls.TextBox textBox)
            {
                textBox.Focus();
            }
        }

        private void CmbProxyMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateProxyFieldsState();
        }

        private void UpdateProxyFieldsState()
        {
            if (GridCustomProxySettings == null) return;
            string mode = (CmbProxyMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "system";
            GridCustomProxySettings.IsEnabled = (mode == "custom");
        }
    }
}
