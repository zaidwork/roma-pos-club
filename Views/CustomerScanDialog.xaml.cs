using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using DoubleShoter.Models;
using DoubleShoter.Services;

namespace DoubleShoter.Views
{
    public sealed class LoyaltyTargetOption
    {
        public int TableId { get; init; }
        public int TableNumber { get; init; }
        public int OrderId { get; init; }
        public bool IsTakeaway { get; init; }
        public string DisplayLabel { get; init; } = string.Empty;
    }

    public sealed class RewardChoiceOption
    {
        public CustomerReward? Reward { get; init; }
        public string DisplayLabel { get; init; } = string.Empty;
    }

    public sealed class PointsProductRedeemOption
    {
        public Product? Product { get; init; }
        public double EffectivePrice { get; init; }
        public string DisplayLabel { get; init; } = string.Empty;
    }

    public partial class CustomerScanDialog : Window
    {
        private readonly List<LoyaltyTargetOption> _targets;
        private readonly List<Product> _redeemableCatalog;
        private readonly List<OrderItem> _currentOrderItems;
        private LoyaltyCustomerDetail? _currentDetail;
        private readonly Helpers.DualChannelBarcodeScanner _dialogScanner = new(maxInterKeyMs: 250, dedupCooldownMs: 650);
        private readonly System.Diagnostics.Stopwatch _scannerClock = System.Diagnostics.Stopwatch.StartNew();
        private readonly System.Windows.Threading.DispatcherTimer _scannerIdleTimer;
        private readonly System.Windows.Threading.DispatcherTimer _textAutoLookupTimer;
        private bool _isUpdatingSearchBoxInternally = false;
        private string _lastAutoLookedUpCode = string.Empty;

        public LoyaltyCustomer? SelectedCustomer => _currentDetail?.Customer;
        public CustomerReward? SelectedReward { get; private set; }
        public Product? SelectedPointsRedeemProduct { get; private set; }
        public double SelectedPointsRedeemPrice { get; private set; }
        public bool UseWalletBalance { get; private set; }
        public double SelectedWalletCap { get; private set; }
        public LoyaltyTargetOption? SelectedTarget { get; private set; }
        public bool OpenCustomerProfileRequested { get; private set; } = false;

        public CustomerScanDialog(
            string? initialScanOrQuery,
            List<LoyaltyTargetOption> targets,
            LoyaltyTargetOption? defaultTarget = null,
            IEnumerable<Product>? redeemableProducts = null,
            IEnumerable<OrderItem>? currentOrderItems = null)
        {
            InitializeComponent();
            _targets = targets ?? new List<LoyaltyTargetOption>();
            _redeemableCatalog = redeemableProducts?.ToList() ?? new List<Product>();
            _currentOrderItems = currentOrderItems?.ToList() ?? new List<OrderItem>();

            _scannerIdleTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(180)
            };
            _scannerIdleTimer.Tick += (_, _) =>
            {
                _scannerIdleTimer.Stop();
                _dialogScanner.TryFlushIdle(_scannerClock.ElapsedMilliseconds);
            };

            _textAutoLookupTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(220)
            };
            _textAutoLookupTimer.Tick += (_, _) =>
            {
                _textAutoLookupTimer.Stop();
                string explicitCode = LoyaltyService.ExtractExplicitCardCode(SearchBox.Text);
                if (!string.IsNullOrEmpty(explicitCode) &&
                    !string.Equals(explicitCode, _lastAutoLookedUpCode, StringComparison.OrdinalIgnoreCase))
                {
                    _lastAutoLookedUpCode = explicitCode;
                    _dialogScanner.Reset();
                    _scannerIdleTimer.Stop();
                    SetSearchBoxTextSilently(explicitCode);
                    _ = LookupAsync(explicitCode);
                }
            };

            PreviewKeyDown += Dialog_PreviewKeyDown;
            PreviewTextInput += Dialog_PreviewTextInput;
            _dialogScanner.BarcodeScanned += OnDialogBarcodeScanned;
            Closed += (_, _) =>
            {
                _scannerIdleTimer.Stop();
                _textAutoLookupTimer.Stop();
            };

            TargetOrderCombo.ItemsSource = _targets;
            if (defaultTarget != null)
            {
                TargetOrderCombo.SelectedItem = _targets.FirstOrDefault(t => t.TableId == defaultTarget.TableId && t.OrderId == defaultTarget.OrderId)
                    ?? _targets.FirstOrDefault();
            }
            else
            {
                TargetOrderCombo.SelectedItem = _targets.FirstOrDefault();
            }

