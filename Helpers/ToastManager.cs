using System;
using System.Collections.Generic;
using System.Windows;
using DoubleShoter.Views;

namespace DoubleShoter.Helpers
{
    public static class ToastManager
    {
        private static readonly List<ToastWindow> OpenToasts = new();
        private static readonly object LockObj = new();

        public static void ShowSuccess(string message, string title = "تمت العملية بنجاح")
        {
            if (Application.Current == null) return;
            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                SoundHelper.PlaySuccess();
                ShowToast(message, title, isSuccess: true);
            }));
        }

        public static void ShowError(string message, string title = "تم إلغاء العملية")
        {
            if (Application.Current == null) return;
            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                SoundHelper.PlayReject();
                ShowToast(message, title, isSuccess: false);
            }));
        }

        public static void ShowInfo(string message, string title = "إشعار")
        {
            if (Application.Current == null) return;
            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                ShowToast(message, title, isSuccess: true);
            }));
        }

        public static void ShowWarning(string message, string title = "تنبيه")
        {
            if (Application.Current == null) return;
            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                SoundHelper.PlayReject();
                ShowToast(message, title, isSuccess: false);
            }));
        }

        private static void ShowToast(string message, string title, bool isSuccess)
        {
            ToastWindow toast;
            double screenRight = SystemParameters.WorkArea.Left + SystemParameters.WorkArea.Width;
            double targetY;

            lock (LockObj)
            {
                // Cap simultaneous toasts to 4 so they never overflow off-screen
                while (OpenToasts.Count >= 4)
                {
                    var oldest = OpenToasts[0];
                    OpenToasts.RemoveAt(0);
                    try { oldest.Close(); } catch { }
                }

                toast = new ToastWindow(message, title, isSuccess);
                toast.Closed += (s, e) =>
                {
                    lock (LockObj)
                    {
                        OpenToasts.Remove(toast);
                    }
                    RearrangeToasts();
                };

                targetY = SystemParameters.WorkArea.Top + 30 + OpenToasts.Count * 90;
                toast.Top = targetY;
                toast.Left = screenRight;
                OpenToasts.Add(toast);
            }

            // Show outside lock to prevent UI message pump re-entrancy deadlocks
            toast.Show();
            RearrangeToasts();
        }

        private static void RearrangeToasts()
        {
            List<ToastWindow> snapshot;
            lock (LockObj)
            {
                snapshot = new List<ToastWindow>(OpenToasts);
            }

            double screenRight = SystemParameters.WorkArea.Left + SystemParameters.WorkArea.Width;
            double targetX = screenRight - 340;
            double startY = SystemParameters.WorkArea.Top + 30;

            for (int i = 0; i < snapshot.Count; i++)
            {
                snapshot[i].AnimateToY(targetX, startY + i * 90);
            }
        }
    }
}
