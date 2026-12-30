using Nina.Plugin.TargetStatus.Altitudes;
using Nina.Plugin.TargetStatus.MyTargets;
using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Sequence;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Nina.Plugin.TargetStatus.Preview {

    /// <summary>
    /// The plugin's real Options page (the Night Plan and Target Altitudes tabs) with a made-up night: <c>--night-plan</c>.
    /// <c>--tab n</c> opens a tab (0 Night Plan, 1 Target Altitudes, 2 Session Timeline), <c>--pin 2,5</c> pins those targets
    /// on the Target Altitudes tab, <c>--targets 40</c> fills that tab with that many, <c>--at 22:30</c> shows its pointer line there,
    /// <c>--drag -90</c> holds the last pinned target's peak dragged by that many minutes,
    /// <c>--my-targets "M 31"</c> opens the My targets window with that typed, or imports that file and shows the summary (the picture is then of that window),
    /// <c>--calendar</c> opens the moon calendar there (the picture is then of the calendar),
    /// and <c>--png file</c> saves a picture of the page and exits.
    /// </summary>
    public sealed class NightPlanPreviewWindow : Window {
        /// <summary>What the Options template binds to.</summary>
        public sealed record Page(NightPlanViewModel NightPlan, AltitudeSkyViewModel Altitudes);

        public NightPlanViewModel ViewModel { get; }
        public AltitudeSkyViewModel Altitudes { get; }

        public NightPlanPreviewWindow(int tab = 0, string pins = null, string png = null, int targets = 0, TimeSpan? at = null, int? drag = null, bool calendar = false, string myTargets = null) : this() {
            targetCount = targets;
            if (targets <= 0) { AddCategories(); }
            Loaded += async (_, _) => {
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
                if (Find<TabControl>(this) is { } tabs && tab > 0 && tab < tabs.Items.Count) { tabs.SelectedIndex = tab; }
                if (pins != null || png != null || calendar || myTargets != null) {
                    await Task.Delay(1500); // the altitudes are worked out in the background
                    foreach (var pin in (pins ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)) {
                        if (int.TryParse(pin, out int n) && n > 0 && n <= Altitudes.Rows.Count) { Altitudes.Toggle(Altitudes.Rows[n - 1]); }
                    }
                }
                if (at is { } time && Find<AltitudeSkyView>(this) is { } view) {
                    await Task.Delay(1500);
                    view.ShowTime(Altitudes.Evening + time + TimeSpan.FromDays(time.Hours < 12 ? 1 : 0));
                }
                if (drag is { } minutes && Altitudes.BeginPeakDrag(Altitudes.Pinned.LastOrDefault())) { Altitudes.MovePeak(TimeSpan.FromMinutes(minutes)); }
                var sky = calendar ? Find<AltitudeSkyView>(this) : null;
                sky?.OpenCalendar(sky.MoonButton);
                bool import = System.IO.File.Exists(myTargets);
                if (import) { exchange.File = myTargets; await Altitudes.ImportCommand.ExecuteAsync(null); }
                Window mine = import ? exchange.Summary : myTargets == null ? null : MyTargetsWindow.Open(Altitudes.MyTargets, Find<AltitudeSkyView>(this));
                if (mine != null && !import) { Altitudes.MyTargets.Input = myTargets; await Task.Delay(1500); }
                if (png != null) {
                    await Task.Delay(500);
                    var element = mine != null ? (FrameworkElement)mine.Content : sky != null ? (FrameworkElement)sky.CalendarPopup.Child : (FrameworkElement)((ScrollViewer)Content).Content;
                    var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)element.ActualWidth + 24, (int)element.ActualHeight + 24, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    var visual = new System.Windows.Media.DrawingVisual();
                    using (var dc = visual.RenderOpen()) {
                        dc.DrawRectangle(Background, null, new Rect(0, 0, element.ActualWidth + 24, element.ActualHeight + 24));
                        dc.DrawRectangle(new System.Windows.Media.VisualBrush(element), null, new Rect(12, 12, element.ActualWidth, element.ActualHeight));
                    }
                    bitmap.Render(visual);
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                    using (var file = System.IO.File.Create(png)) { encoder.Save(file); }
                    Application.Current.Shutdown();
                }
            };
        }

        private static T Find<T>(DependencyObject root) where T : DependencyObject {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++) {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is T found || (found = Find<T>(child)) != null) { return found; }
            }
            return null;
        }

        public NightPlanPreviewWindow() {
            Title = "Target Status - plugin page preview";
            Width = 1180;
            Height = 900;
            SetResourceReference(BackgroundProperty, "BackgroundBrush");
            ViewModel = new NightPlanViewModel(new SampleSource(), new TwilightCalculator(Sky), Profiles, moonCalculator: new MoonCalculator(MoonAltitude, MoonPhase),
                targetAltitude: new TargetAltitude(Positions, (t, longitude) => (5.5 + t.TimeOfDay.TotalHours + (t.Date - DateTime.Today).TotalDays * 24 * 0.0027379) % 24,
                    (t, _) => new SkyPosition((17.5 + MoonAge(t) * 24 / 27.32) % 24, -15)));
            // The sample's own targets, afresh each time. The catalogue is the real one, if NINA is installed.
            var folder = System.IO.Directory.CreateTempSubdirectory("target-status-preview-").FullName;
            var store = new MyTargetStore(System.IO.Path.Combine(folder, "MyTargets.json"));
            Closed += (_, _) => { try { System.IO.Directory.Delete(folder, true); } catch (System.IO.IOException) { } };
            store.Add(new MyTarget("Sh2-155 Cave Nebula", 22.957333, 62.557));
            store.Add(new MyTarget("NGC 1333 Embryo Nebula", 3.4877, 31.35));
            SkyTarget Mine(MyTarget t) => new(t.Name, AltitudeSkyViewModel.MyProject, t.RaHours, t.DecDegrees) { IsMine = true, MinAltitude = t.MinAltitude, UseCustomHorizon = true };
            Altitudes = new AltitudeSkyViewModel(() => new AltitudeSource("Gaps", new ObserverSite(31.5, -99.4, 600), az => az is > 60 and < 130 ? 22 : 8, Targets().Concat(store.Load().Select(Mine)).ToList()),
                new TwilightCalculator(Sky), new MoonCalculator(MoonAltitude, MoonPhase), (t, _) => new SkyPosition((17.5 + MoonAge(t) * 24 / 27.32) % 24, -15),
                (t, _) => SunAltitude(t), siderealTime: (t, longitude) => (5.5 + t.TimeOfDay.TotalHours + (t.Date - DateTime.Today).TotalDays * 24 * 0.0027379) % 24,
                filterRules: _ => new PreviewRules());
            Altitudes.Use(new MyTargetsViewModel(store, new ObjectCatalogue().Find, exchange));
            var page = new ContentControl { Content = new Page(ViewModel, Altitudes), ContentTemplate = (DataTemplate)Application.Current.FindResource("Target Status_Options") };
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(12), Content = page };
        }

        private void AddCategories() {
            // Two levels of categories, with something unticked and a closed one.
            var categories = Altitudes.Categories;
            string winter = categories.Add(TargetCategories.SchedulerId), nebulae = categories.Add(winter), later = categories.Add(TargetCategories.SchedulerId), ideas = categories.Add(null);
            categories.Rename(ideas, "Ideas");
            categories.Rename(winter, "Winter 2026");
            categories.Rename(nebulae, "Narrowband");
            categories.Rename(later, "Spring galaxies");
            SkyTarget Named(string name) => Targets().First(t => t.Name == name);
            categories.Move(new[] { Named("IC 434 Horsehead"), Named("M 42 Orion Nebula") }, winter);
            categories.Move(new[] { Named("NGC 2244 Rosette") }, nebulae);
            categories.Move(new[] { new SkyTarget("NGC 1333 Embryo Nebula", AltitudeSkyViewModel.MyProject, 0, 0) { IsMine = true } }, ideas);
            categories.Move(new[] { Named("M 51 Whirlpool"), Named("M 81 Bode's Galaxy") }, later);
            categories.Tick(new[] { Named("M 42 Orion Nebula") }, false);
            categories.Open(new[] { later }, false);
        }

        /// <summary>Roughly the real ones; the sky is a December night's.</summary>
        private static IReadOnlyDictionary<string, SkyPosition> Positions() => new Dictionary<string, SkyPosition> {
            ["NGC 7380"] = new(22.79, 58.1, 30), ["M 31 panel 2"] = new(0.71, 41.3, 30, 75), ["M 42"] = new(5.59, -5.4, 30), ["M 81"] = new(9.93, 69.1, 30),
        };

        /// <summary>Every target, as Target Scheduler would list them, a few switched off or with stricter rules.</summary>
        /// <summary>Stands in for Target Scheduler: darkness from the sun, moon avoidance as a plain separation from the moon.</summary>
        private sealed class PreviewRules : IFilterRules {
            public string Source => "Preview stand-in";
            public bool? DarkEnough(DateTime time, FilterPlan plan) => null;
            public MoonVerdict Moon(DateTime time, SkyTarget target, FilterPlan plan) {
                var moon = new SkyPosition((17.5 + MoonAge(time) * 24 / 27.32) % 24, -15);
                double R(double d) => d * Math.PI / 180;
                double cos = Math.Sin(R(target.DecDegrees)) * Math.Sin(R(moon.DecDegrees))
                           + Math.Cos(R(target.DecDegrees)) * Math.Cos(R(moon.DecDegrees)) * Math.Cos(R((target.RaHours - moon.RaHours) * 15));
                double separation = Math.Acos(Math.Clamp(cos, -1, 1)) * 180 / Math.PI;
                return new MoonVerdict(separation < plan.MoonSeparation, plan.MoonSeparation);
            }
        }

        private readonly SampleExchange exchange = new();
        private sealed class SampleExchange : ITargetExchange {
            public ImportedTarget FromFraming() => new("Framed", 5.5881, -5.3911);
            public ImportedTarget FromMount() => ImportedTarget.None("The mount isn't connected.");
            public Task<ImportedTarget> FromPlanetariumAsync() => Task.FromResult(new ImportedTarget("NGC 7380", 22.7833, 58.13));
            public string File;
            public ImportSummaryWindow Summary;
            public IReadOnlyList<string> PickFiles(bool lists = false) => File == null ? Array.Empty<string>() : new[] { File };
            public void Show(ImportSummary summary) { Summary = new ImportSummaryWindow(summary); Summary.Show(); }
            public string PickListToSave() => null;
            public void Tell(string message) { }
            public Task<string> OpenInFramingAsync(string name, double raHours, double decDegrees, double rotation = 0) => Task.FromResult("The preview has no Framing tab.");
        }

        private static FilterPlan[] Plans(params (string Filter, TwilightLevel Twilight, double Moon)[] plans) => plans.Select(p => new FilterPlan(p.Filter, p.Filter) {
            Label = p.Filter, Twilight = p.Twilight, MoonAvoidance = p.Moon > 0, MoonSeparation = p.Moon, MoonWidth = 7,
        }).ToArray();

        private int targetCount;
        /// <summary>The sample targets, repeated around the sky for a longer list.</summary>
        private IReadOnlyList<SkyTarget> Targets() => targetCount <= 0 ? SkyTargets : Enumerable.Range(0, targetCount).Select(i => {
            var t = SkyTargets[i % SkyTargets.Count];
            int copy = i / SkyTargets.Count;
            return copy == 0 ? t : t with { Name = $"{t.Name} {copy + 1}", RaHours = (t.RaHours + 1.7 * copy) % 24 };
        }).ToList();

        private static readonly IReadOnlyList<SkyTarget> SkyTargets = new[] {
            new SkyTarget("NGC 7380 Wizard Nebula", "Wizard nebula", 22.79, 58.1) { MinAltitude = 30,
                Filters = Plans(("Ha", TwilightLevel.Astronomical, 30), ("OIII", TwilightLevel.Nighttime, 70), ("SII", TwilightLevel.Astronomical, 30)) },
            new SkyTarget("M 31 panel 2", "Andromeda mosaic", 0.71, 41.3) { MinAltitude = 30, MaxAltitude = 75,
                Filters = Plans(("L", TwilightLevel.Nighttime, 140), ("R", TwilightLevel.Nighttime, 100), ("G", TwilightLevel.Nighttime, 100), ("B", TwilightLevel.Nighttime, 120)) },
            new SkyTarget("M 42 Orion Nebula", "Orion", 5.59, -5.4) { MinAltitude = 30, Twilight = TwilightLevel.Astronomical,
                Filters = Plans(("Ha", TwilightLevel.Nautical, 0), ("OIII", TwilightLevel.Astronomical, 90), ("SII", TwilightLevel.Nautical, 0)) },
            new SkyTarget("M 81 Bode's Galaxy", "Galaxies", 9.93, 69.1) { MinAltitude = 30, MeridianWindowMinutes = 120 },
            new SkyTarget("IC 434 Horsehead", "Orion", 5.68, -2.5) { MinAltitude = 30, UseCustomHorizon = true, HorizonOffset = 5 },
            new SkyTarget("NGC 1499 California", "Perseus", 4.05, 36.4) { MinAltitude = 30, MinimumMinutes = 60 },
            new SkyTarget("Sh2-240 Spaghetti", "Taurus", 5.65, 28.0) { MinAltitude = 30 },
            new SkyTarget("NGC 2264 Cone Nebula", "Monoceros", 6.68, 9.9) { MinAltitude = 30, Inactive = "target disabled" },
            new SkyTarget("IC 1396 Elephant's Trunk", "Cepheus", 21.65, 57.5) { MinAltitude = 30, Inactive = "project inactive" },
            new SkyTarget("M 51 Whirlpool", "Galaxies", 13.5, 47.2) { MinAltitude = 30 },
            new SkyTarget("NGC 2244 Rosette", "Monoceros", 6.53, 4.9) { MinAltitude = 30, Twilight = TwilightLevel.Nautical },
            new SkyTarget("M 8 Lagoon", "Summer", 18.06, -24.4) { MinAltitude = 30, Inactive = "project closed" },
            new SkyTarget("LBN 1089 Cloud in Antlia", "Low altitude", 10.5, -36) { MinAltitude = 10 },
        };

        /// <summary>The sun as the sample twilight has it: well down in the dark, and at each twilight's level in between.</summary>
        private static double SunAltitude(DateTime t) {
            var site = new ObserverSite(31.5, -99.4, 600);
            var evening = t.Hour < 12 ? t.Date.AddDays(-1) : t.Date;
            DarkPeriod Of(TwilightKind kind) { var (dusk, dawn) = Sky(kind, evening.AddHours(12), site); return new DarkPeriod(dusk.Value, dawn.Value); }
            bool In(DarkPeriod p) => t >= p.Dusk && t <= p.Dawn;
            return In(Of(TwilightKind.Astronomical)) ? -30 : In(Of(TwilightKind.Nautical)) ? -15 : In(Of(TwilightKind.Civil)) ? -9 : t.Hour is > 7 and < 17 ? 30 : -3;
        }

        /// <summary>Sample moon: three days after new today, crossing the meridian 50 minutes later every day.</summary>
        private static double MoonAge(DateTime t) => (t - DateTime.Today).TotalDays + 3;
        private static double MoonAltitude(DateTime t, ObserverSite site) =>
            12 + 55 * Math.Cos(2 * Math.PI * (t.TimeOfDay.TotalDays - 0.5 - MoonAge(t) / 29.53));
        private static (double, bool) MoonPhase(DateTime t, ObserverSite site) {
            double cycle = MoonAge(t) / 29.53 % 1;
            return ((1 - Math.Cos(2 * Math.PI * cycle)) / 2, cycle < 0.5);
        }

        private static IReadOnlyList<ProfileChoice> Profiles() => new[] {
            new ProfileChoice("home", "Gaps", true, () => new ObserverSite(31.5, -99.4, 600)),
            new ProfileChoice("full", "Fully booked, other site", false, () => new ObserverSite(50, 8, 100)),
            new ProfileChoice("off", "API off", false, () => new ObserverSite(31.5, -99.4, 600)),
        };

        /// <summary>Astronomical dusk 18:50 and dawn 05:55, today.</summary>
        private static (DateTime?, DateTime?) Sky(TwilightKind kind, DateTime from, ObserverSite site) {
            double early = kind switch { TwilightKind.Civil => 60, TwilightKind.Nautical => 30, _ => 0 };
            int drift = (from.Date - DateTime.Today).Days; // a minute a day
            return (from.Date.AddHours(18).AddMinutes(50 - early + drift), from.Date.AddDays(1).AddHours(5).AddMinutes(55 + early + drift));
        }

        private sealed class SampleSource : INightPlanSource {
            public async Task<NightPlanSourceResult> GetPlanAsync(string activeProfileId, string profileId, DateTime start, CancellationToken token) {
                await Task.Delay(700, token);
                if (profileId == "off") { throw new NightPlanException("Target Scheduler's API is off for the active profile. Turn it on in Target Scheduler: profile preferences → API Preferences (Target Scheduler 5.9.6 or later)."); }
                var entries = new List<ForecastEntry>();
                var at = start.Date.AddHours(18).AddMinutes(50);
                void Visit(string target, string project, params (string Filter, int Exposure, int Count)[] plan) {
                    var begin = at;
                    var list = new List<PlannedExposure>();
                    foreach (var p in plan) { list.Add(new PlannedExposure(p.Filter, p.Exposure, p.Count)); at = at.AddSeconds(p.Exposure * p.Count); }
                    entries.Add(new ForecastEntry(target, false, begin, at, null, target, project, list));
                }
                void Wait(int minutes) { entries.Add(new ForecastEntry("Wait", true, at, at.AddMinutes(minutes), null)); at = at.AddMinutes(minutes); }

                int day = (start.Date - DateTime.Today).Days;
                at = at.AddMinutes(day);
                bool gaps = profileId == "home";
                if (gaps && day % 7 == 4) { return new NightPlanSourceResult(entries, "Sample data", "5.11.0.0"); } // an empty night
                if (gaps) { Wait(35); }
                Visit("NGC 7380", "Wizard nebula", ("SII", 300, 10), ("Ha", 300, 10), ("OIII", 300, 10));
                if (gaps) { Wait(50 + 20 * Math.Abs(day % 3)); }
                Visit("M 31 panel 2", "Andromeda mosaic with a long name", ("L", 60, 45), ("R", 60, 15), ("G", 60, 15), ("B", 60, 15));
                Visit("M 42", "Orion", ("Ha", 300, 12), ("L", 10, 30));
                if (gaps) { Wait(25); }
                Visit("NGC 7380", "Wizard nebula", ("Ha", 600, 4));
                Visit("M 81", "Galaxies", ("L", 120, 30), ("Dualband", 300, gaps ? 4 : 53));
                // Made-up reasons for each wait and for the end, in TS's words.
                var checks = entries.Where(e => e.IsWait).Select(e => e.Start).Append(at).Select(t => new PlannerCheck(t, new[] {
                    new TargetReason("NGC 7380", "Wizard nebula", t.Hour is >= 21 and < 23 ? "moon avoidance" : "candidate later"),
                    new TargetReason("M 31 panel 2", "Andromeda mosaic", t < start.Date.AddHours(22) ? "not yet visible" : "max altitude"),
                    new TargetReason("M 42", "Orion", t.Hour is >= 18 and < 21 ? "not yet visible" : "complete"),
                    new TargetReason("M 81", "Galaxies", "not yet visible"), new TargetReason("M 45", "Pleiades", "complete"),
                })).ToList();
                return new NightPlanSourceResult(entries, "Sample data", "5.11.0.0") { Checks = checks };
            }
        }
    }
}
