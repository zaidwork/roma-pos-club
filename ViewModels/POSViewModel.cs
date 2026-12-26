using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DoubleShoter.DataAccess;
using DoubleShoter.Models;
using DoubleShoter.Helpers;

namespace DoubleShoter.ViewModels
{
    public partial class POSViewModel : ObservableObject, IDisposable
    {
        private readonly MainViewModel _mainViewModel;
        private readonly System.Threading.SemaphoreSlim _posSemaphore = new(1, 1);
        private bool _isLoadingOrder = false;
        private int _selectTableGeneration = 0;
        private int _debtorLoadGeneration = 0;
        private System.Threading.CancellationTokenSource? _notesDebounceCts;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, System.Threading.CancellationTokenSource> _saveOrderCtsByTable = new();
        private bool _disposed = false;

        [ObservableProperty]
        private ObservableCollection<Table> _tables = new();

        [ObservableProperty]
        private string _selectedTableZone = "All"; // "All", "Upper", "Lower", "Outdoor"

        private List<Table> _allMasterTables = new();

        public int TotalTableCount => _allMasterTables.Count;
        public int UpperTableCount => _allMasterTables.Count(t => t.Number <= 20);
        public int LowerTableCount => _allMasterTables.Count(t => t.Number >= 21 && t.Number <= 25);
        public int OutdoorTableCount => _allMasterTables.Count(t => t.Number >= 26);

        [RelayCommand]
        public void FilterTablesByZone(string zone)
        {
            SelectedTableZone = zone;
            ApplyTableFilter();
        }

        public void SetMasterTables(List<Table> tables)
        {
            _allMasterTables = tables;
            OnPropertyChanged(nameof(TotalTableCount));
            OnPropertyChanged(nameof(UpperTableCount));
            OnPropertyChanged(nameof(LowerTableCount));
            OnPropertyChanged(nameof(OutdoorTableCount));
            ApplyTableFilter();
        }

        private void ApplyTableFilter()
        {
            var filtered = SelectedTableZone switch
            {
                "Upper" => _allMasterTables.Where(t => t.Number <= 20),
                "Lower" => _allMasterTables.Where(t => t.Number >= 21 && t.Number <= 25),
                "Outdoor" => _allMasterTables.Where(t => t.Number >= 26),
                _ => _allMasterTables
            };

            Tables.Clear();
            foreach (var t in filtered)
            {
                Tables.Add(t);
            }
        }

        private bool IsTableInSelectedZone(Table table)
        {
            return SelectedTableZone switch
            {
                "Upper" => table.Number <= 20,
                "Lower" => table.Number >= 21 && table.Number <= 25,
                "Outdoor" => table.Number >= 26,
                _ => true
            };
        }

        [ObservableProperty]
        private ObservableCollection<Category> _categories = new();

        [ObservableProperty]
        private ObservableCollection<Product> _allProducts = new();

