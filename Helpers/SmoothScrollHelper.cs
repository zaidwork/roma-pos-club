using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DoubleShoter.Helpers
{
    public static class SmoothScrollHelper
    {
        public static readonly DependencyProperty SmoothScrollProperty =
            DependencyProperty.RegisterAttached(
                "SmoothScroll",
                typeof(bool),
                typeof(SmoothScrollHelper),
                new FrameworkPropertyMetadata(false, OnSmoothScrollChanged));

        public static bool GetSmoothScroll(DependencyObject obj) => (bool)obj.GetValue(SmoothScrollProperty);
        public static void SetSmoothScroll(DependencyObject obj, bool value) => obj.SetValue(SmoothScrollProperty, value);

        private static void OnSmoothScrollChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is UIElement element)
            {
                element.PreviewMouseWheel -= Element_PreviewMouseWheel;
                if ((bool)e.NewValue)
                {
                    element.PreviewMouseWheel += Element_PreviewMouseWheel;
                }
            }
        }

        private static void Element_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not DependencyObject d) return;

            ScrollViewer? scrollViewer = sender as ScrollViewer ?? FindVisualChild<ScrollViewer>(d);
            if (scrollViewer == null) return;

            // If horizontal scroll is enabled and vertical is disabled: translate wheel to smooth horizontal scroll
            if (scrollViewer.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled &&
                scrollViewer.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled)
            {
                double delta = e.Delta;
                double newOffset = scrollViewer.HorizontalOffset - (delta * 0.75);
                if (newOffset < 0) newOffset = 0;
                if (newOffset > scrollViewer.ScrollableWidth) newOffset = scrollViewer.ScrollableWidth;

                scrollViewer.ScrollToHorizontalOffset(newOffset);
                e.Handled = true;
            }
            else if (scrollViewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
            {
                // Smooth vertical scroll with proportional offset
                double delta = e.Delta;
                double newOffset = scrollViewer.VerticalOffset - (delta * 0.6);
                if (newOffset < 0) newOffset = 0;
                if (newOffset > scrollViewer.ScrollableHeight) newOffset = scrollViewer.ScrollableHeight;

                scrollViewer.ScrollToVerticalOffset(newOffset);
                e.Handled = true;
            }
        }

        public static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typedChild) return typedChild;
                var childOfChild = FindVisualChild<T>(child);
                if (childOfChild != null) return childOfChild;
            }
            return null;
        }
    }
}
