using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DoubleShoter.DataAccess;
using DoubleShoter.Models;
using DoubleShoter.Helpers;

namespace DoubleShoter.ViewModels
{
    public partial class MainViewModel : ObservableObject, IDisposable
    {
        [ObservableProperty]
        private ObservableObject? _currentViewModel;
        private LoyaltyViewModel? _cachedLoyaltyViewModel;

        partial void OnCurrentViewModelChanging(ObservableObject? oldValue, ObservableObject? newValue)
        {
            if (oldValue is IDisposable disposable && !ReferenceEquals(oldValue, newValue))
            {
                try { disposable.Dispose(); } catch { }
            }
        }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsLoggedIn))]
        [NotifyPropertyChangedFor(nameof(IsAdmin))]
        private User? _currentUser;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsShiftMismatch))]
        [NotifyPropertyChangedFor(nameof(IsShiftActive))]
        private Shift? _activeShift;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsShiftMismatch))]
        private string _activeShiftCashierName = string.Empty;

        [ObservableProperty]
        private string _smartGreeting = string.Empty;

        [ObservableProperty]
        private string _currentTime = string.Empty;

        [ObservableProperty]
        private string _currentDate = string.Empty;

        [ObservableProperty]
        private string _weatherTemp = string.Empty;

        [ObservableProperty]
        private string _weatherText = string.Empty;

        [ObservableProperty]
        private string _weatherIcon = "☀️";

        [ObservableProperty]
        private string _weatherCity = "عمان";

        [ObservableProperty]
        private bool _isWeatherVisible = false;

        [ObservableProperty]
        private bool _isYoutubeVisible = false;

        [ObservableProperty]
        private bool _isYoutubeMiniVisible = false;

        [ObservableProperty]
        private bool _isCloudConnected = false;

        [ObservableProperty]
        private string _cloudConnectionTooltip = "السحابة: جاري الاتصال...";

        public static bool IsAdminRole(string? role) =>
            !string.IsNullOrWhiteSpace(role) &&
            (role.Trim().Equals("Admin", StringComparison.OrdinalIgnoreCase) ||
             role.Trim() == "مدير النظام");

        public bool IsLoggedIn => CurrentUser != null;
        public bool IsAdmin => IsAdminRole(CurrentUser?.Role);
        public bool IsShiftActive => ActiveShift != null;
        public bool IsShiftMismatch => ActiveShift != null && CurrentUser != null && ActiveShift.CashierId != CurrentUser.Id;

        private System.Windows.Threading.DispatcherTimer? _timer;
        private int _weatherUpdateCounter = 0;
        private int _otaPollCounter = 0;
        private bool _hasCheckedUpdatesThisSession = false;
        private bool _isBackgroundUpdateCheckRunning = false;
        private string? _dismissedUpdateVersion = null;
        private string? _lastNotifiedUpdateVersion = null;

        public DoubleShoter.Services.UpdateReleaseInfo? LatestAvailableUpdate { get; set; }

        partial void OnActiveShiftChanged(Shift? value)
        {
            UpdateActiveShiftCashierName();
            OnPropertyChanged(nameof(IsShiftMismatch));
            OnPropertyChanged(nameof(IsShiftActive));
        }

        partial void OnCurrentUserChanged(User? value)
        {
            UpdateActiveShiftCashierName();
            OnPropertyChanged(nameof(IsShiftMismatch));
            UpdateGreetingAndTime();
            if (value != null)
            {
                _ = LoadWeatherAsync();
                if (IsAdminRole(value.Role) && LatestAvailableUpdate != null)
                {
                    ToastManager.ShowInfo(
                        $"يتوفر تحديث جديد للنظام (v{LatestAvailableUpdate.Version})! افتح شاشة الإدارة ← الإعدادات للتثبيت بضغطة زر.",
                        "تحديث متاح للنظام");
                }
            }
        }

        /// <summary>
        /// Runs automatically on application startup (including first launch after installation)
        /// and shows an interactive live update dialog directly to the user whenever a newer release exists.
        /// </summary>
        public async Task CheckForUpdatesOnStartupAsync(Window? ownerWindow)
        {
            if (_hasCheckedUpdatesThisSession) return;
            _hasCheckedUpdatesThisSession = true;

            try
            {
                var result = await DoubleShoter.Services.AutoUpdateService.Instance.CheckForUpdateAsync();
                if (!DoubleShoter.Services.AutoUpdateService.ShouldPromptStartupUpdate(result, _dismissedUpdateVersion))
                {
                    return;
                }

                var release = result.ReleaseInfo!;
                LatestAvailableUpdate = release;
                _lastNotifiedUpdateVersion = release.Version;

                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null) return;

                await dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        var owner = ownerWindow ?? Application.Current?.MainWindow;
                        if (owner == null || !owner.IsLoaded) return;

                        var dialog = new Views.UpdatePromptDialog(result.CurrentVersion, release)
                        {
                            Owner = owner
                        };
                        dialog.ShowDialog();

                        if (dialog.WasDismissedByUser)
                        {
                            _dismissedUpdateVersion = release.Version;
                            ToastManager.ShowInfo(
                                $"يمكنك تثبيت الإصدار v{release.Version} في أي وقت من شاشة الإدارة ← الإعدادات.",
                                "تحديث متاح");
                        }
                    }
                    catch (Exception exUi)
                    {
                        System.Diagnostics.Debug.WriteLine($"Startup update dialog skipped: {exUi.Message}");
                    }
                }).Task;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Startup update check skipped: {ex.Message}");
            }
        }

        /// <summary>
        /// Ultra-lightweight 2-minute live update watcher (400-byte static latest.json check, zero GitHub API rate limits)
        /// so running POS terminals notice new releases almost immediately without restarting or interrupting sales.
        /// </summary>
        private async Task CheckForUpdatesInBackgroundAsync()
        {
            if (_isBackgroundUpdateCheckRunning) return;
            _isBackgroundUpdateCheckRunning = true;
            try
            {
                var result = await DoubleShoter.Services.AutoUpdateService.Instance.CheckForUpdateAsync();
                if (!DoubleShoter.Services.AutoUpdateService.ShouldPromptStartupUpdate(result, _dismissedUpdateVersion))
                {
                    return;
                }

                var release = result.ReleaseInfo!;
                LatestAvailableUpdate = release;

                if (string.Equals(_lastNotifiedUpdateVersion, release.Version, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _lastNotifiedUpdateVersion = release.Version;
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    ToastManager.ShowInfo(
                        $"وصل تحديث جديد للنظام (v{release.Version})! افتح الإدارة ← الإعدادات للتثبيت الفوري بضغطة زر.",
                        "تحديث جديد جاهز");
                });
            }
            catch { }
            finally
            {
                _isBackgroundUpdateCheckRunning = false;
            }
        }

        private void UpdateActiveShiftCashierName()
        {
            if (ActiveShift == null)
            {
                ActiveShiftCashierName = string.Empty;
                return;
            }
            try
            {
                var user = DatabaseHelper.GetUsers().FirstOrDefault(u => u.Id == ActiveShift.CashierId);
                ActiveShiftCashierName = user?.Username ?? "موظف محذوف";
            }
            catch
            {
                ActiveShiftCashierName = "موظف غير معروف";
            }
        }

        private void UpdateGreetingAndTime()
        {
            var now = DateTime.Now;
            
            // Live clock in Arabic format
            var arabicCulture = new System.Globalization.CultureInfo("ar-AE");
            CurrentTime = now.ToString("hh:mm:ss tt", arabicCulture);
            CurrentDate = now.ToString("dddd، d MMMM yyyy", arabicCulture);

            if (CurrentUser == null)
            {
                SmartGreeting = string.Empty;
                return;
            }

            // Smart greeting (Good morning 5:00 AM - 12:59 PM, Good evening 1:00 PM - 4:59 AM)
            int hour = now.Hour;
            string greeting = (hour >= 5 && hour < 13) ? "صباح الخير" : "مساء الخير";
            SmartGreeting = $"{greeting}، {CurrentUser.Username}";
        }

        private async Task LoadWeatherAsync()
        {
            try
            {
                SettingsHelper.Load();
                string selectedCity = SettingsHelper.Current.SelectedCity;
                string apiKey = Environment.GetEnvironmentVariable("ROMA_OWM_API_KEY") ?? string.Empty;
                var weather = await Task.Run(() => DoubleShoter.Helpers.WeatherService.GetCurrentWeatherAsync(apiKey, selectedCity));
                if (weather == null)
                {
                    IsWeatherVisible = false;
                    return;
                }
                WeatherTemp = $"{weather.Temperature:F1}°م";
                WeatherText = weather.Description;
                WeatherIcon = weather.Emoji;
                WeatherCity = weather.City;
                IsWeatherVisible = true;
            }
            catch
            {
                IsWeatherVisible = false;
            }
        }

        public void TriggerWeatherReload() => _ = LoadWeatherAsync();

        public MainViewModel()
        {
            // Migrate old database/settings/images if they exist in BaseDirectory
            DoubleShoter.Helpers.AppPaths.MigrateIfNeeded();

            // Initialize Database
            try
            {
                DatabaseHelper.InitializeDatabase();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تهيئة قاعدة البيانات: {ex.Message}");
            }

            // Check drive storage health (warning if under 100MB)
            CheckSystemResources();

            // Initialize live clock & weather update timer
            _timer = new System.Windows.Threading.DispatcherTimer();
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Tick += (s, e) =>
            {
                UpdateGreetingAndTime();
                
                // Fetch weather every 30 minutes (1800 seconds)
                _weatherUpdateCounter++;
                if (_weatherUpdateCounter >= 1800)
                {
                    _weatherUpdateCounter = 0;
                    if (IsLoggedIn)
                    {
                        _ = LoadWeatherAsync();
                    }
                }

                // Live fast OTA update check every 2 minutes (120 seconds)
                _otaPollCounter++;
                if (_otaPollCounter >= 120)
                {
                    _otaPollCounter = 0;
                    _ = CheckForUpdatesInBackgroundAsync();
                }
            };
            _timer.Start();
            UpdateGreetingAndTime();

            // Start at Login screen
            NavigateToLogin();

            // Start cloud sync STRICTLY AFTER DatabaseHelper.InitializeDatabase() completes
            // (prevents startup races against table creation & DB self-healing!)
            try
            {
                DoubleShoter.Services.SupabaseSyncService.Instance.Start();
            }
            catch { }

            // Clean up any old downloaded OTA installers on startup
            _ = Task.Run(() => DoubleShoter.Services.AutoUpdateService.CleanupCachedInstallersOnStartup());

            // Subscribe to live cloud sync status & unified domain updates
            _isCloudConnected = DoubleShoter.Services.SupabaseSyncService.Instance.IsConnected;
            _cloudConnectionTooltip = _isCloudConnected ? "السحابة متصلة لحظياً (الأجهزة + ROMA Club)" : "السحابة غير متصلة (العمل مستمر محلياً)";
            DoubleShoter.Services.SupabaseSyncService.Instance.ConnectionStatusChanged += OnCloudConnectionChanged;
            DoubleShoter.Services.SupabaseSyncService.Instance.CloudDomainsUpdated += OnCloudDomainsUpdated;
        }

        private void OnCloudConnectionChanged(bool connected)
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                IsCloudConnected = connected;
                CloudConnectionTooltip = connected ? "السحابة متصلة لحظياً (الأجهزة + ROMA Club)" : "السحابة غير متصلة (العمل مستمر محلياً)";
            });
        }

        private void OnCloudDomainsUpdated(System.Collections.Generic.IReadOnlyCollection<string> domains)
        {
            if (domains == null || domains.Count == 0) return;
            try
            {
                if (domains.Contains("shifts"))
                {
                    ActiveShift = DatabaseHelper.GetActiveShift();
                }

                if (CurrentViewModel is POSViewModel posVm)
                {
                    _ = posVm.OnCloudDomainsUpdatedAsync(domains);
                }
                else if (CurrentViewModel is ReportsViewModel reportsVm)
                {
                    _ = reportsVm.RefreshFromCloudAsync();
                }
                else if (CurrentViewModel is AdminViewModel adminVm)
                {
                    _ = adminVm.RefreshFromCloudAsync(domains);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"OnCloudDomainsUpdated error: {ex.Message}");
            }
        }

        public void Cleanup()
        {
            try
            {
                if (_timer != null)
                {
                    _timer.Stop();
                    _timer = null;
                }
                DoubleShoter.Services.SupabaseSyncService.Instance.ConnectionStatusChanged -= OnCloudConnectionChanged;
                DoubleShoter.Services.SupabaseSyncService.Instance.CloudDomainsUpdated -= OnCloudDomainsUpdated;
                if (CurrentViewModel is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }
            catch { }
        }

        public void Dispose() => Cleanup();

        private void CheckSystemResources()
        {
            try
            {
                // Get the drive containing the database directory
                string dbDir = Path.GetDirectoryName(DoubleShoter.Helpers.AppPaths.DbPath) 
                               ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                
                if (Directory.Exists(dbDir))
                {
                    var drive = new DriveInfo(dbDir);
                    long freeBytes = drive.AvailableFreeSpace;
                    long minBytes = 100L * 1024L * 1024L; // 100 MB

                    if (freeBytes < minBytes)
                    {
                        double freeMb = (double)freeBytes / (1024.0 * 1024.0);
                        MessageBox.Show(
                            $"⚠️ تحذير: مساحة القرص الصلب المتبقية منخفضة جداً ({freeMb:F1} ميجابايت).\n\n" +
                            "يرجى توفير مساحة على القرص الصلب لضمان استقرار وحفظ بيانات النظام وتفادي توقف البرنامج.",
                            "تحذير مساحة النظام",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning
                        );
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to perform system resource check: {ex.Message}");
            }
        }

        public void NavigateToLogin()
        {
            CurrentUser = null;
            ActiveShift = null;
            IsYoutubeVisible = false;
            IsYoutubeMiniVisible = false;
            _cachedLoyaltyViewModel = null;
            CurrentViewModel = new LoginViewModel(this);

            if (Application.Current is App app)
            {
                app.MinimizeMemoryFootprint();
            }
        }

        [RelayCommand]
        public void NavigateToPOS()
        {
            CurrentViewModel = new POSViewModel(this);
        }

        [RelayCommand]
        public void NavigateToLoyalty()
        {
            if (_cachedLoyaltyViewModel == null)
            {
                _cachedLoyaltyViewModel = new LoyaltyViewModel(this);
            }
            else
            {
                _cachedLoyaltyViewModel.RefreshInBackground();
            }
            CurrentViewModel = _cachedLoyaltyViewModel;
        }

        public void NavigateToLoyaltyCustomer(long customerId)
        {
            if (_cachedLoyaltyViewModel == null)
            {
                _cachedLoyaltyViewModel = new LoyaltyViewModel(this, customerId);
            }
            else
            {
                _cachedLoyaltyViewModel.RefreshInBackground(customerId);
            }
            CurrentViewModel = _cachedLoyaltyViewModel;
        }

        public void HandleGlobalBarcodeScanned(string cardCode)
        {
            if (!IsLoggedIn || string.IsNullOrWhiteSpace(cardCode)) return;

            Application.Current?.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    // If user is already inside LoyaltyView, route scan into its search instead of hijacking navigation!
                    if (CurrentViewModel is LoyaltyViewModel loyaltyVm)
                    {
                        loyaltyVm.SearchQuery = cardCode;
                        return;
                    }

                    if (CurrentViewModel is not POSViewModel posVm)
                    {
                        posVm = new POSViewModel(this);
                        CurrentViewModel = posVm;
                        await posVm.InitialLoadTask;
                    }

                    await posVm.OpenCustomerScanWithCodeAsync(cardCode);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"HandleGlobalBarcodeScanned error: {ex.Message}");
                }
            });
        }

        [RelayCommand]
        private void ToggleYoutube()
        {
            IsYoutubeVisible = !IsYoutubeVisible;
            if (IsYoutubeVisible)
            {
                IsYoutubeMiniVisible = false;
            }
        }

        partial void OnIsYoutubeVisibleChanged(bool value)
        {
            // Removed memory footprint minimization on visibility toggle to prevent background audio interruption
        }

        [RelayCommand]
        public void NavigateToAdmin()
        {
            if (!IsAdmin)
            {
                ToastManager.ShowWarning("هذه الشاشة مخصصة للإدارة فقط.", "صلاحيات الدخول");
                return;
            }
            CurrentViewModel = new AdminViewModel(this);
        }

        [RelayCommand]
        public void NavigateToReports()
        {
            if (!IsAdmin)
            {
                ToastManager.ShowWarning("شاشة التقارير مخصصة للإدارة فقط.", "صلاحيات الدخول");
                return;
            }
            CurrentViewModel = new ReportsViewModel(this);
        }

        [RelayCommand]
        private void Logout()
        {
            if (CurrentUser != null)
            {
                DatabaseHelper.LogAction(CurrentUser.Id, CurrentUser.Username, "تسجيل خروج", "تم تسجيل خروج المستخدم من النظام");
            }
            NavigateToLogin();
        }

        [RelayCommand]
        public void OpenShift()
        {
            if (CurrentUser == null) return;

            if (ActiveShift != null)
            {
                MessageBox.Show("توجد وردية مفتوحة بالفعل حالياً.", "تنبيه الوردية", MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                return;
            }

            var input = DoubleShoter.Views.InputDialog.Show(
                Application.Current.MainWindow,
                $"افتتاح وردية جديدة باسم ({CurrentUser.Username})\n\nالرجاء إدخال المبلغ النقدي الابتدائي بالصندوق (الفكة):",
                "0"
            );

            if (input == null) return; // User cancelled

            if (!DoubleShoter.Helpers.NumberParser.TryParseDouble(input, out double startingCash) || startingCash < 0)
            {
                MessageBox.Show("المبلغ المدخل غير صالح. يرجى إدخال رقم صحيح أكبر أو يساوي صفر.", "خطأ في الإدخال", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                return;
            }

            try
            {
                DatabaseHelper.OpenShift(CurrentUser.Id, startingCash);
                DatabaseHelper.LogAction(CurrentUser.Id, CurrentUser.Username, "افتتاح وردية", $"تم افتتاح وردية جديدة بمبلغ ابتدائي {startingCash:F2} ₪ من داخل النظام");
                ActiveShift = DatabaseHelper.GetActiveShift();
                MessageBox.Show($"تم افتتاح الوردية بنجاح! ✨\nالمبلغ الابتدائي بالصندوق: {startingCash:F2} ₪", "افتتاح الوردية", MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء فتح الوردية: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
        }

        [RelayCommand]
        private void OpenExpensesDialog()
        {
            // Auto-sync active shift from DB if not already loaded in memory
            if (ActiveShift == null)
            {
                ActiveShift = DatabaseHelper.GetActiveShift();
            }

            // If non-admin cashier and no shift is open, prompt to open shift
            if (!IsAdmin && ActiveShift == null)
            {
                var askResult = MessageBox.Show(
                    "لا توجد وردية مفتوحة حالياً لتسجيل المصاريف.\n\nهل تريد افتتاح وردية جديدة الآن؟",
                    "افتتاح وردية لتسجيل المصاريف",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.Yes,
                    MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading
                );

                if (askResult == MessageBoxResult.Yes)
                {
                    OpenShift();
                    if (ActiveShift == null) return; // Opening shift was cancelled
                }
                else
                {
                    return;
                }
            }

            int shiftId = ActiveShift?.Id ?? 0;
            var dialog = new DoubleShoter.Views.ExpensesDialog(shiftId, CurrentUser);
            dialog.Owner = Application.Current.MainWindow;
            dialog.ShowDialog();
        }

        [RelayCommand]
        private void CloseShift()
        {
            // Auto-sync active shift from DB if not already loaded in memory
            if (ActiveShift == null)
            {
                ActiveShift = DatabaseHelper.GetActiveShift();
            }

            if (ActiveShift == null)
            {
                var askResult = MessageBox.Show(
                    "لا توجد أي وردية مفتوحة حالياً لإغلاقها.\n\nهل تريد افتتاح وردية جديدة الآن؟",
                    "تنبيه الوردية",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information,
                    MessageBoxResult.Yes,
                    MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading
                );

                if (askResult == MessageBoxResult.Yes)
                {
                    OpenShift();
                }
                return;
            }

            try
            {
                // Check if there are active tables or active takeaway orders
                var tables = DatabaseHelper.GetTables();
                var activeTablesCount = tables.Count(t => t.Status == "Occupied");
                var activeTakeawayCount = DatabaseHelper.GetActiveTakeawayOrders().Count;
                if (activeTablesCount > 0 || activeTakeawayCount > 0)
                {
                    var openParts = new System.Collections.Generic.List<string>();
                    if (activeTablesCount > 0) openParts.Add($"{activeTablesCount} طاولة مفتوحة");
                    if (activeTakeawayCount > 0) openParts.Add($"{activeTakeawayCount} طلب سفري نشط");
                    var warningResult = MessageBox.Show(
                        $"⚠️ تنبيه: هناك {string.Join(" و ", openParts)} حالياً.\n\n" +
                        "هل تريد الاستمرار في إغلاق الوردية وترحيل هذه الطلبات للوردية التالية؟",
                        "تأكيد إغلاق الوردية مع وجود طلبات مفتوحة",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning,
                        MessageBoxResult.No,
                        MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading
                    );

                    if (warningResult != MessageBoxResult.Yes)
                    {
                        return; // cancel shift closure
                    }
                }

                // Calculate shift working duration
                var shiftStart = ActiveShift.StartTime;
                var duration = DateTime.Now - shiftStart;
                string durationText = "";
                int hours = (int)duration.TotalHours;
                if (hours > 0)
                {
                    durationText += $"{hours} ساعة و ";
                }
                durationText += $"{duration.Minutes} دقيقة";
                if (hours == 0 && duration.Minutes == 0)
                {
                    durationText = $"{Math.Max(1, duration.Seconds)} ثانية";
                }

                // Fetch shift statistics to calculate expected cash
                DatabaseHelper.GetShiftStats(ActiveShift.Id, out double cashSales, out double cardSales, out double totalExpenses, out double debtCashPayments, out double debtCardPayments);
                double expectedEndingCash = ActiveShift.StartingCash + cashSales + debtCashPayments - totalExpenses;

                bool isAdmin = IsAdmin;
                string prompt;
                string defaultValue;

                if (isAdmin)
                {
                    // Admin: Full detailed financial breakdown
                    prompt = $"تفاصيل وتدقيق الوردية الحالية (حساب الإدارة):\n\n" +
                             $"⏱️ مدة الوردية: {durationText}\n" +
                             $"الرصيد الافتتاحي (البداية): {ActiveShift.StartingCash:F2} ₪\n" +
                             $"مبيعات الكاش (النقدي): {cashSales:F2} ₪\n" +
                             $"مبيعات البطاقة: {cardSales:F2} ₪\n" +
                             $"تحصيلات ديون كاش: {debtCashPayments:F2} ₪\n" +
                             $"تحصيلات ديون بطاقة: {debtCardPayments:F2} ₪\n" +
                             $"إجمالي المصاريف اليومية: {totalExpenses:F2} ₪\n" +
                             $"الرصيد النقدي المتوقع بالصندوق: {expectedEndingCash:F2} ₪\n\n" +
                             $"الرجاء إدخال المبلغ النقدي الفعلي الموجود حالياً في الصندوق لإغلاق الوردية:";
                    defaultValue = expectedEndingCash.ToString("F2");
                }
                else
                {
                    // Cashier: Complete financial privacy & friendly shift summary
                    string cashierName = CurrentUser?.Username ?? "الكاشير";
                    prompt = $"مرحباً بك يا {cashierName} ☕\n\n" +
                             $"لقد انتهى وقت ورديتك وعملك اليوم بنجاح ✨\n" +
                             $"⏱️ مدة العمل المسجلة: {durationText}\n\n" +
                             $"الرجاء إدخال المبلغ النقدي الموجود في الدرج (الصندوق) حالياً لتسليم الوردية:";
                    defaultValue = "0.00";
                }

                // Let's ask using our custom InputDialog
                var input = DoubleShoter.Views.InputDialog.Show(
                    Application.Current.MainWindow,
                    prompt,
                    defaultValue
                );

                if (input == null) return; // User cancelled

                if (DoubleShoter.Helpers.NumberParser.TryParseDouble(input, out double endingCash))
                {
                    if (endingCash < 0)
                    {
                        MessageBox.Show("المبلغ الفعلي في الصندوق لا يمكن أن يكون سالباً.", "خطأ في العملية", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                        return;
                    }

                    double preDiscrepancy = Math.Round(endingCash - expectedEndingCash, 2);
                    var (closedOk, exactExpected, exactDiscrepancy) = DatabaseHelper.CloseShift(ActiveShift.Id, endingCash, expectedEndingCash, preDiscrepancy);
                    if (!closedOk)
                    {
                        MessageBox.Show("تم إغلاق هذه الوردية مسبقاً من جهاز آخر أو تغيرت حالتها.", "الوردية مغلقة مسبقاً", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                        ActiveShift = DatabaseHelper.GetActiveShift();
                        return;
                    }

                    string discMsg = Math.Abs(exactDiscrepancy) < 0.01 ? "متطابق تماماً" :
                                     exactDiscrepancy < 0 ? $"عجز بقيمة {Math.Abs(exactDiscrepancy):F2} ₪" :
                                                          $"زيادة بقيمة {exactDiscrepancy:F2} ₪";

                    string shiftOwner = string.IsNullOrWhiteSpace(ActiveShiftCashierName) ? (CurrentUser?.Username ?? "موظف") : ActiveShiftCashierName;
                    string closedBy = CurrentUser?.Username ?? "موظف";
                    DatabaseHelper.LogAction(CurrentUser?.Id ?? 1, closedBy, "إغلاق الوردية", $"تم إغلاق الوردية رقم {ActiveShift.Id} (صاحب الوردية: {shiftOwner}، أُغلقت بواسطة: {closedBy}). المدة: {durationText}. المتوقع: {exactExpected:F2} ₪، الفعلي: {endingCash:F2} ₪، الفارق: {exactDiscrepancy:F2} ₪ ({discMsg})");

                    // Run archiving and database optimization in background task silently
                    Task.Run(() =>
                    {
                        try
                        {
                            DatabaseHelper.ArchiveOldData();
                            DatabaseHelper.RunIncrementalVacuum(100);
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"Error during background DB maintenance: {ex.Message}");
                        }
                    });

                    if (isAdmin)
                    {
                        MessageBox.Show($"تم إغلاق الوردية بنجاح.\n\n" +
                                        $"⏱️ مدة الوردية: {durationText}\n" +
                                        $"الرصيد الفعلي: {endingCash:F2} ₪\n" +
                                        $"الرصيد المتوقع: {exactExpected:F2} ₪\n" +
                                        $"الفارق: {discMsg}\n\n" +
                                        $"سيتم تسجيل خروجك الآن.");
                    }
                    else
                    {
                        string cashierName = CurrentUser?.Username ?? "الكاشير";
                        MessageBox.Show($"شكراً لجهودك وعملك المتميز اليوم يا {cashierName}! ☕✨\n\n" +
                                        $"تم تسليم وإغلاق ورديتك بنجاح.\n" +
                                        $"⏱️ إجمالي مدة العمل اليوم: {durationText}\n\n" +
                                        $"نتمنى لك وقتاً ممتعاً، سيتم تسجيل الخروج الآن.",
                                        "إنهاء الوردية",
                                        MessageBoxButton.OK,
                                        MessageBoxImage.Information,
                                        MessageBoxResult.OK,
                                        MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                    }

                    NavigateToLogin();
                }
                else
                {
                    MessageBox.Show("المبلغ المدخل غير صالح.");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء إغلاق الوردية: {ex.Message}");
            }
        }
    }
}
