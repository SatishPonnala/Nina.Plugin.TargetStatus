using System;
using System.Windows;
using Nina.Plugin.TargetStatus.Dockables;

namespace Nina.Plugin.TargetStatus.Preview {

    public partial class App : Application {
        protected override void OnStartup(StartupEventArgs e) {
            Theme.All[0].Apply(Resources);
            // The plugin's real panel templates, exactly as NINA would load them.
            Resources.MergedDictionaries.Add(new TargetStatusTemplate());
            Resources.MergedDictionaries.Add(new SequenceStatusTemplate());
            // --night-plan: the plugin's Options page instead of the NINA-like window.
            if (Array.IndexOf(e.Args, "--night-plan") >= 0) {
                int ti = Array.IndexOf(e.Args, "--theme");
                if (ti >= 0 && ti + 1 < e.Args.Length && int.TryParse(e.Args[ti + 1], out int n)) { Theme.All[Math.Clamp(n, 0, Theme.All.Count - 1)].Apply(Resources); }
                // NINA's own input styles, so these controls look as they do in its Options page.
                foreach (var style in new[] { "ComboBox", "DatePicker", "TextBox" }) {
                    Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/NINA.WPF.Base;component/Resources/Styles/{style}.xaml") });
                }
                new NightPlanPreviewWindow().Show();
            } else {
                new MainWindow().Show();
            }
            base.OnStartup(e);
        }
    }
}
