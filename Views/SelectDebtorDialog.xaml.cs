using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using DoubleShoter.DataAccess;
using DoubleShoter.Models;

namespace DoubleShoter.Views
{
    public partial class SelectDebtorDialog : Window
    {
        private List<Debtor> _allDebtors = new();
        
        public Debtor? SelectedDebtor { get; private set; }
        public string DebtNotes => NotesTextBox.Text.Trim();

        public SelectDebtorDialog()
        {
            InitializeComponent();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            LoadDebtors();
            SearchTextBox.Focus();
        }

        private void LoadDebtors(int selectDebtorId = 0)
        {
            try
            {
                _allDebtors = DatabaseHelper.GetDebtors();
                FilterDebtors();

                if (selectDebtorId > 0)
                {
                    var newlyAdded = _allDebtors.FirstOrDefault(d => d.Id == selectDebtorId);
                    if (newlyAdded != null)
                    {
                        DebtorsListBox.SelectedItem = newlyAdded;
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء تحميل المدينين: {ex.Message}", "خطأ في الاتصال", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void FilterDebtors()
        {
            string query = SearchTextBox.Text.Trim();
            if (string.IsNullOrEmpty(query))
            {
                DebtorsListBox.ItemsSource = _allDebtors;
            }
            else
            {
                DebtorsListBox.ItemsSource = _allDebtors
                    .Where(d => d.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || 
                                (d.Phone != null && d.Phone.Contains(query)))
                    .ToList();
            }
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            FilterDebtors();
        }

        private void DebtorsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            SelectedDebtor = DebtorsListBox.SelectedItem as Debtor;
            ConfirmButton.IsEnabled = SelectedDebtor != null;
        }

        private void AddDebtor_Click(object sender, RoutedEventArgs e)
        {
            string name = NewDebtorNameTextBox.Text.Trim();
            string phone = NewDebtorPhoneTextBox.Text.Trim();

            if (string.IsNullOrEmpty(name))
            {
                MessageBox.Show("الرجاء إدخال اسم المدين.", "حقل مطلوب", MessageBoxButton.OK, MessageBoxImage.Warning);
                NewDebtorNameTextBox.Focus();
                return;
            }

            try
            {
                int newId = DatabaseHelper.AddDebtor(name, string.IsNullOrEmpty(phone) ? null : phone);
                
                // Clear fields
                NewDebtorNameTextBox.Clear();
                NewDebtorPhoneTextBox.Clear();

                // Reload and select the newly added debtor
                LoadDebtors(newId);
                
                MessageBox.Show($"تم تسجيل الزبون \"{name}\" بنجاح.", "تمت الإضافة", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"خطأ أثناء إضافة زبون جديد: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Confirm_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedDebtor == null)
            {
                MessageBox.Show("الرجاء اختيار زبون من القائمة أولاً.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            this.DialogResult = true;
            this.Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
    }
}
