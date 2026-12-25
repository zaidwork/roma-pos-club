using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using DoubleShoter.ViewModels;
using DoubleShoter.Helpers;

namespace DoubleShoter.Views
{
    public partial class PrintSelectionItem : ObservableObject
    {
        public POSOrderItem OriginalItem { get; }

        [ObservableProperty]
        private bool _isSelected = true;

        [ObservableProperty]
        private int _maxQuantity;

        [ObservableProperty]
        private int _selectedQuantity;

        public string NameAr => OriginalItem?.NameAr ?? string.Empty;
        public double BasePrice => OriginalItem?.BasePrice ?? 0;
        public string Modifiers => OriginalItem?.Modifiers ?? string.Empty;
        public string Note => OriginalItem?.Note ?? string.Empty;
        public bool HasMultipleQuantity => MaxQuantity > 1;

        public Visibility HasNoteVisibility => (!string.IsNullOrWhiteSpace(Note) && SettingsHelper.Current.ShowItemNotes) ? Visibility.Visible : Visibility.Collapsed;
        public Visibility HasModifiersVisibility => (!string.IsNullOrWhiteSpace(Modifiers) && SettingsHelper.Current.ShowItemModifiers) ? Visibility.Visible : Visibility.Collapsed;

        public double ItemTotal => BasePrice * SelectedQuantity;

        // Display bindings for thermal receipt
        public int Quantity => SelectedQuantity;
        public double Price => ItemTotal;

        public PrintSelectionItem(POSOrderItem item)
        {
            OriginalItem = item;
            MaxQuantity = Math.Max(1, item?.Quantity ?? 1);
            SelectedQuantity = MaxQuantity;
            IsSelected = true;
        }

        public void IncreaseQuantity()
        {
            if (SelectedQuantity < MaxQuantity)
            {
                SelectedQuantity++;
                IsSelected = true;
                OnPropertyChanged(nameof(ItemTotal));
                OnPropertyChanged(nameof(Quantity));
                OnPropertyChanged(nameof(Price));
            }
        }

        public void DecreaseQuantity()
        {
            if (SelectedQuantity > 1)
            {
                SelectedQuantity--;
                OnPropertyChanged(nameof(ItemTotal));
                OnPropertyChanged(nameof(Quantity));
                OnPropertyChanged(nameof(Price));
            }
        }
    }

    public partial class PrintReceiptView : Window, INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        public int TableNumber { get; set; }
        public int OrderId { get; set; }
        public string CashierName { get; set; }
        public double OriginalOrderTotal { get; set; }
        private double _originalDiscount = 0;
        public double OriginalDiscount
        {
            get => _originalDiscount;
            set
            {
                _originalDiscount = value;
                RecalculateReceipt();
            }
        }

        private double _discount = 0;
        public double Discount
        {
            get => _discount;
            set
            {
                _discount = value;
                _originalDiscount = value;
                RecalculateReceipt();
            }
        }
        public double SubTotal { get; set; } = 0;
        public double Total { get; set; } = 0;

        public Visibility HasDiscountVisibility => _discount > 0.01 ? Visibility.Visible : Visibility.Collapsed;
        public string OrderNotes { get; set; } = string.Empty;
        public Visibility HasOrderNotesVisibility => (!string.IsNullOrWhiteSpace(OrderNotes) && SettingsHelper.Current.ShowOrderNotes) ? Visibility.Visible : Visibility.Collapsed;
        public string DateString { get; set; }

        public ObservableCollection<PrintSelectionItem> SelectionItems { get; set; } = new();
        public ObservableCollection<PrintSelectionItem> PrintedItems { get; set; } = new();
        public ObservableCollection<string> AvailablePrinters { get; set; } = new();

        private string _selectedPrinterName = string.Empty;
        public string SelectedPrinterName
        {
            get => _selectedPrinterName;
            set
            {
                _selectedPrinterName = value;
                OnPropertyChanged();
            }
        }

