using System;
using System.Windows;
using Nina.Plugin.TargetStatus.Dockables;

namespace Nina.Plugin.TargetStatus.Preview {

    public partial class App : Application {
        protected override void OnStartup(StartupEventArgs e) {
            Theme.All[0].Apply(Resources);
            // The plugin's real panel templates, exactly as NINA would load them.
            Resources.MergedDictionaries.Add(new TargetStatusTemplate());
            // --session: the Session Timeline simulator. Optional: --theme n, --scenario n, --at HH:mm, --png file (save a picture and exit).
            if (Array.IndexOf(e.Args, "--session") >= 0) {
                string Arg(string name) => Array.IndexOf(e.Args, name) is int i && i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null;
                int theme = int.TryParse(Arg("--theme"), out int t) ? t : 0;
                int scenario = int.TryParse(Arg("--scenario"), out int s) ? s : 0;
                TimeSpan? at = TimeSpan.TryParse(Arg("--at"), System.Globalization.CultureInfo.InvariantCulture, out var a) ? a : null;
                // --settings: the picture is of the Session Timeline settings tab instead.
                bool settings = Array.IndexOf(e.Args, "--settings") >= 0;
                // --zoom 22:00-00:30: the chart zoomed to that stretch.
                var span = Arg("--zoom")?.Split('-');
                (TimeSpan, TimeSpan)? zoom = span?.Length == 2 && TimeSpan.TryParse(span[0], System.Globalization.CultureInfo.InvariantCulture, out var z0)
                                             && TimeSpan.TryParse(span[1], System.Globalization.CultureInfo.InvariantCulture, out var z1) ? (z0, z1) : null;
                new SessionSimulatorWindow(theme, scenario, at, Arg("--png"), settings ? Arg("--png") : null, zoom,
                    TimeSpan.TryParse(Arg("--pointer"), System.Globalization.CultureInfo.InvariantCulture, out var pt) ? pt : null).Show();
                base.OnStartup(e);
                return;
            }
            // --night-plan: the plugin's Options page instead of the NINA-like window.
            if (Array.IndexOf(e.Args, "--night-plan") >= 0) {
                int ti = Array.IndexOf(e.Args, "--theme");
                if (ti >= 0 && ti + 1 < e.Args.Length && int.TryParse(e.Args[ti + 1], out int n)) { Theme.All[Math.Clamp(n, 0, Theme.All.Count - 1)].Apply(Resources); }
                // NINA's own input styles, so these controls look as they do in its Options page.
                foreach (var style in new[] { "ComboBox", "DatePicker", "TextBox" }) {
                    Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/NINA.WPF.Base;component/Resources/Styles/{style}.xaml") });
                }
                string Value(string name) => Array.IndexOf(e.Args, name) is int i && i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null;
                new NightPlanPreviewWindow(int.TryParse(Value("--tab"), out int tab) ? tab : 0, Value("--pin"), Value("--png"),
                    int.TryParse(Value("--targets"), out int count) ? count : 0,
                    TimeSpan.TryParse(Value("--at"), System.Globalization.CultureInfo.InvariantCulture, out var time) ? time : null,
                    int.TryParse(Value("--drag"), out int drag) ? drag : null, Array.IndexOf(e.Args, "--calendar") >= 0, Value("--my-targets")).Show();
            } else {
                new MainWindow().Show();
            }
            base.OnStartup(e);
        }
    }
}
