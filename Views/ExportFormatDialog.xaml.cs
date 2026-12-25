using System;
using System.Windows;
using System.Windows.Input;

namespace DoubleShoter.Views
{
    public enum ExportFormat
    {
        None,
        Excel,
        Pdf
    }

    public partial class ExportFormatDialog : Window
    {
        public ExportFormat SelectedFormat { get; private set; } = ExportFormat.None;

        public ExportFormatDialog()
        {
            InitializeComponent();
        }

        public static ExportFormat Show(Window owner)
        {
            var dialog = new ExportFormatDialog
            {
                Owner = owner
            };
            dialog.ShowDialog();
            return dialog.SelectedFormat;
        }

        private void Excel_Click(object sender, RoutedEventArgs e)
        {
            SelectedFormat = ExportFormat.Excel;
            DialogResult = true;
            Close();
        }

        private void Pdf_Click(object sender, RoutedEventArgs e)
        {
            SelectedFormat = ExportFormat.Pdf;
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            SelectedFormat = ExportFormat.None;
            DialogResult = false;
            Close();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            SelectedFormat = ExportFormat.None;
            DialogResult = false;
            Close();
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
