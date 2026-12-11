using System.Windows;
using Nina.Plugin.TargetStatus.Dockables;

namespace Nina.Plugin.TargetStatus.Preview {

    public partial class App : Application {
        protected override void OnStartup(StartupEventArgs e) {
            Theme.All[0].Apply(Resources);
            // The plugin's real panel template, exactly as NINA would load it.
            Resources.MergedDictionaries.Add(new TargetStatusTemplate());
            base.OnStartup(e);
        }
    }
}
