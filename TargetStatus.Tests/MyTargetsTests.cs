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
            public ImportedTarget Framing = new("Framed", 5.123456789, -5.25) { Rotation = 35.5 };
            public (string Name, double Ra, double Dec)? Opened;
            public ImportedTarget FromFraming() => Framing;
            public ImportedTarget FromMount() => ImportedTarget.None("The mount isn't connected.");
            public Task<ImportedTarget> FromPlanetariumAsync() => Task.FromResult(new ImportedTarget(null, 1, 2));
            public double Rotation;
            public string Problem;
            public string[] Files = Array.Empty<string>();
            public IReadOnlyList<string> PickFiles(bool lists = false) => Files;
            public ImportSummary Summary;
            public void Show(ImportSummary summary) => Summary = summary;
            public string Save, Told;
            public string PickListToSave() => Save;
            public void Tell(string message) => Told = message;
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
            vm.Rotation = "361";
            Assert.Contains("rotation", vm.Missing);
            vm.Rotation = "360";
            Assert.Equal("Update target", vm.AddText);          // the same name replaces it
            Assert.Contains("already", vm.Hint);
            vm.AddCommand.Execute(null);
            Assert.Equal((2, 0), (Store.Load().Single().DecDegrees, Store.Load().Single().Rotation));
            Assert.Equal("cave updated.", vm.Message);
            Assert.Equal("Add target", vm.AddText);
            vm.Input = "22 57 26.4, +62 33 25.2";
            vm.Name = "Cave";
            vm.AddCommand.Execute(null);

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
            Assert.Equal("35.5", vm.Rotation);
            Assert.Equal("Taken from Framing, with its rotation.", vm.Message);
            Assert.True(vm.CanAdd);
            await vm.OpenCommand.ExecuteAsync(null);            // back to exactly the same frame
            Assert.Equal(("Framed", 5.123456789, -5.25), exchange.Opened);
            Assert.Equal(35.5, exchange.Rotation);
            vm.AddCommand.Execute(null);
            Assert.Equal("0", vm.Rotation);
            exchange.Rotation = 0;
            await vm.OpenTargetCommand.ExecuteAsync(vm.Targets.Single());   // and after it was saved
            Assert.Equal(("Framed", 5.123456789, -5.25), exchange.Opened);
            Assert.Equal(35.5, exchange.Rotation);
            Assert.EndsWith("rotation 35.5°", vm.Targets.Single().Details);
            vm.FromFramingCommand.Execute(null);
            vm.Input = "1, 2";                                  // somewhere else: not that frame's rotation
            Assert.Equal("0", vm.Rotation);
            vm.FromMountCommand.Execute(null);
            Assert.Equal("The mount isn't connected.", vm.Message);
            Assert.True(vm.IsProblem);
            await vm.FromPlanetariumCommand.ExecuteAsync(null);
            Assert.Equal("", vm.Name);
            Assert.Contains("name", vm.Missing);
        }

        private string Write(string name, string text) {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, text);
            return path;
        }

        private static string Json(string name, string coordinates, string rotation) =>
            $$"""{"$type":"NINA.Astrometry.InputTarget, NINA.Astrometry","TargetName":"{{name}}",{{rotation}},"InputCoordinates":{"$type":"NINA.Astrometry.InputCoordinates, NINA.Astrometry",{{coordinates}} } }""";

        [Fact]
        public async Task File_WithOneTarget_FillsTheFields() {
            var vm = Vm();
            await vm.FromFileCommand.ExecuteAsync(null);                   // cancelled
            Assert.Null(vm.Message);
            exchange.Files = new[] { Write("frame.json", $$"""{"$type":"NINA.Sequencer.Container.DeepSkyObjectContainer, NINA.Sequencer","Target":{{Json("M 42", "\"RAHours\":5,\"RAMinutes\":35,\"RASeconds\":17.3,\"NegativeDec\":true,\"DecDegrees\":-5,\"DecMinutes\":23,\"DecSeconds\":28.0", "\"PositionAngle\":35.5")}}}""") };
            await vm.FromFileCommand.ExecuteAsync(null);
            Assert.Equal(("M 42", "35.5", "05h 35m 17.30s · −05° 23′ 28.0″"), (vm.Name, vm.Rotation, vm.Input.Replace('-', '−')));
            Assert.Equal("Taken from frame.json, with its rotation.", vm.Message);
            Assert.Empty(Store.Load());
            Assert.True(vm.CanAdd);
        }

        [Fact]
        public async Task File_WithSeveralTargets_AddsThem() {
            string At(int hour, string rest = "\"DecDegrees\":0,\"DecMinutes\":30,\"NegativeDec\":true") => $"\"RAHours\":{hour},\"RAMinutes\":0,\"RASeconds\":0,{rest}";
            string nested = Json("Deep", At(3), "\"Rotation\":350.0");     // as older versions saved it
            for (int i = 0; i < 80; i++) { nested = $$"""{"Items":{"$values":[{{nested}}]} }"""; }
            var sequence = Write("Night.json", $$"""{"Items":[{{Json("A", At(1), "\"PositionAngle\":0.0")}},{{Json("A", At(1), "\"PositionAngle\":0.0")}},{{Json("A", At(2), "\"PositionAngle\":0.0")}},{{Json("Mine", At(4), "\"PositionAngle\":0.0")}},{{Json("Darks", "\"RAHours\":0", "\"PositionAngle\":0.0")}},{{nested}}]}""");
            var set = Write("Old.ninaTargetSet", """
                <?xml version="1.0" encoding="utf-8"?><ArrayOfCaptureSequenceList xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                <CaptureSequenceList TargetName="" RAHours="6" RAMinutes="30" RASeconds="0" NegativeDec="false" DecDegrees="5" DecMinutes="0" DecSeconds="36" PositionAngle="12.5"><CaptureSequence /></CaptureSequenceList>
                <CaptureSequenceList TargetName="South" RAHours="7" DecDegrees="0" DecMinutes="30" NegativeDec="false" Rotation="350"><Coordinates><RA>7.25</RA><Dec>-0.5</Dec><Epoch>J2000</Epoch></Coordinates></CaptureSequenceList>
                </ArrayOfCaptureSequenceList>
                """);
            Store.Add(new MyTarget("mine", 9, 9));
            var vm = Vm();
            var changes = new List<(string, bool)>();
            vm.Changed += (n, added) => changes.Add((n, added));
            exchange.Files = new[] { sequence, set, Write("notes.json", "hello") };
            await vm.FromFileCommand.ExecuteAsync(null);
            Assert.Equal(new[] { ("A", 1.0, -0.5, 0.0), ("A (2)", 2, -0.5, 0), ("Deep", 3, -0.5, 10), ("mine", 9, 9, 0), ("Old", 6.5, 5.01, 12.5), ("South", 7.25, -0.5, 10) },
                         Store.Load().Select(t => (t.Name, t.RaHours, Math.Round(t.DecDegrees, 6), t.Rotation)));
            Assert.Equal((null, true), changes.Single());
            Assert.Equal("5 targets added · 1 duplicate skipped · 1 left out.", vm.Message);
            Assert.Equal(new[] { "A", "A (2)", "Deep", "Old", "South" }, exchange.Summary.Added.OrderBy(n => n));
            Assert.Equal(new ImportNote("Mine", "already in My targets"), exchange.Summary.Listed.Single());
            Assert.Equal(new ImportNote("notes.json", "It isn't a target or sequence file saved by NINA, or an observing list of Stellarium's"), exchange.Summary.LeftOut.Single());
            Assert.True(vm.IsProblem);

            exchange.Files = new[] { Write("Empty.json", "{}") };
            await vm.FromFileCommand.ExecuteAsync(null);
            Assert.Equal("No targets added · 1 left out.", vm.Message);
            Assert.Equal(new ImportNote("Empty.json", "no target with a position in it"), exchange.Summary.LeftOut.Single());
            Assert.Single(changes);
            Assert.Throws<FormatException>(() => TargetFile.Read(Write("other.xml", "<a/>"), Find));
        }

        /// <summary>As Stellarium 24.4 exports it, with and without coordinates.</summary>
        private const string Stellarium = """
            {"defaultListOlud": "", "observingLists": {"{8f90a4b6-a9b0-46d6-b8c7-0285232e8537}": {"creation date": "2026-12-29 21:15:40", "description": "", "last edit": "2026-12-30 09:56:40", "name": "Autumn", "objects": [
              {"constellation": "Cep", "dec": "", "designation": "SH 2-155", "fov": 0, "isVisibleMarker": true, "jd": 0, "magnitude": "—", "name": "Cave Nebula", "nameI18n": "Cave Nebula", "objtype": "HII region", "ra": "", "type": "Nebula"},
              {"constellation": "Cam", "dec": "+53°09'37\"", "designation": "SH 2-207", "fov": 0.00027, "isVisibleMarker": true, "jd": 0, "magnitude": "—", "name": "", "nameI18n": "", "objtype": "HII region", "ra": "4h19m51.6s", "type": "Nebula"},
              {"dec": "-0°30'00\"", "designation": "South", "ra": "0h00m00.0s", "type": "Star"},
              {"dec": "+1°00'00\"", "designation": "Mars", "ra": "1h00m00.0s", "type": "Planet"},
              {"dec": "", "designation": "Nowhere", "ra": "", "type": "Nebula"}
            ], "sorting": ""}}, "shortName": "Observing list for Stellarium", "version": "2.1"}
            """;

        [Fact]
        public async Task StellariumList_IsImported_LookingUpWhatHasNoPosition() {
            exchange.Files = new[] { Write("observingList_Autumn.sol", Stellarium) };
            CatalogueAnswer Look(string name) => name == "SH 2-155" ? Find("Sh2-155") : Find(name);
            var vm = new MyTargetsViewModel(Store, Look, exchange);
            await vm.FromFileCommand.ExecuteAsync(null);
            Assert.Equal(new[] { ("SH 2-155", 22.95, 62.6), ("SH 2-207", 4.331, 53.16028), ("South", 0, -0.5) }, Store.Load().Select(t => (t.Name, Math.Round(t.RaHours, 5), Math.Round(t.DecDegrees, 5))));
            Assert.Equal(new[] { new ImportNote("Mars", "it moves across the sky, so it has no fixed position"), new ImportNote("Nowhere", "the list has no position for it, and it isn't in NINA's catalogue") }, exchange.Summary.LeftOut);

            await vm.FromFileCommand.ExecuteAsync(null);                // once more
            Assert.Equal("No targets added · 3 duplicates skipped · 2 left out", exchange.Summary.Text);
            Assert.Equal(3, Store.Load().Count);
        }

        [Fact]
        public void Import_FindsDuplicates_ByNameObjectAndPlace() {
            ImportedTarget T(string name, double ra, double dec, double rotation = 0) => new(name, ra, dec) { Rotation = rotation };
            var mine = new[] { T("Sh2-155 Cave Nebula", 22.95, 62.6), T("M 31 panel 1", 0.71, 41.3), T("Edge", 23.9999, 10) };
            var scheduled = new[] { T("Wizard", 22.79, 58.13), T("NGC7000", 20.98, 44.5) };
            var (added, listed) = TargetImport.Sort(new[] {
                T("sh2-155 cave nebula", 1, 1), T("SH 2-155", 22.97, 62.4), T("NGC 7380", 22.7901, 58.12), T("NGC 7000", 20.9, 44), T("Over", 0.0001, 10),
                T("M 31", 0.7123, 41.8), T("M 31 panel 2", 0.75, 41.9), T("M 31 panel 1", 5, 5), T("Sh2-155 far", 22.95, 65),
                T("New", 3, 3), T("new", 3, 3), T("Other", 3, 3.01), T("New", 3, 3, 90), T("New", 4, 3),
            }, mine, scheduled);
            Assert.Equal(new[] { "M 31", "M 31 panel 2", "Sh2-155 far", "New", "New (2)", "New (3)" }, added.Select(t => t.Name));
            Assert.Equal(new[] {
                "already in My targets", "already in My targets as Sh2-155 Cave Nebula", "already in Target Scheduler as Wizard", "already in Target Scheduler", "already in My targets as Edge",
                "already in My targets", "more than once in this import", "the same as New in this import",
            }, listed.Select(n => n.Why));
        }

        [Fact]
        public void StellariumList_IsWrittenAsStellariumDoes() {
            var path = Write("observingList_Autumn.sol", Stellarium);
            var targets = new[] {
                new ImportedTarget("Sh2-155 Cave Nebula", 22.95, 62.6), new ImportedTarget("Sh2-155 panel 2", 22.95, 62.6), new ImportedTarget("Sh2-155 wide", 22.95, 64), new ImportedTarget("M 31", 0.7123, 41.2688),
                new ImportedTarget("My \"dark\" spot é", 23.99999999, -0.5), new ImportedTarget("Marker one", 1, -89.99999999),
            };
            StellariumList.Write(path, targets, Find, new DateTime(2026, 12, 30, 20, 0, 5));
            var text = File.ReadAllText(path);
            Assert.Contains("+62°36'00.0\\\"", text);
            using var json = System.Text.Json.JsonDocument.Parse(text);
            Assert.Equal("2.1", json.RootElement.GetProperty("version").GetString());
            var list = json.RootElement.GetProperty("observingLists").EnumerateObject().Single();
            Assert.Equal("{8f90a4b6-a9b0-46d6-b8c7-0285232e8537}", list.Name);  // the file it replaces
            Assert.Equal(("Autumn", "2026-12-29 21:15:40", "2026-12-30 20:00:05"), (list.Value.GetProperty("name").GetString(), list.Value.GetProperty("creation date").GetString(), list.Value.GetProperty("last edit").GetString()));
            using var sample = System.Text.Json.JsonDocument.Parse(Stellarium);
            var expected = sample.RootElement.GetProperty("observingLists").EnumerateObject().Single().Value.GetProperty("objects")[0].EnumerateObject().Select(p => (p.Name, p.Value.ValueKind));
            var objects = list.Value.GetProperty("objects").EnumerateArray().ToList();
            Assert.Subset(objects[0].EnumerateObject().Select(p => (p.Name, p.Value.ValueKind)).ToHashSet(), expected.ToHashSet());
            string Of(int i, string property) => objects[i].GetProperty(property).GetString();
            Assert.Equal(new[] { "Sh2-155", "Sh2-155 panel 2 (marker)", "Sh2-155 wide (marker)", "M 31", "My \"dark\" spot é (marker)", "Marker one" }, objects.Select((_, i) => Of(i, "designation")));
            Assert.Equal(new[] { "Nebula", "CustomObject", "CustomObject", "Nebula", "CustomObject", "CustomObject" }, objects.Select((_, i) => Of(i, "type")));
            Assert.Equal(("Cep", "", "22h57m00.00s"), (Of(0, "constellation"), Of(3, "constellation"), Of(0, "ra")));
            Assert.Equal(("0h00m00.00s", "-00°30'00.0\"", "-90°00'00.0\""), (Of(4, "ra"), Of(4, "dec"), Of(5, "dec")));

            var back = TargetFile.Read(path, Find);
            Assert.Equal(targets.Select(t => t.Name), back.Select(t => t.Name));
            Assert.All(targets.Zip(back), p => Assert.Equal(p.First.DecDegrees, p.Second.DecDegrees, 0.0001));

            var other = Path.Combine(folder, "Plain.sol");              // a new file: a list of its own
            StellariumList.Write(other, targets, Find, DateTime.Now);
            using var fresh = System.Text.Json.JsonDocument.Parse(File.ReadAllText(other));
            var made = fresh.RootElement.GetProperty("observingLists").EnumerateObject().Single();
            Assert.True(Guid.TryParseExact(made.Name, "B", out _));
            Assert.Equal("Plain", made.Value.GetProperty("name").GetString());
        }