        [ObservableProperty]
        private ObservableCollection<Product> _filteredProducts = new();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CurrentOrderDisplayTitle))]
        [NotifyPropertyChangedFor(nameof(CurrentOrderBadgeText))]
        [NotifyPropertyChangedFor(nameof(CanTransferOrMerge))]
        [NotifyPropertyChangedFor(nameof(IsTakeawayActive))]
        private Table? _selectedTable = null;

        [ObservableProperty]
        private Category? _selectedCategory = null;

        [ObservableProperty]
        private ObservableCollection<POSOrderItem> _activeOrderItems = new();

        [ObservableProperty]
        private double _activeOrderTotal = 0;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CurrentOrderDisplayTitle))]
        [NotifyPropertyChangedFor(nameof(CanTransferOrMerge))]
        private Order? _activeOrder = null;

        [ObservableProperty]
        private ObservableCollection<Order> _activeTakeawayOrders = new();

        public string CurrentOrderDisplayTitle => SelectedTable == null ? "الطلب الحالي" : (SelectedTable.IsTakeaway ? $"الطلب الحالي - 📦 سفري (طلب #{ActiveOrder?.Id})" : $"الطلب الحالي - طاولة {SelectedTable.Number}");
        public string CurrentOrderBadgeText => SelectedTable == null ? "" : (SelectedTable.IsTakeaway ? "📦 سفري (Takeaway)" : (SelectedTable.Status == "Free" ? "طاولة فارغة" : "مشغولة (تعديل)"));
        public bool CanTransferOrMerge => SelectedTable != null && !SelectedTable.IsTakeaway && SelectedTable.Status == "Occupied" && ActiveOrder != null;
        public bool IsTakeawayActive => SelectedTable != null && SelectedTable.IsTakeaway;

        [ObservableProperty]
        private bool _isOrderSidebarVisible = false;

        [ObservableProperty]
        private string _searchQuery = string.Empty;

        [ObservableProperty]
        private int _selectedPOSModeIndex = 0;

        [ObservableProperty]
        private ObservableCollection<Order> _recentOrders = new();

        [ObservableProperty]
        private ObservableCollection<Order> _filteredRecentOrders = new();

        [ObservableProperty]
        private string _historySearchQuery = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsDiscountApplied))]
        [NotifyPropertyChangedFor(nameof(ActiveOrderSubtotal))]
        private double _activeOrderDiscount = 0;

        [ObservableProperty]
        private string _activeOrderNotes = string.Empty;

        partial void OnActiveOrderNotesChanged(string value)
        {
            if (_isLoadingOrder || ActiveOrder == null || ActiveOrder.Notes == value) return;

            _notesDebounceCts?.Cancel();
            _notesDebounceCts?.Dispose();
            var cts = new System.Threading.CancellationTokenSource();
            _notesDebounceCts = cts;
            var token = cts.Token;

            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(350, token);
                    if (token.IsCancellationRequested) return;
                    var disp = Application.Current?.Dispatcher;
                    if (disp != null)
                    {
                        await disp.InvokeAsync(async () =>
                        {
                            if (!token.IsCancellationRequested && ActiveOrder != null)
                            {
                                await _posSemaphore.WaitAsync();
                                try
                                {
                                    await SaveActiveOrder();
                                }
                                finally
                                {
                                    _posSemaphore.Release();
                                }
                            }
                        }).Task.Unwrap();
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error saving order notes: {ex.Message}");
                }
            });
        }

        public bool IsDiscountApplied => ActiveOrderDiscount > 0.01;

        public double ActiveOrderSubtotal => ActiveOrderItems.Sum(item => item.Price);

        // Modifiers Modal State
        [ObservableProperty]
        private bool _isModifiersModalOpen = false;

        [ObservableProperty]
        private POSOrderItem? _itemBeingModified = null;

        [ObservableProperty]
        private ObservableCollection<ModifierOption> _availableModifiers = new();

        [ObservableProperty]
        private string _debtorSearchQuery = string.Empty;

        [ObservableProperty]
        private string _newDebtorName = string.Empty;

        [ObservableProperty]
        private string _newDebtorPhone = string.Empty;

        [ObservableProperty]
        private ObservableCollection<Debtor> _debtors = new();

        [ObservableProperty]
        private ObservableCollection<Debtor> _filteredDebtors = new();

        [ObservableProperty]
        private Debtor? _selectedDebtor = null;

        [ObservableProperty]
        private ObservableCollection<Debt> _selectedDebtorDebts = new();

        [ObservableProperty]
        private ObservableCollection<DebtPayment> _selectedDebtorPayments = new();

        [ObservableProperty]
        private bool _isCloudConnected = false;

        [ObservableProperty]
        private string _cloudConnectionTooltip = "السحابة: جاري الاتصال...";

        public static POSViewModel? ActiveInstance { get; private set; }
        public System.Threading.Tasks.Task InitialLoadTask { get; }

        public POSViewModel(MainViewModel mainViewModel)
        {
            ActiveInstance = this;
            _mainViewModel = mainViewModel;
            _isCloudConnected = DoubleShoter.Services.SupabaseSyncService.Instance.IsConnected;
            _cloudConnectionTooltip = _isCloudConnected ? "السحابة متصلة لحظياً (مزامنة الأجهزة + ROMA Club)" : "السحابة غير متصلة (العمل مستمر محلياً)";
            DoubleShoter.Services.SupabaseSyncService.Instance.ConnectionStatusChanged += OnCloudConnectionChanged;
            InitialLoadTask = LoadData();
        }

        private void OnCloudConnectionChanged(bool connected)
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                IsCloudConnected = connected;
                CloudConnectionTooltip = connected ? "السحابة متصلة لحظياً (مزامنة الأجهزة + ROMA Club)" : "السحابة غير متصلة (العمل مستمر محلياً)";
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                DoubleShoter.Services.SupabaseSyncService.Instance.ConnectionStatusChanged -= OnCloudConnectionChanged;
                if (ReferenceEquals(ActiveInstance, this))
                {
                    ActiveInstance = null;
                }
                _notesDebounceCts?.Cancel();
                _notesDebounceCts?.Dispose();
                _notesDebounceCts = null;
                foreach (var kv in _saveOrderCtsByTable)
                {
                    try { kv.Value.Cancel(); kv.Value.Dispose(); } catch { }
                }
                _saveOrderCtsByTable.Clear();
            }
            catch { }
        }

        private void CancelNotesDebounce()
        {
            try { _notesDebounceCts?.Cancel(); } catch { }
            try { _notesDebounceCts?.Dispose(); } catch { }
            _notesDebounceCts = null;
        }

        private void ResetActiveOrderState()
        {
            CancelNotesDebounce();
            _isLoadingOrder = true;
            try
            {
                SelectedTable = null;
                ActiveOrder = null;
                ActiveOrderItems.Clear();
                ActiveOrderDiscount = 0;
                ActiveOrderNotes = string.Empty;
                ActiveOrderTotal = 0;
                IsOrderSidebarVisible = false;
            }
            finally
            {
                _isLoadingOrder = false;
            }
            NotifyOrderHeaderChanged();
        }

        [ObservableProperty] private ObservableCollection<OrderLoyaltyAttachment> _attachedLoyaltyCustomers = new();
        [ObservableProperty] private bool _hasAttachedCustomer = false;
        [ObservableProperty] private string _attachedCustomerBannerText = string.Empty;
        [ObservableProperty] private string _attachedRewardBannerText = string.Empty;
        [ObservableProperty] private bool _hasAttachedReward = false;

        private void SyncLoyaltyBannerForActiveOrder()
        {
            if (ActiveOrder != null)
            {
                var attachments = OrderLoyaltyRegistry.GetAttachments(ActiveOrder.Id);
                AttachedLoyaltyCustomers = new ObservableCollection<OrderLoyaltyAttachment>(attachments);

                if (attachments.Count > 0)
                {
                    HasAttachedCustomer = true;
                    var breakdown = DoubleShoter.Services.LoyaltyService.ComputeCombinedOrderDiscounts(
                        ActiveOrderSubtotal,
                        OrderLoyaltyRegistry.GetManualDiscountBaseline(ActiveOrder.Id),
                        attachments);

                    AttachedCustomerBannerText = attachments.Count == 1
                        ? $"{attachments[0].Customer.FullName} ({attachments[0].Customer.CardCode}) • {attachments[0].Customer.Points} نقطة | {attachments[0].Customer.Stamps} ختم"
                        : $"{attachments.Count} كروت ROMA Club مرتبطة بهذه الطاولة";

                    var perks = new List<string>();
                    if (breakdown.AutoDiscount > 0)
                        perks.Add($"خصم VIP تلقائي: -{breakdown.AutoDiscount:F2} ₪ ({breakdown.AppliedAutoDiscountCustomerName})");
                    if (breakdown.RewardDiscount > 0)
                        perks.Add($"هدايا مطبّقة: -{breakdown.RewardDiscount:F2} ₪");

                    HasAttachedReward = perks.Count > 0;
                    AttachedRewardBannerText = string.Join("  •  ", perks);
                    return;
                }
            }

            AttachedLoyaltyCustomers = new ObservableCollection<OrderLoyaltyAttachment>();
            HasAttachedCustomer = false;
            AttachedCustomerBannerText = string.Empty;
            HasAttachedReward = false;
            AttachedRewardBannerText = string.Empty;
        }

        private bool _isCustomerScanDialogOpen = false;

        [RelayCommand]
        private async System.Threading.Tasks.Task OpenCustomerScanDialog()
        {
            await OpenCustomerScanWithCodeAsync(null);
        }

        public async System.Threading.Tasks.Task OpenCustomerScanWithCodeAsync(string? scannedCode)
        {
            if (_isCustomerScanDialogOpen) return;
            _isCustomerScanDialogOpen = true;
            try
            {
            var targets = new List<DoubleShoter.Views.LoyaltyTargetOption>();
            DoubleShoter.Views.LoyaltyTargetOption? defaultTarget = null;

            // Include currently selected table or takeaway first
            if (SelectedTable != null && SelectedTable.IsTakeaway && ActiveOrder != null)
            {
                defaultTarget = new DoubleShoter.Views.LoyaltyTargetOption
                {
                    TableId = 0,
                    TableNumber = 0,
                    OrderId = ActiveOrder.Id,
                    IsTakeaway = true,
                    DisplayLabel = $"📦 الطلب السفري الحالي (#{ActiveOrder.Id}) — الإجمالي {ActiveOrderTotal:F2} ₪"
                };
                targets.Add(defaultTarget);
            }
            else if (SelectedTable != null && !SelectedTable.IsTakeaway)
            {
                defaultTarget = new DoubleShoter.Views.LoyaltyTargetOption
                {
                    TableId = SelectedTable.Id,
                    TableNumber = SelectedTable.Number,
                    OrderId = ActiveOrder?.Id ?? SelectedTable.CurrentOrderId ?? 0,
                    IsTakeaway = false,
                    DisplayLabel = $"🪑 الطاولة الحالية (طاولة {SelectedTable.Number})" + (ActiveOrder != null ? $" — الإجمالي {ActiveOrderTotal:F2} ₪" : " (سيتم فتحها)")
                };
                targets.Add(defaultTarget);
            }

            // Include all other occupied tables
            foreach (var t in _allMasterTables.Where(t => t.Status == "Occupied" && t.CurrentOrderId.HasValue))
            {
                if (defaultTarget != null && !defaultTarget.IsTakeaway && defaultTarget.TableId == t.Id) continue;
                targets.Add(new DoubleShoter.Views.LoyaltyTargetOption
                {
                    TableId = t.Id,
                    TableNumber = t.Number,
                    OrderId = t.CurrentOrderId!.Value,
                    IsTakeaway = false,
                    DisplayLabel = $"🪑 طاولة {t.Number} (طلب #{t.CurrentOrderId.Value})"
                });
            }

            // Include all active takeaway orders
            foreach (var tk in ActiveTakeawayOrders)
            {
                if (defaultTarget != null && defaultTarget.IsTakeaway && defaultTarget.OrderId == tk.Id) continue;
                targets.Add(new DoubleShoter.Views.LoyaltyTargetOption
                {
                    TableId = 0,
                    TableNumber = 0,
                    OrderId = tk.Id,
                    IsTakeaway = true,
                    DisplayLabel = $"📦 طلب سفري #{tk.Id} — {tk.Total:F2} ₪"
                });
            }

            // Always allow creating/linking a quick Takeaway if nothing is open yet
            if (targets.Count == 0)
            {
                var quickTk = new DoubleShoter.Views.LoyaltyTargetOption
                {
                    TableId = 0,
                    TableNumber = 0,
                    OrderId = 0,
                    IsTakeaway = true,
                    DisplayLabel = "📦 فتح طلب سفري جديد وربطه بهذا الزبون"
                };
                targets.Add(quickTk);
                defaultTarget = quickTk;
            }

            var currentOrderModels = ActiveOrderItems
                .Select(i => new OrderItem
                {
                    ProductId = i.ProductId,
                    NameAr = i.NameAr,
                    Price = i.BasePrice,
                    Quantity = i.Quantity,
                    Modifiers = i.Modifiers,
                    SelectedSize = i.SelectedSize
                })
                .ToList();

            var dialog = new DoubleShoter.Views.CustomerScanDialog(scannedCode, targets, defaultTarget, AllProducts, currentOrderModels)
            {
                Owner = Application.Current.MainWindow
            };
            bool? res = dialog.ShowDialog();

            if (dialog.OpenCustomerProfileRequested && dialog.SelectedCustomer != null)
            {
                _mainViewModel.NavigateToLoyaltyCustomer(dialog.SelectedCustomer.Id);
                return;
            }

            if (res != true || dialog.SelectedCustomer == null || dialog.SelectedTarget == null)
            {
                return;
            }

            var target = dialog.SelectedTarget;
            if (target.IsTakeaway)
            {
                if (target.OrderId == 0)
                {
                    await OpenTakeaway(null);
                }
                else
                {
                    var tk = ActiveTakeawayOrders.FirstOrDefault(o => o.Id == target.OrderId);
                    if (tk != null) await OpenTakeaway(tk);
                }
            }
            else
            {
                var tbl = _allMasterTables.FirstOrDefault(t => t.Id == target.TableId);
                if (tbl != null)
                {
                    await SelectTable(tbl);
                    if (ActiveOrder == null)
                    {
                        await OpenTable();
                    }
                }
            }

            if (ActiveOrder == null) return;

            // If cashier picked a free product using points and it isn't in the order yet, auto-add 1x!
            int pointsToSpend = 0;
            string? redeemedProductName = null;
            double redeemedProductDiscount = 0;
            if (dialog.SelectedPointsRedeemProduct != null && dialog.SelectedPointsRedeemProduct.RedeemPointsCost > 0)
            {
                var rp = dialog.SelectedPointsRedeemProduct;
                pointsToSpend = rp.RedeemPointsCost;
                redeemedProductName = rp.NameAr;
                redeemedProductDiscount = dialog.SelectedPointsRedeemPrice > 0 ? dialog.SelectedPointsRedeemPrice : rp.Price;

                if (!ActiveOrderItems.Any(i => i.ProductId == rp.Id))
                {
                    ActiveOrderItems.Add(new POSOrderItem
                    {
                        ProductId = rp.Id,
                        NameAr = rp.NameAr,
                        BasePrice = redeemedProductDiscount,
                        Quantity = 1,
                        Modifiers = $"مجاني بالنقاط ({pointsToSpend} نقطة)"
                    });
                }
            }

            // Preserve any existing manual cashier discount as baseline before attaching the first loyalty card
            double manualBaseline = OrderLoyaltyRegistry.HasAttachments(ActiveOrder.Id)
                ? OrderLoyaltyRegistry.GetManualDiscountBaseline(ActiveOrder.Id)
                : ActiveOrderDiscount;

            OrderLoyaltyRegistry.Attach(
                ActiveOrder.Id,
                dialog.SelectedCustomer,
                dialog.SelectedReward,
                manualBaseline,
                pointsToSpend,
                redeemedProductName,
                redeemedProductDiscount,
                dialog.UseWalletBalance,
                dialog.SelectedWalletCap);
            CalculateTotal();
            await SaveActiveOrder();
            SyncLoyaltyBannerForActiveOrder();

            var breakdown = DoubleShoter.Services.LoyaltyService.ComputeCombinedOrderDiscounts(
                ActiveOrderSubtotal,
                OrderLoyaltyRegistry.GetManualDiscountBaseline(ActiveOrder.Id),
                OrderLoyaltyRegistry.GetAttachments(ActiveOrder.Id));

            DoubleShoter.Helpers.SoundHelper.PlaySuccess();
            var appliedNotes = new List<string>();
            if (dialog.SelectedCustomer.HasAutoDiscount)
                appliedNotes.Add($"خصم تلقائي ({dialog.SelectedCustomer.AutoDiscountBadgeText})");
            if (dialog.SelectedReward != null)
                appliedNotes.Add($"هدية ({dialog.SelectedReward.Title})");
            if (pointsToSpend > 0 && !string.IsNullOrWhiteSpace(redeemedProductName))
                appliedNotes.Add($"مجاني بالنقاط ({redeemedProductName} - {pointsToSpend} نقطة)");
            if (breakdown.WalletDiscount > 0)
                appliedNotes.Add($"خصم من المحفظة ({breakdown.WalletDiscount:F2} ₪)");

            ToastManager.ShowSuccess(
                appliedNotes.Count > 0
                    ? $"تم ربط {dialog.SelectedCustomer.FullName} وتطبيق {string.Join(" + ", appliedNotes)} — إجمالي الخصم: {breakdown.TotalDiscount:F2} ₪!"
                    : $"تم ربط كرت الزبون ({dialog.SelectedCustomer.FullName}) بالفاتورة — ستُضاف نقاطه تلقائياً عند الدفع.",
                "ROMA Club");
            }
            finally
            {
                _isCustomerScanDialogOpen = false;
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task DetachSingleLoyaltyCustomer(OrderLoyaltyAttachment? attachment)
        {
            if (ActiveOrder == null || attachment == null) return;
            double manualBaseline = OrderLoyaltyRegistry.GetManualDiscountBaseline(ActiveOrder.Id);
            if (OrderLoyaltyRegistry.DetachCustomer(ActiveOrder.Id, attachment.Customer.Id))
            {
                if (!OrderLoyaltyRegistry.HasAttachments(ActiveOrder.Id))
                {
                    // Restore manual cashier discount baseline cleanly when last card is detached
                    ActiveOrderDiscount = manualBaseline;
                }
                CalculateTotal();
                await SaveActiveOrder();
                SyncLoyaltyBannerForActiveOrder();
                ToastManager.ShowInfo($"تم فك ربط كرت ({attachment.Customer.FullName}) وإعادة احتساب الفاتورة.", "ROMA Club");
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task DetachLoyaltyCustomer()
        {
            if (ActiveOrder == null) return;
            double manualBaseline = OrderLoyaltyRegistry.GetManualDiscountBaseline(ActiveOrder.Id);
            var removed = OrderLoyaltyRegistry.DetachAll(ActiveOrder.Id);
            if (removed.Count > 0)
            {
                ActiveOrderDiscount = manualBaseline;
                CalculateTotal();
                await SaveActiveOrder();
                SyncLoyaltyBannerForActiveOrder();
                ToastManager.ShowInfo("تم فك ربط كروت الزبائن عن هذه الفاتورة وإعادة احتساب الإجمالي.", "ROMA Club");
            }
        }

        private void NotifyOrderHeaderChanged()
        {
            OnPropertyChanged(nameof(CurrentOrderDisplayTitle));
            OnPropertyChanged(nameof(CurrentOrderBadgeText));
            OnPropertyChanged(nameof(CanTransferOrMerge));
            OnPropertyChanged(nameof(IsTakeawayActive));
            OnPropertyChanged(nameof(ActiveOrderSubtotal));
            OnPropertyChanged(nameof(IsDiscountApplied));
            SyncLoyaltyBannerForActiveOrder();
        }

        private void CancelPendingCloudSync(int tableNumber)
        {
            if (_saveOrderCtsByTable.TryRemove(tableNumber, out var existingCts))
            {
                try { existingCts.Cancel(); existingCts.Dispose(); } catch { }
            }
        }

        private static void RecordLocalInteraction(int tableNumber)
        {
            var now = DateTime.UtcNow;
            LastLocalCashierInteraction = now;
            if (tableNumber > 0)
            {
                LastLocalCashierInteractionByTable[tableNumber] = now;
            }
        }

        private static bool IsRecentlyEditedLocally(int tableNumber)
        {
            if (tableNumber > 0 && LastLocalCashierInteractionByTable.TryGetValue(tableNumber, out var tableEdit))
            {
                return (DateTime.UtcNow - tableEdit).TotalSeconds < 10;
            }
            return (DateTime.UtcNow - LastLocalCashierInteraction).TotalSeconds < 10;
        }

        public async Task LoadData()
        {
            try
            {
                var tables = await Task.Run(() => DatabaseHelper.GetTables());
                var categories = await Task.Run(() => DatabaseHelper.GetCategories());
                var products = await Task.Run(() => DatabaseHelper.GetProducts(false));
                var debtors = await Task.Run(() => DatabaseHelper.GetDebtors());
                var takeawayOrders = await Task.Run(() => DatabaseHelper.GetActiveTakeawayOrders());

                SetMasterTables(tables);
                Categories = new ObservableCollection<Category>(categories);
                AllProducts = new ObservableCollection<Product>(products);
                ActiveTakeawayOrders = new ObservableCollection<Order>(takeawayOrders);

                // Preload all product images in background to disk cache
                DoubleShoter.Helpers.ImageCacheHelper.PreloadImages(products.Select(p => p.ImagePath));

                if (Categories.Count > 0)
                {
                    SelectCategory(Categories[0]);
                }

                // Restore table state if a table was selected before
                if (SelectedTable != null)
                {
                    var updatedTable = Tables.FirstOrDefault(t => t.Id == SelectedTable.Id);
                    if (updatedTable != null)
                    {
                        await SelectTable(updatedTable);
                    }
                }

                Debtors = new ObservableCollection<Debtor>(debtors);
                FilterDebtors();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تحميل بيانات نقطة البيع: {ex.Message}");
            }
        }

        public static DateTime LastLocalCashierInteraction { get; set; } = DateTime.MinValue;
        public static System.Collections.Concurrent.ConcurrentDictionary<int, DateTime> LastLocalCashierInteractionByTable { get; } = new();

        public async System.Threading.Tasks.Task OnCloudDomainsUpdatedAsync(System.Collections.Generic.IReadOnlyCollection<string> domains)
        {
            if (_disposed || domains == null || domains.Count == 0) return;

            try
            {
                if (domains.Contains("menu"))
                {
                    var categories = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetCategories());
                    var products = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetProducts(false));
                    int? prevCatId = SelectedCategory?.Id;
                    Categories = new ObservableCollection<Category>(categories);
                    AllProducts = new ObservableCollection<Product>(products);
                    var nextCat = (prevCatId.HasValue ? Categories.FirstOrDefault(c => c.Id == prevCatId.Value) : null) ?? Categories.FirstOrDefault();
                    if (nextCat != null) SelectCategory(nextCat);
                }

                if (domains.Contains("tables") || domains.Contains("orders"))
                {
                    await OnRemoteTableOrderReceivedAsync(0, "مزامنة سحابية", 0);
                    var takeawayOrders = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetActiveTakeawayOrders());
                    ActiveTakeawayOrders = new ObservableCollection<Order>(takeawayOrders);
                    _ = LoadHistoryOrders();
                }

                if (domains.Contains("debts"))
                {
                    int prevDebtorId = SelectedDebtor?.Id ?? 0;
                    var debtors = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetDebtors());
                    Debtors = new ObservableCollection<Debtor>(debtors);
                    FilterDebtors();
                    if (prevDebtorId > 0)
                    {
                        var refreshed = Debtors.FirstOrDefault(d => d.Id == prevDebtorId);
                        SelectedDebtor = refreshed;
                        if (refreshed != null)
                        {
                            var debts = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetDebtsByDebtor(refreshed.Id));
                            var payments = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetPaymentsByDebtor(refreshed.Id));
                            SelectedDebtorDebts = new ObservableCollection<Debt>(debts);
                            SelectedDebtorPayments = new ObservableCollection<DebtPayment>(payments);
                        }
                        else
                        {
                            SelectedDebtorDebts.Clear();
                            SelectedDebtorPayments.Clear();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"POSViewModel.OnCloudDomainsUpdatedAsync error: {ex.Message}");
            }
        }

        public async System.Threading.Tasks.Task OnRemoteTableOrderReceivedAsync(int tableNumber, string waiterName, double totalAmount)
        {
            if (_disposed) return;
            await _posSemaphore.WaitAsync();
            try
            {
                var tables = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetTables());
                int protectedTableId = (SelectedTable != null && !SelectedTable.IsTakeaway && IsRecentlyEditedLocally(SelectedTable.Number))
                    ? SelectedTable.Id
                    : -1;

                // Remove tables that were deleted on another PC
                var freshIds = new HashSet<int>(tables.Select(t => t.Id));
                for (int i = _allMasterTables.Count - 1; i >= 0; i--)
                {
                    if (!freshIds.Contains(_allMasterTables[i].Id) && _allMasterTables[i].Id != protectedTableId)
                        _allMasterTables.RemoveAt(i);
                }
                for (int i = Tables.Count - 1; i >= 0; i--)
                {
                    if (!freshIds.Contains(Tables[i].Id) && Tables[i].Id != protectedTableId)
                        Tables.RemoveAt(i);
                }

                // Update Tables in-place strictly by table Id to avoid Id/Number collisions
                // Never overwrite Status/CurrentOrderId of the actively viewed table while recently edited locally!
                foreach (var freshTable in tables)
                {
                    if (freshTable.Id == protectedTableId) continue;

                    var master = _allMasterTables.FirstOrDefault(t => t.Id == freshTable.Id);
                    if (master != null)
                    {
                        master.Status = freshTable.Status;
                        master.CurrentOrderId = freshTable.CurrentOrderId;
                    }
                    else
                    {
                        _allMasterTables.Add(freshTable);
                    }

                    var existing = Tables.FirstOrDefault(t => t.Id == freshTable.Id);
                    if (existing != null)
                    {
                        existing.Status = freshTable.Status;
                        existing.CurrentOrderId = freshTable.CurrentOrderId;
                    }
                    else if (IsTableInSelectedZone(freshTable))
                    {
                        Tables.Add(freshTable);
                    }
                }
                OnPropertyChanged(nameof(TotalTableCount));
                OnPropertyChanged(nameof(UpperTableCount));
                OnPropertyChanged(nameof(LowerTableCount));
                OnPropertyChanged(nameof(OutdoorTableCount));

                // Also sync active Takeaway sidebar if that order was completed/cancelled remotely!
                if (SelectedTable != null && SelectedTable.IsTakeaway && ActiveOrder != null)
                {
                    int activeTkId = ActiveOrder.Id;
                    var freshTk = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetOrder(activeTkId));
                    if (freshTk == null || !string.Equals(freshTk.Status, "Active", StringComparison.OrdinalIgnoreCase))
                    {
                        ResetActiveOrderState();
                    }
                }

                // If currently viewed table received remote updates (or tableNumber == 0 for general refresh)
                if (SelectedTable != null && !SelectedTable.IsTakeaway && (SelectedTable.Number == tableNumber || tableNumber == 0))
                {
                    int currentTableNum = SelectedTable.Number;
                    // 🛡️ PROTECT LOCAL CASHIER: If Cashier actively modified THIS table in the last 10 seconds, never overwrite local UI!
                    if (IsRecentlyEditedLocally(currentTableNum))
                    {
                        return;
                    }

                    var targetTable = _allMasterTables.FirstOrDefault(t => t.Id == SelectedTable.Id)
                                      ?? _allMasterTables.FirstOrDefault(t => t.Number == currentTableNum);
                    if (targetTable != null)
                    {
                        SelectedTable = targetTable;
                        if (targetTable.CurrentOrderId.HasValue && targetTable.Status == "Occupied")
                        {
                            var order = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetOrder(targetTable.CurrentOrderId.Value));
                            if (order != null)
                            {
                                _isLoadingOrder = true;
                                try
                                {
                                    ActiveOrder = order;
                                    ActiveOrderDiscount = order.Discount;
                                    ActiveOrderNotes = order.Notes ?? string.Empty;
                                    var items = JsonSerializer.Deserialize<List<OrderItem>>(order.ItemsJson) ?? new List<OrderItem>();
                                    var posItems = items.Select(i => new POSOrderItem
                                    {
                                        ProductId = i.ProductId,
                                        NameAr = i.NameAr,
                                        BasePrice = i.Price,
                                        Quantity = i.Quantity,
                                        Modifiers = i.Modifiers,
                                        SelectedSize = i.SelectedSize ?? string.Empty,
                                        Note = i.Note ?? string.Empty
                                    });
                                    ActiveOrderItems = new ObservableCollection<POSOrderItem>(posItems);
                                    IsOrderSidebarVisible = true;
                                }
                                finally
                                {
                                    _isLoadingOrder = false;
                                }
                                CalculateTotal();
                                NotifyOrderHeaderChanged();
                            }
                        }
                        else
                        {
                            // Table has been freed / cancelled from remote Garson!
                            _isLoadingOrder = true;
                            try
                            {
                                ActiveOrder = null;
                                ActiveOrderItems.Clear();
                                ActiveOrderDiscount = 0;
                                ActiveOrderNotes = string.Empty;
                                IsOrderSidebarVisible = false;
                            }
                            finally
                            {
                                _isLoadingOrder = false;
                            }
                            CalculateTotal();
                            NotifyOrderHeaderChanged();
                            OnPropertyChanged(nameof(ActiveOrderItems));
                        }
                    }

                    OnPropertyChanged(nameof(SelectedTable));
                    OnPropertyChanged(nameof(ActiveOrder));
                    OnPropertyChanged(nameof(ActiveOrderNotes));
                    OnPropertyChanged(nameof(IsOrderSidebarVisible));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error on remote order: {ex.Message}");
            }
            finally
            {
                _posSemaphore.Release();
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task SelectTable(Table? table)
        {
            int gen = System.Threading.Interlocked.Increment(ref _selectTableGeneration);
            CancelNotesDebounce();

            if (table == null)
            {
                ResetActiveOrderState();
                return;
            }

            DoubleShoter.Helpers.SoundHelper.PlayClick();
            // Clear stale previous table order BEFORE awaiting DB read (prevents cross-table close/cancel races!)
            _isLoadingOrder = true;
            try
            {
                SelectedTable = table;
                ActiveOrder = null;
                ActiveOrderItems.Clear();
                ActiveOrderDiscount = 0;
                ActiveOrderNotes = string.Empty;
                ActiveOrderTotal = 0;
                IsOrderSidebarVisible = true;
            }
            finally
            {
                _isLoadingOrder = false;
            }

            if (table.Status == "Occupied" && table.CurrentOrderId.HasValue)
            {
                var orderId = table.CurrentOrderId.Value;
                var loadedOrder = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetOrder(orderId));

                // Discard stale result if user already clicked another table
                if (gen != System.Threading.Volatile.Read(ref _selectTableGeneration)) return;

                _isLoadingOrder = true;
                try
                {
                    ActiveOrder = loadedOrder;
                    if (ActiveOrder != null)
                    {
                        ActiveOrderDiscount = ActiveOrder.Discount;
                        ActiveOrderNotes = ActiveOrder.Notes ?? string.Empty;
                        var items = JsonSerializer.Deserialize<List<OrderItem>>(ActiveOrder.ItemsJson) ?? new List<OrderItem>();
                        var posItems = items.Select(i => new POSOrderItem
                        {
                            ProductId = i.ProductId,
                            NameAr = i.NameAr,
                            BasePrice = i.Price,
                            Quantity = i.Quantity,
                            Modifiers = i.Modifiers,
                            SelectedSize = i.SelectedSize ?? string.Empty,
                            Note = i.Note ?? string.Empty
                        });
                        ActiveOrderItems = new ObservableCollection<POSOrderItem>(posItems);
                    }
                    else
                    {
                        ActiveOrderItems.Clear();
                        ActiveOrderDiscount = 0;
                        ActiveOrderNotes = string.Empty;
                    }
                }
                finally
                {
                    _isLoadingOrder = false;
                }
            }
            else
            {
                _isLoadingOrder = true;
                try
                {
                    ActiveOrder = null;
                    ActiveOrderItems.Clear();
                    ActiveOrderDiscount = 0;
                    ActiveOrderNotes = string.Empty;
                }
                finally
                {
                    _isLoadingOrder = false;
                }
            }

            CalculateTotal();
            NotifyOrderHeaderChanged();
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task OpenTable()
        {
            await _posSemaphore.WaitAsync();
            try
            {
                await OpenTableInternal();
            }
            finally
            {
                _posSemaphore.Release();
            }
        }

        private async System.Threading.Tasks.Task OpenTableInternal()
        {
            if (SelectedTable == null) return;
            if (SelectedTable.Status == "Occupied" && ActiveOrder != null) return;

            try
            {
                var tableId = SelectedTable.Id;
                var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                var order = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.OpenTable(tableId, userId));
                
                // Update table state in-memory instantly (Table is now ObservableObject)
                SelectedTable.Status = "Occupied";
                SelectedTable.CurrentOrderId = order.Id;
                ActiveOrder = order;
                ActiveOrderDiscount = order.Discount;
                ActiveOrderNotes = order.Notes ?? string.Empty;

                if (ActiveOrderItems.Count == 0 && !string.IsNullOrWhiteSpace(order.ItemsJson) && order.ItemsJson != "[]")
                {
                    var items = JsonSerializer.Deserialize<List<OrderItem>>(order.ItemsJson) ?? new List<OrderItem>();
                    var posItems = items.Select(i => new POSOrderItem
                    {
                        ProductId = i.ProductId,
                        NameAr = i.NameAr,
                        BasePrice = i.Price,
                        Quantity = i.Quantity,
                        Modifiers = i.Modifiers,
                        SelectedSize = i.SelectedSize ?? string.Empty,
                        Note = i.Note ?? string.Empty
                    });
                    ActiveOrderItems = new ObservableCollection<POSOrderItem>(posItems);
                }

                CalculateTotal();
            OnPropertyChanged(nameof(CurrentOrderDisplayTitle));
            OnPropertyChanged(nameof(CurrentOrderBadgeText));
            OnPropertyChanged(nameof(CanTransferOrMerge));
            OnPropertyChanged(nameof(IsTakeawayActive));
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء فتح الطاولة: {ex.Message}");
            }
        }

        [RelayCommand]
        private void SelectCategory(Category category)
        {
            DoubleShoter.Helpers.SoundHelper.PlayClick();
            SelectedCategory = category;
            SearchQuery = string.Empty;
            FilterProducts();
        }

        [RelayCommand]
        private void ClearSearch()
        {
            SearchQuery = string.Empty;
        }

        partial void OnSearchQueryChanged(string value)
        {
            FilterProducts();
        }

        private void FilterProducts()
        {
            if (string.IsNullOrWhiteSpace(SearchQuery))
            {
                if (SelectedCategory != null)
                {
                    var filtered = AllProducts.Where(p => p.CategoryId == SelectedCategory.Id);
                    FilteredProducts = new ObservableCollection<Product>(filtered);
                }
                else
                {
                    FilteredProducts = new ObservableCollection<Product>(AllProducts);
                }
            }
            else
            {
                string normalizedQuery = DoubleShoter.Helpers.ArabicSearchHelper.Normalize(SearchQuery);
                var tokens = normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);

                var filtered = AllProducts.Where(p => 
                    DoubleShoter.Helpers.ArabicSearchHelper.MatchesTokens(p.NormalizedSearchText, tokens) ||
                    p.NameAr.Contains(SearchQuery.Trim(), StringComparison.OrdinalIgnoreCase));

                FilteredProducts = new ObservableCollection<Product>(filtered);
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task AddProductToOrder(Product product)
        {
            DoubleShoter.Helpers.SoundHelper.PlayClick();
            if (SelectedTable == null)
            {
                MessageBox.Show("الرجاء اختيار طاولة أولاً لفتح الطلب.");
                return;
            }

            // Show modal size dialog BEFORE acquiring _posSemaphore so we never hold locks across UI dialogs
            ProductSize? selectedSizeObj = null;
            if (product.HasSizes)
            {
                if (product.Sizes.Count == 1)
                {
                    selectedSizeObj = product.Sizes[0];
                }
                else
                {
                    selectedSizeObj = DoubleShoter.Views.SelectSizeDialog.Show(
                        Application.Current.MainWindow,
                        product.NameAr,
                        product.Sizes
                    );
                    if (selectedSizeObj == null) return; // User cancelled size selection
                }
            }

            await _posSemaphore.WaitAsync();
            try
            {
                if (SelectedTable == null) return;

                // Auto-open table if free
                if (SelectedTable.Status == "Free")
                {
                    await OpenTableInternal();
                }

                if (ActiveOrder == null) return;

                string sizeName = selectedSizeObj?.Name ?? string.Empty;
                double itemPrice = selectedSizeObj != null ? selectedSizeObj.Price : product.Price;
                // Keep NameAr pure (POSView and PrinterHelper display SelectedSize cleanly without duplicating it)
                string displayName = product.NameAr;

                // Check if item already exists in the active order (same size, price, no modifiers, and no note)
                var existingItem = ActiveOrderItems.FirstOrDefault(i =>
                    i.ProductId == product.Id &&
                    string.Equals(i.SelectedSize ?? "", sizeName, StringComparison.Ordinal) &&
                    Math.Abs(i.BasePrice - itemPrice) < 0.001 &&
                    string.IsNullOrEmpty(i.Modifiers) &&
                    string.IsNullOrEmpty(i.Note));
                if (existingItem != null)
                {
                    existingItem.Quantity++;
                }
                else
                {
                    ActiveOrderItems.Add(new POSOrderItem
                    {
                        ProductId = product.Id,
                        NameAr = displayName,
                        BasePrice = itemPrice,
                        Quantity = 1,
                        Modifiers = string.Empty,
                        SelectedSize = sizeName
                    });
                }

                CalculateTotal();
                NotifyOrderHeaderChanged();
                await SaveActiveOrder();
            }
            finally
            {
                _posSemaphore.Release();
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task IncrementItem(POSOrderItem item)
        {
            if (item == null || !item.IsEditableItem) return;
            await _posSemaphore.WaitAsync();
            try
            {
                item.Quantity++;
                CalculateTotal();
                NotifyOrderHeaderChanged();
                await SaveActiveOrder();
            }
            finally
            {
                _posSemaphore.Release();
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task DecrementItem(POSOrderItem item)
        {
            if (item == null || !item.IsEditableItem) return;
            await _posSemaphore.WaitAsync();
            try
            {
                if (item.Quantity > 1)
                {
                    item.Quantity--;
                }
                else
                {
                    ActiveOrderItems.Remove(item);
                }
                CalculateTotal();
                NotifyOrderHeaderChanged();
                await SaveActiveOrder();
            }
            finally
            {
                _posSemaphore.Release();
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task RemoveItem(POSOrderItem item)
        {
            if (item == null) return;
            if (!item.IsEditableItem)
            {
                ToastManager.ShowWarning("لا يمكن حذف سطر دفعة جزئية مسددة مسبقاً.", "حماية الفاتورة");
                return;
            }
            await _posSemaphore.WaitAsync();
            try
            {
                ActiveOrderItems.Remove(item);
                CalculateTotal();
                NotifyOrderHeaderChanged();
                await SaveActiveOrder();
            }
            finally
            {
                _posSemaphore.Release();
            }
        }

        #region Modifiers Modal
        [RelayCommand]
        private void OpenModifiers(POSOrderItem item)
        {
            if (item == null || !item.IsEditableItem) return;
            ItemBeingModified = item;

            var currentMods = new HashSet<string>(
                (item.Modifiers ?? string.Empty).Split(new[] { ", ", "," }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()),
                StringComparer.OrdinalIgnoreCase);

            var options = new ObservableCollection<ModifierOption>();
            var product = AllProducts.FirstOrDefault(p => p.Id == item.ProductId);
            if (product != null && !string.IsNullOrWhiteSpace(product.ModifiersJson))
            {
                try
                {
                    var mods = JsonSerializer.Deserialize<List<string>>(product.ModifiersJson) ?? new List<string>();
                    foreach (var m in mods.Where(x => !string.IsNullOrWhiteSpace(x)))
                    {
                        options.Add(new ModifierOption { Name = m.Trim(), IsSelected = currentMods.Contains(m.Trim()) });
                    }
                }
                catch { }
            }

            // Preserve any existing custom modifiers that aren't in the product template
            foreach (var existing in currentMods)
            {
                if (!options.Any(o => o.Name.Equals(existing, StringComparison.OrdinalIgnoreCase)))
                {
                    options.Add(new ModifierOption { Name = existing, IsSelected = true });
                }
            }

            AvailableModifiers = options;
            IsModifiersModalOpen = true;
        }

        [RelayCommand]
        private void ToggleModifier(ModifierOption? option)
        {
            if (option == null) return;
            option.IsSelected = !option.IsSelected;
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task SaveModifiers()
        {
            await _posSemaphore.WaitAsync();
            try
            {
                if (ItemBeingModified != null)
                {
                    ItemBeingModified.Modifiers = string.Join(", ", AvailableModifiers.Where(m => m.IsSelected).Select(m => m.Name));
                    await SaveActiveOrder();
                }
                IsModifiersModalOpen = false;
            }
            finally
            {
                _posSemaphore.Release();
            }
        }

        [RelayCommand]
        private void CloseModifiers()
        {
            IsModifiersModalOpen = false;
        }
        #endregion

        [RelayCommand]
        private async System.Threading.Tasks.Task EditItemNote(POSOrderItem item)
        {
            if (item == null) return;
            var note = DoubleShoter.Views.InputDialog.Show(
                Application.Current.MainWindow,
                $"ملاحظة خاصة بالصنف ({item.NameAr}):",
                item.Note
            );

            if (note != null)
            {
                await _posSemaphore.WaitAsync();
                try
                {
                    item.Note = note.Trim();
                    await SaveActiveOrder();
                }
                finally
                {
                    _posSemaphore.Release();
                }
            }
        }

        [RelayCommand]
        private void PrintInvoice()
        {
            if (SelectedTable == null || ActiveOrder == null || ActiveOrderItems.Count == 0) return;

            var cashierName = _mainViewModel.CurrentUser?.Username ?? "كاشير";
            string badge = SettingsHelper.Current.ShowReceiptBadge
                ? (!string.IsNullOrWhiteSpace(SettingsHelper.Current.ReceiptCashierBadge)
                    ? SettingsHelper.Current.ReceiptCashierBadge
                    : "🧾 فاتورة حساب")
                : string.Empty;

            PrintDirectlyToAllConnectedPrinters(
                SelectedTable.Number,
                ActiveOrder.Id,
                cashierName,
                ActiveOrderItems.ToList(),
                ActiveOrderTotal,
                ActiveOrderDiscount,
                ActiveOrderNotes ?? string.Empty,
                badge);
        }

        private static void PrintDirectlyToAllConnectedPrinters(
            int tableNumber,
            int orderId,
            string cashierName,
            List<POSOrderItem> items,
            double total,
            double discount,
            string notes,
            string badge)
        {
            var result = PrinterHelper.PrintReceiptToAllConnectedPrinters(
                tableNumber,
                orderId,
                cashierName,
                items,
                total,
                discount,
                notes,
                badge,
                openCashDrawer: false);

            if (result.TotalAttempted == 0)
            {
                ToastManager.ShowWarning(
                    "لم يتم العثور على طابعات حقيقية متصلة! تأكد من تشغيل الطابعة وتوصيلها أو اختيارها في الإعدادات.",
                    "لا توجد طابعات متصلة");
                return;
            }

            if (result.SucceededCount == result.TotalAttempted)
            {
                string names = string.Join("، ", result.SucceededPrinters);
                ToastManager.ShowSuccess(
                    $"تم إرسال الفاتورة فوراً إلى جميع الطابعات المتصلة ({result.SucceededCount}): {names}",
                    "طباعة فورية");
            }
            else if (result.SucceededCount > 0)
            {
                string okNames = string.Join("، ", result.SucceededPrinters);
                string failNames = string.Join("، ", result.FailedPrinters);
                ToastManager.ShowWarning(
                    $"تمت الطباعة على {result.SucceededCount} من {result.TotalAttempted} طابعة.\nنجح: {okNames}\nتعذر: {failNames}",
                    "طباعة جزئية");
            }
            else
            {
                string failNames = string.Join("، ", result.FailedPrinters);
                ToastManager.ShowWarning(
                    $"تعذرت الطباعة على الطابعات المتصلة ({failNames}). يرجى التحقق من الورق والاتصال.",
                    "تعذر الطباعة");
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task OpenSplitBillDialog()
        {
            if (SelectedTable == null || ActiveOrder == null || ActiveOrderItems.Count == 0) return;

            Order? freshOrder = null;
            Table currentTableSnapshot = SelectedTable;

            // Flush active order to DB under lock, then RELEASE lock before showing modal dialog
            await _posSemaphore.WaitAsync();
            try
            {
                await SaveActiveOrder();
                var orderId = ActiveOrder.Id;
                freshOrder = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetOrder(orderId));
            }
            finally
            {
                _posSemaphore.Release();
            }

            if (freshOrder == null) return;

            var tableAttachments = OrderLoyaltyRegistry.GetAttachments(freshOrder.Id);
            double manualBaseline = tableAttachments.Count > 0
                ? OrderLoyaltyRegistry.GetManualDiscountBaseline(freshOrder.Id)
                : freshOrder.Discount;
            var dialog = new DoubleShoter.Views.SplitBillDialog(currentTableSnapshot, freshOrder, _mainViewModel.CurrentUser?.Id ?? 1, tableAttachments, manualBaseline);
            dialog.Owner = Application.Current.MainWindow;
            if (dialog.ShowDialog() == true)
            {
                RecordLocalInteraction(currentTableSnapshot.Number);

                // If a specific customer card was credited on this split portion, remove them from remaining table cards
                if (dialog.CreditedCustomerId.HasValue)
                {
                    OrderLoyaltyRegistry.DetachCustomer(freshOrder.Id, dialog.CreditedCustomerId.Value);
                }

                // If split finished the entire bill, clear any uncredited cards cleanly
                if (dialog.CompletedEntireOrder)
                {
                    OrderLoyaltyRegistry.DetachAll(freshOrder.Id);
                }
                else
                {
                    OrderLoyaltyRegistry.SetManualDiscountBaseline(freshOrder.Id, dialog.RemainingManualBaseline);
                }

                if (currentTableSnapshot.IsTakeaway)
                {
                    var takeaways = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetActiveTakeawayOrders());
                    ActiveTakeawayOrders = new ObservableCollection<Order>(takeaways);
                    var remainingOrder = takeaways.FirstOrDefault(o => o.Id == freshOrder.Id);
                    if (remainingOrder != null)
                    {
                        await OpenTakeaway(remainingOrder);
                        await _posSemaphore.WaitAsync();
                        try
                        {
                            if (ActiveOrder != null)
                            {
                                if (!OrderLoyaltyRegistry.HasAttachments(ActiveOrder.Id))
                                {
                                    ActiveOrderDiscount = dialog.RemainingManualBaseline;
                                }
                                CalculateTotal();
                                await SaveActiveOrder();
                                SyncLoyaltyBannerForActiveOrder();
                            }
                        }
                        finally
                        {
                            _posSemaphore.Release();
                        }
                    }
                    else
                    {
                        ResetActiveOrderState();
                    }
                }
                else
                {
                    var tableId = currentTableSnapshot.Id;
                    var tables = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetTables());
                    SetMasterTables(tables);
                    var updatedTable = _allMasterTables.FirstOrDefault(t => t.Id == tableId);
                    if (updatedTable != null && updatedTable.Status == "Occupied")
                    {
                        await SelectTable(updatedTable);
                        await _posSemaphore.WaitAsync();
                        try
                        {
                            if (ActiveOrder != null)
                            {
                                if (!OrderLoyaltyRegistry.HasAttachments(ActiveOrder.Id))
                                {
                                    ActiveOrderDiscount = dialog.RemainingManualBaseline;
                                }
                                CalculateTotal();
                                await SaveActiveOrder();
                                SyncLoyaltyBannerForActiveOrder();
                            }
                        }
                        finally
                        {
                            _posSemaphore.Release();
                        }
                    }
                    else
                    {
                        await SelectTable(null);
                    }
                }
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task OpenTransferTableDialog()
        {
            if (SelectedTable == null || SelectedTable.IsTakeaway || SelectedTable.Status != "Occupied" || ActiveOrder == null)
            {
                MessageBox.Show("يرجى اختيار طاولة مشغولة تحتوي على طلب لنقلها.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var allTables = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetTables());
            var freeTables = allTables.Where(t => t.Status == "Free" && t.Number != SelectedTable.Number).ToList();

            if (freeTables.Count == 0)
            {
                MessageBox.Show("لا توجد طاولات فارغة متاحة حالياً للنقل إليها.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new DoubleShoter.Views.TransferTableDialog(SelectedTable, freeTables);
            dialog.Owner = Application.Current.MainWindow;
            if (dialog.ShowDialog() == true && dialog.SelectedTargetTable != null)
            {
                if (SelectedTable == null || ActiveOrder == null)
                {
                    ToastManager.ShowWarning("تغيّرت حالة الطاولة أثناء فتح النافذة. يرجى إعادة الاختيار.", "تنبيه");
                    return;
                }
                var target = dialog.SelectedTargetTable;
                var sourceTableNum = SelectedTable.Number;
                var sourceTableId = SelectedTable.Id;
                var targetTableNum = target.Number;
                var targetTableId = target.Id;
                var orderId = ActiveOrder.Id;
                var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                var cashierName = _mainViewModel.CurrentUser?.Username ?? "كاشير";

                await _posSemaphore.WaitAsync();
                try
                {
                    CancelPendingCloudSync(sourceTableNum);
                    RecordLocalInteraction(sourceTableNum);
                    RecordLocalInteraction(targetTableNum);
                    await System.Threading.Tasks.Task.Run(() => DatabaseHelper.TransferTable(sourceTableId, targetTableId, orderId, userId, cashierName, sourceTableNum, targetTableNum));
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"خطأ أثناء نقل الطاولة: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                finally
                {
                    _posSemaphore.Release();
                }

                DoubleShoter.Helpers.SoundHelper.PlaySuccess();
                MessageBox.Show($"تم نقل الطلب بنجاح من طاولة {sourceTableNum} إلى طاولة {targetTableNum}.", "تم النقل", MessageBoxButton.OK, MessageBoxImage.Information);

                await LoadData();
                var newSelected = _allMasterTables.FirstOrDefault(t => t.Number == targetTableNum);
                if (newSelected != null)
                {
                    await SelectTable(newSelected);
                }
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task OpenMergeTablesDialog()
        {
            if (SelectedTable == null || SelectedTable.IsTakeaway || SelectedTable.Status != "Occupied" || ActiveOrder == null)
            {
                MessageBox.Show("يرجى اختيار طاولة مشغولة تحتوي على طلب لدمجها.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var allTables = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetTables());
            var otherOccupiedTables = allTables.Where(t => t.Status == "Occupied" && t.Number != SelectedTable.Number && t.CurrentOrderId.HasValue).ToList();

            if (otherOccupiedTables.Count == 0)
            {
                MessageBox.Show("لا توجد طاولات مشغولة أخرى لدمج الطلب معها.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new DoubleShoter.Views.MergeTablesDialog(SelectedTable, otherOccupiedTables);
            dialog.Owner = Application.Current.MainWindow;
            if (dialog.ShowDialog() == true && dialog.SelectedTargetTable != null)
            {
                if (SelectedTable == null || ActiveOrder == null)
                {
                    ToastManager.ShowWarning("تغيّرت حالة الطاولة أثناء فتح النافذة. يرجى إعادة الاختيار.", "تنبيه");
                    return;
                }
                var target = dialog.SelectedTargetTable;
                var sourceTableNum = SelectedTable.Number;
                var sourceTableId = SelectedTable.Id;
                var targetTableNum = target.Number;
                var targetTableId = target.Id;
                var sourceOrderId = ActiveOrder.Id;
                var targetOrderId = target.CurrentOrderId!.Value;
                var sourceDiscountBefore = ActiveOrderDiscount;
                var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                var cashierName = _mainViewModel.CurrentUser?.Username ?? "كاشير";

                await _posSemaphore.WaitAsync();
                try
                {
                    CancelPendingCloudSync(sourceTableNum);
                    CancelPendingCloudSync(targetTableNum);
                    RecordLocalInteraction(sourceTableNum);
                    RecordLocalInteraction(targetTableNum);
                    var targetOrderBefore = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetOrder(targetOrderId));
                    double targetDiscountBefore = targetOrderBefore?.Discount ?? 0;
                    await System.Threading.Tasks.Task.Run(() => DatabaseHelper.MergeTables(sourceTableId, targetTableId, sourceOrderId, targetOrderId, userId, cashierName, sourceTableNum, targetTableNum));
                    OrderLoyaltyRegistry.MigrateOrder(sourceOrderId, targetOrderId, sourceDiscountBefore, targetDiscountBefore);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"خطأ أثناء دمج الطاولات: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                finally
                {
                    _posSemaphore.Release();
                }

                DoubleShoter.Helpers.SoundHelper.PlaySuccess();
                MessageBox.Show($"تم دمج طاولة {sourceTableNum} مع طاولة {targetTableNum} بنجاح.", "تم الدمج", MessageBoxButton.OK, MessageBoxImage.Information);

                await LoadData();
                var newSelected = _allMasterTables.FirstOrDefault(t => t.Number == targetTableNum);
                if (newSelected != null)
                {
                    await SelectTable(newSelected);
                    await _posSemaphore.WaitAsync();
                    try
                    {
                        if (ActiveOrder != null && OrderLoyaltyRegistry.HasAttachments(ActiveOrder.Id))
                        {
                            CalculateTotal();
                            await SaveActiveOrder();
                            SyncLoyaltyBannerForActiveOrder();
                        }
                    }
                    finally
                    {
                        _posSemaphore.Release();
                    }
                }
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task OpenTakeaway(Order? existingOrder = null)
        {
            int gen = System.Threading.Interlocked.Increment(ref _selectTableGeneration);
            CancelNotesDebounce();
            DoubleShoter.Helpers.SoundHelper.PlayClick();

            var takeawayTable = new Table
            {
                Id = 0,
                Number = 0,
                Status = "Occupied"
            };

            if (existingOrder != null)
            {
                var freshOrder = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetOrder(existingOrder.Id)) ?? existingOrder;
                if (gen != System.Threading.Volatile.Read(ref _selectTableGeneration)) return;
                _isLoadingOrder = true;
                try
                {
                    SelectedTable = takeawayTable;
                    takeawayTable.CurrentOrderId = freshOrder.Id;
                    ActiveOrder = freshOrder;
                    ActiveOrderDiscount = freshOrder.Discount;
                    ActiveOrderNotes = freshOrder.Notes ?? string.Empty;
                    var items = JsonSerializer.Deserialize<List<OrderItem>>(freshOrder.ItemsJson) ?? new List<OrderItem>();
                    var posItems = items.Select(i => new POSOrderItem
                    {
                        ProductId = i.ProductId,
                        NameAr = i.NameAr,
                        BasePrice = i.Price,
                        Quantity = i.Quantity,
                        Modifiers = i.Modifiers,
                        SelectedSize = i.SelectedSize ?? string.Empty,
                        Note = i.Note ?? string.Empty
                    });
                    ActiveOrderItems = new ObservableCollection<POSOrderItem>(posItems);
                    IsOrderSidebarVisible = true;
                }
                finally
                {
                    _isLoadingOrder = false;
                }
                CalculateTotal();
            }
            else
            {
                var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                var newOrder = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.OpenTakeawayOrder(userId, "طلب سفري مباشر"));
                ActiveTakeawayOrders.Insert(0, newOrder);

                _isLoadingOrder = true;
                try
                {
                    SelectedTable = takeawayTable;
                    takeawayTable.CurrentOrderId = newOrder.Id;
                    ActiveOrder = newOrder;
                    ActiveOrderDiscount = 0;
                    ActiveOrderNotes = "طلب سفري مباشر";
                    ActiveOrderItems.Clear();
                    IsOrderSidebarVisible = true;
                }
                finally
                {
                    _isLoadingOrder = false;
                }
                CalculateTotal();
            }

            NotifyOrderHeaderChanged();
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task CancelTakeaway(Order? order)
        {
            if (order == null) return;
            var result = MessageBox.Show($"هل أنت متأكد من إلغاء طلب السفري #{order.Id}؟", "تأكيد الإلغاء", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            if (result != MessageBoxResult.Yes) return;

            await _posSemaphore.WaitAsync();
            try
            {
                var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                var cashierUsername = _mainViewModel.CurrentUser?.Username ?? "كاشير";
                bool cancelled = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.CancelTakeawayOrder(order.Id));
                if (!cancelled)
                {
                    ToastManager.ShowWarning($"الطلب السفري #{order.Id} أُغلق أو أُلغي مسبقاً.", "تنبيه");
                    ActiveTakeawayOrders.Remove(order);
                    if (SelectedTable != null && SelectedTable.IsTakeaway && ActiveOrder?.Id == order.Id)
                        ResetActiveOrderState();
                    return;
                }
                OrderLoyaltyRegistry.DetachAll(order.Id);
                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.LogAction(userId, cashierUsername, "إلغاء طلب سفري", $"إلغاء الطلب السفري رقم #{order.Id} بمبلغ {order.Total:F2} ₪"));
                ActiveTakeawayOrders.Remove(order);
                DoubleShoter.Helpers.SoundHelper.PlayReject();

                if (SelectedTable != null && SelectedTable.IsTakeaway && ActiveOrder?.Id == order.Id)
                {
                    ResetActiveOrderState();
                }
            }
            finally
            {
                _posSemaphore.Release();
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task PayAndClose(string paymentMethod)
        {
            if (SelectedTable == null) return;

            // Auto-resolve ActiveOrder if null
            if (ActiveOrder == null)
            {
                if (SelectedTable.CurrentOrderId.HasValue && SelectedTable.CurrentOrderId.Value > 0)
                {
                    ActiveOrder = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetOrder(SelectedTable.CurrentOrderId.Value));
                }

                if (ActiveOrder == null)
                {
                    var dbTables = DatabaseHelper.GetTables();
                    var dbTable = dbTables.FirstOrDefault(t => t.Id == SelectedTable.Id || t.Number == SelectedTable.Number);
                    if (dbTable != null && dbTable.CurrentOrderId.HasValue && dbTable.CurrentOrderId.Value > 0)
                    {
                        SelectedTable.CurrentOrderId = dbTable.CurrentOrderId;
                        ActiveOrder = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetOrder(dbTable.CurrentOrderId.Value));
                    }
                }

                if (ActiveOrder == null && ActiveOrderItems.Count > 0)
                {
                    var newOrder = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.OpenTable(SelectedTable.Id, _mainViewModel.CurrentUser?.Id ?? 1));
                    var orderItems = ActiveOrderItems.Select(i => new OrderItem
                    {
                        ProductId = i.ProductId,
                        NameAr = i.NameAr,
                        Price = i.BasePrice,
                        Quantity = i.Quantity,
                        Modifiers = i.Modifiers,
                        SelectedSize = i.SelectedSize,
                        Note = i.Note
                    }).ToList();
                    await System.Threading.Tasks.Task.Run(() => DatabaseHelper.UpdateActiveOrderItems(newOrder.Id, orderItems, ActiveOrderTotal, ActiveOrderDiscount, ActiveOrderNotes));
                    ActiveOrder = newOrder;
                    SelectedTable.CurrentOrderId = newOrder.Id;
                    SelectedTable.Status = "Occupied";
                }
            }

            if (ActiveOrder == null || ActiveOrderItems.Count == 0)
            {
                MessageBox.Show("لا يمكن إغلاق طاولة فارغة. يمكنك إزالة الطاولة أو إضافة منتجات.");
                return;
            }

            int? debtorId = null;
            string? debtNotes = null;
            string debtorName = "";

            if (paymentMethod == "Debt")
            {
                var debtorDialog = new DoubleShoter.Views.SelectDebtorDialog();
                debtorDialog.Owner = Application.Current.MainWindow;
                if (debtorDialog.ShowDialog() == true && debtorDialog.SelectedDebtor != null)
                {
                    debtorId = debtorDialog.SelectedDebtor.Id;
                    debtNotes = debtorDialog.DebtNotes;
                    debtorName = debtorDialog.SelectedDebtor.Name;
                }
                else
                {
                    return; // Abort checkout
                }
            }

            // Confirm checkout (Skip confirmation popup for Cash for fast 1-click cashier workflow)
            bool isTakeaway = SelectedTable.IsTakeaway;
            string methodAr = paymentMethod == "Cash" ? "نقداً (كاش)" : (paymentMethod == "Card" ? "بطاقة" : $"دين على ذمة {debtorName}");
            string tableDesc = isTakeaway ? $"الطلب السفري #{ActiveOrder.Id}" : $"طاولة {SelectedTable.Number}";

            if (paymentMethod != "Cash")
            {
                var msg = $"هل أنت متأكد من دفع {ActiveOrderTotal:F2} ₪ باستخدام {methodAr} وإغلاق {tableDesc}؟";
                var result = MessageBox.Show(msg, "تأكيد الدفع وإنهاء الطلب", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                if (result != MessageBoxResult.Yes) return;
            }

            await _posSemaphore.WaitAsync();
            try
            {
                CancelNotesDebounce();
                if (SelectedTable == null || ActiveOrder == null)
                {
                    ToastManager.ShowWarning("تغيّرت حالة الطلب أثناء التأكيد. يرجى مراجعة الطاولة.", "تنبيه");
                    return;
                }

                // Auto-sync active shift so order shiftId is accurately recorded
                if (_mainViewModel.ActiveShift == null)
                {
                    _mainViewModel.ActiveShift = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetActiveShift());
                }

                // Cancel any pending debounced cloud sync for this table
                CancelPendingCloudSync(SelectedTable.Number);
                RecordLocalInteraction(SelectedTable.Number);

                // Ensure latest items/notes/discount are flushed to DB before closing
                await SaveActiveOrder();

                var tableId = SelectedTable.Id;
                var tableNumber = SelectedTable.Number;
                var orderId = ActiveOrder.Id;
                var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                var cashierUsername = _mainViewModel.CurrentUser?.Username ?? "كاشير";
                var total = ActiveOrderTotal;
                var discountSnapshot = ActiveOrderDiscount;
                var notesSnapshot = ActiveOrderNotes;
                var itemsSnapshot = ActiveOrderItems.ToList();

                // Read attached ROMA Club customer cards WITHOUT detaching yet (so a failed DB close keeps them attached!)
                var attachedCards = OrderLoyaltyRegistry.GetAttachments(orderId).ToList();
                int loyaltyTableNum = isTakeaway ? 0 : tableNumber;
                var purchasedOrderItems = itemsSnapshot.Select(i => new OrderItem
                {
                    ProductId = i.ProductId,
                    NameAr = i.NameAr,
                    Price = i.BasePrice,
                    Quantity = i.Quantity,
                    Modifiers = i.Modifiers,
                    SelectedSize = i.SelectedSize,
                    Note = i.Note
                }).ToList();

                double sharePerCard = attachedCards.Count > 0
                    ? OrderLoyaltyRegistry.CalculateEqualSharePerCustomer(total, attachedCards.Count)
                    : 0;
                bool isDebtCheckout = string.Equals(paymentMethod, "Debt", StringComparison.OrdinalIgnoreCase);

                string? deferredDebtLoyaltyJson = null;
                if (isDebtCheckout && attachedCards.Count > 0)
                {
                    var deferredEntries = attachedCards.Select(att => new DeferredDebtLoyaltyEntry
                    {
                        CustomerId = att.Customer.Id,
                        FullName = att.Customer.FullName,
                        CardCode = att.Customer.CardCode,
                        ShareTotal = sharePerCard,
                        TableNumber = loyaltyTableNum,
                        Items = purchasedOrderItems,
                        ScannedAtIso = att.ScannedAt.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture)
                    }).ToList();
                    deferredDebtLoyaltyJson = JsonSerializer.Serialize(deferredEntries);
                }

                bool closedOk = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.CloseTableAndPay(tableId, orderId, paymentMethod, userId, debtorId, debtNotes, deferredDebtLoyaltyJson));
                if (!closedOk)
                {
                    ToastManager.ShowWarning($"تم إغلاق أو إلغاء {tableDesc} مسبقاً من جهاز آخر — لم يتم تسجيل دفعة مكررة.", "تنبيه");
                    await LoadData();
                    ResetActiveOrderState();
                    return;
                }

                OrderLoyaltyRegistry.DetachAll(orderId);
                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.LogAction(userId, cashierUsername, "دفع وإنهاء طلب", $"دفع وإغلاق {tableDesc} بمبلغ {total:F2} ₪ باستخدام {methodAr}" + (paymentMethod == "Debt" ? $" (على حساب الزبون: {debtorName})" : "")));

                if (attachedCards.Count > 0)
                {
                    if (isDebtCheckout)
                    {
                        // User rule: Debt orders do NOT earn points until the debt invoice is paid off in full!
                        // However, any free gift/reward, direct points item, or wallet credit used right now IS redeemed immediately so it cannot be reused.
                        var cardsWithRewards = attachedCards.Where(a => a.SelectedReward != null || a.PointsToSpend > 0 || a.WalletAmountToSpend > 0).ToList();
                        if (cardsWithRewards.Count > 0)
                        {
                            _ = System.Threading.Tasks.Task.Run(async () =>
                            {
                                foreach (var loyaltyAtt in cardsWithRewards)
                                {
                                    await DoubleShoter.Services.LoyaltyService.Instance.EnqueueAndProcessOrderAwardAsync(
                                        $"debtredeem_{orderId}_cust_{loyaltyAtt.Customer.Id}",
                                        loyaltyAtt.Customer.Id,
                                        loyaltyAtt.Customer.FullName,
                                        0,
                                        orderId,
                                        loyaltyTableNum,
                                        cashierUsername,
                                        loyaltyAtt.SelectedReward?.Id,
                                        purchasedOrderItems,
                                        loyaltyAtt.ScannedAt,
                                        loyaltyAtt.WalletAmountToSpend > 0
                                            ? $"خصم من المحفظة ({loyaltyAtt.WalletAmountToSpend:F2} ₪) على فاتورة دين"
                                            : (loyaltyAtt.PointsToSpend > 0 ? $"استبدال نقاط مقابل {loyaltyAtt.PointsRedeemedProductName} على فاتورة دين" : "استخدام هدية على فاتورة دين"),
                                        redeemOnly: true,
                                        pointsSpent: loyaltyAtt.PointsToSpend,
                                        redeemedItemName: loyaltyAtt.PointsRedeemedProductName,
                                        walletSpent: loyaltyAtt.WalletAmountToSpend);
                                }
                            });
                        }

                        ToastManager.ShowInfo(
                            "تم تسجيل الفاتورة كدين — ستُضاف نقاط ROMA Club للزبون تلقائياً فور سداد هذه الفاتورة بالكامل.",
                            "ROMA Club");
                    }
                    else
                    {
                        string? sharedVisitNote = attachedCards.Count > 1
                            ? (isTakeaway
                                ? $"طلب سفري مشترك #{orderId} ({attachedCards.Count} كروت)"
                                : $"فاتورة مشتركة طاولة #{loyaltyTableNum} ({attachedCards.Count} كروت)")
                            : null;

                        _ = System.Threading.Tasks.Task.Run(async () =>
                        {
                            foreach (var loyaltyAtt in attachedCards)
                            {
                                try
                                {
                                    var awardRes = await DoubleShoter.Services.LoyaltyService.Instance.EnqueueAndProcessOrderAwardAsync(
                                        $"ord_{orderId}_cust_{loyaltyAtt.Customer.Id}",
                                        loyaltyAtt.Customer.Id,
                                        loyaltyAtt.Customer.FullName,
                                        sharePerCard,
                                        orderId,
                                        loyaltyTableNum,
                                        cashierUsername,
                                        loyaltyAtt.SelectedReward?.Id,
                                        purchasedOrderItems,
                                        loyaltyAtt.ScannedAt,
                                        sharedVisitNote,
                                        redeemOnly: false,
                                        pointsSpent: loyaltyAtt.PointsToSpend,
                                        redeemedItemName: loyaltyAtt.PointsRedeemedProductName,
                                        walletSpent: loyaltyAtt.WalletAmountToSpend);

                                    if (awardRes.Ok)
                                    {
                                        Application.Current?.Dispatcher.BeginInvoke(() =>
                                        {
                                            string msg = awardRes.WalletCredited > 0
                                                ? $"💰 مبروك! تحولت نقاط {loyaltyAtt.Customer.FullName} إلى رصيد محفظة (+{awardRes.WalletCredited:F2} ₪) — رصيده الآن {awardRes.NewWalletBalance:F2} ₪"
                                                : (awardRes.UnlockedCount > 0
                                                    ? $"مبروك! فتح الزبون {loyaltyAtt.Customer.FullName} هدية جديدة: {awardRes.UnlockedTitle}"
                                                    : (awardRes.WalletSpent > 0
                                                        ? $"تم خصم {awardRes.WalletSpent:F2} ₪ من محفظة {loyaltyAtt.Customer.FullName} — المتبقي في محفظته: {awardRes.NewWalletBalance:F2} ₪"
                                                        : $"تم تحديث كرت {loyaltyAtt.Customer.FullName} (نقاط: {awardRes.NewPoints} | أختام: {awardRes.NewStamps}) وتسجيل أصناف طلبه."));
                                            ToastManager.ShowSuccess(msg, "ROMA Club");
                                        });
                                    }
                                    else
                                    {
                                        Application.Current?.Dispatcher.BeginInvoke(() =>
                                        {
                                            ToastManager.ShowWarning(
                                                $"تعذر الاتصال لحظياً — تم حفظ نقاط ({loyaltyAtt.Customer.FullName}) محلياً وستُرفع للسحابة تلقائياً عند عودة الإنترنت.",
                                                "ROMA Club");
                                        });
                                    }
                                }
                                catch (Exception exLoyalty)
                                {
                                    System.Diagnostics.Debug.WriteLine($"Loyalty award failed for customer {loyaltyAtt.Customer.Id}: {exLoyalty.Message}");
                                }
                            }
                        });
                    }
                }

                if (isTakeaway)
                {
                    var existingTakeaway = ActiveTakeawayOrders.FirstOrDefault(o => o.Id == orderId);
                    if (existingTakeaway != null)
                    {
                        ActiveTakeawayOrders.Remove(existingTakeaway);
                    }
                }
                
                // Auto-Print Receipt: Honors AutoPrintOnPayment setting; opens cash drawer ONLY on Cash payments
                try
                {
                    SettingsHelper.Load();
                    string targetPrinter = SettingsHelper.Current.PrinterName;
                    if (string.IsNullOrWhiteSpace(targetPrinter))
                    {
                        targetPrinter = PrinterHelper.GetConnectedPhysicalPrinters()
                            .FirstOrDefault() ?? string.Empty;
                    }

                    // Cash 1-click checkout ALWAYS auto-prints if a real printer is available; Card/Debt follow AutoPrintOnPayment
                    bool shouldPrint = ((paymentMethod == "Cash") || SettingsHelper.Current.AutoPrintOnPayment) && !string.IsNullOrWhiteSpace(targetPrinter);

                    if (shouldPrint)
                    {
                        string badgeText = SettingsHelper.Current.ShowReceiptBadge
                            ? (!string.IsNullOrWhiteSpace(SettingsHelper.Current.ReceiptCashierBadge)
                                ? SettingsHelper.Current.ReceiptCashierBadge
                                : (isTakeaway ? "📦 فاتورة سفري (Takeaway)" : "🧾 فاتورة حساب"))
                            : "";

                        PrinterHelper.PrintReceiptDirectWithOptions(
                            tableNumber,
                            orderId,
                            cashierUsername,
                            itemsSnapshot,
                            total,
                            discountSnapshot,
                            notesSnapshot,
                            badgeText,
                            openCashDrawer: paymentMethod == "Cash",
                            requireAllPrinters: false,
                            targetPrinter);
                    }
                    else if (paymentMethod == "Cash" && !string.IsNullOrWhiteSpace(targetPrinter))
                    {
                        _ = System.Threading.Tasks.Task.Run(() => PrinterHelper.OpenCashDrawer(targetPrinter));
                    }
                }
                catch (Exception exPrint)
                {
                    System.Diagnostics.Debug.WriteLine($"Auto-print failed: {exPrint.Message}");
                }

                // Audio feedback: Play success chime on payment
                DoubleShoter.Helpers.SoundHelper.PlaySuccess();

                // Update table state in-memory instantly
                var currentTable = SelectedTable;
                if (currentTable != null)
                {
                    currentTable.Status = "Free";
                    currentTable.CurrentOrderId = null;
                }

                // Clear state cleanly including discount & notes
                ResetActiveOrderState();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء الدفع: {ex.Message}");
            }
            finally
            {
                _posSemaphore.Release();
            }
        }

        private static bool IsVirtualPrinter(string printerName) => PrinterHelper.IsVirtualPrinter(printerName);

        [RelayCommand]
        private async System.Threading.Tasks.Task CancelActiveOrder()
        {
            if (SelectedTable == null) return;

            if (SelectedTable.IsTakeaway)
            {
                var orderId = ActiveOrder?.Id;
                var orderTotal = ActiveOrderTotal;
                var confirm = MessageBox.Show($"هل أنت متأكد من إلغاء طلب السفري #{orderId}؟", "تأكيد إلغاء الطلب السفري", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                if (confirm != MessageBoxResult.Yes) return;

                await _posSemaphore.WaitAsync();
                try
                {
                    if (orderId.HasValue)
                    {
                        var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                        var cashierUsername = _mainViewModel.CurrentUser?.Username ?? "كاشير";
                        bool cancelled = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.CancelTakeawayOrder(orderId.Value));
                        if (!cancelled)
                        {
                            ToastManager.ShowWarning($"الطلب السفري #{orderId.Value} أُغلق أو أُلغي مسبقاً.", "تنبيه");
                            var doneItem = ActiveTakeawayOrders.FirstOrDefault(o => o.Id == orderId.Value);
                            if (doneItem != null) ActiveTakeawayOrders.Remove(doneItem);
                            ResetActiveOrderState();
                            return;
                        }
                        OrderLoyaltyRegistry.DetachAll(orderId.Value);
                        await System.Threading.Tasks.Task.Run(() => DatabaseHelper.LogAction(userId, cashierUsername, "إلغاء طلب سفري", $"إلغاء الطلب السفري رقم #{orderId.Value} بمبلغ {orderTotal:F2} ₪"));
                        var existing = ActiveTakeawayOrders.FirstOrDefault(o => o.Id == orderId.Value);
                        if (existing != null) ActiveTakeawayOrders.Remove(existing);
                    }

                    DoubleShoter.Helpers.SoundHelper.PlayReject();
                    ResetActiveOrderState();
                }
                finally
                {
                    _posSemaphore.Release();
                }
                return;
            }

            string confirmMsg = SelectedTable.Status == "Occupied" && ActiveOrderItems.Count > 0
                ? $"هل أنت متأكد من إلغاء طلب طاولة {SelectedTable.Number} وإخلائها؟"
                : $"هل أنت متأكد من إخلاء طاولة {SelectedTable.Number}؟";

            var result = MessageBox.Show(confirmMsg, "تأكيد إلغاء وإخلاء الطاولة", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            if (result != MessageBoxResult.Yes) return;

            await _posSemaphore.WaitAsync();
            try
            {
                // Cancel any pending debounced cloud sync for this table
                CancelPendingCloudSync(SelectedTable.Number);
                RecordLocalInteraction(SelectedTable.Number);

                var tableId = SelectedTable.Id;
                var tableNumber = SelectedTable.Number;
                var orderId = ActiveOrder?.Id;
                var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                var cashierUsername = _mainViewModel.CurrentUser?.Username ?? "كاشير";

                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.LogAction(userId, cashierUsername, "إخلاء طاولة وإلغاء طلب", $"إلغاء وإخلاء طاولة {tableNumber} وإلغاء الطلب النشط رقم {orderId}"));
                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.CancelActiveOrderAndFreeTable(tableId, orderId));
                if (orderId.HasValue) OrderLoyaltyRegistry.DetachAll(orderId.Value);

                // Play Sound
                DoubleShoter.Helpers.SoundHelper.PlayReject();

                // Update table state in-memory instantly
                var currentTable = SelectedTable;
                if (currentTable != null)
                {
                    currentTable.Status = "Free";
                    currentTable.CurrentOrderId = null;
                }

                // Clear state cleanly including discount & notes
                ResetActiveOrderState();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء إلغاء الطلب: {ex.Message}");
            }
            finally
            {
                _posSemaphore.Release();
            }
        }

        private void CalculateTotal()
        {
            double subtotal = ActiveOrderItems.Sum(item => item.Price);
            if (ActiveOrderItems.Count == 0 || subtotal <= 0)
            {
                ActiveOrderDiscount = 0;
                ActiveOrderTotal = 0;
                if (ActiveOrder != null && OrderLoyaltyRegistry.HasAttachments(ActiveOrder.Id))
                {
                    OrderLoyaltyRegistry.SetManualDiscountBaseline(ActiveOrder.Id, 0);
                }
            }
            else if (ActiveOrder != null && OrderLoyaltyRegistry.HasAttachments(ActiveOrder.Id))
            {
                var breakdown = DoubleShoter.Services.LoyaltyService.ComputeCombinedOrderDiscounts(
                    subtotal,
                    OrderLoyaltyRegistry.GetManualDiscountBaseline(ActiveOrder.Id),
                    OrderLoyaltyRegistry.GetAttachments(ActiveOrder.Id));
                ActiveOrderDiscount = breakdown.TotalDiscount;
                ActiveOrderTotal = breakdown.NetTotal;
            }
            else
            {
                if (ActiveOrderDiscount > subtotal)
                {
                    ActiveOrderDiscount = Math.Round(subtotal, 2);
                }
                ActiveOrderTotal = Math.Round(Math.Max(0, subtotal - ActiveOrderDiscount), 2);
            }
            OnPropertyChanged(nameof(ActiveOrderSubtotal));
            OnPropertyChanged(nameof(IsDiscountApplied));
            if (ActiveOrder != null && OrderLoyaltyRegistry.HasAttachments(ActiveOrder.Id))
            {
                SyncLoyaltyBannerForActiveOrder();
            }
        }

        private async System.Threading.Tasks.Task SaveActiveOrder()
        {
            if (ActiveOrder == null) return;
            var tableNumber = SelectedTable?.Number ?? 0;
            RecordLocalInteraction(tableNumber);

            var items = ActiveOrderItems.Select(i => new OrderItem
            {
                ProductId = i.ProductId,
                NameAr = i.NameAr,
                Price = i.BasePrice,
                Quantity = i.Quantity,
                Modifiers = i.Modifiers,
                SelectedSize = i.SelectedSize,
                Note = i.Note
            }).ToList();

            string json = JsonSerializer.Serialize(items);
            var orderId = ActiveOrder.Id;
            var total = ActiveOrderTotal;
            var discount = ActiveOrderDiscount;
            var notes = ActiveOrderNotes;
            var tableId = SelectedTable?.Id ?? 0;
            var cashierUsername = _mainViewModel.CurrentUser?.Username ?? "كاشير";

            // 1. Sync in-memory ActiveOrder properties immediately (0ms UI latency)
            ActiveOrder.ItemsJson = json;
            ActiveOrder.Total = total;
            ActiveOrder.Discount = discount;
            ActiveOrder.Notes = notes;

            // 2. Await local SQLite write (DatabaseHelper automatically marks unified cloud sync dirty)
            await System.Threading.Tasks.Task.Run(() => DatabaseHelper.UpdateActiveOrderItems(orderId, items, total, discount, notes));
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task OpenDiscountDialog()
        {
            if (SelectedTable == null || ActiveOrder == null || ActiveOrderItems.Count == 0)
            {
                MessageBox.Show("لا يمكن تطبيق خصم بدون وجود أصناف في الطلب.");
                return;
            }

            double subtotal = ActiveOrderItems.Sum(item => item.Price);
            var dialog = new DoubleShoter.Views.DiscountDialog(subtotal, ActiveOrderDiscount);
            dialog.Owner = Application.Current.MainWindow;
            if (dialog.ShowDialog() == true)
            {
                await _posSemaphore.WaitAsync();
                try
                {
                    if (SelectedTable == null || ActiveOrder == null)
                    {
                        ToastManager.ShowWarning("تغيّرت حالة الطاولة أثناء فتح نافذة الخصم.", "تنبيه");
                        return;
                    }
                    if (OrderLoyaltyRegistry.HasAttachments(ActiveOrder.Id))
                    {
                        var loyaltyOnly = DoubleShoter.Services.LoyaltyService.ComputeCombinedOrderDiscounts(
                            subtotal, 0, OrderLoyaltyRegistry.GetAttachments(ActiveOrder.Id));
                        double newManual = Math.Max(0, Math.Round(dialog.DiscountAmount - loyaltyOnly.TotalDiscount, 2));
                        OrderLoyaltyRegistry.SetManualDiscountBaseline(ActiveOrder.Id, newManual);
                    }
                    else
                    {
                        ActiveOrderDiscount = dialog.DiscountAmount;
                    }
                    CalculateTotal();
            OnPropertyChanged(nameof(CurrentOrderDisplayTitle));
            OnPropertyChanged(nameof(CurrentOrderBadgeText));
            OnPropertyChanged(nameof(CanTransferOrMerge));
            OnPropertyChanged(nameof(IsTakeawayActive));
                    await SaveActiveOrder();
                    
                    var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                    var cashierUsername = _mainViewModel.CurrentUser?.Username ?? "كاشير";
                    var tableNumber = SelectedTable.Number;
                    var discount = ActiveOrderDiscount;
                    await System.Threading.Tasks.Task.Run(() => DatabaseHelper.LogAction(userId, cashierUsername, "تطبيق خصم", $"تطبيق خصم بقيمة {discount:F2} ₪ على طلب طاولة {tableNumber}"));
                }
                finally
                {
                    _posSemaphore.Release();
                }
            }
        }

        async partial void OnSelectedPOSModeIndexChanged(int value)
        {
            if (value == 1)
            {
                await LoadHistoryOrders();
            }
            else if (value == 2)
            {
                await LoadDebtorsList();
            }
        }

        public async System.Threading.Tasks.Task LoadHistoryOrders()
        {
            try
            {
                var orders = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetRecentCompletedOrders(50));
                RecentOrders = new ObservableCollection<Order>(orders);
                FilterHistory();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تحميل السجل: {ex.Message}");
            }
        }

        partial void OnHistorySearchQueryChanged(string value)
        {
            FilterHistory();
        }

        private void FilterHistory()
        {
            if (string.IsNullOrWhiteSpace(HistorySearchQuery))
            {
                FilteredRecentOrders = new ObservableCollection<Order>(RecentOrders);
            }
            else
            {
                var query = HistorySearchQuery.Trim();
                var filtered = RecentOrders.Where(o => 
                    o.Id.ToString().Contains(query) || 
                    o.TableNumber.ToString().Contains(query) ||
                    o.DisplayTableNumber.ToString().Contains(query) ||
                    o.TableId.ToString().Contains(query)
                );
                FilteredRecentOrders = new ObservableCollection<Order>(filtered);
            }
        }

        [RelayCommand]
        private void ReprintOrderReceipt(Order? order)
        {
            if (order == null) return;

            try
            {
                var items = JsonSerializer.Deserialize<List<OrderItem>>(order.ItemsJson) ?? new List<OrderItem>();
                var posItems = items.Select(i => new POSOrderItem
                {
                    ProductId = i.ProductId,
                    NameAr = i.NameAr,
                    BasePrice = i.Price,
                    Quantity = i.Quantity,
                    Modifiers = i.Modifiers,
                    SelectedSize = i.SelectedSize ?? string.Empty,
                    Note = i.Note ?? string.Empty
                }).ToList();

                string badge = SettingsHelper.Current.ShowReceiptBadge
                    ? (!string.IsNullOrWhiteSpace(SettingsHelper.Current.ReceiptCashierBadge)
                        ? SettingsHelper.Current.ReceiptCashierBadge
                        : "🧾 إعادة طباعة فاتورة")
                    : string.Empty;

                // Reprints MUST go ONLY to the cashier receipt printer (NEVER Kitchen/Bar printers!)
                string cashierPrinter = SettingsHelper.Current.PrinterName;
                if (string.IsNullOrWhiteSpace(cashierPrinter) || PrinterHelper.IsVirtualPrinter(cashierPrinter))
                {
                    var kitchen = SettingsHelper.Current.KitchenPrinterName ?? string.Empty;
                    var bar = SettingsHelper.Current.BarPrinterName ?? string.Empty;
                    cashierPrinter = PrinterHelper.GetConnectedPhysicalPrinters()
                        .FirstOrDefault(p =>
                            !string.Equals(p, kitchen, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(p, bar, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
                }

                if (string.IsNullOrWhiteSpace(cashierPrinter))
                {
                    ToastManager.ShowWarning("لم يتم العثور على طابعة كاشير متصلة لإعادة طباعة الفاتورة.", "لا توجد طابعة");
                    return;
                }

                PrinterHelper.PrintReceiptDirectWithOptions(
                    order.DisplayTableNumber,
                    order.Id,
                    "إعادة طباعة",
                    posItems,
                    order.Total,
                    order.Discount,
                    order.Notes ?? string.Empty,
                    badge,
                    openCashDrawer: false,
                    requireAllPrinters: false,
                    cashierPrinter);
                ToastManager.ShowSuccess($"تمت إعادة طباعة الفاتورة #{order.Id} على طابعة الكاشير ({cashierPrinter}).", "إعادة طباعة");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تحضير الفاتورة للطباعة: {ex.Message}");
            }
        }

        #region Debts Management
        public async System.Threading.Tasks.Task LoadDebtorsList(int selectDebtorId = 0)
        {
            try
            {
                var list = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetDebtors());
                Debtors = new ObservableCollection<Debtor>(list);
                FilterDebtors();

                if (selectDebtorId > 0)
                {
                    SelectedDebtor = Debtors.FirstOrDefault(d => d.Id == selectDebtorId);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تحميل قائمة المدينين: {ex.Message}");
            }
        }

        private void FilterDebtors()
        {
            if (string.IsNullOrEmpty(DebtorSearchQuery))
            {
                FilteredDebtors = new ObservableCollection<Debtor>(Debtors);
            }
            else
            {
                var query = DebtorSearchQuery.Trim();
                var list = Debtors.Where(d => d.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || 
                                              (d.Phone != null && d.Phone.Contains(query))).ToList();
                FilteredDebtors = new ObservableCollection<Debtor>(list);
            }
        }

        partial void OnDebtorSearchQueryChanged(string value)
        {
            FilterDebtors();
        }

        async partial void OnSelectedDebtorChanged(Debtor? value)
        {
            await LoadSelectedDebtorDetails();
        }

        private async System.Threading.Tasks.Task LoadSelectedDebtorDetails()
        {
            int gen = System.Threading.Interlocked.Increment(ref _debtorLoadGeneration);

            if (SelectedDebtor == null)
            {
                SelectedDebtorDebts = new ObservableCollection<Debt>();
                SelectedDebtorPayments = new ObservableCollection<DebtPayment>();
                return;
            }

            try
            {
                var debtorId = SelectedDebtor.Id;
                var debts = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetDebtsByDebtor(debtorId));
                var payments = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.GetPaymentsByDebtor(debtorId));

                if (gen != System.Threading.Volatile.Read(ref _debtorLoadGeneration)) return;

                SelectedDebtorDebts = new ObservableCollection<Debt>(debts);
                SelectedDebtorPayments = new ObservableCollection<DebtPayment>(payments);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تحميل كشف حساب المدين: {ex.Message}");
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task AddDebtor()
        {
            string name = NewDebtorName.Trim();
            string phone = NewDebtorPhone.Trim();

            if (string.IsNullOrEmpty(name))
            {
                MessageBox.Show("الرجاء إدخال اسم المدين.", "حقل مطلوب", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                var cashierUsername = _mainViewModel.CurrentUser?.Username ?? "كاشير";
                int newId = await System.Threading.Tasks.Task.Run(() => DatabaseHelper.AddDebtor(name, string.IsNullOrEmpty(phone) ? null : phone));
                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.LogAction(userId, cashierUsername, "إضافة مدين جديد", $"إضافة حساب مدين جديد باسم '{name}' وهاتف '{phone}'"));
                
                // Clear fields
                NewDebtorName = string.Empty;
                NewDebtorPhone = string.Empty;

                // Reload and select
                await LoadDebtorsList(newId);

                MessageBox.Show($"تم تسجيل الزبون \"{name}\" بنجاح.", "تمت الإضافة", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء إضافة زبون جديد: {ex.Message}");
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task DeleteDebtor(Debtor debtor)
        {
            if (debtor == null) return;

            if (debtor.TotalOutstanding > 0.01)
            {
                MessageBox.Show("لا يمكن حذف مدين لديه ديون مستحقة غير مسددة.", "خطأ", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var confirm = MessageBox.Show(
                $"هل أنت متأكد من حذف حساب المدين \"{debtor.Name}\" نهائياً؟",
                "تأكيد الحذف",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning
            );

            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                var cashierUsername = _mainViewModel.CurrentUser?.Username ?? "كاشير";
                var debtorId = debtor.Id;
                var debtorName = debtor.Name;

                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.DeleteDebtor(debtorId));
                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.LogAction(userId, cashierUsername, "حذف مدين", $"حذف حساب المدين '{debtorName}' نهائياً"));
                SelectedDebtor = null;
                await LoadDebtorsList();
                MessageBox.Show("تم حذف حساب المدين بنجاح.", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء حذف حساب المدين: {ex.Message}");
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task RecordGeneralPayment()
        {
            if (SelectedDebtor == null) return;

            if (SelectedDebtor.TotalOutstanding <= 0.01)
            {
                MessageBox.Show("لا يوجد ديون مستحقة على هذا الزبون لسدادها.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 1. Ask for amount
            string? amountStr = DoubleShoter.Views.InputDialog.Show(
                Application.Current.MainWindow,
                $"أدخل مبلغ السداد للزبون \"{SelectedDebtor.Name}\" (الحد الأقصى {SelectedDebtor.TotalOutstanding:F2} ₪):",
                SelectedDebtor.TotalOutstanding.ToString("F2")
            );

            if (string.IsNullOrEmpty(amountStr) || !DoubleShoter.Helpers.NumberParser.TryParseDouble(amountStr, out double amount) || amount <= 0)
            {
                if (amountStr != null)
                    MessageBox.Show("الرجاء إدخال مبلغ صحيح أكبر من الصفر.");
                return;
            }

            if (amount > SelectedDebtor.TotalOutstanding + 0.01)
            {
                MessageBox.Show("لا يمكن سداد مبلغ أكبر من الدين المستحق.");
                return;
            }

            // 2. Ask for notes
            string? notes = DoubleShoter.Views.InputDialog.Show(
                Application.Current.MainWindow,
                "أدخل ملاحظات حول هذه الدفعة (اختياري):",
                "سداد دفعة دين"
            );
            if (notes == null) return; // Cancelled

            // 3. Ask for payment method
            var methodResult = MessageBox.Show(
                "هل طريقة السداد نقداً (كاش)؟\n\nاضغط [نعم] للسداد نقداً (كاش)\nاضغط [لا] للسداد بواسطة بطاقة الدفع",
                "تحديد طريقة الدفع",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question
            );

            if (methodResult == MessageBoxResult.Cancel) return;

            string paymentMethod = methodResult == MessageBoxResult.Yes ? "Cash" : "Card";

            try
            {
                // Record the payment
                int? activeShiftId = _mainViewModel.ActiveShift?.Id;
                var debtorId = SelectedDebtor.Id;
                var debtorName = SelectedDebtor.Name;
                var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                var cashierUsername = _mainViewModel.CurrentUser?.Username ?? "كاشير";

                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.RecordDebtPayment(debtorId, null, amount, paymentMethod, notes, activeShiftId));
                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.LogAction(userId, cashierUsername, "سداد دين عام", $"سداد مبلغ {amount:F2} ₪ كـ {paymentMethod} للحساب العام للمدين '{debtorName}'"));

                TriggerPendingDebtLoyaltyFlush();

                // Reload selected debtor details and debtor list
                await LoadDebtorsList(debtorId);
                
                MessageBox.Show("تم تسجيل الدفعة بنجاح وتحديث حساب الزبون.", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تسجيل الدفعة: {ex.Message}");
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task RecordDebtSpecificPayment(Debt debt)
        {
            if (debt == null || SelectedDebtor == null) return;

            if (debt.RemainingAmount <= 0.01)
            {
                MessageBox.Show("هذا الدين مسدد بالفعل.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 1. Ask for amount
            string? amountStr = DoubleShoter.Views.InputDialog.Show(
                Application.Current.MainWindow,
                $"أدخل مبلغ السداد لهذا الدين المحدد (الحد الأقصى {debt.RemainingAmount:F2} ₪):",
                debt.RemainingAmount.ToString("F2")
            );

            if (string.IsNullOrEmpty(amountStr) || !DoubleShoter.Helpers.NumberParser.TryParseDouble(amountStr, out double amount) || amount <= 0)
            {
                if (amountStr != null)
                    MessageBox.Show("الرجاء إدخال مبلغ صحيح أكبر من الصفر.");
                return;
            }

            if (amount > debt.RemainingAmount + 0.01)
            {
                MessageBox.Show("لا يمكن سداد مبلغ أكبر من المتبقي للفاتورة.");
                return;
            }

            // 2. Ask for notes
            string? notes = DoubleShoter.Views.InputDialog.Show(
                Application.Current.MainWindow,
                "أدخل ملاحظات حول هذه الدفعة (اختياري):",
                $"سداد جزء من فاتورة طلب #{debt.OrderId}"
            );
            if (notes == null) return; // Cancelled

            // 3. Ask for payment method
            var methodResult = MessageBox.Show(
                "هل طريقة السداد نقداً (كاش)؟\n\nاضغط [نعم] للسداد نقداً (كاش)\nاضغط [لا] للسداد بواسطة بطاقة الدفع",
                "تحديد طريقة الدفع",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question
            );

            if (methodResult == MessageBoxResult.Cancel) return;

            string paymentMethod = methodResult == MessageBoxResult.Yes ? "Cash" : "Card";

            try
            {
                int? activeShiftId = _mainViewModel.ActiveShift?.Id;
                var debtorId = SelectedDebtor.Id;
                var debtorName = SelectedDebtor.Name;
                var debtId = debt.Id;
                var orderId = debt.OrderId;
                var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                var cashierUsername = _mainViewModel.CurrentUser?.Username ?? "كاشير";

                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.RecordDebtPayment(debtorId, debtId, amount, paymentMethod, notes, activeShiftId));
                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.LogAction(userId, cashierUsername, "سداد دين محدد", $"سداد دين محدد للطلب #{orderId} بقيمة {amount:F2} ₪ كـ {paymentMethod} للمدين '{debtorName}'"));

                TriggerPendingDebtLoyaltyFlush();

                // Reload selected debtor details and debtor list
                await LoadDebtorsList(debtorId);

                MessageBox.Show("تم تسجيل دفعة الدين المحددة بنجاح.", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تسجيل الدفعة: {ex.Message}");
            }
        }

        private static void TriggerPendingDebtLoyaltyFlush()
        {
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    if (DatabaseHelper.GetPendingLoyaltyAwards(1).Count == 0) return;
                    int awarded = await DoubleShoter.Services.LoyaltyService.Instance.ProcessPendingAwardsQueueAsync();
                    if (awarded > 0)
                    {
                        Application.Current?.Dispatcher.BeginInvoke(() =>
                            ToastManager.ShowSuccess(
                                $"تم منح نقاط ROMA Club المستحقة تلقائياً لـ {awarded} فاتورة دين بعد سدادها بالكامل!",
                                "ROMA Club"));
                    }
                }
                catch { }
            });
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task DeleteDebtPayment(DebtPayment payment)
        {
            if (payment == null || SelectedDebtor == null) return;

            var confirm = MessageBox.Show(
                $"هل أنت متأكد من التراجع عن دفعة السداد بقيمة {payment.AmountPaid:F2} ₪ وإعادتها كدين مستحق؟",
                "تأكيد التراجع عن الدفعة",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No,
                MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading
            );

            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                var paymentId = payment.Id;
                var amountPaid = payment.AmountPaid;
                var debtorId = SelectedDebtor.Id;
                var debtorName = SelectedDebtor.Name;
                var userId = _mainViewModel.CurrentUser?.Id ?? 1;
                var cashierUsername = _mainViewModel.CurrentUser?.Username ?? "كاشير";

                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.DeleteDebtPayment(paymentId));
                await System.Threading.Tasks.Task.Run(() => DatabaseHelper.LogAction(userId, cashierUsername, "تراجع عن سداد دين", $"التراجع عن سداد دفعة دين بقيمة {amountPaid:F2} ₪ للمدين '{debtorName}'"));

                // Reload selected debtor details and debtor list
                await LoadDebtorsList(debtorId);

                MessageBox.Show("تم التراجع عن الدفعة بنجاح وإعادتها كدين مستحق على الزبون.", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء التراجع عن الدفعة: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        #endregion
    }

    public partial class ModifierOption : ObservableObject
    {
        public string Name { get; set; } = string.Empty;

        [ObservableProperty]
        private bool _isSelected;
    }

    public partial class POSOrderItem : ObservableObject
    {
        public int ProductId { get; set; }
        public bool IsEditableItem => ProductId > 0;
        public string NameAr { get; set; } = string.Empty;
        public double BasePrice { get; set; }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Price))]
        private int _quantity;

        [ObservableProperty]
        private string _modifiers = string.Empty;

        [ObservableProperty]
        private string _selectedSize = string.Empty;

        [ObservableProperty]
        private string _note = string.Empty;

        public double Price => BasePrice * Quantity;
    }
}
