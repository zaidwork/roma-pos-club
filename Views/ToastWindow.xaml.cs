using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace DoubleShoter.Views
{
    public partial class ToastWindow : Window
    {
        private readonly bool _isSuccess;
        private bool _isClosing = false;
        private double _targetX = 0;

        public ToastWindow(string message, string title, bool isSuccess)
        {
            InitializeComponent();
            _isSuccess = isSuccess;

            TitleText.Text = title;
            MessageText.Text = message;

            // Set colors dynamically based on static resource brushes
            this.Loaded += (s, e) =>
            {
                var successBrush = Application.Current.Resources["SuccessBrush"] as System.Windows.Media.Brush;
                var alertBrush = Application.Current.Resources["AlertBrush"] as System.Windows.Media.Brush;

                if (isSuccess)
                {
                    StatusBorder.Background = successBrush;
                    StatusIcon.Kind = MaterialDesignThemes.Wpf.PackIconKind.CheckCircle;
                    StatusIcon.Foreground = successBrush;
                    ProgressBarRect.Fill = successBrush;
                }
                else
                {
                    StatusBorder.Background = alertBrush;
                    StatusIcon.Kind = MaterialDesignThemes.Wpf.PackIconKind.CloseCircle;
                    StatusIcon.Foreground = alertBrush;
                    ProgressBarRect.Fill = alertBrush;
                }

                StartSlideIn();
            };
        }

        private void StartSlideIn()
        {
            double screenWidth = SystemParameters.WorkArea.Width;
            _targetX = screenWidth - 340; // 320 width + 20 margin

            // Position initially off-screen right
            this.Left = screenWidth;

            // Slide in animation
            var slideIn = new DoubleAnimation
            {
                From = screenWidth,
                To = _targetX,
                Duration = TimeSpan.FromSeconds(0.35),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            this.BeginAnimation(Window.LeftProperty, slideIn);

            // Progress bar decay animation
            var progressAnim = new DoubleAnimation
            {
                From = 310,
                To = 0,
                Duration = TimeSpan.FromSeconds(3.5)
            };
            progressAnim.Completed += (s, ev) => Dismiss();
            ProgressBarRect.BeginAnimation(WidthProperty, progressAnim);
        }

        public void AnimateToY(double targetX, double targetY)
        {
            if (_isClosing) return;

            _targetX = targetX;

            // Animate moving vertically
            var moveY = new DoubleAnimation
            {
                To = targetY,
                Duration = TimeSpan.FromSeconds(0.4),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            this.BeginAnimation(Window.TopProperty, moveY);
        }

        private void Dismiss_Click(object sender, RoutedEventArgs e)
        {
            Dismiss();
        }

        public void Dismiss()
        {
            if (_isClosing) return;
            _isClosing = true;

            double screenWidth = SystemParameters.WorkArea.Width;

            // Slide out to the right
            var slideOut = new DoubleAnimation
            {
                To = screenWidth,
                Duration = TimeSpan.FromSeconds(0.25),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            slideOut.Completed += (s, e) => this.Close();
            this.BeginAnimation(Window.LeftProperty, slideOut);
        }
    }
}