            Loaded += async (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(initialScanOrQuery))
                {
                    SetSearchBoxTextSilently(initialScanOrQuery);
                    _lastAutoLookedUpCode = LoyaltyService.ExtractExplicitCardCode(initialScanOrQuery);
                    await LookupAsync(initialScanOrQuery);
                }
                else
                {
                    await Dispatcher.BeginInvoke(() =>
                    {
                        SearchBox.Focus();
                        Keyboard.Focus(SearchBox);
                    });
                }
            };
        }

        private void SetSearchBoxTextSilently(string value)
        {
            _isUpdatingSearchBoxInternally = true;
            try
            {
                SearchBox.Text = value;
                SearchBox.CaretIndex = value.Length;
            }
            finally
            {
                _isUpdatingSearchBoxInternally = false;
            }
        }

        private void ArmDialogIdleTimer()
        {
            _scannerIdleTimer.Stop();
            if (_dialogScanner.HasPendingInput)
            {
                _scannerIdleTimer.Interval = _dialogScanner.HasCompleteExplicitCardCode
                    ? TimeSpan.FromMilliseconds(55)
                    : TimeSpan.FromMilliseconds(180);
                _scannerIdleTimer.Start();
            }
        }

        private void Dialog_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            long nowMs = _scannerClock.ElapsedMilliseconds;
            var actualKey = Helpers.BarcodeScannerBuffer.ResolveActualKey(e);
            if (_dialogScanner.FeedKeyDown(actualKey, Keyboard.Modifiers, nowMs))
            {
                _scannerIdleTimer.Stop();
                e.Handled = true;
                return;
            }
            ArmDialogIdleTimer();
        }

        private void Dialog_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Text)) return;
            long nowMs = _scannerClock.ElapsedMilliseconds;
            if (_dialogScanner.FeedTextInput(e.Text, nowMs))
            {
                _scannerIdleTimer.Stop();
                e.Handled = true;
                return;
            }
            ArmDialogIdleTimer();
        }

        private void OnDialogBarcodeScanned(string cardCode)
        {
            _scannerIdleTimer.Stop();
            _textAutoLookupTimer.Stop();
            Dispatcher.BeginInvoke(async () =>
            {
                _lastAutoLookedUpCode = cardCode;
                SetSearchBoxTextSilently(cardCode);
                await LookupAsync(cardCode);
            });
        }

        private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_isUpdatingSearchBoxInternally) return;

            _textAutoLookupTimer.Stop();
            string explicitCode = LoyaltyService.ExtractExplicitCardCode(SearchBox.Text);
            if (!string.IsNullOrEmpty(explicitCode) &&
                !string.Equals(explicitCode, _lastAutoLookedUpCode, StringComparison.OrdinalIgnoreCase))
            {
                _textAutoLookupTimer.Start();
            }
        }

        private void Window_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                try { DragMove(); } catch { }
            }
        }

        private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                string raw = SearchBox.Text;
                string explicitCode = LoyaltyService.ExtractExplicitCardCode(raw);
                if (!string.IsNullOrEmpty(explicitCode))
                {
                    _lastAutoLookedUpCode = explicitCode;
                    SetSearchBoxTextSilently(explicitCode);
                    await LookupAsync(explicitCode);
                }
                else
                {
                    await LookupAsync(raw);
                }
            }
        }

        private async void Search_Click(object sender, RoutedEventArgs e)
        {
            await LookupAsync(SearchBox.Text);
        }

        private int _lookupGeneration = 0;

        private async Task LookupAsync(string? query)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                StatusText.Text = "يرجى مسح باركود الكرت أو إدخال رقم الجوال أو الاسم.";
                return;
            }

            int gen = System.Threading.Interlocked.Increment(ref _lookupGeneration);
            string cleanQuery = query.Trim();

            // 1. INSTANT 0ms RENDER from in-memory cache (eliminates waiting on repeated customer scans!)
            var cached = LoyaltyService.Instance.TryGetCachedScanDetail(cleanQuery);
            if (cached != null)
            {
                _currentDetail = cached;
                BindCustomerDetail(cached);
                StatusText.Text = "تم التعرف على البطاقة فوراً — جاري تحديث أحدث الرصيد والهدايا...";
            }
            else
            {
                BindBtn.IsEnabled = false;
                OpenProfileBtn.IsEnabled = false;
                CustomerContentPanel.Visibility = Visibility.Collapsed;
                StatusText.Text = "جاري البحث السريع عن بطاقة الزبون...";
            }

            // 2. Live single-roundtrip sync via Zero-Trust roma-pos-api (scan_fast)
            try
            {
                if (!LoyaltyService.Instance.IsConfigured())
                {
                    if (cached == null)
                    {
                        StatusText.Text = "مفتاح السحابة الأمني (POS Key) غير مفعّل على هذا الجهاز — أدخله من شاشة الإدارة ← الإعدادات.";
                    }
                    return;
                }

                var detail = await LoyaltyService.Instance.LookupCustomerByScanOrQueryAsync(cleanQuery);
                if (gen != System.Threading.Volatile.Read(ref _lookupGeneration)) return;
                if (detail == null)
                {
                    if (cached == null)
                    {
                        _currentDetail = null;
                        StatusText.Text = $"لم يتم العثور على زبون مطابق لـ ({cleanQuery}). تأكد من تسجيل الزبون في تطبيق ROMA Club.";
                    }
                    else
                    {
                        StatusText.Text = "تم عرض البيانات المحفوظة محلياً (لم يتم تحديث الرصيد من السحابة).";
                    }
                    return;
                }

                _currentDetail = detail;
                BindCustomerDetail(detail);
            }
            catch (Exception ex)
            {
                if (gen != System.Threading.Volatile.Read(ref _lookupGeneration)) return;
                if (cached == null)
                {
                    StatusText.Text = $"تعذر الاتصال بسحابة الزبائن: {ex.Message}";
                }
                else
                {
                    StatusText.Text = "تم عرض البيانات المحفوظة محلياً (تعذر الاتصال بالسحابة حالياً).";
                }
            }
        }

        private void BindCustomerDetail(LoyaltyCustomerDetail detail)
        {
            var c = detail.Customer;
            var s = detail.Settings;

            StatusText.Text = "تم التعرف على بطاقة الزبون بنجاح!";
            CustomerNameText.Text = c.FullName;
            CustomerTierBadge.Visibility = s.TiersEnabled ? Visibility.Visible : Visibility.Collapsed;
            CustomerTierText.Text = c.TierArabic;
            CardCodeText.Text = c.CardCode;
            CustomerMetaText.Text = $"الهاتف: {c.Phone}   •   عدد الزيارات: {c.TotalVisits}   •   إجمالي الإنفاق: {c.TotalSpent:F2} ₪";

            WalletBalanceText.Text = $"{Math.Max(0, c.WalletBalance):F2} ₪";
            if (c.WalletBalance > 0.001)
            {
                UseWalletCheck.Content = $"خصم من رصيد المحفظة المتاح ({c.WalletBalance:F2} ₪)";
                UseWalletCheck.IsChecked = false;
                WalletMaxAmountBox.Text = c.WalletBalance.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                WalletAmountRow.Visibility = Visibility.Collapsed;
                WalletUsePanel.Visibility = Visibility.Visible;
            }
            else
            {
                UseWalletCheck.IsChecked = false;
                WalletUsePanel.Visibility = Visibility.Collapsed;
            }

            if (c.HasAutoDiscount)
            {
                VipAutoDiscountText.Text = $"خصم VIP دائم تلقائي: {c.AutoDiscountBadgeText} — سيُطبّق فوراً على الفاتورة عند الربط!";
                VipAutoDiscountBanner.Visibility = Visibility.Visible;
            }
            else
            {
                VipAutoDiscountText.Text = string.Empty;
                VipAutoDiscountBanner.Visibility = Visibility.Collapsed;
            }

            int pointsTarget = Math.Max(1, s.PointsTarget);
            PointsBalanceText.Text = $"{c.Points} / {pointsTarget} نقطة";
            PointsProgressBar.Maximum = pointsTarget;
            PointsProgressBar.Value = Math.Min(pointsTarget, c.Points);

            bool showStamps = !string.Equals(s.Mode, "Points", StringComparison.OrdinalIgnoreCase);
            StampsBalanceCard.Visibility = showStamps ? Visibility.Visible : Visibility.Collapsed;
            StampsColDef.Width = showStamps ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            int stampsTarget = Math.Max(1, s.StampsTarget);
            StampsBalanceText.Text = $"{c.Stamps} / {stampsTarget} أختام";
            StampsProgressBar.Maximum = stampsTarget;
            StampsProgressBar.Value = Math.Min(stampsTarget, c.Stamps);

            var availableRewards = detail.Rewards.Where(r => r.IsAvailable).ToList();
            if (availableRewards.Count > 0)
            {
                RewardsHeaderText.Text = $"🎉 يتوفر {availableRewards.Count} هدية / خصم جاهز للاستخدام الآن:";
                var options = new List<RewardChoiceOption>
                {
                    new() { Reward = null, DisplayLabel = "بدون استخدام هدية الآن (تجميع نقاط/أختام فقط)" }
                };
                options.AddRange(availableRewards.Select(r => new RewardChoiceOption
                {
                    Reward = r,
                    DisplayLabel = $"🎁 {r.SummaryLine}"
                }));

                RewardsCombo.ItemsSource = options;
                RewardsCombo.SelectedIndex = 1; // Highlight first available gift ready for 1-click use!
                RewardsComboBorder.Visibility = Visibility.Visible;
                NoRewardsText.Visibility = Visibility.Collapsed;
            }
            else
            {
                RewardsHeaderText.Text = "الهدايا والخصومات المتاحة حالياً:";
                RewardsCombo.ItemsSource = null;
                RewardsComboBorder.Visibility = Visibility.Collapsed;
                NoRewardsText.Visibility = Visibility.Visible;
            }

            CustomerContentPanel.Visibility = Visibility.Visible;
            BindBtn.IsEnabled = _targets.Count > 0;
            OpenProfileBtn.IsEnabled = true;

            // Populate direct free-item redemption by points (strictly items affordable by current points)
            var affordable = LoyaltyService.GetRedeemableProductsForCustomer(c.Points, _redeemableCatalog);
            if (affordable.Count > 0)
            {
                var orderProdIds = _currentOrderItems.Select(i => i.ProductId).ToHashSet();
                var ordered = affordable
                    .OrderByDescending(p => orderProdIds.Contains(p.Id))
                    .ThenBy(p => p.RedeemPointsCost)
                    .ToList();

                var redeemOptions = new List<PointsProductRedeemOption>
                {
                    new() { Product = null, EffectivePrice = 0, DisplayLabel = "بدون استبدال نقاط بمنتج الآن" }
                };
                foreach (var p in ordered)
                {
                    var inCart = _currentOrderItems.FirstOrDefault(i => i.ProductId == p.Id);
                    double effPrice = inCart != null && inCart.Price > 0 ? inCart.Price : p.Price;
                    string tag = inCart != null ? " [موجود بالطلب]" : "";
                    redeemOptions.Add(new PointsProductRedeemOption
                    {
                        Product = p,
                        EffectivePrice = Math.Round(Math.Max(0, effPrice), 2),
                        DisplayLabel = $"🎁 {p.NameAr}{tag} — {p.RedeemPointsCost} نقطة (بدلاً من {effPrice:F2} ₪)"
                    });
                }

                PointsRedeemHeaderText.Text = $"🎁 متاح للزبون {affordable.Count} صنف مجاني بنقاطه ({c.Points} نقطة):";
                PointsRedeemCombo.ItemsSource = redeemOptions;
                PointsRedeemCombo.SelectedIndex = 0;
                PointsRedeemPanel.Visibility = Visibility.Visible;
            }
            else
            {
                PointsRedeemCombo.ItemsSource = null;
                PointsRedeemPanel.Visibility = Visibility.Collapsed;
            }

            if (_targets.Count == 0)
            {
                StatusText.Text = "✅ تم التعرف على الزبون! افتح طاولة أو طلباً سفرياً أولاً للربط، أو افتح ملف الزبون مباشرة.";
            }
        }

        private void UseWalletCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (WalletAmountRow != null)
            {
                WalletAmountRow.Visibility = UseWalletCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void BindToOrder_Click(object sender, RoutedEventArgs e)
        {
            if (_currentDetail == null) return;

            SelectedTarget = TargetOrderCombo.SelectedItem as LoyaltyTargetOption;
            if (SelectedTarget == null)
            {
                MessageBox.Show("يرجى اختيار الطاولة أو الطلب السفري أولاً.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                return;
            }

            SelectedReward = (RewardsCombo.SelectedItem as RewardChoiceOption)?.Reward;
            if (PointsRedeemCombo.SelectedItem is PointsProductRedeemOption prodOpt && prodOpt.Product != null)
            {
                SelectedPointsRedeemProduct = prodOpt.Product;
                SelectedPointsRedeemPrice = prodOpt.EffectivePrice;
            }
            else
            {
                SelectedPointsRedeemProduct = null;
                SelectedPointsRedeemPrice = 0;
            }

            if (UseWalletCheck.IsChecked == true && _currentDetail.Customer.WalletBalance > 0.001)
            {
                UseWalletBalance = true;
                if (Helpers.NumberParser.TryParseDouble(WalletMaxAmountBox.Text, out double cap) && cap > 0)
                    SelectedWalletCap = Math.Round(Math.Min(_currentDetail.Customer.WalletBalance, cap), 2);
                else
                    SelectedWalletCap = Math.Round(_currentDetail.Customer.WalletBalance, 2);
            }
            else
            {
                UseWalletBalance = false;
                SelectedWalletCap = 0;
            }

            DialogResult = true;
            Close();
        }

        private void OpenProfile_Click(object sender, RoutedEventArgs e)
        {
            if (_currentDetail == null) return;
            OpenCustomerProfileRequested = true;
            DialogResult = false;
            Close();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
