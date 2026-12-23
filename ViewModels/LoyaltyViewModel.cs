using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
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

    public partial class LoyaltyViewModel : ObservableObject
    {
        private readonly MainViewModel _mainViewModel;
        private readonly long? _initialCustomerId;
        private List<LoyaltyCustomer> _allCustomers = new();

        public bool IsAdmin => _mainViewModel.IsAdmin;

        [ObservableProperty] private bool _isBusy = false;
        [ObservableProperty] private string _statusBanner = string.Empty;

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
        [ObservableProperty] private ObservableCollection<CustomerReward> _selectedCustomerRewards = new();
        [ObservableProperty] private ObservableCollection<LoyaltyTransaction> _selectedCustomerTransactions = new();

        // Selected Customer Attendance & Favorite Drinks Analytics
        [ObservableProperty] private ObservableCollection<CustomerFavoriteItem> _customerFavoriteItems = new();
        [ObservableProperty] private string _peakAttendancePeriod = "غير محدد بعد";
        [ObservableProperty] private string _mostFrequentWeekday = "غير محدد بعد";
        [ObservableProperty] private string _averageSpendDisplay = "0.00 ₪";
        [ObservableProperty] private string _firstVisitDisplay = "لا توجد زيارات بعد";
        [ObservableProperty] private string _lastScanDisplay = "لا توجد عمليات مسح بعد";

        // Manual Balance Adjustment
        [ObservableProperty] private int _adjustPointsDelta = 0;
        [ObservableProperty] private int _adjustStampsDelta = 0;
        [ObservableProperty] private string _adjustNotes = string.Empty;

        // Grant Manual Gift Form
        [ObservableProperty] private string _newGiftTitle = "كاسة مجانية خاصة من إدارة روما";
        [ObservableProperty] private string _newGiftType = "FreeDrink";
        [ObservableProperty] private double _newGiftValue = 15.0;
        [ObservableProperty] private int _newGiftExpiryDays = 30;
        [ObservableProperty] private string _newGiftNotes = string.Empty;
        [ObservableProperty] private bool _notifyOnManualGift = true;

        // Notifications & Campaigns Tab
        [ObservableProperty] private bool _sendToAllCustomers = true;
        [ObservableProperty] private string _notifTitle = string.Empty;
        [ObservableProperty] private string _notifBody = string.Empty;
        [ObservableProperty] private string _notifType = "Offer";
        [ObservableProperty] private ObservableCollection<LoyaltyNotification> _recentNotifications = new();

        // Admin-Configurable Loyalty Settings Tab
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private string _settingMode = "Points";
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private double _settingCurrencyUnit = 1.0;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private double _settingPointsPerCurrency = 1.0;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private int _settingPointsTarget = 100;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private double _settingStampMinOrder = 10.0;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private int _settingStampsTarget = 7;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private string _settingAutoRewardType = "FreeDrink";
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private double _settingAutoRewardValue = 15.0;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(RulesLivePreviewText))] private string _settingAutoRewardTitle = "كاسة مجانية من ROMA Cafe";
        [ObservableProperty] private bool _settingBirthdayEnabled = true;
        [ObservableProperty] private string _settingBirthdayRewardType = "FreeDrink";
        [ObservableProperty] private double _settingBirthdayRewardValue = 20.0;
        [ObservableProperty] private string _settingBirthdayRewardTitle = "هدية عيد ميلادك من ROMA Cafe!";
        [ObservableProperty] private int _settingInactivityDays = 14;
        [ObservableProperty] private string _settingInactivityMessage = string.Empty;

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
                    parts.Add($"+{calc.PointsEarned} نقطة (والمكافأة عند {sample.PointsTarget} نقطة)");
                if (SettingMode == "Stamps" || SettingMode == "Both")
                    parts.Add($"+{calc.StampsEarned} ختم (والمكافأة عند {sample.StampsTarget} أختام)");
                string title = string.IsNullOrWhiteSpace(SettingAutoRewardTitle) ? "المكافأة التلقائية" : SettingAutoRewardTitle.Trim();
                return $"مثال حي: فاتورة بقيمة 30 ₪ تمنح الزبون {string.Join(" و ", parts)} ← ثم تفتح له تلقائياً: «{title}».";
            }
        }

        public List<KeyLabelOption> AutoDiscountTypes { get; } = new()
        {
            new() { Key = "None", Label = "بدون خصم تلقائي" },
            new() { Key = "Percent", Label = "خصم نسبة مئوية (%) على كل طلب" },
            new() { Key = "Fixed", Label = "خصم مبلغ ثابت (₪) على كل طلب" }
        };

        public List<KeyLabelOption> LoyaltyModes { get; } = new()
        {
            new() { Key = "Points", Label = "نظام النقاط حسب قيمة الفاتورة (Points)" },
            new() { Key = "Stamps", Label = "نظام الأختام / الكاسات حسب الزيارة (Stamps)" },
            new() { Key = "Both", Label = "الاثنان معاً (نقاط + أختام)" }
        };

        public List<KeyLabelOption> RewardTypes { get; } = new()
        {
            new() { Key = "FreeDrink", Label = "مشروب / كاسة مجانية (حد أقصى ₪)" },
            new() { Key = "PercentDiscount", Label = "خصم نسبة مئوية (%)" },
            new() { Key = "FixedDiscount", Label = "خصم مبلغ ثابت (₪)" },
            new() { Key = "CustomGift", Label = "هدية مخصصة (بقيمة ₪)" }
        };

        public List<KeyLabelOption> NotificationTypes { get; } = new()
        {
            new() { Key = "Offer", Label = "عرض خاص" },
            new() { Key = "Reward", Label = "هدية / مكافأة" },
            new() { Key = "Reminder", Label = "تذكير زيارة" },
            new() { Key = "General", Label = "إعلان عام" }
        };

        public LoyaltyViewModel(MainViewModel mainViewModel, long? initialCustomerId = null)
        {
            _mainViewModel = mainViewModel;
            _initialCustomerId = initialCustomerId;
            _ = LoadAllAsync();
        }

        [RelayCommand]
        private void ClearSearchQuery()
        {
            SearchQuery = string.Empty;
        }

        [RelayCommand]
        public async Task LoadAllAsync()
        {
            if (IsBusy) return;
            IsBusy = true;
            StatusBanner = "جاري تحميل سجل زبائن ROMA Club وإعدادات الولاء من السحابة...";

            try
            {
                if (!LoyaltyService.Instance.IsConfigured())
                {
                    StatusBanner = "مفتاح السحابة الأمني (POS Key) غير مفعّل على هذا الجهاز — أدخله مرة واحدة من شاشة الإدارة ← الإعدادات.";
                    return;
                }

                var (customers, settings, notifs) = await LoyaltyService.Instance.GetCrmSnapshotAsync(50);

                _allCustomers = customers;
                TotalMembersCount = _allCustomers.Count;
                TotalVisitsSum = _allCustomers.Sum(c => c.TotalVisits);
                TotalVipDiscountMembersCount = _allCustomers.Count(c => c.HasAutoDiscount);
                ApplyCustomerFilter();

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

                long? targetId = _initialCustomerId ?? SelectedCustomer?.Id;
                if (targetId.HasValue)
                {
                    var match = Customers.FirstOrDefault(c => c.Id == targetId.Value);
                    if (match != null) SelectedCustomer = match;
                }
                else if (SelectedCustomer == null && Customers.Count > 0)
                {
                    SelectedCustomer = Customers[0];
                }

                StatusBanner = $"تم تحميل {TotalMembersCount} عضواً في ROMA Club بنجاح — المزامنة السحابية جاهزة.";
            }
            catch (Exception ex)
            {
                StatusBanner = $"تعذر الاتصال بسحابة الزبائن: {ex.Message}";
                ToastManager.ShowWarning(StatusBanner, "سجل الزبائن");
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void ApplyCustomerFilter()
        {
            var q = SearchQuery?.Trim();
            IEnumerable<LoyaltyCustomer> filtered = _allCustomers;
            if (!string.IsNullOrWhiteSpace(q))
            {
                string normPhone = LoyaltyService.NormalizePhone(q);
                string normCard = LoyaltyService.NormalizeCardCode(q);
                filtered = filtered.Where(c =>
                    (!string.IsNullOrEmpty(normCard) && c.CardCode.Equals(normCard, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(normPhone) && c.Phone.Contains(normPhone, StringComparison.OrdinalIgnoreCase)) ||
                    c.CardCode.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.Phone.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.FullName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    ArabicSearchHelper.IsMatch(c.FullName, q));
            }

            long? prevId = SelectedCustomer?.Id;
            Customers = new ObservableCollection<LoyaltyCustomer>(filtered);
            if (prevId.HasValue)
            {
                SelectedCustomer = Customers.FirstOrDefault(c => c.Id == prevId.Value);
            }
        }

        private async Task LoadSelectedCustomerDetailsAsync(long customerId)
        {
            try
            {
                var detail = await LoyaltyService.Instance.GetCustomerDetailAsync(customerId);
                if (detail == null || SelectedCustomer?.Id != customerId) return;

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
            SettingAutoRewardType = s.AutoRewardType;
            SettingAutoRewardValue = s.AutoRewardValue;
            SettingAutoRewardTitle = s.AutoRewardTitle;
            SettingBirthdayEnabled = s.BirthdayRewardEnabled;
            SettingBirthdayRewardType = s.BirthdayRewardType;
            SettingBirthdayRewardValue = s.BirthdayRewardValue;
            SettingBirthdayRewardTitle = s.BirthdayRewardTitle;
            SettingInactivityDays = s.InactivityReminderDays;
            SettingInactivityMessage = s.InactivityReminderMessage;
        }

        [RelayCommand]
        private async Task ApplyQuickAutoDiscountPresetAsync(string? preset)
        {
            if (SelectedCustomer == null || string.IsNullOrWhiteSpace(preset)) return;
            var parts = preset.Split(':');
            if (parts.Length != 2) return;

            string type = parts[0].Trim();
            if (!double.TryParse(parts[1], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double val))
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
                await LoadAllAsync();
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
            if (string.IsNullOrWhiteSpace(EditFullName) || string.IsNullOrWhiteSpace(EditPhone))
            {
                MessageBox.Show("الاسم ورقم الهاتف حقول إلزامية.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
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
                await LoadAllAsync();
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
            if (AdjustPointsDelta == 0 && AdjustStampsDelta == 0)
            {
                ToastManager.ShowWarning("أدخل قيمة موجبة أو سالبة لتعديل النقاط أو الأختام.", "تعديل الرصيد");
                return;
            }

            string adminName = _mainViewModel.CurrentUser?.Username ?? "مدير النظام";
            bool ok = await LoyaltyService.Instance.AdjustCustomerBalanceAsync(
                SelectedCustomer.Id,
                AdjustPointsDelta,
                AdjustStampsDelta,
                AdjustNotes,
                adminName);

            if (ok)
            {
                AdjustPointsDelta = 0;
                AdjustStampsDelta = 0;
                AdjustNotes = string.Empty;
                ToastManager.ShowSuccess("تم تعديل رصيد الزبون وتسجيل الحركة بنجاح!", "تعديل الرصيد");
                await LoadAllAsync();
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

            long? targetId = SendToAllCustomers ? null : SelectedCustomer?.Id;
            if (!SendToAllCustomers && !targetId.HasValue)
            {
                MessageBox.Show("يرجى اختيار زبون محدد من القائمة أو تفعيل خيار (إرسال لجميع الزبائن).", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            IsBusy = true;
            try
            {
                var (ok, _, msg) = await LoyaltyService.Instance.SendNotificationAsync(targetId, NotifTitle, NotifBody, NotifType);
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
            var notifs = await LoyaltyService.Instance.GetRecentNotificationsAsync(50);
            foreach (var n in notifs)
            {
                if (n.CustomerId.HasValue && nameById.TryGetValue(n.CustomerId.Value, out var name))
                    n.ResolvedCustomerName = name;
            }
            RecentNotifications = new ObservableCollection<LoyaltyNotification>(notifs);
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
                await LoadAllAsync();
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
                    AutoRewardType = SettingAutoRewardType,
                    AutoRewardValue = SettingAutoRewardValue,
                    AutoRewardTitle = SettingAutoRewardTitle,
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
