using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DoubleShoter.Helpers;
using DoubleShoter.Models;
using DoubleShoter.Services;
using DoubleShoter.Views;

namespace DoubleShoter.ViewModels
{
    public sealed class KeyLabelOption
    {
        public string Key { get; init; } = string.Empty;
        public string Label { get; init; } = string.Empty;
    }

    public partial class SelectableCustomerItem : ObservableObject
    {
        private readonly Action<long, bool> _onToggle;

        public LoyaltyCustomer Customer { get; }

        [ObservableProperty]
        private bool _isSelected;

        public string SpendDisplay => $"{Customer.TotalSpent:0.##} ₪";
        public string PointsDisplay => $"{Customer.Points} ن";
        public string LastVisitShortDisplay => Customer.LastVisitAt.HasValue
            ? Customer.LastVisitAt.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "لم يزر بعد";

        public SelectableCustomerItem(LoyaltyCustomer customer, bool isSelected, Action<long, bool> onToggle)
        {
            Customer = customer;
            _isSelected = isSelected;
            _onToggle = onToggle;
        }

        partial void OnIsSelectedChanged(bool value)
        {
            _onToggle(Customer.Id, value);
        }
    }

    public partial class LoyaltyViewModel : ObservableObject
    {
        private readonly MainViewModel _mainViewModel;
        private readonly long? _initialCustomerId;
        private List<LoyaltyCustomer> _allCustomers = new();
        private readonly HashSet<long> _selectedRecipientIds = new();
        private CancellationTokenSource? _detailCts;
        private bool _suppressRecipientCallback;

        public bool IsAdmin => _mainViewModel.IsAdmin;

        [ObservableProperty] private int _selectedTabIndex = 0;
        [ObservableProperty] private int _customerSubTabIndex = 0; // 0 = الملخص والحضور, 1 = المحفظة والهدايا والخصم, 2 = سجل الزيارات والبيانات
        [ObservableProperty] private bool _showAdvancedAudienceFilters = false;
        [ObservableProperty] private bool _isBusy = false;
        [ObservableProperty] private string _statusBanner = string.Empty;

        public ObservableCollection<Product> MenuProducts { get; } = new();
        [ObservableProperty] private Product? _selectedManualGiftProduct;
        [ObservableProperty] private Product? _selectedWelcomeProduct;
        [ObservableProperty] private Product? _selectedAutoRewardProduct;
        [ObservableProperty] private Product? _selectedBirthdayProduct;

        partial void OnSelectedManualGiftProductChanged(Product? value)
        {
            if (value == null) return;
            NewGiftTitle = $"{value.NameAr} مجاناً";
            NewGiftType = "FreeDrink";
            NewGiftValue = Math.Round(Math.Max(0, value.Price), 2);
        }

        partial void OnSelectedWelcomeProductChanged(Product? value)
        {
            if (value == null) return;
            SettingWelcomeRewardTitle = $"{value.NameAr} مجاناً (هدية الترحيب)";
            SettingWelcomeRewardType = "FreeDrink";
            SettingWelcomeRewardValue = Math.Round(Math.Max(0, value.Price), 2);
        }

        partial void OnSelectedAutoRewardProductChanged(Product? value)
        {
            if (value == null) return;
            SettingAutoRewardTitle = $"{value.NameAr} مجاناً";
            SettingAutoRewardType = "FreeDrink";
            SettingAutoRewardValue = Math.Round(Math.Max(0, value.Price), 2);
        }

        partial void OnSelectedBirthdayProductChanged(Product? value)
        {
            if (value == null) return;
            SettingBirthdayRewardTitle = $"هدية عيد ميلادك: {value.NameAr} مجاناً!";
            SettingBirthdayRewardType = "FreeDrink";
            SettingBirthdayRewardValue = Math.Round(Math.Max(0, value.Price), 2);
        }

        public bool IsSubTabSummary => CustomerSubTabIndex == 0;
        public bool IsSubTabWalletAndGifts => CustomerSubTabIndex == 1;
        public bool IsSubTabHistoryAndInfo => CustomerSubTabIndex == 2;

        partial void OnCustomerSubTabIndexChanged(int value)
        {
            OnPropertyChanged(nameof(IsSubTabSummary));
            OnPropertyChanged(nameof(IsSubTabWalletAndGifts));
            OnPropertyChanged(nameof(IsSubTabHistoryAndInfo));
        }

        [RelayCommand]
        private void SetCustomerSubTab(string? indexStr)
        {
            if (int.TryParse(indexStr, out int idx))
                CustomerSubTabIndex = Math.Clamp(idx, 0, 2);
        }

        [RelayCommand]
        private void ToggleAdvancedFilters() => ShowAdvancedAudienceFilters = !ShowAdvancedAudienceFilters;

        // Customers List & Search
        [ObservableProperty] private ObservableCollection<LoyaltyCustomer> _customers = new();
        [ObservableProperty] private LoyaltyCustomer? _selectedCustomer;
        [ObservableProperty] private string _searchQuery = string.Empty;
        [ObservableProperty] private int _totalMembersCount = 0;
        [ObservableProperty] private int _totalVisitsSum = 0;
        [ObservableProperty] private int _totalVipDiscountMembersCount = 0;

        partial void OnSearchQueryChanged(string value) => ApplyCustomerFilter();
        partial void OnSelectedCustomerChanged(LoyaltyCustomer? value)
        {
            if (value != null)
            {
                EditFullName = value.FullName;
                EditPhone = value.Phone;
                EditBirthDate = value.BirthDate ?? string.Empty;
                EditAutoDiscountType = string.IsNullOrWhiteSpace(value.AutoDiscountType) ? "None" : value.AutoDiscountType;
                EditAutoDiscountValue = value.AutoDiscountValue;
                EditCustomerTierSelection = value.TierLocked && !string.IsNullOrWhiteSpace(value.Tier) ? value.Tier : "Auto";

                // Instant 0ms detail hydration from cache before refreshing from cloud
                var cachedDetail = LoyaltyService.Instance.TryGetCachedCustomerDetail(value.Id);
                if (cachedDetail != null)
                {
                    ApplyCustomerDetailToUi(cachedDetail);
                }
                _ = LoadSelectedCustomerDetailsAsync(value.Id);
            }
            else
            {
                EditFullName = string.Empty;
                EditPhone = string.Empty;
                EditBirthDate = string.Empty;
                EditAutoDiscountType = "None";
                EditAutoDiscountValue = 0;
                SelectedCustomerRewards.Clear();
                SelectedCustomerTransactions.Clear();
                CustomerFavoriteItems.Clear();
                PeakAttendancePeriod = "غير محدد بعد";
                MostFrequentWeekday = "غير محدد بعد";
                AverageSpendDisplay = "0.00 ₪";
                FirstVisitDisplay = "لا توجد زيارات بعد";
                LastScanDisplay = "لا توجد عمليات مسح بعد";
            }
            OnPropertyChanged(nameof(HasSelectedCustomer));
            OnPropertyChanged(nameof(HasFavoriteItems));
            OnPropertyChanged(nameof(SelectedCustomerTargetLabel));
        }