#if NET10_0_OR_GREATER // NINA 3.2's classes need its SOFA library, which the tests don't have
        /// <summary>What NINA itself writes, by its own classes.</summary>
        [Fact]
        public void File_AsTheAdvancedSequencerWritesIt_IsRead() {
            var target = new InputTarget(Angle.ByDegree(44), Angle.ByDegree(-76), null) {
                TargetName = "Cave", PositionAngle = 35.5, InputCoordinates = new InputCoordinates(new Coordinates(Angle.ByHours(22.957333), Angle.ByDegree(-0.557), Epoch.J2000)),
            };
            var read = TargetFile.Read(Write("t.json", Newtonsoft.Json.JsonConvert.SerializeObject(new { Target = target })), Find).Single();
            Assert.Equal(("Cave", 22.957333, -0.557, 35.5), (read.Name, Math.Round(read.RaHours, 6), Math.Round(read.DecDegrees, 6), read.Rotation));
        }

        /// <summary>South of the equator by less than a degree, where it loses the sign in one place.</summary>
        [Fact]
        public void File_AsTheSimpleSequencerWritesIt_IsRead() {
            Directory.CreateDirectory(folder);
            var list = new NINA.Equipment.Model.CaptureSequenceList { TargetName = "Cave", PositionAngle = 35.5, Coordinates = new Coordinates(Angle.ByHours(22.957333), Angle.ByDegree(-0.557), Epoch.J2000) };
            var path = Path.Combine(folder, "s.ninaTargetSet");
            NINA.Equipment.Model.CaptureSequenceList.SaveSequenceSet(new System.Collections.ObjectModel.Collection<NINA.Equipment.Model.CaptureSequenceList> { list }, path);
            var read = TargetFile.Read(path, Find).Single();
            Assert.Equal(("Cave", 22.957333, -0.557, 35.5), (read.Name, Math.Round(read.RaHours, 6), Math.Round(read.DecDegrees, 6), read.Rotation));
        }

