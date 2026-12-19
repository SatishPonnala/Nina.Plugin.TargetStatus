using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>
    /// NINA shows a plugin's page under a tab it calls "Settings" and offers no way to name it. The tab is shared by all
    /// plugins, so it is renamed only while this plugin's page is loaded, and then put back. When NINA has no such tab
    /// (another version's layout), nothing happens.
    /// </summary>
    internal sealed class PageTabTitle {
        public const string Title = "Target Preview";
        private const string NinaTabName = "SettingsTab"; // x:Name in NINA's PluginsView.xaml

        private TabItem tab;
        private object original;

        public void Apply(DependencyObject page) {
            if (tab != null) { return; }
            tab = Find(page);
            if (tab == null) { return; }
            original = tab.Header;
            tab.SetCurrentValue(HeaderedContentControl.HeaderProperty, Title); // keeps NINA's translation binding
        }

        public void Restore() {
            if (tab == null) { return; }
            if (tab.GetBindingExpression(HeaderedContentControl.HeaderProperty) is { } binding) {
                binding.UpdateTarget(); // the language may have changed meanwhile
            } else {
                tab.SetCurrentValue(HeaderedContentControl.HeaderProperty, original);
            }
            tab = null;
            original = null;
        }

        private static TabItem Find(DependencyObject page) {
            for (var parent = VisualTreeHelper.GetParent(page); parent != null; parent = VisualTreeHelper.GetParent(parent)) {
                if (parent is UserControl control && control.FindName(NinaTabName) is TabItem found) { return found; }
            }
            return null;
        }
    }
}
