using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DoubleShoter.DataAccess
{
    public partial class DatabaseHelper
    {
        /// <summary>
        /// Canonical list of cloud-synced business domains.
        /// CRITICAL SECURITY RULE: "users" (local PINs & credentials) is STRICTLY EXCLUDED
        /// so each POS device maintains independent local login passwords/PINs.
        /// </summary>
        public static readonly string[] SyncDomainNames =
        {
            "menu",
            "inventory",
            "shifts",
            "orders",
            "tables",
            "expenses",
            "debts",
            "audit_logs"
        };

        private static readonly HashSet<string> AllowedSyncDomains =
            new(SyncDomainNames, StringComparer.OrdinalIgnoreCase);

        private static readonly object SyncApplyLock = new();
        private static readonly System.Threading.AsyncLocal<bool> SuppressDirtyFlag = new();

        public static event Action<string>? LocalDomainMutated;

        public static bool IsAllowedSyncDomain(string? domain) =>
            !string.IsNullOrWhiteSpace(domain) && AllowedSyncDomains.Contains(domain.Trim());

        public static string GetOrCreateSyncDeviceId()
        {
            using var conn = OpenConnection();
            using var readCmd = new SqliteCommand("SELECT value FROM app_meta WHERE key = 'sync_device_id' LIMIT 1;", conn);
            var existing = readCmd.ExecuteScalar()?.ToString();
            if (!string.IsNullOrWhiteSpace(existing))
            {
                return existing.Trim();
            }

            string newId = $"{Environment.MachineName}_{Guid.NewGuid():N}";
            if (newId.Length > 60) newId = newId[..60];

            using var writeCmd = new SqliteCommand(
                "INSERT INTO app_meta (key, value) VALUES ('sync_device_id', @val) ON CONFLICT(key) DO UPDATE SET value = excluded.value;",
                conn);
            writeCmd.Parameters.AddWithValue("@val", newId);
            writeCmd.ExecuteNonQuery();
            return newId;
        }

        public static long GetCloudDomainRevision(string domain)
        {
            if (!IsAllowedSyncDomain(domain)) return 0;
            using var conn = OpenConnection();
            using var cmd = new SqliteCommand("SELECT value FROM app_meta WHERE key = @k LIMIT 1;", conn);
            cmd.Parameters.AddWithValue("@k", $"cloud_rev_{domain.ToLowerInvariant()}");
            var val = cmd.ExecuteScalar()?.ToString();
            return long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out long rev) && rev >= 0 ? rev : 0;
        }

        public static void SetCloudDomainRevision(string domain, long revision)
        {
            if (!IsAllowedSyncDomain(domain) || revision < 0) return;
            using var conn = OpenConnection();
            SetMetaInternal(conn, null, $"cloud_rev_{domain.ToLowerInvariant()}", revision.ToString(CultureInfo.InvariantCulture));
        }

        public static bool IsCloudDomainDirty(string domain)
        {
            if (!IsAllowedSyncDomain(domain)) return false;
            using var conn = OpenConnection();
            using var cmd = new SqliteCommand("SELECT value FROM app_meta WHERE key = @k LIMIT 1;", conn);
            cmd.Parameters.AddWithValue("@k", $"cloud_dirty_{domain.ToLowerInvariant()}");
            return string.Equals(cmd.ExecuteScalar()?.ToString(), "1", StringComparison.Ordinal);
        }

        public static long GetLocalMutationSeq(string domain)
        {
            if (!IsAllowedSyncDomain(domain)) return 0;
            using var conn = OpenConnection();
            return ReadMetaLongInternal(conn, null, $"cloud_mut_seq_{domain.Trim().ToLowerInvariant()}");
        }

        private static long ReadMetaLongInternal(SqliteConnection conn, SqliteTransaction? tx, string key)
        {
            using var cmd = new SqliteCommand("SELECT value FROM app_meta WHERE key = @k LIMIT 1;", conn, tx);
            cmd.Parameters.AddWithValue("@k", key);
            var val = cmd.ExecuteScalar()?.ToString();
            return long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) && n >= 0 ? n : 0;
        }

        public static void MarkDomainDirty(params string[] domains)
        {
            if (SuppressDirtyFlag.Value || domains == null || domains.Length == 0) return;
            try
            {
                lock (SyncApplyLock)
                {
                    using var conn = OpenConnection();
                    using var tx = conn.BeginTransaction();
                    foreach (var raw in domains)
                    {
                        if (!IsAllowedSyncDomain(raw)) continue;
                        string d = raw.Trim().ToLowerInvariant();
                        SetMetaInternal(conn, tx, $"cloud_dirty_{d}", "1");
                        long nextSeq = ReadMetaLongInternal(conn, tx, $"cloud_mut_seq_{d}") + 1;
                        SetMetaInternal(conn, tx, $"cloud_mut_seq_{d}", nextSeq.ToString(CultureInfo.InvariantCulture));
                    }
                    tx.Commit();
                }

                foreach (var raw in domains)
                {
                    if (IsAllowedSyncDomain(raw))
                    {
                        LocalDomainMutated?.Invoke(raw.Trim().ToLowerInvariant());
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"MarkDomainDirty error: {ex.Message}");
            }
        }

        public static void ClearDomainDirtyIfUnchanged(string domain, long expectedMutSeq, long newCloudRevision)
        {
            if (!IsAllowedSyncDomain(domain)) return;
            string d = domain.Trim().ToLowerInvariant();
            lock (SyncApplyLock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();
                if (newCloudRevision >= 0)
                {
                    SetMetaInternal(conn, tx, $"cloud_rev_{d}", newCloudRevision.ToString(CultureInfo.InvariantCulture));
                }
                long currentSeq = ReadMetaLongInternal(conn, tx, $"cloud_mut_seq_{d}");
                if (currentSeq == expectedMutSeq)
                {
                    SetMetaInternal(conn, tx, $"cloud_dirty_{d}", "0");
                }
                tx.Commit();
            }
        }

        public static void ClearDomainDirty(string domain)
        {
            if (!IsAllowedSyncDomain(domain)) return;
            lock (SyncApplyLock)
            {
                using var conn = OpenConnection();
                SetMetaInternal(conn, null, $"cloud_dirty_{domain.ToLowerInvariant()}", "0");
            }
        }

        /// <summary>
        /// Distinguishes a real cafe DB with sales/shifts/expenses/debts from a fresh empty install,
        /// so a fresh second PC NEVER claims revision 1 before the shop's main PC bootstraps cloud state.
        /// </summary>
        public static bool HasLocalBusinessData()
        {
            using var conn = OpenConnection();
            using var cmd = new SqliteCommand(@"
                SELECT
                    (SELECT COUNT(*) FROM orders) +
                    (SELECT COUNT(*) FROM shifts) +
                    (SELECT COUNT(*) FROM expenses) +
                    (SELECT COUNT(*) FROM debtors) +
                    (SELECT COUNT(*) FROM debts);", conn);
            return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L) > 0;
        }

        public static string ExportCloudDomainJson(string domain)
        {
            if (!IsAllowedSyncDomain(domain))
            {
                throw new ArgumentException($"Domain '{domain}' is forbidden or unsupported for cloud sync.", nameof(domain));
            }

            string d = domain.Trim().ToLowerInvariant();
            using var conn = OpenConnection();

            return d switch
            {
                "menu" => JsonSerializer.Serialize(new
                {
                    categories = ReadRows(conn, "SELECT id, nameAr, icon, isArchived, imagePath FROM categories ORDER BY id ASC;"),
                    products = ReadRows(conn, "SELECT id, nameAr, categoryId, price, unit, modifiersJson, isArchived, recipeJson, imagePath, sizesJson, COALESCE(redeemPoints, 0) AS redeemPoints, COALESCE(isVisibleOnMenu, 1) AS isVisibleOnMenu, COALESCE(isBestSeller, 0) AS isBestSeller, COALESCE(customerDescription, '') AS customerDescription FROM products ORDER BY id ASC;")
                }),
                "tables" => JsonSerializer.Serialize(new
                {
                    tables = ReadRows(conn, "SELECT id, number, status, currentOrderId FROM tables ORDER BY id ASC;")
                }),
                "inventory" => JsonSerializer.Serialize(new
                {
                    inventory = ReadRows(conn, "SELECT id, nameAr, stockLevel, unit, minStockLevel FROM inventory ORDER BY id ASC;")
                }),
                "shifts" => JsonSerializer.Serialize(new
                {
                    shifts = ReadRows(conn, "SELECT id, cashierId, startTime, endTime, startingCash, endingCash, status, expectedCash, shortageOverage FROM shifts ORDER BY id ASC;")
                }),
                "orders" => JsonSerializer.Serialize(new
                {
                    orders = ReadRows(conn, "SELECT id, tableId, cashierId, itemsJson, total, paymentMethod, status, createdAt, completedAt, discount, notes, shiftId FROM orders ORDER BY id ASC;")
                }),
                "expenses" => JsonSerializer.Serialize(new
                {
                    expenses = ReadRows(conn, "SELECT id, shiftId, amount, description, createdAt, inventoryItemId, quantity FROM expenses ORDER BY id ASC;")
                }),
                "debts" => JsonSerializer.Serialize(new
                {
                    debtors = ReadRows(conn, "SELECT id, name, phone, createdAt FROM debtors ORDER BY id ASC;"),
                    debts = ReadRows(conn, "SELECT id, debtorId, orderId, amount, remainingAmount, notes, createdAt, status, loyaltyJson, COALESCE(loyaltyAwarded, 0) AS loyaltyAwarded FROM debts ORDER BY id ASC;"),
                    debt_payments = ReadRows(conn, "SELECT id, debtorId, debtId, amountPaid, paymentMethod, notes, paidAt, shiftId FROM debt_payments ORDER BY id ASC;"),
                    debt_payment_allocations = ReadRows(conn, "SELECT id, paymentId, debtId, allocatedAmount FROM debt_payment_allocations ORDER BY id ASC;")
                }),
                "audit_logs" => JsonSerializer.Serialize(new
                {
                    audit_logs = ReadRows(conn, "SELECT id, userId, username, action, details, createdAt FROM (SELECT id, userId, username, action, details, createdAt FROM audit_logs ORDER BY id DESC LIMIT 1000) ORDER BY id ASC;")
                }),
                _ => throw new ArgumentException($"Unsupported domain '{domain}'.", nameof(domain))
            };
        }

        /// <summary>
        /// Applies a cloud domain payload atomically into local SQLite.
        /// NEVER touches the local users table (per-device PINs remain 100% isolated).
        /// </summary>
        public static bool ApplyCloudDomainJson(string domain, string payloadJson, long cloudRevision, long? expectedMutSeq = null)
        {
            if (!IsAllowedSyncDomain(domain) || string.IsNullOrWhiteSpace(payloadJson))
            {
                return false;
            }

            string d = domain.Trim().ToLowerInvariant();
            try
            {
                using var doc = JsonDocument.Parse(payloadJson);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return false;

                // Validate expected root array(s) exist so an empty '{}' seed NEVER wipes local data
                if (!HasExpectedDomainArrays(d, root)) return false;

                lock (SyncApplyLock)
                {
                    SuppressDirtyFlag.Value = true;
                    try
                    {
                        using var conn = OpenConnection();
                        using (var fkOff = new SqliteCommand("PRAGMA foreign_keys = OFF;", conn))
                        {
                            fkOff.ExecuteNonQuery();
                        }

                        using var tx = conn.BeginTransaction();
                        try
                        {
                            // TOCTOU protection: never overwrite a domain that mutated locally while HTTP fetch was in flight!
                            using (var dirtyCmd = new SqliteCommand("SELECT value FROM app_meta WHERE key = @k LIMIT 1;", conn, tx))
                            {
                                dirtyCmd.Parameters.AddWithValue("@k", $"cloud_dirty_{d}");
                                if (string.Equals(dirtyCmd.ExecuteScalar()?.ToString(), "1", StringComparison.Ordinal))
                                {
                                    tx.Rollback();
                                    return false;
                                }
                            }
                            if (expectedMutSeq.HasValue)
                            {
                                long currentSeq = ReadMetaLongInternal(conn, tx, $"cloud_mut_seq_{d}");
                                if (currentSeq != expectedMutSeq.Value)
                                {
                                    tx.Rollback();
                                    return false;
                                }
                            }

                            ApplyDomainInsideTransaction(conn, tx, d, root);
                            SetMetaInternal(conn, tx, $"cloud_rev_{d}", cloudRevision.ToString(CultureInfo.InvariantCulture));
                            SetMetaInternal(conn, tx, $"cloud_dirty_{d}", "0");
                            tx.Commit();
                        }
                        catch
                        {
                            tx.Rollback();
                            throw;
                        }
                        finally
                        {
                            using var fkOn = new SqliteCommand("PRAGMA foreign_keys = ON;", conn);
                            fkOn.ExecuteNonQuery();
                        }
                    }
                    finally
                    {
                        SuppressDirtyFlag.Value = false;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ApplyCloudDomainJson('{d}') failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Conflict-safe merge when BOTH cloud and local device changed a domain while offline.
        /// Preserves cloud rows AND appends local-only offline records with fresh non-colliding IDs,
        /// leaving dirty=1 so the merged state is immediately pushed as the next revision.
        /// </summary>
        public static bool MergeCloudDomainJson(string domain, string cloudPayloadJson, long cloudRevision)
        {
            if (!IsAllowedSyncDomain(domain) || string.IsNullOrWhiteSpace(cloudPayloadJson))
            {
                return false;
            }

            string d = domain.Trim().ToLowerInvariant();
            try
            {
                using var doc = JsonDocument.Parse(cloudPayloadJson);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !HasExpectedDomainArrays(d, root))
                {
                    return false;
                }

                lock (SyncApplyLock)
                {
                    SuppressDirtyFlag.Value = true;
                    try
                    {
                        using var conn = OpenConnection();
                        using (var fkOff = new SqliteCommand("PRAGMA foreign_keys = OFF;", conn))
                        {
                            fkOff.ExecuteNonQuery();
                        }

                        using var tx = conn.BeginTransaction();
                        try
                        {
                            switch (d)
                            {
                                case "orders":
                                    MergeOrdersInsideTransaction(conn, tx, root.GetProperty("orders"));
                                    break;
                                case "expenses":
                                    MergeExpensesInsideTransaction(conn, tx, root.GetProperty("expenses"));
                                    break;
                                case "shifts":
                                    MergeShiftsInsideTransaction(conn, tx, root.GetProperty("shifts"));
                                    break;
                                case "tables":
                                    MergeTablesInsideTransaction(conn, tx, root.GetProperty("tables"));
                                    break;
                                case "debts":
                                    MergeDebtsInsideTransaction(conn, tx, root);
                                    break;
                                case "inventory":
                                    MergeInventoryInsideTransaction(conn, tx, root.GetProperty("inventory"));
                                    break;
                                case "menu":
                                    MergeMenuInsideTransaction(conn, tx, root);
                                    break;
                                case "audit_logs":
                                    MergeAuditLogsInsideTransaction(conn, tx, root.GetProperty("audit_logs"));
                                    break;
                                default:
                                    ApplyDomainInsideTransaction(conn, tx, d, root);
                                    break;
                            }

                            SetMetaInternal(conn, tx, $"cloud_rev_{d}", cloudRevision.ToString(CultureInfo.InvariantCulture));
                            SetMetaInternal(conn, tx, $"cloud_dirty_{d}", "1");
                            tx.Commit();
                        }
                        catch
                        {
                            tx.Rollback();
                            throw;
                        }
                        finally
                        {
                            using var fkOn = new SqliteCommand("PRAGMA foreign_keys = ON;", conn);
                            fkOn.ExecuteNonQuery();
                        }
                    }
                    finally
                    {
                        SuppressDirtyFlag.Value = false;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"MergeCloudDomainJson('{d}') failed: {ex.Message}");
                return false;
            }
        }

        private static bool HasExpectedDomainArrays(string d, JsonElement root) => d switch
        {
            "menu" => root.TryGetProperty("categories", out var c) && c.ValueKind == JsonValueKind.Array &&
                      root.TryGetProperty("products", out var p) && p.ValueKind == JsonValueKind.Array,
            "tables" => root.TryGetProperty("tables", out var t) && t.ValueKind == JsonValueKind.Array,
            "inventory" => root.TryGetProperty("inventory", out var i) && i.ValueKind == JsonValueKind.Array,
            "shifts" => root.TryGetProperty("shifts", out var s) && s.ValueKind == JsonValueKind.Array,
            "orders" => root.TryGetProperty("orders", out var o) && o.ValueKind == JsonValueKind.Array,
            "expenses" => root.TryGetProperty("expenses", out var e) && e.ValueKind == JsonValueKind.Array,
            "debts" => root.TryGetProperty("debtors", out var dr) && dr.ValueKind == JsonValueKind.Array &&
                       root.TryGetProperty("debts", out var db) && db.ValueKind == JsonValueKind.Array &&
                       root.TryGetProperty("debt_payments", out var dp) && dp.ValueKind == JsonValueKind.Array,
            "audit_logs" => root.TryGetProperty("audit_logs", out var a) && a.ValueKind == JsonValueKind.Array,
            _ => false
        };

        private static void ApplyDomainInsideTransaction(SqliteConnection conn, SqliteTransaction tx, string d, JsonElement root)
        {
            switch (d)
            {
                case "menu":
                    ReplaceTableRows(conn, tx, "categories", root.GetProperty("categories"),
                        new[] { "id", "nameAr", "icon", "isArchived", "imagePath" });
                    ReplaceTableRows(conn, tx, "products", root.GetProperty("products"),
                        new[] { "id", "nameAr", "categoryId", "price", "unit", "modifiersJson", "isArchived", "recipeJson", "imagePath", "sizesJson", "redeemPoints", "isVisibleOnMenu", "isBestSeller", "customerDescription" });
                    break;

                case "tables":
                    ReplaceTableRows(conn, tx, "tables", root.GetProperty("tables"),
                        new[] { "id", "number", "status", "currentOrderId" });
                    break;

                case "inventory":
                    ReplaceTableRows(conn, tx, "inventory", root.GetProperty("inventory"),
                        new[] { "id", "nameAr", "stockLevel", "unit", "minStockLevel" });
                    break;

                case "shifts":
                    ReplaceTableRows(conn, tx, "shifts", root.GetProperty("shifts"),
                        new[] { "id", "cashierId", "startTime", "endTime", "startingCash", "endingCash", "status", "expectedCash", "shortageOverage" });
                    break;

                case "orders":
                    ReplaceTableRows(conn, tx, "orders", root.GetProperty("orders"),
                        new[] { "id", "tableId", "cashierId", "itemsJson", "total", "paymentMethod", "status", "createdAt", "completedAt", "discount", "notes", "shiftId" });
                    break;

                case "expenses":
                    ReplaceTableRows(conn, tx, "expenses", root.GetProperty("expenses"),
                        new[] { "id", "shiftId", "amount", "description", "createdAt", "inventoryItemId", "quantity" });
                    break;

                case "debts":
                    ReplaceTableRows(conn, tx, "debt_payment_allocations",
                        root.TryGetProperty("debt_payment_allocations", out var allocs) && allocs.ValueKind == JsonValueKind.Array ? allocs : default,
                        new[] { "id", "paymentId", "debtId", "allocatedAmount" });
                    ReplaceTableRows(conn, tx, "debt_payments", root.GetProperty("debt_payments"),
                        new[] { "id", "debtorId", "debtId", "amountPaid", "paymentMethod", "notes", "paidAt", "shiftId" });
                    ReplaceTableRows(conn, tx, "debts", root.GetProperty("debts"),
                        new[] { "id", "debtorId", "orderId", "amount", "remainingAmount", "notes", "createdAt", "status", "loyaltyJson", "loyaltyAwarded" });
                    ReplaceTableRows(conn, tx, "debtors", root.GetProperty("debtors"),
                        new[] { "id", "name", "phone", "createdAt" });
                    break;

                case "audit_logs":
                    ReplaceTableRows(conn, tx, "audit_logs", root.GetProperty("audit_logs"),
                        new[] { "id", "userId", "username", "action", "details", "createdAt" });
                    break;
            }
        }

        private static int OrderStatusRank(string status) => status switch
        {
            "Completed" => 4,
            "SplitClosed" => 3,
            "Merged" => 3,
            "Cancelled" => 3,
            "Active" => 1,
            _ => 0
        };

        private static int CountJsonItems(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return 0;
            try
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.GetArrayLength() : 0;
            }
            catch { return 0; }
        }

        private static void MergeOrdersInsideTransaction(SqliteConnection conn, SqliteTransaction tx, JsonElement cloudOrders)
        {
            var localRows = ReadRows(conn, "SELECT id, tableId, cashierId, itemsJson, total, paymentMethod, status, createdAt, completedAt, discount, notes, shiftId FROM orders ORDER BY id ASC;", tx);
            var cloudRows = ParseJsonRows(cloudOrders);

            static string OrderKey(Dictionary<string, object?> r) =>
                string.Format(CultureInfo.InvariantCulture, "{0}|{1}", StrVal(r, "createdAt"), LongVal(r, "tableId"));

            static bool AreDistinctCompletedTakeaways(Dictionary<string, object?> a, Dictionary<string, object?> b)
            {
                if (LongVal(a, "tableId") != 0 || LongVal(b, "tableId") != 0) return false;
                int rankA = OrderStatusRank(StrVal(a, "status"));
                int rankB = OrderStatusRank(StrVal(b, "status"));
                if (rankA < 3 || rankB < 3) return false;
                return !string.Equals(StrVal(a, "itemsJson"), StrVal(b, "itemsJson"), StringComparison.Ordinal) ||
                       !string.Equals(StrVal(a, "notes"), StrVal(b, "notes"), StringComparison.Ordinal) ||
                       Math.Abs(DoubleVal(a, "total") - DoubleVal(b, "total")) > 0.01;
            }

            var merged = new List<Dictionary<string, object?>>(cloudRows.Count + localRows.Count);
            var indicesByKey = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            long maxId = 0;

            foreach (var c in cloudRows)
            {
                long cid = LongVal(c, "id");
                if (cid > maxId) maxId = cid;
                string key = OrderKey(c);
                if (!indicesByKey.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    indicesByKey[key] = list;
                }
                list.Add(merged.Count);
                merged.Add(new Dictionary<string, object?>(c));
            }

            var orderIdMap = new Dictionary<long, long>();
            foreach (var local in localRows)
            {
                long localId = LongVal(local, "id");
                string key = OrderKey(local);

                int matchedIdx = -1;
                if (indicesByKey.TryGetValue(key, out var candidates))
                {
                    foreach (int idx in candidates)
                    {
                        var candidate = merged[idx];
                        if (!AreDistinctCompletedTakeaways(candidate, local))
                        {
                            matchedIdx = idx;
                            break;
                        }
                    }
                }

                if (matchedIdx >= 0)
                {
                    var cloud = merged[matchedIdx];
                    int cloudRank = OrderStatusRank(StrVal(cloud, "status"));
                    int localRank = OrderStatusRank(StrVal(local, "status"));
                    bool localWins = false;

                    if (localRank > cloudRank) localWins = true;
                    else if (localRank == cloudRank && localRank == 1)
                    {
                        int localItems = CountJsonItems(StrVal(local, "itemsJson"));
                        int cloudItems = CountJsonItems(StrVal(cloud, "itemsJson"));
                        if (localItems > cloudItems || (localItems == cloudItems && DoubleVal(local, "total") > DoubleVal(cloud, "total")))
                            localWins = true;
                    }

                    long keptId = LongVal(cloud, "id");
                    if (localWins)
                    {
                        var winner = new Dictionary<string, object?>(local) { ["id"] = keptId };
                        merged[matchedIdx] = winner;
                    }
                    if (localId != keptId && localId > 0) orderIdMap[localId] = keptId;
                }
                else
                {
                    long newId = ++maxId;
                    var clone = new Dictionary<string, object?>(local) { ["id"] = newId };
                    if (!indicesByKey.TryGetValue(key, out var list))
                    {
                        list = new List<int>();
                        indicesByKey[key] = list;
                    }
                    list.Add(merged.Count);
                    merged.Add(clone);
                    if (localId != newId && localId > 0) orderIdMap[localId] = newId;
                }
            }

            ReplaceTableRowsFromDicts(conn, tx, "orders", merged,
                new[] { "id", "tableId", "cashierId", "itemsJson", "total", "paymentMethod", "status", "createdAt", "completedAt", "discount", "notes", "shiftId" });

            // Remap foreign keys referencing renumbered orders so tables & debts never orphan!
            foreach (var kv in orderIdMap)
            {
                using (var cmd = new SqliteCommand("UPDATE tables SET currentOrderId = @newId WHERE currentOrderId = @oldId;", conn, tx))
                {
                    cmd.Parameters.AddWithValue("@newId", kv.Value);
                    cmd.Parameters.AddWithValue("@oldId", kv.Key);
                    cmd.ExecuteNonQuery();
                }
                using (var cmd = new SqliteCommand("UPDATE debts SET orderId = @newId WHERE orderId = @oldId;", conn, tx))
                {
                    cmd.Parameters.AddWithValue("@newId", kv.Value);
                    cmd.Parameters.AddWithValue("@oldId", kv.Key);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        private static void MergeExpensesInsideTransaction(SqliteConnection conn, SqliteTransaction tx, JsonElement cloudExpenses)
        {
            var localRows = ReadRows(conn, "SELECT id, shiftId, amount, description, createdAt, inventoryItemId, quantity FROM expenses ORDER BY id ASC;", tx);
            var cloudRows = ParseJsonRows(cloudExpenses);

            // Match by immutable (createdAt, shiftId) so edited local expenses aren't duplicated
            static string ExpenseKey(Dictionary<string, object?> r) =>
                string.Format(CultureInfo.InvariantCulture, "{0}|{1}", StrVal(r, "createdAt"), LongVal(r, "shiftId"));

            var merged = new List<Dictionary<string, object?>>(cloudRows);
            var seenKeys = new HashSet<string>(cloudRows.Select(ExpenseKey), StringComparer.Ordinal);
            long maxId = cloudRows.Count > 0 ? cloudRows.Max(r => LongVal(r, "id")) : 0;

            foreach (var local in localRows)
            {
                if (seenKeys.Add(ExpenseKey(local)))
                {
                    var clone = new Dictionary<string, object?>(local) { ["id"] = ++maxId };
                    merged.Add(clone);
                }
            }

            ReplaceTableRowsFromDicts(conn, tx, "expenses", merged,
                new[] { "id", "shiftId", "amount", "description", "createdAt", "inventoryItemId", "quantity" });
        }

        private static void MergeShiftsInsideTransaction(SqliteConnection conn, SqliteTransaction tx, JsonElement cloudShifts)
        {
            var localRows = ReadRows(conn, "SELECT id, cashierId, startTime, endTime, startingCash, endingCash, status, expectedCash, shortageOverage FROM shifts ORDER BY id ASC;", tx);
            var cloudRows = ParseJsonRows(cloudShifts);

            static string ShiftKey(Dictionary<string, object?> r) =>
                string.Format(CultureInfo.InvariantCulture, "{0}|{1}", StrVal(r, "startTime"), LongVal(r, "cashierId"));

            var merged = new List<Dictionary<string, object?>>(cloudRows.Count + localRows.Count);
            var indexByKey = new Dictionary<string, int>(StringComparer.Ordinal);
            long maxId = 0;

            foreach (var c in cloudRows)
            {
                long cid = LongVal(c, "id");
                if (cid > maxId) maxId = cid;
                indexByKey[ShiftKey(c)] = merged.Count;
                merged.Add(new Dictionary<string, object?>(c));
            }

            var shiftIdMap = new Dictionary<long, long>();
            foreach (var local in localRows)
            {
                long localId = LongVal(local, "id");
                string key = ShiftKey(local);

                if (indexByKey.TryGetValue(key, out int existingIdx))
                {
                    var cloud = merged[existingIdx];
                    long keptId = LongVal(cloud, "id");
                    bool localClosed = string.Equals(StrVal(local, "status"), "Closed", StringComparison.OrdinalIgnoreCase);
                    bool cloudClosed = string.Equals(StrVal(cloud, "status"), "Closed", StringComparison.OrdinalIgnoreCase);
                    if (localClosed && !cloudClosed)
                    {
                        merged[existingIdx] = new Dictionary<string, object?>(local) { ["id"] = keptId };
                    }
                    if (localId != keptId && localId > 0) shiftIdMap[localId] = keptId;
                }
                else
                {
                    long newId = ++maxId;
                    merged.Add(new Dictionary<string, object?>(local) { ["id"] = newId });
                    indexByKey[key] = merged.Count - 1;
                    if (localId != newId && localId > 0) shiftIdMap[localId] = newId;
                }
            }

            ReplaceTableRowsFromDicts(conn, tx, "shifts", merged,
                new[] { "id", "cashierId", "startTime", "endTime", "startingCash", "endingCash", "status", "expectedCash", "shortageOverage" });

            foreach (var kv in shiftIdMap)
            {
                foreach (var tbl in new[] { "orders", "expenses", "debt_payments" })
                {
                    using var cmd = new SqliteCommand($"UPDATE {tbl} SET shiftId = @newId WHERE shiftId = @oldId;", conn, tx);
                    cmd.Parameters.AddWithValue("@newId", kv.Value);
                    cmd.Parameters.AddWithValue("@oldId", kv.Key);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        private static void MergeTablesInsideTransaction(SqliteConnection conn, SqliteTransaction tx, JsonElement cloudTables)
        {
            var localRows = ReadRows(conn, "SELECT id, number, status, currentOrderId FROM tables ORDER BY id ASC;", tx);
            var cloudRows = ParseJsonRows(cloudTables);

            var activeOrderIds = new HashSet<long>();
            using (var cmd = new SqliteCommand("SELECT id FROM orders WHERE status = 'Active';", conn, tx))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read()) activeOrderIds.Add(r.GetInt64(0));
            }

            var merged = new List<Dictionary<string, object?>>(cloudRows.Count + localRows.Count);
            var indexByNumber = new Dictionary<long, int>();
            long maxId = 0;

            foreach (var c in cloudRows)
            {
                long cid = LongVal(c, "id");
                if (cid > maxId) maxId = cid;
                long num = LongVal(c, "number");
                indexByNumber[num] = merged.Count;
                merged.Add(new Dictionary<string, object?>(c));
            }

            foreach (var local in localRows)
            {
                long num = LongVal(local, "number");
                long localOrd = LongVal(local, "currentOrderId");
                bool localHasActiveOrder = string.Equals(StrVal(local, "status"), "Occupied", StringComparison.OrdinalIgnoreCase) &&
                                           localOrd > 0 && activeOrderIds.Contains(localOrd);

                if (indexByNumber.TryGetValue(num, out int idx))
                {
                    var cloud = merged[idx];
                    long cloudOrd = LongVal(cloud, "currentOrderId");
                    bool cloudHasActiveOrder = string.Equals(StrVal(cloud, "status"), "Occupied", StringComparison.OrdinalIgnoreCase) &&
                                               cloudOrd > 0 && activeOrderIds.Contains(cloudOrd);
                    if (!cloudHasActiveOrder && localHasActiveOrder)
                    {
                        cloud["status"] = "Occupied";
                        cloud["currentOrderId"] = localOrd;
                    }
                    else if (string.Equals(StrVal(cloud, "status"), "Occupied", StringComparison.OrdinalIgnoreCase) && cloudOrd > 0 && !activeOrderIds.Contains(cloudOrd) && !localHasActiveOrder)
                    {
                        cloud["status"] = "Free";
                        cloud["currentOrderId"] = null;
                    }
                }
                else
                {
                    var clone = new Dictionary<string, object?>(local) { ["id"] = ++maxId };
                    indexByNumber[num] = merged.Count;
                    merged.Add(clone);
                }
            }

            ReplaceTableRowsFromDicts(conn, tx, "tables", merged,
                new[] { "id", "number", "status", "currentOrderId" });
        }

        private static void MergeDebtsInsideTransaction(SqliteConnection conn, SqliteTransaction tx, JsonElement root)
        {
            static string DebtorKey(Dictionary<string, object?> r)
            {
                string phone = new string(StrVal(r, "phone").Where(char.IsDigit).ToArray());
                return !string.IsNullOrEmpty(phone) ? $"p:{phone}" : $"n:{StrVal(r, "name").Trim().ToLowerInvariant()}";
            }

            var localDebtors = ReadRows(conn, "SELECT id, name, phone, createdAt FROM debtors ORDER BY id ASC;", tx);
            var cloudDebtors = ParseJsonRows(root.GetProperty("debtors"));
            var localDebts = ReadRows(conn, "SELECT id, debtorId, orderId, amount, remainingAmount, notes, createdAt, status, loyaltyJson, COALESCE(loyaltyAwarded, 0) AS loyaltyAwarded FROM debts ORDER BY id ASC;", tx);
            var cloudDebts = ParseJsonRows(root.GetProperty("debts"));
            var localPayments = ReadRows(conn, "SELECT id, debtorId, debtId, amountPaid, paymentMethod, notes, paidAt, shiftId FROM debt_payments ORDER BY id ASC;", tx);
            var cloudPayments = ParseJsonRows(root.GetProperty("debt_payments"));
            var localAllocs = ReadRows(conn, "SELECT id, paymentId, debtId, allocatedAmount FROM debt_payment_allocations ORDER BY id ASC;", tx);
            var cloudAllocs = root.TryGetProperty("debt_payment_allocations", out var allocsEl) && allocsEl.ValueKind == JsonValueKind.Array
                ? ParseJsonRows(allocsEl)
                : new List<Dictionary<string, object?>>();

            // 1. Merge Debtors
            var mergedDebtors = new List<Dictionary<string, object?>>();
            var debtorIdx = new Dictionary<string, int>(StringComparer.Ordinal);
            var debtorIdMap = new Dictionary<long, long>();
            long maxDebtorId = 0;

            foreach (var c in cloudDebtors)
            {
                long cid = LongVal(c, "id");
                if (cid > maxDebtorId) maxDebtorId = cid;
                debtorIdx[DebtorKey(c)] = mergedDebtors.Count;
                mergedDebtors.Add(new Dictionary<string, object?>(c));
            }
            foreach (var l in localDebtors)
            {
                long lid = LongVal(l, "id");
                string k = DebtorKey(l);
                if (debtorIdx.TryGetValue(k, out int idx))
                {
                    debtorIdMap[lid] = LongVal(mergedDebtors[idx], "id");
                }
                else
                {
                    long nid = ++maxDebtorId;
                    debtorIdMap[lid] = nid;
                    debtorIdx[k] = mergedDebtors.Count;
                    mergedDebtors.Add(new Dictionary<string, object?>(l) { ["id"] = nid });
                }
            }

            // 2. Merge Debts
            static string DebtKey(Dictionary<string, object?> r, long mappedDebtorId) =>
                string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2}|{3:F2}",
                    mappedDebtorId, StrVal(r, "createdAt"), LongVal(r, "orderId"), DoubleVal(r, "amount"));

            var mergedDebts = new List<Dictionary<string, object?>>();
            var debtIdx = new Dictionary<string, int>(StringComparer.Ordinal);
            var debtIdMap = new Dictionary<long, long>();
            long maxDebtId = 0;

            foreach (var c in cloudDebts)
            {
                long cid = LongVal(c, "id");
                if (cid > maxDebtId) maxDebtId = cid;
                debtIdx[DebtKey(c, LongVal(c, "debtorId"))] = mergedDebts.Count;
                mergedDebts.Add(new Dictionary<string, object?>(c));
            }
            foreach (var l in localDebts)
            {
                long lid = LongVal(l, "id");
                long mappedDebtor = debtorIdMap.TryGetValue(LongVal(l, "debtorId"), out var md) ? md : LongVal(l, "debtorId");
                string k = DebtKey(l, mappedDebtor);
                if (debtIdx.TryGetValue(k, out int idx))
                {
                    var cloud = mergedDebts[idx];
                    long cid = LongVal(cloud, "id");
                    debtIdMap[lid] = cid;
                    double minRem = Math.Min(DoubleVal(cloud, "remainingAmount"), DoubleVal(l, "remainingAmount"));
                    cloud["remainingAmount"] = Math.Round(Math.Max(0, minRem), 2);
                    if (minRem <= 0.01 || string.Equals(StrVal(l, "status"), "Paid", StringComparison.OrdinalIgnoreCase))
                    {
                        cloud["status"] = "Paid";
                        cloud["remainingAmount"] = 0.0;
                    }
                    cloud["loyaltyAwarded"] = Math.Max(LongVal(cloud, "loyaltyAwarded"), LongVal(l, "loyaltyAwarded"));
                }
                else
                {
                    long nid = ++maxDebtId;
                    debtIdMap[lid] = nid;
                    var clone = new Dictionary<string, object?>(l) { ["id"] = nid, ["debtorId"] = mappedDebtor };
                    debtIdx[k] = mergedDebts.Count;
                    mergedDebts.Add(clone);
                }
            }

            // 3. Merge Payments
            static string PayKey(Dictionary<string, object?> r, long mappedDebtorId) =>
                string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2:F2}|{3}",
                    mappedDebtorId, StrVal(r, "paidAt"), DoubleVal(r, "amountPaid"), StrVal(r, "paymentMethod"));

            var mergedPayments = new List<Dictionary<string, object?>>();
            var payIdx = new Dictionary<string, int>(StringComparer.Ordinal);
            var payIdMap = new Dictionary<long, long>();
            long maxPayId = 0;

            foreach (var c in cloudPayments)
            {
                long cid = LongVal(c, "id");
                if (cid > maxPayId) maxPayId = cid;
                payIdx[PayKey(c, LongVal(c, "debtorId"))] = mergedPayments.Count;
                mergedPayments.Add(new Dictionary<string, object?>(c));
            }
            foreach (var l in localPayments)
            {
                long lid = LongVal(l, "id");
                long mappedDebtor = debtorIdMap.TryGetValue(LongVal(l, "debtorId"), out var md) ? md : LongVal(l, "debtorId");
                string k = PayKey(l, mappedDebtor);
                if (payIdx.TryGetValue(k, out int idx))
                {
                    payIdMap[lid] = LongVal(mergedPayments[idx], "id");
                }
                else
                {
                    long nid = ++maxPayId;
                    payIdMap[lid] = nid;
                    long oldDebtId = LongVal(l, "debtId");
                    object? mappedDebtId = oldDebtId > 0
                        ? (debtIdMap.TryGetValue(oldDebtId, out var mdi) ? mdi : oldDebtId)
                        : null;
                    var clone = new Dictionary<string, object?>(l) { ["id"] = nid, ["debtorId"] = mappedDebtor, ["debtId"] = mappedDebtId };
                    payIdx[k] = mergedPayments.Count;
                    mergedPayments.Add(clone);
                }
            }

            // 4. Merge Allocations
            var mergedAllocs = new List<Dictionary<string, object?>>(cloudAllocs);
            var allocSeen = new HashSet<string>(
                cloudAllocs.Select(a => $"{LongVal(a, "paymentId")}|{LongVal(a, "debtId")}"),
                StringComparer.Ordinal);
            long maxAllocId = cloudAllocs.Count > 0 ? cloudAllocs.Max(a => LongVal(a, "id")) : 0;

            foreach (var l in localAllocs)
            {
                long mp = payIdMap.TryGetValue(LongVal(l, "paymentId"), out var p) ? p : LongVal(l, "paymentId");
                long md = debtIdMap.TryGetValue(LongVal(l, "debtId"), out var d) ? d : LongVal(l, "debtId");
                if (allocSeen.Add($"{mp}|{md}"))
                {
                    mergedAllocs.Add(new Dictionary<string, object?>(l)
                    {
                        ["id"] = ++maxAllocId,
                        ["paymentId"] = mp,
                        ["debtId"] = md
                    });
                }
            }

            ReplaceTableRowsFromDicts(conn, tx, "debt_payment_allocations", mergedAllocs, new[] { "id", "paymentId", "debtId", "allocatedAmount" });
            ReplaceTableRowsFromDicts(conn, tx, "debt_payments", mergedPayments, new[] { "id", "debtorId", "debtId", "amountPaid", "paymentMethod", "notes", "paidAt", "shiftId" });
            ReplaceTableRowsFromDicts(conn, tx, "debts", mergedDebts, new[] { "id", "debtorId", "orderId", "amount", "remainingAmount", "notes", "createdAt", "status", "loyaltyJson", "loyaltyAwarded" });
            ReplaceTableRowsFromDicts(conn, tx, "debtors", mergedDebtors, new[] { "id", "name", "phone", "createdAt" });
        }

        private static void MergeInventoryInsideTransaction(SqliteConnection conn, SqliteTransaction tx, JsonElement cloudInv)
        {
            var localRows = ReadRows(conn, "SELECT id, nameAr, stockLevel, unit, minStockLevel FROM inventory ORDER BY id ASC;", tx);
            var cloudRows = ParseJsonRows(cloudInv);

            static string InvKey(Dictionary<string, object?> r) => StrVal(r, "nameAr").Trim().ToLowerInvariant();
            var merged = new List<Dictionary<string, object?>>();
            var idxByKey = new Dictionary<string, int>(StringComparer.Ordinal);
            long maxId = 0;

            foreach (var c in cloudRows)
            {
                long cid = LongVal(c, "id");
                if (cid > maxId) maxId = cid;
                idxByKey[InvKey(c)] = merged.Count;
                merged.Add(new Dictionary<string, object?>(c));
            }
            foreach (var l in localRows)
            {
                string k = InvKey(l);
                if (idxByKey.TryGetValue(k, out int idx))
                {
                    var cloud = merged[idx];
                    double cStock = Math.Max(0, DoubleVal(cloud, "stockLevel"));
                    double lStock = Math.Max(0, DoubleVal(l, "stockLevel"));
                    cloud["stockLevel"] = Math.Round(Math.Min(cStock, lStock), 3);
                }
                else
                {
                    merged.Add(new Dictionary<string, object?>(l) { ["id"] = ++maxId });
                    idxByKey[k] = merged.Count - 1;
                }
            }

            ReplaceTableRowsFromDicts(conn, tx, "inventory", merged, new[] { "id", "nameAr", "stockLevel", "unit", "minStockLevel" });
        }

        private static void MergeMenuInsideTransaction(SqliteConnection conn, SqliteTransaction tx, JsonElement root)
        {
            var localCats = ReadRows(conn, "SELECT id, nameAr, icon, isArchived, imagePath FROM categories ORDER BY id ASC;", tx);
            var cloudCats = ParseJsonRows(root.GetProperty("categories"));
            var localProds = ReadRows(conn, "SELECT id, nameAr, categoryId, price, unit, modifiersJson, isArchived, recipeJson, imagePath, sizesJson, COALESCE(redeemPoints, 0) AS redeemPoints, COALESCE(isVisibleOnMenu, 1) AS isVisibleOnMenu, COALESCE(isBestSeller, 0) AS isBestSeller, COALESCE(customerDescription, '') AS customerDescription FROM products ORDER BY id ASC;", tx);
            var cloudProds = ParseJsonRows(root.GetProperty("products"));

            static string NameKey(Dictionary<string, object?> r) => StrVal(r, "nameAr").Trim().ToLowerInvariant();

            var mergedCats = new List<Dictionary<string, object?>>();
            var catIdx = new Dictionary<string, int>(StringComparer.Ordinal);
            var catIdMap = new Dictionary<long, long>();
            long maxCatId = 0;

            foreach (var c in cloudCats)
            {
                long cid = LongVal(c, "id");
                if (cid > maxCatId) maxCatId = cid;
                catIdx[NameKey(c)] = mergedCats.Count;
                mergedCats.Add(new Dictionary<string, object?>(c));
            }
            foreach (var l in localCats)
            {
                long lid = LongVal(l, "id");
                string k = NameKey(l);
                if (catIdx.TryGetValue(k, out int idx))
                {
                    catIdMap[lid] = LongVal(mergedCats[idx], "id");
                }
                else
                {
                    long nid = ++maxCatId;
                    catIdMap[lid] = nid;
                    catIdx[k] = mergedCats.Count;
                    mergedCats.Add(new Dictionary<string, object?>(l) { ["id"] = nid });
                }
            }

            var mergedProds = new List<Dictionary<string, object?>>();
            var prodSeen = new HashSet<string>(StringComparer.Ordinal);
            long maxProdId = 0;

            foreach (var c in cloudProds)
            {
                long cid = LongVal(c, "id");
                if (cid > maxProdId) maxProdId = cid;
                prodSeen.Add($"{LongVal(c, "categoryId")}|{NameKey(c)}");
                var copy = new Dictionary<string, object?>(c);
                if (!copy.ContainsKey("redeemPoints") || copy["redeemPoints"] == null) copy["redeemPoints"] = 0;
                if (!copy.ContainsKey("isVisibleOnMenu") || copy["isVisibleOnMenu"] == null) copy["isVisibleOnMenu"] = 1;
                if (!copy.ContainsKey("isBestSeller") || copy["isBestSeller"] == null) copy["isBestSeller"] = 0;
                if (!copy.ContainsKey("customerDescription") || copy["customerDescription"] == null) copy["customerDescription"] = string.Empty;
                mergedProds.Add(copy);
            }
            foreach (var l in localProds)
            {
                long mappedCat = catIdMap.TryGetValue(LongVal(l, "categoryId"), out var mc) ? mc : LongVal(l, "categoryId");
                if (prodSeen.Add($"{mappedCat}|{NameKey(l)}"))
                {
                    mergedProds.Add(new Dictionary<string, object?>(l) { ["id"] = ++maxProdId, ["categoryId"] = mappedCat });
                }
            }

            ReplaceTableRowsFromDicts(conn, tx, "categories", mergedCats, new[] { "id", "nameAr", "icon", "isArchived", "imagePath" });
            ReplaceTableRowsFromDicts(conn, tx, "products", mergedProds, new[] { "id", "nameAr", "categoryId", "price", "unit", "modifiersJson", "isArchived", "recipeJson", "imagePath", "sizesJson", "redeemPoints", "isVisibleOnMenu", "isBestSeller", "customerDescription" });
        }

        private static void MergeAuditLogsInsideTransaction(SqliteConnection conn, SqliteTransaction tx, JsonElement cloudLogs)
        {
            var localRows = ReadRows(conn, "SELECT id, userId, username, action, details, createdAt FROM audit_logs ORDER BY id DESC LIMIT 500;", tx);
            var cloudRows = ParseJsonRows(cloudLogs);

            static string LogKey(Dictionary<string, object?> r) =>
                $"{StrVal(r, "createdAt")}|{StrVal(r, "username")}|{StrVal(r, "action")}|{StrVal(r, "details")}";

            var merged = new List<Dictionary<string, object?>>(cloudRows);
            var seenKeys = new HashSet<string>(cloudRows.Select(LogKey), StringComparer.Ordinal);
            long maxId = cloudRows.Count > 0 ? cloudRows.Max(r => LongVal(r, "id")) : 0;

            foreach (var local in localRows)
            {
                if (seenKeys.Add(LogKey(local)))
                {
                    var clone = new Dictionary<string, object?>(local) { ["id"] = ++maxId };
                    merged.Add(clone);
                }
            }

            if (merged.Count > 1000)
            {
                merged = merged.Skip(merged.Count - 1000).ToList();
            }

            ReplaceTableRowsFromDicts(conn, tx, "audit_logs", merged,
                new[] { "id", "userId", "username", "action", "details", "createdAt" });
        }

        private static List<Dictionary<string, object?>> ReadRows(SqliteConnection conn, string sql, SqliteTransaction? tx = null)
        {
            var rows = new List<Dictionary<string, object?>>();
            using var cmd = new SqliteCommand(sql, conn, tx);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var row = new Dictionary<string, object?>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }
                rows.Add(row);
            }
            return rows;
        }

        private static List<Dictionary<string, object?>> ParseJsonRows(JsonElement arr)
        {
            var list = new List<Dictionary<string, object?>>();
            if (arr.ValueKind != JsonValueKind.Array) return list;

            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in item.EnumerateObject())
                {
                    dict[prop.Name] = ExtractJsonValue(prop.Value);
                }
                list.Add(dict);
            }
            return list;
        }

        private static void ReplaceTableRows(SqliteConnection conn, SqliteTransaction tx, string tableName, JsonElement rowsArray, string[] columns)
        {
            var rows = rowsArray.ValueKind == JsonValueKind.Array ? ParseJsonRows(rowsArray) : new List<Dictionary<string, object?>>();
            ReplaceTableRowsFromDicts(conn, tx, tableName, rows, columns);
        }

        private static void ReplaceTableRowsFromDicts(SqliteConnection conn, SqliteTransaction tx, string tableName, List<Dictionary<string, object?>> rows, string[] columns)
        {
            using (var delCmd = new SqliteCommand($"DELETE FROM {tableName};", conn, tx))
            {
                delCmd.ExecuteNonQuery();
            }

            string colList = string.Join(", ", columns);
            string paramList = string.Join(", ", columns.Select(c => "@" + c));
            string insertSql = $"INSERT INTO {tableName} ({colList}) VALUES ({paramList});";

            long maxId = 0;
            using var insertCmd = new SqliteCommand(insertSql, conn, tx);
            var paramMap = new Dictionary<string, SqliteParameter>(StringComparer.OrdinalIgnoreCase);
            foreach (var col in columns)
            {
                var p = insertCmd.CreateParameter();
                p.ParameterName = "@" + col;
                insertCmd.Parameters.Add(p);
                paramMap[col] = p;
            }

            foreach (var row in rows)
            {
                foreach (var col in columns)
                {
                    row.TryGetValue(col, out var val);
                    paramMap[col].Value = val ?? DBNull.Value;
                }
                insertCmd.ExecuteNonQuery();

                long idVal = LongVal(row, "id");
                if (idVal > maxId) maxId = idVal;
            }

            // Keep sqlite_sequence ahead of imported IDs so future local inserts never collide
            try
            {
                using var seqCheck = new SqliteCommand("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='sqlite_sequence';", conn, tx);
                if (Convert.ToInt64(seqCheck.ExecuteScalar() ?? 0L) > 0)
                {
                    using var seqDel = new SqliteCommand("DELETE FROM sqlite_sequence WHERE name = @t;", conn, tx);
                    seqDel.Parameters.AddWithValue("@t", tableName);
                    seqDel.ExecuteNonQuery();

                    if (maxId > 0)
                    {
                        using var seqIns = new SqliteCommand("INSERT INTO sqlite_sequence (name, seq) VALUES (@t, @seq);", conn, tx);
                        seqIns.Parameters.AddWithValue("@t", tableName);
                        seqIns.Parameters.AddWithValue("@seq", maxId);
                        seqIns.ExecuteNonQuery();
                    }
                }
            }
            catch { }
        }

        private static void SetMetaInternal(SqliteConnection conn, SqliteTransaction? tx, string key, string value)
        {
            using var cmd = new SqliteCommand(
                "INSERT INTO app_meta (key, value) VALUES (@k, @v) ON CONFLICT(key) DO UPDATE SET value = excluded.value;",
                conn,
                tx);
            cmd.Parameters.AddWithValue("@k", key);
            cmd.Parameters.AddWithValue("@v", value);
            cmd.ExecuteNonQuery();
        }

        private static object? ExtractJsonValue(JsonElement el) => el.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => el.GetString(),
            JsonValueKind.True => 1L,
            JsonValueKind.False => 0L,
            JsonValueKind.Number => el.TryGetInt64(out long l) ? l : el.GetDouble(),
            _ => el.GetRawText()
        };

        private static string StrVal(Dictionary<string, object?> r, string key) =>
            r.TryGetValue(key, out var v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty : string.Empty;

        private static long LongVal(Dictionary<string, object?> r, string key)
        {
            if (!r.TryGetValue(key, out var v) || v == null) return 0;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch { return 0; }
        }

        private static double DoubleVal(Dictionary<string, object?> r, string key)
        {
            if (!r.TryGetValue(key, out var v) || v == null) return 0;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return 0; }
        }
    }
}
