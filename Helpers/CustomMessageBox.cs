global using MessageBox = DoubleShoter.Helpers.CustomMessageBox;

using System;
using System.Windows;
using DoubleShoter.Views;

namespace DoubleShoter.Helpers
{
    public static class CustomMessageBox
    {
        public static MessageBoxResult Show(
            string message, 
            string title = "تنبيه", 
            MessageBoxButton button = MessageBoxButton.OK, 
            MessageBoxImage icon = MessageBoxImage.Information,
            MessageBoxResult defaultResult = MessageBoxResult.None,
            MessageBoxOptions options = MessageBoxOptions.None)
        {
            MessageBoxResult result = MessageBoxResult.None;

            // Ensure execution on UI thread
            if (Application.Current != null)
            {
                Application.Current.Dispatcher.Invoke(() =>
                {
                    Window? owner = null;
                    foreach (Window win in Application.Current.Windows)
                    {
                        if (win.IsActive || win == Application.Current.MainWindow)
                        {
                            owner = win;
                            break;
                        }
                    }

                    var customMsgBox = new CustomMessageBoxWindow(message, title, button, icon);
                    if (owner != null && owner.IsVisible)
                    {
                        customMsgBox.Owner = owner;
                    }
                    
                    customMsgBox.ShowDialog();
                    result = customMsgBox.Result;
                });
            }

            return result;
        }

        public static MessageBoxResult Show(string message)
        {
            return Show(message, "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        public static MessageBoxResult Show(string message, string title)
        {
            return Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        public static MessageBoxResult Show(string message, string title, MessageBoxButton button)
        {
            return Show(message, title, button, MessageBoxImage.Information);
        }

        public static MessageBoxResult Show(string message, string title, MessageBoxButton button, MessageBoxImage icon)
        {
            return Show(message, title, button, icon, MessageBoxResult.None, MessageBoxOptions.None);
        }
    }
}
