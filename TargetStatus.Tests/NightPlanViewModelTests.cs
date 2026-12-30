using Nina.Plugin.TargetStatus.Dockables;
using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Sequence;
using OxyPlot;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    [Collection("Windows")] // makes WPF controls
    public class NightPlanViewModelTests {
        private static readonly DateTime Noon = new(2026, 12, 13, 12, 0, 0);

        private sealed class FakeSource : INightPlanSource {
            public int Calls;
            public (string Active, string Profile, DateTime Start) Asked;
            public readonly System.Collections.Generic.List<DateTime> Starts = new();
            public Func<CancellationToken, Task> Before = _ => Task.CompletedTask;
            public async Task<NightPlanSourceResult> GetPlanAsync(string active, string profile, DateTime start, CancellationToken token) {
                Calls++;
                Asked = (active, profile, start);
                Starts.Add(start);
                await Before(token);
                return new NightPlanSourceResult(TsForecast.ParsePreview(NightPlanTests.Fixture()), "test", "5.11.0.0");
            }
        }

        private static (NightPlanViewModel Vm, FakeSource Source) Create() {
            var source = new FakeSource();
            // Dusk 18:00, dawn 06:00; civil an hour wider.
            var sky = new TwilightCalculator((kind, from, _) => {
                int early = kind == TwilightKind.Civil ? 1 : 0;
                return (from.Date.AddHours(18 - early), from.Date.AddHours(30 + early));
            });
            var vm = new NightPlanViewModel(source, sky, () => new[] {
                new ProfileChoice("away", "Away", false, () => new ObserverSite(-30, 20, 0)),
                new ProfileChoice("home", "Home", true, () => new ObserverSite(30, -100, 0)),
            }, () => Noon, new MoonCalculator((t, _) => 30 * Math.Cos(2 * Math.PI * (t.TimeOfDay.TotalDays - 0.75)), (_, _) => (0.16, true)));
            vm.Activate();
            return (vm, source);
        }

        private static async Task Until(Func<bool> condition) {
            for (int i = 0; i < 200 && !condition(); i++) { await Task.Delay(10); }
            Assert.True(condition());
        }

        [Fact]
        public async Task Run_DefaultsToActiveProfile_AndShowsPlanAndGaps() {
            var (vm, source) = Create();
            vm.StartTimeText = "17:00";
            await vm.RunAsync();
            Assert.Equal(("home", "home", Noon.Date.AddHours(17)), source.Asked);
            Assert.Null(vm.Error);
            Assert.False(vm.HasNotice);
            Assert.False(vm.IsBusy);
            Assert.Equal(3, vm.Plan.Gaps.Count);
            Assert.Equal("4h 30m (" + $"{37.5:0}" + "%)", vm.GapText);
        }

        [Fact]
        public void NightWithoutGaps_SaysWhyTheTableIsEmpty() {
            var at = Noon.Date;
            NightPlanning.NightPlan Plan(double imagedUntil, DarkPeriod dark) => NightPlanBuilder.Build(at.AddHours(18), "Home", new NightPlanSourceResult(new[] {
                new ForecastEntry("A", false, at.AddHours(18), at.AddHours(imagedUntil), null, "a", "P", Array.Empty<PlannedExposure>()),
            }, "planner", "5.11.0.0"), new NightTwilight(null, null, dark), TwilightKind.Astronomical);
            var night = new DarkPeriod(at.AddHours(18), at.AddHours(30));

            var full = Plan(31, night); // past dawn
            Assert.False(full.HasGaps);
            Assert.StartsWith("No gaps: imaging is planned", full.NoGapsText);
            Assert.StartsWith("No dark time", Plan(31, null).NoGapsText);
            var early = Plan(28, night);
            Assert.True(early.HasGaps);
            Assert.Null(early.NoGapsText);
        }

        [Fact]
        public async Task Run_OtherProfileElsewhere_WarnsAboutTheLocation() {
            var (vm, source) = Create();
            vm.StartTimeText = "17:00";
            vm.SelectedProfile = vm.Profiles[0];
            await vm.RunAsync();
            Assert.Equal(("home", "away"), (source.Asked.Active, source.Asked.Profile));
            Assert.Contains("active profile's location (Home)", vm.Notice);
        }

        [Fact]
        public async Task Cancel_KeepsThePreviousPlan() {
            var (vm, source) = Create();
            vm.StartTimeText = "17:00";
            await vm.RunAsync();
            var before = vm.Plan;
            source.Before = token => Task.Delay(Timeout.Infinite, token);
            var run = vm.RunAsync();
            await Until(() => source.Calls == 2);
            vm.CancelCommand.Execute(null);
            await run;
            Assert.Equal("Cancelled.", vm.Error);
            Assert.Same(before, vm.Plan);
            Assert.False(vm.IsBusy);
        }

        [Fact]
        public async Task Twilight_Change_RecomputesGaps_WithoutAskingAgain() {
            var (vm, source) = Create();
            vm.StartTimeText = "16:00";
            await vm.RunAsync();
            vm.Twilight = TwilightKind.Civil;
            await Until(() => vm.Plan.Dusk == Noon.Date.AddHours(17));
            Assert.Equal(1, source.Calls);
        }

        [Theory]
        [InlineData("")]
        [InlineData("25:00")]
        [InlineData("six")]
        public async Task Run_BadTime_IsExplained(string time) {
            var (vm, source) = Create();
            vm.StartTimeText = time;
            await vm.RunAsync();
            Assert.Contains("HH:mm", vm.Error);
            Assert.Equal(0, source.Calls);
        }

        [Fact]
        public async Task StartTime_DefaultsToDusk_FollowsTheDate_UntilTyped() {
            var (vm, _) = Create();
            vm.StartTimeText = "20:15";
            await Task.Delay(100); // any dusk still being computed must not overwrite it
            Assert.Equal("20:15", vm.StartTimeText);
            await vm.TonightCommand.ExecuteAsync(null);
            Assert.Equal("18:00", vm.StartTimeText);
            vm.StartDate = new DateTime(2027, 6, 1);
            await Task.Delay(100);
            Assert.True(vm.TryGetStart(out var start));
            Assert.Equal(new DateTime(2027, 6, 1, 18, 0, 0), start);
        }

        [Fact]
        public async Task Chart_HasGapLaneFirst_ThenTargetsByStart() {
            var (vm, _) = Create();
            vm.StartTimeText = "17:00";
            await vm.RunAsync();
            Assert.Equal(new[] { "Gaps", "M 31", "M 42" }, NightPlanChart.Lanes(vm.Plan));
            Assert.Equal(new[] { "L", "Ha", "OIII", "SII" }, NightPlanChart.Filters(vm.Plan));
            var model = NightPlanChart.Build(vm.Plan, new ChartColors(OxyColors.White, OxyColors.Black, OxyColors.Gray, OxyColors.Orange), Noon);
            ((IPlotModel)model).Update(true);
            Assert.Null(model.GetLastPlotException());
            Assert.Contains("L: 60 × 60s", NightPlanChart.BlockTip(vm.Plan.Blocks[1]));
        }

        [Fact]
        public void BlockTip_ShowsSubsCapturedOutOfWanted_PerFilter() {
            var block = new PlanBlock {
                TargetName = "Garlic Head", TargetId = "g1", Start = Noon, End = Noon.AddHours(3.5),
                Filters = new() { new FilterSegment { FilterName = "O", ExposureSeconds = 600, Count = 21 }, new FilterSegment { FilterName = "Ha", ExposureSeconds = 300, Count = 2 } },
            };
            var progress = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<TargetStatus.Data.ExposurePlanRow>> {
                ["g1"] = new() { new(1, "O", 600, Desired: 100, Acquired: 50, Accepted: 40), new(2, "O", 120, 30, 30, 30) },
            };
            string tip = NightPlanChart.BlockTip(block, progress);
            Assert.Contains("O (50/100): 21 × 600s", tip);  // the 600 s plan only
            Assert.Contains("Ha: 2 × 300s", tip);             // no plan for Ha: as before
            Assert.Contains("O: 21 × 600s", NightPlanChart.BlockTip(block));
        }

        [Fact]
        public void BlockTip_CountsSubsPlannedOnEarlierNights() {
            PlanBlock Visit(DateTime at, int o, int h) => new() {
                TargetName = "Garlic Head", TargetId = "g1", Start = at, End = at.AddHours(2),
                Filters = new() { new FilterSegment { FilterName = "O", ExposureSeconds = 600, Count = o }, new FilterSegment { FilterName = "H", ExposureSeconds = 600, Count = h } },
            };
            var first = Visit(Noon.AddHours(7), 9, 0);
            var later = Visit(Noon.AddHours(11), 2, 4);   // same night, later
            var second = Visit(Noon.AddDays(1).AddHours(7), 5, 3);
            var nights = new[] { new NightPlanning.NightPlan { Blocks = new() { first, later } }, new NightPlanning.NightPlan { Blocks = new() { second } } };
            NightPlanBuilder.CountPlannedBefore(nights);
            var progress = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<TargetStatus.Data.ExposurePlanRow>> {
                ["g1"] = new() { new(1, "O", 600, 100, 1, 0), new(2, "H", 600, 100, 0, 0) },
            };
            Assert.Contains("O (1/100): 9 × 600s", NightPlanChart.BlockTip(first, progress));
            Assert.Contains("O (10/100): 2 × 600s", NightPlanChart.BlockTip(later, progress));
            Assert.Contains("O (12/100): 5 × 600s", NightPlanChart.BlockTip(second, progress));
            Assert.Contains("H (4/100): 3 × 600s", NightPlanChart.BlockTip(second, progress));
        }

        [Fact]
        public async Task Range_TypedTime_IsForTheFirstNightOnly_TheRestStartAtDusk() {
            var (vm, source) = Create();
            vm.StartTimeText = "17:00";
            vm.EndDate = Noon.Date.AddDays(2);
            Assert.Equal("3 nights: the first from 17:00, the rest from their own dusk", vm.RangeHint);
            await vm.RunAsync();
            Assert.Null(vm.Error);
            Assert.Equal(new[] { "13 17:00", "14 18:00", "15 18:00" }, source.Starts.Select(s => s.ToString("dd HH:mm")));
            Assert.Equal(new[] { 13, 14, 15 }, vm.Nights.Select(n => n.Night.Day));
            Assert.True(vm.HasRange);
            Assert.Same(vm.Nights[0], vm.Plan);
            Assert.Contains("aren't counted on the next", vm.Notice);
            Assert.Null(vm.Progress);

            // Picking a night shows it; changing the twilight keeps it picked.
            vm.Plan = vm.Nights[1];
            vm.Twilight = TwilightKind.Civil;
            await Until(() => vm.Plan.Dusk == Noon.Date.AddDays(1).AddHours(17));
            Assert.Same(vm.Nights[1], vm.Plan);
            Assert.Equal(3, source.Calls);

            var model = NightPlanChart.BuildOverview(vm.Nights, vm.Plan, new ChartColors(OxyColors.White, OxyColors.Black, OxyColors.Gray, OxyColors.Orange));
            ((IPlotModel)model).Update(true);
            Assert.Null(model.GetLastPlotException());
        }

        [Fact]
        public async Task Range_FollowingDusk_StartsEachNightAtItsOwnDusk() {
            var source = new FakeSource();
            // Dusk is 2 minutes later every day.
            var sky = new TwilightCalculator((_, from, _) => (from.Date.AddHours(18).AddMinutes(2 * (from.Date - Noon.Date).Days), from.Date.AddHours(30)));
            var vm = new NightPlanViewModel(source, sky, () => new[] { new ProfileChoice("home", "Home", true, () => new ObserverSite(30, -100, 0)) }, () => Noon);
            vm.Activate();
            await vm.TonightCommand.ExecuteAsync(null);
            vm.EndDate = Noon.Date.AddDays(2);
            Assert.Equal("3 nights, each from its own dusk", vm.RangeHint);
            await vm.RunAsync();
            Assert.Equal(new[] { "13 18:00", "14 18:02", "15 18:04" }, source.Starts.Select(s => s.ToString("dd HH:mm")));
        }

        [Fact]
        public async Task Range_Cancelled_KeepsTheFinishedNights() {
            var (vm, source) = Create();
            vm.StartTimeText = "17:00";
            vm.EndDate = Noon.Date.AddDays(4);
            source.Before = token => source.Calls < 3 ? Task.CompletedTask : Task.Delay(Timeout.Infinite, token);
            var run = vm.RunAsync();
            await Until(() => source.Calls == 3);
            Assert.Equal("Night 3 of 5", vm.Progress);
            vm.CancelCommand.Execute(null);
            await run;
            Assert.Equal(2, vm.Nights.Count);
            Assert.Equal("Cancelled. Stopped after 2 of 5 nights.", vm.Error);
        }

        [Theory]
        [InlineData(-1, "before the start date")]
        [InlineData(31, "at most 31 nights")]
        public Task Range_Invalid_IsExplained(int days, string message) => OneThread.Run(async () => {
            var (vm, source) = Create();
            vm.StartTimeText = "17:00";
            vm.EndDate = Noon.Date.AddDays(days);
            await vm.RunAsync();
            Assert.Contains(message, vm.Error);
            Assert.Equal(0, source.Calls);
        });

        [Fact]
        public void StartDate_MovesTheEnd_OnlyForOneNightOrWhenItPassesIt() {
            var (vm, _) = Create();
            vm.StartTimeText = "17:00";
            vm.StartDate = new DateTime(2027, 1, 1);
            Assert.Equal(new DateTime(2027, 1, 1), vm.EndDate);
            vm.EndDate = new DateTime(2027, 1, 10);
            vm.StartDate = new DateTime(2027, 1, 5);
            Assert.Equal(new DateTime(2027, 1, 10), vm.EndDate);
            vm.StartDate = new DateTime(2027, 2, 1);
            Assert.Equal(new DateTime(2027, 2, 1), vm.EndDate);
        }

        [Fact]
        public void TargetRuns_JoinBackToBackVisitsOfOneTarget() {
            PlanBlock B(string name, double from, double to) => new() { TargetName = name, Start = Noon.AddHours(from), End = Noon.AddHours(to) };
            var runs = NightPlanBuilder.TargetRuns(new[] { B("A", 6, 7), B("A", 7, 8), B("B", 8, 9), B("A", 9, 10), B("A", 11, 12) });
            Assert.Equal(new[] { ("A", 2.0), ("B", 1.0), ("A", 1.0), ("A", 1.0) }, runs.Select(r => (r.TargetName, (r.End - r.Start).TotalHours)));
        }

        [Fact]
        public async Task Moon_IsShownForTheNight_AndDrawnBehindTheBars() {
            var (vm, _) = Create();
            vm.StartTimeText = "17:00";
            await vm.RunAsync();
            // Highest at 18:00, so it sets at about midnight.
            var moon = vm.Plan.Moon;
            Assert.Null(moon.Rise);
            Assert.InRange(moon.Set.Value, Noon.Date.AddHours(24), Noon.Date.AddHours(24.1));
            Assert.Equal($"Waxing crescent 16% · sets {moon.Set:HH:mm}", moon.Text);
            var model = NightPlanChart.Build(vm.Plan, new ChartColors(OxyColors.White, OxyColors.Black, OxyColors.Gray, OxyColors.Orange), Noon);
            ((IPlotModel)model).Update(true);
            Assert.Null(model.GetLastPlotException());
            Assert.IsType<OxyPlot.Series.AreaSeries>(model.Series.First());
            Assert.IsAssignableFrom<OxyPlot.Series.RectangleBarSeries>(model.Series.Last());
        }

        [Fact]
        public async Task Moon_Failure_OnlyCostsTheMoon() {
            var vm = new NightPlanViewModel(new FakeSource(), new TwilightCalculator((_, from, _) => (from.Date.AddHours(18), from.Date.AddHours(30))),
                () => new[] { new ProfileChoice("home", "Home", true, () => new ObserverSite(30, -100, 0)) }, () => Noon,
                new MoonCalculator((_, _) => throw new DllNotFoundException("NOVAS"), (_, _) => (0, true)));
            vm.Activate();
            await vm.RunAsync();
            Assert.Null(vm.Error);
            Assert.Null(vm.Plan.Moon);
        }

        [Theory]
        [InlineData(0.01, true, "New moon")]
        [InlineData(0.3, true, "Waxing crescent")]
        [InlineData(0.5, true, "First quarter")]
        [InlineData(0.8, false, "Waning gibbous")]
        [InlineData(0.5, false, "Last quarter")]
        [InlineData(0.99, false, "Full moon")]
        public void Moon_PhaseName(double lit, bool waxing, string name) => Assert.Equal(name, new MoonNight { Illumination = lit, Waxing = waxing }.PhaseName);

        [Theory]
        [InlineData(0.16, true)]
        [InlineData(0.16, false)]
        [InlineData(0.5, true)]
        [InlineData(0.8, false)]
        [InlineData(1, true)]
        public void MoonIcon_LightsTheRightShareAndSide(double lit, bool waxing) {
            var part = MoonIcon.LitPart(lit, waxing, 10);
            Assert.Equal(lit, part.GetArea(0.001, System.Windows.Media.ToleranceType.Absolute) / (Math.PI * 100), 2);
            if (lit < 0.5) { Assert.True(waxing ? part.Bounds.Left > -0.1 : part.Bounds.Right < 0.1); }
        }

        [Fact]
        public void Hatch_StaysInsideItsRectangle() {
            var points = NightPlanChart.Hatch(13, 5, 60, 25);
            Assert.NotEmpty(points);
            Assert.Equal(0, points.Count % 2);
            Assert.All(points, p => { Assert.InRange(p.X, 13, 60); Assert.InRange(p.Y, 5, 25); });
        }

        private sealed class FakeRange : INightRangeSource, INightRange {
            public readonly System.Collections.Generic.List<DateTime> Starts = new();
            public int Opened, FailAt = -1;
            public bool Available = true;
            public Task<INightRange> OpenAsync(string profileId, CancellationToken token) { Opened++; return Task.FromResult<INightRange>(Available ? this : null); }
            public Task<NightPlanSourceResult> NextAsync(DateTime start, CancellationToken token) {
                if (Starts.Count == FailAt) { throw new NightPlanException("planner broke"); }
                Starts.Add(start);
                return Task.FromResult(new NightPlanSourceResult(TsForecast.ParsePreview(NightPlanTests.Fixture()), "planner", "5.11.0.0"));
            }
        }

        private static (NightPlanViewModel Vm, FakeSource Api) CreateWith(FakeRange range) {
            var rest = new FakeSource();
            var vm = new NightPlanViewModel(rest, new TwilightCalculator((_, from, _) => (from.Date.AddHours(18), from.Date.AddHours(30))),
                () => new[] { new ProfileChoice("home", "Home", true, () => new ObserverSite(30, -100, 0)) }, () => Noon, rangeSource: range);
            vm.Activate();
            vm.StartTimeText = "17:00";
            return (vm, rest);
        }

        [Fact]
        public async Task Range_CarriesProgress_WithOnePlannerForAllNights() {
            var range = new FakeRange();
            var (vm, rest) = CreateWith(range);
            vm.EndDate = Noon.Date.AddDays(2);
            await vm.RunAsync();
            Assert.Null(vm.Error);
            Assert.Equal((1, 3, 0), (range.Opened, range.Starts.Count, rest.Calls));
            Assert.Contains("continues from the one before", vm.Notice);
        }

        [Fact]
        public async Task OneNight_UsesThePlanner_ForItsReasons() {
            var range = new FakeRange();
            var (vm, rest) = CreateWith(range);
            await vm.RunAsync();
            Assert.Equal((1, 1, 0), (range.Opened, range.Starts.Count, rest.Calls));
            Assert.False(vm.HasNotice);
        }

        [Fact]
        public async Task OneNight_WithoutThePlanner_UsesTheApi() {
            var (vm, rest) = CreateWith(new FakeRange { Available = false });
            await vm.RunAsync();
            Assert.Null(vm.Error);
            Assert.Equal(1, rest.Calls);
        }

        /// <summary>Same member names as TS's PreviewPlanner.Report.</summary>
        public sealed record TsRow(string Project, string Target, string FilteredText);
        public sealed record TsResult(TsKind Kind);
        public enum TsKind { Target, Wait, Done }
        public sealed record TsSection(DateTime PlanTime, TsRow[] FilterRows, TsResult Result);
        public sealed record TsModel(TsSection[] Sections);
        public sealed record TsReport(TsModel Model);
        public sealed record TsPreview(TsReport Report);

        [Fact]
        public void PlannerReport_GivesEachGapTsReasons() {
            TsRow Row(string target, string reason) => new("P", target, reason);
            var report = new TsReport(new TsModel(new[] {
                new TsSection(Noon.Date.AddHours(17), new[] { Row("A", "not yet visible"), Row("B", "moon avoidance"), Row("C", "not yet visible") }, new TsResult(TsKind.Wait)),
                new TsSection(Noon.Date.AddHours(19), new[] { Row("A", "candidate now") }, new TsResult(TsKind.Target)),
                new TsSection(Noon.Date.AddHours(21), new[] { Row("A", "complete"), Row("B", "moon avoidance") }, new TsResult(TsKind.Wait)),
                new TsSection(Noon.Date.AddHours(26), new[] { Row("A", "complete"), Row("B", "not visible") }, new TsResult(TsKind.Done)),
            }));
            var checks = TsPlannerRange.ReadChecks(new TsPreview(report));
            Assert.Equal(new[] { 17.0, 21, 26 }, checks.Select(c => (c.At - Noon.Date).TotalHours));
            Assert.Empty(TsPlannerRange.ReadChecks(new TsPreview(null)));
            Assert.Empty(TsPlannerRange.ReadChecks(new object())); // a TS without the report

            var at = Noon.Date;
            var plan = NightPlanBuilder.Build(at.AddHours(17), "Home", new NightPlanSourceResult(new[] {
                new ForecastEntry("Wait", true, at.AddHours(17), at.AddHours(19), null),
                new ForecastEntry("A", false, at.AddHours(19), at.AddHours(21), null, "a", "P", Array.Empty<PlannedExposure>()),
                new ForecastEntry("Wait", true, at.AddHours(21), at.AddHours(22), null),
                new ForecastEntry("B", false, at.AddHours(22), at.AddHours(26), null, "b", "P", Array.Empty<PlannedExposure>()),
            }, "planner", "5.11.0.0") { Checks = checks }, new NightTwilight(null, null, new DarkPeriod(at.AddHours(18), at.AddHours(30))), TwilightKind.Astronomical);

            Assert.Equal(new[] { "not yet visible: A, C · moon avoidance: B", "moon avoidance: B · complete: A", "not visible: B · complete: A" },
                         plan.Gaps.Select(g => g.SkippedText));
            Assert.Contains("Target Scheduler:\nNot yet visible (2)\n   • A\n   • C\nMoon avoidance (1)\n   • B", NightPlanChart.GapTip(plan.Gaps[0]));
            Assert.Equal("Moon avoidance (1)", plan.Gaps[1].SkippedGroups[0].Label); // complete goes last
            Assert.Equal("M\u00A042   ·   M\u00A081", new ReasonGroup("x", new[] { "M 42", "M 81" }).TargetsText);
        }

        [Theory]
        [InlineData(false)] // can't be opened
        [InlineData(true)]  // fails on the first night
        public async Task Range_WithoutThePlanner_FallsBackToTheApi_AndSaysSo(bool opens) {
            var (vm, rest) = CreateWith(new FakeRange { Available = opens, FailAt = 0 });
            vm.EndDate = Noon.Date.AddDays(2);
            await vm.RunAsync();
            Assert.Null(vm.Error);
            Assert.Equal(3, rest.Calls);
            Assert.Contains("aren't counted on the next", vm.Notice);
        }

        [Fact]
        public async Task Range_PlannerFailsLater_KeepsTheFinishedNights_AndDoesNotMixSources() {
            var (vm, rest) = CreateWith(new FakeRange { FailAt = 2 });
            vm.EndDate = Noon.Date.AddDays(4);
            await vm.RunAsync();
            Assert.Equal((2, 0), (vm.Nights.Count, rest.Calls));
            Assert.Contains("planner broke", vm.Error);
        }

        // Same member names as TS's SchedulerPlan and friends.
        public sealed record TsProject(string Name);
        public sealed record TsTarget(string TargetGuid, string Name, TsProject Project);
        public sealed record TsExposure(string FilterName, double ExposureLength);
        public sealed record PlanSwitchFilter(TsExposure exposure);
        public sealed record PlanTakeExposure(TsExposure exposure);
        public sealed record TsPlan(bool IsWait, DateTime StartTime, DateTime EndTime, DateTime? WaitForNextTargetTime, TsTarget PlanTarget, object[] PlanInstructions);

        [Fact]
        public void PlannerPlans_AreJoinedIntoVisits() {
            var a = new TsTarget("a", "A", new TsProject("P"));
            var b = new TsTarget("b", "B", new TsProject("Q"));
            int minute = 0;
            TsPlan Shot(TsTarget t, string filter) {
                var e = new TsExposure(filter, 300);
                var start = Noon.AddMinutes(minute);
                minute += 5;
                return new TsPlan(false, start, start.AddMinutes(5), null, t, new object[] { new PlanSwitchFilter(e), new PlanTakeExposure(e) });
            }
            var plans = new System.Collections.Generic.List<TsPlan> { Shot(a, "H"), Shot(a, "H"), Shot(a, "O") };
            plans.Add(new TsPlan(true, Noon.AddMinutes(15), Noon.AddMinutes(30), Noon.AddMinutes(30), b, Array.Empty<object>()));
            minute = 30;
            plans.Add(Shot(a, "H"));
            plans.Add(Shot(b, "H"));

            var entries = TsPlannerRange.ToEntries(plans);
            Assert.Equal(new[] { "A", "Wait", "A", "B" }, entries.Select(e => e.Name));
            Assert.Equal(new[] { new PlannedExposure("H", 300, 2), new PlannedExposure("O", 300, 1) }, entries[0].Plan);
            Assert.Equal((Noon, Noon.AddMinutes(15), "P"), (entries[0].Start, entries[0].End, entries[0].Project));
            Assert.Equal(Noon.AddMinutes(30), entries[1].End);
        }

        /// <summary>Same shape as NINA's PluginsView: a named tab bound to a translated text, and the page elsewhere in the control.</summary>
        [Fact]
        public void PageTab_IsRenamedWhileThePageIsShown_ThenPutBack() {
            Exception failure = null;
            var thread = new Thread(() => {
                try {
                    var tab = new System.Windows.Controls.TabItem();
                    tab.SetBinding(System.Windows.Controls.HeaderedContentControl.HeaderProperty, new System.Windows.Data.Binding { Source = "Settings" });
                    var page = new System.Windows.Controls.Border();
                    var grid = new System.Windows.Controls.Grid();
                    grid.Children.Add(new System.Windows.Controls.TabControl { Items = { tab } });
                    grid.Children.Add(page);
                    var view = new System.Windows.Controls.UserControl { Content = grid };
                    System.Windows.NameScope.SetNameScope(view, new System.Windows.NameScope());
                    view.RegisterName("SettingsTab", tab);
                    view.Measure(new System.Windows.Size(300, 300));
                    view.UpdateLayout();

                    var title = new PageTabTitle();
                    title.Apply(page);
                    Assert.Equal("Target Preview", tab.Header);
                    title.Apply(page); // Loaded can be raised twice
                    title.Restore();
                    Assert.Equal("Settings", tab.Header);

                    title.Apply(new System.Windows.Controls.Border()); // no NINA around it
                    title.Restore();
                } catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(failure);
        }

        [Fact]
        public void TargetAltitude_FollowsTheSky() {
            var from = Noon.Date.AddHours(18);
            PlanBlock Block(string name, string id, int hour) => new() { TargetName = name, TargetId = id, Start = from.AddHours(hour), End = from.AddHours(hour + 1) };
            var plan = new NightPlanning.NightPlan {
                RequestedStart = from, Dusk = from.AddMinutes(30), Dawn = from.AddHours(11.5),
                Blocks = { Block("Equator", "E", 1), Block("Pole", "p", 2), Block("Unknown", "x", 3), Block("No id", null, 4) },
            };
            // Sidereal time 0h at 18:00; "e" crosses the meridian six sidereal hours later.
            var sky = new TargetAltitude(() => null, (_, _) => 0);
            var positions = new System.Collections.Generic.Dictionary<string, SkyPosition>(StringComparer.OrdinalIgnoreCase) { ["e"] = new(6.5, 0), ["p"] = new(3, 90) };
            var tracks = sky.Night(plan, positions, new ObserverSite(30, 0, 0));

            Assert.Equal(new[] { "Equator", "Pole" }, tracks.Keys.OrderBy(k => k));
            var e = tracks["Equator"];
            Assert.Equal(60, e.Highest.Altitude, 0);
            Assert.InRange(e.Highest.Time, from.AddHours(6.3), from.AddHours(6.7));
            Assert.InRange(e.Rise.Value, from.AddMinutes(28), from.AddMinutes(31)); // 0.5 sidereal hours
            Assert.Null(e.Set); // 12 hours after rising: just past the chart
            Assert.Equal(30, tracks["Pole"].At(from.AddHours(5)), 6);
            Assert.Null(tracks["Pole"].Rise);

            plan.Altitudes = tracks;
            Assert.True(NightPlanChart.Height(plan) > NightPlanChart.Height(new NightPlanning.NightPlan { Blocks = plan.Blocks }));
            var model = NightPlanChart.Build(plan, new ChartColors(OxyColors.White, OxyColors.Black, OxyColors.Gray, OxyColors.Orange), Noon);
            Assert.Equal(2, model.Series.OfType<OxyPlot.Series.AreaSeries>().Count());
            Assert.Contains(model.Annotations.OfType<OxyPlot.Annotations.TextAnnotation>(), a => a.Text.StartsWith("rises 18:"));
            Assert.Contains("altitude 60°", NightPlanChart.AltitudeTip("Equator", e, e.Highest.Time));
        }

        [Fact]
        public void MoonAngle_IsTheClosestWhileImaged_AndSaysWhenTheMoonIsDown() {
            var from = Noon.Date.AddHours(18);
            var plan = new NightPlanning.NightPlan {
                RequestedStart = from, Dusk = from, Dawn = from.AddHours(12),
                Blocks = { new PlanBlock { TargetName = "T", TargetId = "t", Start = from.AddHours(1), End = from.AddHours(3) } },
            };
            // On the equator, 60° from the target at 18:00 and 1° closer every hour.
            var sky = new TargetAltitude(() => null, (_, _) => 0, (t, _) => new SkyPosition(4 - (t - from).TotalHours / 15, 0));
            plan.Altitudes = sky.Night(plan, new System.Collections.Generic.Dictionary<string, SkyPosition> { ["t"] = new(0, 0) }, new ObserverSite(30, 0, 0));
            Assert.Contains("Moon 58° away", NightPlanChart.AltitudeTip("T", plan.Altitudes["T"], from.AddHours(2)));

            MoonNight Moon(DateTime set) => new() { Track = new[] { new SkyPoint(from, 10), new SkyPoint(set, MoonCalculator.Horizon), new SkyPoint(from.AddHours(12), -60) } };
            Assert.Equal("Moon 57°", NightPlanChart.MoonAngleText(plan, "T")); // moon's altitude unknown
            plan.Moon = Moon(from.AddHours(11));
            Assert.Equal("Moon 57°", NightPlanChart.MoonAngleText(plan, "T"));
            plan.Moon = Moon(from.AddHours(2.1));
            Assert.Equal("Moon 58°", NightPlanChart.MoonAngleText(plan, "T")); // sets while it is imaged
            plan.Moon = Moon(from.AddMinutes(30));
            Assert.Equal("Moon 57° (down)", NightPlanChart.MoonAngleText(plan, "T"));
            Assert.Null(NightPlanChart.MoonAngleText(plan, "Gaps"));
            Assert.Equal(90, TargetAltitude.AngleBetween(new(3, 90), new(7, 0)), 6);
        }

        [Fact]
        public async Task MoonCurve_CanBeHidden() {
            var (vm, _) = Create();
            vm.StartTimeText = "17:00";
            await vm.RunAsync();
            var colors = new ChartColors(OxyColors.White, OxyColors.Black, OxyColors.Gray, OxyColors.Orange);
            bool Moon(bool show) => NightPlanChart.Build(vm.Plan, colors, Noon, show).Axes.Any(a => a.Key == "moon");
            Assert.True(vm.ShowMoon);
            Assert.True(Moon(true));
            Assert.False(Moon(false));
            Assert.True(NightPlanChart.Height(vm.Plan, false) < NightPlanChart.Height(vm.Plan));
        }

        [Fact]
        public void AltitudeCurve_IsCutAtTheProjectsLimits() {
            // Up and down again, 10° per 10 minutes, from -20° to 80°.
            var track = SkyTrack.Of(Noon, Noon.AddMinutes(200), t => 80 - Math.Abs((t - Noon).TotalMinutes - 100), 0);
            string Show(SkyTrack s) => string.Join(" ", s.Pieces().Select(p => $"{(p.Allowed ? "+" : "-")}{(p.Points[0].Time - Noon).TotalMinutes:0}..{(p.Points[^1].Time - Noon).TotalMinutes:0}"));
            Assert.Equal("+20..180", Show(track));
            Assert.Equal("-20..55 +55..145 -145..180", Show(track with { MinAltitude = 35 }));
            Assert.Equal("-20..50 +50..95 -95..105 +105..150 -150..180", Show(track with { MinAltitude = 30, MaxAltitude = 75 }));
            Assert.Equal("-20..180", Show(track with { MinAltitude = 85 }));
            Assert.Contains("Above 35°: 12:55 – 14:25", NightPlanChart.AltitudeTip("M 42", track with { MinAltitude = 35 }, Noon));
        }

        [Fact]
        public async Task TargetPositionsUnreadable_PlanIsStillShown() {
            var vm = new NightPlanViewModel(new FakeSource(), new TwilightCalculator((_, from, _) => (from.Date.AddHours(18), from.Date.AddHours(30))),
                () => new[] { new ProfileChoice("home", "Home", true, () => new ObserverSite(30, -100, 0)) }, () => Noon,
                targetAltitude: new TargetAltitude(() => throw new Data.TsDatabaseException("locked")));
            vm.Activate();
            vm.StartTimeText = "17:00";
            await vm.RunAsync();
            Assert.Null(vm.Error);
            Assert.Empty(vm.Plan.Altitudes);
        }

        /// <summary>NINA finds the plugin page by "&lt;plugin name&gt;_Options".</summary>
        [Fact]
        public void OptionsPage_IsTheNightPlan_TheTargetAltitudes_AndTheSessionTimelinesSettings() {
            Exception failure = null;
            System.Collections.Generic.List<(string Header, object Content)> tabs = null;
            object settingsPage = null;
            var thread = new Thread(() => {
                try {
                    var dictionary = new TargetStatusTemplate();
                    var page = Assert.IsType<System.Windows.Controls.TabControl>(((DataTemplate)dictionary["Target Status_Options"]).LoadContent());
                    tabs = page.Items.Cast<System.Windows.Controls.TabItem>().Select(t => (t.Header as string, t.Content)).ToList();
                    settingsPage = ((DataTemplate)dictionary["TargetStatus_ConditionsOptions"]).LoadContent();
                } catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(failure);
            Assert.Equal(new[] { "Night Plan", "Target Altitudes", "Session Timeline" }, tabs.Select(t => t.Header));
            Assert.IsType<NightPlanView>(tabs[0].Content);
            Assert.IsType<Altitudes.AltitudeSkyView>(tabs[1].Content);
            Assert.NotNull(settingsPage);
        }
    }
}
