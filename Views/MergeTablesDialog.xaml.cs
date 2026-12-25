using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DoubleShoter.Models;

namespace DoubleShoter.Views
{
    public partial class MergeTablesDialog : Window
    {
        private readonly Table _sourceTable;
        private readonly List<Table> _occupiedTables;

        public Table? SelectedTargetTable { get; private set; }

        public MergeTablesDialog(Table sourceTable, IEnumerable<Table> allTables)
        {
            InitializeComponent();
            _sourceTable = sourceTable;
            HeaderTitleText.Text = $"دمج حساب طاولة {_sourceTable.Number}";

            // Only consider tables that are Occupied and not the source table itself, and not takeaway (number > 0)
            _occupiedTables = allTables
                .Where(t => t.Id != _sourceTable.Id && t.Number != _sourceTable.Number && t.Number > 0 && t.Status == "Occupied" && t.CurrentOrderId.HasValue)
                .OrderBy(t => t.Number)
                .ToList();

            OccupiedTablesControl.ItemsSource = _occupiedTables;
        }

        private void Window_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                try { DragMove(); } catch { }
            }
        }

        private void TableSelect_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is Table target)
            {
                SelectedTargetTable = target;
                SelectedTargetText.Text = $"طاولة {target.Number} ({target.ZoneShortName})";
                SelectedTargetText.Foreground = (System.Windows.Media.Brush)FindResource("PrimaryBrush");
                ConfirmMergeBtn.IsEnabled = true;
            }
        }

        private void ConfirmMerge_Click(object sender, RoutedEventArgs e)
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

