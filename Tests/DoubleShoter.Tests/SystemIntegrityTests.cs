using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Data.Sqlite;
using Xunit;
using DoubleShoter.DataAccess;
using DoubleShoter.Helpers;
using DoubleShoter.Models;
using DoubleShoter.ViewModels;

namespace DoubleShoter.Tests
{
    public class NumberParserTests
    {
        [Fact]
        public void TryParseDouble_CommaDecimal_ParsesAsDecimalNotThousands()
        {
            Assert.True(NumberParser.TryParseDouble("12,50", out double val));
            Assert.Equal(12.50, val, 4);

            Assert.True(NumberParser.TryParseDouble("0,75", out double val2));
            Assert.Equal(0.75, val2, 4);
        }

        [Fact]
        public void TryParseDouble_RejectsNaNAndInfinity()
        {
            Assert.False(NumberParser.TryParseDouble("NaN", out _));
            Assert.False(NumberParser.TryParseDouble("Infinity", out _));
            Assert.False(NumberParser.TryParseDouble("-Infinity", out _));
        }

        [Fact]
        public void TryParseDouble_ArabicDigitsAndSeparators_ParsesAccurately()
        {
            Assert.True(NumberParser.TryParseDouble("١٥٫٢٥", out double val));
            Assert.Equal(15.25, val, 4);

            Assert.True(NumberParser.TryParseDouble("1,250.50", out double val2));
            Assert.Equal(1250.50, val2, 4);
        }

        [Fact]
        public void TryParseInt_RejectsOverflowAndNaN()
        {
            Assert.False(NumberParser.TryParseInt("9999999999999999", out _));
            Assert.False(NumberParser.TryParseInt("NaN", out _));
            Assert.True(NumberParser.TryParseInt("٤٢", out int v));
            Assert.Equal(42, v);
        }
    }

    [CollectionDefinition("DatabaseSequential", DisableParallelization = true)]
    public class DatabaseCollectionDefinition { }

    [Collection("DatabaseSequential")]
    public class DatabaseIntegrityTests : IDisposable
    {
        private readonly string _testDir;

        public DatabaseIntegrityTests()
        {
            _testDir = Path.Combine(Path.GetTempPath(), "RomaCafeTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_testDir);
            SqliteConnection.ClearAllPools();
            AppPaths.ConfigurePaths(_testDir);
            AppPaths.EnsureDirectoriesCreated();
            DatabaseHelper.InitializeDatabase();
        }

        public void Dispose()
        {
            try
            {
                SqliteConnection.ClearAllPools();
                if (Directory.Exists(_testDir))
                    Directory.Delete(_testDir, true);
            }
            catch { }
        }

        [Fact]
        public void ProcessPartialPayment_FullSplitPayment_DoesNotDoubleCountRevenueOrCash()
        {
            DatabaseHelper.OpenShift(1, 100.0);
            var shift = DatabaseHelper.GetActiveShift()!;
            var t1 = DatabaseHelper.GetTables().First(t => t.Number == 1);
            var order = DatabaseHelper.OpenTable(t1.Id, 1);

            var item1 = new OrderItem { ProductId = 1, NameAr = "Item A", Price = 40, Quantity = 1 };
            var item2 = new OrderItem { ProductId = 2, NameAr = "Item B", Price = 60, Quantity = 1 };
            DatabaseHelper.UpdateActiveOrderItems(order.Id, new List<OrderItem> { item1, item2 }, 100.0, 0, "");

            // Guest 1 pays 40 Card
            DatabaseHelper.ProcessPartialPayment(
                t1.Id, order.Id, 1,
                JsonSerializer.Serialize(new List<OrderItem> { item1 }), 40.0, "Card",
                JsonSerializer.Serialize(new List<OrderItem> { item2 }), 60.0);

            // Guest 2 pays remaining 60 Card
            DatabaseHelper.ProcessPartialPayment(
                t1.Id, order.Id, 1,
                JsonSerializer.Serialize(new List<OrderItem> { item2 }), 60.0, "Card",
                "[]", 0.0);

            var completed = DatabaseHelper.GetCompletedOrders(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1));
            double totalRevenue = completed.Sum(o => o.Total);
            Assert.Equal(100.0, totalRevenue, 2);

            DatabaseHelper.GetShiftStats(shift.Id, out double cashSales, out double cardSales, out _, out _, out _);
            Assert.Equal(0.0, cashSales, 2);
            Assert.Equal(100.0, cardSales, 2);
        }

        [Fact]
        public void ProcessPartialPayment_CustomAmountFullSplit_DeductsRealInventoryOnce()
        {
            var inv = DatabaseHelper.GetInventory().First();
            double initialStock = inv.StockLevel;

            var prod = DatabaseHelper.GetProducts().First();
            prod.RecipeJson = JsonSerializer.Serialize(new Dictionary<string, double> { [inv.Id.ToString()] = 10.0 });
            DatabaseHelper.SaveProduct(prod);

            var t1 = DatabaseHelper.GetTables().First(t => t.Number == 2);
            var order = DatabaseHelper.OpenTable(t1.Id, 1);
            var realItem = new OrderItem { ProductId = prod.Id, NameAr = prod.NameAr, Price = 50.0, Quantity = 2 };
            DatabaseHelper.UpdateActiveOrderItems(order.Id, new List<OrderItem> { realItem }, 100.0, 0, "");

            // Custom-amount split paying full 100
            var paidVirtual = new List<OrderItem> { new OrderItem { ProductId = 0, NameAr = "دفع جزئي", Price = 100.0, Quantity = 1 } };
            DatabaseHelper.ProcessPartialPayment(
                t1.Id, order.Id, 1,
                JsonSerializer.Serialize(paidVirtual), 100.0, "Cash",
                "[]", 0.0);

            var updatedInv = DatabaseHelper.GetInventory().First(i => i.Id == inv.Id);
            Assert.Equal(initialStock - 20.0, updatedInv.StockLevel, 2);
        }

        [Fact]
        public void MergeTables_PreservesSourceOrderDiscount()
        {
            var tables = DatabaseHelper.GetTables();
            var t1 = tables.First(t => t.Number == 3);
            var t2 = tables.First(t => t.Number == 4);

            var o1 = DatabaseHelper.OpenTable(t1.Id, 1);
            DatabaseHelper.UpdateActiveOrderItems(o1.Id, new List<OrderItem>
            {
                new OrderItem { ProductId = 1, NameAr = "Drink 1", Price = 50, Quantity = 1 }
            }, 40.0, 10.0, "note1");

            var o2 = DatabaseHelper.OpenTable(t2.Id, 1);
            DatabaseHelper.UpdateActiveOrderItems(o2.Id, new List<OrderItem>
            {
                new OrderItem { ProductId = 2, NameAr = "Drink 2", Price = 50, Quantity = 1 }
            }, 50.0, 0.0, "note2");

            DatabaseHelper.MergeTables(t1.Id, t2.Id, o1.Id, o2.Id, 1, "Admin", t1.Number, t2.Number);

            var merged = DatabaseHelper.GetOrder(o2.Id);
            Assert.NotNull(merged);
            Assert.Equal(10.0, merged!.Discount, 2);
            Assert.Equal(90.0, merged.Total, 2);
        }

        [Fact]
        public void CloseTableAndPay_IsIdempotent_AndRejectsDebtWithoutDebtor()
        {
            var inv = DatabaseHelper.GetInventory().First();
            double initialStock = inv.StockLevel;
            var prod = DatabaseHelper.GetProducts().First();
            prod.RecipeJson = JsonSerializer.Serialize(new Dictionary<string, double> { [inv.Id.ToString()] = 5.0 });
            DatabaseHelper.SaveProduct(prod);

            var t1 = DatabaseHelper.GetTables().First(t => t.Number == 5);
            var order = DatabaseHelper.OpenTable(t1.Id, 1);
            DatabaseHelper.UpdateActiveOrderItems(order.Id, new List<OrderItem>
            {
                new OrderItem { ProductId = prod.Id, NameAr = prod.NameAr, Price = 20, Quantity = 1 }
            }, 20.0, 0, "");

            // Debt without debtorId must fail
            Assert.Throws<ArgumentException>(() => DatabaseHelper.CloseTableAndPay(t1.Id, order.Id, "Debt", 1, null, null));

            // Close once
            DatabaseHelper.CloseTableAndPay(t1.Id, order.Id, "Cash", 1);
            // Calling again must NOT deduct stock a second time
            DatabaseHelper.CloseTableAndPay(t1.Id, order.Id, "Cash", 1);

            var updatedInv = DatabaseHelper.GetInventory().First(i => i.Id == inv.Id);
            Assert.Equal(initialStock - 5.0, updatedInv.StockLevel, 2);
        }

        [Fact]
        public void TransferTable_RejectsAlreadyOccupiedTargetTable()
        {
            var tables = DatabaseHelper.GetTables();
            var t1 = tables.First(t => t.Number == 6);
            var t2 = tables.First(t => t.Number == 7);

            var o1 = DatabaseHelper.OpenTable(t1.Id, 1);
            var o2 = DatabaseHelper.OpenTable(t2.Id, 1);

            Assert.Throws<InvalidOperationException>(() =>
                DatabaseHelper.TransferTable(t1.Id, t2.Id, o1.Id, 1, "Admin", t1.Number, t2.Number));

            // Target table must still point to o2
            var freshT2 = DatabaseHelper.GetTables().First(t => t.Id == t2.Id);
            Assert.Equal(o2.Id, freshT2.CurrentOrderId);
        }

        [Fact]
        public void ArchiveOldData_ArchivesOldOrdersWithNotesColumnWithoutFailing()
        {
            using (var conn = new SqliteConnection($"Data Source={AppPaths.DbPath}"))
            {
                conn.Open();
                string oldDate = DateTime.Now.AddMonths(-8).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                using var cmd = new SqliteCommand(@"
                    INSERT INTO orders (tableId, cashierId, itemsJson, total, paymentMethod, status, createdAt, completedAt, discount, notes)
                    VALUES (1, 1, '[]', 25.0, 'Cash', 'Completed', @dt, @dt, 0, 'Old order note');", conn);
                cmd.Parameters.AddWithValue("@dt", oldDate);
                cmd.ExecuteNonQuery();
            }

            DatabaseHelper.ArchiveOldData();

            using (var conn = new SqliteConnection($"Data Source={AppPaths.DbPath}"))
            {
                conn.Open();
                using var cmd = new SqliteCommand("SELECT COUNT(*) FROM orders WHERE notes = 'Old order note';", conn);
                Assert.Equal(0L, Convert.ToInt64(cmd.ExecuteScalar()));
            }
        }

        [Fact]
        public void RestoreFullSystemJson_BlocksPathTraversalInImageKeys()
        {
            SqliteConnection.ClearAllPools();
            string outsideTarget = Path.Combine(_testDir, "pwned_outside.txt");
            var backupObj = new
            {
                Timestamp = DateTime.Now,
                AppVersion = "2.8",
                DatabaseBase64 = Convert.ToBase64String(File.ReadAllBytes(AppPaths.DbPath)),
                SettingsJson = "{}",
                Images = new Dictionary<string, string>
                {
                    ["..\\pwned_outside.txt"] = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("evil"))
                }
            };
            string jsonPath = Path.Combine(_testDir, "evil_backup.json");
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(backupObj));

            DatabaseHelper.RestoreFullSystemJson(jsonPath);
            Assert.False(File.Exists(outsideTarget), "Path traversal wrote a file outside ImagesPath!");
        }

        [Fact]
        public void OfficialMenuProtection_DoesNotOverwriteOwnerEditsOrUnarchiveProducts()
        {
            var prods = DatabaseHelper.GetProducts(true);
            var p1 = prods.First(p => p.Id == 1);
            var p2 = prods.First(p => p.Id == 2);

            p1.Price = 77.5;
            DatabaseHelper.SaveProduct(p1);
            p2.IsArchived = true;
            DatabaseHelper.SaveProduct(p2);

            // Re-running startup migration checks must NOT clobber owner's edits
            DatabaseHelper.EnsureOfficialMenuMigrated(force: false);
            DatabaseHelper.EnsureFridgeDrinksCategoryAndProducts();

            var refreshed = DatabaseHelper.GetProducts(true);
            Assert.Equal(77.5, refreshed.First(p => p.Id == 1).Price, 2);
            Assert.True(refreshed.First(p => p.Id == 2).IsArchived);
        }

        [Fact]
        public void GetShiftStats_MissingShiftId_ReturnsZeroInsteadOfAllHistory()
        {
            var t1 = DatabaseHelper.GetTables().First(t => t.Number == 8);
            var o = DatabaseHelper.OpenTable(t1.Id, 1);
            DatabaseHelper.UpdateActiveOrderItems(o.Id, new List<OrderItem>
            {
                new OrderItem { ProductId = 1, NameAr = "Coffee", Price = 30, Quantity = 1 }
            }, 30.0, 0, "");
            DatabaseHelper.CloseTableAndPay(t1.Id, o.Id, "Cash", 1);

            DatabaseHelper.GetShiftStats(999999, out double cashSales, out double cardSales, out double expenses, out double debtCash, out double debtCard);
            Assert.Equal(0.0, cashSales, 2);
            Assert.Equal(0.0, cardSales, 2);
        }

        [Fact]
        public void AddExpense_WithInventoryItem_AtomicallyUpdatesStock_AndRejectsClosedShiftFallback()
        {
            DatabaseHelper.OpenShift(1, 0);
            var s = DatabaseHelper.GetActiveShift()!;
            DatabaseHelper.CloseShift(s.Id, 0, 0, 0);

            // Must NOT silently attach to closed shift when shiftId <= 0
            Assert.Throws<InvalidOperationException>(() => DatabaseHelper.AddExpense(0, 15.0, "No open shift expense"));

            // Now open a real shift and test atomic stock increment
            DatabaseHelper.OpenShift(1, 100);
            var openShift = DatabaseHelper.GetActiveShift()!;
            var inv = DatabaseHelper.GetInventory().First();
            double before = inv.StockLevel;

            DatabaseHelper.AddExpense(openShift.Id, 25.0, "شراء حبوب", inv.Id, 50.0);

            var after = DatabaseHelper.GetInventory().First(i => i.Id == inv.Id).StockLevel;
            Assert.Equal(before + 50.0, after, 2);
        }

        [Fact]
        public void RecordDebtPayment_RejectsOverpayment_AndMarksPaidWithZeroRemaining()
        {
            int debtorId = DatabaseHelper.AddDebtor("أحمد اختبار", "0599000000");
            DatabaseHelper.OpenShift(1, 0);
            var shift = DatabaseHelper.GetActiveShift()!;

            var t1 = DatabaseHelper.GetTables().First(t => t.Number == 9);
            var o1 = DatabaseHelper.OpenTable(t1.Id, 1);
            DatabaseHelper.UpdateActiveOrderItems(o1.Id, new List<OrderItem> { new OrderItem { ProductId = 1, NameAr = "A", Price = 50, Quantity = 1 } }, 50, 0, "");
            DatabaseHelper.CloseTableAndPay(t1.Id, o1.Id, "Debt", 1, debtorId, "Debt 1");

            // Overpayment (> 50) must be rejected
            Assert.Throws<InvalidOperationException>(() => DatabaseHelper.RecordDebtPayment(debtorId, null, 80.0, "Cash", "Overpay", shift.Id));

            // Exact payment succeeds
            DatabaseHelper.RecordDebtPayment(debtorId, null, 50.0, "Cash", "Exact pay", shift.Id);
            var debts = DatabaseHelper.GetDebtsByDebtor(debtorId);
            Assert.Equal(0.0, debts[0].RemainingAmount, 2);
            Assert.Equal("Paid", debts[0].Status);
        }

