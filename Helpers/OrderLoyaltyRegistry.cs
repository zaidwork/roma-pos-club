using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DoubleShoter.DataAccess;
using DoubleShoter.Models;

namespace DoubleShoter.Helpers
{
    /// <summary>
    /// Thread-safe, SQLite-persistent registry of ROMA Club customer cards attached to open POS orders.
    /// - Survives navigation AND full app restarts (persisted in app_meta).
    /// - Supports attaching MULTIPLE customer cards to the same table/order cleanly.
    /// - Tracks the cashier's manual discount baseline separately from dynamic VIP auto-discounts &amp; rewards.
    /// </summary>
    public static class OrderLoyaltyRegistry
    {
        private const string MetaKey = "active_order_loyalty_registry_v1";

        public sealed class OrderLoyaltyState
        {
            public double ManualDiscountBaseline { get; set; }
            public List<OrderLoyaltyAttachment> Attachments { get; } = new();
        }

        private sealed class PersistedRegistryState
        {
            public double ManualDiscountBaseline { get; set; }
            public List<OrderLoyaltyAttachment> Attachments { get; set; } = new();
        }

        private static readonly ConcurrentDictionary<int, OrderLoyaltyState> _states = new();
        private static readonly object _syncLock = new();
        private static bool _hydrated = false;

        private static void EnsureHydratedLocked()
        {
            if (_hydrated) return;
            _hydrated = true;
            LoadFromDatabaseLocked();
        }

        private static void LoadFromDatabaseLocked()
        {
            _states.Clear();
            try
            {
                string? raw = DatabaseHelper.GetAppMetaValue(MetaKey);
                if (string.IsNullOrWhiteSpace(raw)) return;

                var parsed = JsonSerializer.Deserialize<Dictionary<int, PersistedRegistryState>>(raw);
                if (parsed == null || parsed.Count == 0) return;

                var activeOrderIds = DatabaseHelper.GetActiveOrderIds();
                bool pruned = false;

                foreach (var kv in parsed)
                {
                    if (!activeOrderIds.Contains(kv.Key) || kv.Value?.Attachments == null || kv.Value.Attachments.Count == 0)
                    {
                        pruned = true;
                        continue;
                    }

                    var st = new OrderLoyaltyState
                    {
                        ManualDiscountBaseline = Math.Max(0, Math.Round(kv.Value.ManualDiscountBaseline, 2))
                    };
                    st.Attachments.AddRange(kv.Value.Attachments.Where(a => a?.Customer != null && a.Customer.Id > 0));
                    if (st.Attachments.Count > 0)
                    {
                        _states[kv.Key] = st;
                    }
                    else
                    {
                        pruned = true;
                    }
                }

                if (pruned)
                {
                    PersistLocked();
                }
            }
            catch
            {
                // Corrupt registry metadata must never block POS startup
            }
        }

        private static void PersistLocked()
        {
            try
            {
                var snapshot = new Dictionary<int, PersistedRegistryState>();
                foreach (var kv in _states)
                {
                    if (kv.Value.Attachments.Count == 0) continue;
                    snapshot[kv.Key] = new PersistedRegistryState
                    {
                        ManualDiscountBaseline = kv.Value.ManualDiscountBaseline,
                        Attachments = kv.Value.Attachments.ToList()
                    };
                }

                string json = snapshot.Count > 0 ? JsonSerializer.Serialize(snapshot) : string.Empty;
                DatabaseHelper.SetAppMetaValue(MetaKey, json);
            }
            catch
            {
                // Best-effort persistence
            }
        }

        /// <summary>
        /// Clears the in-memory cache and reloads strictly from SQLite (simulating an app restart in tests).
        /// </summary>
        public static void ReloadFromDatabaseForTests()
        {
            lock (_syncLock)
            {
                _hydrated = true;
                LoadFromDatabaseLocked();
            }
        }

        public static void Attach(
            int orderId,
            LoyaltyCustomer customer,
            CustomerReward? reward,
            double manualDiscountBaseline,
            int pointsToSpend = 0,
            string? pointsRedeemedProductName = null,
            double pointsRedemptionDiscountAmount = 0,
            bool useWalletBalance = false,
            double maxWalletCap = 0)
        {
            if (orderId <= 0 || customer == null) return;

            int cleanPoints = Math.Max(0, pointsToSpend);
            string? cleanProdName = cleanPoints > 0 && !string.IsNullOrWhiteSpace(pointsRedeemedProductName)
                ? pointsRedeemedProductName.Trim()
                : null;
            double cleanProdDisc = cleanPoints > 0 && double.IsFinite(pointsRedemptionDiscountAmount) && pointsRedemptionDiscountAmount > 0
                ? Math.Round(pointsRedemptionDiscountAmount, 2)
                : 0;
            bool cleanUseWallet = useWalletBalance && customer.WalletBalance > 0.001;
            double cleanWalletCap = cleanUseWallet && double.IsFinite(maxWalletCap) && maxWalletCap > 0
                ? Math.Round(Math.Min(customer.WalletBalance, maxWalletCap), 2)
                : 0;

            lock (_syncLock)
            {
                EnsureHydratedLocked();
                var state = _states.GetOrAdd(orderId, _ => new OrderLoyaltyState
                {
                    ManualDiscountBaseline = Math.Max(0, Math.Round(manualDiscountBaseline, 2))
                });

                var existing = state.Attachments.FirstOrDefault(a => a.Customer.Id == customer.Id);
                if (existing != null)
                {
                    existing.Customer = customer;
                    existing.SelectedReward = reward;
                    existing.PointsToSpend = cleanPoints;
                    existing.PointsRedeemedProductName = cleanProdName;
                    existing.PointsRedemptionDiscountAmount = cleanProdDisc;
                    existing.UseWalletBalance = cleanUseWallet;
                    existing.MaxWalletBalanceSnapshot = cleanWalletCap;
                    if (!cleanUseWallet) existing.WalletAmountToSpend = 0;
                }
                else
                {
                    state.Attachments.Add(new OrderLoyaltyAttachment
                    {
                        Customer = customer,
                        SelectedReward = reward,
                        PointsToSpend = cleanPoints,
                        PointsRedeemedProductName = cleanProdName,
                        PointsRedemptionDiscountAmount = cleanProdDisc,
                        UseWalletBalance = cleanUseWallet,
                        MaxWalletBalanceSnapshot = cleanWalletCap,
                        ScannedAt = DateTimeOffset.UtcNow
                    });
                }

                PersistLocked();
            }
        }

