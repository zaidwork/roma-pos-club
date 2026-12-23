using System;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using DoubleShoter.Services;

namespace DoubleShoter.Views
{
    public partial class UpdatePromptDialog : Window
    {
        private readonly UpdateReleaseInfo _release;
        private CancellationTokenSource? _cts;
        private bool _isDownloading = false;

        public bool WasDismissedByUser { get; private set; } = false;

        public UpdatePromptDialog(string currentVersion, UpdateReleaseInfo release)
        {
            InitializeComponent();
            _release = release ?? throw new ArgumentNullException(nameof(release));

            NewVersionBadge.Text = $"v{release.Version}";
            VersionSummaryText.Text = $"النسخة الحالية v{currentVersion}  ←  الإصدار الجديد v{release.Version}";
            ReleaseNotesText.Text = string.IsNullOrWhiteSpace(release.ReleaseNotes)
                ? "تحديث رسمي جديد لنظام ROMA Cafe POS يتضمن تحسينات الأداء والأمان والمزايا الجديدة."
                : release.ReleaseNotes;
        }

        private void Window_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                try { DragMove(); } catch { }
            }
        }

        private async void InstallNow_Click(object sender, RoutedEventArgs e)
        {
            if (_isDownloading) return;

            _isDownloading = true;
            InstallNowBtn.IsEnabled = false;
            CloseHeaderBtn.IsEnabled = false;
            LaterBtnText.Text = "إلغاء التنزيل";
            ProgressPanel.Visibility = Visibility.Visible;
            DownloadProgressBar.Value = 0;
            ProgressStatusText.Text = $"⬇️ جاري تنزيل الإصدار v{_release.Version}...";

            _cts?.Dispose();
            _cts = new CancellationTokenSource();

            try
            {
                var progress = new Progress<double>(pct =>
                {
                    DownloadProgressBar.Value = Math.Round(pct, 1);
                    ProgressStatusText.Text = pct >= 99.5
                        ? "🔒 جاري التحقق من بصمة الأمان (SHA-256)..."
                        : $"⬇️ جاري تنزيل التحديث v{_release.Version}... ({pct:F0}%)";
                });

                string verifiedPath = await AutoUpdateService.Instance
                    .DownloadAndVerifyUpdateAsync(_release, progress, _cts.Token);

                ProgressStatusText.Text = "💾 تم التحقق بنجاح! جاري أخذ نسخة احتياطية وتشغيل المثبّت الآمن...";
                DownloadProgressBar.Value = 100;

                AutoUpdateService.Instance.BackupAndLaunchInstaller(verifiedPath, _release.Version);

                // Gracefully shut down so Inno Setup upgrades binaries and auto-relaunches
                Application.Current?.Shutdown();
            }
            catch (OperationCanceledException)
            {
                _isDownloading = false;
                InstallNowBtn.IsEnabled = true;
                CloseHeaderBtn.IsEnabled = true;
                LaterBtnText.Text = "لاحقاً";
                DownloadProgressBar.Value = 0;
                ProgressStatusText.Text = "تم إلغاء التنزيل. يمكنك الضغط على التحديث مجدداً في أي وقت.";
            }
            catch (Exception ex)
            {
                _isDownloading = false;
                InstallNowBtn.IsEnabled = true;
                CloseHeaderBtn.IsEnabled = true;
                LaterBtnText.Text = "لاحقاً";
                DownloadProgressBar.Value = 0;
                ProgressStatusText.Text = $"⚠️ تعذر إكمال التحديث: {ex.Message}";
                MessageBox.Show(
                    $"تعذر إكمال عملية التحديث التلقائي:\n{ex.Message}\n\nفواتيرك وبياناتك آمنة ولم تتأثر.",
                    "تعذر التحديث",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning,
                    MessageBoxResult.OK,
                    MessageBoxOptions.RightAlign | MessageBoxOptions.RtlReading);
            }
        }

        private void LaterOrCancel_Click(object sender, RoutedEventArgs e)
        {
            if (_isDownloading)
            {
                try { _cts?.Cancel(); } catch { }
                return;
            }

            WasDismissedByUser = true;
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            try
            {
                _cts?.Cancel();
                _cts?.Dispose();
                _cts = null;
            }
            catch { }
            base.OnClosed(e);
        }
    }
}
