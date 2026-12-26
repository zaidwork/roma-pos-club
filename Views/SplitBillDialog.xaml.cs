using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DoubleShoter.DataAccess;
using DoubleShoter.Models;
using DoubleShoter.Services;
using DoubleShoter.ViewModels;
using DoubleShoter.Helpers;

namespace DoubleShoter.Views
{
    public sealed class SplitCustomerOption
    {
        public OrderLoyaltyAttachment? Attachment { get; init; }
        public List<CustomerReward> AvailableRewards { get; set; } = new();
        public string DisplayLabel { get; init; } = string.Empty;
    }

    public sealed record SplitFinancialResult(
        double PaidTotal,
        double PaidDiscount,
        double RemainingTotal,
        double RemainingDiscount,
        double RemainingManualBaseline,
        double WalletSpent = 0);

    public partial class SplitBillDialog : Window
    {
        private readonly Table _table;
        private readonly Order _order;
        private readonly int _cashierId;
        private readonly string _cashierName;
        private readonly double _originalTotal;
        private readonly double _manualDiscountBaseline;
        private readonly List<OrderLoyaltyAttachment> _initialTableAttachments;
        private readonly HashSet<long> _preAttachedCustomerIds;
        private readonly List<SplitCustomerOption> _customerOptions = new();
        private readonly DualChannelBarcodeScanner _splitScanner = new(maxInterKeyMs: 95, dedupCooldownMs: 650);
        private int _lookupGeneration = 0;
        private readonly System.Diagnostics.Stopwatch _scannerClock = System.Diagnostics.Stopwatch.StartNew();
        private readonly System.Windows.Threading.DispatcherTimer _scannerIdleTimer;

        private List<SplitBillItem> _splitItems = new();
        private SplitCustomerOption? _selectedSplitCustomer;
        private CustomerReward? _selectedSplitReward;
        private bool _useSplitWallet = false;

        public long? CreditedCustomerId { get; private set; }
        public bool CompletedEntireOrder { get; private set; }
        public double RemainingManualBaseline { get; private set; }

        public SplitBillDialog(Table table, Order order, int cashierId, List<OrderLoyaltyAttachment>? tableAttachments = null, double? manualDiscountBaseline = null)
        {
            InitializeComponent();
            _table = table;
            _order = order;
            _cashierId = cashierId;
            _originalTotal = order.Total;
            _initialTableAttachments = tableAttachments?.ToList() ?? new List<OrderLoyaltyAttachment>();
            _preAttachedCustomerIds = _initialTableAttachments.Select(a => a.Customer.Id).ToHashSet();
            _manualDiscountBaseline = manualDiscountBaseline.HasValue
                ? Math.Max(0, Math.Round(manualDiscountBaseline.Value, 2))
                : (_initialTableAttachments.Count > 0 ? 0.0 : Math.Max(0, Math.Round(order.Discount, 2)));
            RemainingManualBaseline = _manualDiscountBaseline;

            // Fetch cashier username
            var user = DatabaseHelper.GetUsers().FirstOrDefault(u => u.Id == cashierId);
            _cashierName = user?.Username ?? "كاشير";

            HeaderTextBlock.Text = _table.IsTakeaway
                ? $"تقسيم الفاتورة - طلب سفري #{_order.Id}"
                : $"تقسيم الفاتورة - طاولة {_table.Number}";
            OrderTotalTextBlock.Text = $"{_originalTotal:F2} ₪";

            // Setup built-in laser barcode scanner right inside SplitBillDialog
            _scannerIdleTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(180)
            };
            _scannerIdleTimer.Tick += (_, _) =>
            {
                _scannerIdleTimer.Stop();
                _splitScanner.TryFlushIdle(_scannerClock.ElapsedMilliseconds);
            };
            PreviewKeyDown += SplitDialog_PreviewKeyDown;
            PreviewTextInput += SplitDialog_PreviewTextInput;
            _splitScanner.BarcodeScanned += OnSplitBarcodeScanned;
            Closed += (_, _) => _scannerIdleTimer.Stop();

            // Populate customer selector with any cards already attached to the table
            _customerOptions.Add(new SplitCustomerOption
            {
                Attachment = null,
                DisplayLabel = "بدون كرت زبون لهذا الجزء"
            });

            if (tableAttachments != null)
            {
                foreach (var att in tableAttachments)
                {
                    _customerOptions.Add(BuildCustomerOption(att, att.SelectedReward != null ? new List<CustomerReward> { att.SelectedReward } : new List<CustomerReward>()));
                }
            }

            SplitCustomerCombo.ItemsSource = _customerOptions;
            SplitCustomerCombo.SelectedIndex = _customerOptions.Count > 1 ? 1 : 0;

            LoadItems();
        }

        private static SplitCustomerOption BuildCustomerOption(OrderLoyaltyAttachment att, List<CustomerReward> rewards)
        {
            string badge = att.Customer.HasAutoDiscount ? $" • {att.Customer.AutoDiscountBadgeText}" : string.Empty;
            return new SplitCustomerOption
            {
                Attachment = att,
                AvailableRewards = rewards,
                DisplayLabel = $"{att.Customer.FullName} ({att.Customer.CardCode}){badge}"
            };
        }