        [Fact]
        public void ExportSalesReportExcel_UsesInvariantCultureNumbersUnderCommaLocale()
        {
            var prevCulture = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE"); // comma decimal locale!
                string xmlPath = Path.Combine(_testDir, "report_test.xls");
                ReportExporter.ExportSalesReportExcel(
                    xmlPath,
                    DateTime.Today, DateTime.Today,
                    12.5, 1.5, 10.25, 2.25, 1,
                    new List<ItemSaleSummary> { new ItemSaleSummary { ProductId = 1, ProductNameAr = "Coffee", QuantitySold = 1, TotalRevenue = 12.5 } },
                    new List<ShiftReportRow>()
                );
                string xml = File.ReadAllText(xmlPath);
                Assert.DoesNotContain("<Data ss:Type=\"Number\">12,5</Data>", xml);
                Assert.Contains("<Data ss:Type=\"Number\">12.5</Data>", xml);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = prevCulture;
            }
        }

        [Fact]
        public void SaveUser_RejectsPrefixCollisionAndInvalidPinLength()
        {
            DatabaseHelper.SaveUser(new User { Username = "Waiter1", Pin = "4321", Role = "Waiter" });

            // Prefix collision (43219 starts with 4321) must be rejected
            Assert.Throws<InvalidOperationException>(() =>
                DatabaseHelper.SaveUser(new User { Username = "Waiter2", Pin = "43219", Role = "Waiter" }));

            // Short PIN (<4 digits) or non-digit PIN must be rejected
            Assert.Throws<ArgumentException>(() =>
                DatabaseHelper.SaveUser(new User { Username = "Waiter3", Pin = "123", Role = "Waiter" }));
            Assert.Throws<ArgumentException>(() =>
                DatabaseHelper.SaveUser(new User { Username = "Waiter4", Pin = "12ab", Role = "Waiter" }));
        }

        [Fact]
        public void DeleteUser_BlocksSoleAdminAndUserWithOpenShift()
        {
            var users = DatabaseHelper.GetUsers();
            var soleAdmin = users.Single(u => u.Role == "Admin");

            // Cannot delete or demote the sole Admin
            Assert.Throws<InvalidOperationException>(() => DatabaseHelper.DeleteUser(soleAdmin.Id));
            soleAdmin.Role = "Cashier";
            Assert.Throws<InvalidOperationException>(() => DatabaseHelper.SaveUser(soleAdmin));

            // Create a cashier, open shift for them, then verify DeleteUser blocks deletion while shift is open
            DatabaseHelper.SaveUser(new User { Username = "ShiftCashier", Pin = "7788", Role = "Cashier" });
            var cashier = DatabaseHelper.GetUsers().First(u => u.Username == "ShiftCashier");
            DatabaseHelper.OpenShift(cashier.Id, 100);
            Assert.Throws<InvalidOperationException>(() => DatabaseHelper.DeleteUser(cashier.Id));
        }

        [Fact]
        public void DeleteTable_BlocksOccupiedTable()
        {
            var table = DatabaseHelper.GetTables().First(t => t.Number == 12);
            DatabaseHelper.OpenTable(table.Id, 1);

            Assert.Throws<InvalidOperationException>(() => DatabaseHelper.DeleteTable(table.Id));
        }

        [Fact]
        public void ProcessPartialPayment_WithDiscount_ReconcilesRemainingDiscount()
        {
            DatabaseHelper.OpenShift(1, 0);
            var table = DatabaseHelper.GetTables().First(t => t.Number == 14);
            var order = DatabaseHelper.OpenTable(table.Id, 1);
            var items = new List<OrderItem>
            {
                new OrderItem { ProductId = 1, NameAr = "ItemA", Price = 50, Quantity = 1 },
                new OrderItem { ProductId = 2, NameAr = "ItemB", Price = 50, Quantity = 1 }
            };
            // Subtotal 100, Discount 20, Net 80
            DatabaseHelper.UpdateActiveOrderItems(order.Id, items, 80, 20, "");

            // Pay ItemA with proportional discount 10 -> paidTotal 40, remaining discount 10, remaining total 40
            int partialId = DatabaseHelper.ProcessPartialPayment(
                table.Id, order.Id, 1,
                JsonSerializer.Serialize(new List<OrderItem> { items[0] }), 40, "Cash",
                JsonSerializer.Serialize(new List<OrderItem> { items[1] }), 40,
                null, null, paidDiscount: 10, remainingDiscount: 10);

            Assert.True(partialId > 0);
            var paidOrder = DatabaseHelper.GetOrder(partialId)!;
            var remOrder = DatabaseHelper.GetOrder(order.Id)!;
            Assert.Equal(10.0, paidOrder.Discount, 2);
            Assert.Equal(10.0, remOrder.Discount, 2);
            Assert.Equal(40.0, remOrder.Total, 2);
        }

        [Fact]
        public void MenuOwnership_AdminAddsRenamesAndArchivesProducts_StartupNeverReinsertsOrResets()
        {
            var cat = DatabaseHelper.GetCategories().First();

            // 1. Admin adds a brand new custom product
            var custom = new Product
            {
                NameAr = "لاتيه روما خاص جديد",
                CategoryId = cat.Id,
                Price = 24.5,
                Unit = "Pieces",
                ModifiersJson = "[\"حليب شوفان\"]",
                SizesJson = "[]",
                RecipeJson = "{}",
                IsArchived = false
            };
            DatabaseHelper.SaveProduct(custom);
            Assert.True(custom.Id > 0);

            // 2. Admin renames an existing fridge drink ("مي") -> startup MUST NOT re-insert a duplicate "مي"!
            var water = DatabaseHelper.GetProducts(includeArchived: true).FirstOrDefault(p => p.NameAr == "مي");
            Assert.NotNull(water);
            water!.NameAr = "مياه معدنية خاصة";
            water.Price = 5.0;
            DatabaseHelper.SaveProduct(water);

            int countBeforeRestart = DatabaseHelper.GetProducts(includeArchived: true).Count;

            // 3. Simulate app restart
            DatabaseHelper.InitializeDatabase();

            var productsAfter = DatabaseHelper.GetProducts(includeArchived: true);
            Assert.Equal(countBeforeRestart, productsAfter.Count);
            Assert.DoesNotContain(productsAfter, p => p.NameAr == "مي");
            Assert.Contains(productsAfter, p => p.Id == custom.Id && p.NameAr == "لاتيه روما خاص جديد" && Math.Abs(p.Price - 24.5) < 0.01);
            Assert.Contains(productsAfter, p => p.Id == water.Id && p.NameAr == "مياه معدنية خاصة" && Math.Abs(p.Price - 5.0) < 0.01);
        }

        [Fact]
        public void AdminViewModel_DoesNotExposeOfficialMenuResetCommand()
        {
            var prop = typeof(DoubleShoter.ViewModels.AdminViewModel).GetProperty("UpdateOfficialMenuCommand");
            Assert.Null(prop);
        }

        [Fact]
        public void PrintedMenu_HasAllMissingItems_UpdatedPrices_And4MojitoTypes()
        {
            var products = DatabaseHelper.GetProducts(includeArchived: false);

            // 1. All missing printed-menu items exist
            string[] requiredItems =
            {
                "فانيلا لاتيه", "بندق لاتيه", "أفوكاتو", "هوت كراميل", "هوت كندر",
                "آيس أمريكانو", "آيس فيلفت أمريكانو", "آيس موكا", "دولتشي دولتشي", "آيس شاي لاتيه",
                "ليزي كيك", "كعكة الغيمة", "عجوت شوكولا", "عجوت كيندر",
                "أرجيلة منجا روسي", "ساندويش صدر جاج مشوي", "يلنجي", "فتة يلنجي", "موهيتو بطيخ"
            };
            foreach (var name in requiredItems)
            {
                Assert.Contains(products, p => p.NameAr.Trim() == name);
            }

            // 2. Every Mojito in category 5 has exactly 4 sizes: XL(12), BLU(10), SODA(10), Sprite(10)
            var mojitos = products.Where(p => p.CategoryId == 5).ToList();
            Assert.True(mojitos.Count >= 22);
            foreach (var m in mojitos)
            {
                Assert.Equal(4, m.Sizes.Count);
                Assert.Contains(m.Sizes, s => s.Name == "XL" && Math.Abs(s.Price - 12.0) < 0.01);
                Assert.Contains(m.Sizes, s => s.Name == "BLU" && Math.Abs(s.Price - 10.0) < 0.01);
                Assert.Contains(m.Sizes, s => s.Name == "SODA" && Math.Abs(s.Price - 10.0) < 0.01);
                Assert.Contains(m.Sizes, s => s.Name == "Sprite" && Math.Abs(s.Price - 10.0) < 0.01);
            }

            // 3. Key price & size updates match the printed menu
            var iceLatte = products.First(p => p.NameAr == "آيس لاتيه");
            Assert.Equal(12.0, iceLatte.Sizes.First(s => s.Name.Contains("M")).Price, 2);
            Assert.Equal(15.0, iceLatte.Sizes.First(s => s.Name.Contains("L")).Price, 2);

            Assert.Equal(15.0, products.First(p => p.NameAr == "براونيز").Price, 2);
            Assert.Equal(18.0, products.First(p => p.NameAr == "أرجيلة سهم وقرفة").Price, 2);
            Assert.Equal(17.0, products.First(p => p.NameAr == "سلطة سيزر").Price, 2);
            Assert.Equal(10.0, products.First(p => p.NameAr == "سلطة تبولة").Price, 2);

            var schnitzel = products.First(p => p.NameAr == "ساندويش شنيتسل");
            Assert.Equal(12.0, schnitzel.Sizes.First(s => s.Name.Contains("صغير")).Price, 2);
            Assert.Equal(17.0, schnitzel.Sizes.First(s => s.Name.Contains("كبير")).Price, 2);

            var orangeSmoothie = products.First(p => p.NameAr == "سموذي برتقال");
            Assert.Equal(2, orangeSmoothie.Sizes.Count);
            Assert.Equal(13.0, orangeSmoothie.Sizes.First(s => s.Name.Contains("L")).Price, 2);

            var cornetto = products.First(p => p.NameAr == "ميلك شيك كورنيتو");
            Assert.Equal(2, cornetto.Sizes.Count);
            Assert.Equal(15.0, cornetto.Sizes.First(s => s.Name.Contains("L")).Price, 2);

            var macchiato = products.First(p => p.NameAr == "مكياتو");
            Assert.Equal(8.0, macchiato.Sizes.First(s => s.Name.Contains("M")).Price, 2);
            Assert.Equal(10.0, macchiato.Sizes.First(s => s.Name.Contains("L")).Price, 2);
        }

        [Fact]
        public void PrintedMenuOneTimePatch_UpgradesExistingShopDbOnce_AndNeverOverwritesSubsequentAdminEdits()
        {
            // Simulate a legacy populated shop DB that hasn't received the printed menu patch yet
            using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={AppPaths.DbPath}"))
            {
                conn.Open();
                using var cmd = new Microsoft.Data.Sqlite.SqliteCommand(@"
                    DELETE FROM app_meta WHERE key = 'menu_patch_2026_12_printed_v1';
                    DELETE FROM products WHERE nameAr = 'ليزي كيك';
                    UPDATE products SET price = 17.0 WHERE nameAr = 'براونيز';
                    UPDATE products SET sizesJson = '[{""name"":""عادي"",""price"":10}]' WHERE categoryId = 5;
                ", conn);
                cmd.ExecuteNonQuery();
            }

            // Add a custom product owned by the shop
            var custom = new Product { NameAr = "سلطة شيف خاصة", CategoryId = 12, Price = 22.0, Unit = "Pieces", ModifiersJson = "[]", SizesJson = "[]", RecipeJson = "{}" };
            DatabaseHelper.SaveProduct(custom);

            // First startup runs one-time patch
            DatabaseHelper.InitializeDatabase();

            var afterPatch = DatabaseHelper.GetProducts(includeArchived: false);
            Assert.Contains(afterPatch, p => p.NameAr == "ليزي كيك" && Math.Abs(p.Price - 12.0) < 0.01);
            Assert.Equal(15.0, afterPatch.First(p => p.NameAr == "براونيز").Price, 2);
            Assert.Contains(afterPatch, p => p.NameAr == "سلطة شيف خاصة" && Math.Abs(p.Price - 22.0) < 0.01);
            Assert.All(afterPatch.Where(p => p.CategoryId == 5), m => Assert.Equal(4, m.Sizes.Count));

            // Subsequent Admin edit MUST NOT be reverted on next restart!
            var brownie = afterPatch.First(p => p.NameAr == "براونيز");
            brownie.Price = 19.0;
            DatabaseHelper.SaveProduct(brownie);

            DatabaseHelper.InitializeDatabase();
            Assert.Equal(19.0, DatabaseHelper.GetProducts(includeArchived: false).First(p => p.Id == brownie.Id).Price, 2);
        }

        [Fact]
        public void OrderLoyaltyRegistry_PersistsAcrossReload_AndPreservesManualBaselineBeforeDetach()
        {
            var t1 = DatabaseHelper.GetTables().First(t => t.Number == 15);
            var activeOrder = DatabaseHelper.OpenTable(t1.Id, 1);

            var t2 = DatabaseHelper.GetTables().First(t => t.Number == 16);
            var closedOrder = DatabaseHelper.OpenTable(t2.Id, 1);
            DatabaseHelper.CancelActiveOrderAndFreeTable(t2.Id, closedOrder.Id);

            var customer = new LoyaltyCustomer { Id = 802, FullName = "سارة", CardCode = "RM-802002" };
            var reward = new CustomerReward { Id = 77, CustomerId = 802, Title = "خصم 5", RewardType = "FixedDiscount", RewardValue = 5, Status = "Available" };

            OrderLoyaltyRegistry.Attach(activeOrder.Id, customer, reward, manualDiscountBaseline: 12.0);
            OrderLoyaltyRegistry.Attach(closedOrder.Id, customer, null, manualDiscountBaseline: 3.0);

            // Simulate app restart by reloading strictly from SQLite
            OrderLoyaltyRegistry.ReloadFromDatabaseForTests();

            var restored = OrderLoyaltyRegistry.GetAttachments(activeOrder.Id);
            Assert.Single(restored);
            Assert.Equal(802, restored[0].Customer.Id);
            Assert.Equal(77, restored[0].SelectedReward?.Id);
            Assert.Equal(12.0, OrderLoyaltyRegistry.GetManualDiscountBaseline(activeOrder.Id), 2);

            // Closed/cancelled order must be pruned on reload
            Assert.False(OrderLoyaltyRegistry.HasAttachments(closedOrder.Id));
        }

        [Fact]
        public void PendingLoyaltyAwardsQueue_StoresIdempotentlyInSqlite_AndDefersDebtPointsUntilInvoicePaid()
        {
            int debtorId = DatabaseHelper.AddDebtor("مدين الولاء", "0591112233");
            DatabaseHelper.OpenShift(1, 0);
            var shift = DatabaseHelper.GetActiveShift()!;

            var table = DatabaseHelper.GetTables().First(t => t.Number == 17);
            var order = DatabaseHelper.OpenTable(table.Id, 1);
            var items = new List<OrderItem>
            {
                new OrderItem { ProductId = 1, NameAr = "لاتيه", Price = 50.0, Quantity = 1 }
            };
            DatabaseHelper.UpdateActiveOrderItems(order.Id, items, 50.0, 0, "");

            var deferred = new List<DeferredDebtLoyaltyEntry>
            {
                new DeferredDebtLoyaltyEntry
                {
                    CustomerId = 901,
                    FullName = "خالد",
                    CardCode = "RM-901001",
                    ShareTotal = 50.0,
                    TableNumber = 17,
                    Items = items,
                    ScannedAtIso = DateTimeOffset.UtcNow.ToString("o")
                }
            };
            string deferredJson = JsonSerializer.Serialize(deferred);

            // Close as Debt -> ZERO earn rows queued while unpaid
            DatabaseHelper.CloseTableAndPay(table.Id, order.Id, "Debt", 1, debtorId, "دين اختبار", deferredJson);
            var afterCheckout = DatabaseHelper.GetPendingLoyaltyAwards();
            Assert.DoesNotContain(afterCheckout, a => !a.RedeemOnly && a.CustomerId == 901);

            var debt = DatabaseHelper.GetDebtsByDebtor(debtorId).Single();

            // Partial payment (20 of 50) -> still Pending, ZERO earn rows
            DatabaseHelper.RecordDebtPayment(debtorId, debt.Id, 20.0, "Cash", "دفعة أولى", shift.Id);
            var afterPartial = DatabaseHelper.GetPendingLoyaltyAwards();
            Assert.DoesNotContain(afterPartial, a => !a.RedeemOnly && a.CustomerId == 901);

            // Final payment (30 of 50) -> Paid, EXACTLY ONE earn row atomically enqueued!
            DatabaseHelper.RecordDebtPayment(debtorId, debt.Id, 30.0, "Cash", "سداد كامل", shift.Id);
            var afterPaid = DatabaseHelper.GetPendingLoyaltyAwards()
                .Where(a => !a.RedeemOnly && a.CustomerId == 901)
                .ToList();
            Assert.Single(afterPaid);
            Assert.Equal(50.0, afterPaid[0].OrderTotal, 2);
            Assert.Equal($"debtpaid_{debt.Id}_cust_901", afterPaid[0].IdempotencyKey);

            // Enqueueing same idempotencyKey again must NOT create duplicates
            DatabaseHelper.EnqueuePendingLoyaltyAward(afterPaid[0]);
            var afterDup = DatabaseHelper.GetPendingLoyaltyAwards()
                .Where(a => a.IdempotencyKey == afterPaid[0].IdempotencyKey)
                .ToList();
            Assert.Single(afterDup);
        }
    }

    public class AutoUpdateServiceTests : IDisposable
    {
        private readonly string _tempDir;

        public AutoUpdateServiceTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "RomaUpdaterTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
        }

        [Fact]
        public void IsNewerVersion_ComparesSemVerAccurately_AndAvoidsSameVersionLoop()
        {
            Assert.True(DoubleShoter.Services.AutoUpdateService.IsNewerVersion("3.1.0", "v3.2.0"));
            Assert.True(DoubleShoter.Services.AutoUpdateService.IsNewerVersion("3.1.0", "3.1.1"));
            Assert.True(DoubleShoter.Services.AutoUpdateService.IsNewerVersion("3.1.0.0", "4.0.0"));
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsNewerVersion("3.1.0", "v3.1.0"));
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsNewerVersion("3.1.0.0", "3.1.0"));
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsNewerVersion("3.2.0", "3.1.9"));
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsNewerVersion("3.1.0", "not-a-version"));
        }

        [Fact]
        public void IsTrustedDownloadUrl_AllowsOnlyOfficialGitHubHttpsReleaseAssets()
        {
            Assert.True(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(
                "https://github.com/zaidwork/roma-pos-club/releases/download/v4.2.5/Roma_Cafe_Setup_v4.2.5.exe"));
            Assert.True(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(
                "https://github.com/zaidwork/roma-pos-club/releases/download/v4.2.5/latest.json?t=1797984402377"));
            Assert.True(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(
                "https://objects.githubusercontent.com/github-production-release-asset-2e65be/12345/Roma_Cafe_Setup_v4.2.5.exe"));
            Assert.True(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(
                "https://release-assets.githubusercontent.com/github-production-release-asset/123/setup.exe"));

            // Must REJECT legacy Tabler repo, HTTP, untrusted domains, other GitHub repos, and file:// URIs
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(
                "https://github.com/zaidwork/Tabler/releases/download/v4.2.4/Roma_Cafe_Setup_v4.2.4.exe"));
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(
                "http://github.com/zaidwork/roma-pos-club/releases/download/v4.2.5/setup.exe"));
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(
                "https://github.com/attacker/roma-pos-club/releases/download/v4.2.5/setup.exe"));
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(
                "https://evil.example.com/github.com/zaidwork/roma-pos-club/releases/download/v4.2.5/setup.exe"));
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(
                "file:///C:/Windows/System32/calc.exe"));
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(""));
        }

        [Fact]
        public void VerifyFileSha256_AcceptsValidHash_AndRejectsTamperedOrMissingHash()
        {
            string filePath = Path.Combine(_tempDir, "sample_installer.exe");
            byte[] payload = System.Text.Encoding.UTF8.GetBytes("ROMA-CAFE-POS-BINARY-PAYLOAD");
            File.WriteAllBytes(filePath, payload);

            string validHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();
            Assert.True(DoubleShoter.Services.AutoUpdateService.VerifyFileSha256(filePath, validHash));
            Assert.True(DoubleShoter.Services.AutoUpdateService.VerifyFileSha256(filePath, validHash.ToUpperInvariant()));

            // Tampered hash or missing hash MUST fail closed
            Assert.False(DoubleShoter.Services.AutoUpdateService.VerifyFileSha256(filePath, new string('0', 64)));
            Assert.False(DoubleShoter.Services.AutoUpdateService.VerifyFileSha256(filePath, ""));
            Assert.False(DoubleShoter.Services.AutoUpdateService.VerifyFileSha256(filePath, "short"));
        }

        [Fact]
        public void ParseLatestManifestJson_ExtractsVersionUrlHashAndNotes()
        {
            string manifest = @"{
                ""version"": ""4.2.5"",
                ""downloadUrl"": ""https://github.com/zaidwork/roma-pos-club/releases/download/v4.2.5/Roma_Cafe_Setup_v4.2.5.exe"",
                ""sha256"": ""aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"",
                ""releaseNotes"": ""ميزات جديدة وتحسينات سرعة""
            }";

            var info = DoubleShoter.Services.AutoUpdateService.ParseLatestManifestJson(manifest);
            Assert.NotNull(info);
            Assert.Equal("4.2.5", info!.Version);
            Assert.Equal("https://github.com/zaidwork/roma-pos-club/releases/download/v4.2.5/Roma_Cafe_Setup_v4.2.5.exe", info.DownloadUrl);
            Assert.Equal(64, info.Sha256.Length);
            Assert.Contains("ميزات جديدة", info.ReleaseNotes);

            // Reject manifest with untrusted URL
            string evilManifest = @"{
                ""version"": ""9.9.9"",
                ""downloadUrl"": ""https://evil.site/malware.exe"",
                ""sha256"": ""aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa""
            }";
            Assert.Null(DoubleShoter.Services.AutoUpdateService.ParseLatestManifestJson(evilManifest));
        }

        [Fact]
        public void IsTrustedDownloadUrl_RejectsUserInfoSpoofingPathTraversalAndCustomPorts()
        {
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(
                "https://github.com@evil.com/zaidwork/roma-pos-club/releases/download/v4.2.5/setup.exe"));
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(
                "https://github.com/zaidwork/roma-pos-club/releases/download/../../other/repo/setup.exe"));
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(
                "https://github.com:8443/zaidwork/roma-pos-club/releases/download/v4.2.5/setup.exe"));
            Assert.False(DoubleShoter.Services.AutoUpdateService.IsTrustedDownloadUrl(
                "https://github.com/zaidwork/roma-pos-club/releases/download/"));
        }

        [Fact]
        public void CreatePreUpdateBackup_CreatesIndependentReadableSqliteSnapshot()
        {
            DoubleShoter.Helpers.AppPaths.ConfigurePaths(_tempDir);
            DoubleShoter.Helpers.AppPaths.EnsureDirectoriesCreated();
            DoubleShoter.DataAccess.DatabaseHelper.InitializeDatabase();

            string? backupPath = DoubleShoter.DataAccess.DatabaseHelper.CreatePreUpdateBackup("3.2.0");
            Assert.False(string.IsNullOrWhiteSpace(backupPath));
            Assert.True(File.Exists(backupPath!));
            Assert.Contains("preupdate_v3.2.0_", Path.GetFileName(backupPath!));

            using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={backupPath};Mode=ReadOnly;Pooling=False");
            conn.Open();
            using var cmd = new Microsoft.Data.Sqlite.SqliteCommand("PRAGMA integrity_check;", conn);
            string? integrity = cmd.ExecuteScalar()?.ToString();
            Assert.Equal("ok", integrity);

            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }

        [Fact]
        public void ShouldPromptStartupUpdate_PromptsOnlyWhenNewerAndNotDismissed()
        {
            var release = new DoubleShoter.Services.UpdateReleaseInfo(
                Version: "4.3.0",
                DownloadUrl: "https://github.com/zaidwork/roma-pos-club/releases/download/v4.3.0/Roma_Cafe_Setup_v4.3.0.exe",
                Sha256: new string('b', 64),
                ReleaseNotes: "تحديث جديد");

            var available = new DoubleShoter.Services.UpdateCheckResult(true, true, "4.2.5", release);
            var upToDate = new DoubleShoter.Services.UpdateCheckResult(true, false, "4.3.0", release);
            var failed = new DoubleShoter.Services.UpdateCheckResult(false, false, "4.2.5", null, "offline");

            Assert.True(DoubleShoter.Services.AutoUpdateService.ShouldPromptStartupUpdate(available, dismissedVersion: null));
            Assert.False(DoubleShoter.Services.AutoUpdateService.ShouldPromptStartupUpdate(available, dismissedVersion: "4.3.0"));
            Assert.False(DoubleShoter.Services.AutoUpdateService.ShouldPromptStartupUpdate(upToDate, dismissedVersion: null));
            Assert.False(DoubleShoter.Services.AutoUpdateService.ShouldPromptStartupUpdate(failed, dismissedVersion: null));
            Assert.False(DoubleShoter.Services.AutoUpdateService.ShouldPromptStartupUpdate(null, dismissedVersion: null));
        }

        [Fact]
        public void IsVirtualPrinter_FiltersVirtualDrivers_AndAllowsRealThermalPrinters()
        {
            Assert.True(DoubleShoter.Helpers.PrinterHelper.IsVirtualPrinter("Microsoft Print to PDF"));
            Assert.True(DoubleShoter.Helpers.PrinterHelper.IsVirtualPrinter("Microsoft XPS Document Writer"));
            Assert.True(DoubleShoter.Helpers.PrinterHelper.IsVirtualPrinter("Fax"));
            Assert.True(DoubleShoter.Helpers.PrinterHelper.IsVirtualPrinter("OneNote (Desktop)"));
            Assert.True(DoubleShoter.Helpers.PrinterHelper.IsVirtualPrinter("Send To OneNote 2016"));
            Assert.True(DoubleShoter.Helpers.PrinterHelper.IsVirtualPrinter("Adobe PDF"));

            Assert.False(DoubleShoter.Helpers.PrinterHelper.IsVirtualPrinter("XP-80C"));
            Assert.False(DoubleShoter.Helpers.PrinterHelper.IsVirtualPrinter("EPSON TM-T20III Receipt"));
            Assert.False(DoubleShoter.Helpers.PrinterHelper.IsVirtualPrinter("POS-80-Kitchen"));
            Assert.False(DoubleShoter.Helpers.PrinterHelper.IsVirtualPrinter("Rongta RP326"));
        }

        [Fact]
        public void ResolveConnectedPhysicalPrinters_ReturnsAllPhysicalPrintersDeduplicated_ExcludingVirtualAndOffline()
        {
            var configured = new[] { "XP-80C", "POS-80-Kitchen", "Microsoft Print to PDF", "XP-80C" };
            var installed = new[]
            {
                "Microsoft Print to PDF",
                "Microsoft XPS Document Writer",
                "Fax",
                "XP-80C",
                "POS-80-Kitchen",
                "POS-80-Bar",
                "Offline-Thermal-80"
            };
            var offline = new[] { "Offline-Thermal-80" };

            var resolved = DoubleShoter.Helpers.PrinterHelper.ResolveConnectedPhysicalPrinters(configured, installed, offline);

            Assert.Equal(3, resolved.Count);
            Assert.Equal("XP-80C", resolved[0]);
            Assert.Equal("POS-80-Kitchen", resolved[1]);
            Assert.Equal("POS-80-Bar", resolved[2]);
            Assert.DoesNotContain("Microsoft Print to PDF", resolved);
            Assert.DoesNotContain("Offline-Thermal-80", resolved);
        }
    }

    [Collection("DatabaseSequential")]
    public class UnifiedCloudSyncTests : IDisposable
    {
        private readonly string _dirPc1;
        private readonly string _dirPc2;

        public UnifiedCloudSyncTests()
        {
            _dirPc1 = Path.Combine(Path.GetTempPath(), "RomaSyncPc1_" + Guid.NewGuid().ToString("N"));
            _dirPc2 = Path.Combine(Path.GetTempPath(), "RomaSyncPc2_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dirPc1);
            Directory.CreateDirectory(_dirPc2);
        }

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(_dirPc1)) Directory.Delete(_dirPc1, true); } catch { }
            try { if (Directory.Exists(_dirPc2)) Directory.Delete(_dirPc2, true); } catch { }
        }

        private static void SwitchToDir(string dir)
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            DoubleShoter.Helpers.AppPaths.ConfigurePaths(dir);
            DoubleShoter.Helpers.AppPaths.EnsureDirectoriesCreated();
        }

        [Fact]
        public void ExportAndApplyCloudDomains_SyncsAllBusinessDataBetweenTwoPcs_WithoutTouchingLocalUserPins()
        {
            // 1. Setup PC #1 (Cafe Cashier) with Admin PIN "1234" and real transactions
            SwitchToDir(_dirPc1);
            DoubleShoter.DataAccess.DatabaseHelper.InitializeDatabase();

            var pc1Admin = DoubleShoter.DataAccess.DatabaseHelper.GetUsers().First(u => u.Role == "Admin");
            pc1Admin.Pin = "1234";
            DoubleShoter.DataAccess.DatabaseHelper.SaveUser(pc1Admin);

            // Add custom product, open shift, pay order, add expense, add debtor + debt + payment, add inventory
            var firstCat = DoubleShoter.DataAccess.DatabaseHelper.GetCategories().First();
            DoubleShoter.DataAccess.DatabaseHelper.SaveProduct(new DoubleShoter.Models.Product
            {
                NameAr = "قهوة مزامنة سحابية خاصة",
                CategoryId = firstCat.Id,
                Price = 22.0,
                Unit = "Pieces",
                ModifiersJson = "[]",
                RecipeJson = "{}"
            });

            DoubleShoter.DataAccess.DatabaseHelper.OpenShift(pc1Admin.Id, 200.0);
            var shift = DoubleShoter.DataAccess.DatabaseHelper.GetActiveShift()!;
            var table = DoubleShoter.DataAccess.DatabaseHelper.GetTables().First(t => t.Number == 4);
            var order = DoubleShoter.DataAccess.DatabaseHelper.OpenTable(table.Id, pc1Admin.Id);
            DoubleShoter.DataAccess.DatabaseHelper.UpdateActiveOrderItems(order.Id, new System.Collections.Generic.List<DoubleShoter.Models.OrderItem>
            {
                new DoubleShoter.Models.OrderItem { ProductId = 1, NameAr = "قهوة مزامنة سحابية خاصة", Price = 22.0, Quantity = 2 }
            }, 44.0, 0, "طلب اختبار");
            DoubleShoter.DataAccess.DatabaseHelper.CloseTableAndPay(table.Id, order.Id, "Cash", pc1Admin.Id);
            DoubleShoter.DataAccess.DatabaseHelper.AddExpense(shift.Id, 15.0, "مصاريف حليب اختبار", null, 0);

            int debtorId = DoubleShoter.DataAccess.DatabaseHelper.AddDebtor("زبون سحابي", "0599000111");
            var debtOrder = DoubleShoter.DataAccess.DatabaseHelper.OpenTakeawayOrder(pc1Admin.Id, "دين اختبار");
            DoubleShoter.DataAccess.DatabaseHelper.UpdateActiveOrderItems(debtOrder.Id, new System.Collections.Generic.List<DoubleShoter.Models.OrderItem>
            {
                new DoubleShoter.Models.OrderItem { ProductId = 1, NameAr = "لاتيه", Price = 12.0, Quantity = 1 }
            }, 12.0, 0, "");
            DoubleShoter.DataAccess.DatabaseHelper.CloseTableAndPay(0, debtOrder.Id, "Debt", pc1Admin.Id, debtorId, "دين تجربة");
            DoubleShoter.DataAccess.DatabaseHelper.RecordDebtPayment(debtorId, null, 5.0, "Cash", "دفعة أولى", shift.Id);

            // Export all 8 domains from PC #1
            var exported = new System.Collections.Generic.Dictionary<string, string>();
            foreach (var domain in DoubleShoter.DataAccess.DatabaseHelper.SyncDomainNames)
            {
                exported[domain] = DoubleShoter.DataAccess.DatabaseHelper.ExportCloudDomainJson(domain);
            }

            // 2. Setup PC #2 (Owner Laptop) with DIFFERENT Admin PIN "9876"
            SwitchToDir(_dirPc2);
            DoubleShoter.DataAccess.DatabaseHelper.InitializeDatabase();
            var pc2Admin = DoubleShoter.DataAccess.DatabaseHelper.GetUsers().First(u => u.Role == "Admin");
            pc2Admin.Pin = "9876";
            DoubleShoter.DataAccess.DatabaseHelper.SaveUser(pc2Admin);

            // Apply all 8 domains from PC #1 onto PC #2
            foreach (var domain in DoubleShoter.DataAccess.DatabaseHelper.SyncDomainNames)
            {
                bool applied = DoubleShoter.DataAccess.DatabaseHelper.ApplyCloudDomainJson(domain, exported[domain], cloudRevision: 1);
                Assert.True(applied, $"Expected domain '{domain}' to apply cleanly");
            }

            // 3. Assert ALL business data matches PC #1 on PC #2
            Assert.Contains(DoubleShoter.DataAccess.DatabaseHelper.GetProducts(true), p => p.NameAr == "قهوة مزامنة سحابية خاصة" && Math.Abs(p.Price - 22.0) < 0.01);
            var pc2Shift = DoubleShoter.DataAccess.DatabaseHelper.GetActiveShift();
            Assert.NotNull(pc2Shift);
            Assert.Equal(200.0, pc2Shift!.StartingCash, 2);
            Assert.Contains(DoubleShoter.DataAccess.DatabaseHelper.GetCompletedOrders(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1)), o => o.Status == "Completed" && Math.Abs(o.Total - 44.0) < 0.01);
            Assert.Contains(DoubleShoter.DataAccess.DatabaseHelper.GetExpensesByShift(pc2Shift.Id), e => e.Description == "مصاريف حليب اختبار" && Math.Abs(e.Amount - 15.0) < 0.01);
            var pc2Debtor = DoubleShoter.DataAccess.DatabaseHelper.GetDebtors().FirstOrDefault(d => d.Name == "زبون سحابي");
            Assert.NotNull(pc2Debtor);
            double remainingDebt = DoubleShoter.DataAccess.DatabaseHelper.GetDebtsByDebtor(pc2Debtor!.Id).Sum(d => d.RemainingAmount);
            Assert.Equal(7.0, remainingDebt, 2);

            // 4. CRITICAL: PC #2's local Admin PIN MUST remain "9876" (NEVER overwritten by PC #1's "1234"!)
            var pc2AdminAfter = DoubleShoter.DataAccess.DatabaseHelper.GetUsers().First(u => u.Role == "Admin");
            Assert.Equal("9876", pc2AdminAfter.Pin);
            Assert.NotNull(DoubleShoter.DataAccess.DatabaseHelper.Authenticate("9876"));
            Assert.Null(DoubleShoter.DataAccess.DatabaseHelper.Authenticate("1234"));
        }

        [Fact]
        public void ExportAndApplyCloudDomain_RejectsUsersDomainFailClosed()
        {
            SwitchToDir(_dirPc1);
            DoubleShoter.DataAccess.DatabaseHelper.InitializeDatabase();

            Assert.Throws<ArgumentException>(() => DoubleShoter.DataAccess.DatabaseHelper.ExportCloudDomainJson("users"));
            Assert.False(DoubleShoter.DataAccess.DatabaseHelper.ApplyCloudDomainJson("users", "{}", 1));
        }

        [Fact]
        public void DetermineSyncAction_ProtectsCloudFromFreshEmptyPc_AndHandlesOfflineConflicts()
        {
            Assert.Equal(DoubleShoter.Services.CloudSyncAction.Pull,
                DoubleShoter.Services.SupabaseSyncService.DetermineSyncAction(localRev: 0, isLocalDirty: false, hasLocalBusinessData: false, cloudRev: 5, cloudDeviceId: "pc-shop", myDeviceId: "pc-home"));

            Assert.Equal(DoubleShoter.Services.CloudSyncAction.NoOp,
                DoubleShoter.Services.SupabaseSyncService.DetermineSyncAction(localRev: 0, isLocalDirty: false, hasLocalBusinessData: false, cloudRev: 0, cloudDeviceId: "", myDeviceId: "pc-home"));

            Assert.Equal(DoubleShoter.Services.CloudSyncAction.BootstrapPush,
                DoubleShoter.Services.SupabaseSyncService.DetermineSyncAction(localRev: 0, isLocalDirty: false, hasLocalBusinessData: true, cloudRev: 0, cloudDeviceId: "", myDeviceId: "pc-shop"));

            Assert.Equal(DoubleShoter.Services.CloudSyncAction.Push,
                DoubleShoter.Services.SupabaseSyncService.DetermineSyncAction(localRev: 5, isLocalDirty: true, hasLocalBusinessData: true, cloudRev: 5, cloudDeviceId: "pc-shop", myDeviceId: "pc-home"));

            Assert.Equal(DoubleShoter.Services.CloudSyncAction.MergeAndPush,
                DoubleShoter.Services.SupabaseSyncService.DetermineSyncAction(localRev: 5, isLocalDirty: true, hasLocalBusinessData: true, cloudRev: 6, cloudDeviceId: "pc-shop", myDeviceId: "pc-home"));

            Assert.Equal(DoubleShoter.Services.CloudSyncAction.NoOp,
                DoubleShoter.Services.SupabaseSyncService.DetermineSyncAction(localRev: 6, isLocalDirty: false, hasLocalBusinessData: true, cloudRev: 6, cloudDeviceId: "pc-home", myDeviceId: "pc-home"));
        }

        [Fact]
        public void MergeCloudOrdersOnConflict_PreservesSalesFromBothOfflineDevices()
        {
            SwitchToDir(_dirPc1);
            DoubleShoter.DataAccess.DatabaseHelper.InitializeDatabase();
            var admin1 = DoubleShoter.DataAccess.DatabaseHelper.GetUsers().First(u => u.Role == "Admin");
            var ord1 = DoubleShoter.DataAccess.DatabaseHelper.OpenTakeawayOrder(admin1.Id, "بيع جهاز 1");
            DoubleShoter.DataAccess.DatabaseHelper.UpdateActiveOrderItems(ord1.Id, new System.Collections.Generic.List<DoubleShoter.Models.OrderItem>
            {
                new DoubleShoter.Models.OrderItem { ProductId = 1, NameAr = "إسبريسو", Price = 10.0, Quantity = 1 }
            }, 10.0, 0, "بيع جهاز 1");
            DoubleShoter.DataAccess.DatabaseHelper.CloseTableAndPay(0, ord1.Id, "Cash", admin1.Id);
            string pc1OrdersJson = DoubleShoter.DataAccess.DatabaseHelper.ExportCloudDomainJson("orders");

            SwitchToDir(_dirPc2);
            DoubleShoter.DataAccess.DatabaseHelper.InitializeDatabase();
            var admin2 = DoubleShoter.DataAccess.DatabaseHelper.GetUsers().First(u => u.Role == "Admin");
            var ord2 = DoubleShoter.DataAccess.DatabaseHelper.OpenTakeawayOrder(admin2.Id, "بيع جهاز 2");
            DoubleShoter.DataAccess.DatabaseHelper.UpdateActiveOrderItems(ord2.Id, new System.Collections.Generic.List<DoubleShoter.Models.OrderItem>
            {
                new DoubleShoter.Models.OrderItem { ProductId = 2, NameAr = "موهيتو", Price = 12.0, Quantity = 1 }
            }, 12.0, 0, "بيع جهاز 2");
            DoubleShoter.DataAccess.DatabaseHelper.CloseTableAndPay(0, ord2.Id, "Cash", admin2.Id);

            // Merge PC #1's cloud orders into PC #2's offline orders without losing either sale
            bool merged = DoubleShoter.DataAccess.DatabaseHelper.MergeCloudDomainJson("orders", pc1OrdersJson, cloudRevision: 2);
            Assert.True(merged);

            var allOrders = DoubleShoter.DataAccess.DatabaseHelper.GetCompletedOrders(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1));
            Assert.Contains(allOrders, o => o.Notes == "بيع جهاز 1" && Math.Abs(o.Total - 10.0) < 0.01);
            Assert.Contains(allOrders, o => o.Notes == "بيع جهاز 2" && Math.Abs(o.Total - 12.0) < 0.01);
        }
    }

    public class LoyaltyAndScannerTests
    {
        [Fact]
        public void NormalizeCardCode_HandlesEnglishArabicKeyboardAndDigits()
        {
            Assert.Equal("RM-482910", DoubleShoter.Services.LoyaltyService.NormalizeCardCode("RM-482910"));
            Assert.Equal("RM-482910", DoubleShoter.Services.LoyaltyService.NormalizeCardCode("rm482910"));
            Assert.Equal("RM-482910", DoubleShoter.Services.LoyaltyService.NormalizeCardCode("قة-482910")); // Arabic 101 lowercase
            Assert.Equal("RM-482910", DoubleShoter.Services.LoyaltyService.NormalizeCardCode("ٌ’-482910")); // Arabic 101 Shift+R Shift+M
            Assert.Equal("RM-482910", DoubleShoter.Services.LoyaltyService.NormalizeCardCode("ٌ'-482910")); // Arabic Shift+R ASCII apostrophe
            Assert.Equal("RM-482910", DoubleShoter.Services.LoyaltyService.NormalizeCardCode("ٌ/-482910")); // Arabic 102 Shift+R Shift+M
            Assert.Equal("RM-482910", DoubleShoter.Services.LoyaltyService.NormalizeCardCode("ٌ’_٤٨٢٩١٠")); // Shifted Arabic + underscore + Arabic digits
            Assert.Equal("RM-482910", DoubleShoter.Services.LoyaltyService.NormalizeCardCode("ٌة-482910")); // Mixed shift release
            Assert.Equal("RM-482910", DoubleShoter.Services.LoyaltyService.NormalizeCardCode("]C0RM-482910")); // Code 128 AIM ID prefix
            Assert.Equal("RM-482910", DoubleShoter.Services.LoyaltyService.NormalizeCardCode("٤٨٢٩١٠"));
            Assert.Equal(string.Empty, DoubleShoter.Services.LoyaltyService.NormalizeCardCode("not-a-card"));

            // ExtractExplicitCardCode must require explicit RM/Arabic prefix and NEVER match bare numbers or phone numbers
            Assert.Equal("RM-482910", DoubleShoter.Services.LoyaltyService.ExtractExplicitCardCode("ٌ’-482910"));
            Assert.Equal("RM-482910", DoubleShoter.Services.LoyaltyService.ExtractExplicitCardCode("]C1RM-482910"));
            Assert.Equal(string.Empty, DoubleShoter.Services.LoyaltyService.ExtractExplicitCardCode("482910"));
            Assert.Equal(string.Empty, DoubleShoter.Services.LoyaltyService.ExtractExplicitCardCode("0599123456"));
        }

        [Fact]
        public void NormalizePhone_StripsFormattingAndArabicDigits()
        {
            Assert.Equal("0599123456", DoubleShoter.Services.LoyaltyService.NormalizePhone("0599-123-456"));
            Assert.Equal("0599123456", DoubleShoter.Services.LoyaltyService.NormalizePhone("٠٥٩٩ ١٢٣ ٤٥٦"));
            Assert.Equal("0599123456", DoubleShoter.Services.LoyaltyService.NormalizePhone("+970599123456"));
            Assert.Equal("0599123456", DoubleShoter.Services.LoyaltyService.NormalizePhone("+972599123456"));
        }

        [Fact]
        public void BarcodeScannerBuffer_DetectsFastLaserScan_AndIgnoresSlowManualTyping()
        {
            var scanner = new DoubleShoter.Helpers.BarcodeScannerBuffer(maxInterKeyMs: 80);
            string? scanned = null;
            scanner.BarcodeScanned += code => scanned = code;

            long t = 1000;
            foreach (char ch in "RM-482910")
            {
                scanner.FeedChar(ch, t);
                t += 15; // typical USB barcode scanner: 10-25ms per char
            }
            scanner.FeedEnter(t + 15);
            Assert.Equal("RM-482910", scanned);

            // Slow human typing must NOT trigger laser barcode scan
            scanned = null;
            t = 5000;
            foreach (char ch in "RM-123456")
            {
                scanner.FeedChar(ch, t);
                t += 320; // slow human typing
            }
            scanner.FeedEnter(t + 320);
            Assert.Null(scanned);
        }

        [Fact]
        public void DualChannelBarcodeScanner_HandlesNoEnter_SlowWireless_AltNumpadUnicode_AndDeduplicates()
        {
            var engine = new DoubleShoter.Helpers.DualChannelBarcodeScanner(maxInterKeyMs: 250, dedupCooldownMs: 650);
            var scannedList = new System.Collections.Generic.List<string>();
            engine.BarcodeScanned += code => scannedList.Add(code);

            // 1. Standard HID mode: BOTH PreviewKeyDown AND PreviewTextInput fire -> must emit ONCE (no duplicate popup!)
            long t = 1000;
            var keys = new[]
            {
                System.Windows.Input.Key.R, System.Windows.Input.Key.M, System.Windows.Input.Key.OemMinus,
                System.Windows.Input.Key.D4, System.Windows.Input.Key.D8, System.Windows.Input.Key.D2,
                System.Windows.Input.Key.D9, System.Windows.Input.Key.D1, System.Windows.Input.Key.D0
            };
            string textChars = "RM-482910";
            for (int i = 0; i < keys.Length; i++)
            {
                engine.FeedKeyDown(keys[i], System.Windows.Input.ModifierKeys.None, t);
                engine.FeedTextInput(textChars[i].ToString(), t + 1);
                t += 18;
            }
            Assert.True(engine.FeedTerminator(t + 10));
            engine.FeedTextInput("\r", t + 12);
            Assert.Single(scannedList);
            Assert.Equal("RM-482910", scannedList[0]);

            // 2. 2D Scanner (like Tovi Ta2) in Alt+Numpad / Unicode mode with NO Enter suffix + slower 140ms wireless cadence!
            t = 3000;
            foreach (char ch in "ٌ’-773311")
            {
                // Alt+Numpad sends System/NumPad with Alt held -> physical channel ignores it, text channel captures final char
                engine.FeedKeyDown(System.Windows.Input.Key.NumPad0, System.Windows.Input.ModifierKeys.Alt, t);
                engine.FeedTextInput(ch.ToString(), t + 5);
                t += 140;
            }
            // No Enter arrives -> idle flush after 180ms automatically triggers!
            Assert.True(engine.TryFlushIdle(t + 180));
            Assert.Equal(2, scannedList.Count);
            Assert.Equal("RM-773311", scannedList[1]);

            // 3. Bare 6 digits without Enter MUST NOT auto-trigger idle flush (protects manual price/number typing!)
            t = 6000;
            foreach (char ch in "482910")
            {
                engine.FeedTextInput(ch.ToString(), t);
                t += 40;
            }
            Assert.False(engine.TryFlushIdle(t + 180));
            Assert.Equal(2, scannedList.Count);

            // 4. StripScannedSuffix removes accidental barcode burst from a focused search box cleanly
            Assert.Equal("لاتيه", DoubleShoter.Helpers.DualChannelBarcodeScanner.StripScannedSuffix("لاتيهRM-482910", "RM-482910"));
            Assert.Equal("", DoubleShoter.Helpers.DualChannelBarcodeScanner.StripScannedSuffix("ٌ’-482910", "RM-482910"));
            Assert.Equal("قهوة", DoubleShoter.Helpers.DualChannelBarcodeScanner.StripScannedSuffix("قهوة", "RM-482910"));
        }

        [Fact]
        public void CalculateEarnedLoyalty_RespectsAdminConfigurableMode_PointsStampsAndBoth()
        {
            var pointsOnly = new DoubleShoter.Models.LoyaltySettings
            {
                Mode = "Points",
                CurrencyUnit = 5.0,
                PointsPerCurrency = 2.0,
                StampMinOrder = 15.0
            };
            var res1 = DoubleShoter.Services.LoyaltyService.CalculateEarnedLoyalty(pointsOnly, orderTotal: 25.0);
            Assert.Equal(10, res1.PointsEarned);
            Assert.Equal(0, res1.StampsEarned);

            var stampsOnly = new DoubleShoter.Models.LoyaltySettings
            {
                Mode = "Stamps",
                CurrencyUnit = 1.0,
                PointsPerCurrency = 1.0,
                StampMinOrder = 20.0
            };
            var res2 = DoubleShoter.Services.LoyaltyService.CalculateEarnedLoyalty(stampsOnly, orderTotal: 19.0);
            Assert.Equal(0, res2.PointsEarned);
            Assert.Equal(0, res2.StampsEarned);
            var res3 = DoubleShoter.Services.LoyaltyService.CalculateEarnedLoyalty(stampsOnly, orderTotal: 22.0);
            Assert.Equal(0, res3.PointsEarned);
            Assert.Equal(1, res3.StampsEarned);

            var both = new DoubleShoter.Models.LoyaltySettings
            {
                Mode = "Both",
                CurrencyUnit = 1.0,
                PointsPerCurrency = 1.0,
                StampMinOrder = 10.0
            };
            var res4 = DoubleShoter.Services.LoyaltyService.CalculateEarnedLoyalty(both, orderTotal: 34.5);
            Assert.Equal(34, res4.PointsEarned);
            Assert.Equal(1, res4.StampsEarned);
        }

        [Fact]
        public void CalculateRewardDiscount_ComputesFreeDrinkPercentAndFixedSafelyWithoutOverDiscount()
        {
            var freeDrink = new DoubleShoter.Models.CustomerReward { RewardType = "FreeDrink", RewardValue = 15.0 };
            Assert.Equal(15.0, DoubleShoter.Services.LoyaltyService.CalculateRewardDiscount(freeDrink, 40.0), 2);
            Assert.Equal(10.0, DoubleShoter.Services.LoyaltyService.CalculateRewardDiscount(freeDrink, 10.0), 2);

            var percent = new DoubleShoter.Models.CustomerReward { RewardType = "PercentDiscount", RewardValue = 20.0 };
            Assert.Equal(8.0, DoubleShoter.Services.LoyaltyService.CalculateRewardDiscount(percent, 40.0), 2);

            var fixedAmt = new DoubleShoter.Models.CustomerReward { RewardType = "FixedDiscount", RewardValue = 50.0 };
            Assert.Equal(30.0, DoubleShoter.Services.LoyaltyService.CalculateRewardDiscount(fixedAmt, 30.0), 2);
        }

        [Fact]
        public void ComputeCombinedOrderDiscounts_AppliesCustomerAutoDiscount_PreventsDoubleStacking_AndCapsSafely()
        {
            var vip15 = new DoubleShoter.Models.LoyaltyCustomer { Id = 1, FullName = "أحمد", AutoDiscountType = "Percent", AutoDiscountValue = 15.0 };
            var vip10 = new DoubleShoter.Models.LoyaltyCustomer { Id = 2, FullName = "سارة", AutoDiscountType = "Percent", AutoDiscountValue = 10.0 };
            var fixed8 = new DoubleShoter.Models.LoyaltyCustomer { Id = 3, FullName = "رامي", AutoDiscountType = "Fixed", AutoDiscountValue = 8.0 };
            var rewardCoupon = new DoubleShoter.Models.CustomerReward { Id = 10, Title = "كاسة مجانية", RewardType = "FreeDrink", RewardValue = 12.0 };

            // 1. Single customer with 15% permanent VIP discount on 100 ILS order -> 15 ILS auto discount, net 85 ILS
            var b1 = DoubleShoter.Services.LoyaltyService.ComputeCombinedOrderDiscounts(
                subtotal: 100.0,
                manualDiscount: 0,
                attachments: new[] { new DoubleShoter.Models.OrderLoyaltyAttachment { Customer = vip15 } });
            Assert.Equal(15.0, b1.AutoDiscount, 2);
            Assert.Equal(0.0, b1.RewardDiscount, 2);
            Assert.Equal(15.0, b1.TotalDiscount, 2);
            Assert.Equal(85.0, b1.NetTotal, 2);

            // 2. Adding items dynamically increases subtotal to 200 ILS -> auto discount recalculates cleanly to 30 ILS!
            var b2 = DoubleShoter.Services.LoyaltyService.ComputeCombinedOrderDiscounts(
                subtotal: 200.0,
                manualDiscount: 0,
                attachments: new[] { new DoubleShoter.Models.OrderLoyaltyAttachment { Customer = vip15 } });
            Assert.Equal(30.0, b2.AutoDiscount, 2);
            Assert.Equal(170.0, b2.NetTotal, 2);

            // 3. Multiple VIP cards on SAME unsplit table -> applies ONLY highest single VIP auto-discount (15%, NOT 15%+10%=25%!)
            var bMulti = DoubleShoter.Services.LoyaltyService.ComputeCombinedOrderDiscounts(
                subtotal: 100.0,
                manualDiscount: 5.0,
                attachments: new[]
                {
                    new DoubleShoter.Models.OrderLoyaltyAttachment { Customer = vip15, SelectedReward = rewardCoupon },
                    new DoubleShoter.Models.OrderLoyaltyAttachment { Customer = vip10 }
                });
            Assert.Equal(15.0, bMulti.AutoDiscount, 2);
            Assert.Equal(12.0, bMulti.RewardDiscount, 2);
            Assert.Equal(5.0, bMulti.ManualDiscount, 2);
            Assert.Equal(32.0, bMulti.TotalDiscount, 2);
            Assert.Equal(68.0, bMulti.NetTotal, 2);

            // 4. Fixed auto-discount + reward larger than small subtotal MUST cap cleanly at subtotal (never negative!)
            var bCap = DoubleShoter.Services.LoyaltyService.ComputeCombinedOrderDiscounts(
                subtotal: 10.0,
                manualDiscount: 5.0,
                attachments: new[] { new DoubleShoter.Models.OrderLoyaltyAttachment { Customer = fixed8, SelectedReward = rewardCoupon } });
            Assert.Equal(8.0, bCap.AutoDiscount, 2);
            Assert.Equal(2.0, bCap.RewardDiscount, 2);
            Assert.Equal(0.0, bCap.ManualDiscount, 2);
            Assert.Equal(10.0, bCap.TotalDiscount, 2);
            Assert.Equal(0.0, bCap.NetTotal, 2);
        }

        [Fact]
        public void OrderLoyaltyRegistry_SupportsMultipleCardsPerTable_SurvivesNavigation_AndMigratesOnMerge()
        {
            const int orderA = 99001;
            const int orderB = 99002;
            DoubleShoter.Helpers.OrderLoyaltyRegistry.DetachAll(orderA);
            DoubleShoter.Helpers.OrderLoyaltyRegistry.DetachAll(orderB);

            var c1 = new DoubleShoter.Models.LoyaltyCustomer { Id = 101, FullName = "زيد", CardCode = "RM-101010", AutoDiscountType = "Percent", AutoDiscountValue = 10 };
            var c2 = new DoubleShoter.Models.LoyaltyCustomer { Id = 102, FullName = "ليلى", CardCode = "RM-202020", AutoDiscountType = "Fixed", AutoDiscountValue = 5 };

            // Attach two cards to same table (orderA) and verify deduplication on re-scan
            DoubleShoter.Helpers.OrderLoyaltyRegistry.Attach(orderA, c1, null, manualDiscountBaseline: 2.0);
            DoubleShoter.Helpers.OrderLoyaltyRegistry.Attach(orderA, c2, null, manualDiscountBaseline: 2.0);
            DoubleShoter.Helpers.OrderLoyaltyRegistry.Attach(orderA, c1, new DoubleShoter.Models.CustomerReward { Id = 7, Title = "كاسة", RewardType = "FreeDrink", RewardValue = 12 }, manualDiscountBaseline: 2.0);

            var listA = DoubleShoter.Helpers.OrderLoyaltyRegistry.GetAttachments(orderA);
            Assert.Equal(2, listA.Count);
            Assert.Equal(7, listA.First(a => a.Customer.Id == 101).SelectedReward?.Id);

            // Merge orderA into orderB -> attachments migrate cleanly without losing customers
            DoubleShoter.Helpers.OrderLoyaltyRegistry.MigrateOrder(orderA, orderB);
            Assert.Empty(DoubleShoter.Helpers.OrderLoyaltyRegistry.GetAttachments(orderA));
            Assert.Equal(2, DoubleShoter.Helpers.OrderLoyaltyRegistry.GetAttachments(orderB).Count);

            // Detach one card individually
            DoubleShoter.Helpers.OrderLoyaltyRegistry.DetachCustomer(orderB, 101);
            Assert.Single(DoubleShoter.Helpers.OrderLoyaltyRegistry.GetAttachments(orderB));
            Assert.Equal(102, DoubleShoter.Helpers.OrderLoyaltyRegistry.GetAttachments(orderB)[0].Customer.Id);

            DoubleShoter.Helpers.OrderLoyaltyRegistry.DetachAll(orderB);
        }

        [Fact]
        public void BuildOrderItemsSnapshot_AndAnalyzeCustomerProfile_ExtractsFavoriteDrinksAndAttendanceTimes()
        {
            var items = new[]
            {
                new DoubleShoter.Models.OrderItem { ProductId = 1, NameAr = "آيس لاتيه", SelectedSize = "L", Quantity = 2, Price = 15.0 },
                new DoubleShoter.Models.OrderItem { ProductId = 2, NameAr = "أرجيلة تفاحتين", Quantity = 1, Price = 18.0 },
                new DoubleShoter.Models.OrderItem { ProductId = 0, NameAr = "خصم دفعة جزئية سابقة", Quantity = 1, Price = -10.0 } // virtual row excluded!
            };

            var (snapshot, summary) = DoubleShoter.Services.LoyaltyService.BuildOrderItemsSnapshot(items);
            Assert.Equal(2, snapshot.Count);
            Assert.Contains("2× آيس لاتيه (L)", summary);
            Assert.Contains("1× أرجيلة تفاحتين", summary);
            Assert.DoesNotContain("دفعة جزئية", summary);

            // Build 3 historical visit transactions to verify favorite items & peak attendance analytics
            string json1 = System.Text.Json.JsonSerializer.Serialize(snapshot);
            var txList = new[]
            {
                new DoubleShoter.Models.LoyaltyTransaction
                {
                    TxType = "OrderEarn",
                    OrderTotal = 48.0,
                    ItemsJsonRaw = json1,
                    ScannedAt = new DateTimeOffset(2026, 12, 18, 20, 15, 0, TimeSpan.FromHours(2)),
                    CreatedAt = new DateTimeOffset(2026, 12, 18, 20, 45, 0, TimeSpan.FromHours(2))
                },
                new DoubleShoter.Models.LoyaltyTransaction
                {
                    TxType = "OrderEarn",
                    OrderTotal = 30.0,
                    ItemsJsonRaw = json1,
                    ScannedAt = new DateTimeOffset(2026, 12, 20, 19, 30, 0, TimeSpan.FromHours(2)),
                    CreatedAt = new DateTimeOffset(2026, 12, 20, 20, 10, 0, TimeSpan.FromHours(2))
                }
            };

            var analytics = DoubleShoter.Services.LoyaltyService.AnalyzeCustomerProfile(txList);
            Assert.Equal(2, analytics.TopItems.Count);
            Assert.Equal("آيس لاتيه", analytics.TopItems[0].ItemName);
            Assert.Equal(4, analytics.TopItems[0].TotalQuantity);
            Assert.Equal(39.0, analytics.AverageSpendPerVisit, 2);
            Assert.Matches(@"الساعة\s+\d{2}:\d{2}\s*[صم]", analytics.PeakAttendancePeriod);
        }

        [Fact]
        public void ViewsXaml_RunBindingsMustBeOneWay_AndLoyaltyInputsMustNotClipCairoFont()
        {
            // Locate repository root relative to test assembly
            string? dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "DoubleShoter.csproj")))
            {
                dir = Directory.GetParent(dir)?.FullName;
            }
            Assert.NotNull(dir);

            string viewsDir = Path.Combine(dir!, "Views");
            var runBindingRegex = new System.Text.RegularExpressions.Regex(@"<Run\b[^>]*Text=""\{Binding\b([^}]*)\}""", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            foreach (string xamlFile in Directory.GetFiles(viewsDir, "*.xaml"))
            {
                string content = File.ReadAllText(xamlFile);
                foreach (System.Text.RegularExpressions.Match m in runBindingRegex.Matches(content))
                {
                    string bindingExpr = m.Groups[1].Value;
                    Assert.True(
                        bindingExpr.Contains("Mode=OneWay", StringComparison.OrdinalIgnoreCase),
                        $"WPF <Run> defaults to TwoWay and crashes on read-only properties! Add Mode=OneWay in {Path.GetFileName(xamlFile)}: {m.Value}");
                }
            }

            // Ensure LoyaltyView.xaml has no cramped TextBox heights (<44px) that clip Arabic Cairo font
            string loyaltyXaml = File.ReadAllText(Path.Combine(viewsDir, "LoyaltyView.xaml"));
            var crampedTextBoxRegex = new System.Text.RegularExpressions.Regex(@"<TextBox\b[^>]*\bHeight=""(3[0-9]|4[0-2])""");
            Assert.False(crampedTextBoxRegex.IsMatch(loyaltyXaml), "Found cramped TextBox Height (<44px) in LoyaltyView.xaml that clips Cairo Arabic text!");

            // Ensure AdminView Settings tab removed manual POS Key input (auto-embedded at build time) and avoids cramped 38px user inputs
            string adminXaml = File.ReadAllText(Path.Combine(viewsDir, "AdminView.xaml"));
            Assert.DoesNotContain("PosApiSecretInput", adminXaml, StringComparison.Ordinal);
            Assert.DoesNotContain("Text=\"{Binding UserPin, UpdateSourceTrigger=PropertyChanged}\" Height=\"38\"", adminXaml, StringComparison.Ordinal);
        }

        [Fact]
        public void SettingsHelper_ProtectsPosApiSecretWithDpapi_AndHandlesCorruptInputSafely()
        {
            const string sampleSecret = "roma_pos_test_secret_0123456789abcdef";
            string cipher = DoubleShoter.Helpers.SettingsHelper.ProtectSecretForCurrentUser(sampleSecret);

            Assert.False(string.IsNullOrWhiteSpace(cipher));
            Assert.NotEqual(sampleSecret, cipher);
            Assert.DoesNotContain("roma_pos_", cipher, StringComparison.OrdinalIgnoreCase);

            string decrypted = DoubleShoter.Helpers.SettingsHelper.UnprotectSecretForCurrentUser(cipher);
            Assert.Equal(sampleSecret, decrypted);

            // Corrupt/tampered ciphertext must fail safely without throwing
            Assert.Equal(string.Empty, DoubleShoter.Helpers.SettingsHelper.UnprotectSecretForCurrentUser("not-valid-base64!!!"));
            Assert.Equal(string.Empty, DoubleShoter.Helpers.SettingsHelper.UnprotectSecretForCurrentUser(string.Empty));
        }

        [Fact]
        public void SettingsHelper_BuildTimeSecretCodec_RoundtripsAndHidesPlaintext()
        {
            const string sampleSecret = "roma_pos_synthetic_unit_test_value";
            string encoded = DoubleShoter.Helpers.SettingsHelper.EncodeBuildSecret(sampleSecret);

            Assert.False(string.IsNullOrWhiteSpace(encoded));
            Assert.NotEqual(sampleSecret, encoded);
            Assert.DoesNotContain("roma_pos_", encoded, StringComparison.OrdinalIgnoreCase);

            string decoded = DoubleShoter.Helpers.SettingsHelper.DecodeBuildSecret(encoded);
            Assert.Equal(sampleSecret, decoded);

            // Invalid base64 or empty string must fail safely without throwing
            Assert.Equal(string.Empty, DoubleShoter.Helpers.SettingsHelper.DecodeBuildSecret("!!!bad-base64!!!"));
            Assert.Equal(string.Empty, DoubleShoter.Helpers.SettingsHelper.DecodeBuildSecret(string.Empty));
        }

        [Fact]
        public void LoyaltyFastScanCache_ReturnsInstantMatchByCardCodeOrPhone_AndScannerSignalsCompleteCode()
        {
            DoubleShoter.Services.LoyaltyService.Instance.ClearCache();
            var customer = new DoubleShoter.Models.LoyaltyCustomer
            {
                Id = 777,
                CardCode = "RM-808087",
                FullName = "زيد بشار",
                Phone = "0598776026",
                Points = 49,
                AutoDiscountType = "Percent",
                AutoDiscountValue = 15
            };
            DoubleShoter.Services.LoyaltyService.Instance.UpsertCustomerCache(customer, new DoubleShoter.Models.LoyaltySettings { PointsTarget = 100 });

            // Instant hit by English card code, Arabic-shifted scan, or phone number
            var hitCard = DoubleShoter.Services.LoyaltyService.Instance.TryGetCachedScanDetail("ٌ’-808087");
            Assert.NotNull(hitCard);
            Assert.Equal("زيد بشار", hitCard!.Customer.FullName);
            Assert.Equal(15, hitCard.Customer.AutoDiscountValue);

            var hitPhone = DoubleShoter.Services.LoyaltyService.Instance.TryGetCachedScanDetail("0598-776-026");
            Assert.NotNull(hitPhone);
            Assert.Equal(777, hitPhone!.Customer.Id);

            // DualChannelBarcodeScanner reports HasCompleteExplicitCardCode as soon as 9-char RM-XXXXXX arrives (enables 55ms ultra-fast flush!)
            var scanner = new DoubleShoter.Helpers.DualChannelBarcodeScanner();
            long t = 1000;
            foreach (char ch in "RM-8080")
            {
                scanner.FeedTextInput(ch.ToString(), t);
                t += 15;
            }
            Assert.False(scanner.HasCompleteExplicitCardCode); // only 4 digits so far
            scanner.FeedTextInput("8", t); t += 15;
            scanner.FeedTextInput("7", t);
            Assert.True(scanner.HasCompleteExplicitCardCode);  // complete 6-digit RM-808087 ready for 55ms instant flush!

            DoubleShoter.Services.LoyaltyService.Instance.ClearCache();
        }

        [Fact]
        public void CloudSync_UsesFreeTierSafeIdleInterval_WithExponentialOfflineBackoff()
        {
            // Healthy idle poll must be >= 15s (keeps 2 PCs well inside Supabase 500k free monthly Edge Function quota,
            // while local mutations still push immediately in 450ms via OnLocalDomainMutated!)
            int healthyDelay = DoubleShoter.Services.SupabaseSyncService.ComputeNextIdleSyncDelayMs(0);
            Assert.InRange(healthyDelay, 15_000, 30_000);

            // Offline/failure backoff scales smoothly up to 60s without hammering the network
            int fail1 = DoubleShoter.Services.SupabaseSyncService.ComputeNextIdleSyncDelayMs(1);
            int fail2 = DoubleShoter.Services.SupabaseSyncService.ComputeNextIdleSyncDelayMs(2);
            int fail10 = DoubleShoter.Services.SupabaseSyncService.ComputeNextIdleSyncDelayMs(10);

            Assert.True(fail1 > healthyDelay);
            Assert.True(fail2 >= fail1);
            Assert.Equal(60_000, fail10);
        }

        [Fact]
        public void SplitBillFinancialMath_WithCustomerGiftAndManualBaseline_NeverLeaksRemainingDiscount()
        {
            var customerA = new DoubleShoter.Models.LoyaltyCustomer
            {
                Id = 801,
                FullName = "أحمد",
                CardCode = "RM-801001"
            };
            var gift15 = new DoubleShoter.Models.CustomerReward
            {
                Id = 55,
                CustomerId = 801,
                Title = "كاسة مجانية",
                RewardType = "FreeDrink",
                RewardValue = 15.0,
                Status = "Available"
            };
            var attA = new DoubleShoter.Models.OrderLoyaltyAttachment
            {
                Customer = customerA,
                SelectedReward = gift15
            };

            // Case 1: 100 ILS order (20 + 80), Customer A pays 20 with 15 gift, 0 remaining cards, 0 manual baseline
            var withGift = DoubleShoter.Views.SplitBillDialog.CalculateItemSplitFinancials(
                rawPaid: 20.0,
                rawAll: 100.0,
                originalOrderTotal: 85.0,
                manualDiscountBaseline: 0.0,
                splitCustomer: attA,
                splitReward: gift15,
                remainingTableAttachments: Array.Empty<DoubleShoter.Models.OrderLoyaltyAttachment>());

            Assert.Equal(15.0, withGift.PaidDiscount, 2);
            Assert.Equal(5.0, withGift.PaidTotal, 2);
            Assert.Equal(0.0, withGift.RemainingManualBaseline, 2);
            Assert.Equal(0.0, withGift.RemainingDiscount, 2);
            Assert.Equal(80.0, withGift.RemainingTotal, 2);

            // Case 2: 100 ILS order with 10 ILS manual baseline and NO cards: paying 20 gets proportional 2 discount
            var manualOnly = DoubleShoter.Views.SplitBillDialog.CalculateItemSplitFinancials(
                rawPaid: 20.0,
                rawAll: 100.0,
                originalOrderTotal: 90.0,
                manualDiscountBaseline: 10.0,
                splitCustomer: null,
                splitReward: null,
                remainingTableAttachments: Array.Empty<DoubleShoter.Models.OrderLoyaltyAttachment>());

            Assert.Equal(2.0, manualOnly.PaidDiscount, 2);
            Assert.Equal(18.0, manualOnly.PaidTotal, 2);
            Assert.Equal(8.0, manualOnly.RemainingManualBaseline, 2);
            Assert.Equal(8.0, manualOnly.RemainingDiscount, 2);
            Assert.Equal(72.0, manualOnly.RemainingTotal, 2);
        }

        [Fact]
        public void SplitBillFinancialMath_MixedCustomAndItemSplit_CapsPaidTotalAtRemainingBalance()
        {
            // Table had 2× Coffee (100 ILS total). Prior custom-amount payment settled 60 ILS, leaving originalOrderTotal = 40.
            // Now cashier splits 1× Coffee (50 ILS). paidTotal MUST be capped at 40 (never overcharging 110 ILS!).
            var res = DoubleShoter.Views.SplitBillDialog.CalculateItemSplitFinancials(
                rawPaid: 50.0,
                rawAll: 100.0,
                originalOrderTotal: 40.0,
                manualDiscountBaseline: 0.0,
                splitCustomer: null,
                splitReward: null,
                remainingTableAttachments: Array.Empty<DoubleShoter.Models.OrderLoyaltyAttachment>(),
                hasPreviousPartialCredits: true);

            Assert.Equal(40.0, res.PaidTotal, 2);
            Assert.Equal(0.0, res.RemainingTotal, 2);
        }

        [Fact]
        public void DetermineSyncAction_SameDeviceBackupRecovery_StillPullsNewerCloudRevision()
        {
            // After power outage self-healing restores yesterday's backup (same sync_device_id),
            // cloudRev (50) > localRev (5) MUST pull (or merge if dirty) — NEVER return NoOp!
            Assert.Equal(DoubleShoter.Services.CloudSyncAction.Pull,
                DoubleShoter.Services.SupabaseSyncService.DetermineSyncAction(
                    localRev: 5, isLocalDirty: false, hasLocalBusinessData: true,
                    cloudRev: 50, cloudDeviceId: "PC-SHOP-1", myDeviceId: "PC-SHOP-1"));

            Assert.Equal(DoubleShoter.Services.CloudSyncAction.MergeAndPush,
                DoubleShoter.Services.SupabaseSyncService.DetermineSyncAction(
                    localRev: 5, isLocalDirty: true, hasLocalBusinessData: true,
                    cloudRev: 50, cloudDeviceId: "PC-SHOP-1", myDeviceId: "PC-SHOP-1"));
        }

        [Fact]
        public void DualChannelBarcodeScanner_TabWithBareDigits_DoesNotHijackManualTyping()
        {
            var engine = new DoubleShoter.Helpers.DualChannelBarcodeScanner();
            string? scanned = null;
            engine.BarcodeScanned += code => scanned = code;

            long t = 1000;
            foreach (char ch in "123456")
            {
                engine.FeedKeyDown(System.Windows.Input.Key.D0 + (ch - '0'), System.Windows.Input.ModifierKeys.None, t);
                engine.FeedTextInput(ch.ToString(), t + 1);
                t += 20;
            }
            // Tab after bare 6 digits MUST NOT fire a barcode scan
            bool fired = engine.FeedKeyDown(System.Windows.Input.Key.Tab, System.Windows.Input.ModifierKeys.None, t + 20);
            Assert.False(fired);
            Assert.Null(scanned);

            // Explicit RM- code with Tab MUST still fire
            t = 2000;
            string explicitRaw = "RM-654321";
            foreach (char ch in explicitRaw)
            {
                engine.FeedTextInput(ch.ToString(), t);
                t += 15;
            }
            bool firedExplicit = engine.FeedKeyDown(System.Windows.Input.Key.Tab, System.Windows.Input.ModifierKeys.None, t + 15);
            Assert.True(firedExplicit);
            Assert.Equal("RM-654321", scanned);
        }

        [Fact]
        public void DualChannelBarcodeScanner_SlowHumanTyping_DoesNotFalseTrigger()
        {
            var engine = new DoubleShoter.Helpers.DualChannelBarcodeScanner();
            string? scanned = null;
            engine.BarcodeScanned += code => scanned = code;

            long t = 1000;
            foreach (char ch in "RM-482910")
            {
                engine.FeedTextInput(ch.ToString(), t);
                t += 160; // normal human typing cadence (~160ms between keys)
            }
            Assert.False(engine.FeedTerminator(t + 160));
            Assert.Null(scanned);
        }
    }

    [Collection("DatabaseSequential")]
    public class DeepAuditRegressionTests : IDisposable
    {
        private readonly string _dirPc1;
        private readonly string _dirPc2;

        public DeepAuditRegressionTests()
        {
            _dirPc1 = Path.Combine(Path.GetTempPath(), "RomaAudit1_" + Guid.NewGuid().ToString("N"));
            _dirPc2 = Path.Combine(Path.GetTempPath(), "RomaAudit2_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dirPc1);
            Directory.CreateDirectory(_dirPc2);
            SwitchToDir(_dirPc1);
            DatabaseHelper.InitializeDatabase();
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(_dirPc1)) Directory.Delete(_dirPc1, true); } catch { }
            try { if (Directory.Exists(_dirPc2)) Directory.Delete(_dirPc2, true); } catch { }
        }

        private static void SwitchToDir(string dir)
        {
            SqliteConnection.ClearAllPools();
            AppPaths.ConfigurePaths(dir);
            AppPaths.EnsureDirectoriesCreated();
        }

        [Fact]
        public void ProcessPartialPayment_WithDebt_MarksDebtsDomainDirty()
        {
            int debtorId = DatabaseHelper.AddDebtor("مدين تقسيم", "0595556677");
            DatabaseHelper.OpenShift(1, 0);
            var table = DatabaseHelper.GetTables().First(t => t.Number == 1);
            var order = DatabaseHelper.OpenTable(table.Id, 1);
            var item1 = new OrderItem { ProductId = 1, NameAr = "Item1", Price = 30, Quantity = 1 };
            var item2 = new OrderItem { ProductId = 2, NameAr = "Item2", Price = 20, Quantity = 1 };
            DatabaseHelper.UpdateActiveOrderItems(order.Id, new List<OrderItem> { item1, item2 }, 50, 0, "");
            DatabaseHelper.ClearDomainDirty("debts");

            DatabaseHelper.ProcessPartialPayment(
                table.Id, order.Id, 1,
                JsonSerializer.Serialize(new List<OrderItem> { item1 }), 30, "Debt",
                JsonSerializer.Serialize(new List<OrderItem> { item2 }), 20,
                debtorId, "جزء دين");

            Assert.True(DatabaseHelper.IsCloudDomainDirty("debts"), "ProcessPartialPayment with Debt MUST mark 'debts' dirty!");
        }

        [Fact]
        public void CancelTakeawayOrder_DoesNotCancelAlreadyCompletedOrder()
        {
            DatabaseHelper.OpenShift(1, 0);
            var order = DatabaseHelper.OpenTakeawayOrder(1, "سفري مدفوع");
            DatabaseHelper.UpdateActiveOrderItems(order.Id, new List<OrderItem>
            {
                new OrderItem { ProductId = 1, NameAr = "لاتيه", Price = 15, Quantity = 1 }
            }, 15, 0, "");
            DatabaseHelper.CloseTableAndPay(0, order.Id, "Cash", 1);

            DatabaseHelper.CancelTakeawayOrder(order.Id);

            var after = DatabaseHelper.GetOrder(order.Id);
            Assert.NotNull(after);
            Assert.Equal("Completed", after!.Status);
        }

        [Fact]
        public void MergeCloudDomains_Debts_PreservesLocalDebtAndPaymentOnConflict()
        {
            // PC1 has Debtor A with Debt A
            int dA = DatabaseHelper.AddDebtor("مدين السحابة", "0591000001");
            DatabaseHelper.OpenShift(1, 0);
            var oA = DatabaseHelper.OpenTakeawayOrder(1, "دين A");
            DatabaseHelper.UpdateActiveOrderItems(oA.Id, new List<OrderItem> { new OrderItem { ProductId = 1, NameAr = "قهوة", Price = 40, Quantity = 1 } }, 40, 0, "");
            DatabaseHelper.CloseTableAndPay(0, oA.Id, "Debt", 1, dA, "دين A");
            string cloudDebtsJson = DatabaseHelper.ExportCloudDomainJson("debts");

            // PC2 has Debtor B with Debt B
            SwitchToDir(_dirPc2);
            DatabaseHelper.InitializeDatabase();
            int dB = DatabaseHelper.AddDebtor("مدين المحلي", "0592000002");
            DatabaseHelper.OpenShift(1, 0);
            var oB = DatabaseHelper.OpenTakeawayOrder(1, "دين B");
            DatabaseHelper.UpdateActiveOrderItems(oB.Id, new List<OrderItem> { new OrderItem { ProductId = 1, NameAr = "شاي", Price = 25, Quantity = 1 } }, 25, 0, "");
            DatabaseHelper.CloseTableAndPay(0, oB.Id, "Debt", 1, dB, "دين B");

            Assert.True(DatabaseHelper.MergeCloudDomainJson("debts", cloudDebtsJson, cloudRevision: 2));

            var mergedDebtors = DatabaseHelper.GetDebtors();
            Assert.Contains(mergedDebtors, d => d.Phone == "0591000001");
            Assert.Contains(mergedDebtors, d => d.Phone == "0592000002");
        }

        [Fact]
        public void MergeCloudOrders_ModifiedOrClosedOrder_IsNotDuplicatedAsActive()
        {
            DatabaseHelper.OpenShift(1, 0);
            var order = DatabaseHelper.OpenTakeawayOrder(1, "طلب مشترك");
            DatabaseHelper.UpdateActiveOrderItems(order.Id, new List<OrderItem> { new OrderItem { ProductId = 1, NameAr = "قهوة", Price = 20, Quantity = 1 } }, 20, 0, "طلب مشترك");
            string baseOrdersJson = DatabaseHelper.ExportCloudDomainJson("orders");

            // PC2 gets the active order, then PC1 closes it
            SwitchToDir(_dirPc2);
            DatabaseHelper.InitializeDatabase();
            DatabaseHelper.ApplyCloudDomainJson("orders", baseOrdersJson, cloudRevision: 1);

            SwitchToDir(_dirPc1);
            DatabaseHelper.CloseTableAndPay(0, order.Id, "Cash", 1);
            string closedOrdersJson = DatabaseHelper.ExportCloudDomainJson("orders");

            // Now PC2 has dirty orders (still sees order as Active) and merges cloud revision 2 (Completed)
            SwitchToDir(_dirPc2);
            Assert.True(DatabaseHelper.MergeCloudDomainJson("orders", closedOrdersJson, cloudRevision: 2));

            var allToday = DatabaseHelper.GetCompletedOrders(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1));
            var activeTakeaways = DatabaseHelper.GetActiveTakeawayOrders();
            Assert.Single(allToday, o => o.Notes == "طلب مشترك");
            Assert.DoesNotContain(activeTakeaways, o => o.Notes == "طلب مشترك");
        }

        [Fact]
        public void ApplyCloudDomainJson_RefusesToOverwriteWhenDomainIsDirty()
        {
            DatabaseHelper.OpenShift(1, 0);
            string oldOrdersJson = DatabaseHelper.ExportCloudDomainJson("orders");

            // Local mutation marks orders dirty
            var o = DatabaseHelper.OpenTakeawayOrder(1, "طلب محلي حديث");
            Assert.True(DatabaseHelper.IsCloudDomainDirty("orders"));

            // Stale pull arrives after local mutation
            bool applied = DatabaseHelper.ApplyCloudDomainJson("orders", oldOrdersJson, cloudRevision: 2);
            Assert.False(applied);
            Assert.NotNull(DatabaseHelper.GetOrder(o.Id));
        }

        [Fact]
        public void WipeTransactionalData_MarksWipedDomainsDirty()
        {
            DatabaseHelper.ClearDomainDirty("orders");
            DatabaseHelper.ClearDomainDirty("tables");
            DatabaseHelper.ClearDomainDirty("debts");

            DatabaseHelper.WipeTransactionalData();

            Assert.True(DatabaseHelper.IsCloudDomainDirty("orders"));
            Assert.True(DatabaseHelper.IsCloudDomainDirty("tables"));
            Assert.True(DatabaseHelper.IsCloudDomainDirty("debts"));
        }

        [Fact]
        public void AddExpenseAndRecordDebtPayment_StaleClosedShiftId_BooksToOpenShift()
        {
            DatabaseHelper.OpenShift(1, 50);
            int closedShiftId = DatabaseHelper.GetActiveShift()!.Id;
            DatabaseHelper.CloseShift(closedShiftId, 50, 50, 0);

            DatabaseHelper.OpenShift(1, 100);
            int openShiftId = DatabaseHelper.GetActiveShift()!.Id;

            // Passing stale closedShiftId must redirect to openShiftId
            DatabaseHelper.AddExpense(closedShiftId, 12.0, "مصروف حليب", null, 0);
            Assert.Empty(DatabaseHelper.GetExpensesByShift(closedShiftId));
            Assert.Single(DatabaseHelper.GetExpensesByShift(openShiftId));

            int debtorId = DatabaseHelper.AddDebtor("مدين وردية", "0593334455");
            var order = DatabaseHelper.OpenTakeawayOrder(1, "دين وردية");
            DatabaseHelper.UpdateActiveOrderItems(order.Id, new List<OrderItem> { new OrderItem { ProductId = 1, NameAr = "شاي", Price = 20, Quantity = 1 } }, 20, 0, "");
            DatabaseHelper.CloseTableAndPay(0, order.Id, "Debt", 1, debtorId, "دين");
            DatabaseHelper.RecordDebtPayment(debtorId, null, 20, "Cash", "سداد", closedShiftId);

            DatabaseHelper.GetShiftStats(closedShiftId, out _, out _, out _, out double closedDebtCash, out _);
            DatabaseHelper.GetShiftStats(openShiftId, out _, out _, out _, out double openDebtCash, out _);
            Assert.Equal(0.0, closedDebtCash, 2);
            Assert.Equal(20.0, openDebtCash, 2);
        }

        [Fact]
        public void DeleteDebtPayment_RemovesQueuedUnsentLoyaltyAward_AndRevertsLoyaltyAwarded()
        {
            int debtorId = DatabaseHelper.AddDebtor("مدين تراجع", "0594445566");
            DatabaseHelper.OpenShift(1, 0);
            int shiftId = DatabaseHelper.GetActiveShift()!.Id;
            var order = DatabaseHelper.OpenTakeawayOrder(1, "دين تراجع");
            var items = new List<OrderItem> { new OrderItem { ProductId = 1, NameAr = "لاتيه", Price = 30, Quantity = 1 } };
            DatabaseHelper.UpdateActiveOrderItems(order.Id, items, 30, 0, "");
            var deferredJson = JsonSerializer.Serialize(new List<DeferredDebtLoyaltyEntry>
            {
                new DeferredDebtLoyaltyEntry { CustomerId = 555, FullName = "طارق", CardCode = "RM-555000", ShareTotal = 30, Items = items, ScannedAtIso = DateTimeOffset.UtcNow.ToString("o") }
            });
            DatabaseHelper.CloseTableAndPay(0, order.Id, "Debt", 1, debtorId, "دين", deferredJson);
            var debt = DatabaseHelper.GetDebtsByDebtor(debtorId).Single();

            DatabaseHelper.RecordDebtPayment(debtorId, debt.Id, 30, "Cash", "سداد", shiftId);
            Assert.Contains(DatabaseHelper.GetPendingLoyaltyAwards(), a => a.IdempotencyKey == $"debtpaid_{debt.Id}_cust_555");

            var payment = DatabaseHelper.GetPaymentsByDebtor(debtorId).Single();
            DatabaseHelper.DeleteDebtPayment(payment.Id);

            Assert.DoesNotContain(DatabaseHelper.GetPendingLoyaltyAwards(), a => a.IdempotencyKey == $"debtpaid_{debt.Id}_cust_555");
        }

        [Fact]
        public void DeductInventoryForItems_NeverGoesNegative()
        {
            var inv = DatabaseHelper.GetInventory().First();
            inv.StockLevel = 2.0;
            DatabaseHelper.SaveInventoryItem(inv);

            var prod = DatabaseHelper.GetProducts().First();
            prod.RecipeJson = JsonSerializer.Serialize(new Dictionary<string, double> { [inv.Id.ToString()] = 10.0 });
            DatabaseHelper.SaveProduct(prod);

            var o = DatabaseHelper.OpenTakeawayOrder(1, "خصم مخزون");
            DatabaseHelper.UpdateActiveOrderItems(o.Id, new List<OrderItem> { new OrderItem { ProductId = prod.Id, NameAr = prod.NameAr, Price = 15, Quantity = 1 } }, 15, 0, "");
            DatabaseHelper.CloseTableAndPay(0, o.Id, "Cash", 1);

            var after = DatabaseHelper.GetInventory().First(i => i.Id == inv.Id);
            Assert.Equal(0.0, after.StockLevel, 2);
        }

        [Fact]
        public void RestoreFullSystemJson_MarksDomainsDirtyAndPreservesMaxCloudRevision()
        {
            DatabaseHelper.SetCloudDomainRevision("orders", 42);
            DatabaseHelper.ClearDomainDirty("orders");

            string jsonPath = Path.Combine(_dirPc1, "backup_rev_test.json");
            DatabaseHelper.BackupFullSystemJson(jsonPath);

            // Advance cloud revision on live DB before restoring older snapshot
            DatabaseHelper.SetCloudDomainRevision("orders", 99);
            DatabaseHelper.ClearDomainDirty("orders");

            DatabaseHelper.RestoreFullSystemJson(jsonPath);

            Assert.True(DatabaseHelper.GetCloudDomainRevision("orders") >= 99);
            Assert.True(DatabaseHelper.IsCloudDomainDirty("orders"));
        }

        [Fact]
        public void TransferTable_RejectsStaleSourceTableOwnership()
        {
            var tables = DatabaseHelper.GetTables();
            var t1 = tables.First(t => t.Number == 1);
            var t2 = tables.First(t => t.Number == 2);
            var t3 = tables.First(t => t.Number == 3);

            var o1 = DatabaseHelper.OpenTable(t1.Id, 1);
            // Simulate o1 already moved to t2 while t1 now hosts a new order oNew
            DatabaseHelper.TransferTable(t1.Id, t2.Id, o1.Id, 1, "Admin", t1.Number, t2.Number);
            var oNew = DatabaseHelper.OpenTable(t1.Id, 1);

            // Stale transfer claiming o1 is on t1 -> t3 MUST fail and leave t1 occupied with oNew
            Assert.Throws<InvalidOperationException>(() =>
                DatabaseHelper.TransferTable(t1.Id, t3.Id, o1.Id, 1, "Admin", t1.Number, t3.Number));

            var freshT1 = DatabaseHelper.GetTables().First(t => t.Id == t1.Id);
            Assert.Equal("Occupied", freshT1.Status);
            Assert.Equal(oNew.Id, freshT1.CurrentOrderId);
        }

        [Fact]
        public void BackupAndRestoreFullSystemZip_ReleasesTempHandlesCleanly()
        {
            string zipPath = Path.Combine(_dirPc1, "full_backup.zip");
            DatabaseHelper.BackupFullSystemZip(zipPath);
            Assert.True(File.Exists(zipPath));

            DatabaseHelper.RestoreFullSystemZip(zipPath);
            Assert.True(DatabaseHelper.IsCloudDomainDirty("orders"));
        }

        [Fact]
        public void ProductRedeemPoints_PersistsInSqlite_AndSyncsAcrossTwoPcs()
        {
            var prod = DatabaseHelper.GetProducts().First();
            prod.RedeemPointsCost = 120;
            prod.IsVisibleOnCustomerMenu = false;
            prod.IsBestSellerOnCustomerMenu = true;
            prod.CustomerDescription = "أفضل قهوة محمصة في روما";
            DatabaseHelper.SaveProduct(prod);

            var reloaded = DatabaseHelper.GetProducts(true).First(p => p.Id == prod.Id);
            Assert.Equal(120, reloaded.RedeemPointsCost);
            Assert.False(reloaded.IsVisibleOnCustomerMenu);
            Assert.True(reloaded.IsBestSellerOnCustomerMenu);
            Assert.Equal("أفضل قهوة محمصة في روما", reloaded.CustomerDescription);
            Assert.True(reloaded.HasRedeemPoints);
            Assert.Contains("120", reloaded.RedeemPointsDisplay);

            string menuJson = DatabaseHelper.ExportCloudDomainJson("menu");

            SwitchToDir(_dirPc2);
            DatabaseHelper.InitializeDatabase();
            DatabaseHelper.ClearDomainDirty("menu");
            Assert.True(DatabaseHelper.ApplyCloudDomainJson("menu", menuJson, cloudRevision: 5));

            var pc2Prod = DatabaseHelper.GetProducts(true).First(p => p.Id == prod.Id);
            Assert.Equal(120, pc2Prod.RedeemPointsCost);
            Assert.False(pc2Prod.IsVisibleOnCustomerMenu);
            Assert.True(pc2Prod.IsBestSellerOnCustomerMenu);
            Assert.Equal("أفضل قهوة محمصة في روما", pc2Prod.CustomerDescription);
        }

        [Fact]
        public void LoyaltyService_GetRedeemableProductsForCustomer_FiltersZeroAndUnaffordable()
        {
            var catalog = new List<Product>
            {
                new Product { Id = 1, NameAr = "إسبريسو", Price = 8, RedeemPointsCost = 0, IsArchived = false },
                new Product { Id = 2, NameAr = "أمريكانو", Price = 10, RedeemPointsCost = 50, IsArchived = false },
                new Product { Id = 3, NameAr = "كريب", Price = 20, RedeemPointsCost = 150, IsArchived = false },
                new Product { Id = 4, NameAr = "مؤرشف", Price = 12, RedeemPointsCost = 20, IsArchived = true }
            };

            var list = DoubleShoter.Services.LoyaltyService.GetRedeemableProductsForCustomer(100, catalog);
            Assert.Single(list);
            Assert.Equal(2, list[0].Id);
        }

        [Fact]
        public void ComputeCombinedOrderDiscounts_WithProductPointsRedemption_AppliesFreeItemDiscountSafely()
        {
            var customer = new LoyaltyCustomer
            {
                Id = 10,
                FullName = "أحمد",
                CardCode = "RM-101010",
                AutoDiscountType = "Percent",
                AutoDiscountValue = 10
            };
            var att = new OrderLoyaltyAttachment
            {
                Customer = customer,
                PointsToSpend = 50,
                PointsRedeemedProductName = "لاتيه",
                PointsRedemptionDiscountAmount = 15.0
            };

            var bd = DoubleShoter.Services.LoyaltyService.ComputeCombinedOrderDiscounts(
                subtotal: 50.0,
                manualDiscount: 5.0,
                attachments: new List<OrderLoyaltyAttachment> { att },
                redeemedProductDiscount: 15.0);

            Assert.Equal(5.0, bd.ManualDiscount, 2);
            Assert.Equal(15.0, bd.PointsRedemptionDiscount, 2);
            Assert.True(bd.TotalDiscount <= 50.0);
            Assert.True(bd.NetTotal >= 0.0);
            Assert.Equal(Math.Round(50.0 - bd.TotalDiscount, 2), bd.NetTotal, 2);
            Assert.Contains("لاتيه", att.BannerLine);
        }

        [Fact]
        public void CustomerMenuService_MapsAll14PosCategoriesAndBuildsCleanPayload()
        {
            for (int catId = 1; catId <= 14; catId++)
            {
                string uuid = DoubleShoter.Services.CustomerMenuService.MapPosCategoryToMenuUuid(catId);
                Assert.False(string.IsNullOrWhiteSpace(uuid));
                Assert.True(Guid.TryParse(uuid, out _), $"Category {catId} mapped to invalid UUID: {uuid}");
            }

            Assert.Equal("salads", DoubleShoter.Services.CustomerMenuService.ResolveHealthySubcategory(12));
            Assert.Equal("sandwiches", DoubleShoter.Services.CustomerMenuService.ResolveHealthySubcategory(14));
            Assert.Null(DoubleShoter.Services.CustomerMenuService.ResolveHealthySubcategory(1));

            var prod = new Product
            {
                Id = 77,
                CategoryId = 5,
                NameAr = "موهيتو مانجا",
                Price = 10.0,
                RedeemPointsCost = 85,
                IsVisibleOnCustomerMenu = true,
                IsBestSellerOnCustomerMenu = true,
                CustomerDescription = "موهيتو منعش بالنعناع والمانجا",
                Sizes = new List<ProductSize>
                {
                    new ProductSize { Name = "XL", Price = 12.0 },
                    new ProductSize { Name = "BLU", Price = 10.0 },
                    new ProductSize { Name = "SODA", Price = 10.0 },
                    new ProductSize { Name = "Sprite", Price = 10.0 }
                }
            };

            var payload = DoubleShoter.Services.CustomerMenuService.BuildCustomerMenuPayload(prod, "https://example.com/mango.webp");
            string json = JsonSerializer.Serialize(payload);
            Assert.Contains("\"redeem_points\":85", json);
            Assert.Contains("\"pos_product_id\":77", json);
            Assert.Contains("\"is_best_seller\":true", json);
            Assert.Contains("Sprite", json);
        }

        [Fact]
        public async System.Threading.Tasks.Task CustomerMenuService_SingleProductAutoPublish_ValidatesIdAndCarriesRedeemPoints()
        {
            var xl = new Product
            {
                Id = 158,
                CategoryId = 13,
                NameAr = "اكس ال",
                Price = 6.0,
                RedeemPointsCost = 15,
                IsVisibleOnCustomerMenu = true
            };
            var payload = DoubleShoter.Services.CustomerMenuService.BuildCustomerMenuPayload(xl, "https://example.com/xl.jpg");
            Assert.Contains("\"redeem_points\":15", JsonSerializer.Serialize(payload));
            Assert.Contains("\"pos_product_id\":158", JsonSerializer.Serialize(payload));

            var invalid = await DoubleShoter.Services.CustomerMenuService.Instance
                .PublishSingleProductToCustomerMenuAsync(new Product { Id = 0, NameAr = "جديد" });
            Assert.False(invalid.Ok);
        }

        [Fact]
        public void LoyaltyService_FilterAudience_FiltersBySearchSpendRecencyDatesTierPointsAndBirthday()
        {
            var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
            var list = new List<LoyaltyCustomer>
            {
                new LoyaltyCustomer { Id = 1, FullName = "أحمد خالد", Phone = "0591111111", CardCode = "RM-100001", TotalSpent = 250, Points = 120, Tier = "VIP", BirthDate = "1996-12-10", LastVisitAt = now.AddHours(-2), CreatedAt = now.AddDays(-60) },
                new LoyaltyCustomer { Id = 2, FullName = "سارة محمد", Phone = "0592222222", CardCode = "RM-100002", TotalSpent = 80, Points = 40, Tier = "Silver", BirthDate = "1999-05-03", LastVisitAt = now.AddDays(-18), CreatedAt = now.AddDays(-25) },
                new LoyaltyCustomer { Id = 3, FullName = "رامي علي", Phone = "0593333333", CardCode = "RM-100003", TotalSpent = 0, Points = 0, Tier = "Bronze", BirthDate = null, LastVisitAt = null, CreatedAt = now.AddDays(-5) }
            };

            // Search by name
            Assert.Single(DoubleShoter.Services.LoyaltyService.FilterCustomersForCampaign(list, new LoyaltyAudienceFilter { SearchQuery = "سارة" }, now));
            // Search by card
            Assert.Single(DoubleShoter.Services.LoyaltyService.FilterCustomersForCampaign(list, new LoyaltyAudienceFilter { SearchQuery = "RM-100001" }, now));
            // Spend range
            var spend = DoubleShoter.Services.LoyaltyService.FilterCustomersForCampaign(list, new LoyaltyAudienceFilter { MinSpent = 100, MaxSpent = 300 }, now);
            Assert.Equal(1, spend.Single().Id);
            // Recency
            Assert.Equal(1, DoubleShoter.Services.LoyaltyService.FilterCustomersForCampaign(list, new LoyaltyAudienceFilter { RecencyMode = "Today" }, now).Single().Id);
            Assert.Equal(2, DoubleShoter.Services.LoyaltyService.FilterCustomersForCampaign(list, new LoyaltyAudienceFilter { RecencyMode = "Inactive14" }, now).Single().Id);
            Assert.Equal(3, DoubleShoter.Services.LoyaltyService.FilterCustomersForCampaign(list, new LoyaltyAudienceFilter { RecencyMode = "NeverVisited" }, now).Single().Id);
            // Last visit date range
            Assert.Equal(2, DoubleShoter.Services.LoyaltyService.FilterCustomersForCampaign(list, new LoyaltyAudienceFilter { LastVisitFrom = now.AddDays(-20).Date, LastVisitTo = now.AddDays(-10).Date }, now).Single().Id);
            // Joined date range
            Assert.Equal(3, DoubleShoter.Services.LoyaltyService.FilterCustomersForCampaign(list, new LoyaltyAudienceFilter { JoinedFrom = now.AddDays(-7).Date, JoinedTo = now.Date }, now).Single().Id);
            // Tier & MinPoints & Birthday
            Assert.Equal(1, DoubleShoter.Services.LoyaltyService.FilterCustomersForCampaign(list, new LoyaltyAudienceFilter { Tier = "VIP" }, now).Single().Id);
            Assert.Equal(1, DoubleShoter.Services.LoyaltyService.FilterCustomersForCampaign(list, new LoyaltyAudienceFilter { MinPoints = 100 }, now).Single().Id);
            Assert.Equal(1, DoubleShoter.Services.LoyaltyService.FilterCustomersForCampaign(list, new LoyaltyAudienceFilter { BirthdayThisMonthOnly = true }, now).Single().Id);
        }

        [Fact]
        public void LoyaltyService_FormatNotificationTitleWithType_PrefixesTypeCleanlyWithoutDuplication()
        {
            Assert.Equal("🔥 عرض خاص: قهوة مجانية", DoubleShoter.Services.LoyaltyService.FormatNotificationTitleWithType("Offer", "قهوة مجانية", true));
            Assert.Equal("✨ عروضات روما: خصم الجمعة", DoubleShoter.Services.LoyaltyService.FormatNotificationTitleWithType("Promos", "خصم الجمعة", true));
            Assert.Equal("📢 إعلان عام: ساعات الدوام", DoubleShoter.Services.LoyaltyService.FormatNotificationTitleWithType("General", "ساعات الدوام", true));
            Assert.Equal("🎁 هدية ومكافأة: كوبون لك", DoubleShoter.Services.LoyaltyService.FormatNotificationTitleWithType("Reward", "كوبون لك", true));
            Assert.Equal("👋 تذكير: اشتقنالك", DoubleShoter.Services.LoyaltyService.FormatNotificationTitleWithType("Reminder", "اشتقنالك", true));
            Assert.Equal("🎂 عيد ميلاد: كل عام وأنت بخير", DoubleShoter.Services.LoyaltyService.FormatNotificationTitleWithType("Birthday", "كل عام وأنت بخير", true));

            // No double-prefixing
            Assert.Equal("🔥 عرض خاص: خصم 20%", DoubleShoter.Services.LoyaltyService.FormatNotificationTitleWithType("Offer", "🔥 عرض خاص: خصم 20%", true));
            Assert.Equal("عرض خاص: خصم 20%", DoubleShoter.Services.LoyaltyService.FormatNotificationTitleWithType("Offer", "عرض خاص: خصم 20%", true));

            // Disabled prefix returns raw title
            Assert.Equal("رسالة بدون بادئة", DoubleShoter.Services.LoyaltyService.FormatNotificationTitleWithType("Offer", "رسالة بدون بادئة", false));
        }

        [Fact]
        public void LoyaltyService_CrmSnapshotCache_HydratesInstantlyWithoutNetwork()
        {
            var svc = DoubleShoter.Services.LoyaltyService.Instance;
            try
            {
                svc.ClearCache();
                Assert.False(svc.TryGetCachedCrmSnapshot(out _, out _, out _));

                svc.SeedCrmSnapshotCacheForTests(
                    new List<LoyaltyCustomer> { new LoyaltyCustomer { Id = 99, FullName = "اختبار سريع", CardCode = "RM-990099", Phone = "0599999999" } },
                    new LoyaltySettings { PointsTarget = 120 },
                    new List<LoyaltyNotification> { new LoyaltyNotification { Id = 7, Title = "ترحيب" } });

                Assert.True(svc.TryGetCachedCrmSnapshot(out var custs, out var settings, out var notifs));
                Assert.Single(custs);
                Assert.Equal(120, settings.PointsTarget);
                Assert.Single(notifs);
            }
            finally
            {
                svc.ClearCache();
            }
        }

        [Fact]
        public void ComputeCombinedOrderDiscounts_WalletPartialDeduction_PreservesRemainderAndHandlesFullDeduction()
        {
            // Case 1: Order (32) < Wallet (50) => deducts 32, net 0, 18 remains in wallet!
            var att1 = new LoyaltyCustomer
            {
                Id = 1,
                FullName = "زبون محفظة",
                WalletBalance = 50.00
            };
            var list1 = new List<OrderLoyaltyAttachment>
            {
                new OrderLoyaltyAttachment { Customer = att1, UseWalletBalance = true }
            };
            var res1 = DoubleShoter.Services.LoyaltyService.ComputeCombinedOrderDiscounts(32.00, 0, list1);
            Assert.Equal(32.00, res1.WalletDiscount);
            Assert.Equal(0.00, res1.NetTotal);
            Assert.Equal(32.00, list1[0].WalletAmountToSpend);

            // Case 2: Order (70) > Wallet (50) => deducts 50, net 20!
            var att2 = new LoyaltyCustomer
            {
                Id = 2,
                FullName = "زبون محفظة",
                WalletBalance = 50.00
            };
            var list2 = new List<OrderLoyaltyAttachment>
            {
                new OrderLoyaltyAttachment { Customer = att2, UseWalletBalance = true }
            };
            var res2 = DoubleShoter.Services.LoyaltyService.ComputeCombinedOrderDiscounts(70.00, 0, list2);
            Assert.Equal(50.00, res2.WalletDiscount);
            Assert.Equal(20.00, res2.NetTotal);
            Assert.Equal(50.00, list2[0].WalletAmountToSpend);

            // Case 3: Custom wallet cap (20) on bill 70 => deducts only 20, net 50!
            var att3 = new LoyaltyCustomer
            {
                Id = 3,
                FullName = "زبون محفظة",
                WalletBalance = 50.00
            };
            var list3 = new List<OrderLoyaltyAttachment>
            {
                new OrderLoyaltyAttachment { Customer = att3, UseWalletBalance = true, MaxWalletBalanceSnapshot = 20.00 }
            };
            var res3 = DoubleShoter.Services.LoyaltyService.ComputeCombinedOrderDiscounts(70.00, 0, list3);
            Assert.Equal(20.00, res3.WalletDiscount);
            Assert.Equal(50.00, res3.NetTotal);
            Assert.Equal(20.00, list3[0].WalletAmountToSpend);
        }

        [Fact]
        public void AnalyzeCustomerProfile_ReportsExactClockTime_NotVagueRanges()
        {
            var localOffset = DateTimeOffset.Now.Offset;
            var txs = new List<LoyaltyTransaction>
            {
                new LoyaltyTransaction
                {
                    TxType = "OrderEarn",
                    OrderTotal = 25,
                    ScannedAt = new DateTimeOffset(2026, 12, 20, 16, 20, 0, localOffset)
                },
                new LoyaltyTransaction
                {
                    TxType = "OrderEarn",
                    OrderTotal = 35,
                    ScannedAt = new DateTimeOffset(2026, 12, 21, 16, 24, 0, localOffset)
                }
            };

            var analytics = DoubleShoter.Services.LoyaltyService.AnalyzeCustomerProfile(txs);
            Assert.DoesNotContain("12 ظ - 5 م", analytics.PeakAttendancePeriod);
            Assert.DoesNotContain("5 م - 10 م", analytics.PeakAttendancePeriod);
            Assert.Matches(@"\d{1,2}:\d{2}\s*[صم]", analytics.PeakAttendancePeriod);
        }

        [Fact]
        public void PrinterHelper_PrepareLogoForThermalPrint_ConvertsDarkBurgundyLogoToBlackOnWhite()
        {
            const int w = 64, h = 64;
            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = y * stride + x * 4;
                    bool isEmblem = x >= 20 && x <= 44 && y >= 20 && y <= 44;
                    if (isEmblem)
                    {
                        // Cream #F7EAD7 (BGR)
                        pixels[idx] = 0xD7;
                        pixels[idx + 1] = 0xEA;
                        pixels[idx + 2] = 0xF7;
                        pixels[idx + 3] = 0xFF;
                    }
                    else
                    {
                        // Dark burgundy #4A0E17 (BGR)
                        pixels[idx] = 0x17;
                        pixels[idx + 1] = 0x0E;
                        pixels[idx + 2] = 0x4A;
                        pixels[idx + 3] = 0xFF;
                    }
                }
            }

            var src = System.Windows.Media.Imaging.BitmapSource.Create(
                w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, stride);

            var prepared = DoubleShoter.Helpers.PrinterHelper.PrepareLogoForThermalPrint(src);
            Assert.NotNull(prepared);

            byte[] outPixels = new byte[stride * h];
            prepared!.CopyPixels(outPixels, stride, 0);

            // Corner (dark burgundy background) MUST become pure white (>= 245)
            Assert.True(outPixels[0] >= 245 && outPixels[1] >= 245 && outPixels[2] >= 245,
                $"Expected white corner, got B={outPixels[0]} G={outPixels[1]} R={outPixels[2]}");

            // Center (cream ROMA emblem) MUST become pure black (<= 20)
            int cIdx = 32 * stride + 32 * 4;
            Assert.True(outPixels[cIdx] <= 20 && outPixels[cIdx + 1] <= 20 && outPixels[cIdx + 2] <= 20,
                $"Expected black emblem, got B={outPixels[cIdx]} G={outPixels[cIdx + 1]} R={outPixels[cIdx + 2]}");
        }

        [Fact]
        public void PrinterHelper_BuildReceiptVisual_RespectsReceiptNotesFontSize()
        {
            Exception? staEx = null;
            int prevSize = DoubleShoter.Helpers.SettingsHelper.Current.ReceiptNotesFontSize;
            var t = new System.Threading.Thread(() =>
            {
                try
                {
                    DoubleShoter.Helpers.SettingsHelper.Current.ReceiptNotesFontSize = 24;
                    var items = new List<DoubleShoter.ViewModels.POSOrderItem>
                    {
                        new DoubleShoter.ViewModels.POSOrderItem
                        {
                            ProductId = 1,
                            NameAr = "لاتيه",
                            BasePrice = 12,
                            Quantity = 1,
                            Note = "بدون سكر نهائياً"
                        }
                    };
                    var visual = DoubleShoter.Helpers.PrinterHelper.BuildReceiptVisual(
                        5, 101, "أحمد", items, 12, 0, "تجهيز سريع للضيوف");

                    var textBlocks = new List<System.Windows.Controls.TextBlock>();
                    void Walk(System.Windows.DependencyObject obj)
                    {
                        if (obj is System.Windows.Controls.TextBlock tb) textBlocks.Add(tb);
                        if (obj is System.Windows.Controls.Border b && b.Child != null) Walk(b.Child);
                        else if (obj is System.Windows.Controls.Panel p)
                        {
                            foreach (System.Windows.UIElement child in p.Children) Walk(child);
                        }
                    }
                    Walk(visual);

                    var itemNote = textBlocks.FirstOrDefault(tb => tb.Text.Contains("بدون سكر نهائياً"));
                    var orderNote = textBlocks.FirstOrDefault(tb => tb.Text.Contains("تجهيز سريع للضيوف"));
                    Assert.NotNull(itemNote);
                    Assert.NotNull(orderNote);
                    Assert.Equal(24, itemNote!.FontSize);
                    Assert.Equal(24, orderNote!.FontSize);
                }
                catch (Exception ex) { staEx = ex; }
                finally
                {
                    DoubleShoter.Helpers.SettingsHelper.Current.ReceiptNotesFontSize = prevSize;
                }
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
            t.Join();
            if (staEx != null) throw new Exception("STA visual test failed", staEx);
        }

        [Fact]
        public void LoyaltySettings_WalletConversionModeDefaultsToInstant_AndLoyaltyViewExposesNotificationDelete()
        {
            var settings = new LoyaltySettings();
            Assert.Equal("Instant", settings.WalletConversionMode);

            string? dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "DoubleShoter.csproj")))
            {
                dir = Directory.GetParent(dir)?.FullName;
            }
            Assert.NotNull(dir);

            string loyaltyXaml = File.ReadAllText(Path.Combine(dir!, "Views", "LoyaltyView.xaml"));
            Assert.Contains("DeleteNotificationCommand", loyaltyXaml, StringComparison.Ordinal);
            Assert.Contains("ClearAllNotificationsCommand", loyaltyXaml, StringComparison.Ordinal);
            Assert.Contains("SettingWalletConversionMode", loyaltyXaml, StringComparison.Ordinal);
        }

        [Fact]
        public void SplitBillDialog_CalculateItemSplitFinancials_SupportsWalletPartialAndFullDeduction()
        {
            var att = new OrderLoyaltyAttachment
            {
                Customer = new LoyaltyCustomer { Id = 42, FullName = "زيد", WalletBalance = 22.50 }
            };

            // Partial deduction: split subtotal 15 < wallet 22.50 => pays 0, spends 15 (7.50 remains!)
            var partial = DoubleShoter.Views.SplitBillDialog.CalculateItemSplitFinancials(
                15.00, 40.00, 40.00, 0, att, null, Array.Empty<OrderLoyaltyAttachment>(), false, useSplitWallet: true);
            Assert.Equal(15.00, partial.PaidDiscount);
            Assert.Equal(0.00, partial.PaidTotal);
            Assert.Equal(15.00, partial.WalletSpent);

            // Full deduction: split subtotal 35 > wallet 22.50 => pays 12.50, spends 22.50
            var full = DoubleShoter.Views.SplitBillDialog.CalculateItemSplitFinancials(
                35.00, 40.00, 40.00, 0, att, null, Array.Empty<OrderLoyaltyAttachment>(), false, useSplitWallet: true);
            Assert.Equal(22.50, full.PaidDiscount);
            Assert.Equal(12.50, full.PaidTotal);
            Assert.Equal(22.50, full.WalletSpent);

            // Disabled wallet checkbox => spends 0
            var off = DoubleShoter.Views.SplitBillDialog.CalculateItemSplitFinancials(
                35.00, 40.00, 40.00, 0, att, null, Array.Empty<OrderLoyaltyAttachment>(), false, useSplitWallet: false);
            Assert.Equal(0.00, off.WalletSpent);
            Assert.Equal(35.00, off.PaidTotal);
        }

        [Fact]
        public void LoyaltySettings_WelcomeRewardDefaultsToDisabled_AndEdgeApiIsOptIn()
        {
            var settings = new LoyaltySettings();
            Assert.False(settings.WelcomeRewardEnabled);

            string? dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "DoubleShoter.csproj")))
            {
                dir = Directory.GetParent(dir)?.FullName;
            }
            Assert.NotNull(dir);

            string posApiTs = File.ReadAllText(Path.Combine(dir!, "supabase", "functions", "roma-pos-api", "index.ts"));
            Assert.Contains("welcome_reward_enabled: s.welcome_reward_enabled === true", posApiTs, StringComparison.Ordinal);
            Assert.DoesNotContain("welcome_reward_enabled: s.welcome_reward_enabled !== false", posApiTs, StringComparison.Ordinal);

            string pushApiTs = File.ReadAllText(Path.Combine(dir!, "supabase", "functions", "send-roma-push", "index.ts"));
            Assert.Contains("badge: \"/badge.png\"", pushApiTs, StringComparison.Ordinal);
        }

        [Fact]
        public void LoyaltyCustomer_HandlesNullPhoneSafely_AndPosApiCoalescesNullPhone()
        {
            var customer = new LoyaltyCustomer { Phone = null!, Email = null! };
            Assert.Equal(string.Empty, customer.Phone);
            Assert.Equal(string.Empty, customer.Email);

            string? dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "DoubleShoter.csproj")))
            {
                dir = Directory.GetParent(dir)?.FullName;
            }
            Assert.NotNull(dir);

            string posApiTs = File.ReadAllText(Path.Combine(dir!, "supabase", "functions", "roma-pos-api", "index.ts"));
            Assert.Contains("sanitizeCustomerRow", posApiTs, StringComparison.Ordinal);
            Assert.Contains("auth_user_id", posApiTs, StringComparison.Ordinal);
            Assert.Contains("email.ilike", posApiTs, StringComparison.Ordinal);
        }

        [Fact]
        public void MenuCatalog_HasNoRomaBubble_AndAppliesDrinkRedeemFormula()
        {
            string? dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "DoubleShoter.csproj")))
            {
                dir = Directory.GetParent(dir)?.FullName;
            }
            Assert.NotNull(dir);

            string json = File.ReadAllText(Path.Combine(dir!, "roma_menu.json"));
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var cats = root.GetProperty("categories").EnumerateArray().ToList();
            var prods = root.GetProperty("products").EnumerateArray().ToList();

            Assert.Equal(13, cats.Count);
            Assert.Equal(176, prods.Count);
            Assert.DoesNotContain(cats, c => c.GetProperty("id").GetInt32() == 2 || (c.GetProperty("nameAr").GetString() ?? "").Contains("روما بوبل"));
            Assert.DoesNotContain(prods, p => p.GetProperty("categoryId").GetInt32() == 2 || (p.GetProperty("nameAr").GetString() ?? "").StartsWith("بوبل "));

            var drinkCats = new HashSet<int> { 1, 3, 4, 5, 6, 7, 13 };
            var drinks = prods.Where(p => drinkCats.Contains(p.GetProperty("categoryId").GetInt32())).ToList();
            Assert.Equal(107, drinks.Count);
            foreach (var d in drinks)
            {
                double price = d.GetProperty("price").GetDouble();
                int rp = d.GetProperty("redeemPoints").GetInt32();
                Assert.Equal((int)Math.Round(price * 10.0), rp);
            }
        }

        [Fact]
        public void CustomerMenuService_ParseJsonSettingBool_HandlesBoolStringNumberAndNull()
        {
            Assert.True(DoubleShoter.Services.CustomerMenuService.ParseJsonSettingBool(JsonDocument.Parse("true").RootElement, false));
            Assert.False(DoubleShoter.Services.CustomerMenuService.ParseJsonSettingBool(JsonDocument.Parse("false").RootElement, true));
            Assert.True(DoubleShoter.Services.CustomerMenuService.ParseJsonSettingBool(JsonDocument.Parse("\"true\"").RootElement, false));
            Assert.False(DoubleShoter.Services.CustomerMenuService.ParseJsonSettingBool(JsonDocument.Parse("\"false\"").RootElement, true));
            Assert.False(DoubleShoter.Services.CustomerMenuService.ParseJsonSettingBool(JsonDocument.Parse("\"0\"").RootElement, true));
            Assert.True(DoubleShoter.Services.CustomerMenuService.ParseJsonSettingBool(JsonDocument.Parse("\"1\"").RootElement, false));
            Assert.True(DoubleShoter.Services.CustomerMenuService.ParseJsonSettingBool(JsonDocument.Parse("1").RootElement, false));
            Assert.False(DoubleShoter.Services.CustomerMenuService.ParseJsonSettingBool(JsonDocument.Parse("0").RootElement, true));
            Assert.True(DoubleShoter.Services.CustomerMenuService.ParseJsonSettingBool(JsonDocument.Parse("null").RootElement, true));
            Assert.False(DoubleShoter.Services.CustomerMenuService.ParseJsonSettingBool(JsonDocument.Parse("null").RootElement, false));
        }

        [Fact]
        public void LoyaltyCustomer_ContactDisplayProperties_HandleGoogleEmailAndPhoneCombinations()
        {
            var googleOnly = new DoubleShoter.Models.LoyaltyCustomer
            {
                CardCode = "RM-156104",
                FullName = "Zaid Drg",
                Phone = "",
                Email = "zaiddraghm@gmail.com"
            };
            Assert.False(googleOnly.HasPhone);
            Assert.True(googleOnly.HasEmail);
            Assert.Equal("zaiddraghm@gmail.com", googleOnly.EmailDisplay);
            Assert.Equal("zaiddraghm@gmail.com", googleOnly.PrimaryContactDisplay);
            Assert.Equal("البريد (Google): zaiddraghm@gmail.com", googleOnly.HeaderContactDisplay);

            var both = new DoubleShoter.Models.LoyaltyCustomer
            {
                CardCode = "RM-911306",
                FullName = "zaid daraghmeh",
                Phone = "0598776026",
                Email = "zaidbashardaraghmeh@gmail.com"
            };
            Assert.True(both.HasPhone);
            Assert.True(both.HasEmail);
            Assert.Equal("0598776026", both.PrimaryContactDisplay);
            Assert.Equal("الجوال: 0598776026  •  البريد: zaidbashardaraghmeh@gmail.com", both.HeaderContactDisplay);

            var phoneOnly = new DoubleShoter.Models.LoyaltyCustomer
            {
                CardCode = "RM-222333",
                Phone = "0599111222",
                Email = ""
            };
            Assert.True(phoneOnly.HasPhone);
            Assert.False(phoneOnly.HasEmail);
            Assert.Equal("غير مرتبط", phoneOnly.EmailDisplay);
            Assert.Equal("0599111222", phoneOnly.PrimaryContactDisplay);
            Assert.Equal("الجوال: 0599111222", phoneOnly.HeaderContactDisplay);

            var neither = new DoubleShoter.Models.LoyaltyCustomer
            {
                CardCode = "RM-100200",
                Phone = "",
                Email = ""
            };
            Assert.Equal("RM-100200", neither.PrimaryContactDisplay);
            Assert.Equal("البطاقة: RM-100200", neither.HeaderContactDisplay);
        }

        [Fact]
        public void LoyaltyView_FixesDarkSubTabContrast_AndDisplaysGoogleEmail()
        {
            string? dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "DoubleShoter.csproj")))
            {
                dir = Directory.GetParent(dir)?.FullName;
            }
            Assert.NotNull(dir);

            string xaml = File.ReadAllText(Path.Combine(dir!, "Views", "LoyaltyView.xaml"));
            Assert.Contains("HeaderContactDisplay", xaml, StringComparison.Ordinal);
            Assert.Contains("{Binding Email}", xaml, StringComparison.Ordinal);
            Assert.Contains("EmailDisplay", xaml, StringComparison.Ordinal);

            int subTabStart = xaml.IndexOf("x:Key=\"SubTabBtnStyle\"", StringComparison.Ordinal);
            int vipPillStart = xaml.IndexOf("x:Key=\"VipPresetPillStyle\"", StringComparison.Ordinal);
            int inputStart = xaml.IndexOf("x:Key=\"LoyaltyInputStyle\"", StringComparison.Ordinal);
            Assert.True(subTabStart > 0 && vipPillStart > subTabStart && inputStart > vipPillStart);

            string subTabStyle = xaml.Substring(subTabStart, vipPillStart - subTabStart);
            string vipPillStyle = xaml.Substring(vipPillStart, inputStart - vipPillStart);

            Assert.Contains("RelativeSource={RelativeSource AncestorType=Button}", subTabStyle, StringComparison.Ordinal);
            Assert.Contains("RelativeSource={RelativeSource AncestorType=Button}", vipPillStyle, StringComparison.Ordinal);
        }
    }
}
