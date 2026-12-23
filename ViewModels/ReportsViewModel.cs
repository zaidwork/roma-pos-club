using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DoubleShoter.DataAccess;
using DoubleShoter.Models;
using DoubleShoter.Helpers;
using DoubleShoter.Views;
using Microsoft.Win32;
using System.Windows;

namespace DoubleShoter.ViewModels
{
    public partial class ReportsViewModel : ObservableObject
    {
        private readonly MainViewModel _mainViewModel;

        [ObservableProperty] private DateTime _fromDate = DateTime.Now.AddDays(-7);
        [ObservableProperty] private DateTime _toDate = DateTime.Now;

        [ObservableProperty] private double _totalSales = 0;
        [ObservableProperty] private double _cashSales = 0;
        [ObservableProperty] private double _cardSales = 0;
        [ObservableProperty] private double _debtSales = 0;
        [ObservableProperty] private double _totalDiscounts = 0;
        [ObservableProperty] private int _totalOrdersCount = 0;

        [ObservableProperty] private double _cashPercentage = 0;
        [ObservableProperty] private double _cardPercentage = 0;
        [ObservableProperty] private double _debtPercentage = 0;

        [ObservableProperty] private ObservableCollection<ItemSaleSummary> _itemSales = new();
        [ObservableProperty] private ObservableCollection<ChartBarItem> _chartItems = new();
        [ObservableProperty] private ObservableCollection<ShiftReportRow> _shiftReports = new();
        [ObservableProperty] private ObservableCollection<CashierShiftGroup> _cashierGroups = new();
        [ObservableProperty] private CashierShiftGroup? _selectedCashierGroup = null;

        [ObservableProperty] private double _cashierRating = 5.0;
        [ObservableProperty] private string _cashierEvaluationNotes = string.Empty;

        [ObservableProperty] private ObservableCollection<HourlySalesSummary> _hourlySales = new();
        [ObservableProperty] private ObservableCollection<DailySalesSummary> _dailySales = new();
        [ObservableProperty] private ObservableCollection<AuditLog> _allAuditLogs = new();
        [ObservableProperty] private ObservableCollection<AuditLog> _filteredAuditLogs = new();
        [ObservableProperty] private string _auditSearchQuery = string.Empty;
        [ObservableProperty] private ObservableCollection<AuditUserGroup> _auditUsers = new();
        [ObservableProperty] private AuditUserGroup? _selectedAuditUser = null;

        public ReportsViewModel(MainViewModel mainViewModel)
        {
            _mainViewModel = mainViewModel;
            _ = RefreshReport();
        }

        public System.Threading.Tasks.Task RefreshFromCloudAsync() => RefreshReport();

