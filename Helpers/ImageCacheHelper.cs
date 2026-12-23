using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace DoubleShoter.Helpers
{
    public static class ImageCacheHelper
    {
        private static readonly HttpClient _httpClient;
        private static readonly ConcurrentDictionary<string, BitmapImage> _ramCache = new();
        private static readonly ConcurrentDictionary<string, bool> _activeDownloads = new();

        static ImageCacheHelper()
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5,
                AutomaticDecompression = System.Net.DecompressionMethods.All
            };

            _httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(15)
            };
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36");
            _httpClient.DefaultRequestHeaders.Add("Accept", "image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8");
        }

        public static string OptimizeUrl(string url, int targetWidth = 200)
        {
            if (string.IsNullOrWhiteSpace(url)) return url;
            if (url.Contains("images.unsplash.com", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    int qIndex = url.IndexOf('?');
                    string baseUrl = qIndex > 0 ? url.Substring(0, qIndex) : url;
                    return $"{baseUrl}?q=70&w={targetWidth}&auto=format&fit=crop";
                }
                catch { }
            }
            return url;
        }

        public static string GetDiskCachePath(string url)
        {
            using var md5 = MD5.Create();
            var hashBytes = md5.ComputeHash(Encoding.UTF8.GetBytes(url));
            string hexHash = BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();
            return Path.Combine(AppPaths.ImagesPath, $"web_{hexHash}.jpg");
        }

        public static string? ResolveLocalFilePath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;

            string cleanPath = path.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

            // 1. Direct file check
            if (File.Exists(cleanPath)) return cleanPath;

            try
            {
                // 2. Relative to AppDataFolder
                string inAppData = Path.Combine(AppPaths.AppDataFolder, cleanPath);
                if (File.Exists(inAppData)) return inAppData;

                // 3. Relative to ImagesPath (%localappdata%\DoubleShoter\Images)
                string inImages = Path.Combine(AppPaths.ImagesPath, cleanPath);
                if (File.Exists(inImages)) return inImages;

                // 4. Relative to Application Base Directory (e.g. C:\Program Files\DoubleShoter\)
                string inBase = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, cleanPath);
                if (File.Exists(inBase)) return inBase;

                // 5. Relative to Application Base Directory\Images
                string inBaseImages = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Images", cleanPath);
                if (File.Exists(inBaseImages)) return inBaseImages;

                // 6. Search by Filename only across all known storage directories
                string fileNameOnly = Path.GetFileName(cleanPath);
                if (!string.IsNullOrEmpty(fileNameOnly))
                {
                    string byImages = Path.Combine(AppPaths.ImagesPath, fileNameOnly);
                    if (File.Exists(byImages)) return byImages;

                    string byAppData = Path.Combine(AppPaths.AppDataFolder, fileNameOnly);
                    if (File.Exists(byAppData)) return byAppData;

                    string byBaseImages = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Images", fileNameOnly);
                    if (File.Exists(byBaseImages)) return byBaseImages;

                    string byBase = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, fileNameOnly);
                    if (File.Exists(byBase)) return byBase;
                }
            }
            catch { }

            return null;
        }

        public static BitmapImage? GetImage(string? path, int decodeWidth = 160)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;

            string cacheKey = $"{path.Trim()}_{decodeWidth}";
            if (_ramCache.TryGetValue(cacheKey, out var cachedBmp))
            {
                return cachedBmp;
            }

            try
            {
                // 1. Pack URI or Application Resource (e.g. pack://application:,,,/maine logo.png or /maine logo.png)
                if (path.StartsWith("pack://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var uri = path.StartsWith("pack://", StringComparison.OrdinalIgnoreCase) 
                            ? new Uri(path, UriKind.Absolute)
                            : new Uri($"pack://application:,,,/{path.TrimStart('/')}", UriKind.Absolute);
                        
                        var resBmp = new BitmapImage();
                        resBmp.BeginInit();
                        resBmp.UriSource = uri;
                        if (decodeWidth > 0) resBmp.DecodePixelWidth = decodeWidth;
                        resBmp.CacheOption = BitmapCacheOption.OnLoad;
                        resBmp.EndInit();
                        if (resBmp.CanFreeze) resBmp.Freeze();
                        _ramCache[cacheKey] = resBmp;
                        return resBmp;
                    }
                    catch { }
                }

                // 2. Local disk file (with robust multi-tier path resolution)
                if (!path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                    !path.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    string? resolvedPath = ResolveLocalFilePath(path);
                    if (resolvedPath != null)
                    {
                        var bmp = LoadFromDisk(resolvedPath, decodeWidth);
                        if (bmp != null)
                        {
                            _ramCache[cacheKey] = bmp;
                            return bmp;
                        }
                    }
                }

                // 3. Web URL
                if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    string diskPath = GetDiskCachePath(path);
                    if (File.Exists(diskPath))
                    {
                        var bmp = LoadFromDisk(diskPath, decodeWidth);
                        if (bmp != null)
                        {
                            _ramCache[cacheKey] = bmp;
                            return bmp;
                        }
                        else
                        {
                            // If disk cache file was corrupted, remove it so it re-downloads cleanly
                            try { File.Delete(diskPath); } catch { }
                        }
                    }

                    // Background download to disk
                    _ = DownloadAndCacheAsync(path);

                    // Fallback to WPF background load with freeze
                    try
                    {
                        string optimized = OptimizeUrl(path, decodeWidth);
                        var webBmp = new BitmapImage();
                        webBmp.BeginInit();
                        webBmp.UriSource = new Uri(optimized, UriKind.Absolute);
                        if (decodeWidth > 0) webBmp.DecodePixelWidth = decodeWidth;
                        webBmp.CacheOption = BitmapCacheOption.OnLoad;
                        webBmp.EndInit();
                        if (webBmp.CanFreeze) webBmp.Freeze();
                        return webBmp;
                    }
                    catch
                    {
                        return null;
                    }
                }
            }
            catch
            {
                // Ignore decoding errors
            }

            return null;
        }

        private static BitmapImage? LoadFromDisk(string filePath, int decodeWidth)
        {
            try
            {
                byte[] fileBytes = File.ReadAllBytes(filePath);
                if (fileBytes == null || fileBytes.Length == 0) return null;

                using var stream = new MemoryStream(fileBytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = stream;
                if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.None;
                bmp.EndInit();
                if (bmp.CanFreeze) bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        public static async Task DownloadAndCacheAsync(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            if (!_activeDownloads.TryAdd(url, true)) return;

            try
            {
                string diskPath = GetDiskCachePath(url);
                if (File.Exists(diskPath)) return;

                AppPaths.EnsureDirectoriesCreated();

                string fetchUrl = OptimizeUrl(url, 240);
                using var response = await _httpClient.GetAsync(fetchUrl, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    var data = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (data != null && data.Length > 0)
                    {
                        string tempFile = $"{diskPath}.{Guid.NewGuid():N}.tmp";
                        await File.WriteAllBytesAsync(tempFile, data).ConfigureAwait(false);
                        File.Move(tempFile, diskPath, true);
                    }
                }
                if (_ramCache.Count > 250)
                {
                    _ramCache.Clear();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to cache image {url}: {ex.Message}");
            }
            finally
            {
                _activeDownloads.TryRemove(url, out _);
            }
        }

        public static void PreloadImages(IEnumerable<string?> urls)
        {
            Task.Run(async () =>
            {
                var tasks = new List<Task>();
                foreach (var url in urls)
                {
                    if (string.IsNullOrWhiteSpace(url)) continue;
                    if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        string diskPath = GetDiskCachePath(url);
                        if (!File.Exists(diskPath))
                        {
                            tasks.Add(DownloadAndCacheAsync(url));
                            if (tasks.Count >= 10)
                            {
                                await Task.WhenAny(tasks);
                                tasks.RemoveAll(t => t.IsCompleted);
                            }
                        }
                    }
                }
                await Task.WhenAll(tasks);
            });
        }
    }
}
