using System.Windows.Controls;

namespace DoubleShoter.Views
{
    public partial class POSView : UserControl
    {
        public POSView()
        {
            InitializeComponent();
        }

        private void ListBox_RequestBringIntoView(object sender, System.Windows.RequestBringIntoViewEventArgs e)
        {
            e.Handled = true;
        }

        private void ScrollTablesLeft_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            TablesScrollViewer?.ScrollToHorizontalOffset(TablesScrollViewer.HorizontalOffset - 240);
        }

        private void ScrollTablesRight_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            TablesScrollViewer?.ScrollToHorizontalOffset(TablesScrollViewer.HorizontalOffset + 240);
        }
    }
}
