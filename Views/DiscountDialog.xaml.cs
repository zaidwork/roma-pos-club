using System;
using System.Windows;
using System.Windows.Controls;

namespace DoubleShoter.Views
{
    public partial class DiscountDialog : Window
    {
        private readonly double _subtotal;
        public double DiscountAmount { get; private set; }

        public DiscountDialog(double subtotal, double currentDiscount = 0)
        {
            InitializeComponent();
            _subtotal = subtotal;

            // Initialize with current discount if available
            if (currentDiscount > 0 && subtotal > 0)
            {
                // Simple assumption: if it's a clean percentage relative to subtotal, guess it. Otherwise show as fixed
                double percent = Math.Round((currentDiscount / subtotal) * 100, 2);
                if (Math.Abs((subtotal * percent / 100) - currentDiscount) < 0.01)
                {
                    PercentRadio.IsChecked = true;
                    ValueInput.Text = percent.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                }
                else
                {
                    FixedRadio.IsChecked = true;
                    ValueInput.Text = currentDiscount.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            else if (currentDiscount > 0)
            {
                FixedRadio.IsChecked = true;
                ValueInput.Text = currentDiscount.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                ValueInput.Text = "0";
            }

            Recalculate();
            ValueInput.Focus();
            ValueInput.SelectAll();
        }

        private void Recalculate()
        {
            if (ValueInput == null || ResultText == null) return;

            string text = ValueInput.Text;
            if (DoubleShoter.Helpers.NumberParser.TryParseDouble(text, out double value) && value >= 0)
            {
                if (PercentRadio.IsChecked == true)
                {
                    // Cap percentage at 100%
                    if (value > 100) value = 100;
                    DiscountAmount = Math.Round(_subtotal * (value / 100.0), 2);
                }
                else
                {
                    // Cap fixed amount at subtotal
                    if (value > _subtotal) value = _subtotal;
                    DiscountAmount = Math.Round(value, 2);
                }

                ResultText.Text = $"{DiscountAmount:F2} ₪";
            }
            else
            {
                DiscountAmount = 0;
                ResultText.Text = "0.00 ₪";
            }
        }

        private void Radio_Checked(object sender, RoutedEventArgs e)
        {
            Recalculate();
        }

        private void ValueInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            Recalculate();
        }

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            Recalculate();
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
