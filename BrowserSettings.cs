using System;
using System.IO;
using System.Collections.Generic;

namespace imgsaver
{
    public class BookmarkItem { public string Name { get; set; } = ""; public string Url { get; set; } = ""; }

    public class BrowserSettings
    {
        public bool LoadImages { get; set; } = true;
        public bool LoadMedia { get; set; } = true;
        public bool EnableJavaScript { get; set; } = true;
        public bool MuteAudio { get; set; } = false;
        public bool DisableBrowserCache { get; set; } = false;
        public bool CacheMediaOnly { get; set; } = false;
        public bool CacheComfyUiSharedPath { get; set; } = true;
        public bool BlockComfyUiTemplates { get; set; } = true;
        public bool EnableEmbeddedMiniClip { get; set; } = false;
        public bool EnableCombinerBar { get; set; } = false;
        public bool AutoFocusMiniClip { get; set; } = true;
        public bool AutoHideStatus { get; set; } = true;
        public bool RestoreSessionOnStartup { get; set; } = true;
        public string LastUrl { get; set; } = "";
        public List<string> OpenTabs { get; set; } = new List<string>();
        public List<BrowserTabSession> TabSessions { get; set; } = new List<BrowserTabSession>();
        public int SelectedTabIndex { get; set; } = 0;
        public List<BookmarkItem> Bookmarks { get; set; } = new List<BookmarkItem>();

        public bool ProxyEnabled { get; set; } = false;
        public string ProxyType { get; set; } = "http";
        public string ProxyAddress { get; set; } = "";
        public string ProxyPort { get; set; } = "";
        public string ProxyMode { get; set; } = "system"; // "off", "custom", "system"

        public bool AutoImportImagesToMiniClip { get; set; } = true;
        public bool ShowMiniClipImageImportButtons { get; set; } = false;
        public bool ReplaceMiniClipImageOnImport { get; set; } = false;
        public bool ShowFloatingRecordPlayer { get; set; } = false;
        public bool ShowQuickPasteButton { get; set; } = true;
        public bool EnableAutoQuickPaste { get; set; } = false;
        public bool ShowAutoPastePins { get; set; } = false;
        public int AutoPastePinsOpacity { get; set; } = 100;
        public double TargetInputPinX { get; set; } = 100;
        public double TargetInputPinY { get; set; } = 150;
        public double TargetActionPinX { get; set; } = 100;
        public double TargetActionPinY { get; set; } = 220;
        public int AutoActionDelayMs { get; set; } = 450;
        public int AutoPinTargetTabNumber { get; set; } = 0; // 0 = active tab, 1+ = specific 1-based tab
        public bool ShowFloatingTabSwitcher { get; set; } = false;
        public int FloatingTabSwitcherScale { get; set; } = 100; // 70..160
        public int QuickSwitchTabA { get; set; } = 1;
        public int QuickSwitchTabB { get; set; } = 2;
        public double FloatingTabSwitcherOffsetX { get; set; } = 28;
        public double FloatingTabSwitcherOffsetY { get; set; } = 130;
        public int MinImageWidth { get; set; } = 50;
        public int MinImageHeight { get; set; } = 50;
        public bool LockExactDimensions { get; set; } = false;
        public int HoverPreviewScale { get; set; } = 100;
        public bool RecordDiagnosticLog { get; set; } = false;
        public bool SaveInAdditionalTitleFolder { get; set; } = false;
        public string BrowserTheme { get; set; } = "winter_frost"; // "winter_frost", "default"

        // List of hosts that should not use page cache (only cookies/login cache)
        public List<string> NoCacheHosts { get; set; } = new List<string>();

        private static string FilePath => DataPathManager.GetSettingsFilePath("browser_settings.json");

        public static BrowserSettings Load(BrowserProfile? profile = null)
        {
            BrowserSettings settings = new BrowserSettings();
            try
            {
                if (File.Exists(FilePath))
                {
                    string json = File.ReadAllText(FilePath);
                    settings = System.Text.Json.JsonSerializer.Deserialize<BrowserSettings>(json) ?? new BrowserSettings();
                    if (string.IsNullOrEmpty(settings.ProxyMode))
                    {
                        settings.ProxyMode = settings.ProxyEnabled ? "custom" : "system";
                    }
                }
            }
            catch { }

            try
            {
                string configPath = DataPathManager.GetSettingsFilePath("config.txt");
                if (File.Exists(configPath))
                {
                    string[] lines = File.ReadAllLines(configPath);
                    if (lines.Length > 16 && int.TryParse(lines[16].Trim(), out int w) && w > 0)
                        settings.MinImageWidth = w;
                    if (lines.Length > 17 && int.TryParse(lines[17].Trim(), out int h) && h > 0)
                        settings.MinImageHeight = h;
                    if (lines.Length > 18)
                        settings.LockExactDimensions = lines[18].Trim().ToLower() == "true";
                    if (lines.Length > 19 && int.TryParse(lines[19].Trim(), out int scale) && (scale == 25 || scale == 50 || scale == 75 || scale == 100))
                        settings.HoverPreviewScale = scale;
                }
            }
            catch { }

            return settings;
        }

        public void Save(BrowserProfile? profile = null)
        {
            try
            {
                string? dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string json = System.Text.Json.JsonSerializer.Serialize(this);
                File.WriteAllText(FilePath, json);
            }
            catch { }
        }
    }

    public class BrowserTabSession
    {
        public string Url { get; set; } = "";
        public bool IsPinned { get; set; }
    }
}
