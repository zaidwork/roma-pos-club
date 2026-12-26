using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using DoubleShoter.Models;
using DoubleShoter.Helpers;

namespace DoubleShoter.DataAccess
{
    public partial class DatabaseHelper
    {
        private static string DbPath => DoubleShoter.Helpers.AppPaths.DbPath;
        private static string ConnectionString => $"Data Source={DbPath};Foreign Keys=True;Default Timeout=5";

        private static SqliteConnection OpenConnection()
        {
            var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using (var pragmaCmd = new SqliteCommand("PRAGMA busy_timeout = 5000; PRAGMA synchronous = NORMAL; PRAGMA temp_store = MEMORY; PRAGMA cache_size = -4000;", connection))
            {
                pragmaCmd.ExecuteNonQuery();
            }
            return connection;
        }

        private static int? GetActiveShiftIdInternal(SqliteConnection connection, SqliteTransaction? transaction = null)
        {
            using var cmd = new SqliteCommand("SELECT id FROM shifts WHERE status = 'Open' ORDER BY id DESC LIMIT 1", connection, transaction);
            var res = cmd.ExecuteScalar();
            return (res != null && res != DBNull.Value) ? Convert.ToInt32(res) : (int?)null;
        }

        private static void DeductInventoryForItems(SqliteConnection connection, SqliteTransaction transaction, IEnumerable<OrderItem> items)
        {
            var itemList = items.Where(i => i.ProductId > 0 && i.Quantity > 0).ToList();
            if (itemList.Count == 0) return;

            var distinctIds = itemList.Select(i => i.ProductId).Distinct().ToList();
            var recipesByProduct = new Dictionary<int, string>();

            // Batch-load recipes in a single parameterized query (eliminates N+1 inside write transaction)
            var paramNames = distinctIds.Select((_, idx) => $"@p{idx}").ToList();
            using (var cmd = new SqliteCommand($"SELECT id, recipeJson FROM products WHERE id IN ({string.Join(",", paramNames)})", connection, transaction))
            {
                for (int i = 0; i < distinctIds.Count; i++)
                    cmd.Parameters.AddWithValue(paramNames[i], distinctIds[i]);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    recipesByProduct[reader.GetInt32(0)] = reader.IsDBNull(1) ? "{}" : reader.GetString(1);
                }
            }

            // Aggregate total deduction per ingredientId
            var deductions = new Dictionary<int, double>();
            foreach (var item in itemList)
            {
                if (!recipesByProduct.TryGetValue(item.ProductId, out var recipeJson) || string.IsNullOrWhiteSpace(recipeJson))
                    continue;
                Dictionary<string, double>? recipe = null;
                try { recipe = JsonSerializer.Deserialize<Dictionary<string, double>>(recipeJson); } catch { }
                if (recipe == null) continue;

                foreach (var kvp in recipe)
                {
                    if (int.TryParse(kvp.Key, out int ingredientId) && double.IsFinite(kvp.Value) && kvp.Value > 0)
                    {
                        double delta = kvp.Value * item.Quantity;
                        deductions[ingredientId] = deductions.TryGetValue(ingredientId, out double cur) ? cur + delta : delta;
                    }
                }
            }

            foreach (var kvp in deductions)
            {
                using var cmd = new SqliteCommand("UPDATE inventory SET stockLevel = MAX(0, stockLevel - @deduction) WHERE id = @id", connection, transaction);
                cmd.Parameters.AddWithValue("@deduction", kvp.Value);
                cmd.Parameters.AddWithValue("@id", kvp.Key);
                cmd.ExecuteNonQuery();
            }
        }

