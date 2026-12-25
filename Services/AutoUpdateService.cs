using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using DoubleShoter.DataAccess;
using DoubleShoter.Helpers;
using Microsoft.Data.Sqlite;

namespace DoubleShoter.Services
{
    public sealed record UpdateReleaseInfo(
        string Version,
        string DownloadUrl,
        string Sha256,
        string ReleaseNotes,
        DateTimeOffset? PublishedAt = null,
        long SizeBytes = 0);

    public sealed record UpdateCheckResult(
        bool Success,
        bool IsUpdateAvailable,
        string CurrentVersion,
        UpdateReleaseInfo? ReleaseInfo,
        string? ErrorMessage = null);

    /// <summary>
    /// Hardened Over-The-Air (OTA) Auto-Updater backed by GitHub Releases.
    /// Security guarantees:
    /// 1. HTTPS-only strict allowlist (github.com/zaidwork/roma-pos-club + official GitHub release CDN hosts) validated before and after redirects.
    /// 2. Mandatory fail-closed SHA-256 verification (constant-time) before executing any installer.
    /// 3. Mandatory WAL-safe SQLite Online Backup before closing the POS for silent upgrade.
    /// </summary>
    public sealed class AutoUpdateService
    {
        public const string GitHubOwner = "zaidwork";
        public const string GitHubRepo = "roma-pos-club";
        public const string LatestManifestUrl = "https://github.com/zaidwork/roma-pos-club/releases/latest/download/latest.json";
        public const string GitHubApiLatestUrl = "https://api.github.com/repos/zaidwork/roma-pos-club/releases/latest";

        private const long MaxInstallerSizeBytes = 512L * 1024L * 1024L; // 512 MB hard cap

        private static readonly Regex Sha256LineRegex = new(@"\b([0-9a-fA-F]{64})\b", RegexOptions.Compiled);

        private static readonly HttpClient MetadataHttpClient = CreateHttpClient(TimeSpan.FromSeconds(20));
        private static readonly HttpClient DownloadHttpClient = CreateHttpClient(TimeSpan.FromMinutes(15));

        public static AutoUpdateService Instance { get; } = new AutoUpdateService();

        private AutoUpdateService() { }

        private static HttpClient CreateHttpClient(TimeSpan timeout)
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5
            };

