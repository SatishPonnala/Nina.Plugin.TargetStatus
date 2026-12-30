using System.Windows;
using System.Windows.Input;

namespace Nina.Plugin.TargetStatus.MyTargets {

    /// <summary>
    /// Adds and lists the user's own targets. It belongs to the page it was opened from: it closes when that goes out of sight, as when
    /// going to Framing or to another tab. What was typed is kept by the view model for the next time.
    /// </summary>
    public partial class MyTargetsWindow : Window {
        private static MyTargetsWindow current;

        public MyTargetsWindow() {
            InitializeComponent();
            Loaded += (_, _) => { InputBox.Focus(); InputBox.SelectAll(); };
            Closed += (_, _) => { if (current == this) { current = null; } };
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        }

        /// <summary>Opens the window over the page, or brings the open one to the front.</summary>
        public static MyTargetsWindow Open(MyTargetsViewModel vm, FrameworkElement page) {
            if (current == null) {
                vm.Reload();
                var window = current = new MyTargetsWindow { DataContext = vm, Owner = GetWindow(page) };
                // Afterwards, not in the middle of NINA's change of tab.
                void PageVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) =>
                    window.Dispatcher.InvokeAsync(() => { if (!page.IsVisible && current == window) { window.Close(); } });
                page.IsVisibleChanged += PageVisibleChanged;
                window.Closed += (_, _) => page.IsVisibleChanged -= PageVisibleChanged;
                window.Show();
            }
            current.Activate();
            return current;
        }
    }
}