        public static void InitializeDatabase()
        {
            // Create DB directory if needed
            var dir = Path.GetDirectoryName(DbPath);
            if (dir != null && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            // Perform database self-healing check on startup (only on explicit SQLite corruption)
            PerformDatabaseSelfHealing();

            // Run automatic daily backup using SQLite Online Backup API (WAL-safe)
            RunAutomaticBackup();

            using (var connection = OpenConnection())
            {
                // Enable WAL mode (Write-Ahead Logging), Memory-Mapped I/O (up to 256MB), auto-checkpoint
                using (var pragmaCmd = new SqliteCommand("PRAGMA journal_mode=WAL; PRAGMA mmap_size=268435456; PRAGMA wal_autocheckpoint=1000;", connection))
                {
                    pragmaCmd.ExecuteNonQuery();
                }

                // Check and configure auto_vacuum to INCREMENTAL
                int currentAutoVacuum = 0;
                using (var getVacuumCmd = new SqliteCommand("PRAGMA auto_vacuum;", connection))
                {
                    var val = getVacuumCmd.ExecuteScalar();
                    if (val != null)
                    {
                        currentAutoVacuum = Convert.ToInt32(val);
                    }
                }
                if (currentAutoVacuum != 2) // 2 is INCREMENTAL
                {
                    using (var setVacuumCmd = new SqliteCommand("PRAGMA auto_vacuum = INCREMENTAL; VACUUM;", connection))
                    {
                        setVacuumCmd.ExecuteNonQuery();
                    }
                }

                // Run incremental vacuum on startup to clean up leftover space (limit to 50 pages)
                using (var incVacuumCmd = new SqliteCommand("PRAGMA incremental_vacuum(50);", connection))
                {
                    incVacuumCmd.ExecuteNonQuery();
                }

                // Run checkpoint to flush WAL pages to the main database file
                using (var pragmaCkpt = new SqliteCommand("PRAGMA wal_checkpoint(PASSIVE);", connection))
                {
                    pragmaCkpt.ExecuteNonQuery();
                }

                // Optimize query plans based on table sizes/statistics
                using (var pragmaOpt = new SqliteCommand("PRAGMA optimize;", connection))
                {
                    pragmaOpt.ExecuteNonQuery();
                }

                // 1. Create tables
                string createTablesSql = @"
                    CREATE TABLE IF NOT EXISTS users (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        username TEXT NOT NULL,
                        pin TEXT NOT NULL UNIQUE,
                        role TEXT NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS categories (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        nameAr TEXT NOT NULL,
                        icon TEXT NOT NULL,
                        isArchived INTEGER DEFAULT 0
                    );

                    CREATE TABLE IF NOT EXISTS products (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        nameAr TEXT NOT NULL,
                        categoryId INTEGER NOT NULL,
                        price REAL NOT NULL,
                        unit TEXT NOT NULL,
                        modifiersJson TEXT NOT NULL DEFAULT '[]',
                        isArchived INTEGER DEFAULT 0,
                        recipeJson TEXT NOT NULL DEFAULT '{}'
                    );

                    CREATE TABLE IF NOT EXISTS inventory (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        nameAr TEXT NOT NULL,
                        stockLevel REAL NOT NULL,
                        unit TEXT NOT NULL,
                        minStockLevel REAL NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS tables (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        number INTEGER NOT NULL UNIQUE,
                        status TEXT NOT NULL DEFAULT 'Free',
                        currentOrderId INTEGER NULL
                    );

                    CREATE TABLE IF NOT EXISTS orders (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        tableId INTEGER NOT NULL,
                        cashierId INTEGER NOT NULL,
                        itemsJson TEXT NOT NULL DEFAULT '[]',
                        total REAL NOT NULL,
                        paymentMethod TEXT NOT NULL DEFAULT 'Cash',
                        status TEXT NOT NULL DEFAULT 'Active',
                        createdAt TEXT NOT NULL,
                        completedAt TEXT NULL
                    );

                    CREATE TABLE IF NOT EXISTS shifts (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        cashierId INTEGER NOT NULL,
                        startTime TEXT NOT NULL,
                        endTime TEXT NULL,
                        startingCash REAL NOT NULL,
                        endingCash REAL NULL,
                        status TEXT NOT NULL DEFAULT 'Open'
                    );

                    CREATE TABLE IF NOT EXISTS expenses (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        shiftId INTEGER NOT NULL,
                        amount REAL NOT NULL,
                        description TEXT NOT NULL,
                        createdAt TEXT NOT NULL,
                        inventoryItemId INTEGER NULL,
                        quantity REAL DEFAULT 0
                    );

                    CREATE TABLE IF NOT EXISTS debtors (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        name TEXT NOT NULL UNIQUE,
                        phone TEXT NULL,
                        createdAt TEXT NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS debts (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        debtorId INTEGER NOT NULL,
                        orderId INTEGER NULL,
                        amount REAL NOT NULL,
                        remainingAmount REAL NOT NULL,
                        notes TEXT NULL,
                        createdAt TEXT NOT NULL,
                        status TEXT NOT NULL DEFAULT 'Pending',
                        FOREIGN KEY(debtorId) REFERENCES debtors(id)
                    );

                    CREATE TABLE IF NOT EXISTS debt_payments (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        debtorId INTEGER NOT NULL,
                        debtId INTEGER NULL,
                        amountPaid REAL NOT NULL,
                        paymentMethod TEXT NOT NULL DEFAULT 'Cash',
                        notes TEXT NULL,
                        paidAt TEXT NOT NULL,
                        shiftId INTEGER NULL,
                        FOREIGN KEY(debtorId) REFERENCES debtors(id),
                        FOREIGN KEY(debtId) REFERENCES debts(id),
                        FOREIGN KEY(shiftId) REFERENCES shifts(id)
                    );

                    CREATE TABLE IF NOT EXISTS audit_logs (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        userId INTEGER NOT NULL,
                        username TEXT NOT NULL,
                        action TEXT NOT NULL,
                        details TEXT NOT NULL,
                        createdAt TEXT NOT NULL
                    );



                    -- Index optimizations to support 100k+ transactions smoothly
                    CREATE INDEX IF NOT EXISTS idx_debts_debtorId ON debts(debtorId);
                    CREATE INDEX IF NOT EXISTS idx_debt_payments_debtorId ON debt_payments(debtorId);
                    CREATE INDEX IF NOT EXISTS idx_debt_payments_debtId ON debt_payments(debtId);

                    CREATE INDEX IF NOT EXISTS idx_orders_createdAt ON orders(createdAt);
                    CREATE INDEX IF NOT EXISTS idx_orders_completedAt ON orders(completedAt);
                    CREATE INDEX IF NOT EXISTS idx_orders_tableId_status ON orders(tableId, status);
                    CREATE INDEX IF NOT EXISTS idx_orders_cashierId ON orders(cashierId);
                    
                    CREATE INDEX IF NOT EXISTS idx_shifts_cashierId ON shifts(cashierId);
                    CREATE INDEX IF NOT EXISTS idx_shifts_status ON shifts(status);
                    CREATE INDEX IF NOT EXISTS idx_shifts_startTime ON shifts(startTime);
                    
                    CREATE INDEX IF NOT EXISTS idx_expenses_shiftId ON expenses(shiftId);
                    
                    CREATE INDEX IF NOT EXISTS idx_products_categoryId ON products(categoryId);
                    CREATE INDEX IF NOT EXISTS idx_products_isArchived ON products(isArchived);
                    CREATE INDEX IF NOT EXISTS idx_products_cat_archived ON products(categoryId, isArchived);
                    CREATE INDEX IF NOT EXISTS idx_orders_status_created ON orders(status, createdAt DESC);

                    
                    CREATE INDEX IF NOT EXISTS idx_categories_isArchived ON categories(isArchived);
                    CREATE INDEX IF NOT EXISTS idx_audit_logs_createdAt ON audit_logs(createdAt);
                    CREATE INDEX IF NOT EXISTS idx_audit_logs_userId ON audit_logs(userId);
                    CREATE INDEX IF NOT EXISTS idx_debt_payments_shiftId ON debt_payments(shiftId);
                    CREATE INDEX IF NOT EXISTS idx_debts_debtorId_status ON debts(debtorId, status);

                    CREATE TABLE IF NOT EXISTS app_meta (
                        key TEXT PRIMARY KEY,
                        value TEXT NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS debt_payment_allocations (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        paymentId INTEGER NOT NULL,
                        debtId INTEGER NOT NULL,
                        allocatedAmount REAL NOT NULL
                    );
                    CREATE INDEX IF NOT EXISTS idx_dpa_paymentId ON debt_payment_allocations(paymentId);

                    CREATE TABLE IF NOT EXISTS pending_loyalty_awards (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        idempotencyKey TEXT NOT NULL UNIQUE,
                        customerId INTEGER NOT NULL,
                        customerName TEXT NOT NULL DEFAULT '',
                        orderTotal REAL NOT NULL DEFAULT 0,
                        orderId INTEGER NOT NULL DEFAULT 0,
                        tableNumber INTEGER NOT NULL DEFAULT 0,
                        cashierName TEXT NOT NULL DEFAULT 'كاشير',
                        redeemedRewardId INTEGER NULL,
                        itemsJson TEXT NOT NULL DEFAULT '[]',
                        itemsSummary TEXT NOT NULL DEFAULT '',
                        scannedAtIso TEXT NOT NULL DEFAULT '',
                        visitNote TEXT NULL,
                        redeemOnly INTEGER NOT NULL DEFAULT 0,
                        attempts INTEGER NOT NULL DEFAULT 0,
                        lastError TEXT NULL,
                        createdAt TEXT NOT NULL
                    );
                    CREATE INDEX IF NOT EXISTS idx_pla_createdAt ON pending_loyalty_awards(id ASC);
                ";

                using (var command = new SqliteCommand(createTablesSql, connection))
                {
                    command.ExecuteNonQuery();
                }

                // Add imagePath, sizesJson, shiftId, and metadata columns if they do not exist
                AddColumnIfNotExists(connection, "categories", "imagePath", "TEXT NULL");
                AddColumnIfNotExists(connection, "products", "imagePath", "TEXT NULL");
                AddColumnIfNotExists(connection, "products", "sizesJson", "TEXT NOT NULL DEFAULT '[]'");
                AddColumnIfNotExists(connection, "expenses", "inventoryItemId", "INTEGER NULL");
                AddColumnIfNotExists(connection, "expenses", "quantity", "REAL DEFAULT 0");
                AddColumnIfNotExists(connection, "orders", "discount", "REAL DEFAULT 0");
                AddColumnIfNotExists(connection, "orders", "notes", "TEXT NULL");
                AddColumnIfNotExists(connection, "orders", "shiftId", "INTEGER NULL");
                AddColumnIfNotExists(connection, "shifts", "expectedCash", "REAL DEFAULT 0");
                AddColumnIfNotExists(connection, "shifts", "shortageOverage", "REAL DEFAULT 0");
                AddColumnIfNotExists(connection, "users", "rating", "REAL DEFAULT 5.0");
                AddColumnIfNotExists(connection, "users", "evaluationNotes", "TEXT NULL");
                AddColumnIfNotExists(connection, "debts", "loyaltyJson", "TEXT NULL");
                AddColumnIfNotExists(connection, "debts", "loyaltyAwarded", "INTEGER DEFAULT 0");
                AddColumnIfNotExists(connection, "products", "redeemPoints", "INTEGER NOT NULL DEFAULT 0");
                AddColumnIfNotExists(connection, "products", "isVisibleOnMenu", "INTEGER NOT NULL DEFAULT 1");
                AddColumnIfNotExists(connection, "products", "isBestSeller", "INTEGER NOT NULL DEFAULT 0");
                AddColumnIfNotExists(connection, "products", "customerDescription", "TEXT NOT NULL DEFAULT ''");
                AddColumnIfNotExists(connection, "pending_loyalty_awards", "pointsSpent", "INTEGER NOT NULL DEFAULT 0");
                AddColumnIfNotExists(connection, "pending_loyalty_awards", "walletSpent", "REAL NOT NULL DEFAULT 0");
                AddColumnIfNotExists(connection, "pending_loyalty_awards", "redeemedItemName", "TEXT NULL");

                using (var shiftIdxCmd = new SqliteCommand("CREATE INDEX IF NOT EXISTS idx_orders_shiftId ON orders(shiftId);", connection))
                {
                    shiftIdxCmd.ExecuteNonQuery();
                }

                // Clean up any legacy database rows with ID values exceeding 32-bit signed integer limits (now safely AFTER tables exist)
                using (var cleanupTransaction = connection.BeginTransaction())
                {
                    try
                    {
                        using (var cmd = new SqliteCommand("UPDATE tables SET status = 'Free', currentOrderId = NULL WHERE currentOrderId > 2147483647;", connection, cleanupTransaction)) { cmd.ExecuteNonQuery(); }
                        using (var cmd = new SqliteCommand("DELETE FROM debts WHERE orderId > 2147483647;", connection, cleanupTransaction)) { cmd.ExecuteNonQuery(); }
                        using (var cmd = new SqliteCommand("DELETE FROM debt_payments WHERE id > 2147483647 OR shiftId > 2147483647;", connection, cleanupTransaction)) { cmd.ExecuteNonQuery(); }
                        using (var cmd = new SqliteCommand("DELETE FROM orders WHERE id > 2147483647;", connection, cleanupTransaction)) { cmd.ExecuteNonQuery(); }
                        using (var cmd = new SqliteCommand("DELETE FROM products WHERE id > 2147483647;", connection, cleanupTransaction)) { cmd.ExecuteNonQuery(); }
                        using (var cmd = new SqliteCommand("DELETE FROM categories WHERE id > 2147483647;", connection, cleanupTransaction)) { cmd.ExecuteNonQuery(); }
                        cleanupTransaction.Commit();
                    }
                    catch (Exception exCleanup)
                    {
                        cleanupTransaction.Rollback();
                        System.Diagnostics.Debug.WriteLine($"Failed to execute startup database cleanup: {exCleanup.Message}");
                    }
                }

                // 2. Seed default data ONLY if database is empty (fresh install)
                SeedData(connection);

                bool isProductsTableEmpty = false;
                using (var prodCountCmd = new SqliteCommand("SELECT COUNT(*) FROM products;", connection))
                {
                    isProductsTableEmpty = Convert.ToInt64(prodCountCmd.ExecuteScalar() ?? 0L) == 0;
                }
                if (isProductsTableEmpty)
                {
                    ApplyRomaMenuFromJson(connection, overwriteExisting: false);
                }

                // One-time non-destructive printed-menu patch (runs ONCE per existing shop DB, never overwrites future Admin edits!)
                ApplyPrintedMenuOneTimePatch(connection, wasFreshInstall: isProductsTableEmpty);

                // Auto-migrate previous default admin name to Hussein
                using (var updateAdminCmd = new SqliteCommand("UPDATE users SET username = 'حسين (مدير)' WHERE username = 'أحمد (مدير)';", connection))
                {
                    updateAdminCmd.ExecuteNonQuery();
                }

                // 3. Transactional Data Protection (Zero-Wipe Guarantee):
                // All sales, orders, debts, shifts, and expenses are protected 100% from any automated wipe.

                // 4. Ensure 31 tables exist (Table 1 to Table 31) in a single transaction
                using (var tableTx = connection.BeginTransaction())
                {
                    for (int t = 1; t <= 31; t++)
                    {
                        using var tableCmd = new SqliteCommand("INSERT OR IGNORE INTO tables (number, status) VALUES (@num, 'Free');", connection, tableTx);
                        tableCmd.Parameters.AddWithValue("@num", t);
                        tableCmd.ExecuteNonQuery();
                    }
                    tableTx.Commit();
                }
            }
        }

        /// <summary>
        /// Creates an immediate, atomic, WAL-safe SQLite Online Backup right before an OTA upgrade.
        /// Never skips even if today's daily backup already exists, ensuring zero data loss.
        /// </summary>
        public static string? CreatePreUpdateBackup(string targetVersion)
        {
            try
            {
                if (!File.Exists(DbPath)) return null;

                string backupsDir = Path.Combine(DoubleShoter.Helpers.AppPaths.AppDataFolder, "AutoBackups");
                if (!Directory.Exists(backupsDir))
                {
                    Directory.CreateDirectory(backupsDir);
                }

                string safeVersion = new string((targetVersion ?? "next").Where(c => char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-').ToArray());
                if (string.IsNullOrWhiteSpace(safeVersion)) safeVersion = "next";

                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                string backupFilePath = Path.Combine(backupsDir, $"preupdate_v{safeVersion}_{stamp}.db");
                string tempBackupPath = backupFilePath + ".tmp";

                try
                {
                    if (File.Exists(tempBackupPath)) File.Delete(tempBackupPath);
                    using (var source = new SqliteConnection($"Data Source={DbPath};Mode=ReadOnly;Pooling=False"))
                    using (var destination = new SqliteConnection($"Data Source={tempBackupPath};Pooling=False"))
                    {
                        source.Open();
                        destination.Open();
                        source.BackupDatabase(destination);
                    }
                    File.Move(tempBackupPath, backupFilePath, true);
                    System.Diagnostics.Debug.WriteLine($"Created pre-update WAL-safe backup: {backupFilePath}");
                    return backupFilePath;
                }
                catch
                {
                    if (File.Exists(tempBackupPath)) { try { File.Delete(tempBackupPath); } catch { } }
                    throw;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CreatePreUpdateBackup failed: {ex.Message}");
                throw;
            }
        }

        public static void RunAutomaticBackup()
        {
            try
            {
                string backupsDir = Path.Combine(DoubleShoter.Helpers.AppPaths.AppDataFolder, "AutoBackups");
                if (!Directory.Exists(backupsDir))
                {
                    Directory.CreateDirectory(backupsDir);
                }

                string todayStr = DateTime.Now.ToString("yyyy_MM_dd", System.Globalization.CultureInfo.InvariantCulture);
                string backupFileName = $"autobackup_{todayStr}.db";
                string backupFilePath = Path.Combine(backupsDir, backupFileName);

                // Check if backup has already been made today; use SQLite Online Backup API (WAL-safe, atomic)
                if (!File.Exists(backupFilePath) && File.Exists(DbPath))
                {
                    string tempBackupPath = backupFilePath + ".tmp";
                    try
                    {
                        if (File.Exists(tempBackupPath)) File.Delete(tempBackupPath);
                        using (var source = new SqliteConnection($"Data Source={DbPath};Mode=ReadOnly;Pooling=False"))
                        using (var destination = new SqliteConnection($"Data Source={tempBackupPath};Pooling=False"))
                        {
                            source.Open();
                            destination.Open();
                            source.BackupDatabase(destination);
                        }
                        File.Move(tempBackupPath, backupFilePath, true);
                        System.Diagnostics.Debug.WriteLine($"Created daily WAL-safe backup: {backupFileName}");
                    }
                    catch
                    {
                        if (File.Exists(tempBackupPath)) { try { File.Delete(tempBackupPath); } catch { } }
                        throw;
                    }
                }

                // Clean up backups older than 30 days
                var dirInfo = new DirectoryInfo(backupsDir);
                var files = dirInfo.GetFiles("autobackup_*.db");
                DateTime cutoffDate = DateTime.Now.AddDays(-30);

                foreach (var file in files)
                {
                    try
                    {
                        // File name format: autobackup_yyyy_MM_dd.db
                        string datePart = file.Name.Replace("autobackup_", "").Replace(".db", "");
                        if (DateTime.TryParseExact(datePart, "yyyy_MM_dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime backupDate))
                        {
                            if (backupDate < cutoffDate)
                            {
                                file.Delete();
                                System.Diagnostics.Debug.WriteLine($"Deleted old backup: {file.Name}");
                            }
                        }
                    }
                    catch (Exception fileEx)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to process old backup file {file.Name}: {fileEx.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error running automatic backups: {ex.Message}");
            }
        }

        public static bool CheckAvailableDiskSpace(out long freeBytes)
        {
            freeBytes = 0;
            try
            {
                string appDrive = Path.GetPathRoot(DoubleShoter.Helpers.AppPaths.AppDataFolder) ?? "C:\\";
                var driveInfo = new DriveInfo(appDrive);
                freeBytes = driveInfo.AvailableFreeSpace;
                
                // 500 MB limit
                long minBytes = 500L * 1024 * 1024; 
                return freeBytes >= minBytes;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error checking disk space: {ex.Message}");
                // If checking fails, assume OK to avoid blocking startup, but log it
                return true; 
            }
        }

        public static void PerformDatabaseSelfHealing()
        {
            if (!File.Exists(DbPath)) return;

            bool isCorrupt = false;
            try
            {
                using (var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False"))
                {
                    connection.Open();
                    using (var cmd = new SqliteCommand("PRAGMA integrity_check(1);", connection))
                    {
                        var result = cmd.ExecuteScalar()?.ToString();
                        if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                        {
                            isCorrupt = true;
                        }
                    }
                }
            }
            catch (SqliteException sqlEx) when (sqlEx.SqliteErrorCode == 11 || sqlEx.SqliteErrorCode == 26)
            {
                // Only SQLITE_CORRUPT (11) and SQLITE_NOTADB (26) indicate actual file corruption.
                // Never treat transient SQLITE_BUSY / antivirus locks / IO errors as corruption!
                System.Diagnostics.Debug.WriteLine($"Database explicitly corrupt (SQLite code {sqlEx.SqliteErrorCode}): {sqlEx.Message}");
                isCorrupt = true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Integrity check skipped due to non-corruption transient error: {ex.Message}");
                return;
            }

            if (isCorrupt)
            {
                try
                {
                    string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                    string baseDir = Path.GetDirectoryName(DbPath) ?? AppPaths.AppDataFolder;
                    string corruptBackupPath = Path.Combine(baseDir, $"ROMA_Cafe_corrupt_{timestamp}.db");

                    // Clear SQLite connection pools before moving database files
                    SqliteConnection.ClearAllPools();
                    GC.Collect();
                    GC.WaitForPendingFinalizers();

                    // Find latest VERIFIED healthy automatic backup BEFORE touching main DB
                    string backupsDir = Path.Combine(AppPaths.AppDataFolder, "AutoBackups");
                    FileInfo? verifiedBackup = null;
                    if (Directory.Exists(backupsDir))
                    {
                        var backupFiles = new DirectoryInfo(backupsDir)
                            .GetFiles("autobackup_*.db")
                            .OrderByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase);

                        foreach (var file in backupFiles)
                        {
                            try
                            {
                                using var testConn = new SqliteConnection($"Data Source={file.FullName};Mode=ReadOnly;Pooling=False");
                                testConn.Open();
                                using var testCmd = new SqliteCommand("PRAGMA integrity_check(1);", testConn);
                                if (string.Equals(testCmd.ExecuteScalar()?.ToString(), "ok", StringComparison.OrdinalIgnoreCase))
                                {
                                    verifiedBackup = file;
                                    break;
                                }
                            }
                            catch { }
                        }
                    }

                    // Preserve corrupt DB AND its -wal/-shm files (never permanently delete WAL before backup)
                    if (File.Exists(DbPath)) File.Move(DbPath, corruptBackupPath);
                    string walPath = DbPath + "-wal";
                    string shmPath = DbPath + "-shm";
                    if (File.Exists(walPath)) File.Move(walPath, corruptBackupPath + "-wal");
                    if (File.Exists(shmPath)) File.Move(shmPath, corruptBackupPath + "-shm");

                    if (verifiedBackup != null)
                    {
                        File.Copy(verifiedBackup.FullName, DbPath, true);

                        string logPath = DoubleShoter.Helpers.AppPaths.LogPath;
                        string logText = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] DATABASE SELF-HEALING ACTIVATED\n" +
                                         $"Main database was corrupt. Preserved corrupt files at: {corruptBackupPath}\n" +
                                         $"Successfully restored verified healthy database from backup: {verifiedBackup.Name}\n" +
                                         new string('=', 80) + "\n";
                        try { File.AppendAllText(logPath, logText); } catch { }
                    }
                }
                catch (Exception exRecovery)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to execute database self-healing recovery: {exRecovery.Message}");
                }
            }
        }

        public static void RunWeeklyMaintenance()
        {
            try
            {
                string flagPath = Path.Combine(AppPaths.AppDataFolder, "weekly_maint.flag");
                bool needsMaintenance = true;

                if (File.Exists(flagPath))
                {
                    string content = File.ReadAllText(flagPath);
                    if (DateTime.TryParseExact(content.Trim(), "yyyy_MM_dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime lastMaintDate))
                    {
                        if ((DateTime.Now.Date - lastMaintDate.Date).TotalDays < 7)
                        {
                            needsMaintenance = false;
                        }
                    }
                }

                if (needsMaintenance)
                {
                    using (var connection = new SqliteConnection(ConnectionString))
                    {
                        connection.Open();
                        
                        // Rebuild all indexes to optimize query execution plans
                        using (var cmdReindex = new SqliteCommand("REINDEX;", connection))
                        {
                            cmdReindex.ExecuteNonQuery();
                        }

                        // Collect statistics about tables and indexes for the query planner
                        using (var cmdAnalyze = new SqliteCommand("ANALYZE;", connection))
                        {
                            cmdAnalyze.ExecuteNonQuery();
                        }
                    }

                    File.WriteAllText(flagPath, DateTime.Now.ToString("yyyy_MM_dd"));
                    System.Diagnostics.Debug.WriteLine("Weekly SQLite reindexing and analysis maintenance completed successfully.");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to run weekly database maintenance: {ex.Message}");
            }
        }

        private static void AddColumnIfNotExists(SqliteConnection connection, string tableName, string columnName, string columnType)
        {
            bool exists = false;
            using (var cmd = new SqliteCommand($"PRAGMA table_info({tableName})", connection))
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (reader.GetString(1).Equals(columnName, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
            }

            if (!exists)
            {
                using (var cmd = new SqliteCommand($"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnType}", connection))
                {
                    cmd.ExecuteNonQuery();
                }
            }
        }

        private static void SeedData(SqliteConnection connection)
        {
            // Seed Users
            long userCount = 0;
            using (var checkCmd = new SqliteCommand("SELECT COUNT(*) FROM users", connection))
            {
                userCount = (long)(checkCmd.ExecuteScalar() ?? 0L);
            }

            if (userCount == 0)
            {
                using (var insertUser = new SqliteCommand(@"
                    INSERT INTO users (username, pin, role) VALUES 
                    ('حسين (مدير)', '1234', 'Admin');", connection))
                {
                    insertUser.ExecuteNonQuery();
                }

                using (var insertInventory = new SqliteCommand(@"
                    INSERT INTO inventory (nameAr, stockLevel, unit, minStockLevel) VALUES 
                    ('حبوب القهوة', 5000, 'Grams', 500),
                    ('حليب كامل الدسم', 10000, 'ml', 1000),
                    ('برتقال', 100, 'Pieces', 10);", connection))
                {
                    insertInventory.ExecuteNonQuery();
                }

                // Seed Categories & Products from embedded Roma Menu
                ApplyRomaMenuFromJson(connection);
            }
        }

        public static void ApplyRomaMenuFromJson(SqliteConnection connection, bool overwriteExisting = false)
        {
            try
            {
                string json = string.Empty;
                var assembly = System.Reflection.Assembly.GetExecutingAssembly();
                using (var stream = assembly.GetManifestResourceStream("DoubleShoter.roma_menu.json"))
                {
                    if (stream != null)
                    {
                        using var reader = new StreamReader(stream);
                        json = reader.ReadToEnd();
                    }
                }

                if (string.IsNullOrEmpty(json))
                {
                    string appDataPath = Path.Combine(DoubleShoter.Helpers.AppPaths.AppDataFolder, "roma_menu.json");
                    if (File.Exists(appDataPath))
                    {
                        json = File.ReadAllText(appDataPath);
                    }
                }

                if (string.IsNullOrEmpty(json))
                {
                    string localPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "roma_menu.json");
                    if (File.Exists(localPath))
                    {
                        json = File.ReadAllText(localPath);
                    }
                }

                if (string.IsNullOrEmpty(json)) return;

                using var doc = System.Text.Json.JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (!root.TryGetProperty("categories", out var catsEl) || !root.TryGetProperty("products", out var prodsEl))
                {
                    return;
                }

                string catSql = overwriteExisting
                    ? @"INSERT INTO categories (id, nameAr, icon, isArchived, imagePath)
                        VALUES (@id, @nameAr, @icon, @isArchived, @imagePath)
                        ON CONFLICT(id) DO UPDATE SET
                            nameAr = excluded.nameAr,
                            icon = excluded.icon,
                            isArchived = excluded.isArchived,
                            imagePath = COALESCE(excluded.imagePath, categories.imagePath);"
                    : @"INSERT INTO categories (id, nameAr, icon, isArchived, imagePath)
                        VALUES (@id, @nameAr, @icon, @isArchived, @imagePath)
                        ON CONFLICT(id) DO NOTHING;";

                string prodSql = overwriteExisting
                    ? @"INSERT INTO products (id, nameAr, categoryId, price, unit, modifiersJson, isArchived, recipeJson, imagePath, sizesJson)
                        VALUES (@id, @nameAr, @categoryId, @price, @unit, @modifiersJson, @isArchived, @recipeJson, @imagePath, @sizesJson)
                        ON CONFLICT(id) DO UPDATE SET
                            nameAr = excluded.nameAr,
                            categoryId = excluded.categoryId,
                            price = excluded.price,
                            unit = excluded.unit,
                            modifiersJson = excluded.modifiersJson,
                            isArchived = excluded.isArchived,
                            recipeJson = excluded.recipeJson,
                            imagePath = COALESCE(excluded.imagePath, products.imagePath),
                            sizesJson = excluded.sizesJson;"
                    : @"INSERT INTO products (id, nameAr, categoryId, price, unit, modifiersJson, isArchived, recipeJson, imagePath, sizesJson)
                        VALUES (@id, @nameAr, @categoryId, @price, @unit, @modifiersJson, @isArchived, @recipeJson, @imagePath, @sizesJson)
                        ON CONFLICT(id) DO NOTHING;";

                using var transaction = connection.BeginTransaction();
                try
                {
                    // Insert Categories
                    foreach (var cat in catsEl.EnumerateArray())
                    {
                        int id = cat.TryGetProperty("id", out var idCatEl) ? idCatEl.GetInt32() : 0;
                        string nameAr = cat.TryGetProperty("nameAr", out var naEl) ? naEl.GetString() ?? "" : (cat.TryGetProperty("name_ar", out var naEl2) ? naEl2.GetString() ?? "" : "");
                        string icon = cat.TryGetProperty("icon", out var icEl) ? icEl.GetString() ?? "Coffee" : "Coffee";
                        int isArchived = cat.TryGetProperty("isArchived", out var archEl) ? archEl.GetInt32() : 0;
                        string? imagePath = cat.TryGetProperty("imagePath", out var imgEl) && imgEl.ValueKind == System.Text.Json.JsonValueKind.String ? imgEl.GetString() : null;

                        using var insertCat = new SqliteCommand(catSql, connection, transaction);
                        insertCat.Parameters.AddWithValue("@id", id);
                        insertCat.Parameters.AddWithValue("@nameAr", nameAr);
                        insertCat.Parameters.AddWithValue("@icon", icon);
                        insertCat.Parameters.AddWithValue("@isArchived", isArchived);
                        insertCat.Parameters.AddWithValue("@imagePath", (object?)imagePath ?? DBNull.Value);
                        insertCat.ExecuteNonQuery();
                    }

                    // Insert Products
                    int defaultProdId = 1;
                    foreach (var prod in prodsEl.EnumerateArray())
                    {
                        int id = prod.TryGetProperty("id", out var idEl) ? idEl.GetInt32() : defaultProdId;
                        defaultProdId = Math.Max(defaultProdId + 1, id + 1);
                        string nameAr = prod.TryGetProperty("nameAr", out var pnaEl) ? pnaEl.GetString() ?? "" : (prod.TryGetProperty("name_ar", out var pnaEl2) ? pnaEl2.GetString() ?? "" : "");
                        int categoryId = prod.GetProperty("categoryId").GetInt32();
                        double price = prod.GetProperty("price").GetDouble();
                        string unit = prod.TryGetProperty("unit", out var unitEl) ? unitEl.GetString() ?? "Pieces" : "Pieces";
                        
                        string modifiersJson = "[]";
                        if (prod.TryGetProperty("modifiersJson", out var modEl))
                        {
                            if (modEl.ValueKind == System.Text.Json.JsonValueKind.String)
                                modifiersJson = modEl.GetString() ?? "[]";
                            else if (modEl.ValueKind == System.Text.Json.JsonValueKind.Array)
                                modifiersJson = modEl.GetRawText();
                        }
                        else if (prod.TryGetProperty("modifiers", out var modArrEl) && modArrEl.ValueKind == System.Text.Json.JsonValueKind.Array)
                        {
                            modifiersJson = modArrEl.GetRawText();
                        }

                        int isArchived = prod.TryGetProperty("isArchived", out var archEl) ? archEl.GetInt32() : 0;
                        string recipeJson = prod.TryGetProperty("recipeJson", out var recEl) ? recEl.GetString() ?? "{}" : "{}";
                        string? imagePath = prod.TryGetProperty("imagePath", out var imgEl) && imgEl.ValueKind == System.Text.Json.JsonValueKind.String ? imgEl.GetString() : null;
                        
                        string sizesJson = "[]";
                        if (prod.TryGetProperty("sizesJson", out var szEl))
                        {
                            if (szEl.ValueKind == System.Text.Json.JsonValueKind.String)
                                sizesJson = szEl.GetString() ?? "[]";
                            else if (szEl.ValueKind == System.Text.Json.JsonValueKind.Array)
                                sizesJson = szEl.GetRawText();
                        }
                        else if (prod.TryGetProperty("sizes", out var szArrEl) && szArrEl.ValueKind == System.Text.Json.JsonValueKind.Array)
                        {
                            sizesJson = szArrEl.GetRawText();
                        }

                        using var insertProd = new SqliteCommand(prodSql, connection, transaction);
                        insertProd.Parameters.AddWithValue("@id", id);
                        insertProd.Parameters.AddWithValue("@nameAr", nameAr);
                        insertProd.Parameters.AddWithValue("@categoryId", categoryId);
                        insertProd.Parameters.AddWithValue("@price", price);
                        insertProd.Parameters.AddWithValue("@unit", unit);
                        insertProd.Parameters.AddWithValue("@modifiersJson", modifiersJson);
                        insertProd.Parameters.AddWithValue("@isArchived", isArchived);
                        insertProd.Parameters.AddWithValue("@recipeJson", recipeJson);
                        insertProd.Parameters.AddWithValue("@imagePath", (object?)imagePath ?? DBNull.Value);
                        insertProd.Parameters.AddWithValue("@sizesJson", sizesJson);
                        insertProd.ExecuteNonQuery();
                    }

                    transaction.Commit();
                }
                catch
                {
                    transaction.Rollback();
                    throw;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ApplyRomaMenuFromJson error: {ex.Message}");
            }
        }

        private const string OfficialMenuVersion = "v3.0_mojito4";
        private const string PrintedMenuPatchKey = "menu_patch_2026_12_printed_v1";

        private static void ApplyPrintedMenuOneTimePatch(SqliteConnection connection, bool wasFreshInstall)
        {
            try
            {
                using (var checkCmd = new SqliteCommand("SELECT value FROM app_meta WHERE key = @k;", connection))
                {
                    checkCmd.Parameters.AddWithValue("@k", PrintedMenuPatchKey);
                    var val = checkCmd.ExecuteScalar() as string;
                    if (string.Equals(val, "applied", StringComparison.Ordinal))
                    {
                        return; // Already applied once — NEVER touch Admin-edited menu again!
                    }
                }

                if (wasFreshInstall)
                {
                    using var markFresh = new SqliteCommand("INSERT INTO app_meta (key, value) VALUES (@k, 'applied') ON CONFLICT(key) DO UPDATE SET value = 'applied';", connection);
                    markFresh.Parameters.AddWithValue("@k", PrintedMenuPatchKey);
                    markFresh.ExecuteNonQuery();
                    return;
                }

                string json = string.Empty;
                var assembly = System.Reflection.Assembly.GetExecutingAssembly();
                using (var stream = assembly.GetManifestResourceStream("DoubleShoter.roma_menu.json"))
                {
                    if (stream != null)
                    {
                        using var reader = new StreamReader(stream);
                        json = reader.ReadToEnd();
                    }
                }
                if (string.IsNullOrEmpty(json)) return;

                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("products", out var prodsEl)) return;

                var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var nameCmd = new SqliteCommand("SELECT TRIM(nameAr) FROM products;", connection))
                using (var r = nameCmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        if (!r.IsDBNull(0)) existingNames.Add(r.GetString(0).Trim());
                    }
                }

                const string mojito4Sizes = "[{\"name\": \"XL\", \"price\": 12.0}, {\"name\": \"BLU\", \"price\": 10.0}, {\"name\": \"SODA\", \"price\": 10.0}, {\"name\": \"Sprite\", \"price\": 10.0}]";
                const string ml1215 = "[{\"name\": \"وسط (M)\", \"price\": 12.0}, {\"name\": \"كبير (L)\", \"price\": 15.0}]";
                const string ml1013 = "[{\"name\": \"وسط (M)\", \"price\": 10.0}, {\"name\": \"كبير (L)\", \"price\": 13.0}]";
                const string ml1012 = "[{\"name\": \"وسط (M)\", \"price\": 10.0}, {\"name\": \"كبير (L)\", \"price\": 12.0}]";
                const string ml810 = "[{\"name\": \"وسط (M)\", \"price\": 8.0}, {\"name\": \"كبير (L)\", \"price\": 10.0}]";
                const string ml57 = "[{\"name\": \"وسط (M)\", \"price\": 5.0}, {\"name\": \"كبير (L)\", \"price\": 7.0}]";
                const string sl1217 = "[{\"name\": \"صغير (S)\", \"price\": 12.0}, {\"name\": \"كبير (L)\", \"price\": 17.0}]";

                var targetedUpdates = new Dictionary<string, (double Price, string SizesJson)>(StringComparer.OrdinalIgnoreCase)
                {
                    ["اسبريسو"] = (5.0, ml57),
                    ["كورتادو"] = (8.0, ml810),
                    ["مكياتو"] = (8.0, ml810),
                    ["هوت ماكرون"] = (10.0, ml1012),
                    ["آيس لاتيه"] = (12.0, ml1215),
                    ["آيس كوفي"] = (12.0, ml1215),
                    ["آيس فانيلا"] = (12.0, ml1215),
                    ["آيس سبانش لاتيه"] = (12.0, ml1215),
                    ["آيس شوكليت"] = (12.0, ml1215),
                    ["آيس فرنش فانيلا"] = (12.0, ml1215),
                    ["آيس سولتد كراميل"] = (12.0, ml1215),
                    ["ميلك شيك كورنيتو"] = (12.0, ml1215),
                    ["ميلك شيك كيندر"] = (12.0, ml1215),
                    ["ميلك شيك كندر"] = (12.0, ml1215),
                    ["سموذي برتقال"] = (10.0, ml1013),
                    ["سموذي بلوبيري"] = (10.0, ml1013),
                    ["سموذي رازبيري"] = (10.0, ml1013),
                    ["سموذي كيوي"] = (10.0, ml1013),
                    ["براونيز"] = (15.0, "[]"),
                    ["أرجيلة سهم وقرفة"] = (18.0, "[]"),
                    ["سلطة سيزر"] = (17.0, "[]"),
                    ["سلطة كينوا"] = (17.0, "[]"),
                    ["سلطة معكرونة"] = (17.0, "[]"),
                    ["سلطة يونانية"] = (17.0, "[]"),
                    ["سلطة تبولة"] = (10.0, "[]"),
                    ["ساندويش شنيتسل"] = (12.0, sl1217),
                    ["ساندويش فاهيتا"] = (12.0, sl1217)
                };

                using var tx = connection.BeginTransaction();
                try
                {
                    // 1. Insert any missing printed-menu products without colliding with existing IDs or duplicating by name
                    foreach (var prod in prodsEl.EnumerateArray())
                    {
                        string nameAr = (prod.TryGetProperty("nameAr", out var naEl) ? naEl.GetString() ?? "" : "").Trim();
                        if (string.IsNullOrEmpty(nameAr) || existingNames.Contains(nameAr)) continue;

                        int categoryId = prod.GetProperty("categoryId").GetInt32();
                        double price = prod.GetProperty("price").GetDouble();
                        string unit = prod.TryGetProperty("unit", out var uEl) ? uEl.GetString() ?? "Pieces" : "Pieces";
                        string modifiersJson = prod.TryGetProperty("modifiersJson", out var mEl) ? (mEl.GetString() ?? "[]") : "[]";
                        string sizesJson = prod.TryGetProperty("sizesJson", out var sEl) ? (sEl.GetString() ?? "[]") : "[]";
                        string recipeJson = prod.TryGetProperty("recipeJson", out var rEl) ? (rEl.GetString() ?? "{}") : "{}";
                        string? imagePath = prod.TryGetProperty("imagePath", out var iEl) && iEl.ValueKind == System.Text.Json.JsonValueKind.String ? iEl.GetString() : null;

                        using var ins = new SqliteCommand(@"
                            INSERT INTO products (nameAr, categoryId, price, unit, modifiersJson, isArchived, recipeJson, imagePath, sizesJson)
                            VALUES (@name, @cat, @price, @unit, @mods, 0, @recipe, @img, @sizes);", connection, tx);
                        ins.Parameters.AddWithValue("@name", nameAr);
                        ins.Parameters.AddWithValue("@cat", categoryId);
                        ins.Parameters.AddWithValue("@price", price);
                        ins.Parameters.AddWithValue("@unit", unit);
                        ins.Parameters.AddWithValue("@mods", modifiersJson);
                        ins.Parameters.AddWithValue("@recipe", recipeJson);
                        ins.Parameters.AddWithValue("@img", (object?)imagePath ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@sizes", sizesJson);
                        ins.ExecuteNonQuery();
                        existingNames.Add(nameAr);
                    }

                    // 2. Update all Mojito flavors (category 5) to the 4 official types: XL (12), BLU (10), SODA (10), Sprite (10)
                    using (var updMojito = new SqliteCommand("UPDATE products SET price = 10.0, sizesJson = @sizes WHERE categoryId = 5;", connection, tx))
                    {
                        updMojito.Parameters.AddWithValue("@sizes", mojito4Sizes);
                        updMojito.ExecuteNonQuery();
                    }

                    // 3. Apply targeted price & size updates matching the printed ROMA menu
                    foreach (var kv in targetedUpdates)
                    {
                        using var upd = new SqliteCommand("UPDATE products SET price = @price, sizesJson = @sizes WHERE TRIM(nameAr) = @name;", connection, tx);
                        upd.Parameters.AddWithValue("@price", kv.Value.Price);
                        upd.Parameters.AddWithValue("@sizes", kv.Value.SizesJson);
                        upd.Parameters.AddWithValue("@name", kv.Key);
                        upd.ExecuteNonQuery();
                    }

                    // 4. Stamp one-time patch flag so this migration NEVER runs a second time
                    using (var markCmd = new SqliteCommand("INSERT INTO app_meta (key, value) VALUES (@k, 'applied') ON CONFLICT(key) DO UPDATE SET value = 'applied';", connection, tx))
                    {
                        markCmd.Parameters.AddWithValue("@k", PrintedMenuPatchKey);
                        markCmd.ExecuteNonQuery();
                    }

                    tx.Commit();
                    if (HasLocalBusinessData())
                    {
                        MarkDomainDirty("menu");
                    }
                }
                catch
                {
                    tx.Rollback();
                    throw;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ApplyPrintedMenuOneTimePatch error: {ex.Message}");
            }
        }

        public static bool EnsureOfficialMenuMigrated(SqliteConnection? existingConnection = null, bool force = false)
        {
            void DoMigration(SqliteConnection conn)
            {
                bool alreadyMigrated = false;
                if (!force)
                {
                    using var metaCmd = new SqliteCommand("SELECT value FROM app_meta WHERE key = 'official_menu_version'", conn);
                    var val = metaCmd.ExecuteScalar() as string;
                    alreadyMigrated = string.Equals(val, OfficialMenuVersion, StringComparison.Ordinal);
                }

                if (!force && alreadyMigrated)
                {
                    return; // Never re-run or overwrite owner edits/archives once version is applied!
                }

                bool dbEmpty = false;
                using (var cmd = new SqliteCommand("SELECT COUNT(*) FROM products", conn))
                {
                    dbEmpty = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L) == 0;
                }

                // Only seed when DB is truly empty (never overwrite or re-insert items over an Admin-managed menu!)
                if (dbEmpty)
                {
                    ApplyRomaMenuFromJson(conn, overwriteExisting: false);

                    using var setMeta = new SqliteCommand("INSERT INTO app_meta (key, value) VALUES ('official_menu_version', @ver) ON CONFLICT(key) DO UPDATE SET value = excluded.value;", conn);
                    setMeta.Parameters.AddWithValue("@ver", OfficialMenuVersion);
                    setMeta.ExecuteNonQuery();
                }
            }

            try
            {
                if (existingConnection != null)
                {
                    DoMigration(existingConnection);
                }
                else
                {
                    using var conn = OpenConnection();
                    DoMigration(conn);
                }
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error during official menu migration: {ex.Message}");
                return false;
            }
        }

        #region User Queries
        public static User? Authenticate(string pin)
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var cmd = new SqliteCommand("SELECT id, username, pin, role, rating, evaluationNotes FROM users WHERE pin = @pin", connection))
                {
                    cmd.Parameters.AddWithValue("@pin", pin);
                    using (var reader = cmd.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            return new User
                            {
                                Id = reader.GetInt32(0),
                                Username = reader.GetString(1),
                                Pin = reader.GetString(2),
                                Role = reader.GetString(3),
                                Rating = reader.IsDBNull(4) ? 5.0 : reader.GetDouble(4),
                                EvaluationNotes = reader.IsDBNull(5) ? string.Empty : reader.GetString(5)
                            };
                        }
                    }
                }
            }
            return null;
        }

        public static List<User> GetUsers()
        {
            var list = new List<User>();
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var cmd = new SqliteCommand("SELECT id, username, pin, role, rating, evaluationNotes FROM users", connection))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        list.Add(new User
                        {
                            Id = reader.GetInt32(0),
                            Username = reader.GetString(1),
                            Pin = reader.GetString(2),
                            Role = reader.GetString(3),
                            Rating = reader.IsDBNull(4) ? 5.0 : reader.GetDouble(4),
                            EvaluationNotes = reader.IsDBNull(5) ? string.Empty : reader.GetString(5)
                        });
                    }
                }
            }
            return list;
        }

        public static void SaveUser(User user)
        {
            string normalizedPin = NumberParser.NormalizeDigits(user.Pin);
            if (string.IsNullOrWhiteSpace(normalizedPin) || normalizedPin.Length < 4 || normalizedPin.Length > 8 || !normalizedPin.All(char.IsAsciiDigit))
            {
                throw new ArgumentException("رمز الدخول (PIN) يجب أن يتكون من 4 إلى 8 أرقام إنجليزية فقط.");
            }
            user.Pin = normalizedPin;

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                // Prevent PIN prefix collisions (e.g. '1234' locking out '123456') and duplicates
                using (var pinCheck = new SqliteCommand("SELECT id, username, pin FROM users WHERE id != @id", connection, transaction))
                {
                    pinCheck.Parameters.AddWithValue("@id", user.Id);
                    using var r = pinCheck.ExecuteReader();
                    while (r.Read())
                    {
                        string existingPin = r.GetString(2);
                        if (existingPin == normalizedPin)
                            throw new InvalidOperationException("رمز الدخول (PIN) مستخدم بالفعل لموظف آخر.");
                        if (existingPin.StartsWith(normalizedPin, StringComparison.Ordinal) || normalizedPin.StartsWith(existingPin, StringComparison.Ordinal))
                            throw new InvalidOperationException($"رمز الدخول يتعارض مع بداية رمز الموظف ({r.GetString(1)}). يرجى اختيار رمز مختلف.");
                    }
                }

                // Prevent demoting the sole remaining Admin (permanent system lockout)
                if (user.Id != 0 && !string.Equals(user.Role, "Admin", StringComparison.OrdinalIgnoreCase))
                {
                    using var adminCheck = new SqliteCommand("SELECT COUNT(*) FROM users WHERE role = 'Admin' AND id != @id", connection, transaction);
                    adminCheck.Parameters.AddWithValue("@id", user.Id);
                    long otherAdmins = Convert.ToInt64(adminCheck.ExecuteScalar() ?? 0L);
                    if (otherAdmins == 0)
                    {
                        throw new InvalidOperationException("لا يمكن تغيير صلاحية المدير الوحيد في النظام لتفادي إغلاق لوحة الإدارة.");
                    }
                }

                string sql = user.Id == 0
                    ? "INSERT INTO users (username, pin, role, rating, evaluationNotes) VALUES (@username, @pin, @role, @rating, @notes)"
                    : "UPDATE users SET username = @username, pin = @pin, role = @role, rating = @rating, evaluationNotes = @notes WHERE id = @id";
                using (var cmd = new SqliteCommand(sql, connection, transaction))
                {
                    if (user.Id != 0) cmd.Parameters.AddWithValue("@id", user.Id);
                    cmd.Parameters.AddWithValue("@username", user.Username.Trim());
                    cmd.Parameters.AddWithValue("@pin", user.Pin);
                    cmd.Parameters.AddWithValue("@role", user.Role);
                    cmd.Parameters.AddWithValue("@rating", user.Rating);
                    cmd.Parameters.AddWithValue("@notes", (object?)user.EvaluationNotes ?? DBNull.Value);
                    cmd.ExecuteNonQuery();
                }

                transaction.Commit();
                // NOTE: 'users' is strictly local per device (never synced), so changing a local PIN must NOT mark business domains dirty!
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        public static void UpdateUserEvaluation(int userId, double rating, string notes)
        {
            using var connection = OpenConnection();
            using var cmd = new SqliteCommand("UPDATE users SET rating = @rating, evaluationNotes = @notes WHERE id = @id", connection);
            cmd.Parameters.AddWithValue("@id", userId);
            cmd.Parameters.AddWithValue("@rating", rating);
            cmd.Parameters.AddWithValue("@notes", (object?)notes ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        public static void DeleteUser(int userId)
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                using (var adminCheck = new SqliteCommand("SELECT role FROM users WHERE id = @id", connection, transaction))
                {
                    adminCheck.Parameters.AddWithValue("@id", userId);
                    var role = adminCheck.ExecuteScalar() as string;
                    if (string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase))
                    {
                        using var cntCmd = new SqliteCommand("SELECT COUNT(*) FROM users WHERE role = 'Admin' AND id != @id", connection, transaction);
                        cntCmd.Parameters.AddWithValue("@id", userId);
                        if (Convert.ToInt64(cntCmd.ExecuteScalar() ?? 0L) == 0)
                            throw new InvalidOperationException("لا يمكن حذف المدير الوحيد في النظام.");
                    }
                }

                using (var shiftCheck = new SqliteCommand("SELECT COUNT(*) FROM shifts WHERE cashierId = @id AND status = 'Open'", connection, transaction))
                {
                    shiftCheck.Parameters.AddWithValue("@id", userId);
                    if (Convert.ToInt64(shiftCheck.ExecuteScalar() ?? 0L) > 0)
                        throw new InvalidOperationException("لا يمكن حذف موظف يمتلك وردية مفتوحة حالياً. يرجى إغلاق الوردية أولاً.");
                }

                using (var cmd = new SqliteCommand("DELETE FROM users WHERE id = @id", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@id", userId);
                    cmd.ExecuteNonQuery();
                }

                transaction.Commit();
                // NOTE: 'users' is strictly local per device (never synced).
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }
        #endregion

        #region Categories
        public static List<Category> GetCategories()
        {
            var list = new List<Category>();
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var cmd = new SqliteCommand("SELECT id, nameAr, icon, isArchived, imagePath FROM categories WHERE isArchived = 0 ORDER BY CASE WHEN nameAr LIKE '%ثلاج%' THEN 0 ELSE 1 END, id ASC", connection))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        list.Add(new Category
                        {
                            Id = reader.GetInt32(0),
                            NameAr = reader.GetString(1),
                            Icon = reader.GetString(2),
                            IsArchived = reader.GetInt32(3) == 1,
                            ImagePath = reader.IsDBNull(4) ? null : reader.GetString(4)
                        });
                    }
                }
            }
            return list;
        }

        public static void SaveCategory(Category cat)
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        long catId = cat.Id;
                        string sql = cat.Id == 0 
                            ? "INSERT INTO categories (nameAr, icon, isArchived, imagePath) VALUES (@name, @icon, @archived, @imagePath); SELECT last_insert_rowid();" 
                            : "UPDATE categories SET nameAr = @name, icon = @icon, isArchived = @archived, imagePath = @imagePath WHERE id = @id";
                        using (var cmd = new SqliteCommand(sql, connection, transaction))
                        {
                            if (cat.Id != 0)
                            {
                                cmd.Parameters.AddWithValue("@id", cat.Id);
                            }
                            cmd.Parameters.AddWithValue("@name", cat.NameAr);
                            cmd.Parameters.AddWithValue("@icon", cat.Icon);
                            cmd.Parameters.AddWithValue("@archived", cat.IsArchived ? 1 : 0);
                            cmd.Parameters.AddWithValue("@imagePath", (object?)cat.ImagePath ?? DBNull.Value);
                            
                            if (cat.Id == 0)
                            {
                                catId = (long)(cmd.ExecuteScalar() ?? 0L);
                                cat.Id = (int)catId;
                            }
                            else
                            {
                                cmd.ExecuteNonQuery();
                            }
                        }

                        transaction.Commit();
                        MarkDomainDirty("menu");
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        public static void EnsureFridgeDrinksCategoryAndProducts(SqliteConnection? existingConnection = null)
        {
            void ExecuteSeeding(SqliteConnection connection)
            {
                int categoryId = 0;
                // 1. Check or Insert "مشروبات ثلاجة"
                using (var checkCatCmd = new SqliteCommand("SELECT id FROM categories WHERE nameAr LIKE '%مشروبات ثلاجة%' OR nameAr LIKE '%مشروبات ثلاجه%' LIMIT 1", connection))
                {
                    var res = checkCatCmd.ExecuteScalar();
                    if (res != null && res != DBNull.Value)
                    {
                        categoryId = Convert.ToInt32(res);
                    }
                }

                if (categoryId == 0)
                {
                    using (var insertCatCmd = new SqliteCommand(@"
                        INSERT INTO categories (nameAr, icon, isArchived, imagePath) 
                        VALUES ('مشروبات ثلاجة', 'Fridge', 0, 'https://www.nicepng.com/png/full/537-5374648_plastic-bottle-clipart-fizzy-drinks-plastic-bottle-png.png');
                        SELECT last_insert_rowid();", connection))
                    {
                        categoryId = Convert.ToInt32(insertCatCmd.ExecuteScalar());
                    }
                }

                // 2. Define the 7 products with their images, prices, and sizes
                var fridgeProducts = new[]
                {
                    new
                    {
                        Name = "مي",
                        BasePrice = 2.0,
                        Sizes = new[] { new ProductSize { Name = "صغير", Price = 2.0 }, new ProductSize { Name = "كبير", Price = 4.0 } },
                        ImageUrl = "https://www.nicepng.com/png/full/537-5374648_plastic-bottle-clipart-fizzy-drinks-plastic-bottle-png.png"
                    },
                    new
                    {
                        Name = "كولا مشكل",
                        BasePrice = 4.0,
                        Sizes = new[] { new ProductSize { Name = "عادي", Price = 4.0 }, new ProductSize { Name = "مع ثلج", Price = 5.0 } },
                        ImageUrl = "https://encrypted-tbn0.gstatic.com/images?q=tbn:ANd9GcRa_khCNT7ERKIMLJc_9AT26uMhvmSTz4x_Q61Z48IQDA&s=10"
                    },
                    new
                    {
                        Name = "بلو داي",
                        BasePrice = 5.0,
                        Sizes = new[] { new ProductSize { Name = "عادي", Price = 5.0 }, new ProductSize { Name = "مع ثلج", Price = 7.0 } },
                        ImageUrl = "https://dokkanplus.com/storage/product/E0DwL01zrzfUXBwxglJvU45ahYK1usQkTS0r8p1L.png"
                    },
                    new
                    {
                        Name = "بلو",
                        BasePrice = 5.0,
                        Sizes = new[] { new ProductSize { Name = "عادي", Price = 5.0 }, new ProductSize { Name = "مع ثلج", Price = 7.0 } },
                        ImageUrl = "https://dokkanplus.com/storage/product/wInZPnlSfDYgRYTF0dPsqtgu2BlvNYgvFvwptnYW.jpg"
                    },
                    new
                    {
                        Name = "بلو نعنع",
                        BasePrice = 5.0,
                        Sizes = new[] { new ProductSize { Name = "عادي", Price = 5.0 }, new ProductSize { Name = "مع ثلج", Price = 7.0 } },
                        ImageUrl = "https://dokkanplus.com/storage/product/VrhwIv5DKxdyf5LNeDUkLnPj2JelFDkX3u0MgQQy.jpg"
                    },
                    new
                    {
                        Name = "اكس ال",
                        BasePrice = 6.0,
                        Sizes = new[] { new ProductSize { Name = "عادي", Price = 6.0 }, new ProductSize { Name = "مع ثلج", Price = 8.0 } },
                        ImageUrl = "https://encrypted-tbn0.gstatic.com/images?q=tbn:ANd9GcSE330qseYX0wKQPqYqOAh35JPm-H_a2nKee2CJuVlyWEs__995pIhoP7Q&s=10"
                    },
                    new
                    {
                        Name = "صودا",
                        BasePrice = 3.0,
                        Sizes = new[] { new ProductSize { Name = "عادي", Price = 3.0 }, new ProductSize { Name = "مع ثلج", Price = 5.0 } },
                        ImageUrl = "https://dokkanplus.com/storage/product/vZpCmfxiFlct0ALlhIxljlpnxT2Nh3mFvErGICOD.jpg"
                    }
                };

                foreach (var p in fridgeProducts)
                {
                    string sizesJson = System.Text.Json.JsonSerializer.Serialize(p.Sizes);
                    string modsJson = System.Text.Json.JsonSerializer.Serialize(new[] { "مع ثلج", "بدون ثلج", "ليمون إضافي" });

                    int existingProdId = 0;
                    using (var checkProdCmd = new SqliteCommand("SELECT id FROM products WHERE nameAr = @name LIMIT 1", connection))
                    {
                        checkProdCmd.Parameters.AddWithValue("@name", p.Name);
                        var pres = checkProdCmd.ExecuteScalar();
                        if (pres != null && pres != DBNull.Value)
                        {
                            existingProdId = Convert.ToInt32(pres);
                        }
                    }

                    if (existingProdId == 0)
                    {
                        using var insertCmd = new SqliteCommand(@"
                            INSERT INTO products (nameAr, categoryId, price, unit, modifiersJson, isArchived, recipeJson, imagePath, sizesJson)
                            VALUES (@name, @catId, @price, 'Pieces', @mods, 0, '{}', @imagePath, @sizesJson)", connection);
                        insertCmd.Parameters.AddWithValue("@name", p.Name);
                        insertCmd.Parameters.AddWithValue("@catId", categoryId);
                        insertCmd.Parameters.AddWithValue("@price", p.BasePrice);
                        insertCmd.Parameters.AddWithValue("@mods", modsJson);
                        insertCmd.Parameters.AddWithValue("@imagePath", p.ImageUrl);
                        insertCmd.Parameters.AddWithValue("@sizesJson", sizesJson);
                        insertCmd.ExecuteNonQuery();
                    }
                    // Never overwrite existing fridge drinks — preserves owner price, image, and archive edits!
                }
            }

            try
            {
                if (existingConnection != null)
                {
                    ExecuteSeeding(existingConnection);
                }
                else
                {
                    using (var conn = new SqliteConnection(ConnectionString))
                    {
                        conn.Open();
                        ExecuteSeeding(conn);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error seeding fridge drinks: {ex.Message}");
            }
        }
        #endregion

        #region Products
        public static List<Product> GetProducts(bool includeArchived = false)
        {
            var list = new List<Product>();
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                string sql;
                if (!includeArchived)
                {
                    sql = @"
                        SELECT p.id, p.nameAr, p.categoryId, p.price, p.unit, p.modifiersJson, p.isArchived, p.recipeJson, p.imagePath, p.sizesJson,
                               COALESCE(p.redeemPoints, 0), COALESCE(p.isVisibleOnMenu, 1), COALESCE(p.isBestSeller, 0), COALESCE(p.customerDescription, '')
                        FROM products p
                        LEFT JOIN categories c ON p.categoryId = c.id
                        WHERE p.isArchived = 0 AND (c.isArchived IS NULL OR c.isArchived = 0)
                        ORDER BY CASE WHEN c.nameAr LIKE '%ثلاج%' THEN 0 ELSE 1 END, p.id ASC";
                }
                else
                {
                    sql = @"
                        SELECT p.id, p.nameAr, p.categoryId, p.price, p.unit, p.modifiersJson, p.isArchived, p.recipeJson, p.imagePath, p.sizesJson,
                               COALESCE(p.redeemPoints, 0), COALESCE(p.isVisibleOnMenu, 1), COALESCE(p.isBestSeller, 0), COALESCE(p.customerDescription, '')
                        FROM products p
                        LEFT JOIN categories c ON p.categoryId = c.id
                        ORDER BY CASE WHEN c.nameAr LIKE '%ثلاج%' THEN 0 ELSE 1 END, p.id ASC";
                }
                using (var cmd = new SqliteCommand(sql, connection))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        list.Add(new Product
                        {
                            Id = reader.GetInt32(0),
                            NameAr = reader.GetString(1),
                            CategoryId = reader.GetInt32(2),
                            Price = reader.GetDouble(3),
                            Unit = reader.GetString(4),
                            ModifiersJson = reader.GetString(5),
                            IsArchived = reader.GetInt32(6) == 1,
                            RecipeJson = reader.GetString(7),
                            ImagePath = reader.IsDBNull(8) ? null : reader.GetString(8),
                            SizesJson = reader.IsDBNull(9) ? "[]" : reader.GetString(9),
                            RedeemPointsCost = reader.IsDBNull(10) ? 0 : Math.Max(0, reader.GetInt32(10)),
                            IsVisibleOnCustomerMenu = reader.IsDBNull(11) || reader.GetInt32(11) != 0,
                            IsBestSellerOnCustomerMenu = !reader.IsDBNull(12) && reader.GetInt32(12) != 0,
                            CustomerDescription = reader.IsDBNull(13) ? string.Empty : reader.GetString(13)
                        });
                    }
                }
            }
            return list;
        }

        public static void SaveProduct(Product prod)
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        long prodId = prod.Id;
                        string sql = prod.Id == 0 
                            ? "INSERT INTO products (nameAr, categoryId, price, unit, modifiersJson, isArchived, recipeJson, imagePath, sizesJson, redeemPoints, isVisibleOnMenu, isBestSeller, customerDescription) VALUES (@name, @cat, @price, @unit, @mods, @archived, @recipe, @imagePath, @sizesJson, @redeemPoints, @isVisibleOnMenu, @isBestSeller, @customerDescription); SELECT last_insert_rowid();" 
                            : "UPDATE products SET nameAr = @name, categoryId = @cat, price = @price, unit = @unit, modifiersJson = @mods, isArchived = @archived, recipeJson = @recipe, imagePath = @imagePath, sizesJson = @sizesJson, redeemPoints = @redeemPoints, isVisibleOnMenu = @isVisibleOnMenu, isBestSeller = @isBestSeller, customerDescription = @customerDescription WHERE id = @id";
                        using (var cmd = new SqliteCommand(sql, connection, transaction))
                        {
                            if (prod.Id != 0)
                            {
                                cmd.Parameters.AddWithValue("@id", prod.Id);
                            }
                            cmd.Parameters.AddWithValue("@name", prod.NameAr);
                            cmd.Parameters.AddWithValue("@cat", prod.CategoryId);
                            cmd.Parameters.AddWithValue("@price", prod.Price);
                            cmd.Parameters.AddWithValue("@unit", prod.Unit);
                            cmd.Parameters.AddWithValue("@mods", prod.ModifiersJson);
                            cmd.Parameters.AddWithValue("@archived", prod.IsArchived ? 1 : 0);
                            cmd.Parameters.AddWithValue("@recipe", prod.RecipeJson);
                            cmd.Parameters.AddWithValue("@imagePath", (object?)prod.ImagePath ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@sizesJson", prod.SizesJson ?? "[]");
                            cmd.Parameters.AddWithValue("@redeemPoints", Math.Max(0, prod.RedeemPointsCost));
                            cmd.Parameters.AddWithValue("@isVisibleOnMenu", prod.IsVisibleOnCustomerMenu ? 1 : 0);
                            cmd.Parameters.AddWithValue("@isBestSeller", prod.IsBestSellerOnCustomerMenu ? 1 : 0);
                            cmd.Parameters.AddWithValue("@customerDescription", (prod.CustomerDescription ?? string.Empty).Trim());
                            
                            if (prod.Id == 0)
                            {
                                prodId = (long)(cmd.ExecuteScalar() ?? 0L);
                                prod.Id = (int)prodId;
                            }
                            else
                            {
                                cmd.ExecuteNonQuery();
                            }
                        }



                        transaction.Commit();
                        MarkDomainDirty("menu");
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }
        #endregion

        #region Inventory
        public static List<InventoryItem> GetInventory()
        {
            var list = new List<InventoryItem>();
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var cmd = new SqliteCommand("SELECT id, nameAr, stockLevel, unit, minStockLevel FROM inventory", connection))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        list.Add(new InventoryItem
                        {
                            Id = reader.GetInt32(0),
                            NameAr = reader.GetString(1),
                            StockLevel = reader.GetDouble(2),
                            Unit = reader.GetString(3),
                            MinStockLevel = reader.GetDouble(4)
                        });
                    }
                }
            }
            return list;
        }

        public static void SaveInventoryItem(InventoryItem item)
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                string sql = item.Id == 0 
                    ? "INSERT INTO inventory (nameAr, stockLevel, unit, minStockLevel) VALUES (@name, @stock, @unit, @minStock)" 
                    : "UPDATE inventory SET nameAr = @name, stockLevel = @stock, unit = @unit, minStockLevel = @minStock WHERE id = @id";
                using (var cmd = new SqliteCommand(sql, connection))
                {
                    if (item.Id != 0)
                    {
                        cmd.Parameters.AddWithValue("@id", item.Id);
                    }
                    cmd.Parameters.AddWithValue("@name", item.NameAr);
                    cmd.Parameters.AddWithValue("@stock", item.StockLevel);
                    cmd.Parameters.AddWithValue("@unit", item.Unit);
                    cmd.Parameters.AddWithValue("@minStock", item.MinStockLevel);
                    cmd.ExecuteNonQuery();
                }
            }
            MarkDomainDirty("inventory");
        }

        public static void AddInventoryStock(int ingredientId, double quantity)
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var cmd = new SqliteCommand("UPDATE inventory SET stockLevel = stockLevel + @qty WHERE id = @id", connection))
                {
                    cmd.Parameters.AddWithValue("@qty", quantity);
                    cmd.Parameters.AddWithValue("@id", ingredientId);
                    cmd.ExecuteNonQuery();
                }
            }
            MarkDomainDirty("inventory");
        }
        #endregion

