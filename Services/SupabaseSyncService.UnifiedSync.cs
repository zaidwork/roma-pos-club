using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using DoubleShoter.DataAccess;

namespace DoubleShoter.Services
{
    public enum CloudSyncAction
    {
        NoOp,
        Pull,
        Push,
        BootstrapPush,
        MergeAndPush
    }

    public partial class SupabaseSyncService
    {
        private readonly SemaphoreSlim _domainSyncLock = new(1, 1);
        private CancellationTokenSource? _debouncePushCts;
        private readonly object _debounceLock = new();

        public event Action<IReadOnlyCollection<string>>? CloudDomainsUpdated;

        /// <summary>
        /// Pure, deterministic sync state machine protecting cloud data from fresh/empty PCs
        /// while seamlessly bootstrapping the shop's main PC and merging offline conflicts.
        /// </summary>
        public static CloudSyncAction DetermineSyncAction(
            long localRev,
            bool isLocalDirty,
            bool hasLocalBusinessData,
            long cloudRev,
            string? cloudDeviceId,
            string myDeviceId)
        {
            bool isRemoteAdvance = cloudRev > localRev &&
                !string.Equals(cloudDeviceId?.Trim(), myDeviceId?.Trim(), StringComparison.OrdinalIgnoreCase);

            if (isRemoteAdvance)
            {
                return isLocalDirty ? CloudSyncAction.MergeAndPush : CloudSyncAction.Pull;
            }

            if (cloudRev == 0 && localRev == 0)
            {
                if (isLocalDirty || hasLocalBusinessData)
                {
                    return CloudSyncAction.BootstrapPush;
                }
                return CloudSyncAction.NoOp;
            }

            if (isLocalDirty)
            {
                return CloudSyncAction.Push;
            }

            return CloudSyncAction.NoOp;
        }

        private void OnLocalDomainMutated(string domain)
        {
            if (!_isRunning || !IsConfigured()) return;

            CancellationToken token;
            lock (_debounceLock)
            {
                try { _debouncePushCts?.Cancel(); } catch { }
                _debouncePushCts?.Dispose();
                _debouncePushCts = new CancellationTokenSource();
                token = _debouncePushCts.Token;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(450, token).ConfigureAwait(false);
                    if (!token.IsCancellationRequested && _isRunning)
                    {
                        await SyncAllDomainsCycleAsync(token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Debounced cloud push failed: {ex.Message}");
                }
            });
        }

        public Task<bool> SyncAllDomainsNowAsync(CancellationToken ct = default) =>
            SyncAllDomainsCycleAsync(ct);