        public static bool DetachCustomer(int orderId, long customerId)
        {
            if (orderId <= 0) return false;

            lock (_syncLock)
            {
                EnsureHydratedLocked();
                if (!_states.TryGetValue(orderId, out var state)) return false;
                int removed = state.Attachments.RemoveAll(a => a.Customer.Id == customerId);
                if (state.Attachments.Count == 0)
                {
                    _states.TryRemove(orderId, out _);
                }
                if (removed > 0)
                {
                    PersistLocked();
                }
                return removed > 0;
            }
        }

        public static List<OrderLoyaltyAttachment> DetachAll(int orderId)
        {
            if (orderId <= 0) return new List<OrderLoyaltyAttachment>();

            lock (_syncLock)
            {
                EnsureHydratedLocked();
                if (_states.TryRemove(orderId, out var state))
                {
                    PersistLocked();
                    return state.Attachments.ToList();
                }
                return new List<OrderLoyaltyAttachment>();
            }
        }

        public static List<OrderLoyaltyAttachment> GetAttachments(int orderId)
        {
            if (orderId <= 0) return new List<OrderLoyaltyAttachment>();

            lock (_syncLock)
            {
                EnsureHydratedLocked();
                return _states.TryGetValue(orderId, out var state)
                    ? state.Attachments.ToList()
                    : new List<OrderLoyaltyAttachment>();
            }
        }

        public static bool HasAttachments(int orderId)
        {
            if (orderId <= 0) return false;

            lock (_syncLock)
            {
                EnsureHydratedLocked();
                return _states.TryGetValue(orderId, out var state) && state.Attachments.Count > 0;
            }
        }

        public static double GetManualDiscountBaseline(int orderId)
        {
            if (orderId <= 0) return 0;

            lock (_syncLock)
            {
                EnsureHydratedLocked();
                return _states.TryGetValue(orderId, out var state) ? state.ManualDiscountBaseline : 0;
            }
        }

        public static void SetManualDiscountBaseline(int orderId, double manualDiscount)
        {
            if (orderId <= 0) return;

            lock (_syncLock)
            {
                EnsureHydratedLocked();
                if (_states.TryGetValue(orderId, out var state))
                {
                    state.ManualDiscountBaseline = Math.Max(0, Math.Round(manualDiscount, 2));
                    PersistLocked();
                }
            }
        }

        /// <summary>
        /// Migrates attached customer cards AND manual discount baselines when MergeTables merges
        /// sourceOrderId into targetOrderId, preserving discounts even when only one table has a loyalty card.
        /// </summary>
        public static void MigrateOrder(int sourceOrderId, int targetOrderId, double sourceManualDiscount = 0, double targetManualDiscount = 0)
        {
            if (sourceOrderId <= 0 || targetOrderId <= 0 || sourceOrderId == targetOrderId) return;

            double cleanSrcManual = double.IsFinite(sourceManualDiscount) && sourceManualDiscount > 0 ? Math.Round(sourceManualDiscount, 2) : 0;
            double cleanTgtManual = double.IsFinite(targetManualDiscount) && targetManualDiscount > 0 ? Math.Round(targetManualDiscount, 2) : 0;

            lock (_syncLock)
            {
                EnsureHydratedLocked();
                bool hasSource = _states.TryRemove(sourceOrderId, out var sourceState) && sourceState.Attachments.Count > 0;
                bool hasTarget = _states.TryGetValue(targetOrderId, out var existingTarget) && existingTarget.Attachments.Count > 0;

                if (!hasSource && !hasTarget)
                {
                    return;
                }

                if (!hasSource && hasTarget)
                {
                    existingTarget!.ManualDiscountBaseline = Math.Round(existingTarget.ManualDiscountBaseline + cleanSrcManual, 2);
                    PersistLocked();
                    return;
                }

                var targetState = _states.GetOrAdd(targetOrderId, _ => new OrderLoyaltyState
                {
                    ManualDiscountBaseline = cleanTgtManual
                });

                if (!hasTarget)
                {
                    targetState.ManualDiscountBaseline = Math.Max(targetState.ManualDiscountBaseline, cleanTgtManual);
                }

                targetState.ManualDiscountBaseline = Math.Round(targetState.ManualDiscountBaseline + sourceState!.ManualDiscountBaseline, 2);
                foreach (var att in sourceState.Attachments)
                {
                    if (!targetState.Attachments.Any(t => t.Customer.Id == att.Customer.Id))
                    {
                        targetState.Attachments.Add(att);
                    }
                }

                PersistLocked();
            }
        }

        /// <summary>
        /// Fairly divides net paid total across multiple cards on a single unsplit shared table check
        /// so total credited spend never double-counts café revenue.
        /// </summary>
        public static double CalculateEqualSharePerCustomer(double netPaidTotal, int customerCount)
        {
            if (customerCount <= 1 || netPaidTotal <= 0) return Math.Round(Math.Max(0, netPaidTotal), 2);
            return Math.Round(netPaidTotal / customerCount, 2);
        }
    }
}