        private void SplitDialog_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            long nowMs = _scannerClock.ElapsedMilliseconds;
            var actualKey = BarcodeScannerBuffer.ResolveActualKey(e);
            if (_splitScanner.FeedKeyDown(actualKey, Keyboard.Modifiers, nowMs))
            {
                _scannerIdleTimer.Stop();
                e.Handled = true;
                return;
            }
            _scannerIdleTimer.Stop();
            if (_splitScanner.HasPendingInput)
            {
                _scannerIdleTimer.Interval = _splitScanner.HasCompleteExplicitCardCode
                    ? TimeSpan.FromMilliseconds(55)
                    : TimeSpan.FromMilliseconds(180);
                _scannerIdleTimer.Start();
            }
        }

        private void SplitDialog_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Text)) return;
            long nowMs = _scannerClock.ElapsedMilliseconds;
            if (_splitScanner.FeedTextInput(e.Text, nowMs))
            {
                _scannerIdleTimer.Stop();
                e.Handled = true;
                return;
            }
            _scannerIdleTimer.Stop();
            if (_splitScanner.HasPendingInput)
            {
                _scannerIdleTimer.Interval = _splitScanner.HasCompleteExplicitCardCode
                    ? TimeSpan.FromMilliseconds(55)
                    : TimeSpan.FromMilliseconds(180);
                _scannerIdleTimer.Start();
            }
        }

        private void OnSplitBarcodeScanned(string cardCode)
        {
            _scannerIdleTimer.Stop();
            // Strip accidental barcode burst digits injected into CustomAmountTextBox
            if (Keyboard.FocusedElement is TextBox focusedTextBox)
            {
                string cleaned = DualChannelBarcodeScanner.StripScannedSuffix(focusedTextBox.Text, cardCode);
                if (!string.Equals(cleaned, focusedTextBox.Text, StringComparison.Ordinal))
                {
                    focusedTextBox.Text = cleaned;
                    focusedTextBox.CaretIndex = cleaned.Length;
                }
            }
            Dispatcher.BeginInvoke(async () => await LookupAndAttachSplitCustomerAsync(cardCode));
        }

        private async void ScanCustomerForSplit_Click(object sender, RoutedEventArgs e)
        {
            string? query = InputDialog.Show(
                this,
                "امسح كرت الزبون بالليزر أو أدخل رقم الجوال / كود الكرت (RM-...) لربطه بهذا الجزء من الفاتورة:",
                "");
            if (!string.IsNullOrWhiteSpace(query))
            {
                await LookupAndAttachSplitCustomerAsync(query.Trim());
            }
        }

        private async System.Threading.Tasks.Task LookupAndAttachSplitCustomerAsync(string query)
        {
            int gen = System.Threading.Interlocked.Increment(ref _lookupGeneration);

            // 0ms instant attach from memory cache while live refresh runs
            var cached = LoyaltyService.Instance.TryGetCachedScanDetail(query);
            if (cached != null)
            {
                ApplySplitCustomerDetail(cached);
                SoundHelper.PlaySuccess();
            }
            else
            {
                SplitLoyaltyInfoText.Text = "جاري البحث السريع عن كرت الزبون...";
            }

            try
            {
                var detail = await LoyaltyService.Instance.LookupCustomerByScanOrQueryAsync(query);
                if (gen != System.Threading.Volatile.Read(ref _lookupGeneration)) return;
                if (detail == null)
                {
                    if (cached == null) SplitLoyaltyInfoText.Text = $"لم يتم العثور على زبون مطابق لـ ({query}).";
                    else SplitLoyaltyInfoText.Text = "تعذر تحديث بيانات الزبون من السحابة — تم استخدام آخر رصيد محفوظ.";
                    return;
                }

                ApplySplitCustomerDetail(detail);
                if (cached == null) SoundHelper.PlaySuccess();
            }
            catch (Exception ex)
            {
                if (gen != System.Threading.Volatile.Read(ref _lookupGeneration)) return;
                if (cached == null) SplitLoyaltyInfoText.Text = $"تعذر الاتصال بالسحابة: {ex.Message}";
            }
        }

        private void ApplySplitCustomerDetail(LoyaltyCustomerDetail detail)
        {
            var availableRewards = detail.Rewards.Where(r => r.IsAvailable).ToList();
            var existing = _customerOptions.FirstOrDefault(o => o.Attachment?.Customer.Id == detail.Customer.Id);
            if (existing != null)
            {
                existing.Attachment!.Customer = detail.Customer;
                existing.AvailableRewards = availableRewards;
                SplitCustomerCombo.SelectedItem = existing;
            }
            else
            {
                var newOpt = BuildCustomerOption(new OrderLoyaltyAttachment
                {
                    Customer = detail.Customer,
                    ScannedAt = DateTimeOffset.UtcNow
                }, availableRewards);
                _customerOptions.Add(newOpt);
                SplitCustomerCombo.ItemsSource = null;
                SplitCustomerCombo.ItemsSource = _customerOptions;
                SplitCustomerCombo.SelectedItem = newOpt;
            }

            RefreshSplitRewardUi();
            UpdateTotals();
        }

        private void SplitCustomerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _selectedSplitCustomer = SplitCustomerCombo.SelectedItem as SplitCustomerOption;
            _selectedSplitReward = _selectedSplitCustomer?.Attachment?.SelectedReward;
            _useSplitWallet = _selectedSplitCustomer?.Attachment?.UseWalletBalance == true &&
                              (_selectedSplitCustomer?.Attachment?.Customer?.WalletBalance ?? 0) > 0.001;
            RefreshSplitRewardUi();
            UpdateTotals();
        }

        private void SplitRewardCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _selectedSplitReward = (SplitRewardCombo.SelectedItem as RewardChoiceOption)?.Reward;
            UpdateTotals();
        }

        private void SplitUseWalletCheck_Changed(object sender, RoutedEventArgs e)
        {
            _useSplitWallet = SplitUseWalletCheck?.IsChecked == true;
            UpdateTotals();
        }

        private void RefreshSplitRewardUi()
        {
            if (SplitLoyaltyInfoText == null || SplitRewardBox == null) return;

            var att = _selectedSplitCustomer?.Attachment;
            if (att == null)
            {
                SplitLoyaltyInfoText.Text = "امسح باركود الزبون بالليزر مباشرة لتطبيق خصمه ونقاطه على هذا الجزء";
                SplitRewardBox.Visibility = Visibility.Collapsed;
                if (SplitUseWalletCheck != null)
                {
                    SplitUseWalletCheck.IsChecked = false;
                    SplitUseWalletCheck.Visibility = Visibility.Collapsed;
                }
                _selectedSplitReward = null;
                _useSplitWallet = false;
                return;
            }

            string discInfo = att.Customer.HasAutoDiscount
                ? $" • خصم VIP تلقائي: {att.Customer.AutoDiscountBadgeText}"
                : string.Empty;
            string walletInfo = att.Customer.WalletBalance > 0.001
                ? $" | المحفظة: {att.Customer.WalletBalance:F2} ₪"
                : string.Empty;
            SplitLoyaltyInfoText.Text = $"مربوط: {att.Customer.FullName} ({att.Customer.Points} نقطة{walletInfo}){discInfo}";

            if (SplitUseWalletCheck != null)
            {
                if (att.Customer.WalletBalance > 0.001)
                {
                    SplitUseWalletCheck.Content = $"خصم من رصيد المحفظة ({att.Customer.WalletBalance:F2} ₪)";
                    SplitUseWalletCheck.IsChecked = _useSplitWallet;
                    SplitUseWalletCheck.Visibility = Visibility.Visible;
                }
                else
                {
                    SplitUseWalletCheck.IsChecked = false;
                    SplitUseWalletCheck.Visibility = Visibility.Collapsed;
                    _useSplitWallet = false;
                }
            }

            var rewards = _selectedSplitCustomer!.AvailableRewards;
            if (rewards.Count > 0)
            {
                var choices = new List<RewardChoiceOption>
                {
                    new() { Reward = null, DisplayLabel = "بدون استخدام هدية الآن" }
                };
                choices.AddRange(rewards.Select(r => new RewardChoiceOption { Reward = r, DisplayLabel = r.SummaryLine }));
                SplitRewardCombo.ItemsSource = choices;
                SplitRewardCombo.SelectedIndex = _selectedSplitReward != null
                    ? Math.Max(0, choices.FindIndex(c => c.Reward?.Id == _selectedSplitReward.Id))
                    : 0;
                SplitRewardBox.Visibility = Visibility.Visible;
            }
            else
            {
                SplitRewardCombo.ItemsSource = null;
                SplitRewardBox.Visibility = Visibility.Collapsed;
            }
        }

        private void LoadItems()
        {
            try
            {
                var items = JsonSerializer.Deserialize<List<OrderItem>>(_order.ItemsJson) ?? new List<OrderItem>();
                // Filter out previous virtual/partial payment items (where ProductId <= 0) from selection list
                _splitItems = items.Where(item => item.ProductId > 0).Select(item => new SplitBillItem(item, UpdateTotals)).ToList();
                ItemsListView.ItemsSource = _splitItems;
                UpdateTotals();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تحميل عناصر الفاتورة: {ex.Message}");
            }
        }

        /// <summary>
        /// Pure, exact accounting calculator for item-based bill splits:
        /// - Separates manual cashier discount (pro-rated across items) from customer VIP/gift discounts.
        /// - Prevents a redeemed customer gift (e.g. 15 ILS FreeDrink) from ever leaking onto remaining table items!
        /// - Only caps remainingTotal by originalOrderTotal when ACTUAL prior partial-payment credit rows exist.
        /// </summary>
        public static SplitFinancialResult CalculateItemSplitFinancials(
            double rawPaid,
            double rawAll,
            double originalOrderTotal,
            double manualDiscountBaseline,
            OrderLoyaltyAttachment? splitCustomer,
            CustomerReward? splitReward,
            IReadOnlyList<OrderLoyaltyAttachment>? remainingTableAttachments,
            bool hasPreviousPartialCredits = false,
            bool useSplitWallet = false,
            double maxSplitWalletCap = 0)
        {
            double cleanPaid = double.IsFinite(rawPaid) && rawPaid > 0 ? Math.Round(rawPaid, 2) : 0;
            double cleanAll = double.IsFinite(rawAll) && rawAll > 0 ? Math.Round(rawAll, 2) : 0;
            double cleanManual = double.IsFinite(manualDiscountBaseline) && manualDiscountBaseline > 0
                ? Math.Round(manualDiscountBaseline, 2)
                : 0;

            double propManual = (cleanManual > 0 && cleanAll > 0)
                ? Math.Round(Math.Min(cleanManual, cleanManual * (cleanPaid / cleanAll)), 2)
                : 0;

            double paidDiscount;
            double walletSpent = 0;
            if (splitCustomer != null && cleanPaid > 0)
            {
                var splitAtt = new OrderLoyaltyAttachment
                {
                    Customer = splitCustomer.Customer,
                    SelectedReward = splitReward,
                    UseWalletBalance = useSplitWallet,
                    MaxWalletBalanceSnapshot = maxSplitWalletCap
                };
                var paidBd = LoyaltyService.ComputeCombinedOrderDiscounts(cleanPaid, propManual, new[] { splitAtt });
                paidDiscount = paidBd.TotalDiscount;
                walletSpent = paidBd.WalletDiscount;
            }
            else
            {
                paidDiscount = Math.Round(Math.Min(cleanPaid, propManual), 2);
            }

            double paidTotal = Math.Round(Math.Max(0, cleanPaid - paidDiscount), 2);
            if (hasPreviousPartialCredits && originalOrderTotal >= 0)
            {
                // Cap paidTotal at remaining order balance so mixed custom + item splits never overcharge!
                paidTotal = Math.Round(Math.Min(paidTotal, originalOrderTotal), 2);
            }
            double remainingManual = Math.Max(0, Math.Round(cleanManual - propManual, 2));
            double rawRemaining = Math.Max(0, Math.Round(cleanAll - cleanPaid, 2));

            double remainingDiscount = rawRemaining > 0
                ? LoyaltyService.ComputeCombinedOrderDiscounts(rawRemaining, remainingManual, remainingTableAttachments).TotalDiscount
                : 0;
            double remainingTotal = Math.Max(0, Math.Round(rawRemaining - remainingDiscount, 2));

            // Keep consistent ONLY when actual previous custom-amount partial credit lines (ProductId <= 0, Price < 0) exist
            if (hasPreviousPartialCredits && cleanAll > 0 && rawRemaining > 0)
            {
                double maxRemainingByBalance = Math.Max(0, Math.Round(originalOrderTotal - paidTotal, 2));
                if (remainingTotal > maxRemainingByBalance + 0.01)
                {
                    remainingTotal = maxRemainingByBalance;
                }
            }

            return new SplitFinancialResult(paidTotal, paidDiscount, remainingTotal, remainingDiscount, remainingManual, walletSpent);
        }

        private SplitFinancialResult ComputeSplitFinancials(double rawPaid, double rawAll)
        {
            var splitAtt = _selectedSplitCustomer?.Attachment;
            var remainingCards = _initialTableAttachments
                .Where(a => splitAtt == null || a.Customer.Id != splitAtt.Customer.Id)
                .ToList();

            bool hasPrevCredits = false;
            try
            {
                var origItems = JsonSerializer.Deserialize<List<OrderItem>>(_order.ItemsJson) ?? new List<OrderItem>();
                hasPrevCredits = origItems.Any(i => i.ProductId <= 0 && i.Price < 0);
            }
            catch { }

            return CalculateItemSplitFinancials(
                rawPaid,
                rawAll,
                _originalTotal,
                _manualDiscountBaseline,
                splitAtt,
                _selectedSplitReward,
                remainingCards,
                hasPrevCredits,
                _useSplitWallet,
                splitAtt?.MaxWalletBalanceSnapshot ?? 0);
        }

        private void UpdateTotals()
        {
            if (SplitTabControl == null) return;

            double selectedTotal = 0;
            double splitDiscount = 0;
            double remainingTotal = _originalTotal;

            if (SplitTabControl.SelectedIndex == 0)
            {
                // Mode 0: Split by Items
                double rawSelected = _splitItems.Where(i => i.IsSelected).Sum(i => i.TotalPrice);
                double rawAll = _splitItems.Sum(i => i.Price * i.MaxQuantity);
                var calc = ComputeSplitFinancials(rawSelected, rawAll);
                selectedTotal = calc.PaidTotal;
                splitDiscount = calc.PaidDiscount;
                remainingTotal = calc.RemainingTotal;
            }
            else if (SplitTabControl.SelectedIndex == 1)
            {
                // Mode 1: Split by Custom Amount
                if (CustomAmountTextBox != null && DoubleShoter.Helpers.NumberParser.TryParseDouble(CustomAmountTextBox.Text, out double customVal))
                {
                    double rawAmount = Math.Min(customVal, _originalTotal);
                    var selectedAtt = _selectedSplitCustomer?.Attachment;
                    bool isPreAttached = selectedAtt != null && _preAttachedCustomerIds.Contains(selectedAtt.Customer.Id);
                    if (selectedAtt != null && rawAmount > 0 && !isPreAttached)
                    {
                        var splitAtt = new OrderLoyaltyAttachment
                        {
                            Customer = selectedAtt.Customer,
                            SelectedReward = _selectedSplitReward,
                            UseWalletBalance = _useSplitWallet
                        };
                        var custBreakdown = LoyaltyService.ComputeCombinedOrderDiscounts(rawAmount, 0, new[] { splitAtt });
                        splitDiscount = custBreakdown.TotalDiscount;
                        selectedTotal = custBreakdown.NetTotal;
                        remainingTotal = Math.Max(0, Math.Round(_originalTotal - rawAmount, 2));
                    }
                    else if (selectedAtt != null && rawAmount > 0 && _useSplitWallet && !selectedAtt.UseWalletBalance && selectedAtt.Customer.WalletBalance > 0.001)
                    {
                        double wDisc = Math.Round(Math.Min(rawAmount, selectedAtt.Customer.WalletBalance), 2);
                        splitDiscount = wDisc;
                        selectedTotal = Math.Max(0, Math.Round(rawAmount - wDisc, 2));
                        remainingTotal = Math.Max(0, Math.Round(_originalTotal - rawAmount, 2));
                    }
                    else
                    {
                        selectedTotal = rawAmount;
                        remainingTotal = Math.Max(0, Math.Round(_originalTotal - rawAmount, 2));
                    }
                }
            }

            if (SplitDiscountTextBlock != null)
            {
                if (splitDiscount > 0.001)
                {
                    SplitDiscountTextBlock.Text = $"خصم مطبّق على هذا الجزء: -{splitDiscount:F2} ₪";
                    SplitDiscountTextBlock.Visibility = Visibility.Visible;
                }
                else
                {
                    SplitDiscountTextBlock.Text = string.Empty;
                    SplitDiscountTextBlock.Visibility = Visibility.Collapsed;
                }
            }

            SelectedTotalTextBlock.Text = $"{selectedTotal:F2} ₪";
            RemainingTotalTextBlock.Text = $"{remainingTotal:F2} ₪";
        }

        private void Decrement_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is SplitBillItem item)
            {
                item.SelectedQuantity--;
            }
        }

        private void Increment_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is SplitBillItem item)
            {
                item.SelectedQuantity++;
            }
        }

        private void PayCash_Click(object sender, RoutedEventArgs e)
        {
            ProcessCheckout("Cash");
        }

        private void PayCard_Click(object sender, RoutedEventArgs e)
        {
            ProcessCheckout("Card");
        }

        private void PayDebt_Click(object sender, RoutedEventArgs e)
        {
            ProcessCheckout("Debt");
        }

        private void ProcessCheckout(string paymentMethod)
        {
            double paidTotal = 0;
            double paidDiscount = 0;
            double splitWalletSpent = 0;
            double remainingDiscount = _order.Discount;
            var paidItemsList = new List<OrderItem>();
            var remainingItemsList = new List<OrderItem>();
            double remainingTotal = 0;

            if (SplitTabControl.SelectedIndex == 0)
            {
                // Mode 0: Split by Items (preserve SelectedSize & Note)
                paidItemsList = _splitItems
                    .Where(i => i.IsSelected && i.SelectedQuantity > 0)
                    .Select(i => new OrderItem
                    {
                        ProductId = i.OriginalItem.ProductId,
                        NameAr = i.OriginalItem.NameAr,
                        Quantity = i.SelectedQuantity,
                        Price = i.OriginalItem.Price,
                        Modifiers = i.OriginalItem.Modifiers,
                        SelectedSize = i.OriginalItem.SelectedSize ?? string.Empty,
                        Note = i.OriginalItem.Note ?? string.Empty
                    })
                    .ToList();

                if (paidItemsList.Count == 0)
                {
                    MessageBox.Show("الرجاء اختيار عنصر واحد على الأقل ودفع كمية أكبر من الصفر.");
                    return;
                }

                double rawPaid = paidItemsList.Sum(i => i.Quantity * i.Price);
                double rawAll = _splitItems.Sum(i => i.Price * i.MaxQuantity);
                var calc = ComputeSplitFinancials(rawPaid, rawAll);
                paidDiscount = calc.PaidDiscount;
                paidTotal = calc.PaidTotal;
                splitWalletSpent = calc.WalletSpent;
                remainingDiscount = calc.RemainingDiscount;
                remainingTotal = calc.RemainingTotal;
                RemainingManualBaseline = calc.RemainingManualBaseline;

                foreach (var item in _splitItems)
                {
                    int remQty = item.MaxQuantity - item.SelectedQuantity;
                    if (remQty > 0)
                    {
                        remainingItemsList.Add(new OrderItem
                        {
                            ProductId = item.OriginalItem.ProductId,
                            NameAr = item.OriginalItem.NameAr,
                            Quantity = remQty,
                            Price = item.OriginalItem.Price,
                            Modifiers = item.OriginalItem.Modifiers,
                            SelectedSize = item.OriginalItem.SelectedSize ?? string.Empty,
                            Note = item.OriginalItem.Note ?? string.Empty
                        });
                    }
                }

                // Add original negative/discount items back to remainingItemsList to preserve them
                var originalItems = JsonSerializer.Deserialize<List<OrderItem>>(_order.ItemsJson) ?? new List<OrderItem>();
                foreach (var originalItem in originalItems)
                {
                    if (originalItem.ProductId <= 0)
                    {
                        remainingItemsList.Add(originalItem);
                    }
                }
            }
            else
            {
                // Mode 1: Split by Custom Amount
                if (CustomAmountTextBox == null || !DoubleShoter.Helpers.NumberParser.TryParseDouble(CustomAmountTextBox.Text, out paidTotal) || paidTotal <= 0)
                {
                    MessageBox.Show("الرجاء إدخال مبلغ صحيح أكبر من الصفر.");
                    return;
                }

                if (paidTotal > _originalTotal + 0.001)
                {
                    MessageBox.Show($"المبلغ المدخل ({paidTotal:F2} ₪) يتجاوز الحساب الكلي للطاولة ({_originalTotal:F2} ₪).");
                    return;
                }

                double rawCustom = Math.Min(paidTotal, _originalTotal);
                var selectedAtt = _selectedSplitCustomer?.Attachment;
                bool isPreAttached = selectedAtt != null && _preAttachedCustomerIds.Contains(selectedAtt.Customer.Id);
                if (selectedAtt != null && rawCustom > 0 && !isPreAttached)
                {
                    var splitAtt = new OrderLoyaltyAttachment
                    {
                        Customer = selectedAtt.Customer,
                        SelectedReward = _selectedSplitReward,
                        UseWalletBalance = _useSplitWallet
                    };
                    var custBreakdown = LoyaltyService.ComputeCombinedOrderDiscounts(rawCustom, 0, new[] { splitAtt });
                    paidDiscount = custBreakdown.TotalDiscount;
                    splitWalletSpent = custBreakdown.WalletDiscount;
                    paidTotal = custBreakdown.NetTotal;
                    remainingTotal = Math.Max(0, Math.Round(_originalTotal - rawCustom, 2));
                }
                else
                {
                    if (selectedAtt != null && rawCustom > 0 && _useSplitWallet && !selectedAtt.UseWalletBalance && selectedAtt.Customer.WalletBalance > 0.001)
                    {
                        splitWalletSpent = Math.Round(Math.Min(rawCustom, selectedAtt.Customer.WalletBalance), 2);
                        paidDiscount = splitWalletSpent;
                        paidTotal = Math.Max(0, Math.Round(rawCustom - splitWalletSpent, 2));
                    }
                    else
                    {
                        paidTotal = rawCustom;
                        if (selectedAtt != null && selectedAtt.UseWalletBalance && remainingTotal <= 0.01)
                        {
                            splitWalletSpent = Math.Max(0, selectedAtt.WalletAmountToSpend);
                        }
                    }
                    remainingTotal = Math.Max(0, Math.Round(_originalTotal - rawCustom, 2));
                    if (remainingTotal <= 0.01)
                    {
                        paidDiscount = Math.Max(paidDiscount, _order.Discount);
                        remainingDiscount = 0;
                        RemainingManualBaseline = 0;
                        if (selectedAtt != null && selectedAtt.UseWalletBalance && splitWalletSpent <= 0)
                        {
                            splitWalletSpent = Math.Max(0, selectedAtt.WalletAmountToSpend);
                        }
                    }
                    else if (isPreAttached && _order.Discount > 0.01)
                    {
                        // Preserve pre-attached VIP/gift discount on the remaining balance when that customer is detached!
                        remainingDiscount = Math.Round(_order.Discount, 2);
                        RemainingManualBaseline = Math.Round(_order.Discount, 2);
                    }
                }

                // Create a virtual order item for the paid portion
                paidItemsList.Add(new OrderItem
                {
                    ProductId = 0,
                    NameAr = "دفع جزئي من الحساب",
                    Quantity = 1,
                    Price = rawCustom,
                    Modifiers = ""
                });

                // The remaining items are the original items, plus the new negative credit line for the gross share settled
                remainingItemsList = JsonSerializer.Deserialize<List<OrderItem>>(_order.ItemsJson) ?? new List<OrderItem>();
                remainingItemsList.Add(new OrderItem
                {
                    ProductId = 0,
                    NameAr = "خصم دفعة جزئية سابقة",
                    Quantity = 1,
                    Price = -rawCustom,
                    Modifiers = ""
                });
            }

            // If remaining total is 0 (or close to it), clear remainingItemsList ONLY when:
            // - custom-amount split fully settled the balance, OR
            // - no real unpaid items remain on the table (prevents unredeemed rewards from giving real items free!)
            bool hasRealRemainingItems = remainingItemsList.Any(i => i.ProductId > 0);
            bool isCustomSplit = SplitTabControl.SelectedIndex != 0;
            bool shouldCloseOrder = remainingTotal <= 0.01 && (isCustomSplit || !hasRealRemainingItems);
            if (shouldCloseOrder)
            {
                remainingItemsList.Clear();
                remainingTotal = 0;
                remainingDiscount = 0;
            }
            else if (remainingTotal <= 0.01 && hasRealRemainingItems)
            {
                // Keep real unpaid items on table so the remaining customer's reward is properly redeemed on their own checkout
                remainingTotal = 0.02;
            }

            string paidItemsJson = JsonSerializer.Serialize(paidItemsList);
            string remainingItemsJson = JsonSerializer.Serialize(remainingItemsList);

            // Handle Debt payment type by asking for debtor details
            int? debtorId = null;
            string? debtNotes = null;
            string debtorName = "";

            if (paymentMethod == "Debt")
            {
                var debtorDialog = new SelectDebtorDialog();
                debtorDialog.Owner = this;
                if (debtorDialog.ShowDialog() == true && debtorDialog.SelectedDebtor != null)
                {
                    debtorId = debtorDialog.SelectedDebtor.Id;
                    debtNotes = debtorDialog.DebtNotes;
                    debtorName = debtorDialog.SelectedDebtor.Name;
                }
                else
                {
                    return; // Abort payment
                }
            }

            // Confirmation message
            string methodAr = paymentMethod == "Cash" ? "نقداً (كاش)" : (paymentMethod == "Card" ? "بطاقة" : $"دين على ذمة {debtorName}");
            var confirmMsg = $"هل أنت متأكد من دفع مبلغ {paidTotal:F2} ₪ باستخدام {methodAr}؟";
            var result = MessageBox.Show(confirmMsg, "تأكيد الدفع الجزئي", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            if (result != MessageBoxResult.Yes) return;

            try
            {
                var splitCustomerAtt = _selectedSplitCustomer?.Attachment;
                bool isDebtSplit = string.Equals(paymentMethod, "Debt", StringComparison.OrdinalIgnoreCase);
                int tableNumForLog = _table.IsTakeaway ? 0 : _table.Number;
                string? deferredDebtLoyaltyJson = null;

                if (isDebtSplit && splitCustomerAtt != null)
                {
                    deferredDebtLoyaltyJson = JsonSerializer.Serialize(new List<DeferredDebtLoyaltyEntry>
                    {
                        new()
                        {
                            CustomerId = splitCustomerAtt.Customer.Id,
                            FullName = splitCustomerAtt.Customer.FullName,
                            CardCode = splitCustomerAtt.Customer.CardCode,
                            ShareTotal = paidTotal,
                            TableNumber = tableNumForLog,
                            Items = paidItemsList.ToList(),
                            ScannedAtIso = splitCustomerAtt.ScannedAt.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture)
                        }
                    });
                }

                int newOrderId = DatabaseHelper.ProcessPartialPayment(
                    _table.Id,
                    _order.Id,
                    _cashierId,
                    paidItemsJson,
                    paidTotal,
                    paymentMethod,
                    remainingItemsJson,
                    remainingTotal,
                    debtorId,
                    debtNotes,
                    paidDiscount,
                    remainingDiscount,
                    deferredDebtLoyaltyJson
                );

                int receiptOrderId = newOrderId > 0 ? newOrderId : _order.Id;
                CompletedEntireOrder = remainingItemsList.Count == 0 || remainingTotal <= 0.01;
                if (CompletedEntireOrder) RemainingManualBaseline = 0;

                // Award ROMA Club points/stamps (or defer until paid if Debt) via durable offline queue!
                if (splitCustomerAtt != null)
                {
                    CreditedCustomerId = splitCustomerAtt.Customer.Id;
                    long? rewardIdToRedeem = _selectedSplitReward?.Id;
                    var itemsForLog = paidItemsList.ToList();
                    double paidForLog = paidTotal;
                    var scannedAtLog = splitCustomerAtt.ScannedAt;
                    string splitNote = _table.IsTakeaway
                        ? $"تقسيم طلب سفري #{_order.Id}"
                        : $"تقسيم فاتورة طاولة #{_table.Number}";

                    if (isDebtSplit)
                    {
                        if (rewardIdToRedeem.HasValue || splitWalletSpent > 0)
                        {
                            _ = System.Threading.Tasks.Task.Run(async () =>
                            {
                                await LoyaltyService.Instance.EnqueueAndProcessOrderAwardAsync(
                                    $"debtredeem_{receiptOrderId}_cust_{splitCustomerAtt.Customer.Id}",
                                    splitCustomerAtt.Customer.Id,
                                    splitCustomerAtt.Customer.FullName,
                                    0,
                                    receiptOrderId,
                                    tableNumForLog,
                                    _cashierName,
                                    rewardIdToRedeem,
                                    itemsForLog,
                                    scannedAtLog,
                                    splitWalletSpent > 0 ? $"خصم من المحفظة ({splitWalletSpent:F2} ₪) على تقسيم فاتورة دين" : "استخدام هدية على تقسيم فاتورة دين",
                                    redeemOnly: true,
                                    walletSpent: splitWalletSpent);
                            });
                        }

                        ToastManager.ShowInfo(
                            $"تم تسجيل جزء {splitCustomerAtt.Customer.FullName} كدين — ستُضاف نقاطه تلقائياً فور سداد هذا الدين.",
                            "ROMA Club");
                    }
                    else
                    {
                        _ = System.Threading.Tasks.Task.Run(async () =>
                        {
                            try
                            {
                                var awardRes = await LoyaltyService.Instance.EnqueueAndProcessOrderAwardAsync(
                                    $"split_{receiptOrderId}_cust_{splitCustomerAtt.Customer.Id}",
                                    splitCustomerAtt.Customer.Id,
                                    splitCustomerAtt.Customer.FullName,
                                    paidForLog,
                                    receiptOrderId,
                                    tableNumForLog,
                                    _cashierName,
                                    rewardIdToRedeem,
                                    itemsForLog,
                                    scannedAtLog,
                                    splitNote,
                                    redeemOnly: false,
                                    walletSpent: splitWalletSpent);

                                if (awardRes.Ok)
                                {
                                    Application.Current?.Dispatcher.BeginInvoke(() =>
                                    {
                                        string msg = awardRes.WalletSpent > 0
                                            ? $"تم خصم {awardRes.WalletSpent:F2} ₪ من محفظة {splitCustomerAtt.Customer.FullName} — المتبقي: {awardRes.NewWalletBalance:F2} ₪"
                                            : (awardRes.UnlockedCount > 0
                                                ? $"مبروك! فتح {splitCustomerAtt.Customer.FullName} هدية جديدة: {awardRes.UnlockedTitle}"
                                                : $"تم تسجيل جزء {splitCustomerAtt.Customer.FullName} ({paidForLog:F2} ₪ | نقاط: {awardRes.NewPoints}) في ملفه بنجاح.");
                                        ToastManager.ShowSuccess(msg, "ROMA Club");
                                    });
                                }
                                else
                                {
                                    Application.Current?.Dispatcher.BeginInvoke(() =>
                                    {
                                        ToastManager.ShowWarning(
                                            $"تم حفظ نقاط جزء ({splitCustomerAtt.Customer.FullName}) محلياً وستُرفع تلقائياً عند عودة الإنترنت.",
                                            "ROMA Club");
                                    });
                                }
                            }
                            catch (Exception exSplitLoyalty)
                            {
                                System.Diagnostics.Debug.WriteLine($"Split loyalty award failed: {exSplitLoyalty.Message}");
                            }
                        });
                    }
                }

                // Print receipt for the paid portion (preserving SelectedSize & Note, opening drawer ONLY on Cash)
                try
                {
                    var posItems = paidItemsList.Select(i => new POSOrderItem
                    {
                        ProductId = i.ProductId,
                        NameAr = i.NameAr,
                        BasePrice = i.Price,
                        Quantity = i.Quantity,
                        Modifiers = i.Modifiers,
                        SelectedSize = i.SelectedSize ?? string.Empty,
                        Note = i.Note ?? string.Empty
                    }).ToList();

                    SettingsHelper.Load();
                    if (SettingsHelper.Current.AutoPrintOnPayment && !string.IsNullOrEmpty(SettingsHelper.Current.PrinterName))
                    {
                        PrinterHelper.PrintReceiptDirectWithOptions(
                            _table.Number,
                            receiptOrderId,
                            _cashierName,
                            posItems,
                            paidTotal,
                            paidDiscount,
                            _order.Notes ?? string.Empty,
                            "إيصال دفع جزئي (تقسيم الفاتورة)",
                            openCashDrawer: paymentMethod == "Cash",
                            requireAllPrinters: false,
                            SettingsHelper.Current.PrinterName);
                    }
                    else
                    {
                        var printWin = new PrintReceiptView(_table.Number, receiptOrderId, _cashierName, posItems, paidTotal, _order.Notes ?? string.Empty);
                        printWin.Discount = paidDiscount;
                        printWin.Owner = this.Owner ?? Application.Current.MainWindow;
                        printWin.ShowDialog();
                    }
                }
                catch (Exception printEx)
                {
                    MessageBox.Show($"خطأ أثناء محاولة طباعة الإيصال: {printEx.Message}");
                }

                if (remainingItemsList.Count == 0 || remainingTotal <= 0.01)
                {
                    MessageBox.Show("تم سداد كامل الفاتورة بنجاح. تم تحرير الطاولة.", "اكتمل الدفع", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show($"تم سداد جزء من الفاتورة بنجاح. المتبقي على الفاتورة: {remainingTotal:F2} ₪", "تم الدفع الجزئي", MessageBoxButton.OK, MessageBoxImage.Information);
                }

                this.DialogResult = true;
                this.Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء معالجة الدفع الجزئي: {ex.Message}");
            }
        }

        private void SplitTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.Source is TabControl)
            {
                UpdateTotals();
            }
        }

        private void CustomAmountTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateTotals();
        }

        private void ClearCustomAmount_Click(object sender, RoutedEventArgs e)
        {
            if (CustomAmountTextBox != null)
            {
                CustomAmountTextBox.Text = string.Empty;
            }
        }

        private void QuickAmount_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                if (tag == "Full")
                {
                    CustomAmountTextBox.Text = _originalTotal.ToString("F2");
                }
                else if (DoubleShoter.Helpers.NumberParser.TryParseDouble(tag, out double amount))
                {
                    double finalAmount = Math.Min(amount, _originalTotal);
                    CustomAmountTextBox.Text = finalAmount.ToString("F2");
                }
            }
        }

        private void CustomAmountTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            var textBox = sender as TextBox;
            if (textBox == null) return;

            string normalizedInput = DoubleShoter.Helpers.NumberParser.NormalizeDigits(e.Text);
            string current = textBox.Text ?? string.Empty;
            int selStart = Math.Clamp(textBox.SelectionStart, 0, current.Length);
            int selLen = Math.Clamp(textBox.SelectionLength, 0, current.Length - selStart);
            string candidate = current.Remove(selStart, selLen).Insert(selStart, normalizedInput);
            candidate = DoubleShoter.Helpers.NumberParser.NormalizeDigits(candidate);
            bool isValid = System.Text.RegularExpressions.Regex.IsMatch(candidate, @"^\d*\.?\d{0,2}$");
            e.Handled = !isValid;
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }

        private void Window_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                try { this.DragMove(); } catch { }
            }
        }
    }

    public class SplitBillItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null) => 
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public OrderItem OriginalItem { get; }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    OnPropertyChanged();
                    if (_isSelected && _selectedQuantity == 0)
                    {
                        _selectedQuantity = 1; // Start with 1 unit instead of MaxQuantity
                        OnPropertyChanged(nameof(SelectedQuantity));
                        OnPropertyChanged(nameof(TotalPrice));
                    }
                    else if (!_isSelected && _selectedQuantity > 0)
                    {
                        _selectedQuantity = 0;
                        OnPropertyChanged(nameof(SelectedQuantity));
                        OnPropertyChanged(nameof(TotalPrice));
                    }
                    _onChanged?.Invoke();
                }
            }
        }

        private int _selectedQuantity;
        public int SelectedQuantity
        {
            get => _selectedQuantity;
            set
            {
                int newVal = Math.Clamp(value, 0, MaxQuantity);
                if (_selectedQuantity != newVal)
                {
                    _selectedQuantity = newVal;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(TotalPrice));
                    
                    bool newSelected = _selectedQuantity > 0;
                    if (_isSelected != newSelected)
                    {
                        _isSelected = newSelected;
                        OnPropertyChanged(nameof(IsSelected));
                    }
                    _onChanged?.Invoke();
                }
            }
        }

        public int MaxQuantity => OriginalItem.Quantity;
        public double Price => OriginalItem.Price;
        public string NameAr => OriginalItem.NameAr;
        public string Modifiers => OriginalItem.Modifiers;
        public double TotalPrice => Price * SelectedQuantity;

        private readonly Action _onChanged;

        public SplitBillItem(OrderItem item, Action onChanged)
        {
            OriginalItem = item;
            _onChanged = onChanged;
            _isSelected = false;
            _selectedQuantity = 0;
        }
    }
}
