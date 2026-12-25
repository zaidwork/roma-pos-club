using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DoubleShoter.Views
{
    public partial class AdminView : UserControl
    {
        public AdminView()
        {
            InitializeComponent();
        }

        private void UserControl_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.NewSize.Width <= 0) return;
            bool isNarrow = e.NewSize.Width < 950;
            UpdateLayoutMode(isNarrow);
        }

        private void TabGrid_Loaded(object sender, RoutedEventArgs e)
        {
            double width = this.ActualWidth > 0 ? this.ActualWidth : 1200;
            bool isNarrow = width < 950;
            UpdateLayoutMode(isNarrow);
        }

        private void UpdateLayoutMode(bool isNarrow)
        {
            if (isNarrow)
            {
                // --- TAB 1: PRODUCTS ---
                if (ProductsTabGrid != null)
                {
                    ProductsTabGrid.MinWidth = 0;
                    ProductsCol1.Width = new GridLength(0);
                    ProductsRow0.Height = new GridLength(350);
                    ProductsRow1.Height = GridLength.Auto;

                    Grid.SetRow(ProductDetailsForm, 1);
                    Grid.SetColumn(ProductDetailsForm, 0);

                    ProductsListGrid.Margin = new Thickness(0, 0, 0, 15);
                    ProductDetailsForm.Margin = new Thickness(0, 15, 0, 0);
                    if (ProductsTabScrollViewer != null) ProductsTabScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                }

                // --- TAB 2: CATEGORIES ---
                if (CategoriesTabGrid != null)
                {
                    CategoriesTabGrid.MinWidth = 0;
                    CategoriesCol1.Width = new GridLength(0);
                    CategoriesRow0.Height = new GridLength(300);
                    CategoriesRow1.Height = GridLength.Auto;

                    Grid.SetRow(CategoryDetailsForm, 1);
                    Grid.SetColumn(CategoryDetailsForm, 0);

                    CategoriesListGrid.Margin = new Thickness(0, 0, 0, 15);
                    CategoryDetailsForm.Margin = new Thickness(0, 15, 0, 0);
                    CategoriesTabScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                }

                // --- TAB 3: INVENTORY ---
                if (InventoryTabGrid != null)
                {
                    InventoryTabGrid.MinWidth = 0;
                    InventoryCol1.Width = new GridLength(0);
                    InventoryRow0.Height = new GridLength(300);
                    InventoryRow1.Height = GridLength.Auto;

                    Grid.SetRow(InventoryDetailsForm, 1);
                    Grid.SetColumn(InventoryDetailsForm, 0);

                    IngredientsListGrid.Margin = new Thickness(0, 0, 0, 15);
                    InventoryDetailsForm.Margin = new Thickness(0, 15, 0, 0);
                    InventoryTabScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                }

                // --- TAB 4: TABLES ---
                if (TablesTabGrid != null)
                {
                    TablesTabGrid.MinWidth = 0;
                    TablesCol1.Width = new GridLength(0);
                    TablesRow0.Height = new GridLength(250);
                    TablesRow1.Height = GridLength.Auto;

                    Grid.SetRow(TablesDetailsForm, 1);
                    Grid.SetColumn(TablesDetailsForm, 0);

                    TablesListGrid.Margin = new Thickness(0, 0, 0, 15);
                    TablesDetailsForm.Margin = new Thickness(0, 15, 0, 0);
                    TablesTabScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                }

                // --- TAB 5: EXECUTIVE SETTINGS DASHBOARD (Narrow stacking) ---
                if (EmployeeAccountsInnerGrid != null)
                {
                    EmployeeAccountsInnerCol1.Width = new GridLength(0);
                    EmployeeAccountsInnerRow0.Height = GridLength.Auto;
                    EmployeeAccountsInnerRow1.Height = GridLength.Auto;

                    Grid.SetRow(EmployeeAccountsDetailsForm, 1);
                    Grid.SetColumn(EmployeeAccountsDetailsForm, 0);

                    EmployeeAccountsListDataGrid.Margin = new Thickness(0, 0, 0, 14);
                    EmployeeAccountsDetailsForm.Margin = new Thickness(0, 8, 0, 0);
                }

                if (SettingsMiddleRowGrid != null)
                {
                    SettingsMidCol0.Width = new GridLength(1, GridUnitType.Star);
                    SettingsMidSpacer.Width = new GridLength(0);
                    SettingsMidCol1.Width = new GridLength(0);
                    SettingsMidRow0.Height = GridLength.Auto;
                    SettingsMidRow1.Height = GridLength.Auto;

                    Grid.SetRow(SettingsToolsColumn, 1);
                    Grid.SetColumn(SettingsToolsColumn, 0);
                    SettingsToolsColumn.Margin = new Thickness(0, 14, 0, 0);
                }

                if (SettingsBottomRowGrid != null)
                {
                    SettingsBotCol0.Width = new GridLength(1, GridUnitType.Star);
                    SettingsBotSpacer1.Width = new GridLength(0);
                    SettingsBotCol1.Width = new GridLength(0);
                    SettingsBotSpacer2.Width = new GridLength(0);
                    SettingsBotCol2.Width = new GridLength(0);
                    SettingsBotRow0.Height = GridLength.Auto;
                    SettingsBotRow1.Height = GridLength.Auto;
                    SettingsBotRow2.Height = GridLength.Auto;

                    Grid.SetRow(SettingsCardAudio, 0);
                    Grid.SetColumn(SettingsCardAudio, 0);
                    Grid.SetRow(SettingsCardWeather, 1);
                    Grid.SetColumn(SettingsCardWeather, 0);
                    Grid.SetRow(SettingsCardBackup, 2);
                    Grid.SetColumn(SettingsCardBackup, 0);
                    SettingsCardWeather.Margin = new Thickness(0, 14, 0, 0);
                    SettingsCardBackup.Margin = new Thickness(0, 14, 0, 0);
                }
            }
            else
            {
                // --- TAB 1: PRODUCTS ---
                if (ProductsTabGrid != null)
                {
                    ProductsTabGrid.MinWidth = 850;
                    ProductsCol1.Width = new GridLength(380);
                    ProductsRow0.Height = new GridLength(1, GridUnitType.Star);
                    ProductsRow1.Height = new GridLength(0);

                    Grid.SetRow(ProductDetailsForm, 0);
                    Grid.SetColumn(ProductDetailsForm, 1);

                    ProductsListGrid.Margin = new Thickness(0, 0, 15, 0);
                    ProductDetailsForm.Margin = new Thickness(10, 0, 0, 0);
                    if (ProductsTabScrollViewer != null) ProductsTabScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                }

                // --- TAB 2: CATEGORIES ---
                if (CategoriesTabGrid != null)
                {
                    CategoriesTabGrid.MinWidth = 800;
                    CategoriesCol1.Width = new GridLength(350);
                    CategoriesRow0.Height = new GridLength(1, GridUnitType.Star);
                    CategoriesRow1.Height = new GridLength(0);

                    Grid.SetRow(CategoryDetailsForm, 0);
                    Grid.SetColumn(CategoryDetailsForm, 1);

                    CategoriesListGrid.Margin = new Thickness(0, 0, 15, 0);
                    CategoryDetailsForm.Margin = new Thickness(10, 0, 0, 0);
                    CategoriesTabScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                }

                // --- TAB 3: INVENTORY ---
                if (InventoryTabGrid != null)
                {
                    InventoryTabGrid.MinWidth = 800;
                    InventoryCol1.Width = new GridLength(350);
                    InventoryRow0.Height = new GridLength(1, GridUnitType.Star);
                    InventoryRow1.Height = new GridLength(0);

                    Grid.SetRow(InventoryDetailsForm, 0);
                    Grid.SetColumn(InventoryDetailsForm, 1);

                    IngredientsListGrid.Margin = new Thickness(0, 0, 15, 0);
                    InventoryDetailsForm.Margin = new Thickness(10, 0, 0, 0);
                    InventoryTabScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                }

                // --- TAB 4: TABLES ---
                if (TablesTabGrid != null)
                {
                    TablesTabGrid.MinWidth = 800;
                    TablesCol1.Width = new GridLength(380);
                    TablesRow0.Height = new GridLength(1, GridUnitType.Star);
                    TablesRow1.Height = new GridLength(0);

                    Grid.SetRow(TablesDetailsForm, 0);
                    Grid.SetColumn(TablesDetailsForm, 1);

                    TablesListGrid.Margin = new Thickness(0, 0, 15, 0);
                    TablesDetailsForm.Margin = new Thickness(10, 0, 0, 0);
                    TablesTabScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                }

                // --- TAB 5: EXECUTIVE SETTINGS DASHBOARD (Wide spacious 2-col layout) ---
                if (EmployeeAccountsInnerGrid != null)
                {
                    EmployeeAccountsInnerCol1.Width = new GridLength(350);
                    EmployeeAccountsInnerRow0.Height = GridLength.Auto;
                    EmployeeAccountsInnerRow1.Height = new GridLength(0);

                    Grid.SetRow(EmployeeAccountsDetailsForm, 0);
                    Grid.SetColumn(EmployeeAccountsDetailsForm, 1);

                    EmployeeAccountsListDataGrid.Margin = new Thickness(0, 0, 18, 0);
                    EmployeeAccountsDetailsForm.Margin = new Thickness(0);
                }

                if (SettingsMiddleRowGrid != null)
                {
                    SettingsMidCol0.Width = new GridLength(1.15, GridUnitType.Star);
                    SettingsMidSpacer.Width = new GridLength(16);
                    SettingsMidCol1.Width = new GridLength(0.85, GridUnitType.Star);
                    SettingsMidRow0.Height = GridLength.Auto;
                    SettingsMidRow1.Height = new GridLength(0);

                    Grid.SetRow(SettingsToolsColumn, 0);
                    Grid.SetColumn(SettingsToolsColumn, 2);
                    SettingsToolsColumn.Margin = new Thickness(0);
                }

                if (SettingsBottomRowGrid != null)
                {
                    SettingsBotCol0.Width = new GridLength(1, GridUnitType.Star);
                    SettingsBotSpacer1.Width = new GridLength(16);
                    SettingsBotCol1.Width = new GridLength(1, GridUnitType.Star);
                    SettingsBotSpacer2.Width = new GridLength(16);
                    SettingsBotCol2.Width = new GridLength(1, GridUnitType.Star);
                    SettingsBotRow0.Height = GridLength.Auto;
                    SettingsBotRow1.Height = new GridLength(0);
                    SettingsBotRow2.Height = new GridLength(0);

                    Grid.SetRow(SettingsCardAudio, 0);
                    Grid.SetColumn(SettingsCardAudio, 0);
                    Grid.SetRow(SettingsCardWeather, 0);
                    Grid.SetColumn(SettingsCardWeather, 2);
                    Grid.SetRow(SettingsCardBackup, 0);
                    Grid.SetColumn(SettingsCardBackup, 4);
                    SettingsCardWeather.Margin = new Thickness(0);
                    SettingsCardBackup.Margin = new Thickness(0);
                }
            }

            // Force layout re-measurement and update for all loaded DataGrids
            if (ProductsDataGrid != null)
            {
                ProductsDataGrid.InvalidateMeasure();
                ProductsDataGrid.UpdateLayout();
            }
            if (CategoriesDataGrid != null)
            {
                CategoriesDataGrid.InvalidateMeasure();
                CategoriesDataGrid.UpdateLayout();
            }
            if (InventoryDataGrid != null)
            {
                InventoryDataGrid.InvalidateMeasure();
                InventoryDataGrid.UpdateLayout();
            }
            if (EmployeeAccountsListDataGrid != null)
            {
                EmployeeAccountsListDataGrid.InvalidateMeasure();
                EmployeeAccountsListDataGrid.UpdateLayout();
            }
        }

        private void ProductsDataGrid_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (sender is DependencyObject dep)
            {
                var scrollViewer = FindVisualChild<ScrollViewer>(dep);
                if (scrollViewer != null)
                {
                    scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset - (e.Delta / 3.0));
                    e.Handled = true;
                }
            }
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typedChild) return typedChild;
                var found = FindVisualChild<T>(child);
                if (found != null) return found;
            }
            return null;
        }
    }
}