        #region Tables
        public static List<Table> GetTables()
        {
            var list = new List<Table>();
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var cmd = new SqliteCommand("SELECT id, number, status, currentOrderId FROM tables ORDER BY number", connection))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        list.Add(new Table
                        {
                            Id = reader.GetInt32(0),
                            Number = reader.GetInt32(1),
                            Status = reader.GetString(2),
                            CurrentOrderId = reader.IsDBNull(3) ? null : 
                                             (reader.GetInt64(3) > int.MaxValue || reader.GetInt64(3) <= 0) ? null : 
                                             (int?)reader.GetInt32(3)
                        });
                    }
                }
            }
            return list;
        }

        public static bool TableExists(int number)
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var cmd = new SqliteCommand("SELECT COUNT(1) FROM tables WHERE number = @number", connection))
                {
                    cmd.Parameters.AddWithValue("@number", number);
                    return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
                }
            }
        }

        public static void AddTable(int number)
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        long tableId = 0;
                        using (var cmd = new SqliteCommand("INSERT INTO tables (number, status) VALUES (@number, 'Free'); SELECT last_insert_rowid();", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@number", number);
                            tableId = (long)(cmd.ExecuteScalar() ?? 0L);
                        }



                        transaction.Commit();
                        MarkDomainDirty("tables");
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        public static void DeleteTable(int id)
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                using (var checkCmd = new SqliteCommand("SELECT status FROM tables WHERE id = @id", connection, transaction))
                {
                    checkCmd.Parameters.AddWithValue("@id", id);
                    var status = checkCmd.ExecuteScalar() as string;
                    if (string.Equals(status, "Occupied", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("لا يمكن حذف طاولة مشغولة حالياً. يرجى إغلاق الطلب أو نقله أولاً.");
                    }
                }

                using (var cmd = new SqliteCommand("DELETE FROM tables WHERE id = @id", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.ExecuteNonQuery();
                }

                transaction.Commit();
                MarkDomainDirty("tables");
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }


        public static Order OpenTable(int tableId, int cashierId)
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                // Verify table exists and check if already occupied
                using (var checkCmd = new SqliteCommand("SELECT status, currentOrderId FROM tables WHERE id = @tableId", connection, transaction))
                {
                    checkCmd.Parameters.AddWithValue("@tableId", tableId);
                    using var reader = checkCmd.ExecuteReader();
                    if (!reader.Read())
                    {
                        throw new InvalidOperationException($"الطاولة المطلوبة (#{tableId}) غير موجودة.");
                    }

                    string status = reader.GetString(0);
                    if (status == "Occupied" && !reader.IsDBNull(1))
                    {
                        long existingId64 = reader.GetInt64(1);
                        if (existingId64 > 0 && existingId64 <= int.MaxValue)
                        {
                            int existingOrderId = (int)existingId64;
                            transaction.Commit();
                            return GetOrder(existingOrderId) ?? new Order { Id = existingOrderId, TableId = tableId, CashierId = cashierId, Status = "Active" };
                        }
                    }
                }

                int? activeShiftId = GetActiveShiftIdInternal(connection, transaction);
                long orderId = 0;
                string createdAtStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                using (var cmd = new SqliteCommand(@"
                    INSERT INTO orders (tableId, cashierId, itemsJson, total, paymentMethod, status, createdAt, shiftId) 
                    VALUES (@tableId, @cashierId, '[]', 0, 'Cash', 'Active', @createdAt, @shiftId);
                    SELECT last_insert_rowid();", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@tableId", tableId);
                    cmd.Parameters.AddWithValue("@cashierId", cashierId);
                    cmd.Parameters.AddWithValue("@createdAt", createdAtStr);
                    cmd.Parameters.AddWithValue("@shiftId", (object?)activeShiftId ?? DBNull.Value);
                    orderId = (long)(cmd.ExecuteScalar() ?? 0L);
                }

                using (var cmd = new SqliteCommand("UPDATE tables SET status = 'Occupied', currentOrderId = @orderId WHERE id = @tableId", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@orderId", orderId);
                    cmd.Parameters.AddWithValue("@tableId", tableId);
                    cmd.ExecuteNonQuery();
                }

                transaction.Commit();
                MarkDomainDirty("tables", "orders");

                return new Order
                {
                    Id = (int)orderId,
                    TableId = tableId,
                    CashierId = cashierId,
                    ShiftId = activeShiftId,
                    ItemsJson = "[]",
                    Total = 0,
                    Discount = 0,
                    PaymentMethod = "Cash",
                    Status = "Active",
                    CreatedAt = ParseDateTimeSafely(createdAtStr)
                };
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        public static void UpdateActiveOrderItems(int orderId, List<OrderItem> items, double total, double discount, string? notes = null)
        {
            if (!double.IsFinite(total) || total < 0) total = 0;
            if (!double.IsFinite(discount) || discount < 0) discount = 0;
            double subtotal = items.Sum(i => i.Price * i.Quantity);
            double clampedDiscount = Math.Min(discount, Math.Max(0, subtotal));
            double safeTotal = Math.Max(0, Math.Round(subtotal - clampedDiscount, 2));

            string itemsJson = JsonSerializer.Serialize(items);
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                using (var cmd = new SqliteCommand("UPDATE orders SET itemsJson = @items, total = @total, discount = @discount, notes = @notes WHERE id = @orderId AND status = 'Active'", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@items", itemsJson);
                    cmd.Parameters.AddWithValue("@total", safeTotal);
                    cmd.Parameters.AddWithValue("@discount", Math.Round(clampedDiscount, 2));
                    cmd.Parameters.AddWithValue("@notes", (object?)notes ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@orderId", orderId);
                    cmd.ExecuteNonQuery();
                }

                transaction.Commit();
                MarkDomainDirty("orders");
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        public static Order? GetOrder(int orderId)
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var cmd = new SqliteCommand("SELECT id, tableId, cashierId, itemsJson, total, paymentMethod, status, createdAt, completedAt, discount, notes FROM orders WHERE id = @id", connection))
                {
                    cmd.Parameters.AddWithValue("@id", orderId);
                    using (var reader = cmd.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            return new Order
                            {
                                Id = reader.GetInt32(0),
                                TableId = reader.GetInt32(1),
                                CashierId = reader.GetInt32(2),
                                ItemsJson = reader.GetString(3),
                                Total = reader.GetDouble(4),
                                PaymentMethod = reader.GetString(5),
                                Status = reader.GetString(6),
                                CreatedAt = ParseDateTimeSafely(reader.GetString(7)),
                                CompletedAt = reader.IsDBNull(8) ? (DateTime?)null : ParseDateTimeSafely(reader.GetString(8)),
                                Discount = reader.IsDBNull(9) ? 0.0 : reader.GetDouble(9),
                                Notes = reader.IsDBNull(10) ? string.Empty : reader.GetString(10)
                            };
                        }
                    }
                }
            }
            return null;
        }

        public static bool CloseTableAndPay(int tableId, int orderId, string paymentMethod, int cashierId, int? debtorId = null, string? debtNotes = null, string? deferredDebtLoyaltyJson = null)
        {
            if (string.Equals(paymentMethod, "Debt", StringComparison.OrdinalIgnoreCase) && !debtorId.HasValue)
            {
                throw new ArgumentException("لا يمكن إغلاق الفاتورة كدين بدون تحديد اسم المدين.", nameof(debtorId));
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                // 1. Atomic idempotency guard: transition Active -> Completed first!
                int? activeShiftId = GetActiveShiftIdInternal(connection, transaction);
                string completedAtStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                int affected;
                using (var cmd = new SqliteCommand(@"
                    UPDATE orders 
                    SET status = 'Completed', paymentMethod = @payment, completedAt = @completedAt, cashierId = @cashierId, shiftId = @shiftId
                    WHERE id = @orderId AND status = 'Active'", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@payment", paymentMethod);
                    cmd.Parameters.AddWithValue("@completedAt", completedAtStr);
                    cmd.Parameters.AddWithValue("@cashierId", cashierId);
                    cmd.Parameters.AddWithValue("@shiftId", (object?)activeShiftId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@orderId", orderId);
                    affected = cmd.ExecuteNonQuery();
                }

                if (affected == 0)
                {
                    // Already closed/cancelled — do NOT double-deduct inventory or insert duplicate debt!
                    transaction.Rollback();
                    return false;
                }

                // 2. Read items & total to deduct inventory once and record debt
                string itemsJson = "[]";
                double orderTotal = 0;
                using (var cmd = new SqliteCommand("SELECT itemsJson, total FROM orders WHERE id = @orderId", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@orderId", orderId);
                    using var reader = cmd.ExecuteReader();
                    if (reader.Read())
                    {
                        itemsJson = reader.IsDBNull(0) ? "[]" : reader.GetString(0);
                        orderTotal = reader.IsDBNull(1) ? 0.0 : reader.GetDouble(1);
                    }
                }

                var items = JsonSerializer.Deserialize<List<OrderItem>>(itemsJson) ?? new List<OrderItem>();
                DeductInventoryForItems(connection, transaction, items);

                // 3. If payment is Debt, insert into debts table (with optional deferred loyalty JSON awarded only when paid off)
                if (string.Equals(paymentMethod, "Debt", StringComparison.OrdinalIgnoreCase) && debtorId.HasValue)
                {
                    using var cmd = new SqliteCommand(@"
                        INSERT INTO debts (debtorId, orderId, amount, remainingAmount, notes, createdAt, status, loyaltyJson, loyaltyAwarded)
                        VALUES (@debtorId, @orderId, @amount, @amount, @notes, @createdAt, 'Pending', @loyaltyJson, 0)", connection, transaction);
                    cmd.Parameters.AddWithValue("@debtorId", debtorId.Value);
                    cmd.Parameters.AddWithValue("@orderId", orderId);
                    cmd.Parameters.AddWithValue("@amount", Math.Round(Math.Max(0, orderTotal), 2));
                    cmd.Parameters.AddWithValue("@notes", (object?)debtNotes ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@createdAt", completedAtStr);
                    cmd.Parameters.AddWithValue("@loyaltyJson", string.IsNullOrWhiteSpace(deferredDebtLoyaltyJson) ? DBNull.Value : deferredDebtLoyaltyJson);
                    cmd.ExecuteNonQuery();
                }

                // 4. Reset table status to Free (if tableId > 0)
                if (tableId > 0)
                {
                    using var cmd = new SqliteCommand("UPDATE tables SET status = 'Free', currentOrderId = NULL WHERE id = @tableId AND (currentOrderId = @orderId OR currentOrderId IS NULL)", connection, transaction);
                    cmd.Parameters.AddWithValue("@tableId", tableId);
                    cmd.Parameters.AddWithValue("@orderId", orderId);
                    cmd.ExecuteNonQuery();
                }

                transaction.Commit();
                if (string.Equals(paymentMethod, "Debt", StringComparison.OrdinalIgnoreCase))
                    MarkDomainDirty("tables", "orders", "inventory", "debts");
                else
                    MarkDomainDirty("tables", "orders", "inventory");
                return true;
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        public static void CancelActiveOrderAndFreeTable(int tableId, int? orderId)
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                if (orderId.HasValue)
                {
                    string completedAtStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                    using var cmd = new SqliteCommand(@"
                        UPDATE orders 
                        SET status = 'Cancelled', completedAt = @completedAt 
                        WHERE id = @orderId AND status = 'Active'", connection, transaction);
                    cmd.Parameters.AddWithValue("@completedAt", completedAtStr);
                    cmd.Parameters.AddWithValue("@orderId", orderId.Value);
                    cmd.ExecuteNonQuery();
                }

                using (var cmd = new SqliteCommand("UPDATE tables SET status = 'Free', currentOrderId = NULL WHERE id = @tableId", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@tableId", tableId);
                    cmd.ExecuteNonQuery();
                }

                transaction.Commit();
                MarkDomainDirty("tables", "orders");
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        public static void TransferTable(int sourceTableId, int targetTableId, int orderId, int userId, string cashierName, int sourceTableNum, int targetTableNum)
        {
            if (sourceTableId == targetTableId)
                throw new InvalidOperationException("لا يمكن نقل الطاولة إلى نفس الطاولة.");

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                // Verify target table is Free (prevents overwriting an occupied table and orphaning its order)
                using (var checkTarget = new SqliteCommand("SELECT status, currentOrderId FROM tables WHERE id = @targetTableId", connection, transaction))
                {
                    checkTarget.Parameters.AddWithValue("@targetTableId", targetTableId);
                    using var reader = checkTarget.ExecuteReader();
                    if (!reader.Read())
                        throw new InvalidOperationException("الطاولة المستهدفة غير موجودة.");
                    string status = reader.GetString(0);
                    if (!string.Equals(status, "Free", StringComparison.OrdinalIgnoreCase) || !reader.IsDBNull(1))
                        throw new InvalidOperationException($"الطاولة المستهدفة ({targetTableNum}) مشغولة بالفعل. استخدم دمج الطاولات بدلاً من النقل.");
                }

                // Verify source table actually owns the source order (prevents freeing a newer order on stale UI!)
                using (var checkSrc = new SqliteCommand("SELECT currentOrderId FROM tables WHERE id = @sourceTableId", connection, transaction))
                {
                    checkSrc.Parameters.AddWithValue("@sourceTableId", sourceTableId);
                    var srcOrdObj = checkSrc.ExecuteScalar();
                    if (srcOrdObj == null || srcOrdObj == DBNull.Value || Convert.ToInt32(srcOrdObj) != orderId)
                        throw new InvalidOperationException("الطلب المصدر لم يعد مرتبطاً بهذه الطاولة.");
                }

                // 1. Move active order to target table (must still be Active and belong to sourceTableId)
                using (var cmd = new SqliteCommand("UPDATE orders SET tableId = @targetTableId WHERE id = @orderId AND tableId = @sourceTableId AND status = 'Active'", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@targetTableId", targetTableId);
                    cmd.Parameters.AddWithValue("@orderId", orderId);
                    cmd.Parameters.AddWithValue("@sourceTableId", sourceTableId);
                    if (cmd.ExecuteNonQuery() != 1)
                        throw new InvalidOperationException("الطلب المصدر لم يعد نشطاً على هذه الطاولة.");
                }

                // 2. Free source table
                using (var cmd = new SqliteCommand("UPDATE tables SET status = 'Free', currentOrderId = NULL WHERE id = @sourceTableId AND currentOrderId = @orderId", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@sourceTableId", sourceTableId);
                    cmd.Parameters.AddWithValue("@orderId", orderId);
                    cmd.ExecuteNonQuery();
                }

                // 3. Occupy target table
                using (var cmd = new SqliteCommand("UPDATE tables SET status = 'Occupied', currentOrderId = @orderId WHERE id = @targetTableId", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@orderId", orderId);
                    cmd.Parameters.AddWithValue("@targetTableId", targetTableId);
                    cmd.ExecuteNonQuery();
                }

                // 4. Log Action
                string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                using (var cmd = new SqliteCommand("INSERT INTO audit_logs (userId, username, action, details, createdAt) VALUES (@userId, @username, @action, @details, @createdAt)", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@userId", userId);
                    cmd.Parameters.AddWithValue("@username", cashierName);
                    cmd.Parameters.AddWithValue("@action", "نقل طاولة");
                    cmd.Parameters.AddWithValue("@details", $"تم نقل الطلب من طاولة {sourceTableNum} إلى طاولة {targetTableNum}");
                    cmd.Parameters.AddWithValue("@createdAt", nowStr);
                    cmd.ExecuteNonQuery();
                }

                transaction.Commit();
                MarkDomainDirty("tables", "orders", "audit_logs");
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        public static Order MergeTables(int sourceTableId, int targetTableId, int sourceOrderId, int targetOrderId, int userId, string cashierName, int sourceTableNum, int targetTableNum)
        {
            if (sourceTableId == targetTableId || sourceOrderId == targetOrderId)
                throw new InvalidOperationException("لا يمكن دمج الطاولة مع نفسها.");

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                // Verify source table actually owns sourceOrderId before merging
                using (var checkSrcTbl = new SqliteCommand("SELECT currentOrderId FROM tables WHERE id = @sourceTableId", connection, transaction))
                {
                    checkSrcTbl.Parameters.AddWithValue("@sourceTableId", sourceTableId);
                    var srcOrdObj = checkSrcTbl.ExecuteScalar();
                    if (srcOrdObj == null || srcOrdObj == DBNull.Value || Convert.ToInt32(srcOrdObj) != sourceOrderId)
                        throw new InvalidOperationException("طلب الطاولة المصدر تغيّر أو نُقل مسبقاً.");
                }

                // 1. Read source order (including discount & status!)
                string sourceItemsJson = "[]";
                string sourceNotes = "";
                double sourceDiscount = 0;
                using (var cmd = new SqliteCommand("SELECT itemsJson, notes, discount, status, tableId FROM orders WHERE id = @sourceOrderId", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@sourceOrderId", sourceOrderId);
                    using var reader = cmd.ExecuteReader();
                    if (!reader.Read() || !string.Equals(reader.GetString(3), "Active", StringComparison.OrdinalIgnoreCase) || reader.GetInt32(4) != sourceTableId)
                        throw new InvalidOperationException("طلب الطاولة المصدر غير نشط على هذه الطاولة.");
                    sourceItemsJson = reader.GetString(0);
                    sourceNotes = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    sourceDiscount = reader.IsDBNull(2) ? 0 : reader.GetDouble(2);
                }

                // 2. Read target order
                string targetItemsJson = "[]";
                string targetNotes = "";
                double targetDiscount = 0;
                using (var cmd = new SqliteCommand("SELECT itemsJson, notes, discount, status FROM orders WHERE id = @targetOrderId", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@targetOrderId", targetOrderId);
                    using var reader = cmd.ExecuteReader();
                    if (!reader.Read() || !string.Equals(reader.GetString(3), "Active", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("طلب الطاولة المستهدفة غير نشط.");
                    targetItemsJson = reader.GetString(0);
                    targetNotes = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    targetDiscount = reader.IsDBNull(2) ? 0 : reader.GetDouble(2);
                }

                var sourceItems = JsonSerializer.Deserialize<List<OrderItem>>(sourceItemsJson) ?? new List<OrderItem>();
                var targetItems = JsonSerializer.Deserialize<List<OrderItem>>(targetItemsJson) ?? new List<OrderItem>();

                // 3. Merge items intelligently (never merge virtual ProductId <= 0 items; match Price!)
                foreach (var sItem in sourceItems)
                {
                    var existing = sItem.ProductId > 0
                        ? targetItems.FirstOrDefault(t =>
                            t.ProductId == sItem.ProductId &&
                            Math.Abs(t.Price - sItem.Price) < 0.001 &&
                            (t.SelectedSize ?? "") == (sItem.SelectedSize ?? "") &&
                            (t.Modifiers ?? "") == (sItem.Modifiers ?? "") &&
                            (t.Note ?? "") == (sItem.Note ?? ""))
                        : null;

                    if (existing != null)
                    {
                        existing.Quantity += sItem.Quantity;
                    }
                    else
                    {
                        targetItems.Add(sItem);
                    }
                }

                double subtotal = targetItems.Sum(i => i.Price * i.Quantity);
                double combinedDiscount = Math.Round(Math.Min(Math.Max(0, subtotal), Math.Max(0, targetDiscount) + Math.Max(0, sourceDiscount)), 2);
                double newTotal = Math.Max(0, Math.Round(subtotal - combinedDiscount, 2));
                string combinedNotes = string.Join(" | ", new[] { targetNotes, sourceNotes }.Where(s => !string.IsNullOrWhiteSpace(s)));
                string newItemsJson = JsonSerializer.Serialize(targetItems);

                // 4. Update target order (persist combinedDiscount!)
                using (var cmd = new SqliteCommand(@"
                    UPDATE orders 
                    SET itemsJson = @itemsJson, total = @total, discount = @discount, notes = @notes 
                    WHERE id = @targetOrderId AND status = 'Active'", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@itemsJson", newItemsJson);
                    cmd.Parameters.AddWithValue("@total", newTotal);
                    cmd.Parameters.AddWithValue("@discount", combinedDiscount);
                    cmd.Parameters.AddWithValue("@notes", combinedNotes);
                    cmd.Parameters.AddWithValue("@targetOrderId", targetOrderId);
                    cmd.ExecuteNonQuery();
                }

                // 5. Mark source order as Merged
                string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                using (var cmd = new SqliteCommand(@"
                    UPDATE orders 
                    SET status = 'Merged', completedAt = @completedAt 
                    WHERE id = @sourceOrderId AND status = 'Active'", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@completedAt", nowStr);
                    cmd.Parameters.AddWithValue("@sourceOrderId", sourceOrderId);
                    cmd.ExecuteNonQuery();
                }

                // 6. Free source table
                using (var cmd = new SqliteCommand("UPDATE tables SET status = 'Free', currentOrderId = NULL WHERE id = @sourceTableId AND currentOrderId = @sourceOrderId", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@sourceTableId", sourceTableId);
                    cmd.Parameters.AddWithValue("@sourceOrderId", sourceOrderId);
                    cmd.ExecuteNonQuery();
                }

                // 7. Log Action
                using (var cmd = new SqliteCommand("INSERT INTO audit_logs (userId, username, action, details, createdAt) VALUES (@userId, @username, @action, @details, @createdAt)", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@userId", userId);
                    cmd.Parameters.AddWithValue("@username", cashierName);
                    cmd.Parameters.AddWithValue("@action", "دمج طاولات");
                    cmd.Parameters.AddWithValue("@details", $"تم دمج طلب طاولة {sourceTableNum} مع طاولة {targetTableNum} بمجموع {newTotal:F2} ₪ (خصم {combinedDiscount:F2} ₪)");
                    cmd.Parameters.AddWithValue("@createdAt", nowStr);
                    cmd.ExecuteNonQuery();
                }

                transaction.Commit();
                MarkDomainDirty("tables", "orders", "audit_logs");

                return new Order
                {
                    Id = targetOrderId,
                    TableId = targetTableId,
                    TableNumber = targetTableNum,
                    CashierId = userId,
                    ItemsJson = newItemsJson,
                    Total = newTotal,
                    Discount = combinedDiscount,
                    Notes = combinedNotes,
                    Status = "Active"
                };
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        public static Order OpenTakeawayOrder(int cashierId, string? notes = "طلب سفري")
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                string createdAtStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                using (var cmd = new SqliteCommand(@"
                    INSERT INTO orders (tableId, cashierId, itemsJson, total, paymentMethod, status, createdAt, notes) 
                    VALUES (0, @cashierId, '[]', 0, 'Cash', 'Active', @createdAt, @notes);
                    SELECT last_insert_rowid();", connection))
                {
                    cmd.Parameters.AddWithValue("@cashierId", cashierId);
                    cmd.Parameters.AddWithValue("@createdAt", createdAtStr);
                    cmd.Parameters.AddWithValue("@notes", (object?)notes ?? "طلب سفري");
                    long orderId = (long)(cmd.ExecuteScalar() ?? 0L);
                    MarkDomainDirty("orders");

                    return new Order
                    {
                        Id = (int)orderId,
                        TableId = 0,
                        CashierId = cashierId,
                        ItemsJson = "[]",
                        Total = 0,
                        Discount = 0,
                        PaymentMethod = "Cash",
                        Status = "Active",
                        CreatedAt = ParseDateTimeSafely(createdAtStr),
                        Notes = notes ?? "طلب سفري"
                    };
                }
            }
        }

        public static List<Order> GetActiveTakeawayOrders()
        {
            var list = new List<Order>();
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var cmd = new SqliteCommand("SELECT id, tableId, cashierId, itemsJson, total, paymentMethod, status, createdAt, discount, notes FROM orders WHERE tableId = 0 AND status = 'Active' ORDER BY id ASC", connection))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        list.Add(new Order
                        {
                            Id = reader.GetInt32(0),
                            TableId = reader.GetInt32(1),
                            CashierId = reader.GetInt32(2),
                            ItemsJson = reader.GetString(3),
                            Total = reader.GetDouble(4),
                            PaymentMethod = reader.GetString(5),
                            Status = reader.GetString(6),
                            CreatedAt = ParseDateTimeSafely(reader.GetString(7)),
                            Discount = reader.IsDBNull(8) ? 0 : reader.GetDouble(8),
                            Notes = reader.IsDBNull(9) ? "" : reader.GetString(9)
                        });
                    }
                }
            }
            return list;
        }

        public static bool CancelTakeawayOrder(int orderId)
        {
            using var connection = OpenConnection();
            string completedAtStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            int affected;
            using (var cmd = new SqliteCommand("UPDATE orders SET status = 'Cancelled', completedAt = @completedAt WHERE id = @orderId AND tableId = 0 AND status = 'Active'", connection))
            {
                cmd.Parameters.AddWithValue("@completedAt", completedAtStr);
                cmd.Parameters.AddWithValue("@orderId", orderId);
                affected = cmd.ExecuteNonQuery();
            }
            if (affected > 0)
            {
                MarkDomainDirty("orders");
                return true;
            }
            return false;
        }
        #endregion

        #region Shifts
        public static Shift? GetActiveShift()
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var cmd = new SqliteCommand("SELECT id, cashierId, startTime, startingCash, status FROM shifts WHERE status = 'Open' ORDER BY id DESC LIMIT 1", connection))
                using (var reader = cmd.ExecuteReader())
                {
                    if (reader.Read())
                    {
                        return new Shift
                        {
                            Id = reader.GetInt32(0),
                            CashierId = reader.GetInt32(1),
                            StartTime = ParseDateTimeSafely(reader.GetString(2)),
                            StartingCash = reader.GetDouble(3),
                            Status = reader.GetString(4)
                        };
                    }
                }
            }
            return null;
        }

        public static void OpenShift(int cashierId, double startingCash)
        {
            if (!double.IsFinite(startingCash) || startingCash < 0)
                throw new ArgumentException("المبلغ الافتتاحي غير صالح.", nameof(startingCash));

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

                // Cleanly close any previous orphan open shifts WITH computed expectedCash so reports never show 0
                var orphanShifts = new List<(int Id, string StartTime, double StartingCash)>();
                using (var findOld = new SqliteCommand("SELECT id, startTime, startingCash FROM shifts WHERE status = 'Open'", connection, transaction))
                using (var r = findOld.ExecuteReader())
                {
                    while (r.Read())
                        orphanShifts.Add((r.GetInt32(0), r.GetString(1), r.GetDouble(2)));
                }

                foreach (var old in orphanShifts)
                {
                    double oldCash = 0, oldDebtCash = 0, oldExp = 0;
                    using (var c1 = new SqliteCommand(@"
                        SELECT COALESCE(SUM(total), 0.0) FROM orders
                        WHERE status = 'Completed' AND paymentMethod = 'Cash'
                          AND (shiftId = @sid OR (shiftId IS NULL AND completedAt >= @start AND completedAt <= @end))", connection, transaction))
                    {
                        c1.Parameters.AddWithValue("@sid", old.Id);
                        c1.Parameters.AddWithValue("@start", old.StartTime);
                        c1.Parameters.AddWithValue("@end", nowStr);
                        oldCash = Convert.ToDouble(c1.ExecuteScalar() ?? 0.0);
                    }
                    using (var c2 = new SqliteCommand("SELECT COALESCE(SUM(amountPaid), 0.0) FROM debt_payments WHERE shiftId = @sid AND paymentMethod = 'Cash'", connection, transaction))
                    {
                        c2.Parameters.AddWithValue("@sid", old.Id);
                        oldDebtCash = Convert.ToDouble(c2.ExecuteScalar() ?? 0.0);
                    }
                    using (var c3 = new SqliteCommand("SELECT COALESCE(SUM(amount), 0.0) FROM expenses WHERE shiftId = @sid", connection, transaction))
                    {
                        c3.Parameters.AddWithValue("@sid", old.Id);
                        oldExp = Convert.ToDouble(c3.ExecuteScalar() ?? 0.0);
                    }

                    double computedExpected = Math.Round(old.StartingCash + oldCash + oldDebtCash - oldExp, 2);
                    using var closeOldCmd = new SqliteCommand(
                        "UPDATE shifts SET status = 'Closed', endTime = @now, expectedCash = @expected WHERE id = @id",
                        connection, transaction);
                    closeOldCmd.Parameters.AddWithValue("@now", nowStr);
                    closeOldCmd.Parameters.AddWithValue("@expected", computedExpected);
                    closeOldCmd.Parameters.AddWithValue("@id", old.Id);
                    closeOldCmd.ExecuteNonQuery();
                }

                using (var cmd = new SqliteCommand(@"
                    INSERT INTO shifts (cashierId, startTime, startingCash, status) 
                    VALUES (@cashierId, @start, @cash, 'Open');
                    SELECT last_insert_rowid();", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@cashierId", cashierId);
                    cmd.Parameters.AddWithValue("@start", nowStr);
                    cmd.Parameters.AddWithValue("@cash", Math.Round(startingCash, 2));
                    cmd.ExecuteScalar();
                }

                transaction.Commit();
                MarkDomainDirty("shifts");
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        public static (bool Success, double ExpectedCash, double Discrepancy) CloseShift(int shiftId, double endingCash, double expectedCash, double shortageOverage)
        {
            if (!double.IsFinite(endingCash) || endingCash < 0)
                throw new ArgumentException("المبلغ الختامي غير صالح.", nameof(endingCash));

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                string endTimeStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

                // Recompute expectedCash atomically at commit time (prevents TOCTOU window during cash counting!)
                string startTime = "";
                double startingCash = 0;
                string status = "";
                using (var getShift = new SqliteCommand("SELECT startTime, startingCash, status FROM shifts WHERE id = @id", connection, transaction))
                {
                    getShift.Parameters.AddWithValue("@id", shiftId);
                    using var r = getShift.ExecuteReader();
                    if (!r.Read())
                        throw new InvalidOperationException("لم يتم العثور على الوردية المطلوبة.");
                    startTime = r.GetString(0);
                    startingCash = r.GetDouble(1);
                    status = r.GetString(2);
                }

                if (!string.Equals(status, "Open", StringComparison.OrdinalIgnoreCase))
                {
                    transaction.Rollback();
                    return (false, expectedCash, shortageOverage);
                }

                double cashSales = 0, debtCash = 0, expenses = 0;
                using (var c1 = new SqliteCommand(@"
                    SELECT COALESCE(SUM(total), 0.0) FROM orders
                    WHERE status = 'Completed' AND paymentMethod = 'Cash'
                      AND (shiftId = @sid OR (shiftId IS NULL AND completedAt >= @start AND completedAt <= @end))", connection, transaction))
                {
                    c1.Parameters.AddWithValue("@sid", shiftId);
                    c1.Parameters.AddWithValue("@start", startTime);
                    c1.Parameters.AddWithValue("@end", endTimeStr);
                    cashSales = Convert.ToDouble(c1.ExecuteScalar() ?? 0.0);
                }
                using (var c2 = new SqliteCommand("SELECT COALESCE(SUM(amountPaid), 0.0) FROM debt_payments WHERE shiftId = @sid AND paymentMethod = 'Cash'", connection, transaction))
                {
                    c2.Parameters.AddWithValue("@sid", shiftId);
                    debtCash = Convert.ToDouble(c2.ExecuteScalar() ?? 0.0);
                }
                using (var c3 = new SqliteCommand("SELECT COALESCE(SUM(amount), 0.0) FROM expenses WHERE shiftId = @sid", connection, transaction))
                {
                    c3.Parameters.AddWithValue("@sid", shiftId);
                    expenses = Convert.ToDouble(c3.ExecuteScalar() ?? 0.0);
                }

                double exactExpected = Math.Round(startingCash + cashSales + debtCash - expenses, 2);
                double exactShortage = Math.Round(endingCash - exactExpected, 2);

                int affected;
                using (var cmd = new SqliteCommand(@"
                    UPDATE shifts 
                    SET status = 'Closed', endTime = @end, endingCash = @cash, expectedCash = @expectedCash, shortageOverage = @shortageOverage 
                    WHERE id = @id AND status = 'Open'", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@end", endTimeStr);
                    cmd.Parameters.AddWithValue("@cash", Math.Round(endingCash, 2));
                    cmd.Parameters.AddWithValue("@expectedCash", exactExpected);
                    cmd.Parameters.AddWithValue("@shortageOverage", exactShortage);
                    cmd.Parameters.AddWithValue("@id", shiftId);
                    affected = cmd.ExecuteNonQuery();
                }

                if (affected == 0)
                {
                    transaction.Rollback();
                    return (false, exactExpected, exactShortage);
                }

                transaction.Commit();
                MarkDomainDirty("shifts");
                return (true, exactExpected, exactShortage);
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        public static void DeleteShift(int shiftId)
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                // Check inside transaction (fixes TOCTOU)
                using (var checkCmd = new SqliteCommand("SELECT status FROM shifts WHERE id = @id", connection, transaction))
                {
                    checkCmd.Parameters.AddWithValue("@id", shiftId);
                    var status = checkCmd.ExecuteScalar() as string;
                    if (status == "Open")
                    {
                        throw new InvalidOperationException("لا يمكن حذف وردية مفتوحة حالياً. يرجى إغلاقها أولاً.");
                    }
                }

                // Clear foreign references cleanly
                using (var cmd = new SqliteCommand("UPDATE debt_payments SET shiftId = NULL WHERE shiftId = @shiftId", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@shiftId", shiftId);
                    cmd.ExecuteNonQuery();
                }
                using (var cmd = new SqliteCommand("UPDATE orders SET shiftId = NULL WHERE shiftId = @shiftId", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@shiftId", shiftId);
                    cmd.ExecuteNonQuery();
                }

                // 1. Delete associated expenses
                using (var cmd = new SqliteCommand("DELETE FROM expenses WHERE shiftId = @shiftId", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@shiftId", shiftId);
                    cmd.ExecuteNonQuery();
                }

                // 2. Delete the shift
                using (var cmd = new SqliteCommand("DELETE FROM shifts WHERE id = @shiftId", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@shiftId", shiftId);
                    cmd.ExecuteNonQuery();
                }

                transaction.Commit();
                MarkDomainDirty("shifts", "expenses", "orders", "debts");
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        public static void WipeTransactionalData()
        {
            // Always take an automatic safety backup before wiping!
            try
            {
                string safeDir = AppPaths.AutoBackupsPath;
                if (!Directory.Exists(safeDir)) Directory.CreateDirectory(safeDir);
                string preWipePath = Path.Combine(safeDir, $"pre_wipe_backup_{DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture)}.db");
                BackupDatabase(preWipePath);
            }
            catch (Exception exBkp)
            {
                System.Diagnostics.Debug.WriteLine($"Pre-wipe safety backup warning: {exBkp.Message}");
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                // 1. Wipe transactional tables
                using (var cmd = new SqliteCommand("DELETE FROM debt_payment_allocations;", connection, transaction)) { cmd.ExecuteNonQuery(); }
                using (var cmd = new SqliteCommand("DELETE FROM debt_payments;", connection, transaction)) { cmd.ExecuteNonQuery(); }
                using (var cmd = new SqliteCommand("DELETE FROM debts;", connection, transaction)) { cmd.ExecuteNonQuery(); }
                using (var cmd = new SqliteCommand("DELETE FROM debtors;", connection, transaction)) { cmd.ExecuteNonQuery(); }
                using (var cmd = new SqliteCommand("DELETE FROM expenses;", connection, transaction)) { cmd.ExecuteNonQuery(); }
                using (var cmd = new SqliteCommand("DELETE FROM orders;", connection, transaction)) { cmd.ExecuteNonQuery(); }
                using (var cmd = new SqliteCommand("DELETE FROM shifts;", connection, transaction)) { cmd.ExecuteNonQuery(); }
                using (var cmd = new SqliteCommand("DELETE FROM audit_logs;", connection, transaction)) { cmd.ExecuteNonQuery(); }

                // 2. Re-seed/Reset Inventory
                using (var cmd = new SqliteCommand("DELETE FROM inventory;", connection, transaction)) { cmd.ExecuteNonQuery(); }
                using (var cmd = new SqliteCommand(@"
                    INSERT INTO inventory (nameAr, stockLevel, unit, minStockLevel) VALUES 
                    ('حبوب القهوة', 5000, 'Grams', 500),
                    ('حليب كامل الدسم', 10000, 'ml', 1000),
                    ('معسل تفاحتين', 1000, 'Grams', 200),
                    ('برتقال', 100, 'Pieces', 10),
                    ('ليمون ونعنع معسل', 1000, 'Grams', 200);", connection, transaction))
                {
                    cmd.ExecuteNonQuery();
                }

                // 3. Re-seed/Reset 31 Tables
                using (var cmd = new SqliteCommand("DELETE FROM tables;", connection, transaction)) { cmd.ExecuteNonQuery(); }
                using (var cmd = new SqliteCommand(@"
                    INSERT INTO tables (number, status) VALUES 
                    (1, 'Free'), (2, 'Free'), (3, 'Free'), (4, 'Free'), 
                    (5, 'Free'), (6, 'Free'), (7, 'Free'), (8, 'Free'), 
                    (9, 'Free'), (10, 'Free'), (11, 'Free'), (12, 'Free'),
                    (13, 'Free'), (14, 'Free'), (15, 'Free'), (16, 'Free'),
                    (17, 'Free'), (18, 'Free'), (19, 'Free'), (20, 'Free'), 
                    (21, 'Free'), (22, 'Free'), (23, 'Free'), (24, 'Free'),
                    (25, 'Free'), (26, 'Free'), (27, 'Free'), (28, 'Free'),
                    (29, 'Free'), (30, 'Free'), (31, 'Free');", connection, transaction))
                {
                    cmd.ExecuteNonQuery();
                }

                // 4. Re-seed/Reset Users (Admin only - Waiters must be created by Admin)
                using (var cmd = new SqliteCommand("DELETE FROM users;", connection, transaction)) { cmd.ExecuteNonQuery(); }
                using (var cmd = new SqliteCommand(@"
                    INSERT INTO users (username, pin, role) VALUES 
                    ('حسين (مدير)', '1234', 'Admin');", connection, transaction))
                {
                    cmd.ExecuteNonQuery();
                }

                transaction.Commit();
                MarkDomainDirty("tables", "orders", "inventory", "shifts", "expenses", "debts", "audit_logs");
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }
        #endregion

        #region Reports
        public static List<Order> GetCompletedOrders(DateTime fromDate, DateTime toDate)
        {
            var list = new List<Order>();
            using var connection = OpenConnection();
            string sql = @"
                SELECT o.id, o.tableId, COALESCE(t.number, o.tableId) AS tableNumber, o.cashierId, o.itemsJson, o.total, o.paymentMethod, o.status, o.createdAt, o.completedAt, o.discount, o.notes, o.shiftId
                FROM orders o
                LEFT JOIN tables t ON o.tableId = t.id
                WHERE o.status = 'Completed' AND o.completedAt BETWEEN @from AND @to";
            using var cmd = new SqliteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@from", fromDate.Date.ToString("yyyy-MM-dd 00:00:00", System.Globalization.CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@to", toDate.Date.ToString("yyyy-MM-dd 23:59:59", System.Globalization.CultureInfo.InvariantCulture));

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Order
                {
                    Id = (int)reader.GetInt64(0),
                    TableId = reader.GetInt32(1),
                    TableNumber = reader.GetInt32(2),
                    CashierId = reader.GetInt32(3),
                    ItemsJson = reader.GetString(4),
                    Total = reader.GetDouble(5),
                    PaymentMethod = reader.GetString(6),
                    Status = reader.GetString(7),
                    CreatedAt = ParseDateTimeSafely(reader.GetString(8)),
                    CompletedAt = reader.IsDBNull(9) ? (DateTime?)null : ParseDateTimeSafely(reader.GetString(9)),
                    Discount = reader.IsDBNull(10) ? 0.0 : reader.GetDouble(10),
                    Notes = reader.IsDBNull(11) ? string.Empty : reader.GetString(11),
                    ShiftId = reader.IsDBNull(12) ? (int?)null : reader.GetInt32(12)
                });
            }
            return list;
        }

        public static List<Order> GetRecentCompletedOrders(int limit = 50)
        {
            var list = new List<Order>();
            using var connection = OpenConnection();
            string sql = @"
                SELECT o.id, o.tableId, COALESCE(t.number, o.tableId) AS tableNumber, o.cashierId, o.itemsJson, o.total, o.paymentMethod, o.status, o.createdAt, o.completedAt, o.discount, o.notes, o.shiftId
                FROM orders o
                LEFT JOIN tables t ON o.tableId = t.id
                WHERE o.status = 'Completed' 
                ORDER BY o.completedAt DESC 
                LIMIT @limit";
            using var cmd = new SqliteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@limit", limit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Order
                {
                    Id = (int)reader.GetInt64(0),
                    TableId = reader.GetInt32(1),
                    TableNumber = reader.GetInt32(2),
                    CashierId = reader.GetInt32(3),
                    ItemsJson = reader.GetString(4),
                    Total = reader.GetDouble(5),
                    PaymentMethod = reader.GetString(6),
                    Status = reader.GetString(7),
                    CreatedAt = ParseDateTimeSafely(reader.GetString(8)),
                    CompletedAt = reader.IsDBNull(9) ? (DateTime?)null : ParseDateTimeSafely(reader.GetString(9)),
                    Discount = reader.IsDBNull(10) ? 0.0 : reader.GetDouble(10),
                    Notes = reader.IsDBNull(11) ? string.Empty : reader.GetString(11),
                    ShiftId = reader.IsDBNull(12) ? (int?)null : reader.GetInt32(12)
                });
            }
            return list;
        }

        public static List<ShiftReportRow> GetShiftReports(DateTime fromDate, DateTime toDate)
        {
            var list = new List<ShiftReportRow>();
            using var connection = OpenConnection();
            string sql = @"
                SELECT 
                    s.id, 
                    s.cashierId, 
                    COALESCE(u.username, 'موظف محذوف (#' || s.cashierId || ')') AS username, 
                    s.startTime, 
                    s.endTime, 
                    s.startingCash, 
                    s.endingCash, 
                    s.status,
                    COALESCE(s.expectedCash, 0.0),
                    COALESCE(s.shortageOverage, 0.0),
                    COALESCE((
                        SELECT SUM(o.total) 
                        FROM orders o 
                        WHERE o.status = 'Completed' 
                          AND (o.shiftId = s.id OR (o.shiftId IS NULL AND o.completedAt >= s.startTime AND (s.endTime IS NULL OR o.completedAt <= s.endTime)))
                    ), 0.0) AS shiftSales,
                    COALESCE((
                        SELECT SUM(o.total) 
                        FROM orders o 
                        WHERE o.status = 'Completed' 
                          AND (o.shiftId = s.id OR (o.shiftId IS NULL AND o.completedAt >= s.startTime AND (s.endTime IS NULL OR o.completedAt <= s.endTime)))
                          AND o.paymentMethod = 'Cash'
                    ), 0.0) AS cashSales,
                    COALESCE((
                        SELECT SUM(o.total) 
                        FROM orders o 
                        WHERE o.status = 'Completed' 
                          AND (o.shiftId = s.id OR (o.shiftId IS NULL AND o.completedAt >= s.startTime AND (s.endTime IS NULL OR o.completedAt <= s.endTime)))
                          AND o.paymentMethod = 'Card'
                    ), 0.0) AS cardSales,
                    COALESCE((
                        SELECT SUM(o.total) 
                        FROM orders o 
                        WHERE o.status = 'Completed' 
                          AND (o.shiftId = s.id OR (o.shiftId IS NULL AND o.completedAt >= s.startTime AND (s.endTime IS NULL OR o.completedAt <= s.endTime)))
                          AND o.paymentMethod = 'Debt'
                    ), 0.0) AS debtSales,
                    COALESCE((
                        SELECT SUM(dp.amountPaid)
                        FROM debt_payments dp
                        WHERE dp.shiftId = s.id
                          AND dp.paymentMethod = 'Cash'
                    ), 0.0) AS debtCashPayments,
                    COALESCE((
                        SELECT SUM(dp.amountPaid)
                        FROM debt_payments dp
                        WHERE dp.shiftId = s.id
                          AND dp.paymentMethod = 'Card'
                    ), 0.0) AS debtCardPayments,
                    COALESCE((
                        SELECT SUM(e.amount)
                        FROM expenses e
                        WHERE e.shiftId = s.id
                    ), 0.0) AS totalExpenses
                FROM shifts s
                LEFT JOIN users u ON s.cashierId = u.id
                WHERE s.startTime BETWEEN @from AND @to
                ORDER BY s.startTime DESC";

            using var cmd = new SqliteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@from", fromDate.Date.ToString("yyyy-MM-dd 00:00:00", System.Globalization.CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("@to", toDate.Date.ToString("yyyy-MM-dd 23:59:59", System.Globalization.CultureInfo.InvariantCulture));

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new ShiftReportRow
                {
                    Id = reader.GetInt32(0),
                    CashierId = reader.GetInt32(1),
                    CashierName = reader.GetString(2),
                    StartTime = ParseDateTimeSafely(reader.GetString(3)),
                    EndTime = reader.IsDBNull(4) ? (DateTime?)null : ParseDateTimeSafely(reader.GetString(4)),
                    StartingCash = reader.GetDouble(5),
                    EndingCash = reader.IsDBNull(6) ? (double?)null : reader.GetDouble(6),
                    Status = reader.GetString(7),
                    StoredExpectedCash = reader.GetDouble(8),
                    StoredShortageOverage = reader.GetDouble(9),
                    ShiftSales = reader.GetDouble(10),
                    CashSales = reader.GetDouble(11),
                    CardSales = reader.GetDouble(12),
                    DebtSales = reader.GetDouble(13),
                    DebtCashPayments = reader.GetDouble(14),
                    DebtCardPayments = reader.GetDouble(15),
                    TotalExpenses = reader.GetDouble(16)
                });
            }
            return list;
        }

        #region Expenses (Petty Cash)
        private static bool RecalculateClosedShiftSnapshotInternal(SqliteConnection connection, SqliteTransaction transaction, int shiftId)
        {
            if (shiftId <= 0) return false;
            string status = "";
            string startTime = "";
            string endTime = "";
            double startingCash = 0;
            double endingCash = 0;
            using (var cmd = new SqliteCommand("SELECT status, startTime, COALESCE(endTime, ''), startingCash, COALESCE(endingCash, 0.0) FROM shifts WHERE id = @sid;", connection, transaction))
            {
                cmd.Parameters.AddWithValue("@sid", shiftId);
                using var r = cmd.ExecuteReader();
                if (!r.Read()) return false;
                status = r.GetString(0);
                startTime = r.GetString(1);
                endTime = r.GetString(2);
                startingCash = r.GetDouble(3);
                endingCash = r.GetDouble(4);
            }
            if (!string.Equals(status, "Closed", StringComparison.OrdinalIgnoreCase)) return false;

            double cashSales = 0, debtCash = 0, expenses = 0;
            using (var c1 = new SqliteCommand(@"
                SELECT COALESCE(SUM(total), 0.0) FROM orders
                WHERE status = 'Completed' AND paymentMethod = 'Cash'
                  AND (shiftId = @sid OR (shiftId IS NULL AND @end != '' AND completedAt >= @start AND completedAt <= @end))", connection, transaction))
            {
                c1.Parameters.AddWithValue("@sid", shiftId);
                c1.Parameters.AddWithValue("@start", startTime);
                c1.Parameters.AddWithValue("@end", endTime);
                cashSales = Convert.ToDouble(c1.ExecuteScalar() ?? 0.0);
            }
            using (var c2 = new SqliteCommand("SELECT COALESCE(SUM(amountPaid), 0.0) FROM debt_payments WHERE shiftId = @sid AND paymentMethod = 'Cash'", connection, transaction))
            {
                c2.Parameters.AddWithValue("@sid", shiftId);
                debtCash = Convert.ToDouble(c2.ExecuteScalar() ?? 0.0);
            }
            using (var c3 = new SqliteCommand("SELECT COALESCE(SUM(amount), 0.0) FROM expenses WHERE shiftId = @sid", connection, transaction))
            {
                c3.Parameters.AddWithValue("@sid", shiftId);
                expenses = Convert.ToDouble(c3.ExecuteScalar() ?? 0.0);
            }

            double exactExpected = Math.Round(startingCash + cashSales + debtCash - expenses, 2);
            double exactShortage = Math.Round(endingCash - exactExpected, 2);

            using (var upd = new SqliteCommand("UPDATE shifts SET expectedCash = @exp, shortageOverage = @sh WHERE id = @sid;", connection, transaction))
            {
                upd.Parameters.AddWithValue("@exp", exactExpected);
                upd.Parameters.AddWithValue("@sh", exactShortage);
                upd.Parameters.AddWithValue("@sid", shiftId);
                upd.ExecuteNonQuery();
            }
            return true;
        }

        private static bool IsShiftOpenInternal(SqliteConnection connection, SqliteTransaction transaction, int shiftId)
        {
            if (shiftId <= 0) return false;
            using var cmd = new SqliteCommand("SELECT status FROM shifts WHERE id = @sid LIMIT 1;", connection, transaction);
            cmd.Parameters.AddWithValue("@sid", shiftId);
            return string.Equals(cmd.ExecuteScalar()?.ToString(), "Open", StringComparison.OrdinalIgnoreCase);
        }

        public static void AddExpense(int shiftId, double amount, string description, int? inventoryItemId = null, double quantity = 0)
        {
            if (!double.IsFinite(amount) || amount <= 0)
                throw new ArgumentException("مبلغ المصروف يجب أن يكون رقماً موجباً.", nameof(amount));
            if (!double.IsFinite(quantity) || quantity < 0)
                throw new ArgumentException("الكمية يجب أن تكون صفراً أو موجبة.", nameof(quantity));

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                // Verify provided shiftId is actually Open; never silently book a new expense onto a Closed shift!
                if (shiftId <= 0 || !IsShiftOpenInternal(connection, transaction, shiftId))
                {
                    int? openShiftId = GetActiveShiftIdInternal(connection, transaction);
                    if (!openShiftId.HasValue)
                    {
                        throw new InvalidOperationException("لا توجد وردية مفتوحة حالياً لتسجيل المصروف. يرجى فتح وردية أولاً.");
                    }
                    shiftId = openShiftId.Value;
                }

                string createdAtStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                using (var cmd = new SqliteCommand(@"
                    INSERT INTO expenses (shiftId, amount, description, createdAt, inventoryItemId, quantity) 
                    VALUES (@shiftId, @amount, @description, @createdAt, @inventoryItemId, @quantity);
                    SELECT last_insert_rowid();", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@shiftId", shiftId);
                    cmd.Parameters.AddWithValue("@amount", Math.Round(amount, 2));
                    cmd.Parameters.AddWithValue("@description", description);
                    cmd.Parameters.AddWithValue("@createdAt", createdAtStr);
                    cmd.Parameters.AddWithValue("@inventoryItemId", (object?)inventoryItemId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@quantity", quantity);
                    cmd.ExecuteScalar();
                }

                // Atomically update inventory stock inside the same transaction!
                if (inventoryItemId.HasValue && quantity > 0)
                {
                    using var invCmd = new SqliteCommand("UPDATE inventory SET stockLevel = stockLevel + @qty WHERE id = @invId", connection, transaction);
                    invCmd.Parameters.AddWithValue("@qty", quantity);
                    invCmd.Parameters.AddWithValue("@invId", inventoryItemId.Value);
                    invCmd.ExecuteNonQuery();
                }

                transaction.Commit();
                if (inventoryItemId.HasValue && quantity > 0)
                    MarkDomainDirty("expenses", "inventory");
                else
                    MarkDomainDirty("expenses");
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        public static List<Expense> GetAllExpenses(DateTime? fromDate = null, DateTime? toDate = null, int? shiftId = null, int? cashierId = null)
        {
            var list = new List<Expense>();
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                var query = @"
                    SELECT 
                        e.id, 
                        e.shiftId, 
                        e.amount, 
                        e.description, 
                        e.createdAt, 
                        e.inventoryItemId, 
                        e.quantity,
                        COALESCE(s.cashierId, 0) AS cashierId,
                        COALESCE(u.username, 'غير معروف') AS cashierName,
                        COALESCE(inv.nameAr, '') AS inventoryName,
                        COALESCE(inv.unit, '') AS inventoryUnit
                    FROM expenses e
                    LEFT JOIN shifts s ON e.shiftId = s.id
                    LEFT JOIN users u ON s.cashierId = u.id
                    LEFT JOIN inventory inv ON e.inventoryItemId = inv.id
                    WHERE 1=1";

                if (fromDate.HasValue)
                {
                    query += " AND e.createdAt >= @fromDate";
                }
                if (toDate.HasValue)
                {
                    query += " AND e.createdAt <= @toDate";
                }
                if (shiftId.HasValue && shiftId.Value > 0)
                {
                    query += " AND e.shiftId = @shiftId";
                }
                if (cashierId.HasValue && cashierId.Value > 0)
                {
                    query += " AND s.cashierId = @cashierId";
                }

                query += " ORDER BY e.createdAt DESC";

                using (var cmd = new SqliteCommand(query, connection))
                {
                    if (fromDate.HasValue)
                    {
                        cmd.Parameters.AddWithValue("@fromDate", fromDate.Value.ToString("yyyy-MM-dd 00:00:00", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    if (toDate.HasValue)
                    {
                        cmd.Parameters.AddWithValue("@toDate", toDate.Value.ToString("yyyy-MM-dd 23:59:59", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    if (shiftId.HasValue && shiftId.Value > 0)
                    {
                        cmd.Parameters.AddWithValue("@shiftId", shiftId.Value);
                    }
                    if (cashierId.HasValue && cashierId.Value > 0)
                    {
                        cmd.Parameters.AddWithValue("@cashierId", cashierId.Value);
                    }

                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            list.Add(new Expense
                            {
                                Id = reader.GetInt32(0),
                                ShiftId = reader.GetInt32(1),
                                Amount = reader.GetDouble(2),
                                Description = reader.GetString(3),
                                CreatedAt = ParseDateTimeSafely(reader.GetString(4)),
                                InventoryItemId = reader.IsDBNull(5) ? (int?)null : reader.GetInt32(5),
                                Quantity = reader.IsDBNull(6) ? 0.0 : reader.GetDouble(6),
                                CashierId = reader.GetInt32(7),
                                CashierName = reader.GetString(8),
                                InventoryItemName = reader.GetString(9),
                                InventoryUnit = reader.GetString(10)
                            });
                        }
                    }
                }
            }
            return list;
        }

        public static List<Expense> GetExpensesByShift(int shiftId)
        {
            return GetAllExpenses(shiftId: shiftId);
        }

        public static void DeleteExpense(int expenseId)
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        // 1. Get the expense details to see if we need to revert inventory stock / update closed shift
                        int? inventoryItemId = null;
                        double quantity = 0;
                        int shiftId = 0;
                        bool found = false;
                        using (var cmd = new SqliteCommand("SELECT inventoryItemId, quantity, shiftId FROM expenses WHERE id = @id", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@id", expenseId);
                            using (var reader = cmd.ExecuteReader())
                            {
                                if (reader.Read())
                                {
                                    found = true;
                                    inventoryItemId = reader.IsDBNull(0) ? (int?)null : reader.GetInt32(0);
                                    quantity = reader.IsDBNull(1) ? 0.0 : reader.GetDouble(1);
                                    shiftId = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
                                }
                            }
                        }
                        if (!found) { transaction.Rollback(); return; }

                        // 2. Revert inventory stock if needed (never negative)
                        if (inventoryItemId.HasValue && inventoryItemId.Value > 0 && quantity > 0)
                        {
                            using (var cmd = new SqliteCommand("UPDATE inventory SET stockLevel = MAX(0, stockLevel - @qty) WHERE id = @id", connection, transaction))
                            {
                                cmd.Parameters.AddWithValue("@qty", quantity);
                                cmd.Parameters.AddWithValue("@id", inventoryItemId.Value);
                                cmd.ExecuteNonQuery();
                            }
                        }

                        // 3. Delete the expense
                        using (var cmd = new SqliteCommand("DELETE FROM expenses WHERE id = @id", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@id", expenseId);
                            cmd.ExecuteNonQuery();
                        }

                        bool shiftUpdated = RecalculateClosedShiftSnapshotInternal(connection, transaction, shiftId);

                        transaction.Commit();
                        if (shiftUpdated)
                            MarkDomainDirty("expenses", "inventory", "shifts");
                        else
                            MarkDomainDirty("expenses", "inventory");
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        public static void UpdateExpense(int expenseId, double amount, string description, int? inventoryItemId = null, double quantity = 0)
        {
            if (!double.IsFinite(amount) || amount <= 0)
                throw new ArgumentException("مبلغ المصروف يجب أن يكون رقماً موجباً.", nameof(amount));
            if (!double.IsFinite(quantity) || quantity < 0)
                throw new ArgumentException("الكمية يجب أن تكون صفراً أو موجبة.", nameof(quantity));
            amount = Math.Round(amount, 2);

            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        // 1. Retrieve current/old expense values to revert old inventory stock
                        int? oldInventoryItemId = null;
                        double oldQuantity = 0;
                        int shiftId = 0;
                        bool found = false;
                        using (var cmd = new SqliteCommand("SELECT inventoryItemId, quantity, shiftId FROM expenses WHERE id = @id", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@id", expenseId);
                            using (var reader = cmd.ExecuteReader())
                            {
                                if (reader.Read())
                                {
                                    found = true;
                                    oldInventoryItemId = reader.IsDBNull(0) ? (int?)null : reader.GetInt32(0);
                                    oldQuantity = reader.IsDBNull(1) ? 0.0 : reader.GetDouble(1);
                                    shiftId = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
                                }
                            }
                        }
                        if (!found) { transaction.Rollback(); return; }

                        // 2. Update the expense record first & verify row exists (prevents phantom stock inflation!)
                        int affected;
                        using (var cmd = new SqliteCommand(@"
                            UPDATE expenses 
                            SET amount = @amount, description = @description, inventoryItemId = @inventoryItemId, quantity = @quantity 
                            WHERE id = @id", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@amount", amount);
                            cmd.Parameters.AddWithValue("@description", description);
                            cmd.Parameters.AddWithValue("@inventoryItemId", (object?)inventoryItemId ?? DBNull.Value);
                            cmd.Parameters.AddWithValue("@quantity", quantity);
                            cmd.Parameters.AddWithValue("@id", expenseId);
                            affected = cmd.ExecuteNonQuery();
                        }
                        if (affected == 0) { transaction.Rollback(); return; }

                        // 3. Revert old inventory stock (clamped at 0)
                        if (oldInventoryItemId.HasValue && oldInventoryItemId.Value > 0 && oldQuantity > 0)
                        {
                            using (var cmd = new SqliteCommand("UPDATE inventory SET stockLevel = MAX(0, stockLevel - @deduction) WHERE id = @id", connection, transaction))
                            {
                                cmd.Parameters.AddWithValue("@deduction", oldQuantity);
                                cmd.Parameters.AddWithValue("@id", oldInventoryItemId.Value);
                                cmd.ExecuteNonQuery();
                            }
                        }

                        // 4. Apply new inventory stock if it is linked
                        if (inventoryItemId.HasValue && inventoryItemId.Value > 0 && quantity > 0)
                        {
                            using (var cmd = new SqliteCommand("UPDATE inventory SET stockLevel = stockLevel + @addition WHERE id = @id", connection, transaction))
                            {
                                cmd.Parameters.AddWithValue("@addition", quantity);
                                cmd.Parameters.AddWithValue("@id", inventoryItemId.Value);
                                cmd.ExecuteNonQuery();
                            }
                        }

                        bool shiftUpdated = RecalculateClosedShiftSnapshotInternal(connection, transaction, shiftId);

                        transaction.Commit();
                        if (shiftUpdated)
                            MarkDomainDirty("expenses", "inventory", "shifts");
                        else
                            MarkDomainDirty("expenses", "inventory");
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        public static void GetShiftStats(int shiftId, out double cashSales, out double cardSales, out double totalExpenses, out double debtCashPayments, out double debtCardPayments)
        {
            cashSales = 0;
            cardSales = 0;
            totalExpenses = 0;
            debtCashPayments = 0;
            debtCardPayments = 0;

            using var connection = OpenConnection();

            // 1. Get shift start/end times — if shift doesn't exist, return 0s immediately!
            string? startTime = null;
            string? endTime = null;
            using (var cmd = new SqliteCommand("SELECT startTime, endTime FROM shifts WHERE id = @shiftId", connection))
            {
                cmd.Parameters.AddWithValue("@shiftId", shiftId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read())
                {
                    return;
                }
                startTime = reader.GetString(0);
                endTime = reader.IsDBNull(1) ? null : reader.GetString(1);
            }

            // 2. Query cash/card sales (preferring exact shiftId, with legacy time-range fallback for old rows where shiftId IS NULL)
            string salesSql = @"
                SELECT 
                    COALESCE(SUM(CASE WHEN paymentMethod = 'Cash' THEN total ELSE 0 END), 0.0) AS cashSales,
                    COALESCE(SUM(CASE WHEN paymentMethod = 'Card' THEN total ELSE 0 END), 0.0) AS cardSales
                FROM orders
                WHERE status = 'Completed'
                  AND (shiftId = @shiftId OR (shiftId IS NULL AND completedAt >= @startTime AND (@endTime IS NULL OR completedAt <= @endTime)))";
            using (var cmd = new SqliteCommand(salesSql, connection))
            {
                cmd.Parameters.AddWithValue("@shiftId", shiftId);
                cmd.Parameters.AddWithValue("@startTime", startTime);
                cmd.Parameters.AddWithValue("@endTime", (object?)endTime ?? DBNull.Value);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    cashSales = Math.Round(reader.GetDouble(0), 2);
                    cardSales = Math.Round(reader.GetDouble(1), 2);
                }
            }

            // 3. Query total expenses for this shift
            using (var cmd = new SqliteCommand("SELECT COALESCE(SUM(amount), 0.0) FROM expenses WHERE shiftId = @shiftId", connection))
            {
                cmd.Parameters.AddWithValue("@shiftId", shiftId);
                totalExpenses = Math.Round(Convert.ToDouble(cmd.ExecuteScalar() ?? 0.0), 2);
            }

            // 4. Query debt payments (repayments) made during this shift
            string debtPaymentsSql = @"
                SELECT 
                    COALESCE(SUM(CASE WHEN paymentMethod = 'Cash' THEN amountPaid ELSE 0 END), 0.0) AS debtCash,
                    COALESCE(SUM(CASE WHEN paymentMethod = 'Card' THEN amountPaid ELSE 0 END), 0.0) AS debtCard
                FROM debt_payments
                WHERE shiftId = @shiftId";
            using (var cmd = new SqliteCommand(debtPaymentsSql, connection))
            {
                cmd.Parameters.AddWithValue("@shiftId", shiftId);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    debtCashPayments = Math.Round(reader.GetDouble(0), 2);
                    debtCardPayments = Math.Round(reader.GetDouble(1), 2);
                }
            }
        }

        public static int ProcessPartialPayment(int tableId, int orderId, int cashierId, string paidItemsJson, double paidTotal, string paymentMethod, string remainingItemsJson, double remainingTotal, int? debtorId = null, string? debtNotes = null, double paidDiscount = 0, double? remainingDiscount = null, string? deferredDebtLoyaltyJson = null)
        {
            if (string.Equals(paymentMethod, "Debt", StringComparison.OrdinalIgnoreCase) && !debtorId.HasValue)
                throw new ArgumentException("لا يمكن تسجيل الدفع الجزئي كدين بدون تحديد اسم المدين.", nameof(debtorId));
            if (!double.IsFinite(paidTotal) || paidTotal < 0)
                throw new ArgumentException("مبلغ الدفع الجزئي غير صالح.", nameof(paidTotal));
            if (!double.IsFinite(paidDiscount) || paidDiscount < 0) paidDiscount = 0;

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                // Verify original order is still Active & snapshot its current real items for custom-amount inventory deduction
                string originalItemsJson = "[]";
                double originalDiscount = 0;
                using (var checkOrig = new SqliteCommand("SELECT status, itemsJson, COALESCE(discount, 0) FROM orders WHERE id = @orderId", connection, transaction))
                {
                    checkOrig.Parameters.AddWithValue("@orderId", orderId);
                    using var r = checkOrig.ExecuteReader();
                    if (!r.Read() || !string.Equals(r.GetString(0), "Active", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("الطلب الأصلي لم يعد نشطاً.");
                    }
                    originalItemsJson = r.IsDBNull(1) ? "[]" : r.GetString(1);
                    originalDiscount = r.IsDBNull(2) ? 0 : r.GetDouble(2);
                }

                int? activeShiftId = GetActiveShiftIdInternal(connection, transaction);
                long newOrderId = 0;
                string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
                string insertOrderSql = @"
                    INSERT INTO orders (tableId, cashierId, itemsJson, total, discount, paymentMethod, status, createdAt, completedAt, shiftId)
                    VALUES (@tableId, @cashierId, @itemsJson, @total, @discount, @payment, 'Completed', @created, @completed, @shiftId);
                    SELECT last_insert_rowid();";
                using (var cmd = new SqliteCommand(insertOrderSql, connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@tableId", tableId);
                    cmd.Parameters.AddWithValue("@cashierId", cashierId);
                    cmd.Parameters.AddWithValue("@itemsJson", paidItemsJson);
                    cmd.Parameters.AddWithValue("@total", Math.Round(paidTotal, 2));
                    cmd.Parameters.AddWithValue("@discount", Math.Round(paidDiscount, 2));
                    cmd.Parameters.AddWithValue("@payment", paymentMethod);
                    cmd.Parameters.AddWithValue("@created", nowStr);
                    cmd.Parameters.AddWithValue("@completed", nowStr);
                    cmd.Parameters.AddWithValue("@shiftId", (object?)activeShiftId ?? DBNull.Value);
                    newOrderId = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
                }

                // If payment is Debt and debtorId is specified, insert into debts table
                if (string.Equals(paymentMethod, "Debt", StringComparison.OrdinalIgnoreCase) && debtorId.HasValue)
                {
                    using var cmd = new SqliteCommand(@"
                        INSERT INTO debts (debtorId, orderId, amount, remainingAmount, notes, createdAt, status, loyaltyJson, loyaltyAwarded)
                        VALUES (@debtorId, @orderId, @amount, @amount, @notes, @createdAt, 'Pending', @loyaltyJson, 0)", connection, transaction);
                    cmd.Parameters.AddWithValue("@debtorId", debtorId.Value);
                    cmd.Parameters.AddWithValue("@orderId", newOrderId);
                    cmd.Parameters.AddWithValue("@amount", Math.Round(paidTotal, 2));
                    cmd.Parameters.AddWithValue("@notes", (object?)debtNotes ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@createdAt", nowStr);
                    cmd.Parameters.AddWithValue("@loyaltyJson", string.IsNullOrWhiteSpace(deferredDebtLoyaltyJson) ? DBNull.Value : deferredDebtLoyaltyJson);
                    cmd.ExecuteNonQuery();
                }

                var paidItems = JsonSerializer.Deserialize<List<OrderItem>>(paidItemsJson) ?? new List<OrderItem>();
                bool hasRealPaidItems = paidItems.Any(i => i.ProductId > 0);
                if (hasRealPaidItems)
                {
                    DeductInventoryForItems(connection, transaction, paidItems);
                }

                var remainingItems = JsonSerializer.Deserialize<List<OrderItem>>(remainingItemsJson) ?? new List<OrderItem>();
                if (remainingItems.Count > 0 && remainingTotal > 0.01)
                {
                    double remDisc = remainingDiscount.HasValue ? Math.Max(0, Math.Round(remainingDiscount.Value, 2)) : Math.Max(0, Math.Round(originalDiscount - paidDiscount, 2));
                    using var cmd = new SqliteCommand("UPDATE orders SET itemsJson = @itemsJson, total = @total, discount = @discount WHERE id = @orderId AND status = 'Active'", connection, transaction);
                    cmd.Parameters.AddWithValue("@itemsJson", remainingItemsJson);
                    cmd.Parameters.AddWithValue("@total", Math.Round(Math.Max(0, remainingTotal), 2));
                    cmd.Parameters.AddWithValue("@discount", remDisc);
                    cmd.Parameters.AddWithValue("@orderId", orderId);
                    cmd.ExecuteNonQuery();
                }
                else
                {
                    // Final split payment finished!
                    // Deduct ANY remaining real items from originalOrder not already deducted in paidItems
                    // (fixes mixed custom-amount + item split leaking inventory for undeducted items!)
                    var origRealItems = (JsonSerializer.Deserialize<List<OrderItem>>(originalItemsJson) ?? new List<OrderItem>())
                        .Where(i => i.ProductId > 0).ToList();
                    if (!hasRealPaidItems)
                    {
                        DeductInventoryForItems(connection, transaction, origRealItems);
                    }
                    else
                    {
                        var remainingToDeduct = new List<OrderItem>();
                        var paidPool = paidItems.Where(i => i.ProductId > 0)
                            .Select(p => new OrderItem
                            {
                                ProductId = p.ProductId,
                                NameAr = p.NameAr,
                                SelectedSize = p.SelectedSize,
                                Modifiers = p.Modifiers,
                                Price = p.Price,
                                Quantity = p.Quantity
                            }).ToList();

                        foreach (var orig in origRealItems)
                        {
                            int need = orig.Quantity;
                            foreach (var p in paidPool.Where(x => x.ProductId == orig.ProductId && x.Quantity > 0 &&
                                (x.SelectedSize ?? "") == (orig.SelectedSize ?? "") &&
                                (x.Modifiers ?? "") == (orig.Modifiers ?? "")))
                            {
                                int used = Math.Min(need, p.Quantity);
                                p.Quantity -= used;
                                need -= used;
                                if (need == 0) break;
                            }
                            if (need > 0)
                            {
                                remainingToDeduct.Add(new OrderItem
                                {
                                    ProductId = orig.ProductId,
                                    NameAr = orig.NameAr,
                                    SelectedSize = orig.SelectedSize,
                                    Modifiers = orig.Modifiers,
                                    Price = orig.Price,
                                    Quantity = need
                                });
                            }
                        }
                        if (remainingToDeduct.Count > 0)
                        {
                            DeductInventoryForItems(connection, transaction, remainingToDeduct);
                        }
                    }

                    // Mark original order SplitClosed with total = 0 so revenue & expectedCash are NEVER double-counted!
                    using (var cmd = new SqliteCommand("UPDATE orders SET status = 'SplitClosed', total = 0, discount = 0, itemsJson = '[]', completedAt = @completed WHERE id = @orderId AND status = 'Active'", connection, transaction))
                    {
                        cmd.Parameters.AddWithValue("@completed", nowStr);
                        cmd.Parameters.AddWithValue("@orderId", orderId);
                        cmd.ExecuteNonQuery();
                    }

                    if (tableId > 0)
                    {
                        using var cmd = new SqliteCommand("UPDATE tables SET status = 'Free', currentOrderId = NULL WHERE id = @tableId", connection, transaction);
                        cmd.Parameters.AddWithValue("@tableId", tableId);
                        cmd.ExecuteNonQuery();
                    }
                }

                transaction.Commit();
                if (string.Equals(paymentMethod, "Debt", StringComparison.OrdinalIgnoreCase) && debtorId.HasValue)
                    MarkDomainDirty("tables", "orders", "inventory", "debts");
                else
                    MarkDomainDirty("tables", "orders", "inventory");
                return (int)newOrderId;
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }
        #endregion
        #endregion

        private static Dictionary<string, long> SnapshotCurrentCloudRevisions()
        {
            var revs = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(DbPath)) return revs;
                using var conn = new SqliteConnection($"Data Source={DbPath};Mode=ReadOnly;Pooling=False");
                conn.Open();
                foreach (var d in SyncDomainNames)
                {
                    revs[d] = ReadMetaLongInternal(conn, null, $"cloud_rev_{d}");
                }
            }
            catch { }
            return revs;
        }

        private static void RestoreRevisionsAndMarkAllDirty(Dictionary<string, long> preRestoreRevs)
        {
            try
            {
                using var conn = new SqliteConnection($"Data Source={DbPath};Pooling=False");
                conn.Open();
                using var tx = conn.BeginTransaction();
                foreach (var d in SyncDomainNames)
                {
                    long preRev = preRestoreRevs.TryGetValue(d, out var pr) ? pr : 0;
                    long restoredRev = ReadMetaLongInternal(conn, tx, $"cloud_rev_{d}");
                    long maxRev = Math.Max(preRev, restoredRev);
                    SetMetaInternal(conn, tx, $"cloud_rev_{d}", maxRev.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    SetMetaInternal(conn, tx, $"cloud_dirty_{d}", "1");
                    long nextSeq = ReadMetaLongInternal(conn, tx, $"cloud_mut_seq_{d}") + 1;
                    SetMetaInternal(conn, tx, $"cloud_mut_seq_{d}", nextSeq.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                tx.Commit();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"RestoreRevisionsAndMarkAllDirty warning: {ex.Message}");
            }
            finally
            {
                SqliteConnection.ClearAllPools();
            }
        }

        #region Backup and Restore
        public static void BackupDatabase(string targetPath)
        {
            // Close connection pool so SQLite doesn't lock the file and backup using the SQLite Backup API
            SqliteConnection.ClearAllPools();
            if (File.Exists(DbPath))
            {
                try
                {
                    using (var source = new SqliteConnection($"Data Source={DbPath};Pooling=False"))
                    using (var destination = new SqliteConnection($"Data Source={targetPath};Pooling=False"))
                    {
                        source.Open();
                        destination.Open();
                        source.BackupDatabase(destination);
                    }
                }
                finally
                {
                    SqliteConnection.ClearAllPools();
                }
            }
            else
            {
                throw new FileNotFoundException("لم يتم العثور على قاعدة البيانات الحالية لنسخها.");
            }
        }

        public static void RestoreDatabase(string sourcePath)
        {
            // Close connection pool so SQLite doesn't lock the file
            SqliteConnection.ClearAllPools();

            if (File.Exists(sourcePath))
            {
                var preRevs = SnapshotCurrentCloudRevisions();
                try
                {
                    using (var source = new SqliteConnection($"Data Source={sourcePath};Pooling=False"))
                    using (var destination = new SqliteConnection($"Data Source={DbPath};Pooling=False"))
                    {
                        source.Open();
                        destination.Open();
                        source.BackupDatabase(destination);
                    }
                }
                finally
                {
                    SqliteConnection.ClearAllPools();
                }
                RestoreRevisionsAndMarkAllDirty(preRevs);
            }
            else
            {
                throw new FileNotFoundException("لم يتم العثور على ملف النسخة الاحتياطية المحدد.");
            }
        }

        public static void BackupFullSystemZip(string targetZipPath)
        {
            // Create a temporary directory to gather files
            string tempDir = Path.Combine(Path.GetTempPath(), "DoubleShoterBackup_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            
            try
            {
                // 1. Backup SQLite database file using SQLite API (Pooling=False prevents locked temp handles!)
                if (File.Exists(DbPath))
                {
                    string dbDest = Path.Combine(tempDir, "double_shoter.db");
                    SqliteConnection.ClearAllPools();
                    using (var source = new SqliteConnection($"Data Source={DbPath};Pooling=False"))
                    using (var destination = new SqliteConnection($"Data Source={dbDest};Pooling=False"))
                    {
                        source.Open();
                        destination.Open();
                        source.BackupDatabase(destination);
                    }
                    SqliteConnection.ClearAllPools();
                }
                
                // 1.5. Copy app_settings.json file if it exists
                string settingsSource = DoubleShoter.Helpers.AppPaths.SettingsPath;
                if (File.Exists(settingsSource))
                {
                    string settingsDest = Path.Combine(tempDir, "app_settings.json");
                    File.Copy(settingsSource, settingsDest, true);
                }
                
                // 2. Copy Images folder if it exists
                string imagesSource = DoubleShoter.Helpers.AppPaths.ImagesPath;
                if (Directory.Exists(imagesSource))
                {
                    string imagesDest = Path.Combine(tempDir, "Images");
                    Directory.CreateDirectory(imagesDest);
                    
                    foreach (string file in Directory.GetFiles(imagesSource))
                    {
                        string destFile = Path.Combine(imagesDest, Path.GetFileName(file));
                        File.Copy(file, destFile, true);
                    }
                }
                
                // 3. Compress the temp folder to zip
                if (File.Exists(targetZipPath))
                {
                    File.Delete(targetZipPath);
                }
                ZipFile.CreateFromDirectory(tempDir, targetZipPath);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                // 4. Delete temp directory
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }
        }

        public static void RestoreFullSystemZip(string sourceZipPath)
        {
            // Clear connection pools to unlock database file
            SqliteConnection.ClearAllPools();
            var preRevs = SnapshotCurrentCloudRevisions();
            
            // Extract zip to a temporary folder
            string tempDir = Path.Combine(Path.GetTempPath(), "DoubleShoterRestore_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            
            try
            {
                ZipFile.ExtractToDirectory(sourceZipPath, tempDir);
                
                // 1. Restore Database file (Pooling=False prevents locked temp handles!)
                string tempDbPath = Path.Combine(tempDir, "double_shoter.db");
                if (File.Exists(tempDbPath))
                {
                    using (var source = new SqliteConnection($"Data Source={tempDbPath};Pooling=False"))
                    using (var destination = new SqliteConnection($"Data Source={DbPath};Pooling=False"))
                    {
                        source.Open();
                        destination.Open();
                        source.BackupDatabase(destination);
                    }
                    SqliteConnection.ClearAllPools();
                    RestoreRevisionsAndMarkAllDirty(preRevs);
                }
                
                // 1.5. Restore app_settings.json file if it exists
                string tempSettingsPath = Path.Combine(tempDir, "app_settings.json");
                if (File.Exists(tempSettingsPath))
                {
                    string appSettingsPath = DoubleShoter.Helpers.AppPaths.SettingsPath;
                    File.Copy(tempSettingsPath, appSettingsPath, true);
                }
                
                // 2. Restore Images
                string tempImagesPath = Path.Combine(tempDir, "Images");
                if (Directory.Exists(tempImagesPath))
                {
                    string appImagesPath = DoubleShoter.Helpers.AppPaths.ImagesPath;
                    if (!Directory.Exists(appImagesPath))
                    {
                        Directory.CreateDirectory(appImagesPath);
                    }
                    
                    foreach (string file in Directory.GetFiles(tempImagesPath))
                    {
                        string destFile = Path.Combine(appImagesPath, Path.GetFileName(file));
                        File.Copy(file, destFile, true);
                    }
                }
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                // Clean up temp directory
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }
        }

        public static void BackupFullSystemJson(string targetJsonPath)
        {
            var backupData = new FullSystemBackupData();

            // 1. Backup SQLite database file to a temp location using SQLite Backup API
            if (File.Exists(DbPath))
            {
                string tempDbFile = Path.Combine(Path.GetTempPath(), "temp_db_" + Guid.NewGuid().ToString("N") + ".db");
                SqliteConnection.ClearAllPools();
                using (var source = new SqliteConnection(ConnectionString))
                using (var destination = new SqliteConnection($"Data Source={tempDbFile};Pooling=False"))
                {
                    source.Open();
                    destination.Open();
                    source.BackupDatabase(destination);
                }
                SqliteConnection.ClearAllPools();

                try
                {
                    byte[] dbBytes = File.ReadAllBytes(tempDbFile);
                    backupData.DatabaseBase64 = Convert.ToBase64String(dbBytes);
                }
                finally
                {
                    if (File.Exists(tempDbFile))
                    {
                        File.Delete(tempDbFile);
                    }
                }
            }
            else
            {
                throw new FileNotFoundException("لم يتم العثور على قاعدة البيانات الحالية لنسخها.");
            }

            // 2. Read app_settings.json if it exists
            string settingsPath = DoubleShoter.Helpers.AppPaths.SettingsPath;
            if (File.Exists(settingsPath))
            {
                backupData.SettingsJson = File.ReadAllText(settingsPath);
            }

            // 3. Read all images in Images folder
            string imagesPath = DoubleShoter.Helpers.AppPaths.ImagesPath;
            if (Directory.Exists(imagesPath))
            {
                foreach (string file in Directory.GetFiles(imagesPath))
                {
                    try
                    {
                        byte[] imgBytes = File.ReadAllBytes(file);
                        string fileName = Path.GetFileName(file);
                        backupData.Images[fileName] = Convert.ToBase64String(imgBytes);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to backup image {file}: {ex.Message}");
                    }
                }
            }

            // 4. Serialize to target path
            var options = new JsonSerializerOptions { WriteIndented = true };
            string json = JsonSerializer.Serialize(backupData, options);
            File.WriteAllText(targetJsonPath, json);
        }

        public static void RestoreFullSystemJson(string sourceJsonPath)
        {
            if (!File.Exists(sourceJsonPath))
            {
                throw new FileNotFoundException("لم يتم العثور على ملف النسخة الاحتياطية المحدد.");
            }

            // 1. Read and deserialize JSON
            string json = File.ReadAllText(sourceJsonPath);
            var backupData = JsonSerializer.Deserialize<FullSystemBackupData>(json);
            if (backupData == null)
            {
                throw new InvalidDataException("ملف النسخة الاحتياطية غير صالح أو فارغ.");
            }

            // Clear connection pools to unlock database file
            SqliteConnection.ClearAllPools();

            // 2. Restore Database (verify integrity BEFORE overwriting live DB, and preserve max cloud revisions!)
            if (!string.IsNullOrEmpty(backupData.DatabaseBase64))
            {
                var preRevs = SnapshotCurrentCloudRevisions();
                byte[] dbBytes = Convert.FromBase64String(backupData.DatabaseBase64);
                string tempDbFile = Path.Combine(Path.GetTempPath(), "temp_restore_" + Guid.NewGuid().ToString("N") + ".db");
                try
                {
                    File.WriteAllBytes(tempDbFile, dbBytes);

                    // Integrity verification before touching live DB
                    using (var verifyConn = new SqliteConnection($"Data Source={tempDbFile};Mode=ReadOnly;Pooling=False"))
                    {
                        verifyConn.Open();
                        using var verifyCmd = new SqliteCommand("PRAGMA integrity_check(1);", verifyConn);
                        if (!string.Equals(verifyCmd.ExecuteScalar()?.ToString(), "ok", StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException("ملف قاعدة البيانات داخل النسخة الاحتياطية تالف ولا يمكن استعادته.");
                        }
                    }

                    SqliteConnection.ClearAllPools();
                    using (var source = new SqliteConnection($"Data Source={tempDbFile};Pooling=False"))
                    using (var destination = new SqliteConnection($"Data Source={DbPath};Pooling=False"))
                    {
                        source.Open();
                        destination.Open();
                        source.BackupDatabase(destination);
                    }
                    SqliteConnection.ClearAllPools();
                    RestoreRevisionsAndMarkAllDirty(preRevs);
                }
                finally
                {
                    SqliteConnection.ClearAllPools();
                    if (File.Exists(tempDbFile))
                    {
                        try { File.Delete(tempDbFile); } catch { }
                    }
                }
            }

            // 3. Restore app_settings.json
            if (!string.IsNullOrEmpty(backupData.SettingsJson))
            {
                string settingsPath = DoubleShoter.Helpers.AppPaths.SettingsPath;
                File.WriteAllText(settingsPath, backupData.SettingsJson);
                SettingsHelper.Load();
            }

            // 4. Restore Images (strict Path Traversal protection!)
            if (backupData.Images != null && backupData.Images.Count > 0)
            {
                string imagesPath = DoubleShoter.Helpers.AppPaths.ImagesPath;
                if (!Directory.Exists(imagesPath))
                {
                    Directory.CreateDirectory(imagesPath);
                }
                string fullImagesRoot = Path.GetFullPath(imagesPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

                foreach (var pair in backupData.Images)
                {
                    try
                    {
                        string rawKey = pair.Key;
                        if (string.IsNullOrWhiteSpace(rawKey)) continue;
                        // Reject any traversal segments or rooted paths immediately
                        if (rawKey.Contains("..") || Path.IsPathRooted(rawKey) || rawKey.Contains('/') || rawKey.Contains('\\'))
                        {
                            System.Diagnostics.Debug.WriteLine($"Blocked unsafe path traversal key in backup restore: {rawKey}");
                            continue;
                        }

                        string safeName = Path.GetFileName(rawKey);
                        if (string.IsNullOrWhiteSpace(safeName)) continue;

                        string destFile = Path.GetFullPath(Path.Combine(imagesPath, safeName));
                        if (!destFile.StartsWith(fullImagesRoot, StringComparison.OrdinalIgnoreCase))
                        {
                            System.Diagnostics.Debug.WriteLine($"Blocked out-of-root restore path: {destFile}");
                            continue;
                        }

                        string base64Data = pair.Value;
                        if (!string.IsNullOrEmpty(base64Data))
                        {
                            byte[] imgBytes = Convert.FromBase64String(base64Data);
                            File.WriteAllBytes(destFile, imgBytes);
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to restore image {pair.Key}: {ex.Message}");
                    }
                }
            }
        }
        #endregion

        #region Debts Management
        public static List<Debtor> GetDebtors()
        {
            var list = new List<Debtor>();
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                string sql = @"
                    SELECT d.id, d.name, d.phone, d.createdAt,
                           COALESCE((SELECT SUM(remainingAmount) FROM debts WHERE debtorId = d.id AND status = 'Pending'), 0.0) AS outstanding
                    FROM debtors d
                    ORDER BY d.name";
                using (var cmd = new SqliteCommand(sql, connection))
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        list.Add(new Debtor
                        {
                            Id = reader.GetInt32(0),
                            Name = reader.GetString(1),
                            Phone = reader.IsDBNull(2) ? null : reader.GetString(2),
                            CreatedAt = reader.GetString(3),
                            TotalOutstanding = reader.GetDouble(4)
                        });
                    }
                }
            }
            return list;
        }

        public static int AddDebtor(string name, string? phone)
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var cmd = new SqliteCommand("INSERT INTO debtors (name, phone, createdAt) VALUES (@name, @phone, @createdAt); SELECT last_insert_rowid();", connection))
                {
                    cmd.Parameters.AddWithValue("@name", name);
                    cmd.Parameters.AddWithValue("@phone", (object?)phone ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@createdAt", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
                    int newDebtorId = Convert.ToInt32(cmd.ExecuteScalar());
                    MarkDomainDirty("debts");
                    return newDebtorId;
                }
            }
        }

        public static void DeleteDebtor(int debtorId)
        {
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                {
                    try
                    {
                        // Check if debtor has outstanding debt
                        double outstanding = 0;
                        using (var cmd = new SqliteCommand("SELECT SUM(remainingAmount) FROM debts WHERE debtorId = @debtorId AND status = 'Pending'", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@debtorId", debtorId);
                            var val = cmd.ExecuteScalar();
                            outstanding = (val == null || val == DBNull.Value) ? 0.0 : Convert.ToDouble(val);
                        }

                        if (outstanding > 0.01)
                        {
                            throw new InvalidOperationException("لا يمكن حذف مدين لديه ديون مستحقة غير مسددة.");
                        }

                        // Delete allocations, payments and debts first (clean cascading manually)
                        using (var cmd = new SqliteCommand("DELETE FROM debt_payment_allocations WHERE paymentId IN (SELECT id FROM debt_payments WHERE debtorId = @debtorId) OR debtId IN (SELECT id FROM debts WHERE debtorId = @debtorId);", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@debtorId", debtorId);
                            cmd.ExecuteNonQuery();
                        }

                        using (var cmd = new SqliteCommand("DELETE FROM debt_payments WHERE debtorId = @debtorId", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@debtorId", debtorId);
                            cmd.ExecuteNonQuery();
                        }

                        using (var cmd = new SqliteCommand("DELETE FROM debts WHERE debtorId = @debtorId", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@debtorId", debtorId);
                            cmd.ExecuteNonQuery();
                        }

                        using (var cmd = new SqliteCommand("DELETE FROM debtors WHERE id = @debtorId", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@debtorId", debtorId);
                            cmd.ExecuteNonQuery();
                        }

                        transaction.Commit();
                        MarkDomainDirty("debts");
                    }
                    catch
                    {
                        transaction.Rollback();
                        throw;
                    }
                }
            }
        }

        public static List<Debt> GetDebtsByDebtor(int debtorId)
        {
            var list = new List<Debt>();
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                string sql = @"
                    SELECT d.id, d.debtorId, db.name, d.orderId, d.amount, d.remainingAmount, d.notes, d.createdAt, d.status
                    FROM debts d
                    JOIN debtors db ON d.debtorId = db.id
                    WHERE d.debtorId = @debtorId
                    ORDER BY d.createdAt DESC";
                using (var cmd = new SqliteCommand(sql, connection))
                {
                    cmd.Parameters.AddWithValue("@debtorId", debtorId);
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            list.Add(new Debt
                            {
                                Id = reader.GetInt32(0),
                                DebtorId = reader.GetInt32(1),
                                DebtorName = reader.GetString(2),
                                OrderId = reader.IsDBNull(3) ? (int?)null : reader.GetInt32(3),
                                Amount = reader.GetDouble(4),
                                RemainingAmount = reader.GetDouble(5),
                                Notes = reader.IsDBNull(6) ? null : reader.GetString(6),
                                CreatedAt = reader.GetString(7),
                                Status = reader.GetString(8)
                            });
                        }
                    }
                }
            }
            return list;
        }

        public static List<DebtPayment> GetPaymentsByDebtor(int debtorId)
        {
            var list = new List<DebtPayment>();
            using (var connection = new SqliteConnection(ConnectionString))
            {
                connection.Open();
                string sql = @"
                    SELECT p.id, p.debtorId, db.name, p.debtId, p.amountPaid, p.paymentMethod, p.notes, p.paidAt
                    FROM debt_payments p
                    JOIN debtors db ON p.debtorId = db.id
                    WHERE p.debtorId = @debtorId
                    ORDER BY p.paidAt DESC";
                using (var cmd = new SqliteCommand(sql, connection))
                {
                    cmd.Parameters.AddWithValue("@debtorId", debtorId);
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            list.Add(new DebtPayment
                            {
                                Id = reader.GetInt32(0),
                                DebtorId = reader.GetInt32(1),
                                DebtorName = reader.GetString(2),
                                DebtId = reader.IsDBNull(3) ? (int?)null : reader.GetInt32(3),
                                AmountPaid = reader.GetDouble(4),
                                PaymentMethod = reader.GetString(5),
                                Notes = reader.IsDBNull(6) ? null : reader.GetString(6),
                                PaidAt = reader.GetString(7)
                            });
                        }
                    }
                }
            }
            return list;
        }

        public static void RecordDebtPayment(int debtorId, int? debtId, double amount, string paymentMethod, string? notes, int? shiftId = null)
        {
            if (!double.IsFinite(amount) || amount <= 0) return;
            amount = Math.Round(amount, 2);

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                // Verify supplied shiftId is actually Open; never silently book a payment onto a Closed shift!
                if (!shiftId.HasValue || shiftId.Value <= 0 || !IsShiftOpenInternal(connection, transaction, shiftId.Value))
                {
                    shiftId = GetActiveShiftIdInternal(connection, transaction);
                }

                // Validate against overpayment BEFORE inserting payment record
                double outstandingBalance = 0;
                if (debtId.HasValue)
                {
                    using var checkCmd = new SqliteCommand("SELECT remainingAmount FROM debts WHERE id = @debtId AND debtorId = @debtorId AND status = 'Pending'", connection, transaction);
                    checkCmd.Parameters.AddWithValue("@debtId", debtId.Value);
                    checkCmd.Parameters.AddWithValue("@debtorId", debtorId);
                    var val = checkCmd.ExecuteScalar();
                    if (val == null || val == DBNull.Value)
                        throw new InvalidOperationException("الدين المحدد مسدد بالفعل أو غير موجود.");
                    outstandingBalance = Convert.ToDouble(val);
                }
                else
                {
                    using var checkCmd = new SqliteCommand("SELECT COALESCE(SUM(remainingAmount), 0.0) FROM debts WHERE debtorId = @debtorId AND status = 'Pending'", connection, transaction);
                    checkCmd.Parameters.AddWithValue("@debtorId", debtorId);
                    outstandingBalance = Convert.ToDouble(checkCmd.ExecuteScalar() ?? 0.0);
                }

                if (outstandingBalance <= 0.001)
                    throw new InvalidOperationException("لا يوجد رصيد دين مستحق للسداد.");
                if (amount > outstandingBalance + 0.01)
                    throw new InvalidOperationException($"مبلغ السداد ({amount:F2} ₪) يتجاوز الرصيد المستحق ({outstandingBalance:F2} ₪).");

                long paymentId = 0;
                string paidAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

                // 1. Insert into debt_payments
                using (var cmd = new SqliteCommand(@"
                    INSERT INTO debt_payments (debtorId, debtId, amountPaid, paymentMethod, notes, paidAt, shiftId)
                    VALUES (@debtorId, @debtId, @amount, @paymentMethod, @notes, @paidAt, @shiftId);
                    SELECT last_insert_rowid();", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@debtorId", debtorId);
                    cmd.Parameters.AddWithValue("@debtId", (object?)debtId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@amount", amount);
                    cmd.Parameters.AddWithValue("@paymentMethod", paymentMethod);
                    cmd.Parameters.AddWithValue("@notes", (object?)notes ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@paidAt", paidAt);
                    cmd.Parameters.AddWithValue("@shiftId", (object?)shiftId ?? DBNull.Value);
                    paymentId = (long)(cmd.ExecuteScalar() ?? 0L);
                }

                // 2. Update remainingAmount and status of debts + record exact allocations + enqueue deferred ROMA Club loyalty when paid in full!
                if (debtId.HasValue)
                {
                    double newRem = Math.Round(Math.Max(0, outstandingBalance - amount), 2);
                    if (newRem <= 0.01) newRem = 0.0;
                    string newStatus = newRem <= 0.0 ? "Paid" : "Pending";

                    long debtOrderId = 0;
                    string? loyaltyJson = null;
                    int loyaltyAwarded = 0;
                    using (var infoCmd = new SqliteCommand("SELECT COALESCE(orderId, 0), loyaltyJson, COALESCE(loyaltyAwarded, 0) FROM debts WHERE id = @debtId", connection, transaction))
                    {
                        infoCmd.Parameters.AddWithValue("@debtId", debtId.Value);
                        using var ir = infoCmd.ExecuteReader();
                        if (ir.Read())
                        {
                            debtOrderId = ir.GetInt64(0);
                            loyaltyJson = ir.IsDBNull(1) ? null : ir.GetString(1);
                            loyaltyAwarded = ir.GetInt32(2);
                        }
                    }

                    bool shouldEnqueueLoyalty = newStatus == "Paid" && loyaltyAwarded == 0 && !string.IsNullOrWhiteSpace(loyaltyJson);
                    using (var cmd = new SqliteCommand("UPDATE debts SET remainingAmount = @rem, status = @status, loyaltyAwarded = @la WHERE id = @debtId", connection, transaction))
                    {
                        cmd.Parameters.AddWithValue("@rem", newRem);
                        cmd.Parameters.AddWithValue("@status", newStatus);
                        cmd.Parameters.AddWithValue("@la", shouldEnqueueLoyalty ? 1 : loyaltyAwarded);
                        cmd.Parameters.AddWithValue("@debtId", debtId.Value);
                        cmd.ExecuteNonQuery();
                    }

                    using (var allocCmd = new SqliteCommand("INSERT INTO debt_payment_allocations (paymentId, debtId, allocatedAmount) VALUES (@pid, @did, @amt)", connection, transaction))
                    {
                        allocCmd.Parameters.AddWithValue("@pid", paymentId);
                        allocCmd.Parameters.AddWithValue("@did", debtId.Value);
                        allocCmd.Parameters.AddWithValue("@amt", amount);
                        allocCmd.ExecuteNonQuery();
                    }

                    if (shouldEnqueueLoyalty)
                    {
                        EnqueueDeferredDebtLoyaltyInternal(connection, transaction, debtId.Value, debtOrderId, loyaltyJson!);
                    }
                }
                else
                {
                    double remainingPayment = amount;
                    var unpaidDebts = new List<(int Id, double Remaining, long OrderId, string? LoyaltyJson, int LoyaltyAwarded)>();
                    using (var cmd = new SqliteCommand("SELECT id, remainingAmount, COALESCE(orderId, 0), loyaltyJson, COALESCE(loyaltyAwarded, 0) FROM debts WHERE debtorId = @debtorId AND status = 'Pending' ORDER BY createdAt ASC, id ASC", connection, transaction))
                    {
                        cmd.Parameters.AddWithValue("@debtorId", debtorId);
                        using var reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            unpaidDebts.Add((
                                reader.GetInt32(0),
                                reader.GetDouble(1),
                                reader.GetInt64(2),
                                reader.IsDBNull(3) ? null : reader.GetString(3),
                                reader.GetInt32(4)));
                        }
                    }

                    foreach (var debt in unpaidDebts)
                    {
                        if (remainingPayment <= 0.001) break;

                        double payAmount = Math.Round(Math.Min(remainingPayment, debt.Remaining), 2);
                        double newRem = Math.Round(Math.Max(0, debt.Remaining - payAmount), 2);
                        if (newRem <= 0.01) newRem = 0.0;
                        string newStatus = newRem <= 0.0 ? "Paid" : "Pending";
                        bool shouldEnqueueLoyalty = newStatus == "Paid" && debt.LoyaltyAwarded == 0 && !string.IsNullOrWhiteSpace(debt.LoyaltyJson);

                        using (var cmd = new SqliteCommand("UPDATE debts SET remainingAmount = @rem, status = @status, loyaltyAwarded = @la WHERE id = @debtId", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@rem", newRem);
                            cmd.Parameters.AddWithValue("@status", newStatus);
                            cmd.Parameters.AddWithValue("@la", shouldEnqueueLoyalty ? 1 : debt.LoyaltyAwarded);
                            cmd.Parameters.AddWithValue("@debtId", debt.Id);
                            cmd.ExecuteNonQuery();
                        }

                        using (var allocCmd = new SqliteCommand("INSERT INTO debt_payment_allocations (paymentId, debtId, allocatedAmount) VALUES (@pid, @did, @amt)", connection, transaction))
                        {
                            allocCmd.Parameters.AddWithValue("@pid", paymentId);
                            allocCmd.Parameters.AddWithValue("@did", debt.Id);
                            allocCmd.Parameters.AddWithValue("@amt", payAmount);
                            allocCmd.ExecuteNonQuery();
                        }

                        if (shouldEnqueueLoyalty)
                        {
                            EnqueueDeferredDebtLoyaltyInternal(connection, transaction, debt.Id, debt.OrderId, debt.LoyaltyJson!);
                        }

                        remainingPayment = Math.Round(remainingPayment - payAmount, 2);
                    }
                }

                transaction.Commit();
                MarkDomainDirty("debts");
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }

        public static void DeleteDebtPayment(int paymentId)
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            try
            {
                int debtorId = 0;
                int? debtId = null;
                int shiftId = 0;
                double amountPaid = 0;

                using (var cmd = new SqliteCommand("SELECT debtorId, debtId, amountPaid, COALESCE(shiftId, 0) FROM debt_payments WHERE id = @id", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@id", paymentId);
                    using var reader = cmd.ExecuteReader();
                    if (reader.Read())
                    {
                        debtorId = reader.GetInt32(0);
                        debtId = reader.IsDBNull(1) ? (int?)null : reader.GetInt32(1);
                        amountPaid = reader.GetDouble(2);
                        shiftId = reader.GetInt32(3);
                    }
                    else
                    {
                        throw new InvalidOperationException("لم يتم العثور على دفعة السداد المحددة.");
                    }
                }

                // Prefer exact tracked allocations (prevents reverting unrelated invoices!)
                var allocations = new List<(int DebtId, double Amount)>();
                using (var allocCmd = new SqliteCommand("SELECT debtId, allocatedAmount FROM debt_payment_allocations WHERE paymentId = @pid", connection, transaction))
                {
                    allocCmd.Parameters.AddWithValue("@pid", paymentId);
                    using var reader = allocCmd.ExecuteReader();
                    while (reader.Read())
                        allocations.Add((reader.GetInt32(0), reader.GetDouble(1)));
                }

                using (var delAlloc = new SqliteCommand("DELETE FROM debt_payment_allocations WHERE paymentId = @pid", connection, transaction))
                {
                    delAlloc.Parameters.AddWithValue("@pid", paymentId);
                    delAlloc.ExecuteNonQuery();
                }

                using (var cmd = new SqliteCommand("DELETE FROM debt_payments WHERE id = @id", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("@id", paymentId);
                    cmd.ExecuteNonQuery();
                }

                var revertedDebtIds = new List<int>();
                if (allocations.Count > 0)
                {
                    foreach (var alloc in allocations)
                    {
                        revertedDebtIds.Add(alloc.DebtId);
                        using var cmd = new SqliteCommand(@"
                            UPDATE debts
                            SET remainingAmount = MIN(amount, ROUND(remainingAmount + @revertAmount, 2)),
                                status = 'Pending'
                            WHERE id = @debtId", connection, transaction);
                        cmd.Parameters.AddWithValue("@revertAmount", alloc.Amount);
                        cmd.Parameters.AddWithValue("@debtId", alloc.DebtId);
                        cmd.ExecuteNonQuery();
                    }
                }
                else if (debtId.HasValue)
                {
                    revertedDebtIds.Add(debtId.Value);
                    using var cmd = new SqliteCommand(@"
                        UPDATE debts 
                        SET remainingAmount = MIN(amount, ROUND(remainingAmount + @amountPaid, 2)),
                            status = 'Pending'
                        WHERE id = @debtId", connection, transaction);
                    cmd.Parameters.AddWithValue("@amountPaid", amountPaid);
                    cmd.Parameters.AddWithValue("@debtId", debtId.Value);
                    cmd.ExecuteNonQuery();
                }
                else
                {
                    // Legacy fallback for payments recorded before debt_payment_allocations existed
                    double remainingRevert = amountPaid;
                    var paidDebts = new List<(int Id, double Remaining, double Original)>();
                    using (var cmd = new SqliteCommand(@"
                        SELECT id, remainingAmount, amount 
                        FROM debts 
                        WHERE debtorId = @debtorId AND remainingAmount < amount
                        ORDER BY createdAt DESC, id DESC", connection, transaction))
                    {
                        cmd.Parameters.AddWithValue("@debtorId", debtorId);
                        using var reader = cmd.ExecuteReader();
                        while (reader.Read())
                            paidDebts.Add((reader.GetInt32(0), reader.GetDouble(1), reader.GetDouble(2)));
                    }

                    foreach (var debt in paidDebts)
                    {
                        if (remainingRevert <= 0.001) break;
                        revertedDebtIds.Add(debt.Id);
                        double revertCapacity = debt.Original - debt.Remaining;
                        double revertAmount = Math.Round(Math.Min(remainingRevert, revertCapacity), 2);
                        using var cmd = new SqliteCommand(@"
                            UPDATE debts
                            SET remainingAmount = MIN(amount, ROUND(remainingAmount + @revertAmount, 2)),
                                status = 'Pending'
                            WHERE id = @debtId", connection, transaction);
                        cmd.Parameters.AddWithValue("@revertAmount", revertAmount);
                        cmd.Parameters.AddWithValue("@debtId", debt.Id);
                        cmd.ExecuteNonQuery();
                        remainingRevert = Math.Round(remainingRevert - revertAmount, 2);
                    }
                }

                // Cancel any STILL-PENDING (unsent) offline loyalty award rows for reverted debts,
                // and reset loyaltyAwarded = 0 ONLY if a pending queue row was actually deleted
                // (never reset if points were already flushed to Supabase, preventing double awards!).
                foreach (int rDebtId in revertedDebtIds.Distinct())
                {
                    int deletedPending;
                    using (var delQ = new SqliteCommand("DELETE FROM pending_loyalty_awards WHERE idempotencyKey LIKE @prefix;", connection, transaction))
                    {
                        delQ.Parameters.AddWithValue("@prefix", $"debtpaid_{rDebtId}_%");
                        deletedPending = delQ.ExecuteNonQuery();
                    }
                    if (deletedPending > 0)
                    {
                        using var resetLa = new SqliteCommand("UPDATE debts SET loyaltyAwarded = 0 WHERE id = @did;", connection, transaction);
                        resetLa.Parameters.AddWithValue("@did", rDebtId);
                        resetLa.ExecuteNonQuery();
                    }
                }

                bool shiftUpdated = RecalculateClosedShiftSnapshotInternal(connection, transaction, shiftId);

                transaction.Commit();
                if (shiftUpdated)
                    MarkDomainDirty("debts", "shifts");
                else
                    MarkDomainDirty("debts");
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }
        #endregion

        #region Audit Logging
        public static void LogAction(int userId, string username, string action, string details)
        {
            try
            {
                using (var connection = new SqliteConnection(ConnectionString))
                {
                    connection.Open();
                    using (var cmd = new SqliteCommand("INSERT INTO audit_logs (userId, username, action, details, createdAt) VALUES (@userId, @username, @action, @details, @createdAt)", connection))
                    {
                        cmd.Parameters.AddWithValue("@userId", userId);
                        cmd.Parameters.AddWithValue("@username", username ?? string.Empty);
                        cmd.Parameters.AddWithValue("@action", action ?? string.Empty);
                        cmd.Parameters.AddWithValue("@details", details ?? string.Empty);
                        cmd.Parameters.AddWithValue("@createdAt", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
                        cmd.ExecuteNonQuery();
                    }
                }
                MarkDomainDirty("audit_logs");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to write audit log: {ex.Message}");
            }
        }

        public static List<AuditLog> GetAuditLogs(DateTime fromDate, DateTime toDate)
        {
            var list = new List<AuditLog>();
            try
            {
                using (var connection = new SqliteConnection(ConnectionString))
                {
                    connection.Open();
                    string sql = @"
                        SELECT id, userId, username, action, details, createdAt 
                        FROM audit_logs 
                        WHERE createdAt BETWEEN @from AND @to 
                        ORDER BY createdAt DESC";
                    using (var cmd = new SqliteCommand(sql, connection))
                    {
                        cmd.Parameters.AddWithValue("@from", fromDate.Date.ToString("yyyy-MM-dd 00:00:00", System.Globalization.CultureInfo.InvariantCulture));
                        cmd.Parameters.AddWithValue("@to", toDate.Date.ToString("yyyy-MM-dd 23:59:59", System.Globalization.CultureInfo.InvariantCulture));
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                list.Add(new AuditLog
                                {
                                    Id = reader.GetInt32(0),
                                    UserId = reader.GetInt32(1),
                                    Username = reader.GetString(2),
                                    Action = reader.GetString(3),
                                    Details = reader.GetString(4),
                                    CreatedAt = reader.GetString(5)
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to fetch audit logs: {ex.Message}");
            }
            return list;
        }
        #region Date and Time Invariant Helpers
        private static DateTime ParseDateTimeSafely(string dateStr)
        {
            if (string.IsNullOrWhiteSpace(dateStr)) return DateTime.MinValue;
            
            // Try parsing with InvariantCulture
            if (DateTime.TryParse(dateStr, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt))
            {
                return dt;
            }
            
            // Fallback to standard parse
            if (DateTime.TryParse(dateStr, out var dtFallback))
            {
                return dtFallback;
            }

            // Fallback: convert Arabic-Indic digits to Latin
            try
            {
                string latinStr = ConvertArabicIndicDigitsToLatin(dateStr);
                if (DateTime.TryParse(latinStr, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dtLatin))
                {
                    return dtLatin;
                }
                if (DateTime.TryParse(latinStr, out var dtLatinFallback))
                {
                    return dtLatinFallback;
                }
            }
            catch { }
            
            return DateTime.MinValue;
        }

        private static string ConvertArabicIndicDigitsToLatin(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            var arabicDigits = new[] { '٠', '١', '٢', '٣', '٤', '٥', '٦', '٧', '٨', '٩' };
            var latinDigits = new[] { '0', '1', '2', '3', '4', '5', '6', '7', '8', '9' };
            var sb = new System.Text.StringBuilder(input.Length);
            foreach (char c in input)
            {
                int idx = Array.IndexOf(arabicDigits, c);
                if (idx >= 0)
                {
                    sb.Append(latinDigits[idx]);
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }
        #endregion
        #endregion

        #region Database Maintenance and Archiving
        public static void RunIncrementalVacuum(int pages = 100)
        {
            try
            {
                using (var connection = new SqliteConnection(ConnectionString))
                {
                    connection.Open();
                    using (var cmd = new SqliteCommand($"PRAGMA incremental_vacuum({pages});", connection))
                    {
                        cmd.ExecuteNonQuery();
                    }

                    // Flush WAL pages to main database file and truncate WAL file size on shift close
                    using (var cmdCkpt = new SqliteCommand("PRAGMA wal_checkpoint(TRUNCATE);", connection))
                    {
                        cmdCkpt.ExecuteNonQuery();
                    }

                    // Run weekly index rebuild and query optimization maintenance
                    RunWeeklyMaintenance();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to run incremental vacuum and checkpoint: {ex.Message}");
            }
        }

        public static void ArchiveOldData()
        {
            try
            {
                string archivePath = Path.Combine(DoubleShoter.Helpers.AppPaths.AppDataFolder, "double_shoter_archive.db");

                var dir = Path.GetDirectoryName(archivePath);
                if (dir != null && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string cutoffDate = DateTime.Now.AddMonths(-6).ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

                // Pooling=False prevents ATTACH DATABASE from leaking onto pooled connections!
                using var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False;Default Timeout=5");
                connection.Open();

                using (var attachCmd = new SqliteCommand("ATTACH DATABASE @archivePath AS archive;", connection))
                {
                    attachCmd.Parameters.AddWithValue("@archivePath", archivePath);
                    attachCmd.ExecuteNonQuery();
                }

                try
                {
                    string createArchiveTablesSql = @"
                        CREATE TABLE IF NOT EXISTS archive.orders (
                            id INTEGER PRIMARY KEY,
                            tableId INTEGER NOT NULL,
                            cashierId INTEGER NOT NULL,
                            itemsJson TEXT NOT NULL DEFAULT '[]',
                            total REAL NOT NULL,
                            paymentMethod TEXT NOT NULL DEFAULT 'Cash',
                            status TEXT NOT NULL DEFAULT 'Active',
                            createdAt TEXT NOT NULL,
                            completedAt TEXT NULL,
                            discount REAL DEFAULT 0,
                            notes TEXT NULL,
                            shiftId INTEGER NULL
                        );

                        CREATE TABLE IF NOT EXISTS archive.shifts (
                            id INTEGER PRIMARY KEY,
                            cashierId INTEGER NOT NULL,
                            startTime TEXT NOT NULL,
                            endTime TEXT NULL,
                            startingCash REAL NOT NULL,
                            endingCash REAL NULL,
                            status TEXT NOT NULL DEFAULT 'Open',
                            expectedCash REAL DEFAULT 0,
                            shortageOverage REAL DEFAULT 0
                        );

                        CREATE TABLE IF NOT EXISTS archive.expenses (
                            id INTEGER PRIMARY KEY,
                            shiftId INTEGER NOT NULL,
                            amount REAL NOT NULL,
                            description TEXT NOT NULL,
                            createdAt TEXT NOT NULL,
                            inventoryItemId INTEGER NULL,
                            quantity REAL DEFAULT 0
                        );

                        CREATE TABLE IF NOT EXISTS archive.debts (
                            id INTEGER PRIMARY KEY,
                            debtorId INTEGER NOT NULL,
                            orderId INTEGER NULL,
                            amount REAL NOT NULL,
                            remainingAmount REAL NOT NULL,
                            notes TEXT NULL,
                            createdAt TEXT NOT NULL,
                            status TEXT NOT NULL DEFAULT 'Pending'
                        );

                        CREATE TABLE IF NOT EXISTS archive.debt_payments (
                            id INTEGER PRIMARY KEY,
                            debtorId INTEGER NOT NULL,
                            debtId INTEGER NULL,
                            amountPaid REAL NOT NULL,
                            paymentMethod TEXT NOT NULL DEFAULT 'Cash',
                            notes TEXT NULL,
                            paidAt TEXT NOT NULL,
                            shiftId INTEGER NULL
                        );

                        CREATE TABLE IF NOT EXISTS archive.audit_logs (
                            id INTEGER PRIMARY KEY,
                            userId INTEGER NOT NULL,
                            username TEXT NOT NULL,
                            action TEXT NOT NULL,
                            details TEXT NOT NULL,
                            createdAt TEXT NOT NULL
                        );
                    ";

                    using (var createCmd = new SqliteCommand(createArchiveTablesSql, connection))
                    {
                        createCmd.ExecuteNonQuery();
                    }

                    // Ensure existing archive.orders tables from older builds also have notes and shiftId columns
                    try { using var c = new SqliteCommand("ALTER TABLE archive.orders ADD COLUMN notes TEXT NULL;", connection); c.ExecuteNonQuery(); } catch { }
                    try { using var c = new SqliteCommand("ALTER TABLE archive.orders ADD COLUMN shiftId INTEGER NULL;", connection); c.ExecuteNonQuery(); } catch { }

                    using var transaction = connection.BeginTransaction();
                    try
                    {
                        // 1. Debt Payments (never archive general payments for debtors who still have active Pending debts!)
                        int archivedCount = 0;
                        using (var cmd = new SqliteCommand(@"
                            INSERT OR IGNORE INTO archive.debt_payments (id, debtorId, debtId, amountPaid, paymentMethod, notes, paidAt, shiftId)
                            SELECT id, debtorId, debtId, amountPaid, paymentMethod, notes, paidAt, shiftId
                            FROM main.debt_payments dp
                            WHERE dp.paidAt < @cutoff
                              AND (
                                  (dp.debtId IS NOT NULL AND dp.debtId IN (SELECT id FROM main.debts WHERE status = 'Paid' AND createdAt < @cutoff))
                                  OR (dp.debtId IS NULL AND NOT EXISTS (SELECT 1 FROM main.debts d WHERE d.debtorId = dp.debtorId AND d.status != 'Paid'))
                              );

                            DELETE FROM main.debt_payment_allocations
                            WHERE paymentId IN (SELECT id FROM archive.debt_payments)
                               OR debtId IN (SELECT id FROM main.debts WHERE status = 'Paid' AND createdAt < @cutoff);

                            DELETE FROM main.debt_payments
                            WHERE id IN (SELECT id FROM archive.debt_payments) AND paidAt < @cutoff;
                        ", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@cutoff", cutoffDate);
                            archivedCount += cmd.ExecuteNonQuery();
                        }

                        // 2. Debts
                        using (var cmd = new SqliteCommand(@"
                            INSERT OR IGNORE INTO archive.debts (id, debtorId, orderId, amount, remainingAmount, notes, createdAt, status)
                            SELECT id, debtorId, orderId, amount, remainingAmount, notes, createdAt, status
                            FROM main.debts
                            WHERE status = 'Paid' AND createdAt < @cutoff;

                            DELETE FROM main.debts
                            WHERE status = 'Paid' AND createdAt < @cutoff;
                        ", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@cutoff", cutoffDate);
                            archivedCount += cmd.ExecuteNonQuery();
                        }

                        // 3. Expenses
                        using (var cmd = new SqliteCommand(@"
                            INSERT OR IGNORE INTO archive.expenses (id, shiftId, amount, description, createdAt, inventoryItemId, quantity)
                            SELECT id, shiftId, amount, description, createdAt, inventoryItemId, quantity
                            FROM main.expenses
                            WHERE createdAt < @cutoff;

                            DELETE FROM main.expenses
                            WHERE createdAt < @cutoff;
                        ", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@cutoff", cutoffDate);
                            archivedCount += cmd.ExecuteNonQuery();
                        }

                        // 4. Orders (explicit column list including notes & shiftId, and includes Merged/SplitClosed)
                        using (var cmd = new SqliteCommand(@"
                            INSERT OR IGNORE INTO archive.orders (id, tableId, cashierId, itemsJson, total, paymentMethod, status, createdAt, completedAt, discount, notes, shiftId)
                            SELECT id, tableId, cashierId, itemsJson, total, paymentMethod, status, createdAt, completedAt, discount, notes, shiftId
                            FROM main.orders
                            WHERE status IN ('Completed', 'Cancelled', 'Merged', 'SplitClosed')
                              AND completedAt < @cutoff
                              AND NOT EXISTS (
                                  SELECT 1 FROM main.debts
                                  WHERE debts.orderId = orders.id
                                    AND debts.status != 'Paid'
                              );

                            DELETE FROM main.orders
                            WHERE status IN ('Completed', 'Cancelled', 'Merged', 'SplitClosed')
                              AND completedAt < @cutoff
                              AND NOT EXISTS (
                                  SELECT 1 FROM main.debts
                                  WHERE debts.orderId = orders.id
                                    AND debts.status != 'Paid'
                              );
                        ", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@cutoff", cutoffDate);
                            archivedCount += cmd.ExecuteNonQuery();
                        }

                        // 5. Shifts (never delete a shift still referenced by a retained debt_payment!)
                        using (var cmd = new SqliteCommand(@"
                            INSERT OR IGNORE INTO archive.shifts (id, cashierId, startTime, endTime, startingCash, endingCash, status, expectedCash, shortageOverage)
                            SELECT id, cashierId, startTime, endTime, startingCash, endingCash, status, expectedCash, shortageOverage
                            FROM main.shifts
                            WHERE status = 'Closed' AND endTime < @cutoff
                              AND id NOT IN (SELECT DISTINCT shiftId FROM main.debt_payments WHERE shiftId IS NOT NULL);

                            DELETE FROM main.shifts
                            WHERE status = 'Closed' AND endTime < @cutoff
                              AND id NOT IN (SELECT DISTINCT shiftId FROM main.debt_payments WHERE shiftId IS NOT NULL);
                        ", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@cutoff", cutoffDate);
                            archivedCount += cmd.ExecuteNonQuery();
                        }

                        // 6. Audit Logs
                        using (var cmd = new SqliteCommand(@"
                            INSERT OR IGNORE INTO archive.audit_logs (id, userId, username, action, details, createdAt)
                            SELECT id, userId, username, action, details, createdAt
                            FROM main.audit_logs
                            WHERE createdAt < @cutoff;

                            DELETE FROM main.audit_logs
                            WHERE createdAt < @cutoff;
                        ", connection, transaction))
                        {
                            cmd.Parameters.AddWithValue("@cutoff", cutoffDate);
                            archivedCount += cmd.ExecuteNonQuery();
                        }

                        transaction.Commit();
                        if (archivedCount > 0)
                        {
                            MarkDomainDirty("debts", "expenses", "orders", "shifts", "audit_logs");
                        }
                    }
                    catch (Exception ex)
                    {
                        transaction.Rollback();
                        try { File.AppendAllText(AppPaths.LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ArchiveOldData failed: {ex.Message}\n"); } catch { }
                        throw;
                    }
                }
                finally
                {
                    try
                    {
                        using var detachCmd = new SqliteCommand("DETACH DATABASE archive;", connection);
                        detachCmd.ExecuteNonQuery();
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to archive old data: {ex.Message}");
            }
        }
        #endregion

        #region Durable Loyalty Queue & App Meta Helpers
        private static void EnqueueDeferredDebtLoyaltyInternal(SqliteConnection conn, SqliteTransaction tx, long debtId, long debtOrderId, string loyaltyJson)
        {
            List<DeferredDebtLoyaltyEntry>? entries = null;
            try
            {
                entries = JsonSerializer.Deserialize<List<DeferredDebtLoyaltyEntry>>(loyaltyJson);
            }
            catch { }

            if (entries == null || entries.Count == 0) return;

            foreach (var entry in entries)
            {
                if (entry == null || entry.CustomerId <= 0 || entry.ShareTotal <= 0) continue;
                var (itemsSnap, itemsSummary) = Services.LoyaltyService.BuildOrderItemsSnapshot(entry.Items);
                var rec = new PendingLoyaltyAwardRecord
                {
                    IdempotencyKey = $"debtpaid_{debtId}_cust_{entry.CustomerId}",
                    CustomerId = entry.CustomerId,
                    CustomerName = entry.FullName ?? string.Empty,
                    OrderTotal = Math.Round(Math.Max(0, entry.ShareTotal), 2),
                    OrderId = debtOrderId,
                    TableNumber = entry.TableNumber,
                    CashierName = "سداد دين",
                    RedeemedRewardId = null,
                    ItemsJson = JsonSerializer.Serialize(itemsSnap),
                    ItemsSummary = itemsSummary,
                    ScannedAtIso = string.IsNullOrWhiteSpace(entry.ScannedAtIso)
                        ? DateTimeOffset.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture)
                        : entry.ScannedAtIso,
                    VisitNote = debtOrderId > 0 ? $"سداد فاتورة دين #{debtOrderId}" : "سداد فاتورة دين",
                    RedeemOnly = false
                };
                EnqueuePendingLoyaltyAward(rec, conn, tx);
            }
        }

        public static void EnqueuePendingLoyaltyAward(PendingLoyaltyAwardRecord rec, SqliteConnection? existingConn = null, SqliteTransaction? existingTx = null)
        {
            if (rec == null || string.IsNullOrWhiteSpace(rec.IdempotencyKey) || rec.CustomerId <= 0) return;

            bool ownsConn = existingConn == null;
            var conn = existingConn ?? OpenConnection();
            try
            {
                using var cmd = new SqliteCommand(@"
                    INSERT OR IGNORE INTO pending_loyalty_awards
                        (idempotencyKey, customerId, customerName, orderTotal, orderId, tableNumber, cashierName,
                         redeemedRewardId, itemsJson, itemsSummary, scannedAtIso, visitNote, redeemOnly, pointsSpent, walletSpent, redeemedItemName, attempts, createdAt)
                    VALUES
                        (@idem, @cid, @cname, @total, @oid, @tnum, @cashier,
                         @rid, @itemsJson, @itemsSummary, @scannedAt, @visitNote, @redeemOnly, @pointsSpent, @walletSpent, @redeemedItemName, 0, @createdAt);", conn, existingTx);
                cmd.Parameters.AddWithValue("@idem", rec.IdempotencyKey.Trim());
                cmd.Parameters.AddWithValue("@cid", rec.CustomerId);
                cmd.Parameters.AddWithValue("@cname", rec.CustomerName ?? string.Empty);
                cmd.Parameters.AddWithValue("@total", Math.Round(Math.Max(0, rec.OrderTotal), 2));
                cmd.Parameters.AddWithValue("@oid", rec.OrderId);
                cmd.Parameters.AddWithValue("@tnum", rec.TableNumber);
                cmd.Parameters.AddWithValue("@cashier", string.IsNullOrWhiteSpace(rec.CashierName) ? "كاشير" : rec.CashierName);
                cmd.Parameters.AddWithValue("@rid", (object?)rec.RedeemedRewardId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@itemsJson", string.IsNullOrWhiteSpace(rec.ItemsJson) ? "[]" : rec.ItemsJson);
                cmd.Parameters.AddWithValue("@itemsSummary", rec.ItemsSummary ?? string.Empty);
                cmd.Parameters.AddWithValue("@scannedAt", string.IsNullOrWhiteSpace(rec.ScannedAtIso)
                    ? DateTimeOffset.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture)
                    : rec.ScannedAtIso);
                cmd.Parameters.AddWithValue("@visitNote", (object?)rec.VisitNote ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@redeemOnly", rec.RedeemOnly ? 1 : 0);
                cmd.Parameters.AddWithValue("@pointsSpent", Math.Max(0, rec.PointsSpent));
                cmd.Parameters.AddWithValue("@walletSpent", Math.Round(Math.Max(0, rec.WalletSpent), 2));
                cmd.Parameters.AddWithValue("@redeemedItemName", (object?)rec.RedeemedItemName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@createdAt", DateTimeOffset.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
                cmd.ExecuteNonQuery();
            }
            finally
            {
                if (ownsConn) conn.Dispose();
            }
        }

        public static List<PendingLoyaltyAwardRecord> GetPendingLoyaltyAwards(int limit = 50)
        {
            var list = new List<PendingLoyaltyAwardRecord>();
            using var conn = OpenConnection();
            using var cmd = new SqliteCommand(@"
                SELECT id, idempotencyKey, customerId, customerName, orderTotal, orderId, tableNumber, cashierName,
                       redeemedRewardId, itemsJson, itemsSummary, scannedAtIso, visitNote, redeemOnly, attempts,
                       COALESCE(pointsSpent, 0), COALESCE(walletSpent, 0), redeemedItemName
                FROM pending_loyalty_awards
                ORDER BY id ASC
                LIMIT @lim;", conn);
            cmd.Parameters.AddWithValue("@lim", Math.Clamp(limit, 1, 200));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new PendingLoyaltyAwardRecord
                {
                    Id = r.GetInt64(0),
                    IdempotencyKey = r.GetString(1),
                    CustomerId = r.GetInt64(2),
                    CustomerName = r.IsDBNull(3) ? string.Empty : r.GetString(3),
                    OrderTotal = r.GetDouble(4),
                    OrderId = r.GetInt64(5),
                    TableNumber = r.GetInt32(6),
                    CashierName = r.IsDBNull(7) ? "كاشير" : r.GetString(7),
                    RedeemedRewardId = r.IsDBNull(8) ? null : r.GetInt64(8),
                    ItemsJson = r.IsDBNull(9) ? "[]" : r.GetString(9),
                    ItemsSummary = r.IsDBNull(10) ? string.Empty : r.GetString(10),
                    ScannedAtIso = r.IsDBNull(11) ? string.Empty : r.GetString(11),
                    VisitNote = r.IsDBNull(12) ? null : r.GetString(12),
                    RedeemOnly = r.GetInt32(13) != 0,
                    Attempts = r.GetInt32(14),
                    PointsSpent = r.IsDBNull(15) ? 0 : Math.Max(0, r.GetInt32(15)),
                    WalletSpent = r.IsDBNull(16) ? 0 : Math.Round(Math.Max(0, r.GetDouble(16)), 2),
                    RedeemedItemName = r.IsDBNull(17) ? null : r.GetString(17)
                });
            }
            return list;
        }

        public static void DeletePendingLoyaltyAward(long id)
        {
            using var conn = OpenConnection();
            using var cmd = new SqliteCommand("DELETE FROM pending_loyalty_awards WHERE id = @id;", conn);
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
        }

        public static void RecordPendingLoyaltyAwardFailure(long id, string? error)
        {
            using var conn = OpenConnection();
            using var cmd = new SqliteCommand("UPDATE pending_loyalty_awards SET attempts = attempts + 1, lastError = @err WHERE id = @id;", conn);
            cmd.Parameters.AddWithValue("@err", (object?)(error?.Length > 400 ? error[..400] : error) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
        }

        public static string? GetAppMetaValue(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            using var conn = OpenConnection();
            using var cmd = new SqliteCommand("SELECT value FROM app_meta WHERE key = @k LIMIT 1;", conn);
            cmd.Parameters.AddWithValue("@k", key.Trim());
            return cmd.ExecuteScalar()?.ToString();
        }

        public static void SetAppMetaValue(string key, string value)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            using var conn = OpenConnection();
            SetMetaInternal(conn, null, key.Trim(), value ?? string.Empty);
        }

        public static HashSet<int> GetActiveOrderIds()
        {
            var ids = new HashSet<int>();
            using var conn = OpenConnection();
            using var cmd = new SqliteCommand("SELECT id FROM orders WHERE status = 'Active';", conn);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                ids.Add(r.GetInt32(0));
            }
            return ids;
        }
        #endregion

    }

    public class FullSystemBackupData
    {
        public string DatabaseBase64 { get; set; } = string.Empty;
        public string SettingsJson { get; set; } = string.Empty;
        public Dictionary<string, string> Images { get; set; } = new Dictionary<string, string>();
    }
}

