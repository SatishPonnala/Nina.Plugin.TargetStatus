using System;
using System.Globalization;
using Nina.Plugin.TargetStatus.Sequence;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;

namespace Nina.Plugin.TargetStatus.Dockables {

    /// <summary>Tree depth → left margin.</summary>
    public sealed class DepthToIndentConverter : IValueConverter {
        public double Step { get; set; } = 14;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            new Thickness(value is int depth ? depth * Step : 0, 0, 0, 0);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    /// <summary>A TS container (the mini template's DataContext) → its row feed.</summary>
    public sealed class MiniFeedConverter : IValueConverter {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) {
            // The feed subscribes to the container's own change notifications; the rows update from those.
            return MiniFeeds.For(value)?.Tracker;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    /// <summary>
    /// Attached behaviour: when the bound value turns true, scroll the element into view.
    /// Lets the view model ask for "follow the running item" without knowing about the ScrollViewer.
    /// </summary>
    public static class SequenceStatusBehaviors {
        public static readonly DependencyProperty BringIntoViewWhenProperty = DependencyProperty.RegisterAttached(
            "BringIntoViewWhen", typeof(bool), typeof(SequenceStatusBehaviors),
            new PropertyMetadata(false, OnBringIntoViewWhenChanged));

        public static bool GetBringIntoViewWhen(DependencyObject d) => (bool)d.GetValue(BringIntoViewWhenProperty);
        public static void SetBringIntoViewWhen(DependencyObject d, bool value) => d.SetValue(BringIntoViewWhenProperty, value);

        private static void OnBringIntoViewWhenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) {
            if (d is not FrameworkElement element || e.NewValue is not true) { return; }
            // After layout, so a row that was just inserted or un-collapsed has a size.
            element.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
                try {
                    if (element.IsVisible) {
                        // Pad below so the next few items show too.
                        element.BringIntoView(new Rect(0, 0, element.ActualWidth, element.ActualHeight + 60));
                    }
                } catch { }
            }));
        }
    }
}
