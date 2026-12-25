using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DoubleShoter.DataAccess;
using DoubleShoter.Models;
using DoubleShoter.ViewModels;

namespace DoubleShoter.Views
{
    public partial class ExpensesDialog : Window
    {
        private int _shiftId;
        private User? _currentUser;
        private bool _isAdmin;
        private List<InventoryItem> _inventoryItems = new();
        private List<Expense> _allLoadedExpenses = new();
        private int _editingExpenseId = 0;
        private bool _isPopulatingForm = false;

        public ExpensesDialog(int shiftId, User? currentUser = null)
        {
            InitializeComponent();
            _shiftId = shiftId;

            // Resolve current user & role
            if (currentUser != null)
            {
                _currentUser = currentUser;
            }
            else if (Application.Current.MainWindow?.DataContext is MainViewModel mainVm)
            {
                _currentUser = mainVm.CurrentUser;
                if (_shiftId <= 0 && mainVm.ActiveShift != null)
                {
                    _shiftId = mainVm.ActiveShift.Id;
                }
            }

            _isAdmin = MainViewModel.IsAdminRole(_currentUser?.Role);

            // Update user badge and active shift badge
            string roleAr = _isAdmin ? "مدير النظام" : "كاشير";
            string username = _currentUser?.Username ?? "المستخدم";
            UserInfoBadge.Text = $"المستخدم: {username} ({roleAr})";

            if (_shiftId > 0)
            {
                ActiveShiftBadge.Text = $"الوردية الحالية: #{_shiftId}";
            }
            else
            {
                ActiveShiftBadge.Text = "لا توجد وردية نشطة حالياً";
            }

            // Setup Cashier filter visibility based on role
            CashierFilterPanel.Visibility = _isAdmin ? Visibility.Visible : Visibility.Collapsed;

            LoadInventoryItems();
            LoadUsersFilter();
            LoadExpenses();

            AmountTextBox.Focus();
        }

        private void LoadInventoryItems()
        {
            try
            {
                _inventoryItems = DatabaseHelper.GetInventory();

                var generalOption = new InventoryItem { Id = -1, NameAr = "مصروف عام (غير مرتبط بالمخزن)" };
                var comboList = new List<InventoryItem> { generalOption };
                comboList.AddRange(_inventoryItems);

                InventoryComboBox.ItemsSource = comboList;
                InventoryComboBox.SelectedIndex = 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تحميل المكونات: {ex.Message}");
            }
        }

        private void LoadUsersFilter()
        {
            if (!_isAdmin) return;

            try
            {
                var users = DatabaseHelper.GetUsers();
                var list = new List<User>
                {
                    new User { Id = 0, Username = "جميع الموظفين" }
                };
                list.AddRange(users);

                CashierFilterComboBox.ItemsSource = list;
                CashierFilterComboBox.SelectedIndex = 0;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error loading users filter: {ex.Message}");
            }
        }

        private void LoadExpenses()
        {
            try
            {
                DateTime? fromDate = null;
                DateTime? toDate = null;
                int? filterShiftId = null;
                int? filterCashierId = null;

                // 1. Determine Scope Filter
                if (RbToday.IsChecked == true)
                {
                    fromDate = DateTime.Today;
                    toDate = DateTime.Today;
                }
                else if (RbCurrentShift.IsChecked == true)
                {
                    if (_shiftId > 0)
                    {
                        filterShiftId = _shiftId;
                    }
                    else
                    {
                        // No active shift, show today's
                        fromDate = DateTime.Today;
                        toDate = DateTime.Today;
                    }
                }
                else if (RbLast7Days.IsChecked == true)
                {
                    fromDate = DateTime.Today.AddDays(-7);
                    toDate = DateTime.Today;
                }
                else if (RbAllTime.IsChecked == true)
                {
                    fromDate = null;
                    toDate = null;
                }

                // 2. Role-based Cashier Filter
                if (!_isAdmin && _currentUser != null)
                {
                    // Non-admin cashiers only see their own expenses
                    filterCashierId = _currentUser.Id;
                }
                else if (_isAdmin && CashierFilterComboBox.SelectedItem is User selectedUser && selectedUser.Id > 0)
                {
                    filterCashierId = selectedUser.Id;
                }

                // 3. Query Database
                _allLoadedExpenses = DatabaseHelper.GetAllExpenses(fromDate, toDate, filterShiftId, filterCashierId);

                // 4. Apply in-memory text search filter
                ApplySearchFilterAndRefreshGrid();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تحميل المصاريف: {ex.Message}");
            }
        }

