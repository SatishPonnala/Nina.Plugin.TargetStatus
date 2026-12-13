using System.Windows;
using Nina.Plugin.TargetStatus.Dockables;

namespace Nina.Plugin.TargetStatus.Preview {

    public partial class App : Application {
        protected override void OnStartup(StartupEventArgs e) {
            Theme.All[0].Apply(Resources);
            // The plugin's real panel templates, exactly as NINA would load them.
            Resources.MergedDictionaries.Add(new TargetStatusTemplate());
            Resources.MergedDictionaries.Add(new SequenceStatusTemplate());
            base.OnStartup(e);
        }
    }
}
