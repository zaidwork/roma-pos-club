using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DoubleShoter.Models;

namespace DoubleShoter.Views
{
    public partial class TransferTableDialog : Window
    {
        private readonly Table _sourceTable;
        private readonly List<Table> _freeTables;
        private string _activeZone = "All";

        public Table? SelectedTargetTable { get; private set; }

        public TransferTableDialog(Table sourceTable, IEnumerable<Table> allTables)
        {
            InitializeComponent();
            _sourceTable = sourceTable;
            HeaderTitleText.Text = $"نقل طلب طاولة {_sourceTable.Number}";

            // Only consider tables that are Free and not the source table itself, and not takeaway (number > 0)
            _freeTables = allTables
                .Where(t => t.Id != _sourceTable.Id && t.Number != _sourceTable.Number && t.Number > 0 && t.Status == "Free")
                .OrderBy(t => t.Number)
                .ToList();

            ApplyFilter();
        }

        private void Window_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                try { DragMove(); } catch { }
            }
        }

        private void FilterZone_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string zone)
            {
                _activeZone = zone;
                ApplyFilter();
            }
        }

        private void ApplyFilter()
        {
            var filtered = _activeZone switch
            {
                "Upper" => _freeTables.Where(t => t.Number <= 20).ToList(),
                "Lower" => _freeTables.Where(t => t.Number > 20 && t.Number <= 25).ToList(),
                "Outdoor" => _freeTables.Where(t => t.Number > 25).ToList(),
                _ => _freeTables
            };

            AvailableTablesControl.ItemsSource = filtered;
        }

        private void TableSelect_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is Table target)
            {
                SelectedTargetTable = target;
                SelectedTargetText.Text = $"طاولة {target.Number} ({target.ZoneShortName})";
                SelectedTargetText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
                ConfirmTransferBtn.IsEnabled = true;
            }
        }

        private void ConfirmTransfer_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedTargetTable == null) return;
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}