        private void ApplySearchFilterAndRefreshGrid()
        {
            string query = SearchTextBox?.Text?.Trim() ?? string.Empty;

            var filtered = _allLoadedExpenses.AsEnumerable();

            if (!string.IsNullOrEmpty(query))
            {
                filtered = filtered.Where(e =>
                    (e.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (e.CashierName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (e.InventoryItemName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    e.Amount.ToString("F2").Contains(query) ||
                    e.Id.ToString().Contains(query) ||
                    e.ShiftId.ToString().Contains(query)
                );
            }

            var displayList = filtered.ToList();
            ExpensesDataGrid.ItemsSource = displayList;

            // Calculate KPI Totals
            double totalAmount = displayList.Sum(e => e.Amount);
            int totalCount = displayList.Count;
            double inventoryAmount = displayList.Where(e => e.IsInventoryLinked).Sum(e => e.Amount);
            double generalAmount = totalAmount - inventoryAmount;

            TxtTotalExpenses.Text = $"{totalAmount:F2} ₪";
            TxtExpensesCount.Text = $"{totalCount} عملية";
            TxtInventoryExpenses.Text = $"{inventoryAmount:F2} ₪";
            TxtGeneralExpenses.Text = $"{generalAmount:F2} ₪";

            TxtFooterStatus.Text = $"يتم عرض {totalCount} مصروف بإجمالي {totalAmount:F2} ₪";
        }

        private void Filter_Changed(object sender, RoutedEventArgs e)
        {
            if (this.IsLoaded)
            {
                LoadExpenses();
            }
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplySearchFilterAndRefreshGrid();
        }

        private void InventoryComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (InventoryComboBox.SelectedItem is InventoryItem selectedItem)
            {
                if (selectedItem.Id > 0)
                {
                    QuantityTextBox.IsEnabled = true;
                    QuantityLabel.Text = $"الكمية المضافة ({GetUnitAr(selectedItem.Unit)}):";
                    if (!_isPopulatingForm && (string.IsNullOrWhiteSpace(DescriptionTextBox.Text) || DescriptionTextBox.Text.StartsWith("شراء ")))
                    {
                        DescriptionTextBox.Text = $"شراء {selectedItem.NameAr} للمستودع";
                    }
                }
                else
                {
                    QuantityTextBox.IsEnabled = false;
                    if (!_isPopulatingForm)
                    {
                        QuantityTextBox.Clear();
                        if (DescriptionTextBox.Text.StartsWith("شراء "))
                        {
                            DescriptionTextBox.Text = string.Empty;
                        }
                    }
                    QuantityLabel.Text = "الكمية المضافة:";
                }
            }
        }

        private string GetUnitAr(string unit)
        {
            if (string.IsNullOrEmpty(unit)) return "";
            switch (unit.ToLower())
            {
                case "grams": return "جرام";
                case "ml": return "مل";
                case "pieces": return "حبة";
                default: return unit;
            }
        }

        private void AddExpense_Click(object sender, RoutedEventArgs e)
        {
            string amtStr = AmountTextBox.Text.Trim();
            string desc = DescriptionTextBox.Text.Trim();

            if (string.IsNullOrEmpty(amtStr) || !DoubleShoter.Helpers.NumberParser.TryParseDouble(amtStr, out double amount) || amount <= 0)
            {
                MessageBox.Show("الرجاء إدخال مبلغ صحيح أكبر من صفر.", "خطأ في الإدخال", MessageBoxButton.OK, MessageBoxImage.Warning);
                AmountTextBox.Focus();
                return;
            }

            if (string.IsNullOrEmpty(desc))
            {
                MessageBox.Show("الرجاء إدخال وصف أو بيان المصروف.", "بيان المصروف مطلوب", MessageBoxButton.OK, MessageBoxImage.Warning);
                DescriptionTextBox.Focus();
                return;
            }

            double quantity = 0;
            InventoryItem? selectedItem = InventoryComboBox.SelectedItem as InventoryItem;
            bool isInventoryLinked = selectedItem != null && selectedItem.Id > 0;

            if (isInventoryLinked)
            {
                string qtyStr = QuantityTextBox.Text.Trim();
                if (string.IsNullOrEmpty(qtyStr) || !DoubleShoter.Helpers.NumberParser.TryParseDouble(qtyStr, out quantity) || quantity <= 0)
                {
                    MessageBox.Show("الرجاء إدخال كمية صحيحة أكبر من الصفر للمستودع.", "الكمية مطلوبة", MessageBoxButton.OK, MessageBoxImage.Warning);
                    QuantityTextBox.Focus();
                    return;
                }
            }

            try
            {
                int userId = _currentUser?.Id ?? 1;
                string username = _currentUser?.Username ?? "موظف";

                if (_editingExpenseId > 0)
                {
                    // Update expense
                    DatabaseHelper.UpdateExpense(_editingExpenseId, amount, desc, isInventoryLinked ? selectedItem?.Id : null, quantity);
                    DatabaseHelper.LogAction(userId, username, "تعديل مصروف اليومية", $"تعديل مصروف (الرقم: {_editingExpenseId}) ليصبح بقيمة {amount:F2} ₪، الوصف: '{desc}'");
                    MessageBox.Show("تم تعديل المصروف وتحديث المخزون بنجاح! ✨", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    // Ensure valid shiftId
                    int targetShiftId = _shiftId;
                    if (targetShiftId <= 0)
                    {
                        var active = DatabaseHelper.GetActiveShift();
                        targetShiftId = active?.Id ?? 0;
                    }

                    // Add expense record & atomically update linked inventory stock inside DatabaseHelper.AddExpense
                    DatabaseHelper.AddExpense(targetShiftId, amount, desc, isInventoryLinked ? selectedItem?.Id : null, quantity);

                    DatabaseHelper.LogAction(userId, username, "تسجيل مصروف اليومية", $"تسجيل مصروف جديد بقيمة {amount:F2} ₪، الوصف: '{desc}'" + (isInventoryLinked ? $" (مرتبط بالمخزن: {selectedItem?.NameAr}، الكمية: {quantity})" : ""));
                    MessageBox.Show("تم تسجيل المصروف بنجاح! ✨", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information);
                }

                LoadExpenses();
                ResetForm();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء حفظ المصروف: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void EditExpense_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is Expense expense)
            {
                if (!_isAdmin && (_shiftId <= 0 || expense.ShiftId != _shiftId))
                {
                    MessageBox.Show("لا يمكن تعديل مصروف يخص وردية مغلقة إلا بصلاحيات الإدارة.", "حماية الورديات المغلقة", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                _isPopulatingForm = true;
                try
                {
                    _editingExpenseId = expense.Id;
                    AmountTextBox.Text = expense.Amount.ToString("F2");
                    DescriptionTextBox.Text = expense.Description;

                    if (expense.InventoryItemId.HasValue && expense.InventoryItemId.Value > 0)
                    {
                        foreach (var item in InventoryComboBox.Items)
                        {
                            if (item is InventoryItem invItem && invItem.Id == expense.InventoryItemId.Value)
                            {
                                InventoryComboBox.SelectedItem = invItem;
                                break;
                            }
                        }
                        QuantityTextBox.Text = expense.Quantity.ToString("0.###");
                    }
                    else
                    {
                        InventoryComboBox.SelectedIndex = 0;
                        QuantityTextBox.Clear();
                    }
                }
                finally
                {
                    _isPopulatingForm = false;
                }

                FormTitle.Text = $"تعديل المصروف رقم #{expense.Id}:";
                FormIcon.Kind = MaterialDesignThemes.Wpf.PackIconKind.Pencil;
                SaveBtnIcon.Kind = MaterialDesignThemes.Wpf.PackIconKind.ContentSave;
                SaveButtonText.Text = "حفظ التعديل";
                SaveButton.Background = (SolidColorBrush)FindResource("CoffeeWarmBrush");
                CancelEditButton.Visibility = Visibility.Visible;
                AmountTextBox.Focus();
            }
        }

        private void DeleteExpense_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is Expense expense)
            {
                if (!_isAdmin && (_shiftId <= 0 || expense.ShiftId != _shiftId))
                {
                    MessageBox.Show("لا يمكن حذف مصروف يخص وردية مغلقة إلا بصلاحيات الإدارة.", "حماية الورديات المغلقة", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                var result = MessageBox.Show(
                    $"هل أنت متأكد من حذف هذا المصروف؟\n\nالبيان: {expense.Description}\nالمبلغ: {expense.Amount:F2} ₪\nالمسؤول: {expense.CashierName}",
                    "تأكيد حذف المصروف",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No,
                    MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading
                );

                if (result == MessageBoxResult.Yes)
                {
                    try
                    {
                        int userId = _currentUser?.Id ?? 1;
                        string username = _currentUser?.Username ?? "موظف";

                        DatabaseHelper.DeleteExpense(expense.Id);
                        DatabaseHelper.LogAction(userId, username, "حذف مصروف اليومية", $"حذف مصروف (الرقم: {expense.Id}) بقيمة {expense.Amount:F2} ₪، الوصف: '{expense.Description}'");
                        LoadExpenses();

                        if (_editingExpenseId == expense.Id)
                        {
                            ResetForm();
                        }

                        MessageBox.Show("تم حذف المصروف بنجاح.", "نجاح العملية", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"خطأ أثناء حذف المصروف: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
        }

        private void CancelEdit_Click(object sender, RoutedEventArgs e)
        {
            ResetForm();
        }

        private void ResetForm()
        {
            _isPopulatingForm = true;
            try
            {
                _editingExpenseId = 0;
                AmountTextBox.Clear();
                DescriptionTextBox.Clear();
                QuantityTextBox.Clear();
                InventoryComboBox.SelectedIndex = 0;
            }
            finally
            {
                _isPopulatingForm = false;
            }

            FormTitle.Text = "تسجيل مصروف جديد:";
            FormIcon.Kind = MaterialDesignThemes.Wpf.PackIconKind.PlusCircle;
            SaveBtnIcon.Kind = MaterialDesignThemes.Wpf.PackIconKind.Plus;
            SaveButtonText.Text = "إضافة";
            SaveButton.Background = (SolidColorBrush)FindResource("SuccessBrush");
            CancelEditButton.Visibility = Visibility.Collapsed;
            AmountTextBox.Focus();
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            LoadExpenses();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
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
}