#endif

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
            Assert.Equal(new[] { false, true }, bars.Select(b => b.Fill.R == own.R && b.Fill.G == own.G && b.Fill.B == own.B));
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

            exchange.Files = new[] { Write("list.sol", """{"observingLists":{"a":{"objects":[{"designation":"ts","ra":"5h00m00.0s","dec":"+40°00'00\""},{"designation":"own","ra":"7h00m00.0s","dec":"+40°00'00\""}]}}}""") };
            await vm.ImportCommand.ExecuteAsync(null);
            Assert.Equal(new[] { "already in My targets", "already in Target Scheduler" }, exchange.Summary.Listed.Select(n => n.Why).OrderBy(w => w));
            Assert.Null(vm.MyTargets.Message);
            exchange.Files = new[] { Write("one.sol", """{"observingLists":{"a":{"objects":[{"designation":"One","ra":"9h00m00.0s","dec":"+40°00'00\""}]}}}""") };
            await vm.ImportCommand.ExecuteAsync(null);                  // from the page a single one is added too
            Assert.Equal("1 target added", exchange.Summary.Text);
            Store.Remove("One");
            await vm.ComputeAsync();
            vm.Categories.Tick(new[] { Row("TS").Target }, true);
            await vm.ExportCommand.ExecuteAsync(null);                  // cancelled
            Assert.Null(exchange.Told);
            exchange.Save = Path.Combine(folder, "observingList_Both.sol");
            await vm.ExportCommand.ExecuteAsync(null);
            Assert.Null(vm.Error);
            Assert.StartsWith("2 targets exported to observingList_Both.sol.", exchange.Told);
            vm.ToggleTicked(Row("TS"));
            await vm.ExportCommand.ExecuteAsync(null);
            Assert.Equal(("Own", 7.0), TargetFile.Read(exchange.Save, Find).Select(t => (t.Name, Math.Round(t.RaHours, 5))).Single());
            vm.ToggleTicked(Row("Own"));
            await vm.ExportCommand.ExecuteAsync(null);
            Assert.Equal("Tick the targets to export first.", vm.Error);
            vm.ToggleTicked(Row("Own"));
            vm.ToggleTicked(Row("TS"));
            vm.Toggle(Row("Own"));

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
        public void ImportSummary_ListsEveryGroup() {
            Exception failure = null;
            var thread = new System.Threading.Thread(() => {
                try {
                    var window = new ImportSummaryWindow(new ImportSummary(new[] { "M 31" }, new[] { new ImportNote("M 42", "already in My targets") }, Array.Empty<ImportNote>())) {
                        Left = -5000, Top = -5000, ShowActivated = false, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual };
                    window.Show();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    var texts = new List<string>();
                    void Walk(System.Windows.DependencyObject o) {
                        if (o is System.Windows.Controls.TextBlock t) { texts.Add(new System.Windows.Documents.TextRange(t.ContentStart, t.ContentEnd).Text.Trim()); }
                        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i++) { Walk(System.Windows.Media.VisualTreeHelper.GetChild(o, i)); }
                    }
                    Walk(window);
                    Assert.Equal(new[] { "1 target added · 1 duplicate skipped", "Added to My targets (1)", "M 31", "Duplicates, skipped (1)", "M 42 – already in My targets", "Close" }.OrderBy(t => t), texts.OrderBy(t => t));
                    window.Close();
                } catch (Exception ex) { failure = ex; } finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(failure);
        }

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
            Assert.Equal(0, exchange.FromFraming().Rotation);

            // Once it shows a frame, that: where it is and how it is turned, also on an image that is turned itself.
            var frame = new FramingRectangle(10, 0, 0, 100, 80) { Rotation = 314.5, Coordinates = J2000(5.6, -5.1) };
            exchange = new NinaTargetExchange(null, null, null, null, Of<IFramingAssistantVM>(("get_DSO", _ => dso), ("get_RectangleCalculated", _ => true), ("get_Rectangle", _ => frame)));
            var found = exchange.FromFraming();
            Assert.Equal(("M 42", 5.6, -5.1, 35.5), (found.Name, Math.Round(found.RaHours, 9), Math.Round(found.DecDegrees, 9), Math.Round(found.Rotation, 9)));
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
