using Nina.Plugin.TargetStatus.Dockables;
using Nina.Plugin.TargetStatus.NightPlanning;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Series;
using System;
using System.Linq;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    public class AltitudeChartTests {
        private static readonly ObserverSite Site = new(44.4, -76.4, 100);
        private static readonly DateTime Dusk = new(2026, 12, 19, 18, 33, 0);
        private static readonly NightTwilight Twilight = new(
            new DarkPeriod(Dusk.AddMinutes(-70), Dusk.AddHours(13).AddMinutes(10)),
            new DarkPeriod(Dusk.AddMinutes(-35), Dusk.AddHours(12).AddMinutes(10)),
            new DarkPeriod(Dusk, Dusk.AddHours(11).AddMinutes(39)));

        // Sidereal time chosen so the target (RA 6h) transits at midnight; the moon stays put, 30° up at most.
        private static double Sidereal(DateTime t, double longitude) => 6 + (t - Dusk.Date.AddDays(1)).TotalHours * 1.00273790935;
        private static SkyPosition Moon(DateTime t, ObserverSite s) => new(12, 0);

        private static AltitudeNight Night(Func<double, double?> horizon = null) =>
            AltitudeChart.Compute("Garlic Head", 6, 40, 30, 0, Site, Twilight, Dusk.AddHours(2), horizon, Moon, Sidereal);
        private static readonly ChartColors Dark = new(OxyColors.White, OxyColors.Black, OxyColors.Gray, OxyColors.Orange);

        [Fact]
        public void Night_RunsFromAnHourBeforeCivilDusk_ToAnHourAfterCivilDawn_OnWholeHours() {
            var n = Night();
            Assert.Equal(new DateTime(2026, 12, 19, 16, 0, 0), n.From);
            Assert.Equal(new DateTime(2026, 12, 20, 9, 0, 0), n.To);
            Assert.Equal(TimeSpan.FromMinutes(5), n.Samples[1].Time - n.Samples[0].Time);
        }

        [Fact]
        public void Highest_IsAtTransit_At90MinusLatitudePlusDec() {
            var top = Night().Highest;
            Assert.Equal(new DateTime(2026, 12, 20, 0, 0, 0), top.Time);
            Assert.Equal(90 - 44.4 + 40, top.Altitude, 1);
            Assert.InRange(top.Azimuth, 179, 181); // due south
        }

        [Fact]
        public void Tip_GivesTimeAltitudeMoonAndHorizon_NotAzimuth() {
            var s = Night(az => 20).At(new DateTime(2026, 12, 20, 0, 0, 0));
            Assert.Contains("00:00", s.Tip);
            Assert.Contains("Altitude 86°", s.Tip);
            Assert.DoesNotContain("Azimuth", s.Tip);
            Assert.Contains("Horizon 20°", s.Tip);
            Assert.Contains("Moon", s.Tip);
        }

        [Fact]
        public void Chart_HasLabelledAxes_AndNoGrid_NowOrLimitLines() {
            var model = AltitudeChart.Build(Night(az => 10), Dark);
            ((IPlotModel)model).Update(true);
            Assert.Null(model.GetLastPlotException());

            Assert.All(model.Axes, a => Assert.True(string.IsNullOrEmpty(a.Title)));
            Assert.All(model.Axes, a => Assert.Equal(LineStyle.None, a.MajorGridlineStyle));
            Assert.Equal(new[] { "Horizon", "Moon" }, model.Series.Take(2).Select(s => s.Title));

            // Only an unlabelled dot on the transit, plain vertical lines at dark and dawn, and faint dotted guides at 30° and 60°.
            var dot = Assert.Single(model.Annotations.OfType<PointAnnotation>());
            Assert.Null(dot.Text);
            Assert.Equal(AltitudeChart.X(new DateTime(2026, 12, 20, 0, 0, 0)), dot.X);
            var lines = model.Annotations.OfType<LineAnnotation>().ToList();
            Assert.Equal(2, lines.Count(l => l.Type == LineAnnotationType.Vertical));
            var guides = lines.Where(l => l.Type == LineAnnotationType.Horizontal).ToList();
            Assert.Equal(new[] { 30.0, 60.0 }, guides.Select(l => l.Y));
            Assert.All(guides, l => { Assert.Equal(LineStyle.Dot, l.LineStyle); Assert.True(l.Color.A < 128); });
            Assert.All(model.Annotations.OfType<TextualAnnotation>(), a => Assert.True(string.IsNullOrEmpty(a.Text)));
        }

        [Fact]
        public void Axes_HaveFewLabels() {
            var model = AltitudeChart.Build(Night(), Dark);   // 16:00 to 09:00
            Assert.Equal(30, model.Axes[1].MajorStep);        // 30°, 60° and 90°; 0 isn't labelled
            Assert.Equal("", model.Axes[1].LabelFormatter(0));
            Assert.Equal("60°", model.Axes[1].LabelFormatter(60));
            Assert.Equal(4.0 / 24, model.Axes[0].MajorStep, 6); // 16:00, 20:00, 00:00, 04:00, 08:00
        }

        [Fact]
        public void MoonCurve_HasItsOwnTooltip() {
            var model = AltitudeChart.Build(Night(), Dark);
            var moon = (LineSeries)model.Series.Single(s => s.Title == "Moon");
            Assert.Equal("{MoonTip}", moon.TrackerFormatString);
            var s = Night().At(new DateTime(2026, 12, 20, 0, 0, 0));
            Assert.StartsWith("Moon\n00:00\nAltitude ", s.MoonTip);
            Assert.Contains("° from the target", s.MoonTip);
            Assert.DoesNotContain("Azimuth", s.MoonTip);

            // Hovering the moon's curve gives the moon's tooltip.
            SvgExporter.ExportToString(model, 800, 300, false);
            var at = new DateTime(2026, 12, 19, 22, 0, 0);
            var hit = moon.GetNearestPoint(moon.Transform(new DataPoint(AltitudeChart.X(at), Night().At(at).MoonAltitude)), false);
            Assert.NotNull(hit);
            Assert.StartsWith("Moon\n22:00", hit.Text);
        }

        [Fact]
        public void DropLines_AreNeverInfinite_EvenWithoutAChart() {
            foreach (var hit in new object[] { null, new TrackerHitResult { Position = new ScreenPoint(120, 40) } }) {
                var r = (OxyRect)AltitudeChartView.DropLines.Convert(hit, typeof(OxyRect), null, System.Globalization.CultureInfo.InvariantCulture);
                Assert.True(double.IsFinite(r.Left) && double.IsFinite(r.Top) && double.IsFinite(r.Width) && double.IsFinite(r.Height));
            }
        }

        [Fact]
        public void PlanEnd_IsADotOnTheCurve_LabelledWithItsTime() {
            var end = new DateTime(2026, 12, 20, 1, 40, 0);
            var n = Night() with { PlanEnd = end };
            var dot = Assert.Single(AltitudeChart.Build(n, Dark).Annotations.OfType<PointAnnotation>(), p => p.Text != null);
            Assert.Equal("01:40", dot.Text.Trim());
            Assert.Equal(AltitudeChart.X(end), dot.X);
            Assert.Equal(n.At(end).Altitude, dot.Y);
            Assert.Equal(OxyColors.White, dot.Fill);        // dots and label are in the theme's text colour
            Assert.Equal(OxyColors.White, dot.TextColor);
        }

        [Fact]
        public void Now_IsADashedLineWithText_OnlyInsideTheNight() {
            var now = new DateTime(2026, 12, 19, 21, 10, 0);
            var model = AltitudeChart.Build(Night(), Dark, now: now);
            var line = Assert.Single(model.Annotations.OfType<LineAnnotation>(), l => l.X == AltitudeChart.X(now));
            Assert.Equal(LineAnnotationType.Vertical, line.Type);
            Assert.Equal(LineStyle.Dash, line.LineStyle);
            Assert.Equal("Now", Assert.Single(model.Annotations.OfType<TextAnnotation>()).Text);

            var outside = AltitudeChart.Build(Night(), Dark, now: now.AddDays(2));
            Assert.Empty(outside.Annotations.OfType<TextAnnotation>());
        }

        [Fact]
        public void MoonDistance_IsForTheGivenTime() {
            var n = Night();
            Assert.Equal($"Moon {n.At(Dusk.AddHours(2)).MoonAngle:0}° away", AltitudeChart.MoonDistance(n, Dusk.AddHours(2)));
            Assert.Null(AltitudeChart.MoonDistance(n, Dusk.AddDays(3)));
            Assert.Null(AltitudeChart.MoonDistance(null, Dusk));
        }

        [Theory]
        [InlineData(5, 1)]
        [InlineData(10, 2)]
        [InlineData(17, 4)]
        [InlineData(24, 6)]
        public void HourStep_KeepsTimeLabelsToAboutFive(double hours, int step) => Assert.Equal(step, AltitudeChart.HourStep(TimeSpan.FromHours(hours)));

        [Fact]
        public void Curve_IsGreenWithAFill_WithinTheProjectLimits_GreyElsewhere_AsInTargetPreview() {
            var model = AltitudeChart.Build(Night(), Dark);
            var pieces = model.Series.OfType<AreaSeries>().Where(s => s.Title == "Garlic Head").ToList();
            Assert.Contains(pieces, p => p.Color == NightPlanChart.AllowedColor(Dark) && p.Fill.A == 60);
            Assert.Contains(pieces, p => p.Color.R == 255 && p.Color.A == 130 && p.Fill.A == 22);
            Assert.All(pieces, p => Assert.Equal(0, p.ConstantY2));
        }

        [Fact]
        public void MoonCurve_CanBeHidden() {
            Assert.Contains(AltitudeChart.Build(Night(), Dark).Series, s => s.Title == "Moon");
            Assert.DoesNotContain(AltitudeChart.Build(Night(), Dark, showMoon: false).Series, s => s.Title == "Moon");
        }

        [Fact]
        public void Tooltip_IsTheSampleNearestThePointer() {
            var n = Night();
            var model = AltitudeChart.Build(n, Dark);
            SvgExporter.ExportToString(model, 800, 300, false); // lays the chart out, so screen positions mean something
            var target = model.Series.OfType<AreaSeries>().First(s => s.Title == "Garlic Head" && s.Points[0].X < AltitudeChart.X(Dusk.AddHours(5)) && s.Points[^1].X > AltitudeChart.X(Dusk.AddHours(6)));
            var hit = target.GetNearestPoint(target.Transform(new DataPoint(AltitudeChart.X(new DateTime(2026, 12, 20, 0, 1, 0)), 86)), false);
            Assert.NotNull(hit);
            Assert.StartsWith("Garlic Head\n00:00\nAltitude 86°", hit.Text);
        }
    }
}