        private string _targetMode = "Cashier"; // "Cashier", "Kitchen", "Bar", "All"
        public string TargetMode
        {
            get => _targetMode;
            set
            {
                _targetMode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CashierBtnBackground));
                OnPropertyChanged(nameof(CashierBtnForeground));
                OnPropertyChanged(nameof(KitchenBtnBackground));
                OnPropertyChanged(nameof(KitchenBtnForeground));
                OnPropertyChanged(nameof(BarBtnBackground));
                OnPropertyChanged(nameof(BarBtnForeground));
                OnPropertyChanged(nameof(AllPrintersBtnBackground));
                OnPropertyChanged(nameof(AllPrintersBtnForeground));
            }
        }

        public Brush CashierBtnBackground => _targetMode == "Cashier" ? (Brush)Application.Current.FindResource("CoffeeDeepBrush") : (Brush)Application.Current.FindResource("CoffeeLightTanBrush");
        public Brush CashierBtnForeground => _targetMode == "Cashier" ? Brushes.White : (Brush)Application.Current.FindResource("CoffeeDarkTextBrush");

        public Brush KitchenBtnBackground => _targetMode == "Kitchen" ? (Brush)Application.Current.FindResource("CoffeeDeepBrush") : (Brush)Application.Current.FindResource("CoffeeLightTanBrush");
        public Brush KitchenBtnForeground => _targetMode == "Kitchen" ? Brushes.White : (Brush)Application.Current.FindResource("CoffeeDarkTextBrush");

        public Brush BarBtnBackground => _targetMode == "Bar" ? (Brush)Application.Current.FindResource("CoffeeDeepBrush") : (Brush)Application.Current.FindResource("CoffeeLightTanBrush");
        public Brush BarBtnForeground => _targetMode == "Bar" ? Brushes.White : (Brush)Application.Current.FindResource("CoffeeDarkTextBrush");

        public Brush AllPrintersBtnBackground => _targetMode == "All" ? (Brush)Application.Current.FindResource("CoffeeDeepBrush") : (Brush)Application.Current.FindResource("CoffeeLightTanBrush");
        public Brush AllPrintersBtnForeground => _targetMode == "All" ? Brushes.White : (Brush)Application.Current.FindResource("CoffeeDarkTextBrush");

        private string _selectionSummaryText = string.Empty;
        public string SelectionSummaryText
        {
            get => _selectionSummaryText;
            set
            {
                _selectionSummaryText = value;
                OnPropertyChanged();
            }
        }

        public bool CanPrint => PrintedItems.Count > 0;

        // Settings-driven properties
        public string ReceiptShopName => string.IsNullOrWhiteSpace(SettingsHelper.Current.ReceiptShopName) ? "ROMA Cafe" : SettingsHelper.Current.ReceiptShopName;
        public string ReceiptSubtitle => SettingsHelper.Current.ReceiptSubtitle;
        public string ReceiptPhone => SettingsHelper.Current.ReceiptPhone;
        public Visibility HasPhoneVisibility => string.IsNullOrWhiteSpace(ReceiptPhone) ? Visibility.Collapsed : Visibility.Visible;
        public string ReceiptAddress => SettingsHelper.Current.ReceiptAddress;
        public Visibility HasAddressVisibility => string.IsNullOrWhiteSpace(ReceiptAddress) ? Visibility.Collapsed : Visibility.Visible;
        public string ReceiptTaxNumber => SettingsHelper.Current.ReceiptTaxNumber;
        public Visibility HasTaxVisibility => string.IsNullOrWhiteSpace(ReceiptTaxNumber) ? Visibility.Collapsed : Visibility.Visible;
        public string ReceiptFooterMsg => SettingsHelper.Current.ReceiptFooterMsg;
        public string ReceiptFooterSub => SettingsHelper.Current.ReceiptFooterSub;

        public Visibility ReceiptLogoVisibility => SettingsHelper.Current.ShowReceiptLogo ? Visibility.Visible : Visibility.Collapsed;
        public double ReceiptLogoSize => Math.Max(30, Math.Min(140, SettingsHelper.Current.ReceiptLogoSize));
        public string ReceiptLogoSource
        {
            get
            {
                string path = SettingsHelper.Current.ReceiptLogoPath;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || 
                        path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                        path.StartsWith("pack://", StringComparison.OrdinalIgnoreCase))
                        return path;

                    string? resolved = ImageCacheHelper.ResolveLocalFilePath(path);
                    if (resolved != null) return resolved;

                    if (File.Exists(path)) return path;
                }
                return "pack://application:,,,/maine logo.png";
            }
        }

        public double ReceiptPaperWidth => SettingsHelper.Current.ReceiptPaperWidth > 150 ? SettingsHelper.Current.ReceiptPaperWidth : 520;
        public string ReceiptPaperWidthText => $"عرض الورق: {ReceiptPaperWidth}px (80mm)";
        public FontFamily ReceiptFontFamily => new FontFamily(string.IsNullOrWhiteSpace(SettingsHelper.Current.ReceiptFontFamily) ? "Cairo, Tajawal, Segoe UI" : SettingsHelper.Current.ReceiptFontFamily);
        public DoubleCollection ReceiptDividerDashes
        {
            get
            {
                string style = SettingsHelper.Current.ReceiptDividerStyle ?? "Dashed";
                if (style == "Solid") return new DoubleCollection { 1, 0 };
                if (style == "Dotted") return new DoubleCollection { 1, 2 };
                return new DoubleCollection { 4, 3 }; // Dashed
            }
        }

        public FontWeight ReceiptFontWeight => PrinterHelper.ResolveFontWeight(SettingsHelper.Current.ReceiptFontWeight);
        public FontWeight ReceiptTitleWeight => ReceiptFontWeight == FontWeights.Normal ? FontWeights.Bold : (ReceiptFontWeight == FontWeights.SemiBold ? FontWeights.ExtraBold : FontWeights.Black);
        public double ReceiptHeaderFontSize => SettingsHelper.Current.ReceiptHeaderFontSize > 14 ? SettingsHelper.Current.ReceiptHeaderFontSize : 26;
        public double ReceiptItemFontSize => SettingsHelper.Current.ReceiptItemFontSize > 10 ? SettingsHelper.Current.ReceiptItemFontSize : 18;
        public double ReceiptPriceFontSize => SettingsHelper.Current.ReceiptPriceFontSize > 12 ? SettingsHelper.Current.ReceiptPriceFontSize : 22;
        public double ReceiptDividerThickness => SettingsHelper.Current.ReceiptDividerThickness > 0.5 ? SettingsHelper.Current.ReceiptDividerThickness : 2.0;
        public Thickness ReceiptPadding => new Thickness(SettingsHelper.Current.ReceiptPaperPadding >= 0 ? SettingsHelper.Current.ReceiptPaperPadding : 10, 12, SettingsHelper.Current.ReceiptPaperPadding >= 0 ? SettingsHelper.Current.ReceiptPaperPadding : 10, 12);

        public Visibility ShowCashierVisibility => SettingsHelper.Current.ShowCashierName ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ShowTableVisibility => SettingsHelper.Current.ShowTableNumber ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ShowOrderNumVisibility => SettingsHelper.Current.ShowOrderNumber ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ShowDateTimeVisibility => SettingsHelper.Current.ShowDateTime ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ShowModifiersVisibility => SettingsHelper.Current.ShowItemModifiers ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ShowItemNotesVisibility => SettingsHelper.Current.ShowItemNotes ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ShowPriceMathVisibility => SettingsHelper.Current.ShowItemPriceMath ? Visibility.Visible : Visibility.Collapsed;

        public PrintReceiptView(int tableNumber, int orderId, string cashierName, List<POSOrderItem> items, double total, string orderNotes = "")
        {
            InitializeComponent();

            TableNumber = tableNumber;
            OrderId = orderId;
            CashierName = cashierName;
            OriginalOrderTotal = total;
            OrderNotes = orderNotes;
            DateString = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            // Load all installed printers
            AvailablePrinters.Clear();
            var detectedPrinters = PrinterHelper.GetInstalledPrinters();
            foreach (var p in detectedPrinters)
            {
                AvailablePrinters.Add(p);
            }

            SettingsHelper.Load();
            SelectedPrinterName = SettingsHelper.Current.PrinterName;
            if (string.IsNullOrEmpty(SelectedPrinterName) && AvailablePrinters.Count > 0)
            {
                SelectedPrinterName = AvailablePrinters[0];
            }

            if (items != null)
            {
                foreach (var item in items)
                {
                    var sel = new PrintSelectionItem(item);
                    sel.PropertyChanged += (s, e) =>
                    {
                        if (e.PropertyName == nameof(PrintSelectionItem.IsSelected) ||
                            e.PropertyName == nameof(PrintSelectionItem.SelectedQuantity))
                        {
                            RecalculateReceipt();
                        }
                    };
                    SelectionItems.Add(sel);
                }
            }

            this.DataContext = this;
            this.Loaded += (s, e) => RecalculateReceipt();
            RecalculateReceipt();
        }

        private bool _suppressRecalculate = false;

        public void RecalculateReceipt()
        {
            if (_suppressRecalculate) return;

            PrintedItems.Clear();
            double sub = 0;
            int count = 0;

            foreach (var item in SelectionItems)
            {
                if (item.IsSelected && item.SelectedQuantity > 0)
                {
                    PrintedItems.Add(item);
                    sub += item.ItemTotal;
                    count++;
                }
            }

            bool isVirtualCustomReceipt = OriginalDiscount > 0.01 &&
                SelectionItems.Count > 0 &&
                SelectionItems.All(s => (s.OriginalItem?.ProductId ?? 0) <= 0) &&
                Math.Abs(sub - OriginalOrderTotal) < 0.05;

            if (isVirtualCustomReceipt)
            {
                SubTotal = Math.Round(OriginalOrderTotal + OriginalDiscount, 2);
                _discount = Math.Round(OriginalDiscount, 2);
                Total = Math.Round(Math.Max(0, OriginalOrderTotal), 2);
            }
            else
            {
                SubTotal = sub;

                // Calculate proportional discount (works even for 100% discounted orders where OriginalOrderTotal == 0)
                double calculatedDiscount = 0;
                double originalGross = OriginalOrderTotal + OriginalDiscount;
                if (originalGross > 0 && OriginalDiscount > 0)
                {
                    double ratio = Math.Min(1.0, sub / originalGross);
                    calculatedDiscount = Math.Round(OriginalDiscount * ratio, 2);
                }
                _discount = calculatedDiscount;
                Total = Math.Max(0, Math.Round(SubTotal - _discount, 2));
            }

            SelectionSummaryText = $"تم تحديد ({count} من {SelectionItems.Count}) صنف | المجموع: {Total:F2} ₪";

            OnPropertyChanged(nameof(SubTotal));
            OnPropertyChanged(nameof(Discount));
            OnPropertyChanged(nameof(Total));
            OnPropertyChanged(nameof(HasDiscountVisibility));
            OnPropertyChanged(nameof(CanPrint));
            OnPropertyChanged(nameof(SelectionSummaryText));
            OnPropertyChanged(nameof(ReceiptPaperWidthText));

            // Render live thermal preview directly using the master receipt visual engine
            if (ReceiptPreviewContainer != null)
            {
                ReceiptPreviewContainer.Content = BuildCurrentReceiptVisual();
            }
        }

        public FrameworkElement BuildCurrentReceiptVisual()
        {
            var posItems = PrintedItems.Select(p => new POSOrderItem
            {
                ProductId = p.OriginalItem?.ProductId ?? 0,
                NameAr = p.NameAr,
                BasePrice = p.BasePrice,
                Quantity = p.Quantity,
                Modifiers = p.Modifiers,
                Note = p.Note,
                SelectedSize = p.OriginalItem?.SelectedSize ?? string.Empty
            }).ToList();

            string badge = TargetMode switch
            {
                "Kitchen" => "🍳 طلب مطبخ / معسل",
                "Bar" => "☕ طلب بار ومشروبات",
                "All" => "⚡ كافة الطابعات",
                _ => (SettingsHelper.Current.ShowReceiptBadge 
                        ? (!string.IsNullOrWhiteSpace(SettingsHelper.Current.ReceiptCashierBadge) ? SettingsHelper.Current.ReceiptCashierBadge : "🧾 فاتورة حساب")
                        : "")
            };

            return PrinterHelper.BuildReceiptVisual(
                TableNumber,
                OrderId,
                CashierName,
                posItems,
                Total,
                Discount,
                OrderNotes,
                badge,
                ReceiptPaperWidth);
        }

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            _suppressRecalculate = true;
            try
            {
                foreach (var item in SelectionItems)
                {
                    item.SelectedQuantity = item.MaxQuantity;
                    item.IsSelected = true;
                }
            }
            finally
            {
                _suppressRecalculate = false;
            }
            RecalculateReceipt();
        }

        private void DeselectAll_Click(object sender, RoutedEventArgs e)
        {
            _suppressRecalculate = true;
            try
            {
                foreach (var item in SelectionItems)
                {
                    item.IsSelected = false;
                }
            }
            finally
            {
                _suppressRecalculate = false;
            }
            RecalculateReceipt();
        }

        private void IncreaseQty_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is PrintSelectionItem item)
            {
                item.IncreaseQuantity();
                RecalculateReceipt();
            }
        }

        private void DecreaseQty_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is PrintSelectionItem item)
            {
                item.DecreaseQuantity();
                RecalculateReceipt();
            }
        }

        public bool PrintWithDialog(PrintDialog printDialog)
        {
            try
            {
                var visual = BuildCurrentReceiptVisual();
                string qName = printDialog.PrintQueue?.FullName ?? SelectedPrinterName;
                return PrinterHelper.PrintViaWpfQueue(visual, qName, $"ROMA Cafe Table {TableNumber} Order #{OrderId}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error printing via PrintDialog: {ex.Message}");
                return false;
            }
        }

        private void TargetCashier_Click(object sender, RoutedEventArgs e)
        {
            TargetMode = "Cashier";
            if (!string.IsNullOrEmpty(SettingsHelper.Current.PrinterName))
                SelectedPrinterName = SettingsHelper.Current.PrinterName;
            RecalculateReceipt();
        }

        private void TargetKitchen_Click(object sender, RoutedEventArgs e)
        {
            TargetMode = "Kitchen";
            if (!string.IsNullOrEmpty(SettingsHelper.Current.KitchenPrinterName))
                SelectedPrinterName = SettingsHelper.Current.KitchenPrinterName;
            RecalculateReceipt();
        }

        private void TargetBar_Click(object sender, RoutedEventArgs e)
        {
            TargetMode = "Bar";
            if (!string.IsNullOrEmpty(SettingsHelper.Current.BarPrinterName))
                SelectedPrinterName = SettingsHelper.Current.BarPrinterName;
            RecalculateReceipt();
        }

        private void TargetAll_Click(object sender, RoutedEventArgs e)
        {
            TargetMode = "All";
            RecalculateReceipt();
        }

        private void Print_Click(object sender, RoutedEventArgs e)
        {
            if (PrintedItems.Count == 0)
            {
                MessageBox.Show("يرجى تحديد صنف واحد على الأقل للطباعة.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                SettingsHelper.Load();
                List<string> targetPrinters = new();

                if (TargetMode == "All")
                {
                    if (!string.IsNullOrWhiteSpace(SettingsHelper.Current.PrinterName)) targetPrinters.Add(SettingsHelper.Current.PrinterName);
                    if (!string.IsNullOrWhiteSpace(SettingsHelper.Current.KitchenPrinterName)) targetPrinters.Add(SettingsHelper.Current.KitchenPrinterName);
                    if (!string.IsNullOrWhiteSpace(SettingsHelper.Current.BarPrinterName)) targetPrinters.Add(SettingsHelper.Current.BarPrinterName);

                    if (targetPrinters.Count == 0 && !string.IsNullOrWhiteSpace(SelectedPrinterName))
                    {
                        targetPrinters.Add(SelectedPrinterName);
                    }
                }
                else if (TargetMode == "Kitchen")
                {
                    string p = !string.IsNullOrWhiteSpace(SelectedPrinterName) ? SelectedPrinterName : SettingsHelper.Current.KitchenPrinterName;
                    if (!string.IsNullOrWhiteSpace(p)) targetPrinters.Add(p);
                }
                else if (TargetMode == "Bar")
                {
                    string p = !string.IsNullOrWhiteSpace(SelectedPrinterName) ? SelectedPrinterName : SettingsHelper.Current.BarPrinterName;
                    if (!string.IsNullOrWhiteSpace(p)) targetPrinters.Add(p);
                }
                else // Cashier or custom
                {
                    string p = !string.IsNullOrWhiteSpace(SelectedPrinterName) ? SelectedPrinterName : SettingsHelper.Current.PrinterName;
                    if (!string.IsNullOrWhiteSpace(p)) targetPrinters.Add(p);
                }

                if (targetPrinters.Count == 0)
                {
                    MessageBox.Show("يرجى اختيار طابعة أولاً من القائمة.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                bool anyPrinted = false;
                var visualToPrint = BuildCurrentReceiptVisual();

                foreach (var printer in targetPrinters.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (SettingsHelper.Current.UseDirectPrinting)
                    {
                        bool printed = PrinterHelper.PrintDirectEscPos(visualToPrint, printer, openCashDrawer: false);
                        if (printed) anyPrinted = true;
                    }
                    else
                    {
                        try
                        {
                            PrintDialog printDialog = new PrintDialog();
                            using var printServer = new System.Printing.LocalPrintServer();
                            using var queue = printServer.GetPrintQueue(printer);
                            if (queue != null)
                            {
                                printDialog.PrintQueue = queue;
                                if (PrintWithDialog(printDialog))
                                {
                                    anyPrinted = true;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"PrintDialog error for {printer}: {ex.Message}");
                        }
                    }
                }

                if (anyPrinted)
                {
                    this.Close();
                    return;
                }

                // Fallback to standard print dialog if direct print did not succeed
                PrintDialog fallbackDialog = new PrintDialog();
                if (fallbackDialog.ShowDialog() == true)
                {
                    PrintWithDialog(fallbackDialog);
                    this.Close();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"حدث خطأ أثناء الطباعة: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void PrintAll_Click(object sender, RoutedEventArgs e)
        {
            SelectAll_Click(sender, e);
            Print_Click(sender, e);
        }

        private void SaveAsPdf_Click(object sender, RoutedEventArgs e)
        {
            if (PrintedItems.Count == 0)
            {
                MessageBox.Show("يرجى تحديد صنف واحد على الأقل للطباعة.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                var visual = BuildCurrentReceiptVisual();
                double width = visual.Width > 0 ? visual.Width : ReceiptPaperWidth;
                
                visual.Measure(new Size(width, double.PositiveInfinity));
                double height = visual.DesiredSize.Height;
                if (height <= 0 || double.IsNaN(height)) height = 600;
                
                visual.Arrange(new Rect(0, 0, width, height));
                visual.UpdateLayout();

                int finalWidth = (int)Math.Ceiling(width);
                int finalHeight = (int)Math.Ceiling(height);

                RenderTargetBitmap elementRender = new RenderTargetBitmap(finalWidth, finalHeight, 96, 96, PixelFormats.Pbgra32);
                elementRender.Render(visual);
                
                DrawingVisual drawingVisual = new DrawingVisual();
                using (DrawingContext context = drawingVisual.RenderOpen())
                {
                    context.DrawRectangle(Brushes.White, null, new Rect(0, 0, finalWidth, finalHeight));
                    if (visual.FlowDirection == FlowDirection.RightToLeft && visual.IsLoaded)
                    {
                        context.PushTransform(new ScaleTransform(-1, 1, finalWidth / 2.0, finalHeight / 2.0));
                        context.DrawImage(elementRender, new Rect(0, 0, finalWidth, finalHeight));
                        context.Pop();
                    }
                    else
                    {
                        context.DrawImage(elementRender, new Rect(0, 0, finalWidth, finalHeight));
                    }
                }
                
                RenderTargetBitmap finalRender = new RenderTargetBitmap(finalWidth, finalHeight, 96, 96, PixelFormats.Pbgra32);
                finalRender.Render(drawingVisual);
                
                byte[] imageBytes;
                PngBitmapEncoder encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(finalRender));
                using (MemoryStream ms = new MemoryStream())
                {
                    encoder.Save(ms);
                    imageBytes = ms.ToArray();
                }
                
                Microsoft.Win32.SaveFileDialog saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Filter = "Image Files (*.png)|*.png|All Files (*.*)|*.*",
                    FileName = $"Receipt_Table_{TableNumber}_Order_{OrderId}_{DateTime.Now:yyyyMMdd_HHmmss}.png",
                    Title = "حفظ إيصال الفاتورة كصورة"
                };

                if (saveFileDialog.ShowDialog() == true)
                {
                    File.WriteAllBytes(saveFileDialog.FileName, imageBytes);
                    MessageBox.Show("تم حفظ الإيصال بنجاح!", "نجاح", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"حدث خطأ أثناء الحفظ: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }
    }
}
