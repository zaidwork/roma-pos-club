using System;
using System.Media;
using System.Windows;
using System.Windows.Input;
using MaterialDesignThemes.Wpf;

namespace DoubleShoter.Views
{
    public partial class CustomMessageBoxWindow : Window
    {
        public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;
        private MessageBoxImage _icon;

        public CustomMessageBoxWindow(string message, string title, MessageBoxButton button, MessageBoxImage icon)
        {
            InitializeComponent();
            _icon = icon;
            MessageTextBlock.Text = message;
            TitleTextBlock.Text = title;

            SetupIcon(icon);
            SetupButtons(button);
            PlaySound(icon);
        }

        private void SetupIcon(MessageBoxImage icon)
        {
            switch (icon)
            {
                case MessageBoxImage.Error:
                    IconPack.Kind = PackIconKind.AlertCircle;
                    break;
                case MessageBoxImage.Warning:
                    IconPack.Kind = PackIconKind.Alert;
                    break;
                case MessageBoxImage.Question:
                    IconPack.Kind = PackIconKind.HelpCircle;
                    break;
                case MessageBoxImage.Information:
                default:
                    IconPack.Kind = PackIconKind.CheckCircle;
                    break;
            }
        }

        private void SetupButtons(MessageBoxButton button)
        {
            BtnYes.Visibility = Visibility.Collapsed;
            BtnNo.Visibility = Visibility.Collapsed;
            BtnOK.Visibility = Visibility.Collapsed;
            BtnCancel.Visibility = Visibility.Collapsed;

            switch (button)
            {
                case MessageBoxButton.OK:
                    BtnOK.Visibility = Visibility.Visible;
                    break;
                case MessageBoxButton.OKCancel:
                    BtnOK.Visibility = Visibility.Visible;
                    BtnCancel.Visibility = Visibility.Visible;
                    break;
                case MessageBoxButton.YesNo:
                    BtnYes.Visibility = Visibility.Visible;
                    BtnNo.Visibility = Visibility.Visible;
                    break;
                case MessageBoxButton.YesNoCancel:
                    BtnYes.Visibility = Visibility.Visible;
                    BtnNo.Visibility = Visibility.Visible;
                    BtnCancel.Visibility = Visibility.Visible;
                    break;
            }
        }

        private void PlaySound(MessageBoxImage icon)
        {
            try
            {
                switch (icon)
                {
                    case MessageBoxImage.Error:
                    case MessageBoxImage.Warning:
                        DoubleShoter.Helpers.SoundHelper.PlayReject();
                        break;
                    case MessageBoxImage.Question:
                        DoubleShoter.Helpers.SoundHelper.PlayClick();
                        break;
                    case MessageBoxImage.Information:
                    default:
                        DoubleShoter.Helpers.SoundHelper.PlaySuccess();
                        break;
                }
            }
            catch
            {
                // Fallback
            }
        }

        private void TriggerNotification(bool approved)
        {
            try
            {
                if (approved)
                {
                    if (_icon == MessageBoxImage.Error || _icon == MessageBoxImage.Warning)
                    {
                        DoubleShoter.Helpers.ToastManager.ShowError(MessageTextBlock.Text, "تنبيه بالنظام");
                    }
                    else
                    {
                        DoubleShoter.Helpers.ToastManager.ShowSuccess(MessageTextBlock.Text, "تمت العملية بنجاح");
                    }
                }
                else
                {
                    DoubleShoter.Helpers.ToastManager.ShowError("تم إلغاء أو رفض الإجراء المطلوب.", "عملية ملغاة");
                }
            }
            catch
            {
                // Fallback if ToastManager fails
            }
        }

        private void BtnYes_Click(object sender, RoutedEventArgs e)
        {
            Result = MessageBoxResult.Yes;
            DialogResult = true;
            TriggerNotification(true);
            Close();
        }

        private void BtnNo_Click(object sender, RoutedEventArgs e)
        {
            Result = MessageBoxResult.No;
            DialogResult = false;
            TriggerNotification(false);
            Close();
        }

        private void BtnOK_Click(object sender, RoutedEventArgs e)
        {
            Result = MessageBoxResult.OK;
            DialogResult = true;
            TriggerNotification(true);
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            Result = MessageBoxResult.Cancel;
            DialogResult = false;
            TriggerNotification(false);
            Close();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Result = MessageBoxResult.Cancel;
            DialogResult = false;
            TriggerNotification(false);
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
