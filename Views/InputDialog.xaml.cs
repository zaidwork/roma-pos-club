using System.Windows;

namespace DoubleShoter.Views
{
    public partial class InputDialog : Window
    {
        public string ResponseText => InputTextBox.Text;

        public InputDialog(string prompt, string defaultValue)
        {
            InitializeComponent();
            PromptLabel.Text = prompt;
            InputTextBox.Text = defaultValue;
            InputTextBox.Focus();
            InputTextBox.SelectAll();
        }

        public static string? Show(Window owner, string prompt, string defaultValue = "")
        {
            var dialog = new InputDialog(prompt, defaultValue)
            {
                Owner = owner
            };
            if (dialog.ShowDialog() == true)
            {
                return dialog.ResponseText;
            }
            return null;
        }

        private void Confirm_Click(object sender, RoutedEventArgs e)
        {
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
