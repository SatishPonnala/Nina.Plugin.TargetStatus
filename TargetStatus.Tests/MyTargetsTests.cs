using NINA.Astrometry;
using NINA.Core.Enum;
using NINA.Equipment.Equipment.MyTelescope;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.ViewModel;
using Nina.Plugin.TargetStatus.Altitudes;
using Nina.Plugin.TargetStatus.MyTargets;
using Nina.Plugin.TargetStatus.NightPlanning;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Series;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    public class TargetInputTests {
        [Theory]
        [InlineData("22h 57m 26s · +62° 33′ 25″", 22.957222, 62.556944)]
        [InlineData("344.360000, 62.557000", 22.957333, 62.557)]
        [InlineData("Sexagesimal:  22 57 26.4, +62 33 25.2", 22.957333, 62.557)]
        [InlineData("22 57 26.4 +62 33 25.2", 22.957333, 62.557)]
        [InlineData("22 57 26.4 62 33 25.2", 22.957333, 62.557)]
        [InlineData("22:57:26.4 +62:33:25.2", 22.957333, 62.557)]
        [InlineData("22h57m26.4s +62d33m25.2s", 22.957333, 62.557)]
        [InlineData("RA: 22h 57m 26.4s Dec: +62° 33' 25.2\"", 22.957333, 62.557)]
        [InlineData("RA 344.36 Dec 62.557 (J2000)", 22.957333, 62.557)]
        [InlineData("RA 344.36 Dec 62.557 J2000", 22.957333, 62.557)]
        [InlineData("344.36° 62.557°", 22.957333, 62.557)]
        [InlineData("344.36 62.557", 22.957333, 62.557)]
        [InlineData("22h 57.44m, 62° 33.42′", 22.957333, 62.557)]
        [InlineData("22.957333h, 62.557", 22.957333, 62.557)]
        [InlineData("05 35 17.3 -05 23 28", 5.588139, -5.391111)]
        [InlineData("5h 35m 17.3s, −0° 23′ 28″", 5.588139, -0.391111)]   // minus sign, and −0°
        [InlineData("22 57 26,4, 62 33 25", 0, 0, false)]                   // a decimal comma
        [InlineData("0, 0", 0, 0)]
        [InlineData("359.9999, -90", 23.999993, -90)]
        public void Coordinates_AreRead(string text, double ra, double dec, bool valid = true) {
            var input = TargetInput.Parse(text);
            Assert.Equal(valid, input.Kind == InputKind.Coordinates);
            if (!valid) { return; }
            Assert.Equal(ra, input.RaHours, 5);
            Assert.Equal(dec, input.DecDegrees, 5);
        }

        [Theory]
        [InlineData("24 00 00, +10 00 00", "under 24 hours")]
        [InlineData("360, 10", "under 360")]
        [InlineData("22 60 00, +10 00 00", "minutes must be under 60")]
        [InlineData("22 10 00, +10 00 60", "Declination: seconds must be under 60")]
        [InlineData("100, 90.5", "between")]
        [InlineData("10 00 00, -90 00 01", "between")]
        [InlineData("-10, 20", "can't be negative")]
        [InlineData("22 57.5 26, +10 00 00", "only its last number")]
        [InlineData("344.36", "Give both")]
        [InlineData("22 57 26 62 33", "Put a comma")]
        [InlineData("22 57 26 1, 10", "too many numbers")]
        [InlineData("22h 57m 26s, 5h", "unexpected \"h\"")]
        [InlineData("22m 57s, 10", "unexpected \"m\"")]
        [InlineData("22 57 26, +62 33 25 JNOW", "J2000")]
        public void WrongCoordinates_SayWhatIsWrong(string text, string why) {
            var input = TargetInput.Parse(text);
            Assert.Equal(InputKind.Invalid, input.Kind);
            Assert.Contains(why, input.Message);
        }

        [Theory]
        [InlineData("Sh2-155 Cave Nebula")]
        [InlineData("Sh2-155")]
        [InlineData("M 31")]
        [InlineData("47 Tuc")]
        [InlineData("3C 345")]
        [InlineData("NGC 7380")]
        [InlineData("Decoy")]
        public void Names_AreNames(string text) {
            var input = TargetInput.Parse("  " + text + " ");
            Assert.Equal(InputKind.Name, input.Kind);
            Assert.Equal(text, input.Name);
        }

        [Fact]
        public void Empty_IsNeitherValidNorWrong_AndASmallNumberSaysItWasReadAsDegrees() {
            Assert.Equal(InputKind.Empty, TargetInput.Parse("  ").Kind);
            Assert.Contains("degrees", TargetInput.Parse("5.5, -5").Message);
            Assert.Null(TargetInput.Parse("344.36, 62.557").Message);
        }

        [Theory]
        [InlineData(22.957333, 62.557, "22h 57m 26.40s · +62° 33′ 25.2″")]
        [InlineData(5.588139, -0.391111, "05h 35m 17.30s · −00° 23′ 28.0″")]
        [InlineData(23.9999999, 9.9999999, "00h 00m 00.00s · +10° 00′ 00.0″")]
        public void Format_IsReadBack(double ra, double dec, string text) {
            Assert.Equal(text, TargetInput.Format(ra, dec));
            var back = TargetInput.Parse(text);
            Assert.Equal(dec, back.DecDegrees, 4);
            Assert.Equal(ra % 23.9999999, back.RaHours, 4);
        }
    }

    public class ObjectCatalogueTests {
        [Theory]
        [InlineData("SH 2-155", "sh2-155")]
        [InlineData("sh2 155", "sh2-155")]
        [InlineData("NGC 0281", "ngc281")]
        [InlineData("NGC-281", "ngc281")]
        [InlineData("M 3-35", "m3-35")]
        [InlineData("Cat’s Eye Nebula", "cat'seyenebula")]
        public void Key_IsTheSameForEverySpelling(string name, string key) => Assert.Equal(key, ObjectCatalogue.Key(name));

        /// <summary>Against the catalogue of the NINA on this PC; skipped quietly where there is none.</summary>
        [Theory]
        [InlineData("Sh2-155", "Sh2-155")]
        [InlineData("Sh2-155 Cave Nebula", "Sh2-155")]
        [InlineData("Cave Nebula", "Sh2-155")]
        [InlineData("sharpless 155", "Sh2-155")]
        [InlineData("C 9", "Sh2-155")]
        [InlineData("M 31 panel 2", "NGC224")]
        [InlineData("Messier 42", "NGC1976")]
        [InlineData("ngc7380 Wizard", "NGC7380")]
        [InlineData("California Nebula", "NGC1499")]
        [InlineData("ZZZ (002) NGC 1333 Embryo Nebula", "NGC1333")]
        [InlineData("Barnard 33", "B33")]
        [InlineData("Not A Real Thing", null)]
        [InlineData("NGC 99999", null)]
        public void Find_KnowsDesignationsAndNames(string text, string id) {
            if (!File.Exists(ObjectCatalogue.DefaultPath)) { return; }
            var answer = Shared.Find(text);
            Assert.Equal(id, answer.Object?.Id);
            Assert.Equal(id == null, answer.Problem != null);
        }
        private static readonly ObjectCatalogue Shared = new();

        [Fact]
        public void MissingCatalogue_Throws() => Assert.Throws<FileNotFoundException>(() => new ObjectCatalogue(@"C:\nowhere\NINA.sqlite").Find("M 31"));
    }

    public sealed class MyTargetStoreTests : IDisposable {
        private readonly string folder = Path.Combine(Path.GetTempPath(), $"my-targets-{Guid.NewGuid():N}");
        private string File1 => Path.Combine(folder, "MyTargets.json");

        [Fact]
        public void Targets_AreThereForTheNextSession_OncePerName() {
            var store = new MyTargetStore(File1);
            Assert.Empty(store.Load());
            Assert.True(store.Add(new MyTarget("Sh2-155", 22.957333, 62.557) { MinAltitude = 25 }));
            Assert.True(new MyTargetStore(File1).Add(new MyTarget("Bubble", 23.3, 61.2)));   // another NINA
            Assert.False(store.Add(new MyTarget(" sh2-155 ", 1, 1)));
            var list = new MyTargetStore(File1).Load();
            Assert.Equal(new[] { "Bubble", "Sh2-155" }, list.Select(t => t.Name));
            Assert.Equal((22.957333, 62.557, 25), (list[1].RaHours, list[1].DecDegrees, list[1].MinAltitude));
            store.Remove("BUBBLE");
            Assert.Equal("Sh2-155", Assert.Single(store.Load()).Name);
        }

        [Fact]
        public void UnreadableFile_IsKept_NotOverwritten() {
            Directory.CreateDirectory(folder);
            File.WriteAllText(File1, "{ broken");
            var store = new MyTargetStore(File1);
            Assert.Empty(store.Load());
            Assert.True(store.Add(new MyTarget("A", 1, 1)));
            Assert.Equal("{ broken", File.ReadAllText(Assert.Single(Directory.GetFiles(folder, "*unreadable*"))));
        }

        public void Dispose() { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    public sealed class MyTargetsViewModelTests : IDisposable {
        private readonly string folder = Path.Combine(Path.GetTempPath(), $"my-targets-{Guid.NewGuid():N}");
        private readonly Exchange exchange = new();
        private MyTargetStore Store => new(Path.Combine(folder, "MyTargets.json"));

        private sealed class Exchange : ITargetExchange {
            public ImportedTarget Framing = new("Framed", 5.5, -5.25);
            public (string Name, double Ra, double Dec)? Opened;
            public ImportedTarget FromFraming() => Framing;
            public ImportedTarget FromMount() => ImportedTarget.None("The mount isn't connected.");
            public Task<ImportedTarget> FromPlanetariumAsync() => Task.FromResult(new ImportedTarget(null, 1, 2));
            public double Rotation;
            public string Problem;
            public Task<string> OpenInFramingAsync(string name, double ra, double dec, double rotation = 0) { Opened = (name, ra, dec); Rotation = rotation; return Task.FromResult(Problem); }
        }

        private static CatalogueAnswer Find(string name) => name.StartsWith("Sh2-155") ? new(new CatalogueObject("Sh2-155", 22.95, 62.6, "BRTNB", "CEP"), null) : new(null, "unknown");
        private MyTargetsViewModel Vm() => new(Store, Find, exchange);

        [Fact]
        public async Task Coordinates_NeedAName_ToBeAdded_ButNotToBeFramed() {
            var vm = Vm();
            var changes = new List<(string, bool)>();
            vm.Changed += (n, added) => changes.Add((n, added));
            Assert.False(vm.IsValid || vm.CanAdd || vm.OpenCommand.CanExecute(null));
            vm.Input = "22 57 26.4, +62 33 25.2";
            Assert.True(vm.IsValid);
            Assert.Equal("22h 57m 26.40s · +62° 33′ 25.2″\n344.3600°, +62.5570°  (J2000)", vm.PositionText);
            Assert.Contains("name", vm.Missing);
            Assert.False(vm.AddCommand.CanExecute(null));
            await vm.OpenCommand.ExecuteAsync(null);
            Assert.Equal(344.36, exchange.Opened.Value.Ra * 15, 4);

            vm.Name = "Cave";
            vm.MinAltitude = "95";
            Assert.False(vm.CanAdd);
            vm.MinAltitude = "25";
            vm.AddCommand.Execute(null);
            Assert.Equal(("Cave", 25), (Store.Load().Single().Name, Store.Load().Single().MinAltitude));
            Assert.Equal(("Cave", true), changes.Single());
            Assert.Equal(("", ""), (vm.Input, vm.Name));
            Assert.Equal("Cave added.", vm.Message);

            vm.Input = "1, 2";
            vm.Name = "cave";
            Assert.Contains("already", vm.Missing);

            vm.RemoveCommand.Execute(vm.Targets.Single());      // its values come back, so it can be added again
            Assert.Empty(Store.Load());
            Assert.Equal(("Cave", false), changes.Last());
            Assert.Equal("Cave", vm.Name);
            Assert.True(vm.CanAdd);
        }

        [Fact]
        public async Task Names_AreLookedUp_AndSuggested_UnlessTheUserTypedOne() {
            var vm = Vm();
            vm.Input = "Sh2-155 Cave Nebula";
            await vm.Checking;
            Assert.True(vm.CanAdd);
            Assert.Equal("Sh2-155 Cave Nebula", vm.Name);
            Assert.Equal("Found in NINA's catalogue: Sh2-155, bright nebula in CEP.", vm.Message);
            vm.Name = "Mine";
            vm.Input = "Sh2-155";
            Assert.False(vm.CanAdd);                              // not with the old position while it looks
            await vm.Checking;
            Assert.Equal("Mine", vm.Name);
            vm.Input = "Nothing";
            await vm.Checking;
            Assert.False(vm.IsValid);
            Assert.True(vm.IsProblem);
            vm.Input = "25 00 00, 10 00 00";
            Assert.True(vm.IsProblem);
            Assert.Contains("24 hours", vm.Message);
        }

        [Fact]
        public async Task Imports_FillTheFields_OrSayWhyNot() {
            var vm = Vm();
            vm.Name = "Old";
            vm.FromFramingCommand.Execute(null);
            Assert.Equal("Framed", vm.Name);
            Assert.True(vm.CanAdd);
            vm.FromMountCommand.Execute(null);
            Assert.Equal("The mount isn't connected.", vm.Message);
            Assert.True(vm.IsProblem);
            await vm.FromPlanetariumCommand.ExecuteAsync(null);
            Assert.Equal("", vm.Name);
            Assert.Contains("name", vm.Missing);
        }

        [Fact]
        public async Task Added_TargetsAreCharted_Pinned_InTheirOwnColour_WithoutFilters() {
            var site = new ObserverSite(44.4, -76.4, 100);
            var evening = new DateTime(2026, 12, 19);
            SkyTarget Mine(MyTarget t) => new(t.Name, AltitudeSkyViewModel.MyProject, t.RaHours, t.DecDegrees) { IsMine = true, MinAltitude = t.MinAltitude };
            var vm = new AltitudeSkyViewModel(() => new AltitudeSource("Home", site, null, new[] { new SkyTarget("TS", "P", 5, 40) { MinAltitude = 30 } }.Concat(Store.Load().Select(Mine)).ToList()),
                new Nina.Plugin.TargetStatus.NightPlanning.TwilightCalculator((_, from, _) => (from.Date.AddHours(18), from.Date.AddHours(30))), null, (_, _) => new SkyPosition(12, 0), (_, _) => -30, () => evening.AddHours(20),
                (t, _) => 6 + (t - evening.AddDays(1)).TotalHours);
            var mine = Vm();
            vm.Use(mine);
            await vm.ComputeAsync();
            Assert.Single(vm.Rows);
            mine.Input = "105, 40";
            mine.Name = "Own";
            mine.AddCommand.Execute(null);
            await vm.ComputeAsync();
            var row = vm.Rows.Single(r => r.IsMine);
            Assert.True(row.IsPinned);
            Assert.False(row.HasFilters);
            Assert.True(row.Night.HasWindow);
            Assert.EndsWith("1 your own", vm.Summary);

            var dark = new ChartColors(OxyColors.White, OxyColors.Black, OxyColors.Gray, OxyColors.Orange);
            var bars = AltitudeSkyChart.BuildStrip(vm.Sky, vm.Rows, null, dark).Annotations.OfType<RectangleAnnotation>()
                .Where(r => r.MaximumY < 10 && r.MaximumY - r.MinimumY is > 0.5 and < 0.6).OrderBy(r => r.MinimumY).ToList();
            Assert.Equal(2, bars.Count);
            var own = AltitudeSkyChart.MineColor(dark);
            Assert.Equal(new[] { true, false }, bars.Select(b => b.Fill.R == own.R && b.Fill.G == own.G && b.Fill.B == own.B));
            var fill = AltitudeSkyChart.BuildMain(vm.Sky, vm.Rows, null, dark, false, 800, 300).Series.OfType<AreaSeries>().Single();
            Assert.Equal((own.R, own.G, own.B), (fill.Fill.R, fill.Fill.G, fill.Fill.B));

            mine.RemoveCommand.Execute(mine.Targets.Single());
            Assert.False(vm.HasPins);
            await vm.ComputeAsync();
            Assert.Single(vm.Rows);
        }

        [Fact]
        public async Task FromThePage_AnyTargetIsFramed_ButOnlyOwnOnesAreDeleted() {
            Store.Add(new MyTarget("Own", 7, 40));
            var evening = new DateTime(2026, 12, 19);
            var ts = new SkyTarget("TS", "P", 5, 40) { CatalogRaHours = 5, CatalogDecDegrees = 40, Rotation = 35 };
            var vm = new AltitudeSkyViewModel(() => new AltitudeSource("Home", new ObserverSite(44.4, -76.4, 100), null, new[] { ts }.Concat(Store.Load().Select(t => new SkyTarget(t.Name, AltitudeSkyViewModel.MyProject, t.RaHours, t.DecDegrees) { IsMine = true, CatalogRaHours = t.RaHours, CatalogDecDegrees = t.DecDegrees })).ToList()),
                new Nina.Plugin.TargetStatus.NightPlanning.TwilightCalculator((_, from, _) => (from.Date.AddHours(18), from.Date.AddHours(30))), null, (_, _) => new SkyPosition(12, 0), (_, _) => -30,
                () => evening.AddHours(20), (t, _) => 6 + (t - evening.AddDays(1)).TotalHours);
            vm.Use(Vm());
            await vm.ComputeAsync();
            Assert.Null(vm.Error);
            AltitudeRow Row(string name) => vm.Rows.Single(r => r.Name == name);

            await vm.OpenInFramingCommand.ExecuteAsync(null);           // nothing selected
            Assert.Null(exchange.Opened);
            vm.Toggle(Row("Own"));
            vm.Toggle(Row("TS"));
            await vm.OpenInFramingCommand.ExecuteAsync(null);           // the last one pinned
            Assert.Equal(("TS", 5, 40), (exchange.Opened.Value.Name, Math.Round(exchange.Opened.Value.Ra, 6), Math.Round(exchange.Opened.Value.Dec, 6)));
            Assert.Equal(35, exchange.Rotation);
            vm.Toggle(Row("TS"));
            exchange.Problem = "no Framing";
            await vm.OpenInFramingCommand.ExecuteAsync(null);
            Assert.Equal(("Own", 7), (exchange.Opened.Value.Name, Math.Round(exchange.Opened.Value.Ra, 6)));
            Assert.Equal("no Framing", vm.Error);

            vm.Delete(Row("TS"));
            Assert.Single(Store.Load());
            vm.Delete(Row("Own"));
            Assert.Empty(Store.Load());
            Assert.False(vm.HasPins);
            await vm.ComputeAsync();
            Assert.Equal("TS", vm.Rows.Single().Name);
            Assert.Equal("Own", vm.MyTargets.Name);                     // Add in the window brings it back
        }

        public void Dispose() { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    /// <summary>For tests that make WPF controls, each on a UI thread of its own: they take turns, as the test host died now and then while two ran at once. NINA has one UI thread.</summary>
    [CollectionDefinition("Windows", DisableParallelization = true)]
    public class WindowsCollection { }

    [Collection("Windows")]
    public class MyTargetsWindowTests {
        [Fact]
        public void Window_BelongsToItsPage_AndClosesWithIt() {
            Exception failure = null;
            var thread = new System.Threading.Thread(() => {
                try {
                    void Settle() => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    var page = new System.Windows.Controls.TextBlock();
                    var tabs = new System.Windows.Controls.TabControl { Items = { new System.Windows.Controls.TabItem { Content = page }, new System.Windows.Controls.TabItem() } };
                    var nina = new System.Windows.Window { Content = tabs, Left = -5000, Top = -5000, Width = 300, Height = 200, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual };
                    nina.Show();
                    Settle();
                    var vm = new MyTargetsViewModel(new MyTargetStore(Path.Combine(Path.GetTempPath(), $"my-targets-{Guid.NewGuid():N}.json")), _ => new(null, "unknown"), null);
                    var window = MyTargetsWindow.Open(vm, page);
                    vm.Input = "105, 40";
                    Settle();
                    Assert.True(window.IsVisible);
                    Assert.Same(nina, window.Owner);
                    Assert.Same(window, MyTargetsWindow.Open(vm, page));
                    tabs.SelectedIndex = 1;                             // as when NINA goes to Framing
                    Settle();
                    Assert.False(window.IsVisible);
                    Assert.Empty(nina.OwnedWindows);
                    tabs.SelectedIndex = 0;
                    Settle();
                    var again = MyTargetsWindow.Open(vm, page);
                    Assert.NotSame(window, again);
                    Assert.Equal("105, 40", vm.Input);
                    nina.Close();
                    Assert.False(again.IsVisible);
                } catch (Exception ex) { failure = ex; } finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(failure);
        }
    }

    /// <summary>The links to NINA, against this framework's NINA (3.2 and 3.3), with stand-ins for its services.</summary>
    public class NinaTargetExchangeTests {
        public class StandIn : DispatchProxy {
            public Dictionary<string, Func<object[], object>> Answers;
            protected override object Invoke(MethodInfo m, object[] args) => Answers.TryGetValue(m.Name, out var f) ? f(args) : m.ReturnType.IsValueType && m.ReturnType != typeof(void) ? Activator.CreateInstance(m.ReturnType) : null;
        }
        private static T Of<T>(params (string Name, Func<object[], object> Answer)[] answers) where T : class {
            var proxy = DispatchProxy.Create<T, StandIn>();
            ((StandIn)(object)proxy).Answers = answers.ToDictionary(a => a.Name, a => a.Answer);
            return proxy;
        }
        private static Coordinates J2000(double ra, double dec) => new(Angle.ByHours(ra), Angle.ByDegree(dec), Epoch.J2000);
        private static DeepSkyObject Dso(string name, double ra, double dec) => new(name, J2000(ra, dec), null);

        [Fact]
        public void Mount_IsReadOnlyWhileConnected() {
            var info = new TelescopeInfo { Connected = false };
            var exchange = new NinaTargetExchange(null, Of<ITelescopeMediator>(("GetInfo", _ => info)), null, null, null);
            Assert.Contains("isn't connected", exchange.FromMount().Problem);
            info.Connected = true;
            info.Coordinates = J2000(5.5, -5.25);
            Assert.Equal((5.5, -5.25), (Math.Round(exchange.FromMount().RaHours, 6), Math.Round(exchange.FromMount().DecDegrees, 6)));
        }

        [Fact]
        public void Framing_GivesItsTarget_OnceItHasOne() {
            var dso = Dso("", 0, 0);
            var exchange = new NinaTargetExchange(null, null, null, null, Of<IFramingAssistantVM>(("get_DSO", _ => dso)));
            Assert.Contains("no target", exchange.FromFraming().Problem);
            dso = Dso("M 42", 5.588, -5.39);
            Assert.Equal("M 42", exchange.FromFraming().Name);
            Assert.Equal(-5.39, exchange.FromFraming().DecDegrees, 6);
        }

        [Fact]
        public async Task Planetarium_GivesItsSelection_OrSaysWhyNot() {
            Func<object[], object> target = _ => Task.FromResult(Dso("NGC 7380", 22.78, 58.1));
            var exchange = new NinaTargetExchange(null, null, Of<IPlanetariumFactory>(("GetPlanetarium", _ => Of<IPlanetarium>(("get_Name", _ => "Stellarium"), ("GetTarget", a => target(a))))), null, null);
            Assert.Equal("NGC 7380", (await exchange.FromPlanetariumAsync()).Name);
            target = _ => throw new InvalidOperationException("boom");
            Assert.Equal("Couldn't get a target from Stellarium: boom", (await exchange.FromPlanetariumAsync()).Problem);
        }

        [Fact]
        public async Task OpenInFraming_ShowsTheTab_ThenSetsTheTarget() {
            var calls = new List<string>();
            var exchange = new NinaTargetExchange(Of<NINA.Profile.Interfaces.IProfileService>(), null, null,
                Of<IApplicationMediator>(("ChangeTab", a => { calls.Add($"{(ApplicationTab)a[0]}"); return null; })),
                Of<IFramingAssistantVM>(("SetCoordinates", a => { var d = (DeepSkyObject)a[0]; calls.Add($"{d.Name} {d.Coordinates.RADegrees:0.00} {d.Coordinates.Epoch} {d.RotationPositionAngle:0.0}"); return Task.FromResult(true); })));
            Assert.Null(await exchange.OpenInFramingAsync("Cave", 22.957333, 62.557, 35.5));
            Assert.Equal(new[] { "FRAMINGASSISTANT", "Cave 344.36 J2000 35.5" }, calls);
        }
    }
}
