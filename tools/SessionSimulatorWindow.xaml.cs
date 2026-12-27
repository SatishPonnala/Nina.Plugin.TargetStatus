using Microsoft.Win32;
using Nina.Plugin.TargetStatus.Dockables;
using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Sequence;
using Nina.Plugin.TargetStatus.Session;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Nina.Plugin.TargetStatus.Preview {

    /// <summary>
    /// The plugin's real Session Timeline panel driven by a simulated night (<c>--session</c>): pick a scenario, move or play the
    /// clock, and act at "now". Everything goes through the plugin's own <see cref="SessionLog"/>, <see cref="SessionLayout"/> and
    /// <see cref="SessionChartView"/>, so what you see is what NINA would show.
    /// </summary>
    public partial class SessionSimulatorWindow : Window {
        private static readonly int[] Speeds = { 1, 30, 120, 600, 1800 };
        private static readonly (string Target, string Project)[] Targets = {
            ("M 42", "Orion"), ("NGC 7380", "Wizard nebula"), ("M 31 panel 2", "Andromeda mosaic"), ("M 81", "Galaxies"), ("IC 1805", "Heart nebula"),
        };
        private static readonly string[] Filters = { "Ha", "OIII", "SII", "L", "R", "G", "B", "Dualband" };
        private static readonly double[] Exposures = { 300, 180, 120, 60, 600, 30 };
        /// <summary>Moon ages to try, in days after new moon.</summary>
        private static readonly double[] MoonAges = { 3, 7.4, 11, 14.8, 19, 22.1, 26, 0.5 };

        private readonly Model model = new();
        private readonly DispatcherTimer player;
        private readonly DateTime night = DateTime.Today;
        private SessionSimulator sim;
        private SessionLog recorded;   // an opened file, shown instead of the simulation
        private Scenario lastScenario; // to go back to from an opened file
        private readonly Dictionary<(string, string), int> stackFrames = new();
        private DateTime now;
        private int speed = 2, target, filter, exposure, moonAge;
        private bool updatingSlider;
        /// <summary>The Session Timeline's settings, in memory: they pick which simulated sources show, and the humidity limit.</summary>
        private readonly ConditionsSettings conditions = ConditionsSettings.InMemory();
        private ConditionsMonitor conditionsMonitor;
        private ConditionsSample lastPowerBox, lastWeather;
        private Window settingsWindow;

        /// <param name="settingsPng">Save a picture of the settings tab (not the panel) to this file.</param>
        /// <param name="pointer">Show the pointer line at this time of day.</param>
        /// <param name="zoom">Zoom the chart to this stretch of the night (times of day), as the wheel or a box would.</param>
        public SessionSimulatorWindow(int theme = 0, int scenario = 0, TimeSpan? at = null, string png = null, string settingsPng = null,
                                      (TimeSpan From, TimeSpan To)? zoom = null, TimeSpan? pointer = null) {
            InitializeComponent();
            Panel.DataContext = model;
            model.Picked = OpenNight;
            model.BackToSimulation = () => ScenarioBox.SelectedItem = lastScenario ?? SessionSimulator.Scenarios[0];
            // In NINA a click shows the stack in the Imaging tab's image panel; here, in a window of its own.
            LiveStackImages.Opener = ShowStack;
            ThemeBox.ItemsSource = Theme.All;
            ThemeBox.SelectedIndex = Math.Clamp(theme, 0, Theme.All.Count - 1);
            player = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Advance(TimeSpan.FromSeconds(Speeds[speed] * 0.25)), Dispatcher);
            ClockSlider.Minimum = 0;
            ClockSlider.Maximum = 19 * 60; // 17:00 to 12:00 the next day, in minutes
            ShowChoices();
            ScenarioBox.ItemsSource = SessionSimulator.Scenarios;
            ScenarioBox.SelectedIndex = Math.Clamp(scenario, 0, SessionSimulator.Scenarios.Count - 1);
            if (at is TimeSpan t) { SetNow(night + (t < TimeSpan.FromHours(12) ? t + TimeSpan.FromDays(1) : t)); }
            model.Settings = conditions;
            conditions.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(new Action(Refresh));
            if (zoom is { } z) {
                DateTime Of(TimeSpan t) => night + (t < TimeSpan.FromHours(12) ? t + TimeSpan.FromDays(1) : t);
                ContentRendered += (_, _) => Panel.ZoomTo(Of(z.From), Of(z.To));
            }
            if (pointer is { } p) { ContentRendered += (_, _) => Panel.ShowPointer(night + (p < TimeSpan.FromHours(12) ? p + TimeSpan.FromDays(1) : p)); }
            if (png != null) {
                ContentRendered += (_, _) => Dispatcher.BeginInvoke(new Action(() => {
                    if (settingsPng == null) { SavePng(png); Application.Current.Shutdown(); return; }
                    Settings_Click(this, null);
                    settingsWindow.ContentRendered += (_, _) => Dispatcher.BeginInvoke(new Action(() => {
                        SavePng(png, (FrameworkElement)settingsWindow.Content, (Brush)settingsWindow.Background);
                        Application.Current.Shutdown();
                    }), DispatcherPriority.ApplicationIdle);
                }), DispatcherPriority.ApplicationIdle);
            }
        }

        #region Clock

        private DateTime SliderZero => night.AddHours(17);

        private void SetNow(DateTime t) {
            var min = SliderZero;
            var max = SliderZero.AddMinutes(ClockSlider.Maximum);
            now = t < min ? min : t > max ? max : t;
            updatingSlider = true;
            ClockSlider.Value = (now - SliderZero).TotalMinutes;
            updatingSlider = false;
            Refresh();
        }

        private void Advance(TimeSpan by) {
            SetNow(now + by);
            if (now >= SliderZero.AddMinutes(ClockSlider.Maximum)) { Pause(); }
        }

        private void ClockSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) {
            if (!updatingSlider) { SetNow(SliderZero.AddMinutes(e.NewValue)); }
        }

        private void Play_Click(object sender, RoutedEventArgs e) {
            if (player.IsEnabled) { Pause(); } else { player.Start(); PlayButton.Content = "⏸ Pause"; }
        }

        private void Pause() { player.Stop(); PlayButton.Content = "▶ Play"; }

        private void Speed_Click(object sender, RoutedEventArgs e) { speed = (speed + 1) % Speeds.Length; ShowChoices(); }
        private void Dusk_Click(object sender, RoutedEventArgs e) => SetNow(SessionSimulator.SampleTwilight(night).Astronomical.Dusk);
        private void Back15_Click(object sender, RoutedEventArgs e) => Advance(TimeSpan.FromMinutes(-15));
        private void Fwd15_Click(object sender, RoutedEventArgs e) => Advance(TimeSpan.FromMinutes(15));
        private void Fwd60_Click(object sender, RoutedEventArgs e) => Advance(TimeSpan.FromHours(1));

        #endregion

        /// <summary>Lays the night out as it stands at the simulated time, the way the panel does in NINA.</summary>
        private void Refresh() {
            ClockText.Text = $"{now:ddd d MMM  HH:mm:ss}";
            UnsafeButton.Content = sim?.IsUnsafe(now) == true ? "Safe again" : "Go unsafe";
            if (recorded != null) {
                // An opened night's own saved stacks, if NINA saved any.
                LiveStackImages.Current = new LiveStackImages(new SessionStore().Folder);
                model.Show(WithMoon(SessionLayout.Build(recorded, SessionSimulator.SampleTwilight(recorded.Night), now, live: false, SampleGoal)));
                RecorderText.Text = "Showing an opened file (twilight is the sample's, not your site's).";
                return;
            }
            if (sim == null) { return; }
            var log = sim.Replay(now);
            FeedStacks(log);
            FilterConditions(log);
            model.Show(WithMoon(SessionLayout.Build(log, sim.Script.Twilight, now, live: PastBox.IsChecked != true, SampleGoal)));
            RecorderText.Text = sim.Describe(now);
        }

        /// <summary>
        /// A made-up moon through the plugin's own <see cref="MoonCalculator"/> (there is no site here): it transits about
        /// 50 minutes later each day after new moon, highest at midnight when full.
        /// </summary>
        private SessionNight WithMoon(SessionNight n) {
            double age = MoonAges[moonAge];
            double Altitude(DateTime t, ObserverSite _) => 10 + 55 * Math.Cos(2 * Math.PI * ((t - n.Night).TotalDays - 0.5 - age / 29.53));
            (double, bool) Phase(DateTime t, ObserverSite _) => ((1 - Math.Cos(2 * Math.PI * age / 29.53)) / 2, age < 14.77);
            n.Moon = new MoonCalculator(Altitude, Phase).Night(n.From, n.To, new ObserverSite(45, 0, 0));
            return n;
        }

        /// <summary>Keeps the simulated sources the settings ask for, as the monitor would read them in NINA.</summary>
        private void FilterConditions(SessionLog log) {
            if (conditions.PowerBox == PowerBoxSource.Off) { log.Conditions.RemoveAll(c => c.Source == Session.Conditions.PowerBox); }
            if (!conditions.UseWeather) { log.Conditions.RemoveAll(c => c.Source == Session.Conditions.Weather); }
            // The simulated readings are thinned to the chosen interval.
            int every = Math.Max(1, conditions.PollSeconds / 60);
            log.Conditions.RemoveAll(c => (int)(c.Time - log.Night).TotalMinutes % every != 0);
            lastPowerBox = log.Conditions.LastOrDefault(c => c.Source == Session.Conditions.PowerBox);
            lastWeather = log.Conditions.LastOrDefault(c => c.Source == Session.Conditions.Weather);
        }

        /// <summary>The plugin's real Session Timeline settings tab, over in-memory settings and the simulated sources.</summary>
        private void Settings_Click(object sender, RoutedEventArgs e) {
            if (settingsWindow != null) { settingsWindow.Activate(); return; }
            conditionsMonitor ??= new ConditionsMonitor(conditions, s => new IConditionsSource[] {
                new SimulatedSource(Session.Conditions.Weather, () => s.UseWeather ? lastWeather : null, s.UseWeather ? "No reading yet: move the clock" : "Not read (turned off)"),
                new SimulatedSource(Session.Conditions.PowerBox, () => s.PowerBox == PowerBoxSource.Off ? null : lastPowerBox,
                                    s.PowerBox == PowerBoxSource.Off ? "Not read (set to off)" : "No reading yet: move the clock"),
            });
            var vm = new ConditionsOptionsVM(conditions, conditionsMonitor);
            settingsWindow = new Window {
                Title = "Plugins → Target Status → Session Timeline (simulated sources)", Width = 820, Height = 640, Owner = this,
                Background = (Brush)FindResource("BackgroundBrush"),
                Content = new ContentControl { Content = vm, ContentTemplate = (DataTemplate)FindResource("TargetStatus_ConditionsOptions") },
            };
            settingsWindow.Closed += (_, _) => { vm.Dispose(); settingsWindow = null; };
            settingsWindow.Show();
        }

        /// <summary>Stands in for the power box or weather device: the simulated reading at the clock's time.</summary>
        private sealed class SimulatedSource : IConditionsSource {
            private readonly Func<ConditionsSample> latest;
            private readonly string idle;
            public SimulatedSource(string name, Func<ConditionsSample> latest, string idle) { Name = name; this.latest = latest; this.idle = idle; }
            public string Name { get; }
            public string State => idle;
            public ConditionsReading Read() => latest() is { } c ? new ConditionsReading(c.Device, c.Humidity, c.Temperature, c.DewPoint) : null;
            public void Dispose() { }
        }

        /// <summary>A made-up Target Scheduler goal, as the panel reads from TS's database in NINA.</summary>
        private static string SampleGoal(string project, string target) =>
            target == null ? null : $"Goal: Ha {40 + target.Length % 7 * 5}/120 · OIII {12 + target.Length % 5 * 4}/120 · {25 + target.Length % 9 * 6}% done";

        /// <summary>
        /// Stands in for the Live Stack plugin: a stack per target and filter that grows with every frame, as its broadcasts would.
        /// </summary>
        private void FeedStacks(SessionLog log) {
            if (StackBox.IsChecked != true) { LiveStackImages.Current = null; return; }
            if (LiveStackImages.Current == null) { LiveStackImages.Current = new LiveStackImages(null); stackFrames.Clear(); }
            foreach (var g in log.Exposures.GroupBy(e => (e.Target, e.Filter))) {
                int count = g.Count();
                if (stackFrames.TryGetValue(g.Key, out var known) && known == count) { continue; }
                stackFrames[g.Key] = count;
                LiveStackImages.Current.Update(log.Night, g.Max(e => e.End), g.Key.Target, g.Key.Filter, $"{count}", FakeStack(g.Key.Target, g.Key.Filter, count));
            }
        }

        /// <summary>A star field with a nebula in the filter's colour, smoother the more frames it has.</summary>
        private static BitmapSource FakeStack(string target, string filter, int frames) {
            const int w = 480, h = 320;
            var rnd = new Random((target + filter).GetHashCode());
            var color = FilterColors.For(filter);
            var pixels = new byte[w * h * 4];
            double noise = 60.0 / Math.Sqrt(frames);
            double cx = w * (0.35 + rnd.NextDouble() * 0.3), cy = h * (0.35 + rnd.NextDouble() * 0.3), r = 60 + rnd.Next(60);
            var stars = Enumerable.Range(0, 260).Select(_ => (X: rnd.Next(w), Y: rnd.Next(h), B: 80 + rnd.Next(175))).ToList();
            var grain = new Random(frames);
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    double d = ((x - cx) * (x - cx) + (y - cy) * (y - cy) * 1.6) / (r * r);
                    double neb = 170 * Math.Exp(-d) * (0.75 + 0.25 * Math.Sin(x * 0.05 + y * 0.03));
                    double n = (grain.NextDouble() - 0.5) * noise;
                    int i = (y * w + x) * 4;
                    pixels[i] = Clamp(14 + n + neb * color.B / 255);
                    pixels[i + 1] = Clamp(14 + n + neb * color.G / 255);
                    pixels[i + 2] = Clamp(16 + n + neb * color.R / 255);
                    pixels[i + 3] = 255;
                }
            }
            foreach (var (sx, sy, b) in stars) {
                for (int dy = -1; dy <= 1; dy++) {
                    for (int dx = -1; dx <= 1; dx++) {
                        int x = sx + dx, y = sy + dy;
                        if (x < 0 || y < 0 || x >= w || y >= h) { continue; }
                        int i = (y * w + x) * 4;
                        byte v = (byte)(dx == 0 && dy == 0 ? b : b / 3);
                        pixels[i] = pixels[i + 1] = pixels[i + 2] = Math.Max(pixels[i], v);
                    }
                }
            }
            var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
            bitmap.Freeze();
            return bitmap;
            static byte Clamp(double v) => (byte)Math.Clamp(v, 0, 255);
        }

        private void ShowStack(StackPicture stack) {
            var window = new Window {
                Title = $"Live stack · {stack.Target} · {stack.Filter} · {stack.Frames} frames", Owner = this, Width = 760, Height = 540,
                Background = Brushes.Black, Content = new Image { Source = stack.Original ?? stack.Picture, Stretch = Stretch.Uniform },
            };
            window.Show();
        }

        private void Moon_Click(object sender, RoutedEventArgs e) { moonAge = (moonAge + 1) % MoonAges.Length; ShowChoices(); Refresh(); }

        private void ScenarioBox_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (ScenarioBox.SelectedItem is not Scenario s) { return; }
            recorded = null;
            lastScenario = s;
            LiveStackImages.Current = null; // a fresh night: fresh stacks
            FileText.Text = null;
            sim = new SessionSimulator(s.Build(night));
            ScenarioText.Text = s.Description;
            model.SetPast(false);
            SetNow(s.StartAt(night));
        }

        private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (ThemeBox.SelectedItem is Theme t) { t.Apply(Application.Current.Resources); }
        }

        private void Past_Changed(object sender, RoutedEventArgs e) => Refresh();

        #region Acting at now

        private void ShowChoices() {
            TargetButton.Content = Targets[target].Target;
            FilterButton.Content = Filters[filter];
            ExposureButton.Content = $"{Exposures[exposure]:0}s";
            SpeedButton.Content = $"×{Speeds[speed]}";
            MoonButton.Content = $"Moon: {MoonAges[moonAge]:0.#} days old ▸";
        }

        private void Target_Click(object sender, RoutedEventArgs e) { target = (target + 1) % Targets.Length; ShowChoices(); }
        private void Filter_Click(object sender, RoutedEventArgs e) { filter = (filter + 1) % Filters.Length; ShowChoices(); }
        private void Exposure_Click(object sender, RoutedEventArgs e) { exposure = (exposure + 1) % Exposures.Length; ShowChoices(); }

        private void Act(ActivityKind kind, string label, bool silence = false) => Act(new SimSegment { Kind = kind, Label = label, Silence = silence });

        private void Act(SimSegment segment) {
            if (sim == null || recorded != null) { return; }
            sim.Act(now, segment);
            Refresh();
        }

        private void Expose_Click(object sender, RoutedEventArgs e) => Act(new SimSegment {
            Kind = ActivityKind.Exposing, Label = "Exposing", Target = Targets[target].Target, Project = Targets[target].Project, Filter = Filters[filter],
            ExposureSeconds = Exposures[exposure], DitherEvery = Exposures[exposure] >= 120 ? 3 : 5,
        });
        private void Slew_Click(object sender, RoutedEventArgs e) => Act(ActivityKind.Slewing, "Slewing");
        private void Center_Click(object sender, RoutedEventArgs e) => Act(ActivityKind.Centering, "Plate solve and center");
        private void Focus_Click(object sender, RoutedEventArgs e) => Act(ActivityKind.Focusing, "Autofocus");
        private void Flip_Click(object sender, RoutedEventArgs e) => Act(ActivityKind.MeridianFlip, "Meridian flip");
        private void Guide_Click(object sender, RoutedEventArgs e) => Act(ActivityKind.Guiding, "Start Guiding");
        private void Wait_Click(object sender, RoutedEventArgs e) => Act(ActivityKind.Waiting, $"Target Scheduler waiting for {Targets[target].Target}");
        private void Flats_Click(object sender, RoutedEventArgs e) => Act(ActivityKind.Calibration, "Flat frames");
        private void Park_Click(object sender, RoutedEventArgs e) => Act(ActivityKind.Slewing, "Parking");
        private void Other_Click(object sender, RoutedEventArgs e) => Act(ActivityKind.Other, "External Script");
        private void Stop_Click(object sender, RoutedEventArgs e) => Act(ActivityKind.Stopped, "Sequence not running");
        private void Silence_Click(object sender, RoutedEventArgs e) => Act(ActivityKind.Other, "NINA not running", silence: true);

        private void Unsafe_Click(object sender, RoutedEventArgs e) {
            if (sim == null || recorded != null) { return; }
            bool on = !sim.IsUnsafe(now);
            sim.SetUnsafe(now, on);
            // As a sequence with a safety trigger would: wait until safe while unsafe.
            if (on) { sim.Act(now, new SimSegment { Kind = ActivityKind.Unsafe, Label = "Waiting until safe" }); }
            Refresh();
        }

        private void Replan_Click(object sender, RoutedEventArgs e) {
            if (sim == null || recorded != null) { return; }
            sim.Replan(now);
            Refresh();
        }

        #endregion

        #region Files

        private void Open_Click(object sender, RoutedEventArgs e) {
            var folder = new SessionStore().Folder;
            var dialog = new OpenFileDialog { Filter = "Session record (*.json)|*.json", InitialDirectory = Directory.Exists(folder) ? folder : null };
            if (dialog.ShowDialog(this) == true) { OpenFile(dialog.FileName); }
        }

        /// <summary>A night picked in the panel's "Nights" list (the plugin's real folder, read-only).</summary>
        private void OpenNight(DateTime night) => OpenFile(Path.Combine(new SessionStore().Folder, $"{night:yyyy-MM-dd}.json"));

        private void OpenFile(string path) {
            try {
                recorded = SessionStore.Deserialize(File.ReadAllText(path));
                FileText.Text = $"Opened {Path.GetFileName(path)}. \"Tonight\" in the panel (or a scenario) goes back to the simulation.";
                ScenarioBox.SelectedItem = null;
                Pause();
                model.SetPast(true);
                Refresh();
            } catch (Exception ex) {
                FileText.Text = $"Could not open it: {ex.Message}";
            }
        }

        private void SaveJson_Click(object sender, RoutedEventArgs e) {
            if (sim == null && recorded == null) { return; }
            var dialog = new SaveFileDialog { Filter = "Session record (*.json)|*.json", FileName = $"{night:yyyy-MM-dd}.json" };
            if (dialog.ShowDialog(this) != true) { return; }
            File.WriteAllText(dialog.FileName, SessionStore.Serialize(recorded ?? sim.Replay(now)));
            FileText.Text = $"Saved {dialog.FileName}";
        }

        private void SavePng_Click(object sender, RoutedEventArgs e) {
            var dialog = new SaveFileDialog { Filter = "PNG picture (*.png)|*.png", FileName = "session-timeline.png" };
            if (dialog.ShowDialog(this) == true) { SavePng(dialog.FileName); FileText.Text = $"Saved {dialog.FileName}"; }
        }

        /// <summary>A picture of the panel alone.</summary>
        private void SavePng(string path) => SavePng(path, PanelHost, Background);

        private static void SavePng(string path, FrameworkElement element, Brush Background) {
            var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) {
                dc.DrawRectangle(Background, null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                dc.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(path);
            encoder.Save(file);
        }

        #endregion

        protected override void OnClosed(EventArgs e) {
            player.Stop();
            conditionsMonitor?.Dispose();
            base.OnClosed(e);
        }

        /// <summary>Stands in for the panel's view model: the same bindings, fed by the simulator.</summary>
        private sealed class Model : ISessionChartModel {
            public SessionNight Night { get; private set; }
            // What the chart shows: the plugin's settings (in memory here), as the settings tab and the panel's buttons set them.
            private ConditionsSettings settings = ConditionsSettings.InMemory();
            public ConditionsSettings Settings {
                get => settings;
                set {
                    settings.PropertyChanged -= OnSettingsChanged;
                    settings = value;
                    settings.PropertyChanged += OnSettingsChanged;
                    Raise("");
                }
            }
            private void OnSettingsChanged(object sender, PropertyChangedEventArgs e) {
                if (ConditionsSettings.IsChartOnly(e.PropertyName) && e.PropertyName is not (nameof(ShowPlan) or nameof(ShowHfr) or nameof(ShowMoon) or nameof(ShowHumidity))) {
                    Raise(nameof(Settings));
                } else {
                    Raise(e.PropertyName);
                }
            }
            public bool ShowHumidity { get => settings.ShowHumidity; set => settings.ShowHumidity = value; }
            public bool ShowMoon { get => settings.ShowMoon; set => settings.ShowMoon = value; }
            public bool ShowPlan { get => settings.ShowPlan; set => settings.ShowPlan = value; }
            public bool ShowHfr { get => settings.ShowHfr; set => settings.ShowHfr = value; }
            public bool IsLive => Night?.IsLive ?? true;
            /// <summary>An opened night is showing: "Tonight" goes back to the simulation.</summary>
            public bool IsPast { get; private set; }
            public bool CanGoBack => false;
            public bool CanGoForward => IsPast;
            public Action BackToSimulation { get; set; }
            public ICommand PreviousCommand { get; } = new SimpleCommand(() => { });
            public ICommand NextCommand => TonightCommand;
            public ICommand TonightCommand => new SimpleCommand(() => { SetPast(false); BackToSimulation?.Invoke(); });
            public void SetPast(bool past) { IsPast = past; Raise(nameof(IsPast)); Raise(nameof(CanGoForward)); }
            public ICommand RefreshPlanCommand { get; } = new SimpleCommand(() => { });

            // The "Nights" list, as in NINA, over the plugin's real Sessions folder (read-only).
            private readonly SessionStore store = new();
            public Action<DateTime> Picked { get; set; }
            public bool HasNightList => true;
            public ObservableCollection<NightEntry> RecordedNights { get; } = new();
            public string FolderText => $"Saved in {store.Folder}";
            public string NightListStatus { get; private set; }
            public ICommand OpenFolderCommand => new SimpleCommand(() => {
                Directory.CreateDirectory(store.Folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{store.Folder}\"") { UseShellExecute = true });
            });
            private bool nightListOpen;
            public bool NightListOpen {
                get => nightListOpen;
                set {
                    nightListOpen = value;
                    Raise();
                    if (!value) { return; }
                    RecordedNights.Clear();
                    foreach (var n in store.Nights().OrderByDescending(n => n)) {
                        SessionLog log = null;
                        try { log = store.Load(n); } catch { }
                        RecordedNights.Add(NightEntry.Of(n, log, false));
                    }
                    NightListStatus = RecordedNights.Count == 0 ? "No nights recorded yet: they appear here after a night in NINA with the plugin" : null;
                    Raise(nameof(NightListStatus));
                }
            }
            public NightEntry PickedNight {
                get => null;
                set { if (value != null) { NightListOpen = false; Picked?.Invoke(value.Night); } }
            }

            public void Show(SessionNight night) {
                Night = night;
                Raise(nameof(Night));
                Raise(nameof(IsLive));
            }

            public void Rebuild() { }

            public event PropertyChangedEventHandler PropertyChanged;
            private void Raise([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
