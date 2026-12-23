using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using DoubleShoter.Models;

namespace DoubleShoter.Views
{
    public partial class SelectSizeDialog : Window
    {
        public ProductSize? SelectedSize { get; private set; }

        public SelectSizeDialog(string productName, List<ProductSize> sizes)
        {
            InitializeComponent();
            ProductNameTextBlock.Text = $"اختر الحجم - {productName}";
            SizesItemsControl.ItemsSource = sizes;
        }

        public static ProductSize? Show(Window owner, string productName, List<ProductSize> sizes)
        {
            var dialog = new SelectSizeDialog(productName, sizes)
            {
                Owner = owner
            };

            if (dialog.ShowDialog() == true)
            {
                return dialog.SelectedSize;
            }
            return null;
        }

        private void SizeButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is ProductSize size)
            {
                SelectedSize = size;
                DialogResult = true;
                Close();
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
