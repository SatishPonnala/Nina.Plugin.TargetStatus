using Nina.Plugin.TargetStatus.Altitudes;
using Nina.Plugin.TargetStatus.Data;
using Nina.Plugin.TargetStatus.NightPlanning;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Series;
using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    public class AltitudeSkyTests {
        private static readonly ObserverSite Site = new(44.4, -76.4, 100);
        private static readonly DateTime Evening = new(2026, 12, 19);
        private static readonly DateTime Dusk = new(2026, 12, 19, 18, 33, 0);
        private static readonly DateTime Midnight = new(2026, 12, 20, 0, 0, 0);
        private static readonly NightTwilight Twilight = new(
            new DarkPeriod(Dusk.AddMinutes(-70), Dusk.AddHours(13).AddMinutes(10)),
            new DarkPeriod(Dusk.AddMinutes(-35), Dusk.AddHours(12).AddMinutes(10)),
            new DarkPeriod(Dusk, Dusk.AddHours(11).AddMinutes(39)));
        private static readonly TimeSpan Half = TimeSpan.FromMinutes(2.5);
        private static readonly ChartColors Dark = new(OxyColors.White, OxyColors.Black, OxyColors.Gray, OxyColors.Orange);

        // RA 6h transits at midnight; the moon stays put; the sun is down all night unless a test says otherwise.
        private static double Sidereal(DateTime t, double longitude) => 6 + (t - Midnight).TotalHours * 1.00273790935;
        private static SkyPosition Moon(DateTime t, ObserverSite s) => new(12, 0);

        private static SkyTarget Target(string name = "Garlic Head", double ra = 6, double dec = 40) => new(name, "Staging", ra, dec) { MinAltitude = 30 };

        private static AltitudeSky Sky(IReadOnlyList<SkyTarget> targets, Func<double, double?> horizon = null, Func<DateTime, double> sun = null) =>
            AltitudeSkyCalculator.Compute(Evening, targets, Site, Twilight, null, horizon, Moon, sun ?? (_ => -30), Sidereal);

        private static TargetNight One(SkyTarget target, Func<double, double?> horizon = null, Func<DateTime, double> sun = null) =>
            Sky(new[] { target }, horizon, sun).Targets.Single();

        [Fact]
        public void Night_RunsFromAnHourBeforeCivilDusk_ToAnHourAfterCivilDawn() {
            var sky = Sky(new[] { Target() });
            Assert.Equal(new DateTime(2026, 12, 19, 16, 0, 0), sky.From);
            Assert.Equal(new DateTime(2026, 12, 20, 9, 0, 0), sky.To);
            Assert.Equal((Evening.AddHours(12), Evening.AddHours(36)), AltitudeSkyCalculator.Range(Evening, NightTwilight.None));
        }

        [Fact]
        public void Window_IsWhereTheTargetIsAboveTheProjectsMinimum_CentredOnTransit() {
            var n = One(Target());
            var w = Assert.Single(n.Windows);
            Assert.False(w.TooShort);
            Assert.True(Math.Abs(((Midnight - w.Start) - (w.End - Midnight)).TotalMinutes) <= 5.5, $"{w.Start:HH:mm}–{w.End:HH:mm}");
            Assert.All(n.Moments.Where(m => m.InWindow), m => Assert.True(m.Altitude >= 30));
            var before = n.Moments.Last(m => m.Time < w.Start);
            Assert.True(before.Altitude < 30);
            Assert.Equal("below the project's minimum altitude (30°)", before.Blocked);
            Assert.Equal(n.WindowTime, w.Length);
        }

        [Fact]
        public void MaximumAltitude_CutsTheTransitOut() {
            var n = One(Target() with { MaxAltitude = 80 });   // transits at 90 - 44.4 + 40 = 85.6°
            Assert.Equal(2, n.Windows.Count);
            Assert.True(n.Windows[0].End < Midnight && n.Windows[1].Start > Midnight);
            Assert.StartsWith("above the project's maximum altitude", n.At(Midnight).Blocked);
        }

        [Fact]
        public void MeridianWindow_KeepsOnlyTheTimeAroundTransit() {
            var w = Assert.Single(One(Target() with { MinAltitude = 0, MeridianWindowMinutes = 60 }).Windows);
            Assert.InRange(w.Start, Midnight.AddMinutes(-65), Midnight.AddMinutes(-55));
            Assert.InRange(w.End, Midnight.AddMinutes(55), Midnight.AddMinutes(65));
            Assert.StartsWith("outside the meridian window (±60 min)", One(Target() with { MeridianWindowMinutes = 60 }).At(Midnight.AddHours(-2)).Blocked);
        }

        [Fact]
        public void Darkness_FollowsTheTargetsTwilightLevel() {
            // Full darkness from 20:00 to 04:00; nautical twilight (sun at -8°) either side.
            double Sun(DateTime t) => t >= Evening.AddHours(20) && t < Evening.AddHours(28) ? -30 : -8;
            var night = One(Target() with { MinAltitude = 0 }, sun: Sun);
            var w = Assert.Single(night.Windows);
            Assert.Equal(Evening.AddHours(20) - Half, w.Start);
            Assert.Equal(Evening.AddHours(28) - Half, w.End);
            Assert.Equal("too bright: needs full darkness", night.At(Evening.AddHours(19)).Blocked);

            // Exposures allowed in astronomical twilight still need the sun 12° down; nautical twilight is enough at -8°.
            Assert.Equal(w, Assert.Single(One(Target() with { MinAltitude = 0, Twilight = TwilightLevel.Astronomical }, sun: Sun).Windows));
            var nautical = One(Target() with { MinAltitude = 0, Twilight = TwilightLevel.Nautical }, sun: Sun);
            Assert.True(nautical.Windows[0].Start < Evening.AddHours(19));
        }

        [Fact]
        public void CustomHorizon_PlusOffset_RaisesTheFloor_OnlyWhenTheProjectUsesIt() {
            var target = Target() with { UseCustomHorizon = true, HorizonOffset = 10 };
            var behind = One(target, az => 25);
            Assert.All(behind.Moments.Where(m => m.InWindow), m => Assert.True(m.Altitude >= 35));
            Assert.Contains(behind.Moments, m => m.Altitude is > 30 and < 35 && m.Blocked == "behind the custom horizon (35°)");

            // A horizon under the minimum altitude changes nothing; nor does one the project doesn't use.
            Assert.Equal(One(Target()).Windows, One(target, az => 5).Windows);
            Assert.Equal(One(Target()).Windows, One(target with { UseCustomHorizon = false }, az => 25).Windows);
        }

        [Fact]
        public void WindowShorterThanTheMinimumTime_IsTooShort_AndNotUsable() {
            var n = One(Target() with { MeridianWindowMinutes = 10, MinimumMinutes = 30 });
            Assert.True(Assert.Single(n.Windows).TooShort);
            Assert.False(n.HasWindow);
            Assert.Equal(TimeSpan.Zero, n.WindowTime);
            Assert.Equal("too short", new AltitudeRow(1, n).WindowText);
        }

        [Fact]
        public void MoonAngle_IsKept_AndTheClosestWhileImageable() {
            var n = One(Target());
            Assert.All(n.Moments, m => Assert.Equal(TargetAltitude.AngleBetween(new SkyPosition(6, 40), new SkyPosition(12, 0)), m.MoonAngle, 6));
            Assert.Equal("Moon at least 90° away while imageable", new AltitudeRow(1, n).MoonText);
        }

        [Fact]
        public void Rows_AreNumberedInOrder_InactiveHiddenOnRequest_NeverUpLast() {
            var sky = Sky(new[] {
                Target("Late", ra: 9), Target("Early", ra: 3), Target("Never up", dec: -80),
                Target("Off", ra: 5) with { Inactive = "project inactive" },
            });
            var rows = AltitudeRow.Build(sky.Targets, AltitudeSort.WindowStart, includeInactive: true);
            Assert.Equal(new[] { "Early", "Off", "Late", "Never up" }, rows.Select(r => r.Name));
            Assert.Equal(new[] { 1, 2, 3, 4 }, rows.Select(r => r.Number));
            Assert.Equal("never up", rows[3].WindowText);
            Assert.Equal("Staging · project inactive", rows[1].Subtitle);

            var active = AltitudeRow.Build(sky.Targets, AltitudeSort.Name, includeInactive: false);
            Assert.Equal(new[] { "Early", "Late", "Never up" }, active.Select(r => r.Name));
        }

        [Theory]
        [InlineData(AltitudeSort.Status, false, "Alpha,Mid,Zed,Beta,Low")]
        [InlineData(AltitudeSort.Status, true, "Beta,Low,Alpha,Mid,Zed")]
        [InlineData(AltitudeSort.Name, false, "Alpha,Beta,Low,Mid,Zed")]
        [InlineData(AltitudeSort.Name, true, "Zed,Mid,Low,Beta,Alpha")]
        [InlineData(AltitudeSort.Project, false, "Mid,Zed,Alpha,Beta,Low")]
        [InlineData(AltitudeSort.Project, true, "Alpha,Beta,Low,Mid,Zed")]
        [InlineData(AltitudeSort.WindowStart, false, "Zed,Beta,Alpha,Mid,Low")]   // Low never rises: last either way
        [InlineData(AltitudeSort.WindowStart, true, "Mid,Alpha,Beta,Zed,Low")]
        [InlineData(AltitudeSort.Transit, false, "Zed,Beta,Mid,Alpha,Low")]
        [InlineData(AltitudeSort.Transit, true, "Alpha,Mid,Beta,Zed,Low")]
        [InlineData(AltitudeSort.Altitude, false, "Mid,Beta,Zed,Alpha,Low")]
        [InlineData(AltitudeSort.Altitude, true, "Alpha,Zed,Beta,Mid,Low")]
        [InlineData(AltitudeSort.WindowLength, false, "Mid,Beta,Zed,Alpha,Low")]
        [InlineData(AltitudeSort.WindowLength, true, "Alpha,Zed,Beta,Mid,Low")]
        public void Orders_GoBothWays(AltitudeSort sort, bool descending, string expected) {
            var sky = Sky(new[] {
                Target("Mid", ra: 6, dec: 5) with { Project = "P1" }, Target("Zed", ra: 4, dec: 25) with { Project = "P1" },
                Target("Beta", ra: 5, dec: 15) with { Project = "P2", Inactive = "target disabled" }, Target("Alpha", ra: 7, dec: 35) with { Project = "P2" },
                Target("Low", ra: 6, dec: -80) with { Project = "P2", Inactive = "project inactive" },
            });
            Assert.Equal(expected, string.Join(",", AltitudeRow.Build(sky.Targets, sort, true, descending).Select(r => r.Name)));
        }

        [Fact]
        public async Task ViewModel_KeepsTheRowsInPlaceAfterADrag_AndReversesTheOrder() {
            var targets = new[] { Target("C", ra: 3), Target("A", ra: 9), Target("B", ra: 6), Target("Off", ra: 1) with { Inactive = "target disabled" } };
            var vm = new AltitudeSkyViewModel(() => new AltitudeSource("Home", Site, null, targets),
                new TwilightCalculator((_, from, _) => (from.Date.AddHours(18), from.Date.AddHours(30))), null, Moon, (_, _) => -30, () => Midnight, Sidereal);
            await vm.ComputeAsync();
            string Names() => string.Join(",", vm.Rows.Select(r => r.Name));
            Assert.Equal("A,B,C,Off", Names());
            Assert.True(vm.BeginPeakDrag(vm.Rows[1]));
            vm.MovePeak(TimeSpan.FromHours(-6));
            await vm.EndPeakDrag();
            Assert.Equal(Evening.AddDays(92), vm.Sky.Evening);
            Assert.Equal("A,B,C,Off", Names());

            Assert.Equal("▲", vm.DirectionText);
            vm.ReverseCommand.Execute(null);
            Assert.Equal("▼", vm.DirectionText);
            Assert.Equal("Off,A,B,C", Names());
            vm.Sort = vm.SortChoices.Single(c => c.Sort == AltitudeSort.Name);   // each order starts in its own direction
            Assert.Equal("A,B,C,Off", Names());
            vm.Sort = vm.SortChoices.Single(c => c.Sort == AltitudeSort.WindowLength);
            Assert.True(vm.Descending);
        }

        [Fact]
        public void RulesText_ListsWhatMakesTheWindow() {
            var row = new AltitudeRow(1, One(Target() with {
                MaxAltitude = 80, UseCustomHorizon = true, HorizonOffset = 5, MeridianWindowMinutes = 60, MinimumMinutes = 30, Twilight = TwilightLevel.Astronomical,
            }));
            Assert.Equal("≥ 30° · ≤ 80° · custom horizon +5° · meridian ±60 min · astronomical twilight · 30 min minimum", row.RulesText);
            Assert.StartsWith("Transit 00:00 at 86°", row.TransitText);
        }

        [Theory]
        [InlineData(true, 1, null)]
        [InlineData(false, 1, "target disabled")]
        [InlineData(true, 0, "draft project")]
        [InlineData(true, 2, "project inactive")]
        [InlineData(false, 3, "project closed")]
        public void InactiveReason_ComesFromTheProjectFirst(bool targetActive, int projectState, string expected) =>
            Assert.Equal(expected, AltitudeSkyViewModel.InactiveReason(targetActive, projectState));

        [Fact]
        public void Chart_DrawsUnpinnedTargetsAsFaintHairlines_WithNoGreenOrLabels() {
            var sky = Sky(new[] { Target("A", ra: 4), Target("B", ra: 8), Target("Down", dec: -80) });
            var rows = AltitudeRow.Build(sky.Targets, AltitudeSort.WindowStart, true);
            var model = AltitudeSkyChart.BuildMain(sky, rows, null, Dark, showMoon: false, width: 800, height: 300);
            ((IPlotModel)model).Update(true);
            Assert.Null(model.GetLastPlotException());
            Assert.Equal(3, model.Series.Count);
            Assert.All(model.Series.Cast<LineSeries>(), s => { Assert.True(s.StrokeThickness < 1); Assert.True(s.Color.A < 60); });
            Assert.Empty(model.Annotations.OfType<TextAnnotation>());
        }

        [Fact]
        public void Chart_DrawsPinnedTargetsInTheirColours_WithWindowsShaded_AndTheHoveredOneOnTop() {
            var sky = Sky(new[] { Target("A", ra: 4), Target("B", ra: 8), Target("C", ra: 10) });
            var rows = AltitudeRow.Build(sky.Targets, AltitudeSort.WindowStart, true);
            rows[0].Pin = 0;
            rows[1].Pin = 3;
            var model = AltitudeSkyChart.BuildMain(sky, rows, rows[2], Dark, false, 800, 300);
            ((IPlotModel)model).Update(true);
            Assert.Null(model.GetLastPlotException());

            var windowStrokes = model.Series.OfType<LineSeries>().Where(s => s is not AreaSeries && s.StrokeThickness >= 3).ToList();
            Assert.Contains(windowStrokes, s => s.Tag == rows[0] && s.Color == AltitudeSkyChart.PinColor(0));
            Assert.Contains(windowStrokes, s => s.Tag == rows[1] && s.Color == AltitudeSkyChart.PinColor(3));
            Assert.Equal(3, model.Series.OfType<AreaSeries>().Count());   // one window each, shaded
            Assert.Equal(rows[2], model.Series.Last().Tag);                 // the hovered one on top

            var labels = model.Annotations.OfType<TextAnnotation>().Select(a => a.Text).ToList();
            Assert.Equal(new[] { "1  A", "2  B", "3  C" }, labels.OrderBy(t => t));
        }

        [Fact]
        public void Labels_ThatWouldOverlap_AreMovedOrLeftOut() {
            // Six pinned targets transiting together: never two labels in the same place.
            var sky = Sky(Enumerable.Range(1, 6).Select(i => Target($"T{i}", ra: 6, dec: 40)).ToList());
            var rows = AltitudeRow.Build(sky.Targets, AltitudeSort.Name, true);
            for (int i = 0; i < rows.Count; i++) { rows[i].Pin = i; }
            var model = AltitudeSkyChart.BuildMain(sky, rows, null, Dark, false, 800, 300);
            var positions = model.Annotations.OfType<TextAnnotation>().Select(a => a.TextPosition).ToList();
            Assert.InRange(positions.Count, 2, 4);
            Assert.Equal(positions.Count, positions.Distinct().Count());
        }

        [Fact]
        public void Strip_HasARowPerTarget_WithABarPerWindow_AndTheMoonCurveIsOptional() {
            var moon = new MoonNight { Track = new[] { new SkyPoint(Evening.AddHours(16), 10), new SkyPoint(Evening.AddHours(33), 40) } };
            var sky = AltitudeSkyCalculator.Compute(Evening, new[] { Target("A", ra: 4), Target("B", ra: 8) with { MaxAltitude = 80 } }, Site, Twilight, moon, null, Moon, _ => -30, Sidereal);
            var rows = AltitudeRow.Build(sky.Targets, AltitudeSort.WindowStart, true);
            var strip = AltitudeSkyChart.BuildStrip(sky, rows, null, Dark);
            ((IPlotModel)strip).Update(true);
            Assert.Null(strip.GetLastPlotException());
            // Window bars, not the twilight shading, which has no top or bottom.
            var bars = strip.Annotations.OfType<RectangleAnnotation>().Where(r => r.MaximumY < 10 && r.MaximumY - r.MinimumY > 0.5).ToList();
            Assert.Equal(3, bars.Count); // A one window, B two (its transit is too high)
            Assert.Equal(2 * AltitudeSkyChart.RowHeight, AltitudeSkyChart.StripHeight(2));

            // The time axis is a chart of its own, which stays put while the rows scroll.
            var axis = AltitudeSkyChart.BuildStripAxis(sky, Dark);
            ((IPlotModel)axis).Update(true);
            Assert.Null(axis.GetLastPlotException());
            Assert.False(strip.Axes.OfType<DateTimeAxis>().Single().IsAxisVisible);
            Assert.True(axis.Axes.OfType<DateTimeAxis>().Single().IsAxisVisible);
            Assert.Equal(strip.PlotMargins.Left, axis.PlotMargins.Left);
            Assert.Equal(strip.PlotMargins.Right, axis.PlotMargins.Right);

            // No "Now" line: a line follows the pointer instead, hidden until it moves over the chart.
            var cursor = Assert.Single(strip.Annotations.OfType<LineAnnotation>(), a => Equals(a.Tag, "cursor"));
            Assert.Equal(0, cursor.Color.A);
            Assert.True(AltitudeSkyChart.MoveCursor(strip, Midnight));
            Assert.True(cursor.Color.A > 0);
            Assert.Equal(DateTimeAxis.ToDouble(Midnight), cursor.X);
            Assert.False(AltitudeSkyChart.MoveCursor(strip, Midnight));
            Assert.True(AltitudeSkyChart.MoveCursor(strip, null));
            Assert.Equal(0, cursor.Color.A);
            Assert.Null(AltitudeSkyChart.TimeAt(strip, -5, -5));   // outside the plot area (the axes are only laid out on screen)

            Assert.Contains(AltitudeSkyChart.BuildMain(sky, rows, null, Dark, true, 800, 300).Series, s => s.Title == "Moon");
            Assert.DoesNotContain(AltitudeSkyChart.BuildMain(sky, rows, null, Dark, false, 800, 300).Series, s => s.Title == "Moon");
        }

        [Fact]
        public void Tip_SaysWhetherItCanBeImaged_AndWhyNot() {
            var row = new AltitudeRow(3, One(Target()));
            var tip = AltitudeSkyChart.Tip(row, Midnight);
            Assert.StartsWith("3  Garlic Head\nStaging\n00:00  Altitude 86°\nImaging window", tip);
            Assert.Contains("Moon 90° away", tip);
            Assert.Contains("Not imageable: below the project's minimum altitude (30°)", AltitudeSkyChart.Tip(row, Evening.AddHours(17)));
        }

        [Fact]
        public async Task ViewModel_ChartsYesterdaysEveningBeforeNoon_KeepsPinsAcrossChanges_AndHidesInactive() {
            var targets = new[] { Target("A", ra: 4), Target("B", ra: 8) with { Inactive = "target disabled" }, Target("C", ra: 10) };
            var vm = new AltitudeSkyViewModel(() => new AltitudeSource("Home", Site, null, targets),
                new TwilightCalculator((_, from, _) => (from.Date.AddHours(18), from.Date.AddHours(30))),
                new MoonCalculator((_, _) => 20, (_, _) => (0.5, true)), Moon, (_, _) => -30, () => Midnight.AddHours(2), Sidereal);
            Assert.Equal(Evening, vm.Evening);
            await vm.ComputeAsync();
            Assert.Null(vm.Error);
            Assert.Equal(new[] { "A", "C", "B" }, vm.Rows.Select(r => r.Name));   // enabled first, then by name
            vm.Sort = vm.SortChoices.Single(c => c.Sort == AltitudeSort.WindowStart);
            Assert.Equal(new[] { "A", "B", "C" }, vm.Rows.Select(r => r.Name));
            Assert.StartsWith("Home · Sat 19 Dec 2026", vm.NightText);
            Assert.Equal("3 targets · 3 with an imaging window · 1 inactive", vm.Summary);
            Assert.False(vm.HasSpotlight);

            vm.Toggle(vm.Rows[0]);
            vm.Toggle(vm.Rows[1]);
            Assert.Equal(new[] { "A", "B" }, vm.Pinned.Select(r => r.Name));
            Assert.Equal(new[] { 0, 1, -1 }, vm.Rows.Select(r => r.Pin));
            Assert.Equal("B", vm.Spotlight.Name);   // the last pinned
            vm.Hovered = vm.Rows[2];
            Assert.Equal("C", vm.Spotlight.Name);   // hovering wins while it lasts
            vm.Hovered = null;

            vm.ShowInactive = false;                 // B is hidden, but stays pinned
            Assert.Equal(new[] { "A", "C" }, vm.Rows.Select(r => r.Name));
            Assert.Equal(new[] { "A" }, vm.Pinned.Select(r => r.Name));
            Assert.Contains("1 inactive hidden", vm.Summary);
            vm.Sort = vm.SortChoices.Single(c => c.Sort == AltitudeSort.Name);
            Assert.Equal(0, vm.Rows.Single(r => r.Name == "A").Pin);

            vm.Toggle(vm.Rows.Single(r => r.Name == "A"));   // unpin: B's slot is kept for when it shows again
            Assert.Empty(vm.Pinned);
            vm.ShowInactive = true;
            Assert.Equal(1, vm.Rows.Single(r => r.Name == "B").Pin);
            vm.ClearPins();
            Assert.False(vm.HasPins);
            Assert.All(vm.Rows, r => Assert.False(r.IsPinned));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(20)]
        [InlineData(-20)]
        public void DraggedCurve_IsTheOneWorkedOutForThatDate_WithItsPeakEarlierEachDay(int days) {
            var sky = Sky(new[] { Target() });
            var twilight = AltitudeSkyCalculator.Shifted(Twilight, days);
            var dragged = AltitudeSkyCalculator.OnDate(sky, Target(), days, twilight, null);
            var peak = AltitudeSkyCalculator.PeakOn(sky, Target(), days);
            // Dark exactly between dusk and dawn, as the quick rules have it.
            var real = AltitudeSkyCalculator.Compute(Evening.AddDays(days), new[] { Target() }, Site, twilight, null, null, Moon,
                t => t >= twilight.Astronomical.Dusk && t <= twilight.Astronomical.Dawn ? -30 : -8, Sidereal).Targets.Single();
            Assert.Equal(real.Moments.Select(m => m.Time.AddDays(-days)), dragged.Moments.Select(m => m.Time));
            Assert.All(real.Moments.Zip(dragged.Moments), m => Assert.Equal(m.First.Altitude, m.Second.Altitude, 2));
            Assert.Equal(real.Windows.Select(w => w with { Start = w.Start.AddDays(-days), End = w.End.AddDays(-days) }), dragged.Windows);
            Assert.InRange((peak.Time - Midnight.AddMinutes(-3.932 * days)).TotalSeconds, -20, 20);
            Assert.Equal(85.6, peak.Altitude, 1);
            Assert.Equal(days, AltitudeSkyCalculator.DaysFor(peak.Time - Midnight));
        }

        [Fact]
        public void PeakDots_AreFoundUnderThePointer_PinnedFirst() {
            var sky = Sky(new[] { Target("A", ra: 6), Target("B", ra: 6), Target("C", ra: 8) });
            var rows = AltitudeRow.Build(sky.Targets, AltitudeSort.Name, true);
            rows[1].Pin = 0;
            var model = AltitudeSkyChart.BuildMain(sky, rows, null, Dark, false, 800, 300);
            new SvgExporter { Width = 800, Height = 300 }.ExportToString(model);   // lays the axes out
            OxyPlot.ScreenPoint At(AltitudeRow r) => new(model.Axes[0].Transform(DateTimeAxis.ToDouble(r.Night.Highest.Time)), model.Axes[1].Transform(r.Night.Highest.Altitude));
            var (b, c) = (At(rows[1]), At(rows[2]));
            Assert.Equal("B", AltitudeSkyChart.PeakAt(model, b.X + 5, b.Y).Name);   // A's dot is in the same place
            Assert.Equal("C", AltitudeSkyChart.PeakAt(model, c.X, c.Y - 5).Name);
            Assert.Null(AltitudeSkyChart.PeakAt(model, c.X + 20, c.Y));
        }

        [Fact]
        public Task ViewModel_DraggingAPeak_MovesOnlyTheDate_UntilLetGo() => OneThread.Run(async () => {
            int loads = 0;
            var vm = new AltitudeSkyViewModel(() => { System.Threading.Interlocked.Increment(ref loads); return new AltitudeSource("Home", Site, null, new[] { Target("A", ra: 6), Target("B", ra: 8) }); },
                new TwilightCalculator((_, from, _) => (from.Date.AddHours(18), from.Date.AddHours(30))), new MoonCalculator((_, _) => 20, (_, _) => (0.5, true)),
                Moon, (_, _) => -30, () => Midnight, Sidereal);
            Assert.False(vm.BeginPeakDrag(null));
            vm.Activate();
            await vm.ComputeAsync();
            for (int i = 0; i < 100 && System.Threading.Volatile.Read(ref loads) < 2; i++) { await Task.Delay(20); }   // Activate's own may still be loading
            int before = loads;
            var night = vm.Sky;
            var peakOfB = vm.Rows[1].Night.Highest.Time;

            Assert.True(vm.BeginPeakDrag(vm.Rows[0]));
            vm.MovePeak(TimeSpan.FromHours(-1));
            Assert.Equal(Evening.AddDays(15), vm.Evening);
            Assert.Equal(vm.Evening, vm.Preview.Evening);
            Assert.InRange((vm.Preview.Peak.Time - Midnight).TotalMinutes, -61, -57);
            Assert.Contains("Sun 3 Jan 2027", vm.NightText);
            Assert.Same(night, vm.Sky);
            for (int i = 0; i < 100 && vm.Moon == night.Moon; i++) { await Task.Delay(50); }
            Assert.Equal(Evening.AddDays(15), vm.Moon.Track[0].Time.Date);
            var model = AltitudeSkyChart.BuildPeak(vm.Sky, vm.Preview, Dark, 800);
            ((IPlotModel)model).Update(true);
            Assert.Null(model.GetLastPlotException());
            Assert.Single(model.Series.OfType<AreaSeries>());      // its window, shaded green
            Assert.All(model.Series, s => Assert.Equal("A", s.Title ?? ((AltitudeRow)s.Tag).Name));
            Assert.Equal(2, model.Annotations.OfType<LineAnnotation>().Count(a => a.Type == LineAnnotationType.Horizontal));
            Assert.True(AltitudeSkyChart.MoveCursor(model, vm.Preview.Peak.Time));
            var strip = AltitudeSkyChart.BuildStripPeak(vm.Sky, vm.Lines, vm.Preview, Dark);
            ((IPlotModel)strip).Update(true);
            Assert.Null(strip.GetLastPlotException());
            var bars = strip.Annotations.OfType<RectangleAnnotation>().Where(r => r.MaximumY < 10).ToList();
            Assert.NotEmpty(bars);
            Assert.All(bars, r => Assert.InRange(r.MaximumY, 0.5, 1.5));   // only A's row, the first under the category
            Assert.Contains("peaks 23:0", Assert.Single(model.Annotations.OfType<TextAnnotation>()).Text);
            await vm.ComputeAsync();                 // such as a profile change: waits for the drag to end
            Assert.Equal(before, loads);

            await vm.EndPeakDrag();
            Assert.Equal(before + 1, loads);
            Assert.Null(vm.Preview);
            Assert.Same(vm.Sky.Moon, vm.Moon);
            Assert.Equal(new[] { "A" }, vm.Pinned.Select(r => r.Name));   // the dragged target stays drawn
            Assert.Equal(Evening.AddDays(15), vm.Sky.Evening);
            Assert.InRange((vm.Rows[1].Night.Highest.Time.AddDays(-15) - peakOfB).TotalMinutes, -65, -53);   // the others moved too

            // Let go where it started: nothing to work out.
            Assert.True(vm.BeginPeakDrag(vm.Rows[0]));
            vm.MovePeak(TimeSpan.FromHours(1));
            vm.MovePeak(TimeSpan.Zero);
            await vm.EndPeakDrag();
            Assert.Null(vm.Preview);
            Assert.Equal(before + 1, loads);
            Assert.Equal(new[] { "A" }, vm.Pinned.Select(r => r.Name));   // dragging a pinned target doesn't unpin it
        });

        [Theory]
        [InlineData(2)]   // before noon the tab opens on yesterday's evening
        [InlineData(15)]
        public void ViewModel_TonightGoesToTodaysDate(int hour) {
            var today = Evening.AddDays(1);
            var vm = new AltitudeSkyViewModel(() => null, null, null, Moon, (_, _) => -30, () => today.AddHours(hour));
            vm.TonightCommand.Execute(null);
            Assert.Equal(today, vm.Evening);
            vm.NextCommand.Execute(null);
            vm.TonightCommand.Execute(null);
            Assert.Equal(today, vm.Evening);
        }

        [Fact]
        public async Task ViewModel_PinsAtMostSix_LettingTheOldestGo() {
            var targets = Enumerable.Range(1, 8).Select(i => Target($"T{i}", ra: i)).ToList();
            var vm = new AltitudeSkyViewModel(() => new AltitudeSource("Home", Site, null, targets),
                new TwilightCalculator((_, from, _) => (from.Date.AddHours(18), from.Date.AddHours(30))), null, Moon, (_, _) => -30, () => Midnight, Sidereal);
            await vm.ComputeAsync();
            var rows = vm.Rows.OrderBy(r => r.Name).ToList();
            foreach (var r in rows.Take(7)) { vm.Toggle(r); }
            Assert.Equal(AltitudeSkyViewModel.MaxPins, vm.Pinned.Count);
            Assert.False(rows[0].IsPinned);
            Assert.Equal(-1, rows[0].Pin);
            Assert.Equal(0, rows[6].Pin);           // took the freed slot
        }

        [Fact]
        public async Task ViewModel_ReportsAnUnreadableDatabase() {
            var vm = new AltitudeSkyViewModel(() => throw new TsDatabaseException("locked"), new TwilightCalculator((_, from, _) => (null, null)),
                null, Moon, (_, _) => -30, () => Midnight);
            await vm.ComputeAsync();
            Assert.Equal("The altitudes could not be worked out: locked", vm.Error);
            Assert.False(vm.HasSky);
        }
    }

    /// <summary>Per-filter windows: each exposure template's darkness and moon avoidance, through <see cref="IFilterRules"/>.</summary>
    public class AltitudeFilterTests {
        private static readonly ObserverSite Site = new(44.4, -76.4, 100);
        private static readonly DateTime Evening = new(2026, 12, 19);
        private static readonly DateTime Midnight = new(2026, 12, 20, 0, 0, 0);
        private static readonly NightTwilight Twilight = new(
            new DarkPeriod(Evening.AddHours(17.4), Evening.AddHours(31.7)), new DarkPeriod(Evening.AddHours(18), Evening.AddHours(31)),
            new DarkPeriod(Evening.AddHours(18.5), Evening.AddHours(30.5)));
        private static double Sidereal(DateTime t, double longitude) => 6 + (t - Midnight).TotalHours * 1.00273790935;
        private static SkyPosition Moon(DateTime t, ObserverSite s) => new(12, 0);

        private static readonly FilterPlan L = new("L", "L") { MoonAvoidance = true, MoonSeparation = 120, MoonWidth = 14, Label = "L" };
        private static readonly FilterPlan Ha = new("Ha", "Ha") { Twilight = TwilightLevel.Astronomical, Label = "Ha" };

        /// <summary>The moon rejects L before midnight; darkness is left to the sun. Counts the calls.</summary>
        private sealed class FakeRules : IFilterRules {
            public int MoonCalls;
            public string Source => "Fake";
            public bool? DarkEnough(DateTime time, FilterPlan plan) => null;
            public MoonVerdict Moon(DateTime time, SkyTarget target, FilterPlan plan) {
                MoonCalls++;
                return new MoonVerdict(plan.FilterName == "L" && time < Midnight, 120);
            }
        }

        private static SkyTarget Target(params FilterPlan[] plans) => new("Garlic Head", "Staging", 6, 40) { MinAltitude = 30, Filters = plans };

        private static AltitudeSky Sky(IFilterRules rules, params FilterPlan[] plans) =>
            AltitudeSkyCalculator.Compute(Evening, new[] { Target(plans) }, Site, Twilight, null, null, Moon, _ => -30, Sidereal, rules);

        [Fact]
        public void EachFilter_GetsItsOwnWindow_AndTheTargetsIsTheirUnion() {
            var rules = new FakeRules();
            var night = Sky(rules, L, Ha).Targets.Single();
            Assert.Equal(2, night.Filters.Count);
            var l = night.Filters[0];
            var ha = night.Filters[1];
            var lw = Assert.Single(l.Windows);
            Assert.InRange(lw.Start, Midnight.AddMinutes(-5), Midnight.AddMinutes(5));   // the moon is in the way until midnight
            var hw = Assert.Single(ha.Windows);
            Assert.True(hw.Start < lw.Start);
            Assert.Equal(hw, Assert.Single(night.Windows));                                // Ha alone keeps the target usable
            int i = night.IndexAt(Midnight.AddHours(-1));
            Assert.Equal("moon 90° away, needs 120°", l.Blocked[i]);
            Assert.Null(ha.Blocked[i]);
            Assert.True(rules.MoonCalls < night.Moments.Count / 3, $"{rules.MoonCalls} calls");  // the coarse grid, not every moment
        }

        [Fact]
        public void WhenNoFilterCanBeUsed_TheTargetSaysWhy() {
            var night = Sky(new FakeRules(), L).Targets.Single();
            var m = night.At(Midnight.AddHours(-1));
            Assert.Equal("moon 90° away, needs 120°", m.Blocked);
            Assert.False(m.InWindow);
            var both = Sky(new FakeRules(), L, L with { FilterName = "L2", Label = "L2", MoonAvoidance = false, Twilight = TwilightLevel.Nighttime }).Targets.Single();
            Assert.Null(both.At(Midnight.AddHours(-1)).Blocked);
        }

        [Fact]
        public void WithoutMoon_SkipsMoonAvoidance_ForTheQuickFirstPass() {
            var rules = new FakeRules();
            var sky = Sky(new WithoutMoon(rules), L);
            Assert.Equal(0, rules.MoonCalls);
            Assert.False(sky.HasMoonAvoidance);
            Assert.Equal("Fake", sky.RulesSource);
            Assert.True(Sky(rules, L).HasMoonAvoidance);
        }

        [Fact]
        public void MoonTimeline_FindsTheChange_ToTheMoment_WithFewCalls() {
            int calls = 0;
            var timeline = new AltitudeSkyCalculator.MoonTimeline(i => { calls++; return new MoonVerdict(i >= 37, 60); }, 200);
            var verdicts = Enumerable.Range(0, 200).Select(i => timeline.At(i).Rejected).ToList();
            Assert.Equal(Enumerable.Range(0, 200).Select(i => i >= 37), verdicts);
            Assert.True(calls < 30, $"{calls} calls");
        }

        [Fact]
        public void FilterPlans_AreLabelledByFilter_WithTheTemplateWhereAFilterRepeats() {
            var plans = AltitudeSkyViewModel.ToFilterPlans(new[] {
                new TsFilterPlan("Ha", "Ha 300s", 0, 0, true, 60, 7, 0, 0, 0, false),
                new TsFilterPlan("Ha", "Ha 600s", 2, 0, false, 0, 0, 0, 0, 0, false),
                new TsFilterPlan("OIII", "OIII", 9, 5, false, 0, 0, 0, 0, 0, false),
            });
            Assert.Equal(new[] { "Ha · Ha 300s", "Ha · Ha 600s", "OIII" }, plans.Select(p => p.Label));
            Assert.Equal(TwilightLevel.Civil, plans[2].Twilight);   // out-of-range levels are clamped
            Assert.Equal("full darkness · moon avoidance 60° (width 7)", plans[0].RulesText);
            Assert.EndsWith(" +5 min · no moon avoidance", plans[2].RulesText);
        }

        [Fact]
        public async Task ViewModel_ShowsFiltersOnlyByPlusAndMinus_NotByPinning() {
            var targets = new[] { Target(L, Ha), new SkyTarget("Plain", "Staging", 8, 40) { MinAltitude = 30 } };
            var rules = new FakeRules();
            var vm = new AltitudeSkyViewModel(() => new AltitudeSource("Home", Site, null, targets),
                new TwilightCalculator((_, from, _) => (from.Date.AddHours(18), from.Date.AddHours(30))), null, Moon, (_, _) => -30, () => Midnight, Sidereal,
                filterRules: _ => rules);
            await vm.ComputeAsync();
            Assert.True(vm.Sky.HasMoonAvoidance);   // the second pass ran
            Assert.Equal(3, vm.Lines.Count);        // their category, and the two
            var garlic = vm.Rows.Single(r => r.Name == "Garlic Head");
            var plain = vm.Rows.Single(r => r.Name == "Plain");
            Assert.True(garlic.HasFilters);
            Assert.False(plain.HasFilters);

            vm.Toggle(garlic);                      // pinning doesn't open its filters
            Assert.True(garlic.IsPinned);
            Assert.False(garlic.IsExpanded);
            Assert.Equal(3, vm.Lines.Count);
            vm.ToggleExpanded(garlic);
            Assert.True(garlic.IsExpanded);
            Assert.Equal(5, vm.Lines.Count);
            var subs = vm.Lines.OfType<FilterRow>().ToList();
            Assert.Equal(new[] { "L", "Ha" }, subs.Select(f => f.Label));
            Assert.All(subs, f => Assert.Same(garlic, f.Parent));
            var order = vm.Lines.ToList();
            Assert.Equal(order.IndexOf(garlic) + 1, order.IndexOf(subs[0]));
            Assert.Equal("the moon", subs[0].MainBlock);
            Assert.Contains("L ", garlic.FiltersDetail);

            vm.ToggleExpanded(garlic);
            Assert.Equal(3, vm.Lines.Count);
            vm.ToggleExpanded(plain);               // nothing to open
            Assert.Equal(3, vm.Lines.Count);
            vm.ToggleExpanded(garlic);
            vm.Sort = vm.SortChoices.Single(c => c.Sort == AltitudeSort.Name);
            Assert.Equal(5, vm.Lines.Count);        // stays open through another order
            garlic = vm.Rows.Single(r => r.Name == "Garlic Head");   // a new order makes new rows
            vm.Toggle(garlic);                      // unpinning doesn't close them
            Assert.False(garlic.IsPinned);
            Assert.True(garlic.IsExpanded);
            Assert.Equal(5, vm.Lines.Count);
        }

        [Fact]
        public async Task ViewModel_DraggedWindow_TakesMoonAvoidanceIn_WhenThePointerRests() {
            var vm = new AltitudeSkyViewModel(() => new AltitudeSource("Home", Site, null, new[] { Target(L) }),
                new TwilightCalculator((_, from, _) => (from.Date.AddHours(18), from.Date.AddHours(30))), null, Moon, (_, _) => -30, () => Midnight, Sidereal,
                filterRules: _ => new RejectAfter(Evening.AddDays(5)));
            await vm.ComputeAsync();
            var row = vm.Rows.Single();
            Assert.True(vm.BeginPeakDrag(row));
            Assert.False(vm.Preview.MoonPending);      // the night on the chart is checked already
            vm.MovePeak(TimeSpan.FromMinutes(-60));
            Assert.True(vm.Preview.MoonPending);
            Assert.True(vm.Preview.Shown.Night.HasWindow);
            for (int i = 0; i < 100 && vm.Preview.MoonPending; i++) { await Task.Delay(50); }
            Assert.False(vm.Preview.MoonPending);
            Assert.False(vm.Preview.Shown.Night.HasWindow);
            Assert.False(vm.Preview.Shown.Filters.Single().Night.HasWindow);
            vm.MovePeak(TimeSpan.FromMinutes(-64));    // moving again goes back to the quick rules
            Assert.True(vm.Preview.MoonPending);
            await vm.EndPeakDrag();
            Assert.Null(vm.Preview);
        }

        /// <summary>The moon is in the way on every night from a date on.</summary>
        private sealed class RejectAfter : IFilterRules {
            private readonly DateTime date;
            public RejectAfter(DateTime date) { this.date = date; }
            public string Source => "Fake";
            public bool? DarkEnough(DateTime time, FilterPlan plan) => null;
            public MoonVerdict Moon(DateTime time, SkyTarget target, FilterPlan plan) => new(time > date, 120);
        }

        [Fact]
        public void Strip_DrawsFilterSubRows_InTheirFiltersColours() {
            var sky = Sky(new FakeRules(), L, Ha);
            var row = AltitudeRow.Build(sky.Targets, AltitudeSort.WindowStart, true).Single();
            var lines = new List<object> { row };
            lines.AddRange(row.Filters);
            var strip = AltitudeSkyChart.BuildStrip(sky, lines, null, new ChartColors(OxyColors.White, OxyColors.Black, OxyColors.Gray, OxyColors.Orange));
            ((IPlotModel)strip).Update(true);
            Assert.Null(strip.GetLastPlotException());
            var rects = strip.Annotations.OfType<RectangleAnnotation>().ToList();
            var ha = FilterColors.For("Ha");
            Assert.Contains(rects, r => r.Fill.R == ha.R && r.Fill.G == ha.G && r.Fill.B == ha.B && r.MinimumY > 1.5 && r.MaximumY < 2.5);
        }
    }

    /// <summary>The query behind the Target Altitudes tab, against TS's tables (schema v28, the columns it reads).</summary>
    public sealed class TsSkyTargetsTests : IDisposable {
        private const string Profile = "ca1c068d-86ad-4972-a4b3-6a14477a1d95";
        private readonly string path = Path.Combine(Path.GetTempPath(), $"ts-sky-{Guid.NewGuid():N}.sqlite");

        public TsSkyTargetsTests() {
            using var conn = new SQLiteConnection($"Data Source={path}");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
CREATE TABLE project (Id INTEGER NOT NULL, profileId TEXT NOT NULL, name TEXT NOT NULL, state INTEGER, minimumtime INTEGER, minimumaltitude REAL,
  usecustomhorizon INTEGER, horizonoffset REAL, meridianwindow INTEGER, maximumAltitude REAL DEFAULT 0, PRIMARY KEY(Id));
CREATE TABLE target (Id INTEGER NOT NULL, name TEXT NOT NULL, active INTEGER NOT NULL, ra REAL, dec REAL, epochcode INTEGER NOT NULL, projectid INTEGER, rotation REAL DEFAULT 12.5, PRIMARY KEY(Id));
CREATE TABLE exposuretemplate (Id INTEGER NOT NULL, profileId TEXT NOT NULL, name TEXT NOT NULL, filtername TEXT NOT NULL, twilightlevel INTEGER,
  minutesOffset INTEGER, moonavoidanceenabled INTEGER, moonavoidanceseparation REAL, moonavoidancewidth INTEGER, moonrelaxscale REAL, moonrelaxmaxaltitude REAL,
  moonrelaxminaltitude REAL, moondownenabled INTEGER, PRIMARY KEY(Id));
CREATE TABLE exposureplan (Id INTEGER NOT NULL, profileId TEXT NOT NULL, targetid INTEGER, exposureTemplateId INTEGER, enabled INTEGER DEFAULT 1, PRIMARY KEY(Id));
INSERT INTO project VALUES (1, @p, 'Active', 1, 30, 25, 1, 5, 60, 80), (2, @p, 'Shelved', 2, 0, 0, 0, 0, 0, 0), (3, 'other', 'Theirs', 1, 0, 0, 0, 0, 0, 0);
INSERT INTO target (Id, name, active, ra, dec, epochcode, projectid) VALUES (10, 'M 31', 1, 0.71, 41.3, 2, 1), (11, 'Off', 0, 5.5, -5, 2, 1), (20, 'M 81', 1, 9.9, 69, 2, 2), (21, 'No position', 1, NULL, NULL, 2, 2),
  (30, 'Theirs', 1, 1, 1, 2, 3);
INSERT INTO exposuretemplate VALUES (100, @p, 'L', 'L', 0, 0, 1, 120, 14, 2, 5, -15, 1), (101, @p, 'Ha', 'Ha', 2, -10, 0, 0, 0, 0, 0, 0, 0),
  (102, @p, 'O', 'O', 3, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL);
INSERT INTO exposureplan VALUES (1, @p, 10, 100, 1), (2, @p, 10, 101, 1), (3, @p, 10, 102, 0), (4, @p, 10, 100, 1);";
            cmd.Parameters.AddWithValue("@p", Profile);
            cmd.ExecuteNonQuery();
        }

        [Fact]
        public void LoadsEveryTargetWithAPosition_ActiveOrNot_WithItsProjectsRules() {
            var list = new TsDatabase(path).LoadSkyTargets(Profile.ToUpperInvariant());
            Assert.Equal(new[] { "M 31", "Off", "M 81" }, list.Select(t => t.Name));
            var m31 = list[0];
            Assert.Equal(new TsSkyTarget("M 31", "Active", true, 1, 0.71, 41.3, 2, 25, 80, true, 5, 60, 30, 2) { Rotation = 12.5, Filters = m31.Filters }, m31); // the disabled civil plan doesn't count
            // Each template of an enabled plan once (L is in two plans), with its darkness and moon settings.
            Assert.Equal(new[] {
                new TsFilterPlan("L", "L", 0, 0, true, 120, 14, 2, 5, -15, true),
                new TsFilterPlan("Ha", "Ha", 2, -10, false, 0, 0, 0, 0, 0, false),
            }, m31.Filters);
            Assert.Empty(list[1].Filters ?? Array.Empty<TsFilterPlan>());
            Assert.Null(list[1].TwilightLevel);   // no exposure plans
            Assert.False(list[1].TargetActive);
            Assert.Equal(2, list[2].ProjectState);
        }

        public void Dispose() {
            SQLiteConnection.ClearAllPools();
            try { File.Delete(path); } catch (IOException) { }
        }
    }
}