            var client = new HttpClient(handler)
            {
                Timeout = timeout
            };
            client.DefaultRequestHeaders.UserAgent.Clear();
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"RomaCafePOS/{GetCurrentVersion()}");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return client;
        }

        public static string GetCurrentVersion()
        {
            var v = typeof(AutoUpdateService).Assembly.GetName().Version;
            if (v == null) return "3.1.0";
            int major = Math.Max(0, v.Major);
            int minor = Math.Max(0, v.Minor);
            int build = Math.Max(0, v.Build);
            return $"{major}.{minor}.{build}";
        }

        public static bool TryNormalizeVersion(string? raw, out Version normalized)
        {
            normalized = new Version(0, 0, 0, 0);
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string trimmed = raw.Trim();
            if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[1..];
            }

            string[] parts = trimmed.Split('.');
            if (parts.Length < 2 || parts.Length > 4) return false;

            int[] nums = new int[4];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int val) || val < 0)
                {
                    return false;
                }
                nums[i] = val;
            }

            normalized = new Version(nums[0], nums[1], nums[2], nums[3]);
            return true;
        }

        public static bool IsNewerVersion(string? currentVersion, string? remoteVersion)
        {
            if (!TryNormalizeVersion(currentVersion, out var current)) return false;
            if (!TryNormalizeVersion(remoteVersion, out var remote)) return false;
            return remote > current;
        }

        public static bool ShouldPromptStartupUpdate(UpdateCheckResult? result, string? dismissedVersion)
        {
            if (result == null || !result.Success || !result.IsUpdateAvailable || result.ReleaseInfo == null)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(dismissedVersion) &&
                string.Equals(result.ReleaseInfo.Version.Trim(), dismissedVersion.Trim().TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        public static bool IsTrustedDownloadUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri)) return false;

            if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
            if (!uri.IsDefaultPort) return false;

            string path = uri.AbsolutePath ?? string.Empty;
            if (path.Contains("..", StringComparison.Ordinal) || path.Contains('\\')) return false;

            string host = uri.Host;
            if (host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            {
                string expectedPrefix = $"/{GitHubOwner}/{GitHubRepo}/releases/download/";
                return path.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase)
                       && path.Length > expectedPrefix.Length;
            }

            if (host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
            {
                return path.StartsWith("/", StringComparison.Ordinal) && path.Length > 1;
            }

            return false;
        }

        public static bool IsValidSha256Hex(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return false;
            string s = hex.Trim();
            if (s.Length != 64) return false;
            foreach (char c in s)
            {
                bool isHex = (c >= '0' && c <= '9') ||
                             (c >= 'a' && c <= 'f') ||
                             (c >= 'A' && c <= 'F');
                if (!isHex) return false;
            }
            return true;
        }

        public static bool VerifyFileSha256(string filePath, string expectedSha256)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;
            if (!IsValidSha256Hex(expectedSha256)) return false;

            try
            {
                byte[] expectedBytes = Convert.FromHexString(expectedSha256.Trim());
                using var fs = File.OpenRead(filePath);
                byte[] actualBytes = SHA256.HashData(fs);
                return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
            }
            catch
            {
                return false;
            }
        }

        public static UpdateReleaseInfo? ParseLatestManifestJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;

            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;

                string? version = GetStringIgnoreCase(root, "version");
                string? downloadUrl = GetStringIgnoreCase(root, "downloadUrl");
                string? sha256 = GetStringIgnoreCase(root, "sha256");
                string releaseNotes = GetStringIgnoreCase(root, "releaseNotes") ?? string.Empty;
                string? publishedRaw = GetStringIgnoreCase(root, "publishedAt");
                long sizeBytes = GetInt64IgnoreCase(root, "sizeBytes");

                if (!TryNormalizeVersion(version, out _)) return null;
                if (!IsTrustedDownloadUrl(downloadUrl)) return null;
                if (!IsValidSha256Hex(sha256)) return null;

                string cleanVersion = version!.Trim();
                if (cleanVersion.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                {
                    cleanVersion = cleanVersion[1..];
                }

                DateTimeOffset? publishedAt = null;
                if (!string.IsNullOrWhiteSpace(publishedRaw) &&
                    DateTimeOffset.TryParse(publishedRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedDate))
                {
                    publishedAt = parsedDate;
                }

                return new UpdateReleaseInfo(
                    Version: cleanVersion,
                    DownloadUrl: downloadUrl!.Trim(),
                    Sha256: sha256!.Trim().ToLowerInvariant(),
                    ReleaseNotes: releaseNotes.Trim(),
                    PublishedAt: publishedAt,
                    SizeBytes: Math.Max(0, sizeBytes));
            }
            catch
            {
                return null;
            }
        }

        public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
        {
            string currentVersion = GetCurrentVersion();

            try
            {
                // Primary path: direct public latest.json asset (zero GitHub REST API rate limits!)
                UpdateReleaseInfo? release = await FetchManifestDirectAsync(ct).ConfigureAwait(false);

                // Fallback path: GitHub Releases REST API (if latest.json wasn't attached)
                if (release == null)
                {
                    release = await FetchLatestFromGitHubApiAsync(ct).ConfigureAwait(false);
                }

                if (release == null)
                {
                    return new UpdateCheckResult(
                        Success: false,
                        IsUpdateAvailable: false,
                        CurrentVersion: currentVersion,
                        ReleaseInfo: null,
                        ErrorMessage: "لم يتم العثور على إصدار منشور حالياً على خادم التحديثات.");
                }

                bool isNewer = IsNewerVersion(currentVersion, release.Version);
                return new UpdateCheckResult(
                    Success: true,
                    IsUpdateAvailable: isNewer,
                    CurrentVersion: currentVersion,
                    ReleaseInfo: release,
                    ErrorMessage: null);
            }
            catch (OperationCanceledException)
            {
                return new UpdateCheckResult(false, false, currentVersion, null, "تم إلغاء عملية البحث عن التحديثات.");
            }
            catch (HttpRequestException ex)
            {
                return new UpdateCheckResult(false, false, currentVersion, null, $"تعذر الاتصال بخادم التحديثات (تحقق من الإنترنت): {ex.Message}");
            }
            catch (Exception ex)
            {
                return new UpdateCheckResult(false, false, currentVersion, null, $"حدث خطأ أثناء فحص التحديثات: {ex.Message}");
            }
        }

        private static async Task<UpdateReleaseInfo?> FetchManifestDirectAsync(CancellationToken ct)
        {
            string freshUrl = $"{LatestManifestUrl}?t={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
            using var req = new HttpRequestMessage(HttpMethod.Get, freshUrl);
            req.Headers.CacheControl = new CacheControlHeaderValue
            {
                NoCache = true,
                NoStore = true,
                MaxAge = TimeSpan.Zero
            };
            req.Headers.Pragma.ParseAdd("no-cache");

            using var resp = await MetadataHttpClient.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            string? finalUrl = resp.RequestMessage?.RequestUri?.AbsoluteUri;
            if (!string.IsNullOrEmpty(finalUrl) && !IsTrustedDownloadUrl(finalUrl))
            {
                return null;
            }

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseLatestManifestJson(json);
        }

        private static async Task<UpdateReleaseInfo?> FetchLatestFromGitHubApiAsync(CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, GitHubApiLatestUrl);
            req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            req.Headers.Accept.Clear();
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var resp = await MetadataHttpClient.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string? tagName = GetStringIgnoreCase(root, "tag_name");
            string body = GetStringIgnoreCase(root, "body") ?? string.Empty;
            string? publishedRaw = GetStringIgnoreCase(root, "published_at");

            if (!TryNormalizeVersion(tagName, out _)) return null;

            string? exeUrl = null;
            long exeSize = 0;
            string? sha256AssetUrl = null;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = GetStringIgnoreCase(asset, "name") ?? string.Empty;
                    string url = GetStringIgnoreCase(asset, "browser_download_url") ?? string.Empty;
                    long size = GetInt64IgnoreCase(asset, "size");

                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && IsTrustedDownloadUrl(url))
                    {
                        if (exeUrl == null)
                        {
                            exeUrl = url;
                            exeSize = size;
                        }
                    }
                    else if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase) && IsTrustedDownloadUrl(url))
                    {
                        sha256AssetUrl ??= url;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(exeUrl)) return null;

            string? sha256 = null;
            if (!string.IsNullOrWhiteSpace(sha256AssetUrl))
            {
                using var shaReq = new HttpRequestMessage(HttpMethod.Get, sha256AssetUrl);
                using var shaResp = await MetadataHttpClient.SendAsync(shaReq, ct).ConfigureAwait(false);
                if (shaResp.IsSuccessStatusCode)
                {
                    string? finalShaUrl = shaResp.RequestMessage?.RequestUri?.AbsoluteUri;
                    if (string.IsNullOrEmpty(finalShaUrl) || IsTrustedDownloadUrl(finalShaUrl))
                    {
                        string shaContent = await shaResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        var match = Sha256LineRegex.Match(shaContent);
                        if (match.Success) sha256 = match.Groups[1].Value;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(sha256))
            {
                var bodyMatch = Sha256LineRegex.Match(body);
                if (bodyMatch.Success) sha256 = bodyMatch.Groups[1].Value;
            }

            // Fail-closed: refuse updates without a verified SHA-256 checksum
            if (!IsValidSha256Hex(sha256)) return null;

            string cleanVersion = tagName!.Trim();
            if (cleanVersion.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                cleanVersion = cleanVersion[1..];
            }

            DateTimeOffset? publishedAt = null;
            if (!string.IsNullOrWhiteSpace(publishedRaw) &&
                DateTimeOffset.TryParse(publishedRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedDate))
            {
                publishedAt = parsedDate;
            }

            return new UpdateReleaseInfo(
                Version: cleanVersion,
                DownloadUrl: exeUrl,
                Sha256: sha256!.ToLowerInvariant(),
                ReleaseNotes: body.Trim(),
                PublishedAt: publishedAt,
                SizeBytes: exeSize);
        }

        public static string GetUpdatesDirectory()
        {
            string dir = Path.Combine(AppPaths.AppDataFolder, "Updates");
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            return dir;
        }

        public async Task<string> DownloadAndVerifyUpdateAsync(
            UpdateReleaseInfo release,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            if (release == null) throw new ArgumentNullException(nameof(release));
            if (!IsTrustedDownloadUrl(release.DownloadUrl))
            {
                throw new InvalidOperationException("تم رفض رابط التحديث لأنه من مصدر غير موثوق.");
            }
            if (!IsValidSha256Hex(release.Sha256))
            {
                throw new InvalidOperationException("بيانات التوقيع الأمني (SHA-256) غير صالحة.");
            }

            string updatesDir = GetUpdatesDirectory();
            string safeVer = new string(release.Version.Where(c => char.IsDigit(c) || c == '.').ToArray());
            if (string.IsNullOrWhiteSpace(safeVer)) safeVer = "latest";

            string finalPath = Path.Combine(updatesDir, $"Roma_Cafe_Setup_v{safeVer}.exe");
            string tempPath = finalPath + ".tmp";

            // Reuse previously downloaded verified installer if already intact on disk
            if (File.Exists(finalPath) && VerifyFileSha256(finalPath, release.Sha256))
            {
                progress?.Report(100.0);
                return finalPath;
            }

            // Clean old cached installers to preserve cashier disk space
            CleanupOldInstallers(updatesDir, finalPath);

            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);

                using var request = new HttpRequestMessage(HttpMethod.Get, release.DownloadUrl);
                using var response = await DownloadHttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                string? finalUri = response.RequestMessage?.RequestUri?.AbsoluteUri;
                if (!string.IsNullOrEmpty(finalUri) && !IsTrustedDownloadUrl(finalUri))
                {
                    throw new InvalidOperationException("تم رفض إعادة التوجيه إلى مصدر غير موثوق أثناء تنزيل التحديث.");
                }

                long? contentLength = response.Content.Headers.ContentLength;
                if (contentLength.HasValue && contentLength.Value > MaxInstallerSizeBytes)
                {
                    throw new InvalidOperationException("حجم ملف التحديث يتجاوز الحد الآمن المسموح به.");
                }

                long totalExpected = contentLength ?? (release.SizeBytes > 0 ? release.SizeBytes : 0);

                await using (var remoteStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var localStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    byte[] buffer = new byte[81920];
                    long totalRead = 0;
                    int read;
                    while ((read = await remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                    {
                        totalRead += read;
                        if (totalRead > MaxInstallerSizeBytes)
                        {
                            throw new InvalidOperationException("تجاوز التنزيل الحجم الأقصى المسموح به.");
                        }

                        await localStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

                        if (totalExpected > 0)
                        {
                            double pct = Math.Min(99.0, (double)totalRead * 100.0 / totalExpected);
                            progress?.Report(pct);
                        }
                    }

                    await localStream.FlushAsync(ct).ConfigureAwait(false);
                }

                // Mandatory fail-closed cryptographic integrity verification
                if (!VerifyFileSha256(tempPath, release.Sha256))
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    throw new InvalidOperationException("فشل التحقق من بصمة الأمان (SHA-256). تم حذف الملف لحماية بيانات النظام.");
                }

                File.Move(tempPath, finalPath, overwrite: true);
                progress?.Report(100.0);
                return finalPath;
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }

        /// <summary>
        /// Takes a mandatory WAL-safe SQLite backup, stops cloud sync, releases DB pools and
        /// single-instance mutex, then launches the verified Inno Setup installer in silent upgrade mode.
        /// Caller should invoke Application.Current.Shutdown() immediately after this returns true.
        /// </summary>
        public bool BackupAndLaunchInstaller(string verifiedInstallerPath, string targetVersion)
        {
            if (string.IsNullOrWhiteSpace(verifiedInstallerPath) || !File.Exists(verifiedInstallerPath))
            {
                throw new FileNotFoundException("ملف التحديث غير موجود على الجهاز.", verifiedInstallerPath);
            }

            // Ensure path is strictly inside the trusted Updates directory
            string updatesRoot = Path.GetFullPath(GetUpdatesDirectory())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullInstallerPath = Path.GetFullPath(verifiedInstallerPath);
            if (!fullInstallerPath.StartsWith(updatesRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("مسار ملف التحديث خارج المجلد الآمن المعتمد.");
            }

            // 1. Mandatory immediate WAL-safe backup of roma_cafe.db before upgrade
            DatabaseHelper.CreatePreUpdateBackup(targetVersion);

            // 2. Gracefully stop background cloud sync & flush SQLite connections
            try { SupabaseSyncService.Instance.Stop(); } catch { }
            try { SqliteConnection.ClearAllPools(); } catch { }

            // 3. Release single-instance mutex BEFORE starting Inno Setup so /SILENT never aborts on AppMutex
            try
            {
                if (Application.Current is App app)
                {
                    app.ReleaseSingleInstanceMutexForUpdate();
                }
            }
            catch { }

            // 4. Launch verified Inno Setup installer in silent auto-relaunch mode.
            // If Process.Start fails (e.g., cancelled UAC / AV block), immediately RESTORE sync & mutex!
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fullInstallerPath,
                    Arguments = "/SILENT /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /SUPPRESSMSGBOXES /SP-",
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(fullInstallerPath) ?? updatesRoot
                };

                var proc = Process.Start(psi);
                if (proc == null)
                {
                    throw new InvalidOperationException("تعذر بدء عملية مثبّت التحديث.");
                }
                return true;
            }
            catch
            {
                try
                {
                    if (Application.Current is App app)
                    {
                        app.ReacquireSingleInstanceMutex();
                    }
                }
                catch { }
                try { SupabaseSyncService.Instance.Start(); } catch { }
                throw;
            }
        }

        public static void CleanupCachedInstallersOnStartup()
        {
            try
            {
                string dir = Path.Combine(AppPaths.AppDataFolder, "Updates");
                if (!Directory.Exists(dir)) return;
                foreach (string file in Directory.GetFiles(dir, "*.exe").Concat(Directory.GetFiles(dir, "*.tmp")))
                {
                    try { File.Delete(file); } catch { }
                }
            }
            catch { }
        }

        private static void CleanupOldInstallers(string updatesDir, string keepPath)
        {
            try
            {
                foreach (string file in Directory.GetFiles(updatesDir, "*.exe"))
                {
                    if (!string.Equals(file, keepPath, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
                foreach (string tmp in Directory.GetFiles(updatesDir, "*.tmp"))
                {
                    try { File.Delete(tmp); } catch { }
                }
            }
            catch { }
        }

        private static string? GetStringIgnoreCase(JsonElement obj, string propName)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (prop.Name.Equals(propName, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                {
                    return prop.Value.GetString();
                }
            }
            return null;
        }

        private static long GetInt64IgnoreCase(JsonElement obj, string propName)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (prop.Name.Equals(propName, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Number)
                {
                    if (prop.Value.TryGetInt64(out long val)) return val;
                }
            }
            return 0;
        }
    }
}