        [RelayCommand]
        private async System.Threading.Tasks.Task RefreshReport()
        {
            try
            {
            var from = FromDate;
            var to = ToDate;
            var data = await System.Threading.Tasks.Task.Run(() =>
            {
                var ords = DatabaseHelper.GetCompletedOrders(from, to);
                var shfs = DatabaseHelper.GetShiftReports(from, to);
                var lgs = DatabaseHelper.GetAuditLogs(from, to);
                var usrs = DatabaseHelper.GetUsers();
                return (ords, shfs, lgs, usrs);
            });

            var orders = data.ords;
            var shifts = data.shfs;
            var logs = data.lgs;
            var allUsers = data.usrs;

            ShiftReports = new ObservableCollection<ShiftReportRow>(shifts);

            // Group shifts by cashier ID
            var groups = shifts.GroupBy(s => s.CashierId)
                .Select(g => {
                    var cashierId = g.Key;
                    var cashierShifts = g.ToList();
                    var firstShift = cashierShifts.First();
                    var name = firstShift.CashierName;
                    var active = cashierShifts.FirstOrDefault(s => s.Status == "Open");
                    var isDeleted = name.Contains("موظف محذوف");
                    
                    var userDb = allUsers.FirstOrDefault(u => u.Id == cashierId);
                    double rating = userDb?.Rating ?? 5.0;
                    string notes = userDb?.EvaluationNotes ?? string.Empty;
                    
                    return new CashierShiftGroup
                    {
                        CashierId = cashierId,
                        CashierName = name,
                        IsDeleted = isDeleted,
                        ActiveShift = active,
                        Shifts = cashierShifts,
                        Rating = rating,
                        EvaluationNotes = notes
                    };
                })
                .OrderBy(g => g.IsDeleted) // Active users first
                .ThenBy(g => g.CashierName)
                .ToList();

            int? prevSelectedId = SelectedCashierGroup?.CashierId;

            CashierGroups = new ObservableCollection<CashierShiftGroup>(groups);

            // Restore selection or auto-select first one
            if (prevSelectedId.HasValue)
            {
                SelectedCashierGroup = CashierGroups.FirstOrDefault(g => g.CashierId == prevSelectedId.Value);
            }
            if (SelectedCashierGroup == null && CashierGroups.Count > 0)
            {
                SelectedCashierGroup = CashierGroups[0];
            }

            TotalOrdersCount = orders.Count;
            TotalSales = orders.Sum(o => o.Total);
            TotalDiscounts = orders.Sum(o => o.Discount);
            CashSales = orders.Where(o => o.PaymentMethod == "Cash").Sum(o => o.Total);
            CardSales = orders.Where(o => o.PaymentMethod == "Card").Sum(o => o.Total);
            DebtSales = orders.Where(o => o.PaymentMethod == "Debt").Sum(o => o.Total);

            if (TotalSales > 0)
            {
                CashPercentage = (CashSales / TotalSales) * 100;
                CardPercentage = (CardSales / TotalSales) * 100;
                DebtPercentage = (DebtSales / TotalSales) * 100;
            }
            else
            {
                CashPercentage = 0;
                CardPercentage = 0;
                DebtPercentage = 0;
            }

            // Calculate Itemized Sales (skip virtual partial-payment credit rows where ProductId <= 0)
            var itemMap = new Dictionary<int, ItemSaleSummary>();
            foreach (var order in orders)
            {
                var items = JsonSerializer.Deserialize<List<OrderItem>>(order.ItemsJson) ?? new List<OrderItem>();
                foreach (var item in items)
                {
                    if (item.ProductId <= 0) continue;
                    if (itemMap.TryGetValue(item.ProductId, out var summary))
                    {
                        summary.QuantitySold += item.Quantity;
                        summary.TotalRevenue += item.Price * item.Quantity;
                    }
                    else
                    {
                        itemMap[item.ProductId] = new ItemSaleSummary
                        {
                            ProductId = item.ProductId,
                            ProductNameAr = item.NameAr,
                            QuantitySold = item.Quantity,
                            TotalRevenue = item.Price * item.Quantity
                        };
                    }
                }
            }

            ItemSales = new ObservableCollection<ItemSaleSummary>(itemMap.Values.OrderByDescending(x => x.TotalRevenue).Take(10));

            // Generate Chart Data: top 5 items
            ChartItems.Clear();
            double maxRevenue = ItemSales.Count > 0 ? ItemSales.Max(x => x.TotalRevenue) : 0;
            var topItems = ItemSales.Take(5).ToList();

            foreach (var item in topItems)
            {
                double pct = maxRevenue > 0 ? (item.TotalRevenue / maxRevenue) * 100 : 0;
                ChartItems.Add(new ChartBarItem
                {
                    Label = item.ProductNameAr,
                    Value = item.TotalRevenue,
                    Percentage = pct,
                    DisplayValue = $"{item.TotalRevenue:F1} ₪"
                });
            }

            // 1. Hourly Sales (Peak Hours)
            var hourlyData = new Dictionary<int, HourlySalesSummary>();
            for (int h = 0; h < 24; h++)
            {
                string label = h == 0 ? "12 AM" : h == 12 ? "12 PM" : h > 12 ? $"{h - 12} PM" : $"{h} AM";
                hourlyData[h] = new HourlySalesSummary
                {
                    Hour = h,
                    HourLabel = label,
                    OrdersCount = 0,
                    TotalRevenue = 0
                };
            }

            foreach (var order in orders)
            {
                var effectiveTime = order.CompletedAt ?? order.CreatedAt;
                int hour = effectiveTime.Hour;
                if (hourlyData.TryGetValue(hour, out var summary))
                {
                    summary.OrdersCount++;
                    summary.TotalRevenue += order.Total;
                }
            }

            double maxHourRevenue = hourlyData.Values.Count > 0 ? hourlyData.Values.Max(x => x.TotalRevenue) : 0;
            foreach (var item in hourlyData.Values)
            {
                item.Percentage = maxHourRevenue > 0 ? (item.TotalRevenue / maxHourRevenue) * 100 : 0;
            }

            var activeHourly = hourlyData.Values
                .Where(x => x.Hour >= 8 || x.TotalRevenue > 0)
                .OrderBy(x => x.Hour)
                .ToList();

            HourlySales = new ObservableCollection<HourlySalesSummary>(activeHourly);

            // 2. Daily Sales (Sales Trend)
            var dailyData = new Dictionary<DateTime, DailySalesSummary>();
            for (var d = FromDate.Date; d <= ToDate.Date; d = d.AddDays(1))
            {
                dailyData[d] = new DailySalesSummary
                {
                    Date = d,
                    DateLabel = d.ToString("MM/dd"),
                    TotalSales = 0
                };
            }

            foreach (var order in orders)
            {
                var date = (order.CompletedAt ?? order.CreatedAt).Date;
                if (dailyData.TryGetValue(date, out var summary))
                {
                    summary.TotalSales += order.Total;
                }
            }

            double maxDailyRevenue = dailyData.Values.Count > 0 ? dailyData.Values.Max(x => x.TotalSales) : 0;
            foreach (var item in dailyData.Values)
            {
                item.Percentage = maxDailyRevenue > 0 ? (item.TotalSales / maxDailyRevenue) * 100 : 0;
            }

            DailySales = new ObservableCollection<DailySalesSummary>(dailyData.Values.OrderBy(x => x.Date));

            // 3. Audit Logs
            AllAuditLogs = new ObservableCollection<AuditLog>(logs);

            var usersList = new List<AuditUserGroup>();
            usersList.Add(new AuditUserGroup
            {
                UserId = null,
                Username = "كافة الموظفين",
                Role = "",
                LogsCount = logs.Count
            });

            var groupedLogs = logs.GroupBy(l => new { l.UserId, l.Username })
                .Select(g => {
                    var userDb = allUsers.FirstOrDefault(u => u.Id == g.Key.UserId);
                    string role = userDb?.Role ?? (g.Key.Username == "طارق" || g.Key.Username == "Admin" ? "Admin" : "Cashier");
                    return new AuditUserGroup
                    {
                        UserId = g.Key.UserId,
                        Username = g.Key.Username,
                        Role = role,
                        LogsCount = g.Count()
                    };
                })
                .OrderBy(u => u.Role == "Admin" ? 0 : 1)
                .ThenBy(u => u.Username)
                .ToList();

            usersList.AddRange(groupedLogs);

            int? prevSelectedUserId = SelectedAuditUser?.UserId;
            AuditUsers = new ObservableCollection<AuditUserGroup>(usersList);

            if (prevSelectedUserId.HasValue)
            {
                SelectedAuditUser = AuditUsers.FirstOrDefault(u => u.UserId == prevSelectedUserId.Value);
            }
            if (SelectedAuditUser == null && AuditUsers.Count > 0)
            {
                SelectedAuditUser = AuditUsers[0];
            }

            FilterAuditLogs();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"حدث خطأ أثناء تحميل التقارير: {ex.Message}", "خطأ في التقارير", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        partial void OnAuditSearchQueryChanged(string value)
        {
            FilterAuditLogs();
        }

        partial void OnSelectedAuditUserChanged(AuditUserGroup? value)
        {
            FilterAuditLogs();
        }

        private void FilterAuditLogs()
        {
            IEnumerable<AuditLog> queryLogs = AllAuditLogs;

            if (SelectedAuditUser != null && SelectedAuditUser.UserId.HasValue)
            {
                queryLogs = queryLogs.Where(x => x.UserId == SelectedAuditUser.UserId.Value);
            }

            if (!string.IsNullOrWhiteSpace(AuditSearchQuery))
            {
                var query = AuditSearchQuery.Trim();
                queryLogs = queryLogs.Where(x => 
                    x.Username.Contains(query, StringComparison.OrdinalIgnoreCase) || 
                    x.Action.Contains(query, StringComparison.OrdinalIgnoreCase) || 
                    x.Details.Contains(query, StringComparison.OrdinalIgnoreCase)
                );
            }

            FilteredAuditLogs = new ObservableCollection<AuditLog>(queryLogs);
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task DeleteShift(ShiftReportRow? shift)
        {
            if (shift == null) return;

            var result = MessageBox.Show($"هل أنت متأكد من حذف الوردية رقم {shift.Id} بشكل كامل؟ سيتم حذف جميع المصاريف المقترنة بها أيضاً ولن يؤثر ذلك على فواتير المبيعات العامة.", "تأكيد حذف الوردية", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            if (result != MessageBoxResult.Yes) return;

            try
            {
                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.DeleteShift(shift.Id));
                await RefreshReport();
                MessageBox.Show("تم حذف الوردية بنجاح.", "نجاح", MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء حذف الوردية: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task DeleteAllShiftsForCashier(CashierShiftGroup? group)
        {
            if (group == null) return;

            var result = MessageBox.Show($"هل أنت متأكد من حذف كافة السجلات والورديات الخاصة بـ '{group.CashierName}'؟ سيتم مسح {group.ShiftsCount} وردية مع مصاريفها تماماً من النظام.", "تأكيد حذف سجل الموظف بالكامل", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            if (result != MessageBoxResult.Yes) return;

            try
            {
                await System.Threading.Tasks.Task.Run(() =>
                {
                    foreach (var shift in group.Shifts)
                    {
                        DatabaseHelper.DeleteShift(shift.Id);
                    }
                });
                
                // Clear selection if it was this group
                if (SelectedCashierGroup?.CashierId == group.CashierId)
                {
                    SelectedCashierGroup = null;
                }
                
                await RefreshReport();
                MessageBox.Show("تم حذف كافة السجلات بنجاح.", "نجاح", MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء حذف السجلات: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
        }

        [RelayCommand]
        private void ExportSalesReport()
        {
            var activeWindow = System.Windows.Application.Current.Windows.OfType<System.Windows.Window>().FirstOrDefault(x => x.IsActive) 
                               ?? System.Windows.Application.Current.MainWindow;
            
            var format = ExportFormatDialog.Show(activeWindow);
            if (format == ExportFormat.None) return;

            var sfd = new SaveFileDialog();
            if (format == ExportFormat.Pdf)
            {
                sfd.Filter = "PDF Files (*.pdf)|*.pdf";
                sfd.DefaultExt = "pdf";
                sfd.FileName = $"تقرير_المبيعات_{FromDate:yyyyMMdd}_إلى_{ToDate:yyyyMMdd}.pdf";
            }
            else
            {
                sfd.Filter = "Excel Files (*.xls)|*.xls";
                sfd.DefaultExt = "xls";
                sfd.FileName = $"تقرير_المبيعات_{FromDate:yyyyMMdd}_إلى_{ToDate:yyyyMMdd}.xls";
            }

            if (sfd.ShowDialog(activeWindow) == true)
            {
                try
                {
                    if (format == ExportFormat.Pdf)
                    {
                        ReportExporter.ExportSalesReportPdf(
                            sfd.FileName,
                            FromDate,
                            ToDate,
                            TotalSales,
                            TotalDiscounts,
                            CashSales,
                            CardSales,
                            TotalOrdersCount,
                            ItemSales.ToList(),
                            ShiftReports.ToList()
                        );
                    }
                    else
                    {
                        ReportExporter.ExportSalesReportExcel(
                            sfd.FileName,
                            FromDate,
                            ToDate,
                            TotalSales,
                            TotalDiscounts,
                            CashSales,
                            CardSales,
                            TotalOrdersCount,
                            ItemSales.ToList(),
                            ShiftReports.ToList()
                        );
                    }

                    MessageBox.Show("تم تصدير تقرير المبيعات بنجاح!", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"حدث خطأ أثناء تصدير الملف: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        [RelayCommand]
        private void ExportInventoryReport()
        {
            var activeWindow = System.Windows.Application.Current.Windows.OfType<System.Windows.Window>().FirstOrDefault(x => x.IsActive) 
                               ?? System.Windows.Application.Current.MainWindow;

            var format = ExportFormatDialog.Show(activeWindow);
            if (format == ExportFormat.None) return;

            var sfd = new SaveFileDialog();
            if (format == ExportFormat.Pdf)
            {
                sfd.Filter = "PDF Files (*.pdf)|*.pdf";
                sfd.DefaultExt = "pdf";
                sfd.FileName = $"تقرير_جرد_المستودع_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
            }
            else
            {
                sfd.Filter = "Excel Files (*.xls)|*.xls";
                sfd.DefaultExt = "xls";
                sfd.FileName = $"تقرير_جرد_المستودع_{DateTime.Now:yyyyMMdd_HHmmss}.xls";
            }

            if (sfd.ShowDialog(activeWindow) == true)
            {
                try
                {
                    var inventoryItems = DatabaseHelper.GetInventory();
                    
                    if (format == ExportFormat.Pdf)
                    {
                        ReportExporter.ExportInventoryReportPdf(sfd.FileName, inventoryItems);
                    }
                    else
                    {
                        ReportExporter.ExportInventoryReportExcel(sfd.FileName, inventoryItems);
                    }

                    MessageBox.Show("تم تصدير تقرير جرد المستودع بنجاح!", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"حدث خطأ أثناء تصدير الملف: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        public bool IsCashierSelected => SelectedCashierGroup != null;

        partial void OnSelectedCashierGroupChanged(CashierShiftGroup? value)
        {
            OnPropertyChanged(nameof(IsCashierSelected));
            if (value != null)
            {
                CashierRating = value.Rating;
                CashierEvaluationNotes = value.EvaluationNotes;
            }
            else
            {
                CashierRating = 5.0;
                CashierEvaluationNotes = string.Empty;
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task SaveCashierEvaluation()
        {
            if (SelectedCashierGroup == null) return;
            if (SelectedCashierGroup.IsDeleted)
            {
                MessageBox.Show("لا يمكن تقييم موظف محذوف.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var cashierId = SelectedCashierGroup.CashierId;
            var rating = CashierRating;
            var notes = CashierEvaluationNotes;

            try
            {
                await System.Threading.Tasks.Task.Run(() => {
                    DatabaseHelper.UpdateUserEvaluation(cashierId, rating, notes);
                    DatabaseHelper.LogAction(_mainViewModel.CurrentUser?.Id ?? 0, _mainViewModel.CurrentUser?.Username ?? "System", "تقييم موظف", $"تم تعديل تقييم الموظف {SelectedCashierGroup.CashierName} إلى {rating:F1}/5 مع الملاحظات: {notes}");
                });

                // Update local group details
                SelectedCashierGroup.Rating = rating;
                SelectedCashierGroup.EvaluationNotes = notes;

                // Refresh to reload data and logs
                await RefreshReport();

                MessageBox.Show("تم حفظ تقييم الموظف بنجاح.", "نجاح", MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء حفظ التقييم: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
        }
    }

    public class ItemSaleSummary
    {
        public int ProductId { get; set; }
        public string ProductNameAr { get; set; } = string.Empty;
        public int QuantitySold { get; set; }
        public double TotalRevenue { get; set; }
    }

    public class ChartBarItem
    {
        public string Label { get; set; } = string.Empty;
        public double Value { get; set; }
        public double Percentage { get; set; } // 0 - 100 for visual bar height
        public string DisplayValue { get; set; } = string.Empty;
    }

    public class CashierShiftGroup
    {
        public int CashierId { get; set; }
        public string CashierName { get; set; } = string.Empty;
        public bool IsDeleted { get; set; }
        public ShiftReportRow? ActiveShift { get; set; }
        public List<ShiftReportRow> Shifts { get; set; } = new();
        public double Rating { get; set; } = 5.0;
        public string EvaluationNotes { get; set; } = string.Empty;
        public double TotalSales => Shifts.Sum(s => s.ShiftSales);
        public int ShiftsCount => Shifts.Count;
        public bool IsActive => ActiveShift != null;

        public string StatusDisplay => ActiveShift != null ? $"نشطة: {ActiveShift.StartingCash:F1} ₪" : "لا توجد وردية نشطة";
        public string HeaderIcon => IsDeleted ? "👤❌" : (ActiveShift != null ? "🟢" : "👤");
        public string HeaderIconKind => IsDeleted ? "AccountOff" : (ActiveShift != null ? "AccountCheck" : "Account");
        public string HeaderIconColor => IsDeleted ? "#D32F2F" : (ActiveShift != null ? "#2E7D32" : "#5D4037");
    }

    public class HourlySalesSummary
    {
        public int Hour { get; set; }
        public string HourLabel { get; set; } = string.Empty;
        public int OrdersCount { get; set; }
        public double TotalRevenue { get; set; }
        public double Percentage { get; set; } // 0 - 100 for height
    }

    public class DailySalesSummary
    {
        public DateTime Date { get; set; }
        public string DateLabel { get; set; } = string.Empty;
        public double TotalSales { get; set; }
        public double Percentage { get; set; } // 0 - 100 for height
    }

    public class AuditUserGroup
    {
        public int? UserId { get; set; }
        public string Username { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public int LogsCount { get; set; }
        public string HeaderIcon => UserId == null ? "👥" : (Role == "Admin" ? "👑" : "👤");
        public string HeaderIconKind => UserId == null ? "AccountMultiple" : (Role == "Admin" ? "Crown" : "Account");
        public string HeaderIconColor => UserId == null ? "#1976D2" : (Role == "Admin" ? "#FFA000" : "#5D4037");
        public string StatusDisplay => UserId == null ? $"إجمالي الحركات: {LogsCount}" : $"{(Role == "Admin" ? "مدير" : "كاشير")} • {LogsCount} حركة";
    }
}
