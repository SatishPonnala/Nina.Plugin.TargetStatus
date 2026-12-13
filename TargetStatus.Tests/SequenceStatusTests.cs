using NINA.Core.Enum;
using NINA.Core.Model;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.Container;
using NINA.Sequencer.SequenceItem;
using Nina.Plugin.TargetStatus.Sequence;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    public class SequenceStatusTests {

        #region Fakes (real NINA base classes, so the builder walks genuine containers)

        private sealed class FakeInstruction : SequenceItem {
            public FakeInstruction(string name) { Name = name; }
            public double ExposureTime { get; set; }
            public override Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) => Task.CompletedTask;
            public override object Clone() => new FakeInstruction(Name);
        }

        /// <summary>Same property names as NINA's LoopCondition, which the detail reader looks for.</summary>
        private sealed class FakeLoop : SequenceCondition {
            public FakeLoop() { Name = "Loop For Iterations"; }
            public int Iterations { get; set; }
            public int CompletedIterations { get; set; }
            public override bool Check(ISequenceItem previousItem, ISequenceItem nextItem) => CompletedIterations < Iterations;
            public override object Clone() => new FakeLoop();
        }

        private static SequentialContainer Container(string name, params ISequenceItem[] items) {
            var c = new SequentialContainer { Name = name };
            foreach (var i in items) { c.Add(i); }
            return c;
        }

        #endregion

        #region Builder

        [Fact]
        public void Builder_WalksTreeInOrder_WithDepthKindAndDetail() {
            var exposure = new FakeInstruction("Take Exposure") { ExposureTime = 300 };
            var target = Container("M 31", new FakeInstruction("Slew"), exposure);
            target.Add(new FakeLoop { Iterations = 5, CompletedIterations = 2 });
            var root = Container("Root", Container("Start", new FakeInstruction("Cool Camera")), target);

            var rows = SequenceTreeBuilder.Build(root, new SequenceTreeBuilder.Options());

            Assert.Equal(new[] { "Start", "Cool Camera", "M 31", "Loop For Iterations", "Slew", "Take Exposure" }, rows.Select(r => r.Name));
            Assert.Equal(new[] { 0, 1, 0, 1, 1, 1 }, rows.Select(r => r.Depth));
            Assert.Equal(SequenceNodeKind.Container, rows[2].Kind);
            Assert.Equal(SequenceNodeKind.Condition, rows[3].Kind);
            Assert.Equal("2 / 5", rows[3].Detail);
            Assert.Equal("300s", rows[5].Detail);
            Assert.Same(exposure, rows[5].Entity);
        }

        [Fact]
        public void Builder_Options_HideConditionsAndDisabled() {
            var disabled = new FakeInstruction("Off") { Status = SequenceEntityStatus.DISABLED };
            var c = Container("T", new FakeInstruction("On"), disabled);
            c.Add(new FakeLoop { Iterations = 1 });
            var root = Container("Root", c);

            var rows = SequenceTreeBuilder.Build(root, new SequenceTreeBuilder.Options(IncludeConditionsAndTriggers: false, IncludeDisabled: false));

            Assert.Equal(new[] { "T", "On" }, rows.Select(r => r.Name));
        }

        [Fact]
        public void Builder_NullRoot_IsEmpty() {
            Assert.Empty(SequenceTreeBuilder.Build(null, null));
        }

        [Fact]
        public void FindRoot_WalksParents() {
            var leaf = new FakeInstruction("Leaf");
            var root = Container("Root", Container("Area", Container("Target", leaf)));
            Assert.Same(root, SequenceTreeBuilder.FindRoot(leaf));
        }

        #endregion

        #region Target Scheduler (fakes use TS's type and property names; the plugin reads them by name)

        public sealed class ProgressRowFake {
            public string Group { get; set; }
            public string ItemName { get; set; }
            public string FilterName { get; set; }
            public DateTime StartTime { get; set; }
            public DateTime EndTime { get; set; }
            public bool IsComplete { get; set; }
        }

        public sealed class ProgressFake { public List<ProgressRowFake> ProgressItemList { get; } = new(); }

        private sealed class PlanContainer : SequentialContainer { }

        private sealed class PlanSchedulerProgress : SequenceItem {
            public override Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) => Task.CompletedTask;
            public override object Clone() => new PlanSchedulerProgress();
        }

        private sealed class TargetSchedulerContainer : SequentialContainer {
            public ProgressFake SchedulerProgress { get; } = new();
            public SequentialContainer BeforeTargetContainer { get; } = new() { Name = "BeforeNewTarget" };
            public SequentialContainer AfterTargetContainer { get; } = new() { Name = "AfterEachTarget" }; // left empty: not shown
        }

        private static ProgressRowFake Row(string group, string item, string filter, DateTime start, DateTime? end = null) =>
            new() { Group = group, ItemName = item, FilterName = filter, StartTime = start, EndTime = end ?? default, IsComplete = end != null };

        [Fact]
        public void Builder_TargetScheduler_OneNodePerProjectAndTarget_PlanAndRunMerged() {
            var ts = new TargetSchedulerContainer { Name = "Target Scheduler Container", Status = SequenceEntityStatus.RUNNING };
            ts.BeforeTargetContainer.Add(new FakeInstruction("Run Autofocus"));
            var t0 = new DateTime(2026, 12, 11, 22, 0, 0);
            string m31 = $"Andromeda / M 31 : {t0:yyyy-MM-dd HH:mm:ss}", m33 = $"Triangulum / M 33 : {t0.AddMinutes(8):yyyy-MM-dd HH:mm:ss}";
            ts.SchedulerProgress.ProgressItemList.AddRange(new[] {
                Row(m31, "Slew", null, t0, t0.AddMinutes(2)),
                Row(m31, "TakeExposure", "Ha", t0.AddMinutes(2), t0.AddMinutes(7)),
                Row(m33, "TakeExposure", "R", t0.AddMinutes(8)), // TS is on this step now
            });

            // TS runs its per-target plan without adding it to Items: its steps already show from TS's log, so it's left out.
            var exposing = new FakeInstruction("Take Exposure") { ExposureTime = 60, Status = SequenceEntityStatus.RUNNING };
            var plan = new PlanContainer();
            plan.Add(new PlanSchedulerProgress { Name = "PlanSchedulerProgress" });
            plan.Add(exposing);
            plan.Status = SequenceEntityStatus.RUNNING;
            plan.AttachNewParent(ts);
            var root = Container("Root", Container("Targets", ts));

            // The plan: M 31 now and again later in the night, M 33 (one filter per visit), and NGC 7380 (its project from
            // TS's projects API).
            static PlannedExposure[] P(params (string F, double E, int N)[] p) => p.Select(x => new PlannedExposure(x.F, x.E, x.N)).ToArray();
            var forecast = TsForecast.Empty(null).Merge(new[] {
                new ForecastEntry("M 31", false, t0, t0.AddMinutes(8), null, "a", plan: P(("Ha", 300, 1))),
                new ForecastEntry("M 33", false, t0.AddMinutes(8), t0.AddMinutes(30), null, "b", plan: P(("R", 60, 10))),
                new ForecastEntry("M 33", false, t0.AddMinutes(30), t0.AddMinutes(45), null, "b", plan: P(("G", 60, 10))),
                new ForecastEntry("M 33", false, t0.AddMinutes(45), t0.AddHours(1), null, "b", plan: P(("B", 60, 10))),
                new ForecastEntry("NGC 7380", false, t0.AddHours(1), t0.AddHours(3), null, "c", "Wizard", P(("OIII", 300, 6))),
                new ForecastEntry("M 31", false, t0.AddHours(3), t0.AddHours(4), null, "a", plan: P(("Ha", 300, 10), ("OIII", 300, 5))),
            }, t0);
            var now = t0.AddMinutes(10);

            var rows = SequenceTreeBuilder.Build(root, new SequenceTreeBuilder.Options(
                RunningItems: new ISequenceItem[] { exposing, plan }, Forecast: forecast, Now: now));

            Assert.Equal(new[] {
                "Targets", "Target Scheduler Container",                              // 0 1
                "Before New Target", "Run Autofocus",                                 // 2 3
                "Andromeda", "M 31", "Ha", "OIII", "Steps", "Slew", "TakeExposure",   // 4..10
                "Triangulum", "M 33", "R", "G", "B", "Steps", "TakeExposure",         // 11..17
                "Wizard", "NGC 7380", "OIII",                                         // 18..20
            }, rows.Select(r => r.Name));
            Assert.Equal(new[] { 0, 1, 2, 3, 2, 3, 4, 4, 4, 5, 5, 2, 3, 4, 4, 4, 4, 5, 2, 3, 4 }, rows.Select(r => r.Depth));
            Assert.DoesNotContain(rows, r => ReferenceEquals(r.Entity, plan) || ReferenceEquals(r.Entity, exposing));

            var andromeda = rows[4];
            Assert.Equal(SequenceEntityStatus.CREATED, andromeda.Status); // M 31 is planned again later
            Assert.Equal("1 target", andromeda.Detail);
            var m31Row = rows[5];
            Assert.True(m31Row.IsTarget);
            Assert.Equal("Ha 11×300s · OIII 5×300s", m31Row.Detail);           // every visit tonight summed
            Assert.Equal("plan 22:00–02:00", m31Row.PlanText);                 // planned (preview) ...
            Assert.Equal("22:00–22:07", m31Row.FixedTimeText);                 // ... and actual (log), apart
            Assert.Same(NightIcons.Target, m31Row.Icon);
            Assert.True(rows[4].SeparatorAbove);                               // project
            Assert.False(m31Row.SeparatorAbove);                               // first target of its project
            Assert.Equal("300s", rows[6].Detail);
            Assert.Equal("plan 11", rows[6].PlanText);
            Assert.Equal("1 taken", rows[6].FixedTimeText);
            Assert.Equal(SequenceEntityStatus.CREATED, rows[6].Status);
            Assert.Equal("plan 5", rows[7].PlanText);
            Assert.Equal("0 taken", rows[7].FixedTimeText);
            Assert.True(rows[8].StartCollapsed);                               // Steps: folded
            Assert.Equal("2 steps", rows[8].Detail);
            Assert.Same(NightIcons.Slew, rows[9].Icon);
            Assert.Same(NightIcons.Exposure, rows[10].Icon);

            Assert.Equal(SequenceEntityStatus.RUNNING, rows[11].Status);       // project of the target being imaged
            Assert.Equal(SequenceEntityStatus.RUNNING, rows[12].Status);
            Assert.Equal("R 10×60s · G 10×60s · B 10×60s", rows[12].Detail);   // the whole night, not just the next visit
            Assert.Equal("plan 22:08–23:00", rows[12].PlanText);
            Assert.Equal("since 22:08", rows[12].FixedTimeText);
            Assert.Equal(SequenceEntityStatus.RUNNING, rows[13].Status);       // exposing R now
            Assert.Equal("plan 10", rows[13].PlanText);
            Assert.Equal("0 taken", rows[13].FixedTimeText);
            Assert.Equal("R", rows[17].Detail);                                // a single step: no count
            Assert.Equal(SequenceEntityStatus.CREATED, rows[14].Status);
            Assert.Equal(SequenceEntityStatus.RUNNING, rows[17].Status);
            Assert.Equal(SequenceEntityStatus.CREATED, rows[19].Status);
            Assert.Equal("OIII 6×300s", rows[19].Detail);
            Assert.Equal("", rows[19].FixedTimeText);                          // not run yet: nothing actual

            // Rows keep their identity between polls (fold state survives).
            var again = SequenceTreeBuilder.Build(root, new SequenceTreeBuilder.Options(
                RunningItems: new ISequenceItem[] { exposing, plan }, Forecast: forecast, Now: now));
            Assert.Equal(rows.Select(r => r.Entity), again.Select(r => r.Entity));

            var tracker = new SequenceTracker();
            tracker.Apply(rows, now, running: true);
            Assert.Equal(1, tracker.TotalInstructions); // only the event container's; TS's night isn't counted
        }

        [Fact]
        public void Builder_TargetScheduler_NoSpinnerWhenSequenceIsNotRunning() {
            var ts = new TargetSchedulerContainer { Name = "Target Scheduler Container", Status = SequenceEntityStatus.RUNNING }; // left so by NINA
            var t0 = new DateTime(2026, 12, 12, 1, 0, 0);
            ts.SchedulerProgress.ProgressItemList.Add(Row($"M31 / M 31 : {t0:yyyy-MM-dd HH:mm:ss}", "TakeExposure", "R", t0)); // unfinished
            var forecast = TsForecast.Empty(null).Merge(new[] { new ForecastEntry("M 31", false, t0, t0.AddHours(1), "R 12×60s") }, t0);

            var rows = SequenceTreeBuilder.Build(ts, new SequenceTreeBuilder.Options(Forecast: forecast, Now: t0.AddMinutes(30), Active: false));

            Assert.Equal(new[] { "M31", "M 31", "R", "Steps", "TakeExposure" }, rows.Select(r => r.Name));
            Assert.DoesNotContain(rows, r => r.Status == SequenceEntityStatus.RUNNING); // even inside its planned window
            Assert.Equal(SequenceEntityStatus.CREATED, SequenceTreeBuilder.Displayed(ts.Status, sequenceRunning: false));
            Assert.Equal(SequenceEntityStatus.RUNNING, SequenceTreeBuilder.Displayed(ts.Status, sequenceRunning: true));

            // Folded while idle; unfolds when the sequence runs again and TS images it.
            var feed = new SequenceTracker { FollowRunning = false };
            feed.Apply(rows, t0.AddMinutes(30));
            Assert.False(feed.Nodes[1].IsExpanded);
            feed.Apply(SequenceTreeBuilder.Build(ts, new SequenceTreeBuilder.Options(Forecast: forecast, Now: t0.AddMinutes(31))), t0.AddMinutes(31), running: true);
            Assert.Equal(SequenceEntityStatus.RUNNING, feed.Nodes[1].Status);
            Assert.True(feed.Nodes[1].IsExpanded);
        }

        [Fact]
        public void Forecast_ParsesTsPreview_AndPlannedTargetsShowUnderTheirProject() {
            // Shape from Target Scheduler's API docs (GET /ts/v0/profiles/{id}/preview).
            const string json = @"[
              { ""Id"": null, ""Name"": null, ""WaitPeriod"": true, ""StartTime"": ""2026-12-11T21:00:00"", ""EndTime"": ""2026-12-11T22:00:00"", ""ExposurePlan"": [] },
              { ""Id"": ""a"", ""Name"": ""M 31"", ""WaitPeriod"": false, ""StartTime"": ""2026-12-11T22:00:00"", ""EndTime"": ""2026-12-11T23:40:00"",
                ""ExposurePlan"": [ { ""FilterName"": ""Ha"", ""Exposure"": 300, ""Count"": 20 }, { ""FilterName"": ""OIII"", ""Exposure"": 300.0, ""Count"": 10 } ],
                ""NewFieldTsMightAdd"": 1 },
              { ""Id"": ""b"", ""Name"": ""NGC 7380"", ""WaitPeriod"": false, ""StartTime"": ""2026-12-11T23:40:00"", ""EndTime"": ""2026-12-12T02:15:00"",
                ""ExposurePlan"": [ { ""FilterName"": ""R"", ""Exposure"": 60, ""Count"": 30 } ] }
            ]";
            var entries = TsForecast.ParsePreview(json);
            Assert.Equal(new[] { "Wait", "M 31", "NGC 7380" }, entries.Select(e => e.Name));
            Assert.True(entries[0].IsWait);
            Assert.Equal("a", entries[1].TargetId);
            Assert.Equal("Ha 20×300s · OIII 10×300s", entries[1].Exposures);
            Assert.Equal(new DateTime(2026, 12, 12, 2, 15, 0), entries[2].End);

            // Projects API: GET /profiles/{id}/projects, then /projects/{id}/targets for the active ones.
            const string projects = @"[ { ""Id"": ""P1"", ""Name"": ""Andromeda"", ""State"": ""Active"" },
                                         { ""Id"": ""P2"", ""Name"": ""Wizard"", ""State"": ""Active"" },
                                         { ""Id"": ""P3"", ""Name"": ""Old"", ""State"": ""Closed"" } ]";
            var asked = new List<string>();
            var map = TsForecast.ParseTargetProjects(projects, id => {
                asked.Add(id);
                return id == "P1" ? @"[ { ""Id"": ""A"", ""Name"": ""M 31"" } ]" : @"[ { ""Id"": ""b"", ""Name"": ""NGC 7380"" } ]";
            });
            Assert.Equal(new[] { "P1", "P2" }, asked);
            entries = entries.Select(e => e.TargetId != null && map.TryGetValue(e.TargetId, out var p) ? e.WithProject(p) : e).ToList();
            Assert.Equal("Andromeda", entries[1].Project); // ids compare case-insensitively

            var forecast = TsForecast.Empty(null).Merge(entries, new DateTime(2026, 12, 11, 20, 59, 0));
            var ts = new TargetSchedulerContainer { Name = "Target Scheduler Container", Status = SequenceEntityStatus.RUNNING };
            var rows = SequenceTreeBuilder.Build(ts, new SequenceTreeBuilder.Options(Forecast: forecast, Now: new DateTime(2026, 12, 11, 22, 30, 0)));

            Assert.Equal(new[] { "Andromeda", "M 31", "Ha", "OIII", "Wizard", "NGC 7380", "R" }, rows.Select(r => r.Name));
            // Inside its planned window but TS hasn't started it: not running (the clock alone never shows a spinner).
            Assert.Equal(SequenceEntityStatus.CREATED, rows[1].Status);
            Assert.Equal("plan 20", rows[2].PlanText);
            Assert.Equal("0 taken", rows[2].FixedTimeText);
            Assert.Equal("plan 23:40–02:15", rows[5].PlanText);
            Assert.Equal("", rows[5].FixedTimeText);
            Assert.All(rows, r => Assert.True(r.IsHistory));
        }

        [Fact]
        public void Forecast_PlannedTargetTimePassedWithoutImaging_IsSkipped() {
            var t0 = new DateTime(2026, 12, 11, 22, 0, 0);
            var forecast = TsForecast.Empty(null).Merge(new[] { new ForecastEntry("M 45", false, t0, t0.AddHours(1), null) }, t0);
            var ts = new TargetSchedulerContainer { Name = "Target Scheduler Container", Status = SequenceEntityStatus.RUNNING };
            var rows = SequenceTreeBuilder.Build(ts, new SequenceTreeBuilder.Options(Forecast: forecast, Now: t0.AddHours(2)));
            Assert.Equal(new[] { "Other targets", "M 45" }, rows.Select(r => r.Name));
            Assert.Equal(SequenceEntityStatus.SKIPPED, rows[1].Status);
            Assert.Equal(SequenceEntityStatus.SKIPPED, rows[0].Status);
        }

        /// <summary>Like TS's own types: an observable progress list whose rows raise PropertyChanged when finished.</summary>
        private static class Live {
            public sealed class Row : INotifyPropertyChanged {
                private bool complete;
                public string Group { get; set; }
                public string ItemName { get; set; }
                public string FilterName { get; set; }
                public DateTime StartTime { get; set; }
                public DateTime EndTime { get; set; }
                public bool IsComplete { get => complete; set { complete = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null)); } }
                public event PropertyChangedEventHandler PropertyChanged;
            }

            public sealed class Progress { public ObservableCollection<Row> ProgressItemList { get; } = new(); }

            public sealed class TargetSchedulerContainer : SequentialContainer {
                public Progress SchedulerProgress { get; } = new();
                public SequentialContainer BeforeTargetContainer { get; } = new() { Name = "BeforeNewTarget" };
            }
        }

        [Fact]
        public void Feed_UpdatesFromTsChangeNotifications_WithoutPolling() {
            Exception failure = null;
            var thread = new Thread(() => {
                try {
                    var ts = new Live.TargetSchedulerContainer { Name = "Target Scheduler Container", Status = SequenceEntityStatus.RUNNING };
                    var autofocus = new FakeInstruction("Run Autofocus");
                    ts.BeforeTargetContainer.Add(autofocus);
                    var feed = new TsContainerFeed(ts);
                    feed.RebuildNow();
                    Assert.False(feed.IsRebuildPending);
                    Assert.Equal(new[] { "Before New Target", "Run Autofocus" }, feed.Tracker.Nodes.Select(n => n.Name));

                    // TS starts a step: its list raises CollectionChanged.
                    var t0 = new DateTime(2026, 12, 12, 1, 0, 0);
                    var row = new Live.Row { Group = $"M31 / M 31 : {t0:yyyy-MM-dd HH:mm:ss}", ItemName = "TakeExposure", FilterName = "R", StartTime = t0 };
                    ts.SchedulerProgress.ProgressItemList.Add(row);
                    Assert.True(feed.IsRebuildPending);
                    feed.RebuildNow();
                    Assert.Equal(new[] { "Before New Target", "Run Autofocus", "M31", "M 31", "R", "Steps", "TakeExposure" }, feed.Tracker.Nodes.Select(n => n.Name));

                    // TS finishes the step: the row raises PropertyChanged.
                    row.EndTime = t0.AddMinutes(1);
                    row.IsComplete = true;
                    Assert.True(feed.IsRebuildPending);
                    feed.RebuildNow();
                    Assert.Equal(SequenceEntityStatus.FINISHED, feed.Tracker.Nodes[6].Status);

                    // A NINA item in an event container changes status.
                    autofocus.Status = SequenceEntityStatus.FAILED;
                    Assert.True(feed.IsRebuildPending);
                    feed.RebuildNow();
                    Assert.Equal(SequenceEntityStatus.FAILED, feed.Tracker.Nodes[1].Status);

                    // After teardown nothing is watched.
                    feed.Detach();
                    Assert.Equal(0, feed.WatchCount);
                    ts.SchedulerProgress.ProgressItemList.Add(new Live.Row { Group = row.Group, ItemName = "TakeExposure", StartTime = t0 });
                    Assert.False(feed.IsRebuildPending);
                } catch (Exception ex) {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) { throw new Exception("feed test failed", failure); }
        }

        [Theory]
        [InlineData("M31 / M 31 : 2026-12-12 01:01:13", "M31", "M 31")]
        [InlineData("Deep / Wide / NGC 7000 : 2026-12-12 01:01:13", "Deep / Wide", "NGC 7000")]
        [InlineData("M 31", null, "M 31")]
        public void NightPlan_ParsesTsGroupText(string group, string project, string target) {
            var parsed = NightPlan.ParseGroup(group);
            Assert.Equal((project, target), parsed);
        }

        [Fact]
        public void PreviewUrl_PassesNowAsStartTime() {
            var url = TsPreviewClient.PreviewUrl(8188, "ca1c068d-86ad-4972-a4b3-6a14477a1d95", new DateTime(2026, 12, 12, 0, 29, 5));
            Assert.Equal("http://localhost:8188/ts/v0/profiles/ca1c068d-86ad-4972-a4b3-6a14477a1d95/preview?startTime=2026-12-12T00%3A29%3A05", url);
        }

        [Fact]
        public void Forecast_Merge_DropsAPreviewOfTheWrongNight() {
            // A preview that started tomorrow afternoon (TS's default without startTime) is replaced, not kept.
            var now = new DateTime(2026, 12, 12, 0, 30, 0);
            var wrong = TsForecast.Empty(null).Merge(new[] { new ForecastEntry("M 31", false, now.AddHours(16), now.AddHours(17), null) }, now);
            var right = wrong.Merge(new[] { new ForecastEntry("M 45", false, now, now.AddHours(2), null) }, now.AddMinutes(1));
            Assert.Equal(new[] { "M 45" }, right.Entries.Select(e => e.Name));
        }

        [Fact]
        public void Forecast_Merge_KeepsEarlierPartOfTheNight() {
            var t = new DateTime(2026, 12, 11, 21, 0, 0);
            var first = TsForecast.Empty(null).Merge(new[] {
                new ForecastEntry("A", false, t, t.AddHours(1), null),
                new ForecastEntry("B", false, t.AddHours(1), t.AddHours(3), null),
            }, t);
            // Later preview (TS re-planned at 22:10): starts now, so A (done) is kept and B is replaced.
            var second = first.Merge(new[] {
                new ForecastEntry("B", false, t.AddMinutes(70), t.AddHours(2.5), null),
                new ForecastEntry("C", false, t.AddHours(2.5), t.AddHours(4), null),
            }, t.AddMinutes(70));
            Assert.Equal(new[] { "A", "B", "C" }, second.Entries.Select(e => e.Name));
            Assert.Same(first.Key, second.Key);
            Assert.Null(second.Message);
        }

        #endregion

        #region Tracker

        private sealed class Ent { public string N; public override string ToString() => N; }

        private static readonly DateTime T0 = new(2026, 12, 11, 21, 0, 0);

        private static NodeSnapshot Snap(Ent e, int depth, SequenceNodeKind kind, SequenceEntityStatus status, bool target = false) =>
            new(e, depth, kind, e.N, status, IsTarget: target);

        /// <summary>Area › Target › (Slew, Expose, Dither).</summary>
        private sealed class Night {
            public readonly Ent Area = new() { N = "Target area" }, Target = new() { N = "M 31" };
            public readonly Ent Slew = new() { N = "Slew" }, Expose = new() { N = "Expose" }, Dither = new() { N = "Dither" };

            public List<NodeSnapshot> At(SequenceEntityStatus slew, SequenceEntityStatus expose, SequenceEntityStatus dither) {
                var running = new[] { slew, expose, dither }.Any(s => s == SequenceEntityStatus.RUNNING);
                var allDone = new[] { slew, expose, dither }.All(s => s == SequenceEntityStatus.FINISHED);
                var parent = running ? SequenceEntityStatus.RUNNING : allDone ? SequenceEntityStatus.FINISHED : SequenceEntityStatus.CREATED;
                return new List<NodeSnapshot> {
                    Snap(Area, 0, SequenceNodeKind.Container, parent),
                    Snap(Target, 1, SequenceNodeKind.Container, parent, target: true),
                    Snap(Slew, 2, SequenceNodeKind.Instruction, slew),
                    Snap(Expose, 2, SequenceNodeKind.Instruction, expose),
                    Snap(Dither, 2, SequenceNodeKind.Instruction, dither),
                };
            }
        }

        [Fact]
        public void Builder_TargetSchedulerBlock_MergesRepeatedStepsIntoOneRow() {
            // TS logs one row per exposure; built from the TS container itself, as the Sequence panel block does.
            var ts = new TargetSchedulerContainer { Name = "Target Scheduler Container", Status = SequenceEntityStatus.RUNNING };
            var t0 = new DateTime(2026, 12, 12, 1, 1, 13);
            var log = ts.SchedulerProgress.ProgressItemList;
            log.Add(new ProgressRowFake { Group = "M31 / M 31 : 2026-12-12 01:01:13", ItemName = "Slew", StartTime = t0, EndTime = t0.AddSeconds(5), IsComplete = true });
            log.Add(new ProgressRowFake { Group = "M31 / M 31 : 2026-12-12 01:01:13", ItemName = "SwitchFilter", FilterName = "R", StartTime = t0.AddSeconds(5), EndTime = t0.AddSeconds(6), IsComplete = true });
            for (int i = 0; i < 12; i++) {
                var s = t0.AddSeconds(6 + 60 * i);
                log.Add(new ProgressRowFake { Group = "M31 / M 31 : 2026-12-12 01:01:13", ItemName = "TakeExposure", FilterName = "R", StartTime = s, EndTime = s.AddSeconds(60), IsComplete = true });
            }
            log.Add(new ProgressRowFake { Group = "M31 / M 31 : 2026-12-12 01:01:13", ItemName = "SwitchFilter", FilterName = "G", StartTime = t0.AddSeconds(726), EndTime = t0.AddSeconds(727), IsComplete = true });
            log.Add(new ProgressRowFake { Group = "M31 / M 31 : 2026-12-12 01:01:13", ItemName = "TakeExposure", FilterName = "G", StartTime = t0.AddSeconds(727), EndTime = t0.AddSeconds(787), IsComplete = true });
            log.Add(new ProgressRowFake { Group = "M31 / M 31 : 2026-12-12 01:01:13", ItemName = "TakeExposure", FilterName = "G", StartTime = t0.AddSeconds(787) });

            var rows = SequenceTreeBuilder.Build(ts, new SequenceTreeBuilder.Options());

            // No plan fetched: the filter rows come from what was taken. Repeated steps are folded groups showing how many.
            var expected = new List<string> { "M31", "M 31", "R", "G", "Steps", "Slew", "SwitchFilter", "TakeExposure" };
            expected.AddRange(Enumerable.Range(1, 12).Select(i => $"#{i}"));
            expected.AddRange(new[] { "SwitchFilter", "TakeExposure", "#1", "#2" });
            Assert.Equal(expected, rows.Select(r => r.Name));
            var depths = new List<int> { 0, 1, 2, 2, 2, 3, 3, 3 };
            depths.AddRange(Enumerable.Repeat(4, 12));
            depths.AddRange(new[] { 3, 3, 4, 4 });
            Assert.Equal(depths, rows.Select(r => r.Depth));

            Assert.Equal("12 taken", rows[2].FixedTimeText);
            Assert.Null(rows[2].PlanText);
            Assert.Equal(SequenceEntityStatus.FINISHED, rows[2].Status);
            Assert.Equal(SequenceEntityStatus.RUNNING, rows[3].Status); // exposing G now
            Assert.Null(rows[1].Detail);                                // no plan fetched

            var rGroup = rows[7];
            Assert.Equal(SequenceNodeKind.Container, rGroup.Kind);
            Assert.True(rGroup.StartCollapsed);
            Assert.False(rGroup.ExpandWhenRunning);
            Assert.Equal("R · 12", rGroup.Detail);                      // child count
            Assert.Equal(SequenceEntityStatus.FINISHED, rGroup.Status);
            Assert.Equal(t0.AddSeconds(6), rGroup.StartTime);
            Assert.Equal(t0.AddSeconds(726), rGroup.EndTime);
            Assert.Equal(t0.AddSeconds(66), rows[9].StartTime);          // #2: its own times
            Assert.Equal(t0.AddSeconds(126), rows[9].EndTime);
            Assert.Same(NightIcons.Exposure, rows[9].Icon);

            var gGroup = rows[21];
            Assert.Equal("G · 2", gGroup.Detail);
            Assert.Equal(SequenceEntityStatus.RUNNING, gGroup.Status);
            Assert.Equal(SequenceEntityStatus.FINISHED, rows[22].Status);
            Assert.Equal(SequenceEntityStatus.RUNNING, rows[23].Status);
            Assert.Null(rows[23].EndTime);

            // The group keeps its identity (and fold state) while it grows; a new child row appears.
            var feed = new SequenceTracker { FollowRunning = false };
            feed.Apply(rows, t0.AddSeconds(800), running: true);
            var growing = feed.Nodes[21];
            Assert.False(growing.IsExpanded);
            log.Add(new ProgressRowFake { Group = "M31 / M 31 : 2026-12-12 01:01:13", ItemName = "TakeExposure", FilterName = "G", StartTime = t0.AddSeconds(847) });
            log[^2].IsComplete = true;
            feed.Apply(SequenceTreeBuilder.Build(ts, new SequenceTreeBuilder.Options()), t0.AddSeconds(850), running: true);
            Assert.Equal(25, feed.Nodes.Count);
            Assert.Same(growing, feed.Nodes[21]);
            Assert.Equal("G · 3", growing.Detail);
            Assert.False(growing.IsExpanded);                           // stays folded while running
            Assert.Equal("#3", feed.Nodes[24].Name);
            Assert.False(feed.Nodes[24].IsVisible);
        }

        [Fact]
        public void Tracker_MarksCurrentRunningLeaf_AndCountsProgress() {
            var n = new Night();
            var t = new SequenceTracker();
            t.Apply(n.At(SequenceEntityStatus.FINISHED, SequenceEntityStatus.RUNNING, SequenceEntityStatus.CREATED), T0, running: true, "Night");

            var current = t.Nodes.Single(x => x.IsCurrent);
            Assert.Equal("Expose", current.Name);
            Assert.Equal(SequenceEntityStatus.RUNNING, current.Status);
            Assert.Equal("M 31 › Expose", t.CurrentText);
            Assert.Equal(3, t.TotalInstructions);
            Assert.Equal(1, t.FinishedInstructions);
            Assert.Equal(100.0 / 3, t.ProgressPercent, 3);
            Assert.Equal("Running", t.StatusKind);
            Assert.Equal("Night", t.Title);
        }

        [Fact]
        public void Tracker_KeepsRowInstances_AndRecordsTimings() {
            var n = new Night();
            var t = new SequenceTracker();
            t.Apply(n.At(SequenceEntityStatus.FINISHED, SequenceEntityStatus.CREATED, SequenceEntityStatus.CREATED), T0, running: true);
            var expose = t.Nodes[3];

            t.Apply(n.At(SequenceEntityStatus.FINISHED, SequenceEntityStatus.RUNNING, SequenceEntityStatus.CREATED), T0.AddMinutes(1), running: true);
            Assert.Same(expose, t.Nodes[3]);
            Assert.Equal("21:01 · 0s", expose.TimeText);

            t.Apply(n.At(SequenceEntityStatus.FINISHED, SequenceEntityStatus.FINISHED, SequenceEntityStatus.RUNNING), T0.AddMinutes(6), running: true);
            Assert.Equal("21:01 · 5m 00s", expose.TimeText);
            Assert.False(expose.IsCurrent);
            Assert.True(t.Nodes[4].IsCurrent);
        }

        [Fact]
        public void Tracker_InsertedItem_KeepsExistingRowsAndFoldState() {
            var n = new Night();
            var t = new SequenceTracker();
            var snaps = n.At(SequenceEntityStatus.CREATED, SequenceEntityStatus.CREATED, SequenceEntityStatus.CREATED);
            t.Apply(snaps, T0);
            var targetRow = t.Nodes[1];
            targetRow.IsExpanded = false;
            Assert.False(t.Nodes[2].IsVisible);

            var extra = new Ent { N = "Autofocus" };
            snaps.Insert(3, Snap(extra, 2, SequenceNodeKind.Instruction, SequenceEntityStatus.CREATED));
            t.Apply(snaps, T0);

            Assert.Equal(6, t.Nodes.Count);
            Assert.Same(targetRow, t.Nodes[1]);
            Assert.Equal("Autofocus", t.Nodes[3].Name);
            Assert.False(t.Nodes[1].IsExpanded);
            Assert.All(t.Nodes.Skip(2), x => Assert.False(x.IsVisible));

            targetRow.IsExpanded = true;
            Assert.All(t.Nodes, x => Assert.True(x.IsVisible));
        }

        [Fact]
        public void Tracker_FoldedRunningItem_HighlightsNearestVisibleAncestor() {
            var n = new Night();
            var t = new SequenceTracker();
            t.Apply(n.At(SequenceEntityStatus.FINISHED, SequenceEntityStatus.RUNNING, SequenceEntityStatus.CREATED), T0, running: true);
            Assert.True(t.Nodes[3].IsHighlighted);

            t.Nodes[1].IsExpanded = false;
            Assert.True(t.Nodes[3].IsCurrent);
            Assert.False(t.Nodes[3].IsHighlighted);
            Assert.True(t.Nodes[1].IsHighlighted);
            Assert.Single(t.Nodes, x => x.IsHighlighted);

            t.Nodes[1].IsExpanded = true;
            Assert.True(t.Nodes[3].IsHighlighted);
            Assert.False(t.Nodes[1].IsHighlighted);
        }

        [Fact]
        public void Tracker_CollapseFinished_FoldsContainerWhenItFinishes() {
            var n = new Night();
            var t = new SequenceTracker { CollapseFinished = true };
            t.Apply(n.At(SequenceEntityStatus.FINISHED, SequenceEntityStatus.FINISHED, SequenceEntityStatus.RUNNING), T0, running: true);
            Assert.True(t.Nodes[1].IsExpanded);

            t.Apply(n.At(SequenceEntityStatus.FINISHED, SequenceEntityStatus.FINISHED, SequenceEntityStatus.FINISHED), T0.AddMinutes(1), running: false);
            Assert.False(t.Nodes[1].IsExpanded);
            Assert.False(t.Nodes[2].IsVisible);
            Assert.Equal("Complete", t.StatusKind);
        }

        [Fact]
        public void Tracker_DisabledContainer_ExcludedFromProgress() {
            var a = new Ent { N = "A" }; var off = new Ent { N = "Off" }; var inner = new Ent { N = "Inner" }; var b = new Ent { N = "B" };
            var t = new SequenceTracker();
            t.Apply(new List<NodeSnapshot> {
                Snap(a, 0, SequenceNodeKind.Instruction, SequenceEntityStatus.FINISHED),
                Snap(off, 0, SequenceNodeKind.Container, SequenceEntityStatus.DISABLED),
                Snap(inner, 1, SequenceNodeKind.Instruction, SequenceEntityStatus.CREATED),
                Snap(b, 0, SequenceNodeKind.Instruction, SequenceEntityStatus.FAILED),
            }, T0);
            Assert.Equal(2, t.TotalInstructions);
            Assert.Equal(1, t.FailedInstructions);
            Assert.All(t.Nodes, x => Assert.False(x.HasFailedDescendant)); // B failed at the top level: no container holds it
            Assert.Equal(100, t.ProgressPercent);
            Assert.Contains("1 failed", t.ProgressText);
        }

        [Fact]
        public void Tracker_RunEnds_ReportsEndedOrFailed() {
            var n = new Night();
            var t = new SequenceTracker();
            t.Apply(n.At(SequenceEntityStatus.RUNNING, SequenceEntityStatus.CREATED, SequenceEntityStatus.CREATED), T0, running: true);
            t.Apply(n.At(SequenceEntityStatus.FINISHED, SequenceEntityStatus.CREATED, SequenceEntityStatus.CREATED), T0.AddHours(2), running: false);
            Assert.Equal("Ended", t.StatusKind);
            Assert.Equal("21:00 – 23:00 · 2h 00m", t.StatusDetail);
            Assert.Null(t.CurrentText);

            t.Apply(n.At(SequenceEntityStatus.FINISHED, SequenceEntityStatus.FAILED, SequenceEntityStatus.CREATED), T0.AddHours(2), running: false);
            Assert.Equal("Failed", t.StatusKind);
            Assert.True(t.Nodes[0].HasFailedDescendant);
            Assert.True(t.Nodes[1].HasFailedDescendant);
        }

        [Fact]
        public void Tracker_LoopReset_ClearsTimings() {
            var n = new Night();
            var t = new SequenceTracker();
            t.Apply(n.At(SequenceEntityStatus.RUNNING, SequenceEntityStatus.CREATED, SequenceEntityStatus.CREATED), T0, running: true);
            t.Apply(n.At(SequenceEntityStatus.FINISHED, SequenceEntityStatus.RUNNING, SequenceEntityStatus.CREATED), T0.AddMinutes(1), running: true);
            Assert.NotNull(t.Nodes[2].TimeText);
            t.Apply(n.At(SequenceEntityStatus.CREATED, SequenceEntityStatus.CREATED, SequenceEntityStatus.CREATED), T0.AddMinutes(2), running: true);
            Assert.Null(t.Nodes[2].TimeText);
        }

        #endregion
    }
}
