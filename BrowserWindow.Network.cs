using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace imgsaver
{
    public partial class BrowserWindow
    {
        private class TabNetworkInfo
        {
            public long CachedBytes { get; set; }
            public long DownloadedBytes { get; set; }
            public long TotalBytes => CachedBytes + DownloadedBytes;
            public HashSet<string> CacheKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> DownloadKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> SkippedHosts { get; } = new(StringComparer.OrdinalIgnoreCase);
        }

        private TabItem? GetTabItemForCoreWebView2(CoreWebView2? core)
        {
            if (core == null) return null;
            return _coreWebViewTabMap.TryGetValue(core, out var tab) ? tab : null;
        }

        private void InitializeTabNetworkStats(TabItem tabItem)
        {
            _tabNetworkStats[tabItem] = new TabNetworkInfo();
        }

        private void ResetTabNetworkStats(TabItem tabItem)
        {
            if (_tabNetworkStats.TryGetValue(tabItem, out var stats))
            {
                stats.CachedBytes = 0;
                stats.DownloadedBytes = 0;
                stats.CacheKeys.Clear();
                stats.DownloadKeys.Clear();
                stats.SkippedHosts.Clear();
            }
            else
            {
                _tabNetworkStats[tabItem] = new TabNetworkInfo();
            }
            if (BrowserTabs.SelectedItem == tabItem) UpdateTabStatusOverlay(tabItem);
        }

        private void AddTabCachedBytes(TabItem tabItem, long bytes)
        {
            AddTabCachedBytes(tabItem, Guid.NewGuid().ToString("N"), bytes);
        }

        private void AddTabCachedBytes(TabItem tabItem, string key, long bytes)
        {
            if (!_tabNetworkStats.TryGetValue(tabItem, out var stats))
            {
                stats = new TabNetworkInfo();
                _tabNetworkStats[tabItem] = stats;
            }
            if (bytes <= 0 || !stats.CacheKeys.Add(key)) return;
            stats.CachedBytes += bytes;
            if (BrowserTabs.SelectedItem == tabItem) UpdateTabStatusOverlay(tabItem);
        }

        private void AddTabDownloadedBytes(TabItem tabItem, long bytes)
        {
            AddTabDownloadedBytes(tabItem, Guid.NewGuid().ToString("N"), bytes);
        }

        private void AddTabDownloadedBytes(TabItem tabItem, string key, long bytes)
        {
            if (bytes <= 0) return;
            if (!_tabNetworkStats.TryGetValue(tabItem, out var stats))
            {
                stats = new TabNetworkInfo();
                _tabNetworkStats[tabItem] = stats;
            }
            if (!stats.DownloadKeys.Add(key)) return;
            stats.DownloadedBytes += bytes;
            if (BrowserTabs.SelectedItem == tabItem) UpdateTabStatusOverlay(tabItem);
        }

        private void UpdateTabStatusOverlay(TabItem? tabItem = null, string? currentUrl = null)
        {
            tabItem ??= BrowserTabs.SelectedItem as TabItem;
            if (tabItem == null)
            {
                StatusOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            if (!_tabNetworkStats.TryGetValue(tabItem, out var stats))
            {
                stats = new TabNetworkInfo();
                _tabNetworkStats[tabItem] = stats;
            }

            TxtStatusUrl.Text = currentUrl ?? "آماده";
            TxtCacheUsage.Text = FormatBytes(stats.CachedBytes);
            TxtDownloadUsage.Text = FormatBytes(stats.DownloadedBytes);
            TxtTotalUsage.Text = FormatBytes(stats.TotalBytes);

            if (_currentSettings.AutoHideStatus)
            {
                StatusOverlay.Visibility = Visibility.Collapsed;
                StatusOverlay.Opacity = 0;
            }
            else
            {
                StatusOverlay.Visibility = Visibility.Visible;
                StatusOverlay.Opacity = 1;
            }
        }
        private void CoreWebView2_WebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            var tabItem = GetTabItemForCoreWebView2(sender as CoreWebView2) ?? BrowserTabs.SelectedItem as TabItem;
            if (tabItem == null) return;

            string uri = e.Request.Uri;
            string lowerUri = uri.ToLowerInvariant();
            _lastRequestUrl = uri;

            // Check dynamically skipped/blocked hosts for this tab
            if (tabItem != null && _tabNetworkStats.TryGetValue(tabItem, out var stats))
            {
                if (stats.SkippedHosts.Any(sh => lowerUri.Contains(sh.ToLowerInvariant())))
                {
                    if (sender is CoreWebView2 wv)
                    {
                        e.Response = wv.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                        if (BrowserDiagnosticLogger.IsEnabled)
                        {
                            BrowserDiagnosticLogger.Log("NET", "BLOCKED_BY_APP", "403 Forbidden by SkippedHosts rule", $"URL={uri}");
                        }
                    }
                    return;
                }
            }

            UpdateStatus($"Requesting: {uri}", "Queued");

            // Allow Google APIs and essential scripts for Colab
            if (lowerUri.Contains("gstatic.com") || lowerUri.Contains("googleapis.com") || lowerUri.Contains("google.com/accounts"))
            {
                return; // Allow the request by not setting e.Response
            }

            if (_currentSettings == null) return;
            var ctx = e.ResourceContext;
            if (_currentSettings.BlockComfyUiTemplates && IsComfyUiTemplatePreview(lowerUri, ctx))
            {
                if (sender is CoreWebView2 wv)
                {
                    e.Response = wv.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                    if (BrowserDiagnosticLogger.IsEnabled)
                    {
                        BrowserDiagnosticLogger.Log("NET", "BLOCKED_BY_APP", "403 Forbidden: ComfyUI template preview blocked (BlockComfyUiTemplates=true)", $"Context={ctx} | URL={uri}");
                    }
                }
                return;
            }
            if (!_currentSettings.LoadImages && IsImageContext(ctx, lowerUri))
            {
                if (sender is CoreWebView2 wv)
                {
                    e.Response = wv.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                    if (BrowserDiagnosticLogger.IsEnabled)
                    {
                        BrowserDiagnosticLogger.Log("NET", "BLOCKED_BY_APP", "403 Forbidden: Image blocked by settings (LoadImages=false)", $"Context={ctx} | URL={uri}");
                    }
                }
                return;
            }
            if (!_currentSettings.LoadMedia && IsMediaContext(ctx, lowerUri))
            {
                if (sender is CoreWebView2 wv)
                {
                    e.Response = wv.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                    if (BrowserDiagnosticLogger.IsEnabled)
                    {
                        BrowserDiagnosticLogger.Log("NET", "BLOCKED_BY_APP", "403 Forbidden: Media blocked by settings (LoadMedia=false)", $"Context={ctx} | URL={uri}");
                    }
                }
                return;
            }
            
            if (_currentSettings.DisableBrowserCache)
            {
                try
                {
                    e.Request.Headers.SetHeader("Cache-Control", "no-cache, no-store, must-revalidate, max-age=0");
                    e.Request.Headers.SetHeader("Pragma", "no-cache");
                    if (e.Request.Headers.Contains("If-Modified-Since")) e.Request.Headers.RemoveHeader("If-Modified-Since");
                    if (e.Request.Headers.Contains("If-None-Match")) e.Request.Headers.RemoveHeader("If-None-Match");
                    if (BrowserDiagnosticLogger.IsEnabled)
                    {
                        BrowserDiagnosticLogger.Log("NET", "MODIFIED_BY_APP", "Injected Cache-Control: no-cache (DisableBrowserCache=true)", $"URL={uri}");
                    }
                }
                catch { }
                UpdateStatus(uri, "Direct Network (Cache Disabled)");
                return;
            }

            if (_currentSettings.CacheMediaOnly && !IsMediaOrFontResource(ctx, lowerUri))
            {
                try
                {
                    e.Request.Headers.SetHeader("Cache-Control", "no-cache, no-store, must-revalidate, max-age=0");
                    e.Request.Headers.SetHeader("Pragma", "no-cache");
                    if (e.Request.Headers.Contains("If-Modified-Since")) e.Request.Headers.RemoveHeader("If-Modified-Since");
                    if (e.Request.Headers.Contains("If-None-Match")) e.Request.Headers.RemoveHeader("If-None-Match");
                    if (BrowserDiagnosticLogger.IsEnabled)
                    {
                        BrowserDiagnosticLogger.Log("NET", "MODIFIED_BY_APP", "Injected Cache-Control: no-cache (CacheMediaOnly=true)", $"URL={uri}");
                    }
                }
                catch { }
                UpdateStatus(uri, "Direct Server (Scripts/Code Live)");
                return;
            }

            if (IsHostNoCached(uri) || IsComfyUiViewUri(uri) || e.Request.Method != "GET") return;
            if (IsCacheableRequest(ctx, lowerUri))
            {
                string? cachePath = GetCacheFilePath(uri);
                if (!string.IsNullOrEmpty(cachePath) && File.Exists(cachePath))
                {
                    try
                    {
                        if (sender is CoreWebView2 wv && TryCreateCachedResponse(wv, e.Request, ctx, lowerUri, cachePath, out var response, out var servedBytes))
                        {
                            e.Response = response;
                            AddTabCachedBytes(tabItem, $"cache:{uri}:{GetRequestRange(e.Request)}", servedBytes);
                            if (BrowserDiagnosticLogger.IsEnabled)
                            {
                                BrowserDiagnosticLogger.Log("NET", "CACHE_HIT", $"Local disk cache ({servedBytes} B)", $"URL={uri}");
                            }
                        }
                        UpdateStatus(uri, "Disk cache");
                        return;
                    }
                    catch { }
                }
            }
        }

        private async void CoreWebView2_WebResourceResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            var tabItem = GetTabItemForCoreWebView2(sender as CoreWebView2) ?? BrowserTabs.SelectedItem as TabItem;
            if (tabItem == null) return;

            string uri = e.Request.Uri;
            string lowerUri = uri.ToLowerInvariant();
            long size = 0;
            if (e.Response.Headers.Contains("Content-Length")) { long.TryParse(e.Response.Headers.GetHeader("Content-Length"), out size); }

            if (BrowserDiagnosticLogger.IsEnabled && e.Response != null)
            {
                int statusCode = e.Response.StatusCode;
                string reason = e.Response.ReasonPhrase;
                string method = e.Request.Method;
                if (statusCode >= 400)
                {
                    BrowserDiagnosticLogger.Log("NET", "HTTP_ERR", $"Status={statusCode} {reason} [{method}] -> {uri}", $"Size={size}B");
                }
                else
                {
                    BrowserDiagnosticLogger.Log("NET", "RESPONSE", $"Status={statusCode} {reason} [{method}] -> {uri}", $"Size={size}B");
                }
            }
            if (e.Response == null) return;
            bool servedFromDiskCache = HasImgSaverCacheHit(e.Response);
            if (size > 0)
            {
                if (servedFromDiskCache)
                    AddTabCachedBytes(tabItem, $"cache-response:{uri}:{GetRequestRange(e.Request)}", size);
                else
                    AddTabDownloadedBytes(tabItem, $"network:{uri}", size);
            }
            UpdateStatus(uri, FormatBytes(size));
            if (e.Response.StatusCode != 200 || e.Request.Method != "GET") return;

            if (HasAttachmentDisposition(e.Response))
            {
                return; // Don't cache downloads
            }

            // Skip caching if disabled or host is in no-cache list
            if (_currentSettings?.DisableBrowserCache == true || IsHostNoCached(uri)) return;

            // If CacheMediaOnly is active, only cache media and font responses (skip scripts, html, APIs)
            if (_currentSettings?.CacheMediaOnly == true && !IsMediaOrFontResponse(lowerUri, e.Response)) return;

            if (IsCacheableResponse(lowerUri, e.Response))
                await SaveCacheResponseAsync(sender as CoreWebView2, tabItem, uri, e.Response, size);
        }

        private bool HasAttachmentDisposition(CoreWebView2WebResourceResponseView response)
        {
            try
            {
                return response.Headers.Contains("Content-Disposition") &&
                    response.Headers.GetHeader("Content-Disposition")
                        .Contains("attachment", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private async Task SaveCacheResponseAsync(CoreWebView2? coreWebView2, TabItem? tabItem, string uri, CoreWebView2WebResourceResponseView response, long contentLength)
        {
            try
            {
                bool isImage = IsImageResponse(response);
                bool autoImportEnabled = _currentSettings?.AutoImportImagesToMiniClip ?? true;
                bool shouldImportImage = isImage && autoImportEnabled && !IsComfyUiTransientImageUri(uri);
                if (IsComfyUiViewUri(uri) || ShouldSkipDiskCache(response, contentLength))
                {
                    if (shouldImportImage)
                        await SaveTemporaryImageImportAsync(coreWebView2, uri, response);
                    return;
                }

                string? cachePath = GetCacheFilePath(uri, response);
                if (string.IsNullOrWhiteSpace(cachePath)) return;
                if (File.Exists(cachePath))
                {
                    if (shouldImportImage)
                        await ImportImageToMiniClipAsync(coreWebView2, uri, cachePath);
                    return;
                }

                string? dir = Path.GetDirectoryName(cachePath);
                if (string.IsNullOrWhiteSpace(dir)) return;
                Directory.CreateDirectory(dir);

                string tempPath = cachePath + ".tmp";
                long savedBytes;
                using (var content = await response.GetContentAsync())
                {
                    if (content == null) return;
                    using var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                    await content.CopyToAsync(output);
                    savedBytes = output.Length;
                    if (output.Length == 0 || output.Length > MaxDiskCacheItemBytes)
                    {
                        output.Close();
                        try { File.Delete(tempPath); } catch { }
                        return;
                    }
                }

                if (!File.Exists(cachePath))
                    File.Move(tempPath, cachePath);
                else
                    File.Delete(tempPath);

                if (tabItem != null && contentLength <= 0)
                    AddTabDownloadedBytes(tabItem, $"network:{uri}", savedBytes);

                if (shouldImportImage)
                    await ImportImageToMiniClipAsync(coreWebView2, uri, cachePath);
            }
            catch { }
        }

        private static bool IsComfyUiViewUri(string uri)
        {
            try
            {
                var parsedUri = new Uri(uri);
                string path = parsedUri.AbsolutePath.TrimEnd('/').ToLowerInvariant();
                return path.EndsWith("/view") || path.EndsWith("/api/view");
            }
            catch { return false; }
        }

        private bool IsComfyUiTransientImageUri(string uri)
        {
            try
            {
                if (!IsComfyUiViewUri(uri)) return false;

                var parsedUri = new Uri(uri);
                var query = ParseQueryString(parsedUri.Query);
                query.TryGetValue("type", out string? type);
                query.TryGetValue("filename", out string? filename);
                type ??= "";
                filename ??= "";

                if (type.Equals("output", StringComparison.OrdinalIgnoreCase)) return false;
                if (type.Equals("temp", StringComparison.OrdinalIgnoreCase) ||
                    type.Equals("preview", StringComparison.OrdinalIgnoreCase))
                    return true;

                return filename.Contains("temp", StringComparison.OrdinalIgnoreCase) ||
                       filename.Contains("preview", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static Dictionary<string, string> ParseQueryString(string query)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(query)) return values;

            foreach (string part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] pair = part.Split('=', 2);
                string key = Uri.UnescapeDataString(pair[0].Replace("+", " "));
                if (string.IsNullOrWhiteSpace(key)) continue;

                string value = pair.Length > 1
                    ? Uri.UnescapeDataString(pair[1].Replace("+", " "))
                    : "";
                values[key] = value;
            }
            return values;
        }

        private async Task SaveTemporaryImageImportAsync(CoreWebView2? coreWebView2, string uri, CoreWebView2WebResourceResponseView response)
        {
            try
            {
                if (_miniClipImportedImageUris.Contains(uri)) return;

                Directory.CreateDirectory(_miniClipImportFolder);
                string tempPath = Path.Combine(_miniClipImportFolder, $"{CreateStableHash(uri)}{GetExtensionFromResponse(response)}");

                using (var content = await response.GetContentAsync())
                {
                    if (content == null) return;
                    using var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                    await content.CopyToAsync(output);
                    if (output.Length == 0 || output.Length > MaxDiskCacheItemBytes)
                    {
                        output.Close();
                        try { File.Delete(tempPath); } catch { }
                        return;
                    }
                }

                await ImportImageToMiniClipAsync(coreWebView2, uri, tempPath);
            }
            catch { }
        }

        private static string CreateStableHash(string value)
        {
            using MD5 md5 = MD5.Create();
            byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(value));
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        }

        private async Task ImportImageToMiniClipAsync(CoreWebView2? coreWebView2, string uri, string cachePath, bool force = false)
        {
            if (!force)
            {
                var settings = _currentSettings ?? BrowserSettings.Load();
                if (!settings.AutoImportImagesToMiniClip) return;
            }

            if (IsAiWorkflowImageContext(coreWebView2, uri))
                await TryImportDomConfirmedImageToMiniClipAsync(coreWebView2, uri, cachePath, force);
            else
                await TryImportCachedImageToMiniClipAsync(uri, cachePath, force);
        }

        private async Task TryImportDomConfirmedImageToMiniClipAsync(CoreWebView2? coreWebView2, string uri, string cachePath, bool force = false)
        {
            try
            {
                await Task.Delay(1000);
                if (!force && !await IsImageLoadedInCurrentPageAsync(coreWebView2, uri)) return;
                await TryImportCachedImageToMiniClipAsync(uri, cachePath, force);
            }
            catch { }
        }

        private bool IsAiWorkflowImageContext(CoreWebView2? coreWebView2, string uri)
        {
            try
            {
                string pageUrl = coreWebView2?.Source ?? "";
                string title = coreWebView2?.DocumentTitle ?? "";
                string combined = $"{pageUrl}\n{title}\n{uri}".ToLowerInvariant();

                return combined.Contains("comfyui") ||
                       combined.Contains("comfy-ui") ||
                       combined.Contains("/workflow") && combined.Contains("seaart.") ||
                       combined.Contains("/api/view") ||
                       combined.Contains("/view?");
            }
            catch { return false; }
        }

        private async Task<bool> IsImageLoadedInCurrentPageAsync(CoreWebView2? coreWebView2, string uri)
        {
            if (coreWebView2 == null) return true;
            try
            {
                string target = System.Text.Json.JsonSerializer.Serialize(uri);
                string script = $@"
(() => {{
  const target = {target};
  const minRendered = 96;
  const normalize = (value) => {{
    try {{ return new URL(value || '', document.baseURI).href; }}
    catch {{ return value || ''; }}
  }};
  return Array.from(document.images).some(img => {{
    if (!img.complete || img.naturalWidth <= 0 || img.naturalHeight <= 0) return false;
    if (normalize(img.currentSrc || img.src) !== target) return false;

    const rect = img.getBoundingClientRect();
    const style = getComputedStyle(img);
    return rect.width >= minRendered &&
      rect.height >= minRendered &&
      rect.bottom > 0 &&
      rect.right > 0 &&
      rect.top < innerHeight &&
      rect.left < innerWidth &&
      style.visibility !== 'hidden' &&
      style.display !== 'none';
  }});
}})()";
                string result = await coreWebView2.ExecuteScriptAsync(script);
                return result.Equals("true", StringComparison.OrdinalIgnoreCase);
            }
            catch { return true; }
        }

        private async Task TryImportCachedImageToMiniClipAsync(string uri, string cachePath, bool force = false)
        {
            try
            {
                if (!force && _miniClipImportedImageUris.Contains(uri)) return;
                if (!File.Exists(cachePath)) return;

                var settings = _currentSettings ?? BrowserSettings.Load();
                string? imageSignature = await Task.Run(() => GetImageImportSignature(cachePath, settings.MinImageWidth, settings.MinImageHeight, settings.LockExactDimensions));
                if (string.IsNullOrEmpty(imageSignature)) return;
                if (!force && _miniClipImportedImageSignatures.Contains(imageSignature)) return;

                _miniClipImportedImageUris.Add(uri);
                _miniClipImportedImageSignatures.Add(imageSignature);

                await Dispatcher.InvokeAsync(() =>
                {
                    var miniClip = GetOpenMiniClipboardWindow();
                    if (miniClip != null)
                    {
                        miniClip.ImportBrowserImage(cachePath, settings.MinImageWidth, settings.MinImageHeight, settings.ReplaceMiniClipImageOnImport);
                    }
                });
            }
            catch { }
        }

        private void CoreWebView2_ContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
        {
            try
            {
                string imageUri = e.ContextMenuTarget?.SourceUri ?? "";
                if (string.IsNullOrWhiteSpace(imageUri)) return;
                if (!Uri.TryCreate(imageUri, UriKind.Absolute, out var parsed) ||
                    (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
                    return;

                var coreWebView2 = sender as CoreWebView2;
                var importItem = coreWebView2?.Environment.CreateContextMenuItem(
                    "Import image to Mini Clip again",
                    null,
                    CoreWebView2ContextMenuItemKind.Command);
                if (importItem == null) return;

                importItem.CustomItemSelected += async (_, _) =>
                {
                    await ManualImportImageToMiniClipAsync(coreWebView2, imageUri);
                };

                e.MenuItems.Insert(0, importItem);
            }
            catch { }
        }

        private async Task ManualImportImageToMiniClipAsync(CoreWebView2? coreWebView2, string uri)
        {
            try
            {
                string? cachePath = GetCacheFilePath(uri);
                if (!string.IsNullOrWhiteSpace(cachePath) && File.Exists(cachePath))
                {
                    await ImportImageToMiniClipAsync(coreWebView2, uri, cachePath, force: true);
                    return;
                }

                string tempPath = await DownloadImageForManualImportAsync(coreWebView2, uri);
                if (!string.IsNullOrWhiteSpace(tempPath) && File.Exists(tempPath))
                    await ImportImageToMiniClipAsync(coreWebView2, uri, tempPath, force: true);
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show($"Could not import image: {ex.Message}", "Mini Clip Import", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async Task<string> DownloadImageForManualImportAsync(CoreWebView2? coreWebView2, string uri)
        {
            Directory.CreateDirectory(_miniClipImportFolder);

            using var handler = new System.Net.Http.HttpClientHandler
            {
                Proxy = new System.Net.WebProxy($"http://127.0.0.1:{ProxyBridge.Port}"),
                UseProxy = true
            };
            using var client = new System.Net.Http.HttpClient(handler);
            var headers = await GetDownloadHeadersAsync(coreWebView2, uri);
            if (headers != null)
            {
                foreach (var header in headers)
                    client.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
            }

            using var response = await client.GetAsync(uri);
            response.EnsureSuccessStatusCode();

            string contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The selected resource is not an image.");

            string extension = GetExtensionFromContentType(contentType);
            if (string.IsNullOrEmpty(extension))
                extension = GetImageExtensionFromUri(uri);

            string tempPath = Path.Combine(_miniClipImportFolder, $"{CreateStableHash(uri)}_manual_{DateTime.UtcNow:yyyyMMddHHmmssfff}{extension}");

            await using var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            await response.Content.CopyToAsync(output);
            if (output.Length == 0 || output.Length > MaxDiskCacheItemBytes)
                throw new InvalidOperationException("The selected image could not be saved for import.");

            return tempPath;
        }

        private string GetImageExtensionFromUri(string uri)
        {
            try
            {
                string extension = Path.GetExtension(new Uri(uri).AbsolutePath);
                if (extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".webp", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".gif", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".avif", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase))
                    return extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ? ".jpg" : extension.ToLowerInvariant();
            }
            catch { }

            return ".img";
        }

        private string? GetImageImportSignature(string path, int targetWidth, int targetHeight, bool lockExact = false)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                var frame = decoder.Frames.FirstOrDefault();
                if (frame == null) return null;

                if (lockExact)
                {
                    if (targetWidth > 0 && frame.PixelWidth != targetWidth) return null;
                    if (targetHeight > 0 && frame.PixelHeight != targetHeight) return null;
                }
                else
                {
                    if (targetWidth > 0 && frame.PixelWidth < targetWidth) return null;
                    if (targetHeight > 0 && frame.PixelHeight < targetHeight) return null;
                }

                BitmapSource source = frame;
                if (source.Format != PixelFormats.Bgra32)
                {
                    var converted = new FormatConvertedBitmap();
                    converted.BeginInit();
                    converted.Source = source;
                    converted.DestinationFormat = PixelFormats.Bgra32;
                    converted.EndInit();
                    source = converted;
                }

                int stride = source.PixelWidth * 4;
                byte[] pixels = new byte[stride * source.PixelHeight];
                source.CopyPixels(pixels, stride, 0);

                using MD5 md5 = MD5.Create();
                byte[] hash = md5.ComputeHash(pixels);
                return $"{source.PixelWidth}x{source.PixelHeight}:{BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant()}";
            }
            catch { return null; }
        }

        private MiniClipboardWindow? GetOpenMiniClipboardWindow()
        {
            try
            {
                foreach (Window window in System.Windows.Application.Current.Windows)
                {
                    if (window is MiniClipboardWindow miniClip && miniClip.IsLoaded)
                        return miniClip;
                }
            }
            catch { }
            return null;
        }

        private bool IsImageResponse(CoreWebView2WebResourceResponseView response)
        {
            try
            {
                if (!response.Headers.Contains("Content-Type")) return false;
                return response.Headers.GetHeader("Content-Type")
                    .StartsWith("image/", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private bool ShouldSkipDiskCache(CoreWebView2WebResourceResponseView response, long contentLength)
        {
            try
            {
                if (contentLength > MaxDiskCacheItemBytes) return true;
                if (response.Headers.Contains("Cache-Control"))
                {
                    string cacheControl = response.Headers.GetHeader("Cache-Control").ToLowerInvariant();
                    if (cacheControl.Contains("no-store"))
                        return true;
                }
                if (response.Headers.Contains("Pragma") &&
                    response.Headers.GetHeader("Pragma").Contains("no-cache", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
            return false;
        }



        private async Task<Dictionary<string, string>?> GetDownloadHeadersAsync(CoreWebView2? coreWebView2, string uri)
        {
            if (coreWebView2 == null) return null;
            try
            {
                var headers = new Dictionary<string, string>();
                var tabItem = GetTabItemForCoreWebView2(coreWebView2);
                if (tabItem != null && TryGetTabState(tabItem, out var state) && state.PrimaryWebView?.Source != null)
                {
                    headers["Referer"] = GetAsciiUriHeader(state.PrimaryWebView.Source);
                }

                var cookies = await coreWebView2.CookieManager.GetCookiesAsync(uri);
                if (cookies != null && cookies.Count > 0)
                {
                    string cookieHeader = string.Join("; ", cookies
                        .Where(c => IsAsciiHeaderName(c.Name))
                        .Select(c => $"{c.Name}={EscapeCookieValue(c.Value)}"));
                    if (!string.IsNullOrEmpty(cookieHeader))
                        headers["Cookie"] = cookieHeader;
                }

                return headers.Count > 0 ? headers : null;
            }
            catch { return null; }
        }

        private static string GetAsciiUriHeader(Uri uri)
        {
            try
            {
                return uri.GetComponents(UriComponents.AbsoluteUri, UriFormat.UriEscaped);
            }
            catch
            {
                return RemoveNonAscii(uri.AbsoluteUri);
            }
        }

        private static string EscapeCookieValue(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return IsAsciiHeaderValue(value)
                ? value
                : Uri.EscapeDataString(value);
        }

        private static bool IsAsciiHeaderName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            return value.All(c => c > 32 && c < 127 && "()<>@,;:\\\"/[]?={} \t".IndexOf(c) < 0);
        }

        private static bool IsAsciiHeaderValue(string value)
        {
            return value.All(c => c == '\t' || c == '\r' || c == '\n' || (c >= 32 && c < 127));
        }

        private static string RemoveNonAscii(string value)
        {
            return new string(value.Where(c => c == '\t' || (c >= 32 && c < 127)).ToArray());
        }

        private string GetDownloadFileName(string uri, CoreWebView2WebResourceResponseView? response = null)
        {
            try
            {
                if (response != null && response.Headers.Contains("Content-Disposition"))
                {
                    string header = response.Headers.GetHeader("Content-Disposition");
                    var match = Regex.Match(header, "filename\\*?=(?:UTF-8''?)?\\\"?([^\\\";]+)\\\"?", RegexOptions.IgnoreCase);
                    if (match.Success)
                    {
                        string filename = Uri.UnescapeDataString(match.Groups[1].Value.Trim('"'));
                        if (!string.IsNullOrWhiteSpace(filename)) return filename;
                    }
                }

                var parsedUri = new Uri(uri);
                string fileName = Path.GetFileName(parsedUri.LocalPath);
                if (!string.IsNullOrWhiteSpace(fileName)) return fileName;
            }
            catch { }
            return $"download_{Guid.NewGuid():N}.bin";
        }

        private void CoreWebView2_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
        {
            // Standard browser download handling (unhandled)
        }

        private bool IsHostNoCached(string uri)
        {
            try
            {
                Uri parsedUri = new Uri(uri);
                string host = parsedUri.Host;
                if (_currentSettings?.NoCacheHosts != null && _currentSettings.NoCacheHosts.Count > 0)
                {
                    return _currentSettings.NoCacheHosts.Any(h =>
                        host.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                        host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase)
                    );
                }
                return false;
            }
            catch { return false; }
        }

        private void UpdateStatus(string url, string sizeInfo)
        {
            if (Dispatcher.CheckAccess())
            {
                TxtStatusUrl.Text = $"{url} - {sizeInfo}";
                UpdateTabStatusOverlay(BrowserTabs.SelectedItem as TabItem, TxtStatusUrl.Text);
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(() => {
                    TxtStatusUrl.Text = $"{url} - {sizeInfo}";
                    UpdateTabStatusOverlay(BrowserTabs.SelectedItem as TabItem, TxtStatusUrl.Text);
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        private void HideStatus()
        {
            if (_currentSettings.AutoHideStatus)
            {
                StatusOverlay.Visibility = Visibility.Collapsed;
                StatusOverlay.Opacity = 0;
            }
            else
            {
                StatusOverlay.Visibility = Visibility.Visible;
                StatusOverlay.Opacity = 1;
            }
        }

        private void BtnSkipRequest_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_lastRequestUrl)) return;

            try
            {
                var uriObj = new Uri(_lastRequestUrl);
                string host = uriObj.Host;
                if (!string.IsNullOrEmpty(host))
                {
                    var tabItem = BrowserTabs.SelectedItem as TabItem;
                    if (tabItem != null)
                    {
                        if (!_tabNetworkStats.TryGetValue(tabItem, out var stats))
                        {
                            stats = new TabNetworkInfo();
                            _tabNetworkStats[tabItem] = stats;
                        }
                        stats.SkippedHosts.Add(host);
                    }

                    UpdateStatus($"Temporarily Skipped: {host} (Cleared on reload)", "Bypassed");

                    var browser = GetCurrentBrowser();
                    if (browser != null)
                    {
                        browser.CoreWebView2.Stop();
                    }
                }
            }
            catch (Exception ex)
            {
                UpdateStatus($"Skip failed: {ex.Message}", "Error");
            }
        }

        private string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] suffixes = { "B", "KB", "MB", "GB", "TB" };
            double len = bytes;
            int order = 0;
            while (len >= 1024.0 && order < suffixes.Length - 1)
            {
                order++;
                len /= 1024.0;
            }
            return $"{len:0.#} {suffixes[order]}";
        }

        private bool IsTrackerOrAd(string uri) => uri.Contains("google-analytics.com") || uri.Contains("doubleclick.net") || uri.Contains("googletagmanager.com") || uri.Contains("facebook.net") || uri.Contains("adservice.google") || uri.Contains("analytics.") || uri.Contains("/ads/") || uri.Contains("pixel.");
        private bool IsCacheableRequest(CoreWebView2WebResourceContext ctx, string uri)
        {
            if (IsStaticAssetExtension(uri)) return true;

            return ctx == CoreWebView2WebResourceContext.Script ||
                ctx == CoreWebView2WebResourceContext.Stylesheet ||
                ctx == CoreWebView2WebResourceContext.Font ||
                ctx == CoreWebView2WebResourceContext.Image ||
                ctx == CoreWebView2WebResourceContext.Media;
        }

        private bool IsCacheableResponse(string uri, CoreWebView2WebResourceResponseView response)
        {
            if (IsImageResponse(response)) return true;
            if (IsStaticAssetExtension(uri)) return true;

            string contentType = GetContentType(response);
            if (contentType.StartsWith("font/", StringComparison.OrdinalIgnoreCase)) return true;
            if (contentType.Contains("javascript", StringComparison.OrdinalIgnoreCase)) return true;
            if (contentType.Equals("text/css", StringComparison.OrdinalIgnoreCase)) return true;
            if (contentType.Equals("application/wasm", StringComparison.OrdinalIgnoreCase)) return true;

            return false;
        }

        private bool IsCacheableContext(CoreWebView2WebResourceContext ctx, string uri) =>
            ctx == CoreWebView2WebResourceContext.Script ||
            ctx == CoreWebView2WebResourceContext.Stylesheet ||
            ctx == CoreWebView2WebResourceContext.Font ||
            ctx == CoreWebView2WebResourceContext.Image ||
            ctx == CoreWebView2WebResourceContext.Media ||
            ctx == CoreWebView2WebResourceContext.Fetch ||
            ctx == CoreWebView2WebResourceContext.XmlHttpRequest ||
            IsStaticAssetExtension(uri);

        private bool IsCacheableExtension(string uri) => IsStaticAssetExtension(uri);

        private static string GetUrlPathWithoutQuery(string uri)
        {
            int queryIdx = uri.IndexOf('?');
            int hashIdx = uri.IndexOf('#');
            int cutIdx = (queryIdx >= 0 && hashIdx >= 0) ? Math.Min(queryIdx, hashIdx) : Math.Max(queryIdx, hashIdx);
            return cutIdx >= 0 ? uri.Substring(0, cutIdx) : uri;
        }

        private bool IsStaticAssetExtension(string uri)
        {
            string path = GetUrlPathWithoutQuery(uri);
            return path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".woff2", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".woff", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".otf", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".eot", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".avif", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".webm", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase);
        }
        private bool IsImageContext(CoreWebView2WebResourceContext ctx, string uri) => ctx == CoreWebView2WebResourceContext.Image || uri.EndsWith(".jpg") || uri.EndsWith(".png") || uri.EndsWith(".webp") || uri.EndsWith(".gif");
        private bool IsMediaContext(CoreWebView2WebResourceContext ctx, string uri) => ctx == CoreWebView2WebResourceContext.Media || uri.EndsWith(".mp4") || uri.EndsWith(".webm") || uri.EndsWith(".mp3");

        private bool IsMediaOrFontResource(CoreWebView2WebResourceContext ctx, string uri)
        {
            if (ctx == CoreWebView2WebResourceContext.Image ||
                ctx == CoreWebView2WebResourceContext.Media ||
                ctx == CoreWebView2WebResourceContext.Font ||
                ctx == CoreWebView2WebResourceContext.Stylesheet)
                return true;

            string lower = uri.ToLowerInvariant();
            if (lower.Contains(".woff2") || lower.Contains(".woff") || lower.Contains(".ttf") || lower.Contains(".otf") || lower.Contains(".eot") ||
                lower.Contains(".png") || lower.Contains(".jpg") || lower.Contains(".jpeg") || lower.Contains(".webp") || lower.Contains(".gif") ||
                lower.Contains(".svg") || lower.Contains(".ico") || lower.Contains(".avif") ||
                lower.Contains(".mp4") || lower.Contains(".webm") || lower.Contains(".mp3") || lower.Contains(".m4a") ||
                lower.Contains(".css") || lower.Contains(".wasm"))
                return true;

            // Cache immutable vendor/chunk scripts (e.g. chunk-vendors, vendor.*.js, react/vue chunks with hash)
            // while keeping root app scripts, dynamic entry points, and API endpoints live from server
            if (lower.Contains(".js") || lower.Contains(".mjs"))
            {
                if (lower.Contains("chunk") || lower.Contains("vendor") || lower.Contains("bundle") ||
                    lower.Contains(".min.js") || System.Text.RegularExpressions.Regex.IsMatch(lower, @"[.-][a-f0-9]{8,}\.(m?js)"))
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsMediaOrFontResponse(string uri, CoreWebView2WebResourceResponseView response)
        {
            if (IsImageResponse(response)) return true;
            string contentType = GetContentType(response).ToLowerInvariant();
            if (contentType.StartsWith("image/") || contentType.StartsWith("font/") ||
                contentType.StartsWith("video/") || contentType.StartsWith("audio/") ||
                contentType.StartsWith("text/css") || contentType.Contains("application/wasm"))
                return true;

            return IsMediaOrFontResource(CoreWebView2WebResourceContext.Other, uri);
        }

        private static bool IsComfyUiTemplatePreview(string lowerUri, CoreWebView2WebResourceContext ctx)
        {
            if (lowerUri.Contains("/view?") || lowerUri.Contains("/view/"))
                return false;

            bool isTemplatePath = lowerUri.Contains("/templates/")
                || lowerUri.Contains("/workflow_templates/")
                || lowerUri.Contains("/api/workflow_templates")
                || lowerUri.Contains("templates.comfy.org");

            if (!isTemplatePath) return false;

            bool isMediaCtx = ctx == CoreWebView2WebResourceContext.Image
                || ctx == CoreWebView2WebResourceContext.Media;

            bool isMediaExt = lowerUri.Contains(".mp4") || lowerUri.Contains(".webm")
                || lowerUri.Contains(".webp") || lowerUri.Contains(".png")
                || lowerUri.Contains(".jpg") || lowerUri.Contains(".jpeg")
                || lowerUri.Contains(".gif") || lowerUri.Contains(".avif");

            return isMediaCtx || isMediaExt;
        }

        private bool IsSharedComfyUiStaticAsset(Uri parsedUri)
        {
            if (_currentSettings?.CacheComfyUiSharedPath != true) return false;
            string host = parsedUri.Host.ToLowerInvariant();
            bool isTunnelHost = host.EndsWith(".trycloudflare.com")
                || host.EndsWith(".gradio.live")
                || host.EndsWith(".ngrok-free.app")
                || host.EndsWith(".ngrok.io")
                || host.EndsWith(".loca.lt");
            if (!isTunnelHost) return false;

            string path = parsedUri.AbsolutePath.ToLowerInvariant();

            // Never share/cache dynamic ComfyUI API or live endpoints
            if (path.StartsWith("/api/") || path.StartsWith("/ws") || path.StartsWith("/view")
                || path.StartsWith("/upload") || path.StartsWith("/prompt") || path.StartsWith("/queue")
                || path.StartsWith("/history") || path.StartsWith("/object_info") || path.StartsWith("/system_stats"))
                return false;

            // Only share static frontend assets (bundles, custom node UI scripts, fonts, locales, icons)
            bool isStaticDir = path.StartsWith("/assets/")
                || path.StartsWith("/extensions/")
                || path.StartsWith("/locales/")
                || path.StartsWith("/scripts/")
                || path == "/favicon.ico";

            bool isStaticExt = path.EndsWith(".js") || path.EndsWith(".mjs") || path.EndsWith(".css")
                || path.EndsWith(".woff2") || path.EndsWith(".woff") || path.EndsWith(".ttf")
                || path.EndsWith(".otf") || path.EndsWith(".svg") || path.EndsWith(".wasm")
                || path.EndsWith(".ico");

            return isStaticDir || isStaticExt;
        }

        private string? GetCacheFilePath(string uri, CoreWebView2WebResourceResponseView? response = null)
        {
            try
            {
                Uri parsedUri = new Uri(uri);
                bool useSharedComfyCache = IsSharedComfyUiStaticAsset(parsedUri);
                string siteFolder = useSharedComfyCache
                    ? Path.Combine(_permanentCacheFolder, "_comfyui_shared")
                    : Path.Combine(_permanentCacheFolder, SanitizeHostForCache(parsedUri.Host));
                string cacheKey = useSharedComfyCache ? parsedUri.AbsolutePath : uri;
                string lowerUri = uri.ToLowerInvariant();
                using (MD5 md5 = MD5.Create())
                {
                    byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(cacheKey));
                    string filename = BitConverter.ToString(hash).Replace("-", "").ToLower();
                    if (lowerUri.Contains(".webp")) filename += ".webp";
                    else if (lowerUri.Contains(".png")) filename += ".png";
                    else if (lowerUri.Contains(".jpg")) filename += ".jpg";
                    else if (lowerUri.Contains(".jpeg")) filename += ".jpg";
                    else if (lowerUri.Contains(".gif")) filename += ".gif";
                    else if (lowerUri.Contains(".avif")) filename += ".avif";
                    else if (lowerUri.Contains(".ico")) filename += ".ico";
                    else if (lowerUri.Contains(".wasm")) filename += ".wasm";
                    else if (lowerUri.Contains(".mjs")) filename += ".mjs";
                    else if (lowerUri.Contains(".js")) filename += ".js";
                    else if (lowerUri.Contains(".css")) filename += ".css";
                    else if (lowerUri.Contains(".svg")) filename += ".svg";
                    else if (lowerUri.Contains(".json")) filename += ".json";
                    else if (lowerUri.Contains(".woff2")) filename += ".woff2";
                    else if (lowerUri.Contains(".woff")) filename += ".woff";
                    else if (lowerUri.Contains(".ttf")) filename += ".ttf";
                    else if (lowerUri.Contains(".otf")) filename += ".otf";
                    else if (lowerUri.Contains(".eot")) filename += ".eot";
                    else if (lowerUri.Contains(".mp4")) filename += ".mp4";
                    else if (lowerUri.Contains(".webm")) filename += ".webm";
                    else if (lowerUri.Contains(".mp3")) filename += ".mp3";
                    else filename += GetExtensionFromResponse(response);
                    return Path.Combine(siteFolder, filename);
                }
            }
            catch { return null; }
        }

        private string GetExtensionFromResponse(CoreWebView2WebResourceResponseView? response)
        {
            try
            {
                return GetExtensionFromContentType(GetContentType(response));
            }
            catch { return ""; }
        }

        private static string GetExtensionFromContentType(string contentType)
        {
            return (contentType ?? "").Trim().ToLowerInvariant() switch
            {
                "application/javascript" => ".js",
                "text/javascript" => ".js",
                "text/css" => ".css",
                "application/wasm" => ".wasm",
                "application/json" => ".json",
                "font/woff2" => ".woff2",
                "font/woff" => ".woff",
                "application/font-woff" => ".woff",
                "application/font-woff2" => ".woff2",
                "application/x-font-ttf" => ".ttf",
                "font/ttf" => ".ttf",
                "font/otf" => ".otf",
                "image/jpeg" => ".jpg",
                "image/jpg" => ".jpg",
                "image/png" => ".png",
                "image/x-png" => ".png",
                "image/webp" => ".webp",
                "image/gif" => ".gif",
                "image/bmp" => ".bmp",
                "image/tiff" => ".tiff",
                "image/avif" => ".avif",
                "image/svg+xml" => ".svg",
                _ => ""
            };
        }

        private string GetMimeType(CoreWebView2WebResourceContext ctx, string uri)
        {
            if (uri.Contains(".js")) return "application/javascript";
            if (uri.Contains(".css")) return "text/css";
            if (uri.Contains(".wasm")) return "application/wasm";
            if (uri.Contains(".json")) return "application/json";
            if (uri.Contains(".woff2")) return "font/woff2";
            if (uri.Contains(".woff")) return "font/woff";
            if (uri.Contains(".svg")) return "image/svg+xml";
            if (uri.Contains(".webp")) return "image/webp";
            if (uri.Contains(".png")) return "image/png";
            if (uri.Contains(".jpg") || uri.Contains(".jpeg")) return "image/jpeg";
            if (uri.Contains(".gif")) return "image/gif";
            if (uri.Contains(".avif")) return "image/avif";
            if (uri.Contains(".ico")) return "image/x-icon";
            if (uri.Contains(".mp4")) return "video/mp4";
            if (uri.Contains(".webm")) return "video/webm";
            if (uri.Contains(".mp3")) return "audio/mpeg";
            return "application/octet-stream";
        }

        private string GetContentType(CoreWebView2WebResourceResponseView? response)
        {
            try
            {
                if (response == null || !response.Headers.Contains("Content-Type")) return "";
                return response.Headers.GetHeader("Content-Type").Split(';')[0].Trim();
            }
            catch { return ""; }
        }

        private bool HasImgSaverCacheHit(CoreWebView2WebResourceResponseView response)
        {
            try
            {
                return response.Headers.Contains("X-ImgSaver-Cache") &&
                    response.Headers.GetHeader("X-ImgSaver-Cache").Equals("HIT", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private string GetRequestRange(CoreWebView2WebResourceRequest request)
        {
            try
            {
                return request.Headers.Contains("Range") ? request.Headers.GetHeader("Range") : "";
            }
            catch { return ""; }
        }

        private static readonly ConcurrentQueue<Stream> _activeResponseStreams = new();
        private const int MaxActiveResponseStreams = 256;
        private const long MaxMemoryStreamCacheBytes = 10L * 1024L * 1024L; // 10 MB

        private static void RetainStreamReference(Stream stream)
        {
            _activeResponseStreams.Enqueue(stream);
            while (_activeResponseStreams.Count > MaxActiveResponseStreams)
            {
                if (_activeResponseStreams.TryDequeue(out var oldStream))
                {
                    try { oldStream.Dispose(); } catch { }
                }
            }
        }

        private bool TryCreateCachedResponse(CoreWebView2 coreWebView2, CoreWebView2WebResourceRequest request, CoreWebView2WebResourceContext ctx, string lowerUri, string cachePath, out CoreWebView2WebResourceResponse response, out long servedBytes)
        {
            response = null!;
            servedBytes = 0;

            try
            {
                var fileInfo = new FileInfo(cachePath);
                if (!fileInfo.Exists) return false;
                long fileLength = fileInfo.Length;
                string mime = GetMimeType(ctx, lowerUri);
                string range = GetRequestRange(request);

                Stream responseStream;

                if (TryParseRange(range, fileLength, out long start, out long end))
                {
                    servedBytes = end - start + 1;
                    if (fileLength <= MaxMemoryStreamCacheBytes)
                    {
                        byte[] allBytes = File.ReadAllBytes(cachePath);
                        if (start < allBytes.Length)
                        {
                            int count = (int)Math.Min(servedBytes, allBytes.Length - start);
                            responseStream = new MemoryStream(allBytes, (int)start, count, writable: false, publiclyVisible: true);
                            servedBytes = count;
                        }
                        else
                        {
                            responseStream = new MemoryStream(Array.Empty<byte>(), writable: false);
                            servedBytes = 0;
                        }
                    }
                    else
                    {
                        var fs = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
                        fs.Position = start;
                        responseStream = fs;
                    }

                    RetainStreamReference(responseStream);

                    string headers =
                        $"Content-Type: {mime}\r\n" +
                        $"Content-Length: {servedBytes}\r\n" +
                        $"Content-Range: bytes {start}-{end}/{fileLength}\r\n" +
                        "Accept-Ranges: bytes\r\n" +
                        "Cache-Control: public, max-age=31536000, immutable\r\n" +
                        "Access-Control-Allow-Origin: *\r\n" +
                        "Timing-Allow-Origin: *\r\n" +
                        "X-ImgSaver-Cache: HIT";
                    response = coreWebView2.Environment.CreateWebResourceResponse(responseStream, 206, "Partial Content", headers);
                    return true;
                }

                servedBytes = fileLength;
                if (fileLength <= MaxMemoryStreamCacheBytes)
                {
                    byte[] allBytes = File.ReadAllBytes(cachePath);
                    responseStream = new MemoryStream(allBytes, 0, allBytes.Length, writable: false, publiclyVisible: true);
                    servedBytes = allBytes.Length;
                }
                else
                {
                    responseStream = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
                }

                RetainStreamReference(responseStream);

                string fullHeaders =
                    $"Content-Type: {mime}\r\n" +
                    $"Content-Length: {servedBytes}\r\n" +
                    "Accept-Ranges: bytes\r\n" +
                    "Cache-Control: public, max-age=31536000, immutable\r\n" +
                    "Access-Control-Allow-Origin: *\r\n" +
                    "Timing-Allow-Origin: *\r\n" +
                    "X-ImgSaver-Cache: HIT";
                response = coreWebView2.Environment.CreateWebResourceResponse(responseStream, 200, "OK", fullHeaders);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool TryParseRange(string range, long fileLength, out long start, out long end)
        {
            start = 0;
            end = fileLength - 1;
            if (string.IsNullOrWhiteSpace(range) || !range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;

            string value = range.Substring("bytes=".Length).Split(',')[0].Trim();
            string[] parts = value.Split('-', 2);
            if (parts.Length != 2) return false;

            if (string.IsNullOrWhiteSpace(parts[0]))
            {
                if (!long.TryParse(parts[1], out long suffixLength) || suffixLength <= 0) return false;
                start = Math.Max(0, fileLength - suffixLength);
                end = fileLength - 1;
                return start <= end;
            }

            if (!long.TryParse(parts[0], out start)) return false;
            if (!string.IsNullOrWhiteSpace(parts[1]) && !long.TryParse(parts[1], out end)) return false;
            end = Math.Min(end, fileLength - 1);
            return start >= 0 && start <= end;
        }

        private static class DiskCacheRateLimiter
        {
            private static readonly object _sync = new();
            private static readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
            private static long _bytesInCurrentWindow = 0;
            // Target global smooth disk read rate ~20 MB/s to prevent sudden disk queue spikes and UI freezing
            private const long GlobalMaxBytesPerSecond = 20L * 1024L * 1024L;

            public static void Throttle(int byteCount)
            {
                if (byteCount <= 0) return;
                lock (_sync)
                {
                    _bytesInCurrentWindow += byteCount;
                    double elapsed = _sw.Elapsed.TotalSeconds;
                    if (elapsed >= 0.5)
                    {
                        _bytesInCurrentWindow = byteCount;
                        _sw.Restart();
                        return;
                    }

                    double expected = (double)_bytesInCurrentWindow / GlobalMaxBytesPerSecond;
                    if (expected > elapsed)
                    {
                        int delayMs = (int)((expected - elapsed) * 1000);
                        if (delayMs > 0)
                        {
                            System.Threading.Thread.Sleep(Math.Min(delayMs, 15));
                        }
                    }
                }
            }

            public static async Task ThrottleAsync(int byteCount, System.Threading.CancellationToken ct = default)
            {
                if (byteCount <= 0) return;
                int delayMs = 0;
                lock (_sync)
                {
                    _bytesInCurrentWindow += byteCount;
                    double elapsed = _sw.Elapsed.TotalSeconds;
                    if (elapsed >= 0.5)
                    {
                        _bytesInCurrentWindow = byteCount;
                        _sw.Restart();
                        return;
                    }

                    double expected = (double)_bytesInCurrentWindow / GlobalMaxBytesPerSecond;
                    if (expected > elapsed)
                    {
                        delayMs = Math.Min((int)((expected - elapsed) * 1000), 15);
                    }
                }

                if (delayMs > 0)
                {
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                }
            }
        }

        private sealed class PacedCacheStream : Stream
        {
            private readonly Stream _inner;
            private readonly long _length;
            private long _remaining;
            private long _bytesReadTotal;
            private readonly System.Diagnostics.Stopwatch _stopwatch;
            private const int StreamMaxBytesPerSecond = 16 * 1024 * 1024; // ~16 MB/s per-stream rate

            public PacedCacheStream(Stream inner, long length = -1)
            {
                _inner = inner;
                _remaining = length >= 0 ? length : (inner.CanSeek ? inner.Length - inner.Position : long.MaxValue);
                _length = length >= 0 ? length : (_inner.CanSeek ? _inner.Length : 0);
                _stopwatch = System.Diagnostics.Stopwatch.StartNew();
            }

            public override bool CanRead => _inner.CanRead;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _length > 0 ? _length : (_inner.CanSeek ? _inner.Length : 0);
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => _inner.Flush();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_remaining <= 0) return 0;
                int toRead = (int)Math.Min(count, _remaining);
                Pace(toRead);

                int read = _inner.Read(buffer, offset, toRead);
                if (read > 0)
                {
                    _remaining -= read;
                    _bytesReadTotal += read;
                    DiskCacheRateLimiter.Throttle(read);
                }
                return read;
            }

            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, System.Threading.CancellationToken cancellationToken)
            {
                if (_remaining <= 0) return 0;
                int toRead = (int)Math.Min(count, _remaining);
                await PaceAsync(toRead, cancellationToken).ConfigureAwait(false);

                int read = await _inner.ReadAsync(buffer, offset, toRead, cancellationToken).ConfigureAwait(false);
                if (read > 0)
                {
                    _remaining -= read;
                    _bytesReadTotal += read;
                    await DiskCacheRateLimiter.ThrottleAsync(read, cancellationToken).ConfigureAwait(false);
                }
                return read;
            }

            private void Pace(int byteCount)
            {
                double elapsedSeconds = _stopwatch.Elapsed.TotalSeconds;
                if (elapsedSeconds <= 0.001) elapsedSeconds = 0.001;

                double expectedSeconds = (double)(_bytesReadTotal + byteCount) / StreamMaxBytesPerSecond;
                if (expectedSeconds > elapsedSeconds)
                {
                    int sleepMs = (int)((expectedSeconds - elapsedSeconds) * 1000);
                    if (sleepMs > 0)
                    {
                        System.Threading.Thread.Sleep(Math.Min(sleepMs, 15));
                    }
                }
            }

            private async Task PaceAsync(int byteCount, System.Threading.CancellationToken cancellationToken)
            {
                double elapsedSeconds = _stopwatch.Elapsed.TotalSeconds;
                if (elapsedSeconds <= 0.001) elapsedSeconds = 0.001;

                double expectedSeconds = (double)(_bytesReadTotal + byteCount) / StreamMaxBytesPerSecond;
                if (expectedSeconds > elapsedSeconds)
                {
                    int delayMs = (int)((expectedSeconds - elapsedSeconds) * 1000);
                    if (delayMs > 0)
                    {
                        await Task.Delay(Math.Min(delayMs, 15), cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _inner.Dispose();
                }
                base.Dispose(disposing);
            }
        }


        private void BtnBrowserSettings_Click(object? sender, RoutedEventArgs e)
        {
            OpenSettingsTab();
        }

        private async void BtnClearSiteData_Click(object? sender, RoutedEventArgs e)
        {
            var browser = GetCurrentBrowser();
            if (browser == null || browser.Source == null) return;
            string host = browser.Source.Host;
            if (string.IsNullOrEmpty(host)) return;
            if (CustomMessageBox.Show($"Clear all cached data and cookies for {host}?", "Clear Site Data", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                try
                {
                    DeleteDiskCacheForHost(host);
                }
                catch { }
                try
                {
                    var cookieManager = browser.CoreWebView2.CookieManager;
                    var cookies = await cookieManager.GetCookiesAsync(browser.Source.ToString());
                    foreach (var cookie in cookies) { cookieManager.DeleteCookie(cookie); }
                }
                catch { }
                try
                {
                    await ClearCurrentSiteClientStorageAsync(browser);
                }
                catch { }
                CustomMessageBox.Show($"Data for {host} has been cleared.", "Success");
                browser.Reload();
            }
        }

        private void DeleteDiskCacheForHost(string host)
        {
            string sanitizedHost = SanitizeHostForCache(host);
            string targetDir = Path.Combine(_permanentCacheFolder, sanitizedHost);
            if (Directory.Exists(targetDir))
            {
                SafeDeleteDirectoryRecursive(targetDir);
                try
                {
                    if (Directory.Exists(targetDir) && !Directory.EnumerateFileSystemEntries(targetDir).Any())
                        Directory.Delete(targetDir, false);
                }
                catch { }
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
                        // File locked by Chromium or another process (e.g. data_0); continue deleting others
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

        private async Task ClearCurrentSiteClientStorageAsync(WebView2 browser)
        {
            if (browser.CoreWebView2 == null) return;
            string script = """
(async () => {
  try { localStorage.clear(); } catch {}
  try { sessionStorage.clear(); } catch {}
  try {
    if (window.caches && caches.keys) {
      const keys = await caches.keys();
      await Promise.all(keys.map(k => caches.delete(k)));
    }
  } catch {}
  try {
    if (indexedDB && indexedDB.databases) {
      const dbs = await indexedDB.databases();
      await Promise.all(dbs.filter(db => db && db.name).map(db => new Promise(resolve => {
        const req = indexedDB.deleteDatabase(db.name);
        req.onsuccess = req.onerror = req.onblocked = () => resolve();
      })));
    }
  } catch {}
})();
""";
            await browser.CoreWebView2.ExecuteScriptAsync(script);
        }
    }
}