        /// <summary>
        /// Performs one complete, pull-first bidirectional sync cycle across all 8 business domains
        /// (strictly excluding local POS users/PINs) with optimistic locking and offline conflict merge.
        /// </summary>
        private async Task<bool> SyncAllDomainsCycleAsync(CancellationToken ct)
        {
            if (!IsConfigured()) return false;

            if (!await _domainSyncLock.WaitAsync(0, ct).ConfigureAwait(false))
            {
                return true;
            }

            try
            {
                string myDeviceId = DatabaseHelper.GetOrCreateSyncDeviceId();
                bool hasLocalBusinessData = DatabaseHelper.HasLocalBusinessData();

                using var metaReq = CreatePosGatewayRequest(new { action = "sync_meta" });
                using var metaRes = await _http.SendAsync(metaReq, ct).ConfigureAwait(false);
                if (!metaRes.IsSuccessStatusCode)
                {
                    return false;
                }

                string metaJson = await metaRes.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var cloudMeta = new Dictionary<string, (long Rev, string DeviceId)>(StringComparer.OrdinalIgnoreCase);

                using (var doc = JsonDocument.Parse(metaJson))
                {
                    if (doc.RootElement.TryGetProperty("domains", out var domainsArr) && domainsArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var row in domainsArr.EnumerateArray())
                        {
                            string dom = row.TryGetProperty("domain", out var dp) ? (dp.GetString() ?? "") : "";
                            long rev = row.TryGetProperty("revision", out var rp) && rp.TryGetInt64(out long rv) ? rv : 0;
                            string dev = row.TryGetProperty("updated_by_device", out var dvp) ? (dvp.GetString() ?? "") : "";
                            if (!string.IsNullOrWhiteSpace(dom))
                            {
                                cloudMeta[dom] = (rev, dev);
                            }
                        }
                    }
                }

                var pulledDomains = new List<string>();

                foreach (var domain in DatabaseHelper.SyncDomainNames)
                {
                    ct.ThrowIfCancellationRequested();

                    cloudMeta.TryGetValue(domain, out var meta);
                    long cloudRev = meta.Rev;
                    string cloudDevice = meta.DeviceId ?? string.Empty;
                    long localRev = DatabaseHelper.GetCloudDomainRevision(domain);
                    bool isDirty = DatabaseHelper.IsCloudDomainDirty(domain);

                    var action = DetermineSyncAction(localRev, isDirty, hasLocalBusinessData, cloudRev, cloudDevice, myDeviceId);

                    switch (action)
                    {
                        case CloudSyncAction.Pull:
                            {
                                var fetched = await FetchSingleDomainPayloadAsync(domain, ct).ConfigureAwait(false);
                                if (fetched.HasValue && DatabaseHelper.ApplyCloudDomainJson(domain, fetched.Value.PayloadJson, fetched.Value.Revision))
                                {
                                    pulledDomains.Add(domain);
                                }
                                break;
                            }

                        case CloudSyncAction.BootstrapPush:
                        case CloudSyncAction.Push:
                            {
                                await PushDomainWithConflictRetryAsync(domain, cloudRev, myDeviceId, ct).ConfigureAwait(false);
                                break;
                            }

                        case CloudSyncAction.MergeAndPush:
                            {
                                var fetched = await FetchSingleDomainPayloadAsync(domain, ct).ConfigureAwait(false);
                                if (fetched.HasValue && DatabaseHelper.MergeCloudDomainJson(domain, fetched.Value.PayloadJson, fetched.Value.Revision))
                                {
                                    pulledDomains.Add(domain);
                                    await PushDomainWithConflictRetryAsync(domain, fetched.Value.Revision, myDeviceId, ct).ConfigureAwait(false);
                                }
                                break;
                            }
                    }
                }

                if (pulledDomains.Count > 0)
                {
                    var snapshot = pulledDomains.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        CloudDomainsUpdated?.Invoke(snapshot);
                    }));
                }

                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"SyncAllDomainsCycleAsync error: {ex.Message}");
                return false;
            }
            finally
            {
                _domainSyncLock.Release();
            }
        }

        private async Task<(long Revision, string PayloadJson)?> FetchSingleDomainPayloadAsync(string domain, CancellationToken ct)
        {
            using var req = CreatePosGatewayRequest(new { action = "sync_fetch", domain });
            using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;

            string body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!root.TryGetProperty("found", out var fp) || fp.ValueKind != JsonValueKind.True)
            {
                return null;
            }

            long rev = root.TryGetProperty("revision", out var rp) && rp.TryGetInt64(out long r) ? r : 0;
            string payloadJson = root.TryGetProperty("payload", out var pp) ? pp.GetRawText() : "{}";
            return (rev, payloadJson);
        }

        private async Task<bool> PushDomainWithConflictRetryAsync(string domain, long expectedRev, string myDeviceId, CancellationToken ct)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                string exportedJson = DatabaseHelper.ExportCloudDomainJson(domain);
                using var payloadDoc = JsonDocument.Parse(exportedJson);

                var rpcBody = new
                {
                    action = "sync_push",
                    domain,
                    expected_rev = expectedRev,
                    device_id = myDeviceId,
                    payload = payloadDoc.RootElement
                };

                using var req = CreatePosGatewayRequest(rpcBody);
                using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
                if (!res.IsSuccessStatusCode) return false;

                string respJson = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var respDoc = JsonDocument.Parse(respJson);
                var root = respDoc.RootElement;

                bool ok = root.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.True;
                if (ok)
                {
                    long newRev = root.TryGetProperty("revision", out var revProp) && revProp.TryGetInt64(out long nr) ? nr : expectedRev + 1;
                    DatabaseHelper.SetCloudDomainRevision(domain, newRev);
                    DatabaseHelper.ClearDomainDirty(domain);
                    return true;
                }

                bool conflict = root.TryGetProperty("conflict", out var confProp) && confProp.ValueKind == JsonValueKind.True;
                if (conflict && attempt == 0)
                {
                    var latest = await FetchSingleDomainPayloadAsync(domain, ct).ConfigureAwait(false);
                    if (latest.HasValue && DatabaseHelper.MergeCloudDomainJson(domain, latest.Value.PayloadJson, latest.Value.Revision))
                    {
                        expectedRev = latest.Value.Revision;
                        continue;
                    }
                }

                return false;
            }

            return false;
        }
    }
}
