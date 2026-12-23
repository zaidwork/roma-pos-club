using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DoubleShoter.Helpers;
using DoubleShoter.ViewModels;

namespace DoubleShoter.Views
{
    public partial class LoginView : UserControl
    {
        public LoginView()
        {
            InitializeComponent();
            this.Loaded += LoginView_Loaded;
            this.PreviewKeyDown += LoginView_PreviewKeyDown;
            this.PreviewTextInput += LoginView_PreviewTextInput;
        }

        private void LoginView_Loaded(object sender, RoutedEventArgs e)
        {
            this.Focusable = true;
            this.Focus();
            Keyboard.Focus(this);
        }

        private void LoginView_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (DataContext is not LoginViewModel vm) return;

            if (e.Key == Key.Back)
            {
                vm.BackspaceCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Delete || e.Key == Key.Escape)
            {
                vm.ClearCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter || e.Key == Key.Return)
            {
                vm.SubmitCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        private void LoginView_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (DataContext is not LoginViewModel vm) return;
            if (string.IsNullOrEmpty(e.Text)) return;

            // Support all Arabic-Indic digits (٠-٩), Numpad, and Standard digits (0-9)
            string normalized = NumberParser.NormalizeDigits(e.Text);
            foreach (char c in normalized)
            {
                if (char.IsDigit(c))
                {
                    vm.AppendNumberCommand.Execute(c.ToString());
                    e.Handled = true;
                }
                else if (c == '.' || c == ',')
                {
                    vm.AppendDecimalCommand.Execute(null);
                    e.Handled = true;
                }
            }
        }
    }
}
