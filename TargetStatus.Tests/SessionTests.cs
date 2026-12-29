using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Session;
using OxyPlot;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    public class SessionTests {
        private static readonly DateTime Day = new(2026, 12, 21);
        /// <summary>Hours after midnight of 21 Dec: 18 = 18:00, 30 = 06:00 the next morning.</summary>
        private static DateTime H(double hours) => Day.AddHours(hours);
        private static readonly NightTwilight Twilight = new(new DarkPeriod(H(17.5), H(30.5)), new DarkPeriod(H(18), H(30)), new DarkPeriod(H(18.5), H(29.5)));
        private static readonly ChartColors Dark = new(OxyColors.White, OxyColors.Black, OxyColors.Gray, OxyColors.Orange);

        private static ExposureRecord Frame(double at, string filter = "Ha", double seconds = 300, string target = "M 42", string project = null, double? hfr = 2.1) =>
            new() { Start = H(at), End = H(at).AddSeconds(seconds), Filter = filter, ExposureSeconds = seconds, Target = target, Project = project, Hfr = hfr };

        private static ActivitySpan Span(double from, double to, ActivityKind kind, string label = null) =>
            new() { Start = H(from), End = H(to), Kind = kind, Label = label ?? kind.ToString() };

        #region Classifier

        [Theory]
        [InlineData("RunAutofocus", "Run Autofocus", ActivityKind.Focusing)]
        [InlineData("AutofocusAfterExposures", "AF After # Exposures", ActivityKind.Focusing)]
        [InlineData("DitherAfterExposures", "Dither after exposures", ActivityKind.Dithering)]
        [InlineData("MeridianFlipTrigger", "Meridian Flip", ActivityKind.MeridianFlip)]
        [InlineData("CenterAfterDriftTrigger", "Center After Drift", ActivityKind.Centering)]
        [InlineData("CenterAndRotate", "Slew, center and rotate", ActivityKind.Centering)]
        [InlineData("SlewScopeToRaDec", "Slew to Ra/Dec", ActivityKind.Slewing)]
        [InlineData("ParkScope", "Park Scope", ActivityKind.Slewing)]
        [InlineData("SlewDomeAzimuth", "Slew dome", ActivityKind.Other)]
        [InlineData("WaitUntilSafe", "Wait until safe", ActivityKind.Unsafe)]
        [InlineData("WaitForTime", "Wait for Time", ActivityKind.Waiting)]
        [InlineData("TakeExposure", "Take Exposure", ActivityKind.Exposing)]
        [InlineData("PlanTakeExposure", "Take Exposure", ActivityKind.Exposing)]
        [InlineData("TrainedFlatExposure", "Trained Flat", ActivityKind.Calibration)]
        [InlineData("StartGuiding", "Start Guiding", ActivityKind.Guiding)]
        [InlineData("CoolCamera", "Cool Camera", ActivityKind.Camera)]
        [InlineData("ExternalScript", "External Script", ActivityKind.Other)]
        public void Classify_ByClassNameThenDisplayName(string type, string name, ActivityKind expected) {
            Assert.Equal(expected, ActivityClassifier.Classify(type, name).Kind);
        }

        [Fact]
        public void Classify_UnknownItem_IsOther_NamedAsItIs() {
            Assert.Equal((ActivityKind.Other, "Send to phone"), ActivityClassifier.Classify("PushoverInstruction", "Send to phone"));
            Assert.Equal("Target Scheduler planning", ActivityClassifier.Classify("TargetSchedulerContainer", "").Label);
        }

        [Fact]
        public void Classify_NonLightExposure_IsCalibration() {
            Assert.Equal(ActivityKind.Calibration, ActivityClassifier.ForImageType(ActivityKind.Exposing, "FLAT"));
            Assert.Equal(ActivityKind.Exposing, ActivityClassifier.ForImageType(ActivityKind.Exposing, "LIGHT"));
            Assert.Equal(ActivityKind.Exposing, ActivityClassifier.ForImageType(ActivityKind.Exposing, null));
        }

        [Fact]
        public void Pick_PrefersWhatMatters_FallbackWhenNothingRuns() {
            var picked = ActivityClassifier.Pick(new[] { new ActivitySample(ActivityKind.Exposing, "x"), new ActivitySample(ActivityKind.MeridianFlip, "flip") }, null);
            Assert.Equal(ActivityKind.MeridianFlip, picked.Kind);
            var fallback = new ActivitySample(ActivityKind.Other, "running");
            Assert.Same(fallback, ActivityClassifier.Pick(Array.Empty<ActivitySample>(), fallback));
        }

        #endregion

        #region Log

        [Fact]
        public void Record_ExtendsTheSameActivity_StartsTheNextWhereTheLastEnded() {
            var log = new SessionLog();
            Assert.True(log.Record(H(20), new ActivitySample(ActivityKind.Slewing, "Slew")));
            Assert.False(log.Record(H(20).AddSeconds(2), new ActivitySample(ActivityKind.Slewing, "Slew")));
            Assert.True(log.Record(H(20).AddSeconds(4), new ActivitySample(ActivityKind.Centering, "Center")));
            Assert.Equal(2, log.Activities.Count);
            Assert.Equal(H(20).AddSeconds(2), log.Activities[0].End);
            Assert.Equal(H(20).AddSeconds(2), log.Activities[1].Start);
        }

        [Fact]
        public void Record_AfterASilence_LeavesAHole() {
            var log = new SessionLog();
            log.Record(H(20), new ActivitySample(ActivityKind.Slewing, "Slew"));
            log.Record(H(20.5), new ActivitySample(ActivityKind.Slewing, "Slew")); // NINA was closed in between
            Assert.Equal(2, log.Activities.Count);
            Assert.Equal(H(20.5), log.Activities[1].Start);
        }

        [Fact]
        public void RecordSafety_OnlyUnsafeIsKept_AndContinues() {
            var log = new SessionLog();
            Assert.False(log.RecordSafety(H(20), true));
            Assert.False(log.RecordSafety(H(20), null));
            Assert.True(log.RecordSafety(H(21), false));
            Assert.False(log.RecordSafety(H(21).AddSeconds(2), false));
            Assert.Single(log.Unsafe);
            Assert.Equal(H(21).AddSeconds(2), log.Unsafe[0].End);
            Assert.True(log.HasContent);
        }

        [Fact]
        public void SetPlan_KeepsVisitsThatEndedBeforeTheFreshPlan() {
            var log = new SessionLog();
            log.SetPlan(new[] { new PlannedVisit { Target = "A", Start = H(19), End = H(20) }, new PlannedVisit { Target = "B", Start = H(20), End = H(23) } }, H(19));
            log.SetPlan(new[] { new PlannedVisit { Target = "C", Start = H(21), End = H(24) } }, H(21));
            Assert.Equal(new[] { "A", "C" }, log.Planned.Select(v => v.Target));
        }

        [Fact]
        public void NightOf_RunsNoonToNoon() {
            Assert.Equal(Day, SessionLog.NightOf(H(13)));
            Assert.Equal(Day, SessionLog.NightOf(H(27)));     // 03:00 next morning
            Assert.Equal(Day.AddDays(1), SessionLog.NightOf(H(36)));
        }

        [Fact]
        public void Store_RoundTrips_AndListsNights() {
            var folder = Path.Combine(Path.GetTempPath(), "ts-session-" + Guid.NewGuid());
            try {
                var store = new SessionStore(folder);
                var log = new SessionLog { Night = Day, ProfileName = "Home" };
                log.AddExposure(Frame(20));
                log.Activities.Add(Span(19, 19.5, ActivityKind.Focusing, "Autofocus"));
                store.Write(Day, SessionStore.Serialize(log));
                var back = store.Load(Day);
                Assert.Equal("Home", back.ProfileName);
                Assert.Equal(H(20), back.Exposures[0].Start);
                Assert.Equal(ActivityKind.Focusing, back.Activities[0].Kind);
                Assert.Equal(new[] { Day }, store.Nights());
                store.Prune(TimeSpan.FromDays(1), Day.AddDays(5));
                Assert.Empty(store.Nights());
            } finally {
                if (Directory.Exists(folder)) { Directory.Delete(folder, true); }
            }
        }

        private static string TempFolder() => Path.Combine(Path.GetTempPath(), "ts-session-" + Guid.NewGuid());

        [Fact]
        public void Store_KeepsTheSite_SoPastNightsAreDrawnWhereTheyWereImaged() {
            var log = new SessionLog { Night = Day, Site = new ObserverSite(31.5, -99.4, 600) };
            var back = SessionStore.Deserialize(SessionStore.Serialize(log));
            Assert.Equal(new ObserverSite(31.5, -99.4, 600), back.Site);
            Assert.Null(SessionStore.Deserialize(SessionStore.Serialize(new SessionLog { Night = Day })).Site);
        }

        [Fact]
        public void Recorder_ContinuesTonightsSavedRecord_AfterARestart() {
            var folder = TempFolder();
            try {
                var store = new SessionStore(folder);
                var tonight = SessionLog.NightOf(DateTime.Now);
                var saved = new SessionLog { Night = tonight };
                saved.AddExposure(Frame(20));
                store.Write(tonight, SessionStore.Serialize(saved));

                var recorder = new SessionRecorder(null, null, null, null, null, null, store);
                try {
                    Assert.Single(recorder.Log.Exposures);
                    Assert.Equal(tonight, recorder.Log.Night);
                } finally { recorder.Dispose(); }
                Assert.Single(store.Load(tonight).Exposures); // the last save on closing kept it
            } finally {
                if (Directory.Exists(folder)) { Directory.Delete(folder, true); }
            }
        }

        [Fact]
        public void Recorder_NeverOverwritesARecordItCantRead_ItMovesItAside() {
            var folder = TempFolder();
            try {
                var store = new SessionStore(folder);
                var tonight = SessionLog.NightOf(DateTime.Now);
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, $"{tonight:yyyy-MM-dd}.json"), "{ this is not json");

                var recorder = new SessionRecorder(null, null, null, null, null, null, store);
                try {
                    Assert.Empty(recorder.Log.Exposures);
                } finally { recorder.Dispose(); }

                var aside = Directory.GetFiles(folder, $"{tonight:yyyy-MM-dd}.unreadable-*.json");
                Assert.Single(aside);
                Assert.Equal("{ this is not json", File.ReadAllText(aside[0]));
                Assert.DoesNotContain(store.Nights(), n => n != tonight); // the set-aside copy isn't listed as a night
            } finally {
                if (Directory.Exists(folder)) { Directory.Delete(folder, true); }
            }
        }

        [Fact]
        public void NightEntry_SummarisesWhatWasDone() {
            var log = new SessionLog { Night = Day };
            log.AddExposure(Frame(20, target: "M 42"));
            log.AddExposure(Frame(21, target: "M 31"));
            var entry = NightEntry.Of(Day, log, tonight: false);
            Assert.Equal("Mon 21 Dec 2026", entry.Label);
            Assert.Equal("2 frames · 10m · M 42, M 31", entry.Details);
            Assert.StartsWith("Tonight", NightEntry.Of(Day, log, tonight: true).Label);
            Assert.Equal("could not be read", NightEntry.Of(Day, null, false).Details);
        }

        [Fact]
        public void ExposureStart_TakesLocalOrUtcMetadata_ElseNowMinusExposure() {
            var now = H(22);
            Assert.Equal(H(22).AddSeconds(-305), SessionRecorder.ExposureStart(H(22).AddSeconds(-305), 300, now));
            var utc = DateTime.SpecifyKind(H(22).AddSeconds(-305), DateTimeKind.Local).ToUniversalTime();
            Assert.Equal(H(22).AddSeconds(-305), SessionRecorder.ExposureStart(utc, 300, now));
            Assert.Equal(H(22).AddSeconds(-300), SessionRecorder.ExposureStart(null, 300, now));
            Assert.Equal(H(22).AddSeconds(-300), SessionRecorder.ExposureStart(H(10), 300, now)); // nonsense: ignored
        }

        #endregion

        #region Layout

        [Fact]
        public void Layout_ActivitiesBetweenFrames_GapsInTheDark_WithReasons() {
            var log = new SessionLog { Night = Day };
            log.Activities.Add(Span(18, 19, ActivityKind.Stopped, "Sequence not running"));
            log.Activities.Add(Span(19, 19.25, ActivityKind.Slewing, "Slewing"));
            log.Activities.Add(Span(19.25, 20, ActivityKind.Exposing, "Exposing"));
            log.Activities.Add(Span(20, 20.1, ActivityKind.Focusing, "Autofocus"));
            log.AddExposure(Frame(19.25, seconds: 1800));
            log.AddExposure(Frame(19.75, seconds: 900));

            var n = SessionLayout.Build(log, Twilight, H(21), live: true);

            Assert.Contains(n.Idle, i => i.Kind == ActivityKind.Slewing && i.Start == H(19) && i.End == H(19.25) && !i.IsGap);
            Assert.Contains(n.Idle, i => i.Kind == ActivityKind.Focusing && i.Start == H(20) && !i.IsGap);
            // Dusk (18:30) to the sequence start: stopped. After the focus to now: nothing recorded.
            Assert.Contains(n.Idle, i => i.IsGap && i.Label == "Sequence not running" && i.Start == H(18.5) && i.End == H(19));
            Assert.Contains(n.Idle, i => i.IsGap && i.Label == "Nothing recorded" && i.Start == H(20.1) && i.End == H(21));
            Assert.DoesNotContain(n.Idle, i => i.End > H(21)); // nothing after now
        }

        [Fact]
        public void Layout_FramesFormRuns_LanesTakeTheirProjectFromThePlan() {
            var log = new SessionLog { Night = Day };
            log.SetPlan(new[] { new PlannedVisit { Target = "M 42", Project = "Orion", Start = H(19), End = H(22), Filters = { new PlannedFilter { Filter = "Ha", ExposureSeconds = 300, Count = 36 } } } }, H(19));
            for (int i = 0; i < 4; i++) { log.AddExposure(Frame(19 + i * 310 / 3600.0)); }
            log.AddExposure(Frame(19.5, "OIII"));

            var n = SessionLayout.Build(log, Twilight, H(20), live: true);

            Assert.Equal(new[] { "M 42 (Orion)" }, n.Lanes);
            Assert.Equal(new[] { 4, 1 }, n.Runs.Select(r => r.Count));
            Assert.Contains("Run: 4 × 300s Ha", n.Exposures[0].Tip);
            Assert.Contains("HFR 2.10", n.Exposures[0].Tip);
            Assert.StartsWith("5/36 frames", n.LaneDetails["M 42 (Orion)"]);
        }

        [Fact]
        public void Layout_TooltipsCountTonightsPlannedSubs_AndTheGoal() {
            var log = new SessionLog { Night = Day };
            log.SetPlan(new[] {
                new PlannedVisit { Target = "M 42", Project = "Orion", Start = H(19), End = H(21), Filters = { new PlannedFilter { Filter = "Ha", ExposureSeconds = 300, Count = 12 }, new PlannedFilter { Filter = "OIII", ExposureSeconds = 300, Count = 12 } } },
                new PlannedVisit { Target = "M 42", Project = "Orion", Start = H(23), End = H(24), Filters = { new PlannedFilter { Filter = "Ha", ExposureSeconds = 300, Count = 6 } } },
                new PlannedVisit { Target = "M 81", Start = H(24), End = H(25), Filters = { new PlannedFilter { Filter = "L", ExposureSeconds = 60, Count = 50 } } },
            }, H(19));
            log.AddExposure(Frame(19));
            log.AddExposure(Frame(19.1));
            log.AddExposure(Frame(19.2, "L")); // not planned: still counted

            var n = SessionLayout.Build(log, Twilight, H(20), live: true, goalOf: (project, target) => target == "M 42" ? $"Goal: {project}/{target}" : null);

            Assert.Equal("Tonight: 3 of 30 planned subs (Ha 2/18 · OIII 0/12 · L 1)\nGoal: Orion/M 42", n.LaneNotes["M 42 (Orion)"]);
            Assert.EndsWith(n.LaneNotes["M 42 (Orion)"], n.Exposures[0].Tip);
            Assert.Contains("Tonight: 3 of 30 planned subs", n.Plan.First(p => p.Lane == "M 42 (Orion)").Tip);
            Assert.Equal("50 planned", n.LaneDetails["M 81"]);
            Assert.Equal("Tonight: 0 of 50 planned subs (L 0/50)", n.LaneNotes["M 81"]);
        }

        [Fact]
        public void Layout_WaitingSinceNoon_DoesNotStretchTheChartOverTheAfternoon() {
            var log = new SessionLog { Night = Day };
            log.Activities.Add(Span(12, 19, ActivityKind.Waiting, "Target Scheduler waiting for dusk"));
            log.AddExposure(Frame(19.2));

            var n = SessionLayout.Build(log, Twilight, H(20), live: true);

            Assert.Equal(H(17.5) - TimeSpan.FromMinutes(13 * 60 * 0.025), n.From); // civil dusk 17:30, less 2.5% of the 13 h night
            Assert.All(n.Idle, i => Assert.True(i.Start >= n.From));
        }

        [Fact]
        public void Layout_ASequenceStartedInTheAfternoon_ShowsAtMost5PercentDaylight() {
            var log = new SessionLog { Night = Day };
            log.Activities.Add(Span(14.5, 15, ActivityKind.Camera, "Cooling the camera"));
            log.Activities.Add(Span(15, 16, ActivityKind.Slewing, "Slewing"));
            log.AddExposure(Frame(16)); // a test frame in daylight
            log.AddExposure(Frame(19.2));
            log.Activities.Add(Span(30.6, 31, ActivityKind.Other, "Parking")); // after civil dawn

            var n = SessionLayout.Build(log, Twilight, H(20), live: true);

            var daylight = (H(17.5) - n.From) + (n.To - H(30.5));
            Assert.True(daylight.TotalMinutes / (n.To - n.From).TotalMinutes <= 0.05, $"{daylight} of daylight in {n.To - n.From}");
            Assert.All(n.Idle, i => Assert.True(i.Start >= n.From && i.End <= n.To));
        }

        [Fact]
        public void Layout_PlanIsSplitAtNow() {
            var log = new SessionLog { Night = Day };
            log.SetPlan(new[] {
                new PlannedVisit { Target = "M 81", Start = H(20), End = H(22), Filters = { new PlannedFilter { Filter = "L", ExposureSeconds = 60, Count = 120 } } },
                new PlannedVisit { IsWait = true, Start = H(22), End = H(23) },
            }, H(20));

            var n = SessionLayout.Build(log, Twilight, H(21), live: true);

            Assert.Equal((H(21), H(22)), (n.Plan.Single().Start, n.Plan.Single().End));
            Assert.Equal((H(20), H(21)), (n.PastPlan.Single().Start, n.PastPlan.Single().End));
            Assert.Equal(H(22), n.PlannedWaits.Single().Start);
            Assert.Contains(n.Summary, s => s.Caption == "Dark left");
        }

        [Fact]
        public void Layout_ExposingNow_ShowsTheFrameInProgress_FromTheLastSavedOne() {
            var log = new SessionLog { Night = Day };
            log.AddExposure(Frame(20));
            log.Activities.Add(new ActivitySpan { Start = H(20), End = H(20.15), Kind = ActivityKind.Exposing, Label = "Exposing", Filter = "Ha", Target = "M 42", ExposureSeconds = 300 });

            var n = SessionLayout.Build(log, Twilight, H(20.15).AddSeconds(5), live: true);

            Assert.NotNull(n.Current);
            Assert.Equal(H(20).AddSeconds(300), n.Current.Start);
            Assert.Equal(H(20).AddSeconds(600), n.Current.ExpectedEnd);
            Assert.Contains("Exposing now: Ha 300s", n.Current.Tip);
        }

        [Fact]
        public void Layout_UnsafeIsClipped_AndCounted() {
            var log = new SessionLog { Night = Day };
            log.Unsafe.Add(new TimeRange { Start = H(22), End = H(23) });
            log.Activities.Add(Span(22, 23, ActivityKind.Unsafe, "Waiting until safe"));

            var n = SessionLayout.Build(log, Twilight, H(22.5), live: true);

            Assert.Equal(H(22.5), n.Unsafe.Single().End);
            Assert.Contains(n.Summary, s => s.Caption == "Unsafe" && s.Value == "30m");
            Assert.Contains(n.Idle, i => i.Kind == ActivityKind.Unsafe && i.Tip.Contains("unsafe"));
        }

        [Fact]
        public void Layout_EfficiencyIsImagingShareOfDarkSoFar() {
            var log = new SessionLog { Night = Day };
            log.AddExposure(Frame(18.5, seconds: 3600)); // 18:30–19:30, the first hour of darkness
            var n = SessionLayout.Build(log, Twilight, H(20.5), live: true); // two hours of darkness so far
            Assert.Equal("1h 00m · 50%", n.Summary.Single(s => s.Caption == "Imaging").Value);
        }

        [Fact]
        public void Layout_PastNight_HasNoNowAndRunsToDawn() {
            var log = new SessionLog { Night = Day };
            log.AddExposure(Frame(20));
            var n = SessionLayout.Build(log, Twilight, H(40), live: false);
            Assert.False(n.IsLive);
            Assert.Contains(n.Idle, i => i.IsGap && i.End == H(29.5));
            Assert.DoesNotContain(n.Summary, s => s.Caption == "Dark left");
        }

        #endregion

        [Fact]
        public void Chart_Builds_WithEverythingOn() {
            var log = new SessionLog { Night = Day };
            log.SetPlan(new[] { new PlannedVisit { Target = "M 81", Start = H(19), End = H(23), Filters = { new PlannedFilter { Filter = "L", ExposureSeconds = 60, Count = 240 } } } }, H(19));
            log.AddExposure(Frame(19, "L", 60, "M 81"));
            log.AddExposure(Frame(19.1, "L", 60, "M 81", hfr: 2.5));
            log.Activities.Add(Span(19.2, 19.3, ActivityKind.Focusing));
            log.Activities.Add(Span(19.3, 19.4, ActivityKind.Unsafe));
            log.Unsafe.Add(new TimeRange { Start = H(19.3), End = H(19.4) });
            var n = SessionLayout.Build(log, Twilight, H(20), live: true);

            var model = SessionChart.Build(n, Dark, showPlan: true, showHfr: true, height: 400);
            ((IPlotModel)model).Update(true);
            Assert.Null(model.GetLastPlotException());
            Assert.Contains(model.Axes, a => a.Key == "hfr");
            Assert.True(SessionChart.MinHeight(n, true) > SessionChart.MinHeight(n, false));
        }

        [Fact]
        public void Chart_Hfr_IsALinePerFilter_BrokenWhereImagingStopped_WithADotForALoneFrame() {
            var log = new SessionLog { Night = Day };
            foreach (var (at, filter, hfr) in new[] { (19.0, "L", 2.1), (19.1, "R", 2.2), (19.2, "L", 2.3), (19.3, "R", 2.4), (21.0, "L", 2.5), (21.1, "L", 2.6), (21.2, "R", 2.7) }) {
                log.AddExposure(Frame(at, filter, 300, "M 81", hfr: hfr));
            }
            var n = SessionLayout.Build(log, Twilight, H(22), live: true);
            var model = SessionChart.Build(n, Dark, showPlan: true, showHfr: true, height: 400);
            SvgExporter.ExportToString(model, 900, 400, false);
            Assert.Null(model.GetLastPlotException());

            var series = model.Series.OfType<SessionChart.HfrSeries>().ToList();
            var lines = series.Where(s => s.LineStyle != LineStyle.None).ToList();
            Assert.Equal(2, lines.Count);
            Assert.Equal(new[] { 2.1, 2.3, double.NaN, 2.5, 2.6 }, lines[0].Points.Select(p => p.Y)); // R in between doesn't break L
            Assert.Equal(new[] { 2.2, 2.4 }, lines[1].Points.Select(p => p.Y));
            Assert.All(lines, l => Assert.Equal(MarkerType.None, l.MarkerType));
            var lone = Assert.Single(series, s => s.LineStyle == LineStyle.None);
            Assert.Equal(2.7, Assert.Single(lone.Points).Y);

            var hit = lines[0].GetNearestPoint(lines[0].Transform(lines[0].Points[3]), true);
            Assert.Contains("HFR 2.50", hit.Text); // the tooltip is still the frame's, past the break
            Assert.Contains("HFR 2.70", lone.GetNearestPoint(lone.Transform(lone.Points[0]), true).Text);
        }

        [Fact]
        public void Chart_DrawsTheMoonBehindTheBars_AboveTheHfrStrip_OnlyWhenAsked() {
            var log = new SessionLog { Night = Day };
            log.AddExposure(Frame(20));
            var n = SessionLayout.Build(log, Twilight, H(21), live: true);
            n.Moon = new MoonCalculator((t, _) => 40 - Math.Abs((t - H(22)).TotalHours) * 15, (_, _) => (0.6, true)).Night(n.From, n.To, new ObserverSite(45, 0, 0));

            var model = SessionChart.Build(n, Dark, showPlan: true, showHfr: true, height: 400, showMoon: true);
            ((IPlotModel)model).Update(true);
            Assert.Null(model.GetLastPlotException());
            var moon = Assert.Single(model.Axes, a => a.Key == "moon");
            Assert.Equal(model.Axes.Single(a => a.Key == "hfr").EndPosition, moon.StartPosition);
            Assert.True(model.Series.IndexOf(model.Series.OfType<OxyPlot.Series.XYAxisSeries>().First(s => s.YAxisKey == "moon")) < model.Series.IndexOf(model.Series.OfType<OxyPlot.Series.XYAxisSeries>().First(s => s.YAxisKey == "lane")));
            Assert.Contains(model.Annotations.OfType<OxyPlot.Annotations.TextAnnotation>(), a => a.Text.StartsWith("Moonrise"));

            Assert.DoesNotContain(SessionChart.Build(n, Dark, true, true, 400, showMoon: false).Axes, a => a.Key == "moon");
        }

        [Theory]
        [InlineData("#5E330B", "#000000")] // NINA "High Contrast": a dark brown warning colour on black
        [InlineData("#5E330B", "#02010A")]
        [InlineData("#B7791F", "#F7F7F7")] // light theme: darkened instead
        public void ChartColors_LiftAnUnreadableWarningColour_KeepingItsHue(string warning, string background) {
            var colors = new ChartColors(OxyColors.White, OxyColor.Parse(background), OxyColors.Gray, OxyColor.Parse(warning));
            Assert.True(ChartColors.Contrast(colors.Warning, colors.Background) >= 7, colors.Warning.ToString());
            Assert.True(colors.Warning.R > colors.Warning.G && colors.Warning.G > colors.Warning.B, colors.Warning.ToString()); // still orange
            // A colour that already reads is left alone.
            Assert.Equal(OxyColor.Parse("#FF9900"), new ChartColors(OxyColors.White, OxyColors.Black, OxyColors.Gray, OxyColor.Parse("#FF9900")).Warning);
        }

        [Fact]
        public void Chart_ShadesUnsafeTime_AcrossLanesAndHfr_WithWarningSigns() {
            var log = new SessionLog { Night = Day };
            log.AddExposure(Frame(20));
            log.Unsafe.Add(new TimeRange { Start = H(21), End = H(22) });
            var n = SessionLayout.Build(log, Twilight, H(23), live: true);

            var model = SessionChart.Build(n, Dark, showPlan: true, showHfr: true, height: 400);
            OxyPlot.SvgExporter.ExportToString(model, 900, 400, false); // renders it, shades included
            Assert.Null(model.GetLastPlotException());
            var shades = model.Annotations.OfType<SessionChart.UnsafeShade>().ToList();
            Assert.Equal(2, shades.Count);
            Assert.Contains(shades, s => s.SignsOnly && s.Layer == OxyPlot.Annotations.AnnotationLayer.AboveSeries);
            Assert.Equal(model.PlotArea, shades[0].GetClippingRect());
        }

        private static System.Windows.Media.Imaging.BitmapSource Picture(int w = 40, int h = 30) {
            var b = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Gray8, null, new byte[w * h], w);
            b.Freeze();
            return b;
        }

        [Fact]
        public void LiveStack_KeepsTheLatestStack_AndSavesItForLaterNights() {
            var folder = TempFolder();
            var stacks = new LiveStackImages(folder);
            stacks.Update(Day, H(21), "M 42", "Ha", "10", Picture());
            stacks.Update(Day, H(22), "M 42", "Ha", "20", Picture(4000, 3000));

            var latest = stacks.Find(Day, "m 42 ", "HA");
            Assert.Equal("20", latest.Frames);
            Assert.True(Math.Max(latest.Picture.PixelWidth, latest.Picture.PixelHeight) <= LiveStackImages.MaxSide);
            Assert.Null(stacks.Find(Day, "M 42", "OIII"));

            // Another session (NINA restarted, or the night looked at later) reads it back from disk.
            var index = Path.Combine(folder, "stacks", "2026-12-21", "stacks.json");
            for (int i = 0; i < 100 && !(File.Exists(index) && File.ReadAllText(index).Contains("\"20\"")); i++) { System.Threading.Thread.Sleep(50); }
            var later = new LiveStackImages(folder).Find(new StackKey(Day, "M 42", "Ha"));
            Assert.Equal("20", later.Frames);
            Assert.Null(later.Original);
            Assert.True(later.Picture.PixelWidth > 0);
        }

        [Fact]
        public void Chart_ThePlanForTimePast_ShowsWhatWasPlanned_OnHover() {
            var log = new SessionLog { Night = Day };
            log.SetPlan(new[] { new PlannedVisit { Target = "M 81", Start = H(19), End = H(22), Filters = { new PlannedFilter { Filter = "L", ExposureSeconds = 60, Count = 180 } } } }, H(19));
            log.AddExposure(Frame(19, "L", 60, "M 81"));
            var n = SessionLayout.Build(log, Twilight, H(21), live: true);
            var model = SessionChart.Build(n, Dark, showPlan: true, showHfr: false, height: 400);
            OxyPlot.SvgExporter.ExportToString(model, 900, 400, false);

            var planned = model.Series.OfType<NightPlanChart.BlockSeries>().Last();
            var time = model.Axes.First(a => a.Key == "time");
            var lane = model.Axes.First(a => a.Key == "lane");
            double x = time.Transform(OxyPlot.Axes.DateTimeAxis.ToDouble(H(20)));
            // The strip sits just under lane 1's bar; point a couple of pixels off it.
            var strip = planned.Items.First(i => i.Y0 > 1);
            double y = Math.Max(lane.Transform(strip.Y0), lane.Transform(strip.Y1)) + 2;
            var hit = planned.GetNearestPoint(new ScreenPoint(x, y), false);
            Assert.NotNull(hit);
            Assert.Contains("Planned: M 81", hit.Text);
            Assert.Contains("L: 180 × 60s", hit.Text);
            Assert.Contains("Tonight: 1 of 180 planned subs", hit.Text);
        }

        [Fact]
        public void Chart_FramesWithALiveStack_CarryIt_ForTheTooltipAndAClick() {
            var log = new SessionLog { Night = Day };
            log.AddExposure(Frame(20));
            log.AddExposure(Frame(20.1));
            var n = SessionLayout.Build(log, Twilight, H(23), live: true);
            var saved = LiveStackImages.Current;
            try {
                LiveStackImages.Current = new LiveStackImages(null);
                LiveStackImages.Current.Update(Day, H(20.2), "M 42", "Ha", "2", Picture());
                var model = SessionChart.Build(n, Dark, showPlan: true, showHfr: false, height: 400);
                OxyPlot.SvgExporter.ExportToString(model, 900, 400, false);

                var bars = model.Series.OfType<NightPlanChart.BlockSeries>().First();
                var x = model.Axes.First(a => a.Key == "time").Transform(OxyPlot.Axes.DateTimeAxis.ToDouble(H(20.05)));
                var y = model.Axes.First(a => a.Key == "lane").Transform(1);
                var hit = bars.GetNearestPoint(new ScreenPoint(x, y), false);
                Assert.Equal(new StackKey(Day, "M 42", "Ha"), hit.Item);
                Assert.Contains("Live stack: 2 frames", hit.Text);
            } finally {
                LiveStackImages.Current = saved;
            }
        }

        [Fact]
        public void Chart_NamesEachLane_AboveItsFirstBar_InsideThePlot() {
            var log = new SessionLog { Night = Day };
            log.AddExposure(Frame(20, target: "M 42", project: "Orion"));
            log.AddExposure(Frame(29, target: "Late target with a really very long name that goes on", project: "Winter"));
            var n = SessionLayout.Build(log, Twilight, H(30), live: false);
            var model = SessionChart.Build(n, Dark, showPlan: true, showHfr: false, height: 400);
            OxyPlot.SvgExporter.ExportToString(model, 900, 400, false);

            var lane = model.Axes.First(a => a.Key == "lane");
            var time = model.Axes.First(a => a.Key == "time");
            Assert.Equal("", lane.LabelFormatter(1)); // no column of names on the left
            var labels = model.Annotations.OfType<SessionChart.LaneLabel>().ToList();
            Assert.Equal(3, labels.Count);
            Assert.Equal(SessionChart.IdleLane, labels[0].Text);
            Assert.StartsWith("M 42 (Orion)  ·  1 frame", labels[1].Text); // name, then its frames
            Assert.StartsWith("Late target", labels[2].Text);
            var m42 = labels[1];
            Assert.Equal(OxyPlot.Axes.DateTimeAxis.ToDouble(H(20)), m42.Start, 6);
            Assert.True(m42.Text.Length <= 80);
            var late = labels[2];
            Assert.Equal(OxyPlot.Axes.DateTimeAxis.ToDouble(H(29)), late.Start, 6);
            Assert.True(time.Transform(late.Start) < model.PlotArea.Right);
        }

        [Fact]
        public void Chart_ZoomsAndPans_WithinTheNight_AndNamesBarsForTheStretchShown() {
            var log = new SessionLog { Night = Day };
            log.AddExposure(Frame(20, "Ha", 60));
            log.AddExposure(Frame(20.02, "Ha", 60)); // a 3-minute run: too short to name across the night
            var n = SessionLayout.Build(log, Twilight, H(30), live: false);

            var whole = SessionChart.Build(n, Dark, showPlan: true, showHfr: false, height: 400);
            var zoomed = SessionChart.Build(n, Dark, showPlan: true, showHfr: false, height: 400, view: (H(19.5), H(21.5)));
            var closer = SessionChart.Build(n, Dark, showPlan: true, showHfr: false, height: 400, view: (H(19.9), H(20.2)));
            var time = (OxyPlot.Axes.DateTimeAxis)zoomed.Axes.First(a => a.Key == "time");

            Assert.True(time.IsZoomEnabled && time.IsPanEnabled);
            Assert.Equal(OxyPlot.Axes.DateTimeAxis.ToDouble(H(19.5)), time.Minimum, 6);
            Assert.Equal(OxyPlot.Axes.DateTimeAxis.ToDouble(H(21.5)), time.Maximum, 6);
            Assert.Equal(OxyPlot.Axes.DateTimeAxis.ToDouble(n.From), time.AbsoluteMinimum, 6); // never panned past the night
            Assert.Equal(OxyPlot.Axes.DateTimeAxis.ToDouble(n.To), time.AbsoluteMaximum, 6);
            Assert.Equal(TimeSpan.FromMinutes(15).TotalDays, time.MajorStep, 6); // 2 h: a label every 15 minutes
            Assert.True(zoomed.Axes.Where(a => a.Key != "time").All(a => !a.IsZoomEnabled && !a.IsPanEnabled)); // only time zooms
            // The run's filter name fits in its bar once zoomed in.
            static string Named(OxyPlot.PlotModel m) => m.Series.OfType<NightPlanChart.BlockSeries>().First().Items.Select(i => i.Title).FirstOrDefault(t => t != null);
            Assert.Null(Named(whole));
            Assert.Equal("Ha", Named(closer));
        }

        [Fact]
        public void Chart_View_StaysWithinTheNight_AndNoShorterThanTenMinutes() {
            DateTime from = H(17), to = H(31);
            Assert.Equal((from, to), SessionChart.View(from, to, null));
            Assert.Equal((H(22), H(22) + SessionChart.MinView), SessionChart.View(from, to, (H(22), H(22.01))));
            Assert.Equal((from, H(19)), SessionChart.View(from, to, (H(15), H(17)))); // slid back inside
            Assert.Equal((H(29), to), SessionChart.View(from, to, (H(30), H(32))));
            Assert.Equal((from, to), SessionChart.View(from, to, (H(10), H(40))));
            Assert.Equal(TimeSpan.FromHours(3), SessionChart.TimeStep(TimeSpan.FromHours(14)));
            Assert.Equal(TimeSpan.FromMinutes(5), SessionChart.TimeStep(TimeSpan.FromMinutes(30)));
        }
    }
}