        public bool HasSelectedCustomer => SelectedCustomer != null;
        public bool HasFavoriteItems => CustomerFavoriteItems.Count > 0;
        public string SelectedCustomerTargetLabel => SelectedCustomer != null
            ? $"الزبون المحدد: {SelectedCustomer.FullName} ({SelectedCustomer.CardCode})"
            : "لم يتم اختيار زبون محدد من القائمة";

        // Selected Customer Profile & VIP Auto-Discount Controls
        [ObservableProperty] private string _editFullName = string.Empty;
        [ObservableProperty] private string _editPhone = string.Empty;
        [ObservableProperty] private string _editBirthDate = string.Empty;
        [ObservableProperty] private string _editAutoDiscountType = "None";
        [ObservableProperty] private double _editAutoDiscountValue = 0.0;
        [ObservableProperty] private string _editCustomerTierSelection = "Auto";
        [ObservableProperty] private ObservableCollection<CustomerReward> _selectedCustomerRewards = new();
        [ObservableProperty] private ObservableCollection<LoyaltyTransaction> _selectedCustomerTransactions = new();

        // Selected Customer Attendance & Favorite Drinks Analytics
        [ObservableProperty] private ObservableCollection<CustomerFavoriteItem> _customerFavoriteItems = new();
        [ObservableProperty] private string _peakAttendancePeriod = "غير محدد بعد";
        [ObservableProperty] private string _mostFrequentWeekday = "غير محدد بعد";
        [ObservableProperty] private string _averageSpendDisplay = "0.00 ₪";
        [ObservableProperty] private string _firstVisitDisplay = "لا توجد زيارات بعد";
        [ObservableProperty] private string _lastScanDisplay = "لا توجد عمليات مسح بعد";

        // Manual Balance Adjustment (Points, Stamps & Wallet Credit)
        [ObservableProperty] private int _adjustPointsDelta = 0;
        [ObservableProperty] private int _adjustStampsDelta = 0;
        [ObservableProperty] private double _adjustWalletDelta = 0.0;
        [ObservableProperty] private string _adjustNotes = string.Empty;

        // Grant Manual Gift Form
        [ObservableProperty] private string _newGiftTitle = "كاسة مجانية خاصة من إدارة روما";
        [ObservableProperty] private string _newGiftType = "FreeDrink";
        [ObservableProperty] private double _newGiftValue = 15.0;
        [ObservableProperty] private int _newGiftExpiryDays = 30;
        [ObservableProperty] private string _newGiftNotes = string.Empty;
        [ObservableProperty] private bool _notifyOnManualGift = true;

