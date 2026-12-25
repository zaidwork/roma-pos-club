using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DoubleShoter.DataAccess;
using DoubleShoter.Helpers;

namespace DoubleShoter.Services
{
    /// <summary>
    /// Zero-Trust Unified Multi-PC Cloud Sync Engine (via authenticated roma-pos-api Edge Function).
    /// Synchronizes all POS business domains across multiple PCs in real time while
    /// keeping local POS user PINs 100% isolated per device and locking down Supabase RLS from public browsers.
    /// </summary>
    public partial class SupabaseSyncService
    {
        private static readonly Lazy<SupabaseSyncService> LazyInstance = new(() => new SupabaseSyncService());
        public static SupabaseSyncService Instance => LazyInstance.Value;

        private readonly HttpClient _http;
        private CancellationTokenSource? _cts;
        private volatile bool _isRunning = false;

        private bool _isConnected = false;
        public bool IsConnected
        {
            get => _isConnected;
            private set
            {
                if (_isConnected != value)
                {
                    _isConnected = value;
                    ConnectionStatusChanged?.Invoke(_isConnected);
                }
            }
        }

        public event Action<bool>? ConnectionStatusChanged;

        private SupabaseSyncService()
        {
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                EnableMultipleHttp2Connections = true
            };
            _http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(12)
            };
        }

        public void Start()
        {
            if (_isRunning) return;
            _isRunning = true;
            _cts = new CancellationTokenSource();
            DatabaseHelper.LocalDomainMutated -= OnLocalDomainMutated;
            DatabaseHelper.LocalDomainMutated += OnLocalDomainMutated;
            _ = Task.Run(() => BackgroundSyncLoop(_cts.Token));
        }

        public void Stop()
        {
            _isRunning = false;
            DatabaseHelper.LocalDomainMutated -= OnLocalDomainMutated;
            try { _cts?.Cancel(); } catch { }
            lock (_debounceLock)
            {
                try { _debouncePushCts?.Cancel(); } catch { }
            }
            IsConnected = false;
        }

        /// <summary>
        /// Computes the idle cloud sync polling interval so multi-PC sync stays responsive (15s pull,
        /// while local mutations still push immediately in 450ms) and comfortably fits inside Supabase's
        /// 500,000 monthly free Edge Function quota even across 2 PCs running 16h/day, with smooth
        /// exponential backoff up to 60s when offline.
        /// </summary>
        public static int ComputeNextIdleSyncDelayMs(int consecutiveFailures)
        {
            const int BaseIdleDelayMs = 15_000;
            const int MaxBackoffDelayMs = 60_000;

            if (consecutiveFailures <= 0) return BaseIdleDelayMs;
            int shift = Math.Min(consecutiveFailures, 3);
            int delay = BaseIdleDelayMs << shift;
            return Math.Min(delay, MaxBackoffDelayMs);
        }

        private async Task BackgroundSyncLoop(CancellationToken ct)
        {
            int consecutiveFailures = 0;
            try
            {
                await Task.Delay(800, ct).ConfigureAwait(false);

                // Pull-first unified multi-PC cloud sync + warm up 0ms ROMA Club laser-scan cache!
                if (IsConfigured())
                {
                    IsConnected = await SyncAllDomainsCycleAsync(ct).ConfigureAwait(false);
                    consecutiveFailures = IsConnected ? 0 : 1;

                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await LoyaltyService.Instance.WarmCacheAsync(ct).ConfigureAwait(false);
                            await LoyaltyService.Instance.RunAutomatedRemindersAsync(sendInactivityReminders: false, ct).ConfigureAwait(false);
                        }
                        catch { }
                    }, ct);
                }

                while (!ct.IsCancellationRequested && _isRunning)
                {
                    try
                    {
                        if (IsConfigured())
                        {
                            IsConnected = await SyncAllDomainsCycleAsync(ct).ConfigureAwait(false);
                            consecutiveFailures = IsConnected ? 0 : Math.Min(consecutiveFailures + 1, 10);
                            if (IsConnected)
                            {
                                _ = LoyaltyService.Instance.ProcessPendingAwardsQueueAsync(ct);
                            }
                        }
                        else
                        {
                            IsConnected = false;
                            consecutiveFailures = Math.Min(consecutiveFailures + 1, 10);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        IsConnected = false;
                        consecutiveFailures = Math.Min(consecutiveFailures + 1, 10);
                        System.Diagnostics.Debug.WriteLine($"BackgroundSyncLoop cycle error: {ex.Message}");
                    }

                    await Task.Delay(ComputeNextIdleSyncDelayMs(consecutiveFailures), ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown
            }
        }

        private bool IsConfigured()
        {
            var settings = SettingsHelper.Current;
            var url = settings.SupabaseUrl;
            var key = settings.SupabaseAnonKey;
            return settings.AutoCloudSync &&
                   !string.IsNullOrWhiteSpace(url) &&
                   !string.IsNullOrWhiteSpace(key) &&
                   !url.Contains("YOUR-PROJECT", StringComparison.OrdinalIgnoreCase) &&
                   SettingsHelper.HasPosApiSecret();
        }

        private HttpRequestMessage CreatePosGatewayRequest(object body)
        {
            var settings = SettingsHelper.Current;
            var url = settings.SupabaseUrl.TrimEnd('/') + "/functions/v1/roma-pos-api";
            var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Add("apikey", settings.SupabaseAnonKey);
            req.Headers.Add("Authorization", "Bearer " + settings.SupabaseAnonKey);
            req.Headers.Add("x-roma-pos-secret", SettingsHelper.GetPosApiSecret());

            string json = JsonSerializer.Serialize(body);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return req;
        }
    }
}
