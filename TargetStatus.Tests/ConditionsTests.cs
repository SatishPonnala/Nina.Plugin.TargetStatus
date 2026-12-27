using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Session;
using OxyPlot;
using OxyPlot.Axes;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Nina.Plugin.TargetStatus.Tests {

    public class ConditionsTests {
        private static readonly DateTime Day = new(2026, 12, 21);
        private static DateTime H(double hours) => Day.AddHours(hours);
        private static readonly NightTwilight Twilight = new(new DarkPeriod(H(17.5), H(30.5)), new DarkPeriod(H(18), H(30)), new DarkPeriod(H(18.5), H(29.5)));
        private static readonly ChartColors Dark = new(OxyColors.White, OxyColors.Black, OxyColors.Gray, OxyColors.Orange);

        private static ConditionsSample Reading(double at, double humidity, string source = Conditions.Weather, double? temperature = 5, double? dewPoint = null) =>
            new() { Time = H(at), Source = source, Device = source == Conditions.PowerBox ? "Pegasus UPBv2" : "PPBAdvance PPBA9KGL4JA", Humidity = humidity, Temperature = temperature, DewPoint = dewPoint };

        /// <summary>A reading every <paramref name="minutes"/> from <paramref name="from"/> to <paramref name="to"/> hours, humidity from a function of the hour.</summary>
        private static IEnumerable<ConditionsSample> Readings(double from, double to, double minutes, Func<double, double> humidity, string source = Conditions.Weather) {
            int steps = (int)Math.Round((to - from) * 60 / minutes);
            for (int i = 0; i <= steps; i++) {
                double h = from + i * minutes / 60;
                yield return Reading(h, humidity(h), source);
            }
        }

        #region Settings

        [Fact]
        public void Settings_Default_ToTheWeatherDeviceOnly_EveryMinute() {
            var s = ConditionsSettings.InMemory();
            Assert.Equal(PowerBoxSource.Off, s.PowerBox);
            Assert.Equal((80.0, 70.0), (s.HfrStripPixels, s.HumidityStripPixels));
            Assert.Equal("", s.PowerBoxDriver);
            Assert.True(s.UseWeather);
            Assert.Equal(60, s.PollSeconds);
        }

        [Fact]
        public void Settings_ShowEveryPartOfTheChart_ByDefault_AndRememberWhatIsHidden() {
            var saved = new Dictionary<string, string>();
            var s = new ConditionsSettings((k, d) => saved.TryGetValue(k, out var v) ? v : d, (k, v) => saved[k] = v);
            Assert.True(s.ShowPlan && s.ShowMoon && s.ShowHfr && s.ShowHumidity);

            s.ShowHfr = false;
            s.ShowMoon = false;
            Assert.Equal("false", saved["Conditions.ShowHfr"]);
            var again = new ConditionsSettings((k, d) => saved.TryGetValue(k, out var v) ? v : d, (k, v) => saved[k] = v);
            Assert.Equal((true, false, false, true), (again.ShowPlan, again.ShowMoon, again.ShowHfr, again.ShowHumidity));
            // Only the chart changes: the humidity sources aren't set up again.
            Assert.True(ConditionsSettings.IsChartOnly(nameof(ConditionsSettings.ShowHumidity)));
        }

        [Fact]
        public void Settings_AreSavedUnderTheirOwnNames_AndKeptInRange() {
            var saved = new Dictionary<string, string>();
            var s = new ConditionsSettings((k, d) => saved.TryGetValue(k, out var v) ? v : d, (k, v) => saved[k] = v);
            var changed = new List<string>();
            s.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            s.PowerBox = PowerBoxSource.NinaSwitch;
            s.PowerBoxDriver = "  ASCOM.PegasusAstro.UPBv2.ObservingConditions ";
            s.UseWeather = false;
            s.PollSeconds = 2;

            Assert.Equal("NinaSwitch", saved["Conditions.PowerBox"]);
            Assert.Equal("ASCOM.PegasusAstro.UPBv2.ObservingConditions", s.PowerBoxDriver);
            Assert.False(s.UseWeather);
            Assert.Equal(ConditionsSettings.MinPollSeconds, s.PollSeconds);
            Assert.Equal(new[] { "PowerBox", "PowerBoxDriver", "UseWeather", "PollSeconds" }, changed);

            saved["Conditions.PowerBox"] = "Nonsense";
            Assert.Equal(PowerBoxSource.Off, s.PowerBox);

            s.HfrStripPixels = 5;
            s.HumidityStripPixels = 123.4;
            Assert.Equal((ConditionsSettings.MinStripPixels, 123.0), (s.HfrStripPixels, s.HumidityStripPixels));
            Assert.True(ConditionsSettings.IsChartOnly(nameof(ConditionsSettings.HfrStripPixels)));
            Assert.False(ConditionsSettings.IsChartOnly(nameof(ConditionsSettings.PowerBox)));
        }

        #endregion

        #region Sources

        [Fact]
        public void Gauges_ThePowerBoxsHumidityTemperatureAndDewPoint_ByName_NotItsHeatersOrBoard() {
            var r = Conditions.FromGauges("Pegasus UPBv2", new[] {
                ("Dew heater A", 50.0), ("Board temperature", 41.0), ("Temperature", 4.5), ("Humidity", 82.0), ("Dewpoint", 1.7), ("Input voltage", 12.3),
            });
            Assert.Equal(new ConditionsReading("Pegasus UPBv2", 82, 4.5, 1.7), r);

            Assert.True(Conditions.FromGauges("Lights", new[] { ("Port 1", 1.0) }).IsEmpty);
            Assert.Null(Conditions.FromGauges("Odd", new[] { ("Humidity", 140.0) }).Humidity); // out of range: not reported
        }

        [Theory]
        [InlineData(10, 50, 0.0)]
        [InlineData(5, 85, 2.7)]
        [InlineData(20, 100, 20)]
        [InlineData(-5, 70, -9.6)]
        public void DewPoint_FromTemperatureAndHumidity(double celsius, double humidity, double expected) {
            Assert.Equal(expected, Conditions.DewPointOf(celsius, humidity)!.Value, 1);
        }

        [Fact]
        public void Driver_TheChosenOne_ElsePegasussOwn() {
            var installed = new[] { ("ASCOM.OpenWeatherMap.ObservingConditions", "PPBAdvance PPBA9KGL4JA"), ("ASCOM.PegasusAstro.UPBv2.ObservingConditions", "Pegasus Astro UPBv2") };
            Assert.Equal("ASCOM.PegasusAstro.UPBv2.ObservingConditions", Conditions.PickDriver("", installed));
            Assert.Equal("ASCOM.Simulator.ObservingConditions", Conditions.PickDriver("ASCOM.Simulator.ObservingConditions", installed));
            Assert.Null(Conditions.PickDriver(null, installed.Take(1)));
        }

        private sealed class FakeSource : IConditionsSource {
            public FakeSource(string name, Func<ConditionsReading> read) { Name = name; this.read = read; }
            private readonly Func<ConditionsReading> read;
            public string Name { get; }
            public string State => "not connected";
            public bool Disposed { get; private set; }
            public ConditionsReading Read() => read();
            public void Dispose() => Disposed = true;
        }

        [Fact]
        public void Monitor_ReportsEachSourcesReading_AndWhyTheOthersReadNothing() {
            var settings = ConditionsSettings.InMemory();
            var made = new List<FakeSource>();
            var monitor = new ConditionsMonitor(settings, s => {
                var list = new List<FakeSource> {
                    new(Conditions.PowerBox, () => new ConditionsReading("Pegasus UPBv2", 81.5, 4.2, 1.3)),
                    new(Conditions.Weather, () => s.UseWeather ? throw new InvalidOperationException("weather service down") : null),
                };
                made.AddRange(list);
                return list;
            }, start: false);
            var readings = new List<ConditionsSample>();
            monitor.Reading += readings.Add;

            monitor.Poll(H(22));
            var sample = Assert.Single(readings);
            Assert.Equal((H(22), Conditions.PowerBox, "Pegasus UPBv2", 81.5, 4.2, 1.3), (sample.Time, sample.Source, sample.Device, sample.Humidity, sample.Temperature, sample.DewPoint));
            Assert.Collection(monitor.Statuses,
                s => Assert.Equal((Conditions.PowerBox, "Pegasus UPBv2: 82% · 4.2 °C · dew point 1.3 °C", true), (s.Source, s.Text, s.Ok)),
                s => Assert.Equal((Conditions.Weather, "weather service down", false), (s.Source, s.Text, s.Ok)));

            // A change of settings makes the sources afresh, letting go of the old ones.
            settings.UseWeather = false;
            monitor.Poll(H(22.1));
            Assert.Equal(4, made.Count);
            Assert.True(made[0].Disposed && made[1].Disposed);
            Assert.Equal((false, "not connected"), (monitor.Statuses[1].Ok, monitor.Statuses[1].Text));
            Assert.Equal(2, readings.Count);
            monitor.Dispose();
            Assert.True(made[2].Disposed);
        }

        #endregion

        #region Log, layout and chart

        [Fact]
        public void Log_KeepsReadingsInOrder_DropsRepeats_AndSavesThem() {
            var log = new SessionLog { Night = Day };
            Assert.True(log.RecordConditions(Reading(22, 80)));
            Assert.True(log.RecordConditions(Reading(21.5, 75)));
            Assert.True(log.RecordConditions(Reading(22, 70, Conditions.PowerBox)));
            Assert.False(log.RecordConditions(new ConditionsSample { Time = H(22).AddSeconds(2), Source = Conditions.Weather, Humidity = 81 }));
            Assert.Equal(new[] { 75.0, 80, 70 }, log.Conditions.Select(c => c.Humidity!.Value));

            var back = SessionStore.Deserialize(SessionStore.Serialize(log));
            Assert.Equal(3, back.Conditions.Count);
            Assert.Equal(("PPBAdvance PPBA9KGL4JA", 5.0), (back.Conditions[1].Device, back.Conditions[1].Temperature!.Value));
            // Nights saved before humidity was recorded still read.
            Assert.Empty(SessionStore.Deserialize("{\"Night\":\"2026-12-01T00:00:00\"}").Conditions);
        }

        [Fact]
        public void Layout_OneHumidityLinePerSource_WeatherDeviceFirst_BrokenWhereReadingsStopped() {
            var log = new SessionLog { Night = Day };
            log.Conditions.AddRange(Readings(19, 30, 10, h => 60, Conditions.PowerBox));
            log.Conditions.AddRange(Readings(19, 22, 1, h => 60 + (h - 19) * 5));
            log.Conditions.AddRange(Readings(23, 26, 1, h => 80 + (h - 23) * 3)); // NINA closed 22:00–23:00
            log.Conditions.Add(Reading(13, 40)); // the afternoon: outside the chart
            var n = SessionLayout.Build(log, Twilight, H(26), live: true);

            Assert.Equal(new[] { Conditions.Weather, Conditions.PowerBox }, n.Humidity.Select(l => l.Source));
            var box = n.Humidity[0];
            Assert.Equal("Weather (PPBAdvance PPBA9KGL4JA)", box.Label);
            Assert.DoesNotContain(box.Points, p => p.Time < H(17));
            Assert.Single(box.Points, p => p.BreakBefore);
            Assert.Equal(H(23), box.Points.Single(p => p.BreakBefore).Time);
            Assert.DoesNotContain(n.Humidity[1].Points, p => p.BreakBefore); // every 10 minutes is its normal pace
        }

        [Fact]
        public void Layout_HumidityTooltip_GivesTemperatureDewPointAndSpread() {
            var log = new SessionLog { Night = Day };
            log.Conditions.Add(Reading(22, 82, temperature: 5, dewPoint: 2.1));
            log.Conditions.Add(Reading(22.1, 90, temperature: 4));
            var n = SessionLayout.Build(log, Twilight, H(22.2), live: true);
            var tips = n.Humidity[0].Points.Select(p => p.Tip).ToList();

            Assert.Equal("Weather (PPBAdvance PPBA9KGL4JA) · 22:00\nHumidity 82%\nTemperature 5.0 °C · dew point 2.1 °C (2.9° spread)", tips[0]);
            Assert.Contains("dew point 2.5 °C (calculated) (1.5° spread)", tips[1]);
            Assert.DoesNotContain("limit", tips[1]);
        }

        [Fact]
        public void Layout_HumidityFigure_LatestWhileLive_RangeLater() {
            var log = new SessionLog { Night = Day };
            log.Conditions.AddRange(Readings(20, 24, 1, h => h < 23 ? 70 : 90));
            log.Conditions.AddRange(Readings(20, 24, 10, h => 65, Conditions.PowerBox));

            var live = SessionLayout.Build(log, Twilight, H(24.05), live: true).Summary.Single(i => i.Caption == "Humidity");
            Assert.Equal("90%", live.Value);
            Assert.Contains("Weather (PPBAdvance PPBA9KGL4JA): 70–90%\n", live.Tip);
            Assert.Contains("Power box (Pegasus UPBv2): 65–65%\n", live.Tip);
            Assert.Contains("Last reading: Humidity 90%", live.Tip);

            var later = SessionLayout.Build(log, Twilight, H(40), live: false).Summary.Single(i => i.Caption == "Humidity");
            Assert.Equal("70–90%", later.Value);
            Assert.Null(SessionLayout.Build(new SessionLog { Night = Day }, Twilight, H(22), live: true).Summary.FirstOrDefault(i => i.Caption == "Humidity"));
        }

        [Fact]
        public void Chart_HumidityStrip_AtTheBottom_WithATooltipPerReading() {
            var log = new SessionLog { Night = Day };
            log.AddExposure(new ExposureRecord { Start = H(20), End = H(20.1), Filter = "Ha", ExposureSeconds = 300, Target = "M 42", Hfr = 2.1 });
            log.Conditions.AddRange(Readings(19, 24, 1, h => 60 + (h - 19) * 6));
            var n = SessionLayout.Build(log, Twilight, H(24), live: true);

            var model = SessionChart.Build(n, Dark, showPlan: true, showHfr: true, height: 500, showHumidity: true);
            OxyPlot.SvgExporter.ExportToString(model, 900, 500, false);
            Assert.Null(model.GetLastPlotException());
            var rh = model.Axes.Single(a => a.Key == "rh");
            var hfr = model.Axes.Single(a => a.Key == "hfr");
            Assert.Equal((0.0, 100.0), (rh.StartPosition, rh.Maximum));
            Assert.Equal(rh.EndPosition, hfr.StartPosition, 6); // HFR sits on top of it
            Assert.True(rh.Minimum <= 55);
            Assert.DoesNotContain(model.Annotations.OfType<OxyPlot.Annotations.LineAnnotation>(), a => a.YAxisKey == "rh" && a.Type == OxyPlot.Annotations.LineAnnotationType.Horizontal && a.Y < 100); // no limit line

            var line = Assert.Single(model.Series.OfType<SessionChart.HumiditySeries>());
            var at = line.Transform(new DataPoint(DateTimeAxis.ToDouble(H(23)), 84));
            var hit = line.GetNearestPoint(at, true);
            Assert.StartsWith("Weather (PPBAdvance PPBA9KGL4JA) · 23:00\nHumidity 84%", hit.Text);

            Assert.True(SessionChart.MinHeight(n, true, true) > SessionChart.MinHeight(n, true, false));
            var without = SessionChart.Build(n, Dark, showPlan: true, showHfr: true, height: 500, showHumidity: false);
            Assert.DoesNotContain(without.Axes, a => a.Key == "rh");
        }

        [Fact]
        public void Layout_HumidityTooltip_ListsWhateverElseTheDeviceReports() {
            var log = new SessionLog { Night = Day };
            var r = new ConditionsReading("Weather station", 70, 8, null).WithExtras(1012.4, 35, -18.2, 20.81, 3.2, 6, 0);
            log.Conditions.Add(Conditions.Sample(H(22), Conditions.Weather, r));
            var tip = SessionLayout.Build(log, Twilight, H(22.1), live: true).Humidity[0].Points[0].Tip;

            Assert.Contains("\nCloud cover 35%\nSky temperature -18.2 °C\nSky quality 20.81 mag/arcsec²\nWind 3.2 m/s, gusts 6.0\nPressure 1012 hPa", tip);
            Assert.DoesNotContain("Rain", tip); // none falling
            // Nothing extra from a device that reports only humidity and temperature (a power box), and impossible values are dropped.
            Assert.Empty(Conditions.Extras(Conditions.Sample(H(22), Conditions.Weather, new ConditionsReading("PPBA", 49, 9.3, -0.9).WithExtras(double.NaN, 140, null, null, -1, null, null))));
        }

        [Fact]
        public void PowerBoxDriver_IsNotReadTwice_WhenItIsNinasWeatherDevice() {
            using var source = new AscomConditionsSource("ASCOM.PegasusAstro.PPBA.ObservingConditions", () => true);
            Assert.Null(source.Read()); // no connection attempted
            Assert.Contains("NINA's Weather device: read there", source.State);
        }

        [Fact]
        public void Chart_LanesThatDontFit_ScrollAtFullSize_AndTheRestStays() {
            // All five lanes fit: nothing to scroll, whatever is asked.
            var fits = SessionChart.LaneView(5, 5 * SessionChart.LanePixels);
            Assert.Equal(fits.All, fits.Visible);
            Assert.Equal(SessionChart.LaneRange(fits, 0), SessionChart.LaneRange(fits, 3));
            // Twelve in the room of four: four on show, each its full size, and the last one can be reached.
            var many = SessionChart.LaneView(12, 4 * SessionChart.LanePixels);
            Assert.Equal(4, many.Visible, 6);
            var (top, bottom) = SessionChart.LaneRange(many, 2);
            Assert.Equal(4, bottom - top, 6);
            Assert.Equal(SessionChart.LaneRange(many, 0).Minimum + 2, top, 6);
            Assert.True(SessionChart.LaneRange(many, 99).Maximum > 11.5);
        }

        [Fact]
        public void Chart_StripHeights_FollowTheirSplitters_WithinLimits() {
            var (rh, hfr) = SessionChart.StripShares(556, hfr: true, rh: true, hfrPixels: 150, rhPixels: 50);
            Assert.Equal((0.1, 0.3), (Math.Round(rh, 6), Math.Round(hfr, 6)));
            // Dragged too far: the strips together keep to their share and the lanes keep the rest.
            var (rh2, hfr2) = SessionChart.StripShares(556, hfr: true, rh: true, hfrPixels: 400, rhPixels: 400);
            Assert.Equal(SessionChart.MaxStripShare, rh2 + hfr2, 6);
            Assert.Equal((0.0, 0.0), SessionChart.StripShares(556, hfr: false, rh: false));
        }

        #endregion
    }
}