        // Notifications, Audience Filtering & Targeted Campaigns Tab
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsTargetedAudienceMode))]
        [NotifyPropertyChangedFor(nameof(AudienceTargetSummary))]
        [NotifyPropertyChangedFor(nameof(SendButtonLabel))]
        private bool _sendToAllCustomers = false;

        public bool IsTargetedAudienceMode => !SendToAllCustomers;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(EffectiveNotifTitlePreview))]
        private string _notifTitle = string.Empty;

        [ObservableProperty] private string _notifBody = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(EffectiveNotifTitlePreview))]
        private string _notifType = "Offer";

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(EffectiveNotifTitlePreview))]
        private bool _includeNotifTypeInTitle = true;

        public string EffectiveNotifTitlePreview
        {
            get
            {
                string formatted = LoyaltyService.FormatNotificationTitleWithType(NotifType, NotifTitle, IncludeNotifTypeInTitle);
                return string.IsNullOrWhiteSpace(formatted) ? "معاينة عنوان الإشعار..." : formatted;
            }
        }

        // Audience Filters
        [ObservableProperty] private string _audienceSearchQuery = string.Empty;
        [ObservableProperty] private string _audienceMinSpentText = string.Empty;
        [ObservableProperty] private string _audienceMaxSpentText = string.Empty;
        [ObservableProperty] private string _audienceMinPointsText = string.Empty;
        [ObservableProperty] private string _audienceTierFilter = "All";
        [ObservableProperty] private string _audienceRecencyMode = "All";
        [ObservableProperty] private DateTime? _audienceLastVisitFrom;
        [ObservableProperty] private DateTime? _audienceLastVisitTo;
        [ObservableProperty] private DateTime? _audienceJoinedFrom;
        [ObservableProperty] private DateTime? _audienceJoinedTo;
        [ObservableProperty] private bool _audienceBirthdayThisMonthOnly = false;

        [ObservableProperty] private ObservableCollection<SelectableCustomerItem> _filteredAudienceCustomers = new();
        [ObservableProperty] private ObservableCollection<LoyaltyNotification> _recentNotifications = new();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(AudienceTargetSummary))]
        [NotifyPropertyChangedFor(nameof(SendButtonLabel))]
        private int _selectedRecipientsCount = 0;

        public string AudienceTargetSummary => SendToAllCustomers
            ? $"سيتم الإرسال لجميع الأعضاء المسجلين ({TotalMembersCount} زبون)"
            : SelectedRecipientsCount > 0
                ? $"سيتم الإرسال إلى {SelectedRecipientsCount} زبون محدد فقط"
                : "اختر زبوناً واحداً أو أكثر من القائمة المفلترة أعلاه";

        public string SendButtonLabel => SendToAllCustomers
            ? $"إرسال الإشعار لجميع الأعضاء ({TotalMembersCount})"
            : SelectedRecipientsCount > 0
                ? $"إرسال الإشعار إلى ({SelectedRecipientsCount}) زبون محدد"
                : "اختر المستلمين ثم اضغط للإرسال";

        partial void OnAudienceSearchQueryChanged(string value) => ApplyAudienceFilter();
        partial void OnAudienceMinSpentTextChanged(string value) => ApplyAudienceFilter();
        partial void OnAudienceMaxSpentTextChanged(string value) => ApplyAudienceFilter();
        partial void OnAudienceMinPointsTextChanged(string value) => ApplyAudienceFilter();
        partial void OnAudienceTierFilterChanged(string value) => ApplyAudienceFilter();
        partial void OnAudienceRecencyModeChanged(string value) => ApplyAudienceFilter();
        partial void OnAudienceLastVisitFromChanged(DateTime? value) => ApplyAudienceFilter();
        partial void OnAudienceLastVisitToChanged(DateTime? value) => ApplyAudienceFilter();
        partial void OnAudienceJoinedFromChanged(DateTime? value) => ApplyAudienceFilter();
        partial void OnAudienceJoinedToChanged(DateTime? value) => ApplyAudienceFilter();
        partial void OnAudienceBirthdayThisMonthOnlyChanged(bool value) => ApplyAudienceFilter();

        // Admin-Configurable Loyalty Settings Tab (100% Admin Control — Zero Hidden Rules)
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private string _settingMode = "Points";
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private double _settingCurrencyUnit = 1.0;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private double _settingPointsPerCurrency = 1.0;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] [NotifyPropertyChangedFor(nameof(WalletGoalPreviewText))] private int _settingPointsTarget = 100;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private double _settingStampMinOrder = 10.0;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private int _settingStampsTarget = 7;

        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] [NotifyPropertyChangedFor(nameof(IsAutoRewardWalletCredit))] private bool _settingAutoRewardEnabled = true;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] [NotifyPropertyChangedFor(nameof(IsAutoRewardWalletCredit))] private string _settingAutoRewardType = "FreeDrink";
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] [NotifyPropertyChangedFor(nameof(WalletGoalPreviewText))] private double _settingAutoRewardValue = 15.0;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private string _settingAutoRewardTitle = "كاسة مجانية من ROMA Cafe";
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] [NotifyPropertyChangedFor(nameof(WalletGoalPreviewText))] private double _settingPointValueIls = 0.5;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] [NotifyPropertyChangedFor(nameof(WalletGoalPreviewText))] private string _settingWalletConversionMode = "Instant";

        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private bool _settingWelcomeEnabled = false;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private string _settingWelcomeRewardType = "FreeDrink";
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private double _settingWelcomeRewardValue = 5.0;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private string _settingWelcomeRewardTitle = "اسبريسو وسط مجاناً (هدية الترحيب)";
        [ObservableProperty] private int _settingWelcomeExpiryDays = 30;

        [ObservableProperty] private bool _settingTiersEnabled = true;
        [ObservableProperty] private int _settingTierSilverVisits = 8;
        [ObservableProperty] private double _settingTierSilverSpent = 200.0;
        [ObservableProperty] private int _settingTierGoldVisits = 20;
        [ObservableProperty] private double _settingTierGoldSpent = 600.0;
        [ObservableProperty] private int _settingTierVipVisits = 40;
        [ObservableProperty] private double _settingTierVipSpent = 1500.0;

        [ObservableProperty] private bool _settingBirthdayEnabled = true;
        [ObservableProperty] private string _settingBirthdayRewardType = "FreeDrink";
        [ObservableProperty] private double _settingBirthdayRewardValue = 20.0;
        [ObservableProperty] private string _settingBirthdayRewardTitle = "هدية عيد ميلادك من ROMA Cafe!";
        [ObservableProperty] private int _settingInactivityDays = 14;
        [ObservableProperty] private string _settingInactivityMessage = string.Empty;

        public bool IsAutoRewardWalletCredit => SettingAutoRewardEnabled && string.Equals(SettingAutoRewardType, "WalletCredit", StringComparison.OrdinalIgnoreCase);

        public string WalletGoalPreviewText
        {
            get
            {
                int target = Math.Max(1, SettingPointsTarget);
                double pVal = Math.Max(0, SettingPointValueIls);
                if (string.Equals(SettingWalletConversionMode, "Instant", StringComparison.OrdinalIgnoreCase))
                {
                    return $"تحويل فوري: كل نقطة تكسبها تتحول مباشرة إلى {pVal:0.##} ₪ في محفظتك وتكون جاهزة للصرف فوراً بدون انتظار الهدف!";
                }
                double credit = pVal > 0 ? Math.Round(target * pVal, 2) : Math.Round(Math.Max(0, SettingAutoRewardValue), 2);
                return $"عند جمع {target} نقطة × {pVal:0.##} ₪ = يُحوّل تلقائياً إلى {credit:F2} ₪ رصيد محفظة جاهز للصرف عند الكاشير! (ومع كل زيارة يرى الزبون قيمة نقاطه الحالية بالشيكل).";
            }
        }

        public string RulesLivePreviewText
        {
            get
            {
                var sample = new LoyaltySettings
                {
                    Mode = SettingMode,
                    CurrencyUnit = Math.Max(0.1, SettingCurrencyUnit),
                    PointsPerCurrency = Math.Max(0, SettingPointsPerCurrency),
                    PointsTarget = Math.Max(1, SettingPointsTarget),
                    StampMinOrder = Math.Max(0, SettingStampMinOrder),
                    StampsTarget = Math.Max(1, SettingStampsTarget)
                };
                var calc = LoyaltyService.CalculateEarnedLoyalty(sample, 30.0);
                var parts = new List<string>();
                if (SettingMode == "Points" || SettingMode == "Both")
                    parts.Add($"+{calc.PointsEarned} نقطة (الهدف {sample.PointsTarget} نقطة)");
                if (SettingMode == "Stamps" || SettingMode == "Both")
                    parts.Add($"+{calc.StampsEarned} ختم (الهدف {sample.StampsTarget} أختام)");

                string outcome;
                if (!SettingAutoRewardEnabled)
                {
                    outcome = "بدون تحويل تلقائي (تجميع نقاط فقط)";
                }
                else if (string.Equals(SettingAutoRewardType, "WalletCredit", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(SettingWalletConversionMode, "Instant", StringComparison.OrdinalIgnoreCase))
                    {
                        double instantAmt = Math.Round(calc.PointsEarned * Math.Max(0, SettingPointValueIls), 2);
                        outcome = $"تُحوّل فوراً إلى {instantAmt:F2} ₪ في محفظة الزبون";
                    }
                    else
                    {
                        double credit = SettingPointValueIls > 0 ? Math.Round(sample.PointsTarget * SettingPointValueIls, 2) : Math.Round(Math.Max(0, SettingAutoRewardValue), 2);
                        outcome = $"تُحوّل تلقائياً عند بلوغ الهدف إلى رصيد محفظة {credit:F2} ₪";
                    }
                }
                else
                {
                    string title = string.IsNullOrWhiteSpace(SettingAutoRewardTitle) ? "المكافأة التلقائية" : SettingAutoRewardTitle.Trim();
                    outcome = $"تُفتح له هدية: «{title}»";
                }

                string welcome = SettingWelcomeEnabled
                    ? $" | هدية الترحيب للتسجيل الجديد: «{SettingWelcomeRewardTitle}» ({SettingWelcomeRewardValue:0.##} ₪)"
                    : " | هدية الترحيب: معطلة";

                return $"مثال حي: فاتورة 30 ₪ تمنح الزبون {string.Join(" و ", parts)} ← {outcome}{welcome}.";
            }
        }

        public List<KeyLabelOption> AutoDiscountTypes { get; } = new()
        {
            new() { Key = "None", Label = "بدون خصم تلقائي" },
            new() { Key = "Percent", Label = "خصم نسبة مئوية (%) على كل طلب" },
            new() { Key = "Fixed", Label = "خصم مبلغ ثابت (₪) على كل طلب" }
        };

        public List<KeyLabelOption> WalletConversionModes { get; } = new()
        {
            new() { Key = "OnGoal", Label = "عند بلوغ الهدف (مثلاً 100 نقطة ← 50 ₪)" },
            new() { Key = "Instant", Label = "فوري مع كل زيارة (كل نقطة تتحول فوراً لرصيد محفظة)" }
        };

        public List<KeyLabelOption> LoyaltyModes { get; } = new()
        {
            new() { Key = "Points", Label = "نظام النقاط حسب قيمة الفاتورة (Points)" },
            new() { Key = "Stamps", Label = "نظام الأختام / الكاسات حسب الزيارة (Stamps)" },
            new() { Key = "Both", Label = "الاثنان معاً (نقاط + أختام)" }
        };

        public List<KeyLabelOption> CustomerTierOptions { get; } = new()
        {
            new() { Key = "Auto", Label = "تلقائي (حسب الزيارات والإنفاق)" },
            new() { Key = "Bronze", Label = "برونزي" },
            new() { Key = "Silver", Label = "فضي" },
            new() { Key = "Gold", Label = "ذهبي" },
            new() { Key = "VIP", Label = "ماسي VIP" }
        };

        public List<KeyLabelOption> RewardTypes { get; } = new()
        {
            new() { Key = "WalletCredit", Label = "تحويل لرصيد محفظة نقدي (₪)" },
            new() { Key = "FreeDrink", Label = "مشروب / كاسة مجانية (حد أقصى ₪)" },
            new() { Key = "PercentDiscount", Label = "خصم نسبة مئوية (%)" },
            new() { Key = "FixedDiscount", Label = "خصم مبلغ ثابت (₪)" },
            new() { Key = "CustomGift", Label = "هدية مخصصة (بقيمة ₪)" }
        };

        public List<KeyLabelOption> ManualGiftTypes { get; } = new()
        {
            new() { Key = "FreeDrink", Label = "مشروب / كاسة مجانية (حد أقصى ₪)" },
            new() { Key = "PercentDiscount", Label = "خصم نسبة مئوية (%)" },
            new() { Key = "FixedDiscount", Label = "خصم مبلغ ثابت (₪)" },
            new() { Key = "CustomGift", Label = "هدية مخصصة (بقيمة ₪)" }
        };

        public List<KeyLabelOption> NotificationTypes { get; } = new()
        {
            new() { Key = "Offer", Label = "🔥 عرض خاص" },
            new() { Key = "Promos", Label = "✨ عروضات روما" },
            new() { Key = "General", Label = "📢 إعلان عام" },
            new() { Key = "Reward", Label = "🎁 هدية ومكافأة" },
            new() { Key = "Reminder", Label = "👋 تذكير زيارة" },
            new() { Key = "Birthday", Label = "🎂 تهنئة عيد ميلاد" }
        };

        public List<KeyLabelOption> TierFilterOptions { get; } = new()
        {
            new() { Key = "All", Label = "جميع المستويات" },
            new() { Key = "VIP", Label = "VIP" },
            new() { Key = "Gold", Label = "ذهبي" },
            new() { Key = "Silver", Label = "فضي" },
            new() { Key = "Bronze", Label = "برونزي" }
        };

        public List<KeyLabelOption> RecencyFilterOptions { get; } = new()
        {
            new() { Key = "All", Label = "الكل (بدون تقييد)" },
            new() { Key = "Today", Label = "زار اليوم (آخر 24 ساعة)" },
            new() { Key = "Last7Days", Label = "زار خلال آخر 7 أيام" },
            new() { Key = "Last30Days", Label = "زار خلال آخر 30 يوماً" },
            new() { Key = "Inactive7", Label = "غائب منذ 7+ أيام" },
            new() { Key = "Inactive14", Label = "غائب منذ 14+ يوماً" },
            new() { Key = "Inactive30", Label = "غائب منذ 30+ يوماً" },
            new() { Key = "NeverVisited", Label = "سجّل ولم يزر بعد" }
        };

        public LoyaltyViewModel(MainViewModel mainViewModel, long? initialCustomerId = null)
        {
            _mainViewModel = mainViewModel;
            _initialCustomerId = initialCustomerId;

            try
            {
                var products = DataAccess.DatabaseHelper.GetProducts(false)
                    .OrderBy(p => p.NameAr, StringComparer.CurrentCulture)
                    .ToList();
                foreach (var p in products) MenuProducts.Add(p);
            }
            catch { }

            // 0ms Instant Hydration from in-memory cache so opening Loyalty tab never freezes or shows blank screen!
            bool hadCache = LoyaltyService.Instance.TryGetCachedCrmSnapshot(out var cachedCusts, out var cachedSettings, out var cachedNotifs);
            if (hadCache)
            {
                ApplySnapshotToUi(cachedCusts, cachedSettings, cachedNotifs, _initialCustomerId);
                StatusBanner = $"تم عرض {TotalMembersCount} عضواً فوراً — جاري التحديث الصامت في الخلفية...";
            }
            else
            {
                StatusBanner = "جاري تحميل سجل زبائن ROMA Club من السحابة...";
            }

            if (Application.Current?.Dispatcher != null)
            {
                Application.Current.Dispatcher.BeginInvoke(
                    new Action(() => _ = LoadAllAsync(silent: hadCache)),
                    DispatcherPriority.Background);
            }
            else
            {
                _ = LoadAllAsync(silent: hadCache);
            }
        }

        public void RefreshInBackground(long? focusCustomerId = null)
        {
            if (focusCustomerId.HasValue)
            {
                var match = _allCustomers.FirstOrDefault(c => c.Id == focusCustomerId.Value);
                if (match != null)
                {
                    SelectedCustomer = match;
                    SelectedTabIndex = 0;
                }
            }
            _ = LoadAllAsync(silent: _allCustomers.Count > 0, focusCustomerId: focusCustomerId);
        }

        private void ApplySnapshotToUi(
            List<LoyaltyCustomer> customers,
            LoyaltySettings settings,
            List<LoyaltyNotification> notifs,
            long? focusCustomerId = null)
        {
            _allCustomers = customers;
            TotalMembersCount = _allCustomers.Count;
            TotalVisitsSum = _allCustomers.Sum(c => c.TotalVisits);
            TotalVipDiscountMembersCount = _allCustomers.Count(c => c.HasAutoDiscount);

            // Drop selections for removed customers
            var validIds = _allCustomers.Select(c => c.Id).ToHashSet();
            _selectedRecipientIds.RemoveWhere(id => !validIds.Contains(id));
            SelectedRecipientsCount = _selectedRecipientIds.Count;

            ApplyCustomerFilter();
            ApplyAudienceFilter();
            ApplySettingsToUi(settings);

            var nameById = _allCustomers.ToDictionary(c => c.Id, c => c.FullName);
            foreach (var n in notifs)
            {
                if (n.CustomerId.HasValue && nameById.TryGetValue(n.CustomerId.Value, out var name))
                {
                    n.ResolvedCustomerName = name;
                }
            }
            RecentNotifications = new ObservableCollection<LoyaltyNotification>(notifs);

            long? targetId = focusCustomerId ?? SelectedCustomer?.Id;
            if (targetId.HasValue)
            {
                var match = Customers.FirstOrDefault(c => c.Id == targetId.Value);
                if (match != null) SelectedCustomer = match;
            }
            else if (SelectedCustomer == null && Customers.Count > 0)
            {
                SelectedCustomer = Customers[0];
            }
        }

        [RelayCommand]
        private void ClearSearchQuery()
        {
            SearchQuery = string.Empty;
        }

        [RelayCommand]
        private void SelectSingleCustomerForNotification(LoyaltyCustomer? customer)
        {
            var target = customer ?? SelectedCustomer;
            if (target == null) return;

            SendToAllCustomers = false;
            _selectedRecipientIds.Clear();
            _selectedRecipientIds.Add(target.Id);
            AudienceSearchQuery = string.Empty;
            ApplyAudienceFilter();
            SelectedTabIndex = 1; // Switch directly to Notifications tab
            ToastManager.ShowInfo($"تم تحديد «{target.FullName}» لإرسال إشعار خاص مباشر.", "إشعار مخصص");
        }

        [RelayCommand]
        private void SelectAllFilteredAudience()
        {
            _suppressRecipientCallback = true;
            try
            {
                foreach (var item in FilteredAudienceCustomers)
                {
                    item.IsSelected = true;
                    _selectedRecipientIds.Add(item.Customer.Id);
                }
            }
            finally
            {
                _suppressRecipientCallback = false;
            }
            SelectedRecipientsCount = _selectedRecipientIds.Count;
        }

        [RelayCommand]
        private void ClearSelectedAudience()
        {
            _suppressRecipientCallback = true;
            try
            {
                _selectedRecipientIds.Clear();
                foreach (var item in FilteredAudienceCustomers)
                {
                    item.IsSelected = false;
                }
            }
            finally
            {
                _suppressRecipientCallback = false;
            }
            SelectedRecipientsCount = 0;
        }

        [RelayCommand]
        private void ResetAudienceFilters()
        {
            AudienceSearchQuery = string.Empty;
            AudienceMinSpentText = string.Empty;
            AudienceMaxSpentText = string.Empty;
            AudienceMinPointsText = string.Empty;
            AudienceTierFilter = "All";
            AudienceRecencyMode = "All";
            AudienceLastVisitFrom = null;
            AudienceLastVisitTo = null;
            AudienceJoinedFrom = null;
            AudienceJoinedTo = null;
            AudienceBirthdayThisMonthOnly = false;
        }

        [RelayCommand]
        public Task LoadAllAsync() => LoadAllAsync(silent: false, focusCustomerId: null);

        public async Task LoadAllAsync(bool silent, long? focusCustomerId = null)
        {
            if (IsBusy) return;
            IsBusy = true;
            if (!silent)
            {
                StatusBanner = "جاري تحميل سجل زبائن ROMA Club وإعدادات الولاء من السحابة...";
            }

            try
            {
                if (!LoyaltyService.Instance.IsConfigured())
                {
                    StatusBanner = "مفتاح السحابة الأمني (POS Key) غير مفعّل على هذا الجهاز — أدخله مرة واحدة من شاشة الإدارة ← الإعدادات.";
                    return;
                }

                var (customers, settings, notifs) = await LoyaltyService.Instance.GetCrmSnapshotAsync(60);
                ApplySnapshotToUi(customers, settings, notifs, focusCustomerId);
                StatusBanner = $"تم تحديث {TotalMembersCount} عضواً في ROMA Club بنجاح — المزامنة السحابية جاهزة.";
            }
            catch (Exception ex)
            {
                StatusBanner = $"تعذر الاتصال بسحابة الزبائن: {ex.Message}";
                if (!silent) ToastManager.ShowWarning(StatusBanner, "سجل الزبائن");
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void ApplyCustomerFilter()
        {
            var filtered = LoyaltyService.FilterCustomersForCampaign(
                _allCustomers,
                new LoyaltyAudienceFilter { SearchQuery = SearchQuery });

            long? prevId = SelectedCustomer?.Id;
            Customers = new ObservableCollection<LoyaltyCustomer>(filtered);
            if (prevId.HasValue)
            {
                SelectedCustomer = Customers.FirstOrDefault(c => c.Id == prevId.Value);
            }
        }

        private void ApplyAudienceFilter()
        {
            double? minSpent = NumberParser.TryParseDouble(AudienceMinSpentText, out var ms) ? ms : null;
            double? maxSpent = NumberParser.TryParseDouble(AudienceMaxSpentText, out var mx) ? mx : null;
            int? minPoints = NumberParser.TryParseInt(AudienceMinPointsText, out var mp) ? mp : null;

            var filter = new LoyaltyAudienceFilter
            {
                SearchQuery = AudienceSearchQuery,
                MinSpent = minSpent,
                MaxSpent = maxSpent,
                MinPoints = minPoints,
                Tier = AudienceTierFilter,
                RecencyMode = AudienceRecencyMode,
                LastVisitFrom = AudienceLastVisitFrom,
                LastVisitTo = AudienceLastVisitTo,
                JoinedFrom = AudienceJoinedFrom,
                JoinedTo = AudienceJoinedTo,
                BirthdayThisMonthOnly = AudienceBirthdayThisMonthOnly
            };

            var matched = LoyaltyService.FilterCustomersForCampaign(_allCustomers, filter);
            var wrapped = matched
                .Select(c => new SelectableCustomerItem(c, _selectedRecipientIds.Contains(c.Id), OnRecipientToggled))
                .ToList();

            FilteredAudienceCustomers = new ObservableCollection<SelectableCustomerItem>(wrapped);
            SelectedRecipientsCount = _selectedRecipientIds.Count;
        }

        private void OnRecipientToggled(long customerId, bool isSelected)
        {
            if (_suppressRecipientCallback) return;
            if (isSelected) _selectedRecipientIds.Add(customerId);
            else _selectedRecipientIds.Remove(customerId);
            SelectedRecipientsCount = _selectedRecipientIds.Count;
        }

        private void ApplyCustomerDetailToUi(LoyaltyCustomerDetail detail)
        {
            SelectedCustomerRewards = new ObservableCollection<CustomerReward>(detail.Rewards);
            SelectedCustomerTransactions = new ObservableCollection<LoyaltyTransaction>(detail.Transactions);

            var analytics = LoyaltyService.AnalyzeCustomerProfile(detail.Transactions);
            CustomerFavoriteItems = new ObservableCollection<CustomerFavoriteItem>(analytics.TopItems);
            PeakAttendancePeriod = analytics.PeakAttendancePeriod;
            MostFrequentWeekday = analytics.MostFrequentWeekday;
            AverageSpendDisplay = $"{analytics.AverageSpendPerVisit:F2} ₪";
            FirstVisitDisplay = analytics.FirstVisitDisplay;
            LastScanDisplay = analytics.LastScanDisplay;
            OnPropertyChanged(nameof(HasFavoriteItems));
        }

        private async Task LoadSelectedCustomerDetailsAsync(long customerId)
        {
            _detailCts?.Cancel();
            var cts = new CancellationTokenSource();
            _detailCts = cts;

            try
            {
                var detail = await LoyaltyService.Instance.GetCustomerDetailAsync(customerId, cts.Token);
                if (cts.IsCancellationRequested || detail == null || SelectedCustomer?.Id != customerId) return;
                ApplyCustomerDetailToUi(detail);
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private void ApplySettingsToUi(LoyaltySettings s)
        {
            SettingMode = s.Mode;
            SettingCurrencyUnit = s.CurrencyUnit;
            SettingPointsPerCurrency = s.PointsPerCurrency;
            SettingPointsTarget = s.PointsTarget;
            SettingStampMinOrder = s.StampMinOrder;
            SettingStampsTarget = s.StampsTarget;
            SettingAutoRewardEnabled = s.AutoRewardEnabled;
            SettingAutoRewardType = string.IsNullOrWhiteSpace(s.AutoRewardType) ? "FreeDrink" : s.AutoRewardType;
            SettingAutoRewardValue = s.AutoRewardValue;
            SettingAutoRewardTitle = s.AutoRewardTitle;
            SettingPointValueIls = s.PointValueIls >= 0 ? s.PointValueIls : 0.5;
            SettingWalletConversionMode = string.Equals(s.WalletConversionMode, "OnGoal", StringComparison.OrdinalIgnoreCase) ? "OnGoal" : "Instant";
            SettingWelcomeEnabled = s.WelcomeRewardEnabled;
            SettingWelcomeRewardType = string.IsNullOrWhiteSpace(s.WelcomeRewardType) ? "FreeDrink" : s.WelcomeRewardType;
            SettingWelcomeRewardValue = s.WelcomeRewardValue;
            SettingWelcomeRewardTitle = string.IsNullOrWhiteSpace(s.WelcomeRewardTitle) ? "اسبريسو وسط مجاناً (هدية الترحيب)" : s.WelcomeRewardTitle;
            SettingWelcomeExpiryDays = s.WelcomeRewardExpiryDays;
            SettingTiersEnabled = s.TiersEnabled;
            SettingTierSilverVisits = Math.Max(1, s.TierSilverVisits);
            SettingTierSilverSpent = Math.Max(0, s.TierSilverSpent);
            SettingTierGoldVisits = Math.Max(1, s.TierGoldVisits);
            SettingTierGoldSpent = Math.Max(0, s.TierGoldSpent);
            SettingTierVipVisits = Math.Max(1, s.TierVipVisits);
            SettingTierVipSpent = Math.Max(0, s.TierVipSpent);
            SettingBirthdayEnabled = s.BirthdayRewardEnabled;
            SettingBirthdayRewardType = s.BirthdayRewardType;
            SettingBirthdayRewardValue = s.BirthdayRewardValue;
            SettingBirthdayRewardTitle = s.BirthdayRewardTitle;
            SettingInactivityDays = s.InactivityReminderDays;
            SettingInactivityMessage = s.InactivityReminderMessage;
        }

        [RelayCommand]
        private async Task SaveCustomerTierAsync()
        {
            if (SelectedCustomer == null) return;
            var (ok, tier, locked) = await LoyaltyService.Instance.UpdateCustomerTierAsync(SelectedCustomer.Id, EditCustomerTierSelection);
            if (ok)
            {
                SelectedCustomer.Tier = tier;
                SelectedCustomer.TierLocked = locked;
                string label = locked ? $"تم تثبيت فئة {SelectedCustomer.TierArabic}" : $"تم تفعيل الحساب التلقائي للفئة ({SelectedCustomer.TierArabic})";
                ToastManager.ShowSuccess(label, "فئة الزبون");
                await LoadAllAsync(silent: true, focusCustomerId: SelectedCustomer.Id);
            }
            else
            {
                ToastManager.ShowWarning("تعذر تحديث فئة الزبون حالياً.", "فئة الزبون");
            }
        }

        [RelayCommand]
        private async Task DeleteSelectedCustomerAsync()
        {
            if (SelectedCustomer == null) return;
            var target = SelectedCustomer;
            var confirm = MessageBox.Show(
                $"هل أنت متأكد من حذف الزبون «{target.FullName}» ({target.CardCode}) نهائياً؟\nسيتم حذف بطاقته وهداياه وسجل زياراته بالكامل.",
                "تأكيد حذف الزبون",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No,
                MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            if (confirm != MessageBoxResult.Yes) return;

            IsBusy = true;
            try
            {
                bool ok = await LoyaltyService.Instance.DeleteCustomerAsync(target.Id);
                if (ok)
                {
                    _selectedRecipientIds.Remove(target.Id);
                    _allCustomers.RemoveAll(c => c.Id == target.Id);
                    SelectedCustomer = null;
                    TotalMembersCount = _allCustomers.Count;
                    TotalVisitsSum = _allCustomers.Sum(c => c.TotalVisits);
                    TotalVipDiscountMembersCount = _allCustomers.Count(c => c.HasAutoDiscount);
                    ApplyCustomerFilter();
                    ApplyAudienceFilter();
                    ToastManager.ShowSuccess($"تم حذف حساب الزبون «{target.FullName}» بنجاح.", "حذف الزبون");
                }
                else
                {
                    ToastManager.ShowWarning("تعذر حذف الزبون حالياً.", "حذف الزبون");
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task ApplyQuickAutoDiscountPresetAsync(string? preset)
        {
            if (SelectedCustomer == null || string.IsNullOrWhiteSpace(preset)) return;
            var parts = preset.Split(':');
            if (parts.Length != 2) return;

            string type = parts[0].Trim();
            if (!double.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double val))
                val = 0;

            EditAutoDiscountType = type;
            EditAutoDiscountValue = val;
            await SaveCustomerAutoDiscountAsync();
        }

        [RelayCommand]
        private async Task SaveCustomerAutoDiscountAsync()
        {
            if (SelectedCustomer == null) return;
            if (EditAutoDiscountType == "Percent" && (EditAutoDiscountValue <= 0 || EditAutoDiscountValue > 100))
            {
                MessageBox.Show("نسبة الخصم الدائم يجب أن تكون بين 1% و 100%.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (EditAutoDiscountType == "Fixed" && EditAutoDiscountValue <= 0)
            {
                MessageBox.Show("مبلغ الخصم الثابت يجب أن يكون أكبر من الصفر.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            bool ok = await LoyaltyService.Instance.UpdateCustomerAutoDiscountAsync(
                SelectedCustomer.Id, EditAutoDiscountType, EditAutoDiscountValue);

            if (ok)
            {
                string label = EditAutoDiscountType == "Percent"
                    ? $"خصم دائم {EditAutoDiscountValue:0.##}%"
                    : (EditAutoDiscountType == "Fixed" ? $"خصم دائم {EditAutoDiscountValue:0.##} ₪" : "إلغاء الخصم الدائم");
                ToastManager.ShowSuccess($"تم حفظ ({label}) للزبون {SelectedCustomer.FullName} — سيُطبّق تلقائياً عند كل مسح!", "الخصم الدائم");
                await LoadAllAsync(silent: true);
            }
            else
            {
                ToastManager.ShowWarning("تعذر حفظ الخصم الدائم حالياً.", "الخصم الدائم");
            }
        }

        [RelayCommand]
        private async Task SaveCustomerProfileAsync()
        {
            if (SelectedCustomer == null) return;
            if (string.IsNullOrWhiteSpace(EditFullName))
            {
                MessageBox.Show("الاسم الكامل حقل إلزامي.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.IsNullOrWhiteSpace(EditPhone) && !SelectedCustomer.HasEmail)
            {
                MessageBox.Show("رقم الهاتف إلزامي للزبائن غير المسجلين عبر Google.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string? cleanBirth = string.IsNullOrWhiteSpace(EditBirthDate) ? null : EditBirthDate.Trim();
            if (cleanBirth != null && !DateTime.TryParse(cleanBirth, out _))
            {
                MessageBox.Show("صيغة تاريخ الميلاد غير صالحة. استخدم الصيغة YYYY-MM-DD (مثال: 1998-05-21) أو اتركه فارغاً.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            bool ok = await LoyaltyService.Instance.UpdateCustomerProfileAsync(
                SelectedCustomer.Id, EditFullName, EditPhone, cleanBirth, EditAutoDiscountType, EditAutoDiscountValue);
            if (ok)
            {
                ToastManager.ShowSuccess("تم تحديث بيانات الزبون وخصمه الدائم بنجاح!", "سجل الزبائن");
                await LoadAllAsync(silent: true);
            }
            else
            {
                ToastManager.ShowWarning("تعذر حفظ بيانات الزبون (ربما رقم الهاتف مستخدم مسبقاً).", "سجل الزبائن");
            }
        }

        [RelayCommand]
        private async Task ResetSelectedCustomerPasswordAsync()
        {
            if (SelectedCustomer == null) return;
            var newPwd = InputDialog.Show(
                Application.Current.MainWindow,
                $"أدخل كلمة المرور الجديدة للزبون ({SelectedCustomer.FullName}) — 4 أحرف/أرقام على الأقل:",
                "");

            if (string.IsNullOrWhiteSpace(newPwd)) return;
            if (newPwd.Trim().Length < 4)
            {
                MessageBox.Show("كلمة المرور يجب أن تكون 4 أحرف/أرقام على الأقل.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var (ok, msg) = await LoyaltyService.Instance.ResetCustomerPasswordAsync(SelectedCustomer.Id, newPwd.Trim());
            if (ok) ToastManager.ShowSuccess(msg, "كلمة مرور الزبون");
            else ToastManager.ShowWarning(msg, "كلمة مرور الزبون");
        }

        [RelayCommand]
        private async Task ApplyManualBalanceAdjustAsync()
        {
            if (SelectedCustomer == null) return;
            if (AdjustPointsDelta == 0 && AdjustStampsDelta == 0 && Math.Abs(AdjustWalletDelta) < 0.001)
            {
                ToastManager.ShowWarning("أدخل قيمة موجبة أو سالبة لتعديل النقاط أو الأختام أو رصيد المحفظة.", "تعديل الرصيد");
                return;
            }

            string adminName = _mainViewModel.CurrentUser?.Username ?? "مدير النظام";
            bool ok = await LoyaltyService.Instance.AdjustCustomerBalanceAsync(
                SelectedCustomer.Id,
                AdjustPointsDelta,
                AdjustStampsDelta,
                AdjustNotes,
                adminName,
                AdjustWalletDelta);

            if (ok)
            {
                AdjustPointsDelta = 0;
                AdjustStampsDelta = 0;
                AdjustWalletDelta = 0;
                AdjustNotes = string.Empty;
                ToastManager.ShowSuccess("تم تعديل رصيد الزبون والمحفظة وتسجيل الحركة بنجاح!", "تعديل الرصيد");
                await LoadAllAsync(silent: true, focusCustomerId: SelectedCustomer.Id);
            }
            else
            {
                ToastManager.ShowWarning("تعذر تعديل رصيد الزبون حالياً.", "تعديل الرصيد");
            }
        }

        [RelayCommand]
        private async Task GrantManualGiftAsync()
        {
            if (SelectedCustomer == null) return;
            if (string.IsNullOrWhiteSpace(NewGiftTitle))
            {
                MessageBox.Show("يرجى إدخال عنوان الهدية أو الخصم.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            DateTime? expires = NewGiftExpiryDays > 0 ? DateTime.Now.AddDays(NewGiftExpiryDays) : null;
            string adminName = _mainViewModel.CurrentUser?.Username ?? "مدير النظام";

            bool ok = await LoyaltyService.Instance.GrantManualRewardAsync(
                SelectedCustomer.Id,
                NewGiftTitle,
                NewGiftType,
                NewGiftValue,
                expires,
                NewGiftNotes,
                adminName,
                NotifyOnManualGift);

            if (ok)
            {
                NewGiftNotes = string.Empty;
                ToastManager.ShowSuccess($"تم إضافة الهدية ({NewGiftTitle}) للزبون {SelectedCustomer.FullName} بنجاح!", "هدية يدوية");
                await LoadSelectedCustomerDetailsAsync(SelectedCustomer.Id);
            }
            else
            {
                ToastManager.ShowWarning("تعذر إضافة الهدية حالياً.", "هدية يدوية");
            }
        }

        [RelayCommand]
        private async Task MarkRewardRedeemedAsync(CustomerReward? reward)
        {
            if (reward == null || SelectedCustomer == null) return;
            if (await LoyaltyService.Instance.UpdateRewardStatusAsync(reward.Id, "Redeemed"))
            {
                ToastManager.ShowSuccess("تم وسم الهدية كمستخدمة.", "إدارة الهدايا");
                await LoadSelectedCustomerDetailsAsync(SelectedCustomer.Id);
            }
        }

        [RelayCommand]
        private async Task DeleteRewardAsync(CustomerReward? reward)
        {
            if (reward == null || SelectedCustomer == null) return;
            var confirm = MessageBox.Show($"هل تريد حذف الهدية '{reward.Title}' من حساب الزبون؟", "تأكيد الحذف", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            if (confirm != MessageBoxResult.Yes) return;

            if (await LoyaltyService.Instance.DeleteRewardAsync(reward.Id))
            {
                ToastManager.ShowSuccess("تم حذف الهدية بنجاح.", "إدارة الهدايا");
                await LoadSelectedCustomerDetailsAsync(SelectedCustomer.Id);
            }
        }

        [RelayCommand]
        private async Task SendCampaignNotificationAsync()
        {
            if (string.IsNullOrWhiteSpace(NotifTitle) || string.IsNullOrWhiteSpace(NotifBody))
            {
                MessageBox.Show("يرجى إدخال عنوان ونص الإشعار أو العرض.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            IReadOnlyList<long>? targetIds = null;
            if (!SendToAllCustomers)
            {
                if (_selectedRecipientIds.Count == 0)
                {
                    MessageBox.Show("يرجى تحديد زبون واحد على الأقل من قائمة الزبائن المفلترة أو تفعيل «إرسال لجميع الزبائن».", "تحديد المستلمين", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                targetIds = _selectedRecipientIds.ToList();
            }

            string finalTitle = LoyaltyService.FormatNotificationTitleWithType(NotifType, NotifTitle, IncludeNotifTypeInTitle);

            IsBusy = true;
            try
            {
                var (ok, _, msg) = await LoyaltyService.Instance.SendTargetedNotificationAsync(
                    targetIds, finalTitle, NotifBody, NotifType);

                if (ok)
                {
                    NotifTitle = string.Empty;
                    NotifBody = string.Empty;
                    ToastManager.ShowSuccess(msg, "إرسال إشعار");
                    await ReloadNotificationsWithNamesAsync();
                }
                else
                {
                    ToastManager.ShowWarning(msg, "إرسال إشعار");
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task ReloadNotificationsWithNamesAsync()
        {
            var nameById = _allCustomers.ToDictionary(c => c.Id, c => c.FullName);
            var notifs = await LoyaltyService.Instance.GetRecentNotificationsAsync(60);
            foreach (var n in notifs)
            {
                if (n.CustomerId.HasValue && nameById.TryGetValue(n.CustomerId.Value, out var name))
                    n.ResolvedCustomerName = name;
            }
            RecentNotifications = new ObservableCollection<LoyaltyNotification>(notifs);
        }

        [RelayCommand]
        private async Task DeleteNotificationAsync(LoyaltyNotification? notification)
        {
            if (notification == null) return;
            if (await LoyaltyService.Instance.DeleteNotificationAsync(notification.Id))
            {
                RecentNotifications.Remove(notification);
                ToastManager.ShowSuccess("تم حذف الإشعار نهائياً.", "إدارة الإشعارات");
            }
            else
            {
                ToastManager.ShowWarning("تعذر حذف الإشعار حالياً.", "إدارة الإشعارات");
            }
        }

        [RelayCommand]
        private async Task ClearAllNotificationsAsync()
        {
            if (RecentNotifications.Count == 0) return;
            var confirm = MessageBox.Show(
                "هل تريد حذف جميع الإشعارات المرسلة نهائياً من السحابة ومن جميع هواتف الزبائن؟",
                "تأكيد مسح الكل",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No,
                MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            if (confirm != MessageBoxResult.Yes) return;

            IsBusy = true;
            try
            {
                if (await LoyaltyService.Instance.ClearAllNotificationsAsync())
                {
                    RecentNotifications.Clear();
                    ToastManager.ShowSuccess("تم مسح جميع الإشعارات بنجاح.", "إدارة الإشعارات");
                }
                else
                {
                    ToastManager.ShowWarning("تعذر مسح الإشعارات حالياً.", "إدارة الإشعارات");
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task RunBirthdayCheckNowAsync()
        {
            IsBusy = true;
            try
            {
                var (bdayCount, _) = await LoyaltyService.Instance.RunAutomatedRemindersAsync(sendInactivityReminders: false);
                ToastManager.ShowInfo(
                    bdayCount > 0
                        ? $"تم إصدار وإرسال {bdayCount} هدية عيد ميلاد للزبائن الذين يصادف عيد ميلادهم اليوم!"
                        : "لا يوجد زبائن يصادف عيد ميلادهم اليوم (أو تم إرسال هداياهم مسبقاً هذا العام).",
                    "هدايا أعياد الميلاد");
                await LoadAllAsync(silent: true);
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task SendInactivityRemindersNowAsync()
        {
            var confirm = MessageBox.Show(
                $"سيتم إرسال إشعار تذكيري لكل الزبائن الذين لم يزوروا المقهى منذ {SettingInactivityDays} يوماً فأكثر.\nهل تريد الإرسال الآن؟",
                "تأكيد إرسال التذكيرات",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.Yes,
                MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            if (confirm != MessageBoxResult.Yes) return;

            IsBusy = true;
            try
            {
                var (bdayCount, inactiveCount) = await LoyaltyService.Instance.RunAutomatedRemindersAsync(sendInactivityReminders: true);
                ToastManager.ShowSuccess(
                    $"تم إرسال تذكير زيارة إلى {inactiveCount} زبون غائب" + (bdayCount > 0 ? $" + {bdayCount} هدية عيد ميلاد!" : "!"),
                    "التذكيرات التلقائية");
                await ReloadNotificationsWithNamesAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task SaveLoyaltySettingsAsync()
        {
            if (!IsAdmin)
            {
                MessageBox.Show("تعديل قواعد وطريقة احتساب نظام الولاء متاح لمدير النظام فقط.", "صلاحيات الإدارة", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (SettingCurrencyUnit <= 0 || SettingPointsTarget <= 0 || SettingStampsTarget <= 0)
            {
                MessageBox.Show("يرجى إدخال قيم صحيحة أكبر من الصفر لمعادلات النقاط والأختام.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            IsBusy = true;
            try
            {
                var settings = new LoyaltySettings
                {
                    Mode = SettingMode,
                    CurrencyUnit = SettingCurrencyUnit,
                    PointsPerCurrency = SettingPointsPerCurrency,
                    PointsTarget = SettingPointsTarget,
                    StampMinOrder = SettingStampMinOrder,
                    StampsTarget = SettingStampsTarget,
                    AutoRewardEnabled = SettingAutoRewardEnabled,
                    AutoRewardType = SettingAutoRewardType,
                    AutoRewardValue = SettingAutoRewardValue,
                    AutoRewardTitle = SettingAutoRewardTitle,
                    PointValueIls = Math.Max(0, SettingPointValueIls),
                    WalletConversionMode = string.Equals(SettingWalletConversionMode, "OnGoal", StringComparison.OrdinalIgnoreCase) ? "OnGoal" : "Instant",
                    WelcomeRewardEnabled = SettingWelcomeEnabled,
                    WelcomeRewardType = SettingWelcomeRewardType,
                    WelcomeRewardValue = Math.Max(0, SettingWelcomeRewardValue),
                    WelcomeRewardTitle = SettingWelcomeRewardTitle,
                    WelcomeRewardExpiryDays = Math.Max(0, SettingWelcomeExpiryDays),
                    TiersEnabled = SettingTiersEnabled,
                    TierSilverVisits = Math.Max(1, SettingTierSilverVisits),
                    TierSilverSpent = Math.Max(0, SettingTierSilverSpent),
                    TierGoldVisits = Math.Max(1, SettingTierGoldVisits),
                    TierGoldSpent = Math.Max(0, SettingTierGoldSpent),
                    TierVipVisits = Math.Max(1, SettingTierVipVisits),
                    TierVipSpent = Math.Max(0, SettingTierVipSpent),
                    BirthdayRewardEnabled = SettingBirthdayEnabled,
                    BirthdayRewardType = SettingBirthdayRewardType,
                    BirthdayRewardValue = SettingBirthdayRewardValue,
                    BirthdayRewardTitle = SettingBirthdayRewardTitle,
                    InactivityReminderDays = SettingInactivityDays,
                    InactivityReminderMessage = SettingInactivityMessage
                };

                bool ok = await LoyaltyService.Instance.SaveSettingsAsync(settings);
                if (ok)
                {
                    ToastManager.ShowSuccess("تم حفظ قواعد الاحتساب وتحديث جميع أجهزة الكاشير وتطبيق الزبائن فوراً!", "قواعد الولاء");
                }
                else
                {
                    ToastManager.ShowWarning("تعذر حفظ الإعدادات على السحابة.", "قواعد الولاء");
                }
            }
            finally
            {
                IsBusy = false;
            }
        }
    }
}
