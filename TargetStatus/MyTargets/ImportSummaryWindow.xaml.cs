using System.Linq;
using System.Windows;

namespace Nina.Plugin.TargetStatus.MyTargets {

    /// <summary>What an import added, skipped as duplicates and left out.</summary>
    public partial class ImportSummaryWindow : Window {
        /// <summary>Over the window in use: the page's, or My targets.</summary>
        public ImportSummaryWindow(ImportSummary summary) {
            InitializeComponent();
            DataContext = summary;
            var app = Application.Current;
            Owner = app?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w != this) ?? (app?.MainWindow is { IsVisible: true } main ? main : null);
            if (Owner == null) { WindowStartupLocation = WindowStartupLocation.CenterScreen; }
            Loaded += (_, _) => CloseButton.Focus();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
