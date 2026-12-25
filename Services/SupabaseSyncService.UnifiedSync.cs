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
        private int _resyncRequested = 0;

        public event Action<IReadOnlyCollection<string>>? CloudDomainsUpdated;

        /// <summary>
        /// Pure, deterministic sync state machine protecting cloud data from fresh/empty PCs
        /// while seamlessly bootstrapping the shop's main PC, recovering same-device backups
        /// after self-healing, and merging offline conflicts.
        /// </summary>
        public static CloudSyncAction DetermineSyncAction(
            long localRev,
            bool isLocalDirty,
            bool hasLocalBusinessData,
            long cloudRev,
            string? cloudDeviceId,
            string myDeviceId)
        {
            // ALWAYS treat cloudRev > localRev as a remote advance even if cloudDeviceId == myDeviceId!
            // (Protects against self-healing restoring yesterday's backup with the same sync_device_id.)
            bool isRemoteAdvance = cloudRev > localRev;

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

            CancellationTokenSource debounceCts;
            CancellationToken debounceToken;
            CancellationToken shutdownToken;
            lock (_debounceLock)
            {
                try { _debouncePushCts?.Cancel(); } catch { }
                debounceCts = new CancellationTokenSource();
                _debouncePushCts = debounceCts;
                debounceToken = debounceCts.Token;
                shutdownToken = _cts?.Token ?? CancellationToken.None;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(450, debounceToken).ConfigureAwait(false);
                    if (!debounceToken.IsCancellationRequested && _isRunning && !shutdownToken.IsCancellationRequested)
                    {
                        // Pass service shutdownToken (NOT debounceToken!) so subsequent mutations
                        // NEVER abort an in-flight multi-domain HTTP sync cycle partway through.
                        await SyncAllDomainsCycleAsync(shutdownToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Debounced cloud push failed: {ex.Message}");
                }
                finally
                {
                    debounceCts.Dispose();
                }
            });
        }

        public Task<bool> SyncAllDomainsNowAsync(CancellationToken ct = default) =>
            SyncAllDomainsCycleAsync(ct);

        /// <summary>
        /// Performs one complete, pull-first bidirectional sync cycle across all 8 business domains
        /// (strictly excluding local POS users/PINs) with optimistic locking, TOCTOU sequence checks,
        /// and conflict-safe offline merging.
        /// </summary>
        private async Task<bool> SyncAllDomainsCycleAsync(CancellationToken ct)
        {
            if (!IsConfigured()) return false;

            if (!await _domainSyncLock.WaitAsync(0, ct).ConfigureAwait(false))
            {
                Interlocked.Exchange(ref _resyncRequested, 1);
                return true;
            }

            bool allSucceeded = true;
            try
            {
                do
                {
                    Interlocked.Exchange(ref _resyncRequested, 0);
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
                    allSucceeded = true;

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
                                    long mutSeqBeforeFetch = DatabaseHelper.GetLocalMutationSeq(domain);
                                    var fetched = await FetchSingleDomainPayloadAsync(domain, ct).ConfigureAwait(false);
                                    if (!fetched.HasValue)
                                    {
                                        allSucceeded = false;
                                    }
                                    else if (DatabaseHelper.ApplyCloudDomainJson(domain, fetched.Value.PayloadJson, fetched.Value.Revision, mutSeqBeforeFetch))
                                    {
                                        pulledDomains.Add(domain);
                                    }
                                    else if (DatabaseHelper.IsCloudDomainDirty(domain))
                                    {
                                        // Local mutation occurred during HTTP fetch — push/merge on follow-up cycle
                                        Interlocked.Exchange(ref _resyncRequested, 1);
                                    }
                                    break;
                                }

                            case CloudSyncAction.BootstrapPush:
                            case CloudSyncAction.Push:
                                {
                                    // Pass localRev (NOT cloudRev!) so optimistic concurrency catches stale backups!
                                    long expectedRev = (action == CloudSyncAction.BootstrapPush) ? cloudRev : localRev;
                                    var (pushed, merged) = await PushDomainWithConflictRetryAsync(domain, expectedRev, myDeviceId, ct).ConfigureAwait(false);
                                    if (merged) pulledDomains.Add(domain);
                                    if (!pushed) allSucceeded = false;
                                    break;
                                }

                            case CloudSyncAction.MergeAndPush:
                                {
                                    var fetched = await FetchSingleDomainPayloadAsync(domain, ct).ConfigureAwait(false);
                                    if (!fetched.HasValue)
                                    {
                                        allSucceeded = false;
                                        break;
                                    }
                                    if (DatabaseHelper.MergeCloudDomainJson(domain, fetched.Value.PayloadJson, fetched.Value.Revision))
                                    {
                                        pulledDomains.Add(domain);
                                        var (pushed, _) = await PushDomainWithConflictRetryAsync(domain, fetched.Value.Revision, myDeviceId, ct).ConfigureAwait(false);
                                        if (!pushed) allSucceeded = false;
                                    }
                                    else
                                    {
                                        allSucceeded = false;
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
                }
                while (Interlocked.Exchange(ref _resyncRequested, 0) == 1 && !ct.IsCancellationRequested && _isRunning);

                return allSucceeded;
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

        private async Task<(bool Pushed, bool Merged)> PushDomainWithConflictRetryAsync(string domain, long expectedRev, string myDeviceId, CancellationToken ct)
        {
            bool merged = false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                long seqBeforeExport = DatabaseHelper.GetLocalMutationSeq(domain);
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
                if (!res.IsSuccessStatusCode) return (false, merged);

                string respJson = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var respDoc = JsonDocument.Parse(respJson);
                var root = respDoc.RootElement;

                bool ok = root.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.True;
                if (ok)
                {
                    long newRev = root.TryGetProperty("revision", out var revProp) && revProp.TryGetInt64(out long nr) ? nr : expectedRev + 1;
                    DatabaseHelper.ClearDomainDirtyIfUnchanged(domain, seqBeforeExport, newRev);
                    return (true, merged);
                }

                bool conflict = root.TryGetProperty("conflict", out var confProp) && confProp.ValueKind == JsonValueKind.True;
                if (conflict && attempt == 0)
                {
                    var latest = await FetchSingleDomainPayloadAsync(domain, ct).ConfigureAwait(false);
                    if (latest.HasValue && DatabaseHelper.MergeCloudDomainJson(domain, latest.Value.PayloadJson, latest.Value.Revision))
                    {
                        merged = true;
                        expectedRev = latest.Value.Revision;
                        continue;
                    }
                }

                return (false, merged);
            }

            return (false, merged);
        }
    }
}
