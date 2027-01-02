using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using DoubleShoter.DataAccess;
using DoubleShoter.Models;
using DoubleShoter.Helpers;

namespace DoubleShoter.ViewModels
{
    public partial class AdminViewModel : ObservableObject, IDisposable
    {
        private readonly MainViewModel _mainViewModel;
        private CancellationTokenSource? _updateCts;
        private Services.UpdateReleaseInfo? _pendingRelease;

        // Categories Tab
        [ObservableProperty] private ObservableCollection<Category> _categories = new();
        [ObservableProperty] private Category? _selectedCategory = null;
        [ObservableProperty] private string _newCategoryName = string.Empty;
        
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(AbsoluteCategoryImagePath))]
        private string? _categoryImagePath = null;

        public string? AbsoluteCategoryImagePath
        {
            get
            {
                if (string.IsNullOrWhiteSpace(CategoryImagePath)) return null;
                if (CategoryImagePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || 
                    CategoryImagePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    CategoryImagePath.StartsWith("pack://", StringComparison.OrdinalIgnoreCase))
                    return CategoryImagePath;

                string? resolved = ImageCacheHelper.ResolveLocalFilePath(CategoryImagePath);
                if (resolved != null) return resolved;

                if (Path.IsPathRooted(CategoryImagePath)) return CategoryImagePath;
                return Path.Combine(AppPaths.AppDataFolder, CategoryImagePath);
            }
        }


        // Products Tab
        private List<Product> _allMasterProducts = new();
        [ObservableProperty] private ObservableCollection<Product> _products = new();
        [ObservableProperty] private Product? _selectedProduct = null;
        [ObservableProperty] private string _productSearchQuery = string.Empty;
        [ObservableProperty] private ObservableCollection<Category> _filterCategories = new();
        [ObservableProperty] private Category? _selectedFilterCategory = null;

        partial void OnProductSearchQueryChanged(string value) => FilterProducts();
        partial void OnSelectedFilterCategoryChanged(Category? value) => FilterProducts();

        [RelayCommand]
        private void ClearProductSearch()
        {
            ProductSearchQuery = string.Empty;
        }

        public void FilterProducts()
        {
            if (_allMasterProducts == null || _allMasterProducts.Count == 0)
            {
                Products = new ObservableCollection<Product>();
                return;
            }

            var query = ProductSearchQuery?.Trim();
            int selectedCatId = SelectedFilterCategory?.Id ?? 0;

            var filtered = _allMasterProducts.AsEnumerable();

            // 1. Filter by Category
            if (selectedCatId > 0)
            {
                filtered = filtered.Where(p => p.CategoryId == selectedCatId);
            }

            // 2. Filter by Search Query (Arabic and English)
            if (!string.IsNullOrWhiteSpace(query))
            {
                filtered = filtered.Where(p =>
                    ArabicSearchHelper.IsMatch(p.NameAr, query) ||
                    p.NameAr.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    p.Price.ToString("F2").Contains(query)
                );
            }

            var currentSel = SelectedProduct;
            Products = new ObservableCollection<Product>(filtered);

            if (currentSel != null && Products.Any(p => p.Id == currentSel.Id))
            {
                SelectedProduct = Products.First(p => p.Id == currentSel.Id);
            }
        }

        [ObservableProperty] private string _prodNameAr = string.Empty;
        [ObservableProperty] private double _prodPrice = 0;
        [ObservableProperty] private Category? _prodCategory = null;
        [ObservableProperty] private string _prodUnit = "Pieces"; // Pieces, Grams, ml
        [ObservableProperty] private string _prodModifiersString = string.Empty; // Comma separated
        [ObservableProperty] private int _prodRedeemPoints = 0;
        [ObservableProperty] private bool _prodVisibleOnCustomerMenu = true;
        [ObservableProperty] private bool _prodIsBestSeller = false;
        [ObservableProperty] private string _prodCustomerDescription = string.Empty;

        // Isolated Customer Mobile Menu (QR Menu) State
        [ObservableProperty] private string _customerMenuSyncStatus = "جاهز للنشر إلى منيو الزبائن المنفصل.";
        [ObservableProperty] private bool _isPublishingCustomerMenu = false;
        [ObservableProperty] private string _customerMenuWifiSsid = string.Empty;
        [ObservableProperty] private string _customerMenuWifiPassword = string.Empty;
        [ObservableProperty] private string _customerMenuInstagramUrl = string.Empty;
        [ObservableProperty] private string _customerMenuFacebookUrl = string.Empty;
        [ObservableProperty] private string _customerMenuTiktokUrl = string.Empty;
        [ObservableProperty] private string _customerMenuWhatsappUrl = string.Empty;
        [ObservableProperty] private bool _customerMenuShowRomaClub = true;
        
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(AbsoluteProductImagePath))]
        private string? _productImagePath = null;

        public string? AbsoluteProductImagePath
        {
            get
            {
                if (string.IsNullOrWhiteSpace(ProductImagePath)) return null;
                if (ProductImagePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || 
                    ProductImagePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    ProductImagePath.StartsWith("pack://", StringComparison.OrdinalIgnoreCase))
                    return ProductImagePath;

                string? resolved = ImageCacheHelper.ResolveLocalFilePath(ProductImagePath);
                if (resolved != null) return resolved;

                if (Path.IsPathRooted(ProductImagePath)) return ProductImagePath;
                return Path.Combine(AppPaths.AppDataFolder, ProductImagePath);
            }
        }

        // Recipe configuration for selected product
        [ObservableProperty] private ObservableCollection<RecipeIngredientRow> _recipeIngredients = new();

        // Product Sizes configuration
        [ObservableProperty] private ObservableCollection<ProductSizeRow> _prodSizes = new();
        [ObservableProperty] private string _newSizeName = string.Empty;
        [ObservableProperty] private double _newSizePrice = 0;

        // Inventory Tab
        [ObservableProperty] private ObservableCollection<InventoryItem> _inventory = new();
        [ObservableProperty] private InventoryItem? _selectedInventoryItem = null;
        [ObservableProperty] private string _invNameAr = string.Empty;
        [ObservableProperty] private double _invStockLevel = 0;
        [ObservableProperty] private string _invUnit = "Grams";
        [ObservableProperty] private double _invMinStockLevel = 0;

        // Tables Tab
        [ObservableProperty] private ObservableCollection<Table> _tables = new();
        [ObservableProperty] private Table? _selectedTable = null;
        [ObservableProperty] private string _newTableNumberString = string.Empty;

        // Users Tab / Settings Tab
        [ObservableProperty] private ObservableCollection<User> _users = new();
        [ObservableProperty] private User? _selectedUser = null;
        [ObservableProperty] private string _userName = string.Empty;
        [ObservableProperty] private string _userPin = string.Empty;
        [ObservableProperty] private string _userRole = "Cashier";

        // Printer Settings
        [ObservableProperty] private ObservableCollection<string> _installedPrinters = new();
        [ObservableProperty] private string? _selectedPrinterName = null;
        [ObservableProperty] private string? _selectedKitchenPrinterName = null;
        [ObservableProperty] private string? _selectedBarPrinterName = null;
        [ObservableProperty] private bool _useDirectPrinting;
        [ObservableProperty] private bool _autoPrintOnPayment;
        [ObservableProperty] private bool _enableSounds = true;
        [ObservableProperty] private bool _enableHardwareAcceleration = true;

        // Supabase Cloud Sync & Zero-Trust POS Key Settings
        [ObservableProperty] private string _supabaseUrl = string.Empty;
        [ObservableProperty] private string _supabaseAnonKey = string.Empty;
        [ObservableProperty] private bool _autoCloudSync = true;
        [ObservableProperty] private string _posApiSecretInput = string.Empty;
        [ObservableProperty] private string _posApiSecretStatus = string.Empty;


        // Receipt Customizer Observable Properties
        [ObservableProperty] private string _receiptShopName = "ROMA Cafe";
        [ObservableProperty] private string _receiptSubtitle = "مقهى روما - قهوة ومشروبات مميزة";
        [ObservableProperty] private string _receiptPhone = "";
        [ObservableProperty] private string _receiptAddress = "";
        [ObservableProperty] private string _receiptTaxNumber = "";
        [ObservableProperty] private string _receiptFooterMsg = "شكراً لزيارتكم! أهلاً وسهلاً بكم دائماً";
        [ObservableProperty] private string _receiptFooterSub = "ROMA Cafe POS System";

        [ObservableProperty] private bool _showReceiptLogo = true;
        [ObservableProperty] private string _receiptLogoPath = "";
        [ObservableProperty] private int _receiptLogoSize = 80;

        [ObservableProperty] private int _receiptPaperWidth = 380;
        [ObservableProperty] private string _receiptFontScale = "Large";
        [ObservableProperty] private string _receiptFontFamily = "Cairo";
        [ObservableProperty] private string _receiptFontWeight = "ExtraBold";
        [ObservableProperty] private string _receiptPrintDarkness = "VeryDark";
        [ObservableProperty] private int _receiptItemFontSize = 15;
        [ObservableProperty] private int _receiptHeaderFontSize = 22;
        [ObservableProperty] private int _receiptPriceFontSize = 17;
        [ObservableProperty] private int _receiptNotesFontSize = 20;
        [ObservableProperty] private double _receiptDividerThickness = 1.5;
        [ObservableProperty] private int _receiptPaperPadding = 8;
        [ObservableProperty] private string _receiptDividerStyle = "Dashed";

        public FontWeight LiveReceiptFontWeight => PrinterHelper.ResolveFontWeight(ReceiptFontWeight);
        public FontWeight LiveReceiptTitleWeight => LiveReceiptFontWeight == FontWeights.Normal ? FontWeights.Bold : (LiveReceiptFontWeight == FontWeights.SemiBold ? FontWeights.ExtraBold : FontWeights.Black);
        public Thickness LiveReceiptPadding => new Thickness(ReceiptPaperPadding, ReceiptPaperPadding + 4, ReceiptPaperPadding, ReceiptPaperPadding + 4);

        partial void OnReceiptFontWeightChanged(string value)
        {
            OnPropertyChanged(nameof(LiveReceiptFontWeight));
            OnPropertyChanged(nameof(LiveReceiptTitleWeight));
        }

        partial void OnReceiptPaperPaddingChanged(int value) => OnPropertyChanged(nameof(LiveReceiptPadding));

        public DoubleCollection LiveReceiptDividerDashes
        {
            get
            {
                if (ReceiptDividerStyle == "Solid") return new DoubleCollection { 1, 0 };
                if (ReceiptDividerStyle == "Dotted") return new DoubleCollection { 1, 2 };
                return new DoubleCollection { 4, 3 };
            }
        }
        partial void OnReceiptDividerStyleChanged(string value) => OnPropertyChanged(nameof(LiveReceiptDividerDashes));

        [RelayCommand]
        private void SetPaper800px() => ReceiptPaperWidth = 800;

        [RelayCommand]
        private void SetPaper700px() => ReceiptPaperWidth = 700;

        [RelayCommand]
        private void SetPaper600px() => ReceiptPaperWidth = 600;

        [RelayCommand]
        private void SetPaper80mmFull() => ReceiptPaperWidth = 550;

        [RelayCommand]
        private void SetPaper80mmWide() => ReceiptPaperWidth = 500;

        [RelayCommand]
        private void SetPaper80mmStandard() => ReceiptPaperWidth = 420;

        [RelayCommand]
        private void SetPaper80mm() => ReceiptPaperWidth = 520;

        [RelayCommand]
        private void SetPaper58mm() => ReceiptPaperWidth = 260;

        [RelayCommand]
        private void ApplyXprinter80mmOptimized()
        {
            ReceiptPaperWidth = 540;
            ReceiptHeaderFontSize = 28;
            ReceiptItemFontSize = 20;
            ReceiptPriceFontSize = 24;
            ReceiptNotesFontSize = 22;
            ReceiptFontWeight = "ExtraBold";
            ReceiptPrintDarkness = "Maximum";
            ReceiptPaperPadding = 10;
            ReceiptShowHeaderBox = true;
            ReceiptShowFooterBox = true;
            ReceiptBoldPrices = true;
            ReceiptDividerStyle = "Solid";
            ReceiptDividerThickness = 2.0;
            ShowReceiptBadge = true;
            ReceiptCashierBadge = "🧾 فاتورة حساب";
            SaveReceiptSettings();
            ToastManager.ShowSuccess("تم تطبيق المقاسات والتنسيق المثالي لطابعة Xprinter 80mm بنجاح!", "طابعة 80mm");
        }

        [ObservableProperty] private bool _showReceiptBadge = true;
        [ObservableProperty] private string _receiptCashierBadge = "🧾 فاتورة حساب";
        [ObservableProperty] private bool _showCashierName = true;
        [ObservableProperty] private bool _showTableNumber = true;
        [ObservableProperty] private bool _showOrderNumber = true;
        [ObservableProperty] private bool _showDateTime = true;
        [ObservableProperty] private bool _showItemModifiers = true;
        [ObservableProperty] private bool _showItemNotes = true;
        [ObservableProperty] private bool _showOrderNotes = true;
        [ObservableProperty] private bool _showItemPriceMath = true;
        [ObservableProperty] private bool _receiptBoldPrices = true;
        [ObservableProperty] private bool _receiptShowHeaderBox = true;
        [ObservableProperty] private bool _receiptShowFooterBox = true;

        public string AbsoluteReceiptLogoPath
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(ReceiptLogoPath))
                {
                    if (ReceiptLogoPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || 
                        ReceiptLogoPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                        ReceiptLogoPath.StartsWith("pack://", StringComparison.OrdinalIgnoreCase))
                        return ReceiptLogoPath;

                    string? resolved = ImageCacheHelper.ResolveLocalFilePath(ReceiptLogoPath);
                    if (resolved != null) return resolved;

                    if (Path.IsPathRooted(ReceiptLogoPath) && File.Exists(ReceiptLogoPath))
                        return ReceiptLogoPath;

                    string localPath = Path.Combine(AppPaths.AppDataFolder, ReceiptLogoPath);
                    if (File.Exists(localPath)) return localPath;
                }
                return "pack://application:,,,/maine logo.png";
            }
        }

        public ImageSource? LiveReceiptLogoSource => PrinterHelper.GetThermalReceiptLogo(ReceiptLogoPath);

        partial void OnReceiptLogoPathChanged(string value)
        {
            OnPropertyChanged(nameof(AbsoluteReceiptLogoPath));
            OnPropertyChanged(nameof(LiveReceiptLogoSource));
        }

        // Weather Location Settings
        [ObservableProperty] private ObservableCollection<string> _supportedCities = new();
        [ObservableProperty] private string _selectedCity = "تحديد تلقائي";

        // OTA Auto-Update Properties
        [ObservableProperty] private string _currentAppVersion = $"v{Services.AutoUpdateService.GetCurrentVersion()}";
        [ObservableProperty] private string _updateStatusMessage = "اضغط على (البحث عن تحديثات) للتحقق من أحدث إصدار رسمي للنظام.";
        [ObservableProperty] private string _updateReleaseNotes = string.Empty;
        [ObservableProperty] private string _availableVersionText = string.Empty;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
        private bool _isCheckingUpdate = false;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanStartInstall))]
        private bool _isUpdateAvailable = false;
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
        [NotifyPropertyChangedFor(nameof(CanStartInstall))]
        private bool _isDownloadingUpdate = false;
        [ObservableProperty] private double _downloadProgressPercent = 0;

        public bool CanCheckForUpdates => !IsCheckingUpdate && !IsDownloadingUpdate;
        public bool CanStartInstall => IsUpdateAvailable && !IsDownloadingUpdate;

        public AdminViewModel(MainViewModel mainViewModel)
        {
            _mainViewModel = mainViewModel;
            if (_mainViewModel.LatestAvailableUpdate != null &&
                Services.AutoUpdateService.IsNewerVersion(Services.AutoUpdateService.GetCurrentVersion(), _mainViewModel.LatestAvailableUpdate.Version))
            {
                _pendingRelease = _mainViewModel.LatestAvailableUpdate;
                IsUpdateAvailable = true;
                AvailableVersionText = $"v{_pendingRelease.Version}";
                UpdateReleaseNotes = string.IsNullOrWhiteSpace(_pendingRelease.ReleaseNotes)
                    ? "تحديث جديد رسمي يشمل تحسينات الأداء والأمان دون المساس بالمبيعات أو الفواتير."
                    : _pendingRelease.ReleaseNotes;
                UpdateStatusMessage = $"يتوفر إصدار جديد رسمي ({AvailableVersionText}) جاهز للتنزيل والتثبيت الآمن!";
            }
            _ = LoadDataAsync(reloadSettings: true);
        }

        public async Task RefreshFromCloudAsync(IReadOnlyCollection<string> domains)
        {
            if (domains == null || domains.Count == 0) return;
            if (domains.Contains("menu") || domains.Contains("tables") || domains.Contains("inventory"))
            {
                await LoadDataAsync(reloadSettings: false);
            }
        }

        public void Dispose()
        {
            try
            {
                _updateCts?.Cancel();
                _updateCts?.Dispose();
                _updateCts = null;
            }
            catch { }
        }

        private async System.Threading.Tasks.Task LoadDataAsync(bool reloadSettings = false)
        {
            try
            {
                var categories = await Task.Run(() => DatabaseHelper.GetCategories());
                var products = await Task.Run(() => DatabaseHelper.GetProducts(true)); // Include archived
                var inventory = await Task.Run(() => DatabaseHelper.GetInventory());
                var tables = await Task.Run(() => DatabaseHelper.GetTables());
                var users = await Task.Run(() => DatabaseHelper.GetUsers());

                Categories = new ObservableCollection<Category>(categories);
                _allMasterProducts = products.ToList();

                // Setup Filter Categories with "All Categories" as option 0
                var filterCats = new List<Category>
                {
                    new Category { Id = 0, NameAr = "🌟 جميع التصنيفات", Icon = "✨" }
                };
                filterCats.AddRange(categories);
                FilterCategories = new ObservableCollection<Category>(filterCats);
                if (SelectedFilterCategory == null || !FilterCategories.Any(c => c.Id == SelectedFilterCategory.Id))
                {
                    SelectedFilterCategory = FilterCategories[0];
                }

                FilterProducts();

                Inventory = new ObservableCollection<InventoryItem>(inventory);
                Tables = new ObservableCollection<Table>(tables);
                Users = new ObservableCollection<User>(users);

                // Populate recipe rows
                RefreshRecipeRows();

                // Only reload settings on initial load so saving a product/category never clobbers unsaved settings edits
                if (reloadSettings)
                {
                    LoadPrinterSettings();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تحميل بيانات الإدارة: {ex.Message}");
            }
        }

        private void LoadData() => _ = LoadDataAsync(reloadSettings: false);

        private void LoadPrinterSettings()
        {
            InstalledPrinters.Clear();
            try
            {
                var printers = PrinterHelper.GetInstalledPrinters();
                foreach (string printer in printers)
                {
                    InstalledPrinters.Add(printer);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error getting printer list: {ex.Message}");
            }

            // Populate supported cities for weather location setting
            SupportedCities.Clear();
            SupportedCities.Add("تحديد تلقائي");
            SupportedCities.Add("جنين");
            SupportedCities.Add("طولكرم");
            SupportedCities.Add("نابلس");
            SupportedCities.Add("قلقيلية");
            SupportedCities.Add("سلفيت");
            SupportedCities.Add("رام الله");
            SupportedCities.Add("أريحا");
            SupportedCities.Add("القدس");
            SupportedCities.Add("بيت لحم");
            SupportedCities.Add("الخليل");
            SupportedCities.Add("غزة");
            SupportedCities.Add("عمان");
            SupportedCities.Add("الروابي");
            SupportedCities.Add("إربد");
            SupportedCities.Add("العقبة");
            SupportedCities.Add("الزرقاء");
            SupportedCities.Add("السلط");
            SupportedCities.Add("مأدبا");

            SettingsHelper.Load();
            SelectedPrinterName = SettingsHelper.Current.PrinterName;
            SelectedKitchenPrinterName = SettingsHelper.Current.KitchenPrinterName;
            SelectedBarPrinterName = SettingsHelper.Current.BarPrinterName;
            UseDirectPrinting = SettingsHelper.Current.UseDirectPrinting;
            AutoPrintOnPayment = SettingsHelper.Current.AutoPrintOnPayment;
            EnableSounds = SettingsHelper.Current.EnableSounds;
            EnableHardwareAcceleration = SettingsHelper.Current.EnableHardwareAcceleration;

            SupabaseUrl = SettingsHelper.Current.SupabaseUrl;
            SupabaseAnonKey = SettingsHelper.Current.SupabaseAnonKey;
            AutoCloudSync = SettingsHelper.Current.AutoCloudSync;
            PosApiSecretInput = string.Empty;
            PosApiSecretStatus = SettingsHelper.HasBuiltInPosApiSecret()
                ? "مفعّل تلقائياً ومدمج بأمان داخل هذه النسخة (اتصال Zero-Trust جاهز على جميع أجهزتك)"
                : (SettingsHelper.HasPosApiSecret()
                    ? "مفعّل ومحمي بتشفير Windows DPAPI (اتصال Zero-Trust جاهز)"
                    : "غير مفعّل بعد — الصق مفتاح الربط الأمني للسحابة (POS Key) واضغط تفعيل");

            
            SelectedCity = SettingsHelper.Current.SelectedCity;
            if (string.IsNullOrEmpty(SelectedCity))
            {
                SelectedCity = "تحديد تلقائي";
            }

            // Load Receipt Customizer Settings
            ReceiptShopName = SettingsHelper.Current.ReceiptShopName;
            ReceiptSubtitle = SettingsHelper.Current.ReceiptSubtitle;
            ReceiptPhone = SettingsHelper.Current.ReceiptPhone;
            ReceiptAddress = SettingsHelper.Current.ReceiptAddress;
            ReceiptTaxNumber = SettingsHelper.Current.ReceiptTaxNumber;
            ReceiptFooterMsg = SettingsHelper.Current.ReceiptFooterMsg;
            ReceiptFooterSub = SettingsHelper.Current.ReceiptFooterSub;

            ShowReceiptLogo = SettingsHelper.Current.ShowReceiptLogo;
            ReceiptLogoPath = SettingsHelper.Current.ReceiptLogoPath;
            ReceiptLogoSize = SettingsHelper.Current.ReceiptLogoSize;

            ReceiptPaperWidth = SettingsHelper.Current.ReceiptPaperWidth;
            ReceiptFontScale = SettingsHelper.Current.ReceiptFontScale;
            ReceiptFontFamily = SettingsHelper.Current.ReceiptFontFamily;
            ReceiptFontWeight = SettingsHelper.Current.ReceiptFontWeight;
            ReceiptPrintDarkness = SettingsHelper.Current.ReceiptPrintDarkness;
            ReceiptItemFontSize = SettingsHelper.Current.ReceiptItemFontSize;
            ReceiptHeaderFontSize = SettingsHelper.Current.ReceiptHeaderFontSize;
            ReceiptPriceFontSize = SettingsHelper.Current.ReceiptPriceFontSize;
            ReceiptNotesFontSize = Math.Clamp(SettingsHelper.Current.ReceiptNotesFontSize > 0 ? SettingsHelper.Current.ReceiptNotesFontSize : 20, 12, 36);
            ReceiptDividerThickness = SettingsHelper.Current.ReceiptDividerThickness;
            ReceiptPaperPadding = SettingsHelper.Current.ReceiptPaperPadding;
            ReceiptDividerStyle = SettingsHelper.Current.ReceiptDividerStyle;

            ShowReceiptBadge = SettingsHelper.Current.ShowReceiptBadge;
            ReceiptCashierBadge = SettingsHelper.Current.ReceiptCashierBadge;
            ShowCashierName = SettingsHelper.Current.ShowCashierName;
            ShowTableNumber = SettingsHelper.Current.ShowTableNumber;
            ShowOrderNumber = SettingsHelper.Current.ShowOrderNumber;
            ShowDateTime = SettingsHelper.Current.ShowDateTime;
            ShowItemModifiers = SettingsHelper.Current.ShowItemModifiers;
            ShowItemNotes = SettingsHelper.Current.ShowItemNotes;
            ShowOrderNotes = SettingsHelper.Current.ShowOrderNotes;
            ShowItemPriceMath = SettingsHelper.Current.ShowItemPriceMath;
            ReceiptBoldPrices = SettingsHelper.Current.ReceiptBoldPrices;
            ReceiptShowHeaderBox = SettingsHelper.Current.ReceiptShowHeaderBox;
            ReceiptShowFooterBox = SettingsHelper.Current.ReceiptShowFooterBox;
        }

        private void RefreshRecipeRows()
        {
            RecipeIngredients.Clear();
            var invItems = DatabaseHelper.GetInventory();
            Dictionary<string, double> currentRecipe = new();

            if (SelectedProduct != null && !string.IsNullOrEmpty(SelectedProduct.RecipeJson))
            {
                currentRecipe = JsonSerializer.Deserialize<Dictionary<string, double>>(SelectedProduct.RecipeJson) ?? new();
            }

            foreach (var item in invItems)
            {
                double amount = 0;
                currentRecipe.TryGetValue(item.Id.ToString(), out amount);

                RecipeIngredients.Add(new RecipeIngredientRow
                {
                    IngredientId = item.Id,
                    IngredientNameAr = item.NameAr,
                    Unit = item.Unit,
                    Amount = amount,
                    IsUsed = amount > 0
                });
            }
        }

        partial void OnSelectedCategoryChanged(Category? value)
        {
            if (value != null)
            {
                NewCategoryName = value.NameAr;
                CategoryImagePath = value.ImagePath;
            }
            else
            {
                NewCategoryName = string.Empty;
                CategoryImagePath = null;
            }
        }

        partial void OnSelectedProductChanged(Product? value)
        {
            if (value != null)
            {
                ProdNameAr = value.NameAr;
                ProdPrice = value.Price;
                ProdCategory = Categories.FirstOrDefault(c => c.Id == value.CategoryId);
                ProdUnit = value.Unit;
                ProductImagePath = value.ImagePath;
                ProdRedeemPoints = Math.Max(0, value.RedeemPointsCost);
                ProdVisibleOnCustomerMenu = value.IsVisibleOnCustomerMenu;
                ProdIsBestSeller = value.IsBestSellerOnCustomerMenu;
                ProdCustomerDescription = value.CustomerDescription ?? string.Empty;
                
                // Parse modifiers
                var mods = JsonSerializer.Deserialize<List<string>>(value.ModifiersJson) ?? new();
                ProdModifiersString = string.Join(", ", mods);

                ProdSizes = new ObservableCollection<ProductSizeRow>(value.Sizes.Select(s => new ProductSizeRow { Name = s.Name, Price = s.Price }));
            }
            else
            {
                ProdNameAr = string.Empty;
                ProdPrice = 0;
                ProdCategory = null;
                ProdUnit = "Pieces";
                ProdModifiersString = string.Empty;
                ProductImagePath = null;
                ProdRedeemPoints = 0;
                ProdVisibleOnCustomerMenu = true;
                ProdIsBestSeller = false;
                ProdCustomerDescription = string.Empty;
                ProdSizes.Clear();
            }
            RefreshRecipeRows();
        }

        partial void OnSelectedInventoryItemChanged(InventoryItem? value)
        {
            if (value != null)
            {
                InvNameAr = value.NameAr;
                InvStockLevel = value.StockLevel;
                InvUnit = value.Unit;
                InvMinStockLevel = value.MinStockLevel;
            }
            else
            {
                InvNameAr = string.Empty;
                InvStockLevel = 0;
                InvUnit = "Grams";
                InvMinStockLevel = 0;
            }
        }

        partial void OnSelectedUserChanged(User? value)
        {
            if (value != null)
            {
                UserName = value.Username;
                UserPin = value.Pin;
                string rawRole = (value.Role ?? string.Empty).Trim();
                UserRole = rawRole switch
                {
                    "Admin" or "مدير النظام" or "مدير" => "Admin",
                    "Waiter" or "جارسون" or "موظف" => "Waiter",
                    "Cashier" or "كاشير" => "Cashier",
                    _ => "Cashier"
                };
            }
            else
            {
                UserName = string.Empty;
                UserPin = string.Empty;
                UserRole = "Cashier";
            }
        }

        #region Image Helpers
        private string? SelectAndCopyImage()
        {
            var ofd = new OpenFileDialog
            {
                Filter = "ملفات الصور (*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.webp)|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.webp",
                Title = "اختر صورة"
            };

            if (ofd.ShowDialog() == true)
            {
                try
                {
                    var imagesDir = AppPaths.ImagesPath;
                    if (!Directory.Exists(imagesDir))
                    {
                        Directory.CreateDirectory(imagesDir);
                    }

                    var uniqueFileName = $"{Guid.NewGuid()}{Path.GetExtension(ofd.FileName)}";
                    var destPath = Path.Combine(imagesDir, uniqueFileName);
                    File.Copy(ofd.FileName, destPath, true);
                    
                    return Path.Combine("Images", uniqueFileName); // Store relative path
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"خطأ أثناء نسخ الصورة: {ex.Message}");
                }
            }
            return null;
        }
        #endregion

        #region Category Commands
        [RelayCommand]
        private void SelectCategoryImage()
        {
            var path = SelectAndCopyImage();
            if (path != null)
            {
                CategoryImagePath = path;
            }
        }

        [RelayCommand]
        private void ClearCategoryImage()
        {
            CategoryImagePath = null;
        }

        [RelayCommand]
        private void ClearCategoryForm()
        {
            SelectedCategory = null;
            NewCategoryName = string.Empty;
            CategoryImagePath = null;
        }

        [RelayCommand]
        private void SaveCategory()
        {
            if (string.IsNullOrWhiteSpace(NewCategoryName))
            {
                MessageBox.Show("الرجاء إدخال اسم التصنيف");
                return;
            }

            try
            {
                var cat = SelectedCategory ?? new Category();
                cat.NameAr = NewCategoryName.Trim();
                cat.Icon = string.IsNullOrEmpty(cat.Icon) ? "Coffee" : cat.Icon;
                cat.IsArchived = false;
                cat.ImagePath = CategoryImagePath;

                DatabaseHelper.SaveCategory(cat);
                
                SelectedCategory = null; // Clear form
                NewCategoryName = string.Empty;
                CategoryImagePath = null;
                LoadData();
                MessageBox.Show("تم حفظ التصنيف بنجاح.");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء حفظ التصنيف: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        [RelayCommand]
        private void ArchiveCategory(Category category)
        {
            var result = MessageBox.Show($"هل أنت متأكد من أرشفة تصنيف {category.NameAr}؟", "تأكيد الأرشفة", MessageBoxButton.YesNo);
            if (result == MessageBoxResult.Yes)
            {
                try
                {
                    category.IsArchived = true;
                    DatabaseHelper.SaveCategory(category);
                    LoadData();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"خطأ أثناء أرشفة التصنيف: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
        #endregion

        #region Product Commands
        [RelayCommand]
        private void SelectProductImage()
        {
            var path = SelectAndCopyImage();
            if (path != null)
            {
                ProductImagePath = path;
            }
        }

        [RelayCommand]
        private void ClearProductImage()
        {
            ProductImagePath = null;
        }

        [RelayCommand]
        private void ClearProductForm()
        {
            SelectedProduct = null;
            ProdNameAr = string.Empty;
            ProdPrice = 0;
            ProdCategory = null;
            ProdUnit = "Pieces";
            ProdModifiersString = string.Empty;
            ProductImagePath = null;
            ProdRedeemPoints = 0;
            ProdVisibleOnCustomerMenu = true;
            ProdIsBestSeller = false;
            ProdCustomerDescription = string.Empty;
            ProdSizes.Clear();
            NewSizeName = string.Empty;
            NewSizePrice = 0;
            RefreshRecipeRows();
        }

        [RelayCommand]
        private void SaveProduct()
        {
            if (string.IsNullOrWhiteSpace(ProdNameAr))
            {
                MessageBox.Show("الرجاء إدخال اسم المنتج");
                return;
            }

            if (ProdCategory == null)
            {
                MessageBox.Show("الرجاء اختيار تصنيف للمنتج");
                return;
            }

            if (ProdPrice < 0)
            {
                MessageBox.Show("سعر المنتج لا يمكن أن يكون سالباً.", "تنبيه أمان", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                return;
            }

            // Parse modifiers (support both English ',' and Arabic '،' separators)
            var mods = ProdModifiersString.Split(new[] { ',', '،' }, StringSplitOptions.RemoveEmptyEntries)
                                           .Select(m => m.Trim())
                                           .Where(m => !string.IsNullOrEmpty(m))
                                           .ToList();
            string modsJson = JsonSerializer.Serialize(mods);

            // Build recipe
            var recipe = new Dictionary<string, double>();
            foreach (var row in RecipeIngredients)
            {
                if (row.IsUsed && row.Amount > 0)
                {
                    recipe[row.IngredientId.ToString()] = row.Amount;
                }
            }
            string recipeJson = JsonSerializer.Serialize(recipe);

            // Build sizes
            var sizesList = ProdSizes.Where(s => !string.IsNullOrWhiteSpace(s.Name))
                                     .Select(s => new ProductSize { Name = s.Name.Trim(), Price = s.Price })
                                     .ToList();
            string sizesJson = JsonSerializer.Serialize(sizesList);

            try
            {
                var prod = SelectedProduct ?? new Product();
                prod.NameAr = ProdNameAr.Trim();
                prod.CategoryId = ProdCategory.Id;
                prod.Price = ProdPrice;
                prod.Unit = ProdUnit;
                prod.ModifiersJson = modsJson;
                prod.SizesJson = sizesJson;
                prod.RecipeJson = recipeJson;
                prod.IsArchived = false;
                prod.ImagePath = ProductImagePath;
                prod.RedeemPointsCost = Math.Max(0, ProdRedeemPoints);
                prod.IsVisibleOnCustomerMenu = ProdVisibleOnCustomerMenu;
                prod.IsBestSellerOnCustomerMenu = ProdIsBestSeller;
                prod.CustomerDescription = (ProdCustomerDescription ?? string.Empty).Trim();

                DatabaseHelper.SaveProduct(prod);
                var savedSnapshot = new Product
                {
                    Id = prod.Id,
                    NameAr = prod.NameAr,
                    CategoryId = prod.CategoryId,
                    Price = prod.Price,
                    Unit = prod.Unit,
                    ModifiersJson = prod.ModifiersJson,
                    SizesJson = prod.SizesJson,
                    RecipeJson = prod.RecipeJson,
                    IsArchived = prod.IsArchived,
                    ImagePath = prod.ImagePath,
                    RedeemPointsCost = prod.RedeemPointsCost,
                    IsVisibleOnCustomerMenu = prod.IsVisibleOnCustomerMenu,
                    IsBestSellerOnCustomerMenu = prod.IsBestSellerOnCustomerMenu,
                    CustomerDescription = prod.CustomerDescription
                };
                ClearProductForm();
                LoadData();
                _ = SyncSavedProductToCustomerMenuAsync(savedSnapshot);
                MessageBox.Show("تم حفظ المنتج بنجاح — جاري تحديث منيو الزبائن تلقائياً في الخلفية.");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء حفظ المنتج: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async System.Threading.Tasks.Task SyncSavedProductToCustomerMenuAsync(Product snapshot)
        {
            try
            {
                var (ok, msg) = await DoubleShoter.Services.CustomerMenuService.Instance.PublishSingleProductToCustomerMenuAsync(snapshot);
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    CustomerMenuSyncStatus = msg;
                    if (ok) ToastManager.ShowSuccess(msg, "منيو الزبائن");
                    else ToastManager.ShowWarning(msg, "منيو الزبائن");
                });
            }
            catch (Exception ex)
            {
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    CustomerMenuSyncStatus = $"تعذر المزامنة التلقائية: {ex.Message}";
                    ToastManager.ShowWarning(CustomerMenuSyncStatus, "منيو الزبائن");
                });
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task PublishCustomerMenuAsync()
        {
            if (IsPublishingCustomerMenu) return;
            IsPublishingCustomerMenu = true;
            CustomerMenuSyncStatus = "جاري نشر وتحديث منيو الزبائن...";
            try
            {
                var res = await DoubleShoter.Services.CustomerMenuService.Instance.PublishPosMenuToCustomerMenuAsync();
                CustomerMenuSyncStatus = res.Message;
                if (res.Ok)
                {
                    ToastManager.ShowSuccess(res.Message, "منيو الزبائن");
                }
                else
                {
                    ToastManager.ShowError(res.Message, "منيو الزبائن");
                }
            }
            catch (Exception ex)
            {
                CustomerMenuSyncStatus = $"تعذر النشر: {ex.Message}";
                ToastManager.ShowError(CustomerMenuSyncStatus, "منيو الزبائن");
            }
            finally
            {
                IsPublishingCustomerMenu = false;
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task LoadCustomerMenuSettingsAsync()
        {
            try
            {
                var s = await DoubleShoter.Services.CustomerMenuService.Instance.LoadCustomerMenuSettingsAsync();
                if (s == null)
                {
                    CustomerMenuSyncStatus = "تعذر قراءة إعدادات منيو الزبائن.";
                    return;
                }
                CustomerMenuWifiSsid = s.WifiSsid;
                CustomerMenuWifiPassword = s.WifiPassword;
                CustomerMenuInstagramUrl = s.InstagramUrl;
                CustomerMenuFacebookUrl = s.FacebookUrl;
                CustomerMenuTiktokUrl = s.TiktokUrl;
                CustomerMenuWhatsappUrl = s.WhatsappUrl;
                CustomerMenuShowRomaClub = s.ShowRomaClubCard;
                CustomerMenuSyncStatus = "تم جلب إعدادات منيو الزبائن بنجاح.";
            }
            catch (Exception ex)
            {
                CustomerMenuSyncStatus = $"خطأ جلب الإعدادات: {ex.Message}";
            }
        }

        [RelayCommand]
        private async System.Threading.Tasks.Task SaveCustomerMenuSettingsAsync()
        {
            try
            {
                var s = new DoubleShoter.Services.CustomerMenuSettings
                {
                    WifiSsid = CustomerMenuWifiSsid,
                    WifiPassword = CustomerMenuWifiPassword,
                    InstagramUrl = CustomerMenuInstagramUrl,
                    FacebookUrl = CustomerMenuFacebookUrl,
                    TiktokUrl = CustomerMenuTiktokUrl,
                    WhatsappUrl = CustomerMenuWhatsappUrl,
                    ShowRomaClubCard = CustomerMenuShowRomaClub
                };
                bool ok = await DoubleShoter.Services.CustomerMenuService.Instance.SaveCustomerMenuSettingsAsync(s);
                CustomerMenuSyncStatus = ok ? "تم حفظ إعدادات الواي فاي والتواصل وتحديث منيو الزبائن فوراً!" : "فشل حفظ إعدادات منيو الزبائن.";
                if (ok) ToastManager.ShowSuccess(CustomerMenuSyncStatus, "منيو الزبائن");
                else ToastManager.ShowError(CustomerMenuSyncStatus, "منيو الزبائن");
            }
            catch (Exception ex)
            {
                CustomerMenuSyncStatus = $"خطأ الحفظ: {ex.Message}";
                ToastManager.ShowError(CustomerMenuSyncStatus, "منيو الزبائن");
            }
        }

        [RelayCommand]
        private void AddSizeToProduct()
        {
            if (string.IsNullOrWhiteSpace(NewSizeName))
            {
                MessageBox.Show("الرجاء إدخال اسم الحجم (مثال: M, L, سنجل, دبل)");
                return;
            }
            if (NewSizePrice < 0)
            {
                MessageBox.Show("سعر الحجم لا يمكن أن يكون سالباً.");
                return;
            }

            ProdSizes.Add(new ProductSizeRow { Name = NewSizeName.Trim(), Price = NewSizePrice });
            NewSizeName = string.Empty;
            NewSizePrice = 0;
        }

        [RelayCommand]
        private void RemoveSizeFromProduct(ProductSizeRow row)
        {
            if (row != null)
            {
                ProdSizes.Remove(row);
            }
        }

        [RelayCommand]
        private void ArchiveProduct(Product prod)
        {
            var result = MessageBox.Show($"هل أنت متأكد من أرشفة منتج {prod.NameAr}؟", "تأكيد الأرشفة", MessageBoxButton.YesNo);
            if (result == MessageBoxResult.Yes)
            {
                try
                {
                    prod.IsArchived = true;
                    DatabaseHelper.SaveProduct(prod);
                    var archivedSnapshot = new Product
                    {
                        Id = prod.Id,
                        NameAr = prod.NameAr,
                        CategoryId = prod.CategoryId,
                        IsArchived = true,
                        IsVisibleOnCustomerMenu = false
                    };
                    LoadData();
                    _ = SyncSavedProductToCustomerMenuAsync(archivedSnapshot);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"خطأ أثناء أرشفة المنتج: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
        #endregion

        #region Inventory Commands
        [RelayCommand]
        private void ClearInventoryForm()
        {
            SelectedInventoryItem = null;
        }

        [RelayCommand]
        private void SaveInventoryItem()
        {
            if (string.IsNullOrWhiteSpace(InvNameAr))
            {
                MessageBox.Show("الرجاء إدخال اسم المكون");
                return;
            }

            if (InvStockLevel < 0)
            {
                MessageBox.Show("مستوى المخزون الحالي لا يمكن أن يكون سالباً.", "تنبيه أمان", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                return;
            }

            if (InvMinStockLevel < 0)
            {
                MessageBox.Show("الحد الأدنى للتنبيه لا يمكن أن يكون سالباً.", "تنبيه أمان", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                return;
            }

            try
            {
                var item = SelectedInventoryItem ?? new InventoryItem();
                item.NameAr = InvNameAr.Trim();
                item.StockLevel = InvStockLevel;
                item.Unit = InvUnit;
                item.MinStockLevel = InvMinStockLevel;

                DatabaseHelper.SaveInventoryItem(item);
                ClearInventoryForm();
                LoadData();
                MessageBox.Show("تم حفظ المكون بنجاح.");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء حفظ المكون: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        #endregion

        #region Backup and Restore
        [RelayCommand]
        private void BackupDb()
        {
            var sfd = new SaveFileDialog
            {
                Filter = "نسخة احتياطية كاملة JSON (*.json)|*.json",
                FileName = $"ROMA_Cafe_Backup_{DateTime.Now:yyyyMMdd_HHmmss}.json",
                Title = "حفظ نسخة احتياطية كاملة - ROMA Cafe"
            };

            if (sfd.ShowDialog() == true)
            {
                try
                {
                    DatabaseHelper.BackupFullSystemJson(sfd.FileName);
                    ToastManager.ShowSuccess("تم إنشاء نسخة احتياطية كاملة JSON (شاملة الصور والبيانات) بنجاح!", "نسخ احتياطي");
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"خطأ أثناء إنشاء النسخة الاحتياطية: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        [RelayCommand]
        private void RestoreDb()
        {
            var result = MessageBox.Show(
                "استعادة البيانات ستحذف البيانات الحالية تمامًا وتستبدلها. هل أنت متأكد من الاستمرار؟ سيتم إغلاق التطبيق وإعادة تشغيله تلقائيًا.",
                "تحذير استعادة البيانات",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No,
                MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);

            if (result != MessageBoxResult.Yes) return;

            var ofd = new OpenFileDialog
            {
                Filter = "نسخة كاملة JSON (*.json)|*.json",
                Title = "اختر ملف النسخة الاحتياطية للاستعادة"
            };

            if (ofd.ShowDialog() == true)
            {
                try
                {
                    Services.SupabaseSyncService.Instance.Stop();
                    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                    DatabaseHelper.RestoreFullSystemJson(ofd.FileName);
                    MessageBox.Show("تمت استعادة النسخة الكاملة بنجاح! سيتم الآن إعادة تشغيل التطبيق.", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information);

                    // Release single-instance mutex BEFORE launching replacement instance so it never exits with "already running"!
                    if (Application.Current is App app)
                    {
                        app.ReleaseSingleInstanceMutexForUpdate();
                    }
                    System.Diagnostics.Process.Start(Environment.ProcessPath ?? string.Empty);
                    Application.Current.Shutdown();
                }
                catch (Exception ex)
                {
                    try { Services.SupabaseSyncService.Instance.Start(); } catch { }
                    MessageBox.Show($"خطأ أثناء استعادة البيانات: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        [RelayCommand]
        private void InitializeDb()
        {
            var result = MessageBox.Show(
                "تحذير: سيتم حذف جميع المبيعات، الطلبات، الورديات، والمصاريف السابقة، وإرجاع حالة جميع الطاولات إلى فارغة. \n\nسيتم الاحتفاظ بقائمة المأكولات والمشروبات، والمخزون، وحسابات الموظفين فقط.\n\nهل أنت متأكد تماماً من تهيئة النظام؟ لا يمكن التراجع عن هذه الخطوة!",
                "تأكيد تهيئة النظام",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No,
                MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);

            if (result != MessageBoxResult.Yes) return;

            try
            {
                DatabaseHelper.WipeTransactionalData();
                _ = Services.SupabaseSyncService.Instance.SyncAllDomainsNowAsync();
                MessageBox.Show("تمت تهيئة النظام ومسح البيانات الحركية بنجاح! سيتم الآن تسجيل الخروج للعودة إلى واجهة الدخول.", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                
                _mainViewModel.NavigateToLogin();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تهيئة النظام: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
        }

        [RelayCommand]
        private void SavePrinterSettings()
        {
            SettingsHelper.Current.PrinterName = SelectedPrinterName ?? string.Empty;
            SettingsHelper.Current.KitchenPrinterName = SelectedKitchenPrinterName ?? string.Empty;
            SettingsHelper.Current.BarPrinterName = SelectedBarPrinterName ?? string.Empty;
            SettingsHelper.Current.UseDirectPrinting = UseDirectPrinting;
            SettingsHelper.Current.AutoPrintOnPayment = AutoPrintOnPayment;
            SettingsHelper.Current.EnableSounds = EnableSounds;
            SettingsHelper.Current.EnableHardwareAcceleration = EnableHardwareAcceleration;

            SettingsHelper.Current.SupabaseUrl = SupabaseUrl.Trim();
            SettingsHelper.Current.SupabaseAnonKey = SupabaseAnonKey.Trim();
            SettingsHelper.Current.AutoCloudSync = AutoCloudSync;

            SettingsHelper.Save();
            _ = Services.SupabaseSyncService.Instance.SyncAllDomainsNowAsync();
            ToastManager.ShowSuccess("تم حفظ إعدادات الطابعات والربط السحابي بنجاح.", "إعدادات النظام");
        }

        [RelayCommand]
        private async Task SaveAndVerifyPosSecret()
        {
            string candidate = PosApiSecretInput?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(candidate))
            {
                ToastManager.ShowWarning("يرجى لصق مفتاح الربط الأمني للسحابة (POS Key) أولاً.", "أمان السحابة");
                return;
            }

            PosApiSecretStatus = "جاري التحقق من المفتاح مع السحابة...";
            var (ok, msg) = await Services.LoyaltyService.Instance.VerifyPosSecretAsync(candidate);
            if (!ok)
            {
                PosApiSecretStatus = msg;
                ToastManager.ShowWarning(msg, "أمان السحابة");
                return;
            }

            if (!SettingsHelper.SetPosApiSecret(candidate))
            {
                PosApiSecretStatus = "تعذر تشفير أو حفظ مفتاح الربط محلياً عبر Windows DPAPI.";
                ToastManager.ShowWarning(PosApiSecretStatus, "أمان السحابة");
                return;
            }
            PosApiSecretInput = string.Empty;
            PosApiSecretStatus = "مفعّل ومحمي بتشفير Windows DPAPI (اتصال Zero-Trust موثّق)";
            _ = Services.LoyaltyService.Instance.WarmCacheAsync();
            _ = Services.SupabaseSyncService.Instance.SyncAllDomainsNowAsync();
            ToastManager.ShowSuccess(msg, "أمان السحابة");
        }

        [RelayCommand]
        private async Task SyncMenuToCloudNow()
        {
            // Pull first so a fresh PC always downloads live cafe data before pushing any local changes
            bool pulled = await Services.SupabaseSyncService.Instance.SyncAllDomainsNowAsync();
            bool pushed = pulled;
            if (DatabaseHelper.HasLocalBusinessData() || DatabaseHelper.GetCloudDomainRevision("menu") > 0)
            {
                DatabaseHelper.MarkDomainDirty("menu", "tables", "inventory", "shifts", "orders", "expenses", "debts");
                pushed = await Services.SupabaseSyncService.Instance.SyncAllDomainsNowAsync();
            }

            if (pulled && pushed)
            {
                ToastManager.ShowSuccess("تمت المزامنة السحابية الموحدة بنجاح (مع بقاء كلمات السر محلية لكل جهاز)!", "مزامنة سحابية");
            }
            else
            {
                ToastManager.ShowWarning("تعذر إتمام المزامنة السحابية حالياً. تحقق من اتصال الإنترنت وسيتم إعادة المحاولة تلقائياً.", "مزامنة سحابية");
            }
        }

        [RelayCommand]
        private async Task CheckForUpdates()
        {
            if (IsCheckingUpdate || IsDownloadingUpdate) return;

            _updateCts?.Cancel();
            _updateCts?.Dispose();
            _updateCts = new CancellationTokenSource();

            IsCheckingUpdate = true;
            UpdateStatusMessage = "جاري الاتصال بخادم التحديثات الرسمي وفحص أحدث إصدار...";

            try
            {
                var result = await Services.AutoUpdateService.Instance.CheckForUpdateAsync(_updateCts.Token);
                if (!result.Success)
                {
                    IsUpdateAvailable = false;
                    _pendingRelease = null;
                    UpdateReleaseNotes = string.Empty;
                    AvailableVersionText = string.Empty;
                    UpdateStatusMessage = result.ErrorMessage ?? "تعذر التحقق من التحديثات حالياً.";
                    ToastManager.ShowWarning(UpdateStatusMessage, "تحديثات النظام");
                    return;
                }

                if (result.IsUpdateAvailable && result.ReleaseInfo != null)
                {
                    _pendingRelease = result.ReleaseInfo;
                    _mainViewModel.LatestAvailableUpdate = result.ReleaseInfo;
                    IsUpdateAvailable = true;
                    AvailableVersionText = $"v{result.ReleaseInfo.Version}";
                    UpdateReleaseNotes = string.IsNullOrWhiteSpace(result.ReleaseInfo.ReleaseNotes)
                        ? "تحديث رسمي جديد للنظام مع الحفاظ التام على كافة المبيعات والفواتير."
                        : result.ReleaseInfo.ReleaseNotes;
                    UpdateStatusMessage = $"🎉 يتوفر تحديث جديد ({AvailableVersionText})! اضغط على زر التثبيت لتحديث النظام تلقائياً بأمان.";
                    ToastManager.ShowInfo($"يتوفر إصدار جديد {AvailableVersionText}", "تحديث متاح");
                }
                else
                {
                    IsUpdateAvailable = false;
                    _pendingRelease = null;
                    _mainViewModel.LatestAvailableUpdate = null;
                    AvailableVersionText = string.Empty;
                    UpdateReleaseNotes = string.Empty;
                    UpdateStatusMessage = $"✅ نظامك محدّث بالكامل على أحدث إصدار رسمي ({CurrentAppVersion}).";
                    ToastManager.ShowSuccess("أنت تستخدم أحدث إصدار من نظام ROMA Cafe!", "تحديثات النظام");
                }
            }
            catch (OperationCanceledException)
            {
                UpdateStatusMessage = "تم إلغاء عملية البحث عن التحديثات.";
            }
            catch (Exception ex)
            {
                UpdateStatusMessage = $"حدث خطأ أثناء الفحص: {ex.Message}";
                ToastManager.ShowWarning(UpdateStatusMessage, "تحديثات النظام");
            }
            finally
            {
                IsCheckingUpdate = false;
            }
        }

        [RelayCommand]
        private async Task DownloadAndInstallUpdate()
        {
            if (_pendingRelease == null || IsDownloadingUpdate) return;

            var confirm = MessageBox.Show(
                $"سيقوم النظام الآن بالخطوات التالية تلقائياً وبأمان تام:\n\n" +
                $"1. أخذ نسخة احتياطية فورية لكافة الفواتير والمبيعات قبل التحديث.\n" +
                $"2. تنزيل الإصدار الجديد (v{_pendingRelease.Version}) والتحقق من بصمته الأمنية (SHA-256).\n" +
                $"3. إغلاق البرنامج تلقائياً وتثبيت التحديث ثم إعادة تشغيل النظام فوراً.\n\n" +
                $"ملاحظة: لن يتم حذف أي فاتورة أو مبيعات أو إعدادات أو أصناف خاصة.\n\n" +
                $"هل تريد البدء بتنزيل وتثبيت التحديث الآن؟",
                $"تأكيد الترقية إلى الإصدار v{_pendingRelease.Version}",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.Yes,
                MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);

            if (confirm != MessageBoxResult.Yes) return;

            _updateCts?.Cancel();
            _updateCts?.Dispose();
            _updateCts = new CancellationTokenSource();

            IsDownloadingUpdate = true;
            DownloadProgressPercent = 0;
            UpdateStatusMessage = $"⬇️ جاري تنزيل الإصدار v{_pendingRelease.Version} والتحقق من سلامة الملف...";

            try
            {
                var progress = new Progress<double>(pct =>
                {
                    DownloadProgressPercent = Math.Round(pct, 1);
                    UpdateStatusMessage = pct >= 99.5
                        ? "🔒 جاري التحقق من البصمة الأمنية (SHA-256)..."
                        : $"⬇️ جاري تنزيل التحديث v{_pendingRelease.Version}... ({pct:F0}%)";
                });

                string verifiedPath = await Services.AutoUpdateService.Instance
                    .DownloadAndVerifyUpdateAsync(_pendingRelease, progress, _updateCts.Token);

                UpdateStatusMessage = "💾 جاري أخذ نسخة احتياطية فورية وتشغيل المثبّت الآمن...";
                Services.AutoUpdateService.Instance.BackupAndLaunchInstaller(verifiedPath, _pendingRelease.Version);

                // Gracefully shut down current instance so Inno Setup upgrades binaries and auto-relaunches
                Application.Current?.Shutdown();
            }
            catch (OperationCanceledException)
            {
                UpdateStatusMessage = "تم إلغاء تنزيل التحديث. يمكنك المحاولة مجدداً في أي وقت.";
                DownloadProgressPercent = 0;
            }
            catch (Exception ex)
            {
                UpdateStatusMessage = $"⚠️ تعذر تثبيت التحديث: {ex.Message}";
                DownloadProgressPercent = 0;
                MessageBox.Show(
                    $"تعذر إكمال عملية التحديث التلقائي:\n{ex.Message}\n\nبياناتك وفواتيرك آمنة ولم تتأثر.",
                    "فشل التحديث التلقائي",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning,
                    MessageBoxResult.OK,
                    MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
            finally
            {
                IsDownloadingUpdate = false;
            }
        }

        [RelayCommand]
        private void CancelUpdateDownload()
        {
            try { _updateCts?.Cancel(); } catch { }
        }

        [RelayCommand]
        private void RefreshPrinters()
        {
            LoadPrinterSettings();
            ToastManager.ShowSuccess("تم فحص وتحديث قائمة كافة الطابعات المتصلة بنجاح!", "قائمة الطابعات");
        }



        [RelayCommand]
        private void SaveWeatherSettings()
        {
            SettingsHelper.Current.SelectedCity = SelectedCity;
            SettingsHelper.Save();
            ToastManager.ShowSuccess("تم حفظ موقع الطقس بنجاح.", "إعدادات الطقس");
            
            // Reload weather immediately in MainViewModel
            _mainViewModel.TriggerWeatherReload();
        }

        [RelayCommand]
        private void SelectReceiptLogo()
        {
            var ofd = new OpenFileDialog
            {
                Filter = "ملفات الصور (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|جميع الملفات (*.*)|*.*",
                Title = "اختر صورة الشعار للفاتورة"
            };

            if (ofd.ShowDialog() == true)
            {
                try
                {
                    string targetFolder = Path.Combine(AppPaths.AppDataFolder, "receipt_assets");
                    if (!Directory.Exists(targetFolder)) Directory.CreateDirectory(targetFolder);

                    string fileName = $"receipt_logo_{DateTime.Now.Ticks}{Path.GetExtension(ofd.FileName)}";
                    string targetPath = Path.Combine(targetFolder, fileName);
                    File.Copy(ofd.FileName, targetPath, true);

                    ReceiptLogoPath = Path.Combine("receipt_assets", fileName);
                    ToastManager.ShowSuccess("تم تعيين شعار الفاتورة المخصص بنجاح.", "شعار الفاتورة");
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"خطأ أثناء تعيين الشعار: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        [RelayCommand]
        private void ClearReceiptLogo()
        {
            ReceiptLogoPath = string.Empty;
            ToastManager.ShowSuccess("تمت استعادة الشعار الافتراضي للنظام.", "شعار الفاتورة");
        }

        [RelayCommand]
        private void SaveReceiptSettings()
        {
            SettingsHelper.Current.ReceiptShopName = ReceiptShopName;
            SettingsHelper.Current.ReceiptSubtitle = ReceiptSubtitle;
            SettingsHelper.Current.ReceiptPhone = ReceiptPhone;
            SettingsHelper.Current.ReceiptAddress = ReceiptAddress;
            SettingsHelper.Current.ReceiptTaxNumber = ReceiptTaxNumber;
            SettingsHelper.Current.ReceiptFooterMsg = ReceiptFooterMsg;
            SettingsHelper.Current.ReceiptFooterSub = ReceiptFooterSub;

            SettingsHelper.Current.ShowReceiptLogo = ShowReceiptLogo;
            SettingsHelper.Current.ReceiptLogoPath = ReceiptLogoPath;
            SettingsHelper.Current.ReceiptLogoSize = ReceiptLogoSize;

            SettingsHelper.Current.ReceiptPaperWidth = ReceiptPaperWidth;
            SettingsHelper.Current.ReceiptFontScale = ReceiptFontScale;
            SettingsHelper.Current.ReceiptFontFamily = ReceiptFontFamily;
            SettingsHelper.Current.ReceiptFontWeight = ReceiptFontWeight;
            SettingsHelper.Current.ReceiptPrintDarkness = ReceiptPrintDarkness;
            SettingsHelper.Current.ReceiptItemFontSize = ReceiptItemFontSize;
            SettingsHelper.Current.ReceiptHeaderFontSize = ReceiptHeaderFontSize;
            SettingsHelper.Current.ReceiptPriceFontSize = ReceiptPriceFontSize;
            SettingsHelper.Current.ReceiptNotesFontSize = Math.Clamp(ReceiptNotesFontSize, 12, 36);
            SettingsHelper.Current.ReceiptDividerThickness = ReceiptDividerThickness;
            SettingsHelper.Current.ReceiptPaperPadding = ReceiptPaperPadding;
            SettingsHelper.Current.ReceiptDividerStyle = ReceiptDividerStyle;

            SettingsHelper.Current.ShowReceiptBadge = ShowReceiptBadge;
            SettingsHelper.Current.ReceiptCashierBadge = ReceiptCashierBadge;
            SettingsHelper.Current.ShowCashierName = ShowCashierName;
            SettingsHelper.Current.ShowTableNumber = ShowTableNumber;
            SettingsHelper.Current.ShowOrderNumber = ShowOrderNumber;
            SettingsHelper.Current.ShowDateTime = ShowDateTime;
            SettingsHelper.Current.ShowItemModifiers = ShowItemModifiers;
            SettingsHelper.Current.ShowItemNotes = ShowItemNotes;
            SettingsHelper.Current.ShowOrderNotes = ShowOrderNotes;
            SettingsHelper.Current.ShowItemPriceMath = ShowItemPriceMath;
            SettingsHelper.Current.ReceiptBoldPrices = ReceiptBoldPrices;
            SettingsHelper.Current.ReceiptShowHeaderBox = ReceiptShowHeaderBox;
            SettingsHelper.Current.ReceiptShowFooterBox = ReceiptShowFooterBox;

            SettingsHelper.Save();
            ToastManager.ShowSuccess("تم حفظ تصميم وإعدادات الفاتورة بنجاح!", "إعدادات الفاتورة");
        }

        [RelayCommand]
        private void TestReceiptPrint()
        {
            SaveReceiptSettings();

            var sampleItems = new List<POSOrderItem>
            {
                new POSOrderItem { ProductId = 1, NameAr = "كابتشينو روما دبل", BasePrice = 14.00, Quantity = 1, Modifiers = "حليب شوفان, سكر وسط", Note = "ساخن جداً" },
                new POSOrderItem { ProductId = 2, NameAr = "كريب شوكولاتة نوتيلا", BasePrice = 22.00, Quantity = 2, Modifiers = "موز, مكسرات" },
                new POSOrderItem { ProductId = 3, NameAr = "شاي كرك مميز", BasePrice = 8.00, Quantity = 1, Note = "سكر خفيف" }
            };

            // Subtotal is 66.00, Discount is 5.00, so Net Total is 61.00
            var printWin = new DoubleShoter.Views.PrintReceiptView(7, 108, "كاشير تجريبي", sampleItems, 61.00, "طلب تجريبي لمعاينة الطباعة")
            {
                Discount = 5.00
            };
            printWin.Owner = Application.Current.MainWindow;
            printWin.ShowDialog();
        }

        private void ExecutePrinterTest(string? printerName, string printerRoleAr)
        {
            if (string.IsNullOrWhiteSpace(printerName))
            {
                MessageBox.Show($"يرجى اختيار {printerRoleAr} أولاً من القائمة لإجراء الفحص.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                bool success = PrinterHelper.PrintTestSlip(printerName, printerRoleAr);
                if (success)
                {
                    ToastManager.ShowSuccess($"تم إرسال أمر الفحص بنجاح إلى ({printerRoleAr}: {printerName}).", "فحص الطابعة");
                }
                else
                {
                    MessageBox.Show($"تعذر إرسال أمر الطباعة إلى '{printerName}'.\nيرجى التأكد من تشغيل الطابعة وتوصيلها بالجهاز أو الشبكة.", "خطأ فحص الطابعة", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء فحص الطابعة: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        [RelayCommand]
        private void TestPrinter() => ExecutePrinterTest(SelectedPrinterName, "طابعة الكاشير الرئيسية");

        [RelayCommand]
        private void TestKitchenPrinter() => ExecutePrinterTest(SelectedKitchenPrinterName, "طابعة المطبخ والمعسل");

        [RelayCommand]
        private void TestBarPrinter() => ExecutePrinterTest(SelectedBarPrinterName, "طابعة البار والمشروبات");
        #endregion

        #region Table Management Commands
        [RelayCommand]
        private void AddTable()
        {
            if (string.IsNullOrWhiteSpace(NewTableNumberString) || !DoubleShoter.Helpers.NumberParser.TryParseInt(NewTableNumberString, out int number) || number <= 0)
            {
                MessageBox.Show("الرجاء إدخال رقم طاولة صحيح أكبر من 0");
                return;
            }

            if (DatabaseHelper.TableExists(number))
            {
                MessageBox.Show("هذا الرقم مستخدم لطاولة أخرى بالفعل");
                return;
            }

            try
            {
                DatabaseHelper.AddTable(number);
                NewTableNumberString = string.Empty;
                LoadData();
                MessageBox.Show($"تمت إضافة طاولة رقم {number} بنجاح.");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء إضافة الطاولة: {ex.Message}");
            }
        }

        [RelayCommand]
        private void DeleteTable(Table? table)
        {
            if (table == null) return;

            if (table.Status == "Occupied")
            {
                MessageBox.Show("لا يمكن حذف طاولة مشغولة حالياً بالزبائن. يرجى سداد الحساب أو إلغاء الطلب أولاً.", "تنبيه أمان", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                return;
            }

            var result = MessageBox.Show($"هل أنت متأكد من حذف الطاولة رقم {table.Number}؟", "تأكيد حذف الطاولة", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            if (result != MessageBoxResult.Yes) return;

            try
            {
                DatabaseHelper.DeleteTable(table.Id);
                LoadData();
                MessageBox.Show("تم حذف الطاولة بنجاح.", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء حذف الطاولة: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
        }
        #endregion

        #region User Management Commands
        [RelayCommand]
        private void ClearUserForm()
        {
            SelectedUser = null;
            UserName = string.Empty;
            UserPin = string.Empty;
            UserRole = "Cashier";
        }

        [RelayCommand]
        private void SaveUser()
        {
            if (string.IsNullOrWhiteSpace(UserName))
            {
                MessageBox.Show("الرجاء إدخال اسم الموظف.", "خطأ", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                return;
            }

            if (string.IsNullOrWhiteSpace(UserPin) || UserPin.Length < 4)
            {
                MessageBox.Show("الرجاء إدخال رمز دخول (PIN) مكون من 4 أرقام على الأقل.", "خطأ", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                return;
            }

            // Check if PIN is already used by another user
            var existingWithPin = DatabaseHelper.GetUsers().FirstOrDefault(u => u.Pin == UserPin && (SelectedUser == null || u.Id != SelectedUser.Id));
            if (existingWithPin != null)
            {
                MessageBox.Show("رمز الدخول (PIN) هذا مستخدم بالفعل من قبل موظف آخر.", "خطأ", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                return;
            }

            try
            {
                var user = SelectedUser ?? new User();
                user.Username = UserName;
                user.Pin = UserPin;
                user.Role = UserRole;

                DatabaseHelper.SaveUser(user);

                // POS user PINs are strictly local per device (legacy Garson sync removed)

                // Reload data
                LoadData();
                ClearUserForm();

                MessageBox.Show("تم حفظ بيانات الموظف بنجاح.", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء حفظ بيانات الموظف: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
        }

        [RelayCommand]
        private void DeleteUser(User? user)
        {
            if (user == null) return;

            // Enforce lockout prevention checks
            if (_mainViewModel.CurrentUser != null && _mainViewModel.CurrentUser.Id == user.Id)
            {
                MessageBox.Show("لا يمكنك حذف الحساب الخاص بك أثناء تسجيل الدخول.", "تنبيه أمان", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                return;
            }

            var allUsers = DatabaseHelper.GetUsers();
            var adminsCount = allUsers.Count(u => MainViewModel.IsAdminRole(u.Role));

            // Protect Primary Admin Hussein & prevent system lockout
            if (user.Username.Contains("حسين") || (MainViewModel.IsAdminRole(user.Role) && adminsCount <= 1))
            {
                MessageBox.Show("لا يمكن حذف حساب المدير الرئيسي (حسين) لضمان أمان النظام وبقاء صلاحيات الإدارة.", "تنبيه أمان", MessageBoxButton.OK, MessageBoxImage.Warning, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
                return;
            }

            var result = MessageBox.Show(
                $"هل أنت متأكد من حذف حساب الموظف '{user.Username}'؟",
                "تأكيد الحذف",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No,
                MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);

            if (result != MessageBoxResult.Yes) return;

            try
            {
                DatabaseHelper.DeleteUser(user.Id);

                // POS user accounts & PINs are strictly local per device

                LoadData();
                if (SelectedUser?.Id == user.Id)
                {
                    ClearUserForm();
                }
                MessageBox.Show("تم حذف حساب الموظف بنجاح.", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء حذف حساب الموظف: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
        }
        #endregion
    }

    public partial class RecipeIngredientRow : ObservableObject
    {
        [ObservableProperty] private int _ingredientId;
        [ObservableProperty] private string _ingredientNameAr = string.Empty;
        [ObservableProperty] private double _amount;
        [ObservableProperty] private string _unit = string.Empty;
        [ObservableProperty] private bool _isUsed;
    }

    public partial class ProductSizeRow : ObservableObject
    {
        [ObservableProperty] private string _name = string.Empty;
        [ObservableProperty] private double _price;
    }
}
