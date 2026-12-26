using NINA.Astrometry;
using Nina.Plugin.TargetStatus.Altitudes;
using Nina.Plugin.TargetStatus.NightPlanning;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace Nina.Plugin.TargetStatus.Tests {

    /// <summary>
    /// The plugin reaches Target Scheduler's own moon avoidance and twilight rules by reflection. These tests bind to the
    /// Target Scheduler installed on this PC, when the test runtime can load it (a TS built for NINA 3.3 needs the .NET 10
    /// run), and call its methods through the stand-ins. Where there is no such TS there is nothing to check, and they pass.
    /// <para>The numbers themselves aren't checked: NINA's astronomy needs data NINA sets up when it starts, so outside NINA
    /// it returns NaN, and TS's rules run on it.</para>
    /// </summary>
    public class TsFilterRulesTests {
        private static readonly ObserverSite Site = new(31.5, -99.4, 600);
        private static readonly DateTime Night = new(2026, 12, 20, 23, 0, 0);
        private readonly ITestOutputHelper output;

        public TsFilterRulesTests(ITestOutputHelper output) { this.output = output; }

        private static Assembly InstalledTargetScheduler() {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NINA", "Plugins", "3.0.0", "Target Scheduler");
            var dll = Directory.Exists(folder) ? Directory.GetFiles(folder, "NINA.Plugin.TargetScheduler-*.dll").FirstOrDefault() : null;
            if (dll == null) { return null; }
            // Only a TS built for this runtime or an older one can be loaded.
            var runtime = AssemblyName.GetAssemblyName(dll);
            var ts = Assembly.LoadFrom(dll);
            var needs = ts.GetReferencedAssemblies().FirstOrDefault(a => a.Name == "System.Runtime")?.Version?.Major ?? 0;
            return needs > Environment.Version.Major ? null : ts;
        }

        private static SkyTarget Target(double ra, double dec) => new("T", "P", ra, dec) { CatalogRaHours = ra, CatalogDecDegrees = dec, EpochCode = (int)Epoch.J2000 };

        [Fact]
        public void BindsToTargetSchedulersMoonAvoidanceAndTwilight_AndCallsThemThroughTheStandIns() {
            if (InstalledTargetScheduler() is not { } ts) { return; }
            var rules = TsFilterRules.TryCreate(Site, ts);
            Assert.NotNull(rules);
            Assert.StartsWith("Target Scheduler 5.", rules.Source);

            var plan = new FilterPlan("L", "L") { MoonAvoidance = true, MoonSeparation = 60, MoonWidth = 7, MoonRelaxScale = 1, MoonRelaxMaxAltitude = 5, MoonDownEnabled = true };
            Assert.NotNull(rules.Moon(Night, Target(5.6, -5.4), plan));
            // TS's twilight check runs too, but outside NINA its sun times are NaN, so it may refuse (and the night falls back).
            rules.DarkEnough(Night, plan with { Twilight = TwilightLevel.Civil, MinutesOffset = 10 });
        }

        /// <summary>
        /// Other Target Scheduler builds, as paths in TARGETSCHEDULER_DLLS (separated by ';'), e.g. TS 5.9 for NINA 3.2, whose
        /// moon avoidance is <c>IsRejected</c> rather than <c>Evaluate</c>. Each loads on its own, beside NINA's assemblies.
        /// </summary>
        [Fact]
        public void BindsToOtherTargetSchedulerBuilds_GivenInTheEnvironment() {
            var dlls = (Environment.GetEnvironmentVariable("TARGETSCHEDULER_DLLS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
            foreach (var dll in dlls) {
                // The same build loaded twice in one process confuses the stand-ins' proxy types; NINA loads one TS.
                var identity = AssemblyName.GetAssemblyName(dll).FullName;
                if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.FullName == identity)) { continue; }
                var folder = Path.GetDirectoryName(Path.GetFullPath(dll));
                var context = new System.Runtime.Loader.AssemblyLoadContext($"ts-{Path.GetFileName(dll)}", isCollectible: false);
                context.Resolving += (c, name) => File.Exists(Path.Combine(folder, name.Name + ".dll")) ? c.LoadFromAssemblyPath(Path.Combine(folder, name.Name + ".dll")) : null;
                var ts = context.LoadFromAssemblyPath(Path.GetFullPath(dll));
                if (ts.GetReferencedAssemblies().FirstOrDefault(a => a.Name == "System.Runtime")?.Version?.Major > Environment.Version.Major) { continue; }
                var rules = TsFilterRules.TryCreate(Site, ts);
                Assert.NotNull(rules);
                output.WriteLine($"{dll}: {rules.Source}");
                var plan = new FilterPlan("L", "L") { MoonAvoidance = true, MoonSeparation = 60, MoonWidth = 7 };
                // The call reaches TS; its astronomy may need NINA's native libraries, which a NINA 3.3 install doesn't have for .NET 8.
                var verdict = rules.Moon(Night, Target(5.6, -5.4), plan);
                output.WriteLine(verdict == null ? "   moon: TS couldn't work it out here (see NINA's log)"
                                                 : $"   moon: rejected {verdict.Rejected}, needed {verdict.Needed?.ToString() ?? "(not given)"}");
            }
        }

        [Fact]
        public void AWholeNight_OfEighteenTargetsWithFourFilters_TakesLittleTime() {
            if (InstalledTargetScheduler() is not { } ts) { return; }
            var filters = new[] { "L", "R", "Ha", "OIII" }.Select((f, i) => new FilterPlan(f, f) {
                Label = f, MoonAvoidance = true, MoonSeparation = 30 + 20 * i, MoonWidth = 7, Twilight = (TwilightLevel)(i % 2),
            }).ToList();
            var targets = Enumerable.Range(0, 18).Select(i => Target(i * 24.0 / 18, 10 + i * 3) with { Name = $"T{i}", MinAltitude = 20, Filters = filters }).ToList();
            var rules = new CountingRules(TsFilterRules.TryCreate(Site, ts));
            var evening = Night.Date;
            var twilight = new NightTwilight(new DarkPeriod(evening.AddHours(17.5), evening.AddHours(31)), new DarkPeriod(evening.AddHours(18), evening.AddHours(30.5)),
                                             new DarkPeriod(evening.AddHours(18.5), evening.AddHours(30)));
            var watch = Stopwatch.StartNew();
            var sky = AltitudeSkyCalculator.Compute(evening, targets, Site, twilight, null, null, (_, _) => new SkyPosition(12, 0), _ => -30,
                (t, _) => (t - evening).TotalHours * 1.0027379 % 24, rules);
            watch.Stop();
            output.WriteLine($"{watch.ElapsedMilliseconds} ms for {targets.Count} targets × {filters.Count} filters, {rules.MoonCalls} moon calls");
            Assert.StartsWith("Target Scheduler", sky.RulesSource);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.ElapsedMilliseconds} ms");
            Assert.All(sky.Targets, t => Assert.Equal(4, t.Filters.Count));
        }

        private sealed class CountingRules : IFilterRules {
            private readonly IFilterRules inner;
            public int MoonCalls;
            public CountingRules(IFilterRules inner) { this.inner = inner; }
            public string Source => inner.Source;
            public bool? DarkEnough(DateTime time, FilterPlan plan) => inner.DarkEnough(time, plan);
            public MoonVerdict Moon(DateTime time, SkyTarget target, FilterPlan plan) { MoonCalls++; return inner.Moon(time, target, plan); }
        }
    }
}
