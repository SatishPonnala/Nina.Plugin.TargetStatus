using NINA.Astrometry;
using Nina.Plugin.TargetStatus.NightPlanning;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Series;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.Dockables {

    /// <summary>The target and the moon at one moment, with the tooltips for the target's curve and the moon's there.</summary>
    public sealed record AltitudeSample(DateTime Time, double Altitude, double Azimuth, double MoonAltitude, double MoonAngle, double? Horizon) {
        public string Tip { get; init; }
        public string MoonTip { get; init; }
    }

    /// <summary>One night of a target's altitude, with what the chart draws around it.</summary>
    public sealed record AltitudeNight(string Title, DateTime From, DateTime To, IReadOnlyList<AltitudeSample> Samples, NightTwilight Twilight,
                                       double MinAltitude, double MaxAltitude) {
        public bool HasHorizon => Samples.Any(s => s.Horizon is > 0);
        public AltitudeSample Highest => Samples.MaxBy(s => s.Altitude);

        /// <summary>When Target Scheduler's plan for the target ends, if it is imaging it; a dot marks it on the curve.</summary>
        public DateTime? PlanEnd { get; init; }

        /// <summary>The sample nearest a time; null outside the night.</summary>
        public AltitudeSample At(DateTime time) =>
            time < From || time > To ? null : Samples.MinBy(s => Math.Abs((s.Time - time).Ticks));
    }

    /// <summary>
    /// The Imaging panel's altitude chart: the target over tonight, with time and altitude axes, drop lines to
    /// the axes and a tooltip. Display only; Target Scheduler decides when to image.
    /// </summary>
    public static class AltitudeChart {
        private const double SiderealRate = 1.00273790935;
        private static readonly TimeSpan Step = TimeSpan.FromMinutes(5);

        /// <summary>
        /// The night <paramref name="now"/> belongs to, from an hour before civil dusk to an hour after civil dawn (a day
        /// around now where it never gets dark). Positions are of date (JNOW).
        /// </summary>
        public static AltitudeNight Compute(string title, double raHours, double decDegrees, double minAltitude, double maxAltitude, ObserverSite site,
                                            NightTwilight twilight, DateTime now, Func<double, double?> horizon,
                                            Func<DateTime, ObserverSite, SkyPosition> moonPosition, Func<DateTime, double, double> siderealTime = null) {
            siderealTime ??= (t, longitude) => AstroUtil.GetLocalSiderealTime(t, longitude);
            var night = twilight?.Civil ?? twilight?.Nautical ?? twilight?.Astronomical;
            var from = Hour(night?.Dusk.AddHours(-1) ?? now.AddHours(-12), up: false);
            var to = Hour(night?.Dawn.AddHours(1) ?? now.AddHours(12), up: true);

            double lst = siderealTime(from, site.Longitude);
            double HourAngle(DateTime t, double ra) => 15 * (lst + SiderealRate * (t.ToUniversalTime() - from.ToUniversalTime()).TotalHours - ra);
            var target = new SkyPosition(raHours, decDegrees);
            var samples = new List<AltitudeSample>();
            for (var t = from; t <= to; t += Step) {
                double ha = HourAngle(t, raHours);
                double alt = AstroUtil.GetAltitude(ha, site.Latitude, decDegrees);
                double az = AstroUtil.GetAzimuth(ha, alt, site.Latitude, decDegrees);
                var moon = moonPosition(t, site);
                double moonHa = HourAngle(t, moon.RaHours);
                double moonAlt = AstroUtil.GetAltitude(moonHa, site.Latitude, moon.DecDegrees);
                double angle = TargetAltitude.AngleBetween(target, moon);
                double? h = horizon?.Invoke(az);
                samples.Add(new AltitudeSample(t, alt, az, moonAlt, angle, h) {
                    Tip = Tip(title, t, alt, moonAlt, angle, h),
                    MoonTip = MoonTip(t, moonAlt, angle),
                });
            }
            return new AltitudeNight(title, from, to, samples, twilight ?? NightTwilight.None, Math.Max(0, minAltitude), maxAltitude > 0 ? maxAltitude : 90);
        }

        internal static string Tip(string title, DateTime t, double alt, double moonAlt, double moonAngle, double? horizon) =>
            string.Join("\n", new[] {
                title,
                $"{t:HH:mm}",
                $"Altitude {alt:0}°",
                horizon is double h ? $"Horizon {h:0}°" + (alt < h ? " (behind it)" : "") : null,
                moonAlt > 0 ? $"Moon {moonAngle:0}° away, {moonAlt:0}° up" : $"Moon {moonAngle:0}° away (down)",
            }.Where(s => s != null));

        internal static string MoonTip(DateTime t, double alt, double angle) =>
            $"Moon\n{t:HH:mm}\nAltitude {alt:0}°{(alt <= 0 ? " (down)" : "")}\n{angle:0}° from the target";

        internal static DateTime Hour(DateTime t, bool up) {
            var whole = new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Kind);
            return up && whole < t ? whole.AddHours(1) : whole;
        }

        public static PlotModel Build(AltitudeNight n, ChartColors colors, bool showMoon = true, DateTime? now = null) {
            var model = new PlotModel {
                Background = OxyColors.Transparent, TextColor = colors.Text, PlotAreaBorderColor = colors.Border, PlotAreaBorderThickness = new OxyThickness(1),
                Padding = new OxyThickness(4, 8, 12, 4),
            };
            model.Axes.Add(new DateTimeAxis {
                Position = AxisPosition.Bottom, Minimum = X(n.From), Maximum = X(n.To), StringFormat = "HH:mm",
                IntervalType = DateTimeIntervalType.Hours, MajorStep = HourStep(n.To - n.From) / 24.0, MinorTickSize = 0,
                TextColor = colors.Text, AxislineColor = colors.Border, TicklineColor = colors.Border,
                IsZoomEnabled = false, IsPanEnabled = false,
            });
            model.Axes.Add(new LinearAxis {
                Position = AxisPosition.Left, Minimum = 0, Maximum = 90, MajorStep = 30, MinorTickSize = 0, LabelFormatter = v => v <= 0 ? "" : $"{v:0}°",
                TextColor = colors.Text, AxislineColor = colors.Border, TicklineColor = colors.Border,
                IsZoomEnabled = false, IsPanEnabled = false,
            });

            // Daylight and twilight are shaded, lighter the brighter the sky; full darkness is left clear.
            Shade(model, n.From, n.To, n.Twilight.Civil, OxyColor.FromAColor(34, colors.Text));
            Shade(model, n.From, n.To, n.Twilight.Nautical, OxyColor.FromAColor(22, colors.Text));
            Shade(model, n.From, n.To, n.Twilight.Astronomical, OxyColor.FromAColor(12, colors.Text));
            if (n.Twilight.Astronomical is { } dark) {
                Marker(model, dark.Dusk, colors.Text);
                Marker(model, dark.Dawn, colors.Text);
            }
            // Faint dotted guides at 30° and 60°.
            foreach (var alt in new[] { 30.0, 60.0 }) {
                model.Annotations.Add(new LineAnnotation {
                    Type = LineAnnotationType.Horizontal, Y = alt, Color = OxyColor.FromAColor(110, colors.Text), LineStyle = LineStyle.Dot,
                    StrokeThickness = 1, Layer = AnnotationLayer.BelowSeries,
                });
            }

            if (n.HasHorizon) {
                var horizon = new AreaSeries {
                    Color = OxyColor.FromAColor(160, colors.Text), Fill = OxyColor.FromAColor(55, colors.Text), StrokeThickness = 1, Title = "Horizon",
                    ItemsSource = n.Samples, Mapping = o => new DataPoint(X(((AltitudeSample)o).Time), Math.Max(0, ((AltitudeSample)o).Horizon ?? 0)),
                    TrackerFormatString = "{Tip}", CanTrackerInterpolatePoints = false,
                };
                model.Series.Add(horizon);
            }

            if (showMoon) {
                model.Series.Add(new LineSeries {
                    Title = "Moon", Color = NightPlanChart.MoonColor(colors), StrokeThickness = 1.5,
                    ItemsSource = n.Samples, Mapping = o => new DataPoint(X(((AltitudeSample)o).Time), ((AltitudeSample)o).MoonAltitude),
                    TrackerFormatString = "{MoonTip}", CanTrackerInterpolatePoints = false,
                });
            }

            // As in Target Preview: green with a fill below it at the altitudes the project allows, grey elsewhere.
            var track = new SkyTrack(n.Samples.Select(s => new SkyPoint(s.Time, s.Altitude)).ToList(), null, null) { MinAltitude = n.MinAltitude, MaxAltitude = n.MaxAltitude };
            foreach (var (allowed, points) in track.Pieces()) {
                var color = allowed ? NightPlanChart.AllowedColor(colors) : colors.Text;
                var piece = new TargetSeries(n) {
                    Title = n.Title, Color = OxyColor.FromAColor((byte)(allowed ? 255 : 130), color), Fill = OxyColor.FromAColor((byte)(allowed ? 60 : 22), color),
                    StrokeThickness = allowed ? 2.5 : 1.5, ConstantY2 = 0, Color2 = OxyColors.Transparent,
                };
                piece.Points.AddRange(points.Select(p => new DataPoint(X(p.Time), p.Altitude)));
                model.Series.Add(piece);
            }

            // A dashed line at the current time, "Now" written down it near the top.
            if (now is DateTime at && at >= n.From && at <= n.To) {
                model.Annotations.Add(new LineAnnotation {
                    Type = LineAnnotationType.Vertical, X = X(at), Color = colors.Text, LineStyle = LineStyle.Dash, StrokeThickness = 1.2,
                });
                model.Annotations.Add(new TextAnnotation {
                    TextPosition = new DataPoint(X(at), 88), Text = "Now", TextColor = colors.Text, TextRotation = 90, Stroke = OxyColors.Transparent,
                    TextHorizontalAlignment = HorizontalAlignment.Left, TextVerticalAlignment = VerticalAlignment.Bottom, Offset = new ScreenVector(-3, 0),
                });
            }

            // Dots on the highest point and where Target Scheduler's plan for the target ends.
            if (n.Highest is { Altitude: > 0 } top) { Dot(model, top.Time, top.Altitude, colors.Text); }
            if (n.PlanEnd is DateTime end && n.At(end) is { Altitude: > 0 } last) { Dot(model, end, last.Altitude, colors.Text, $"{end:HH:mm}", colors.Text); }
            return model;
        }

        internal static void Shade(PlotModel model, DateTime from, DateTime to, DarkPeriod dark, OxyColor fill) {
            if (dark == null) {
                model.Annotations.Add(new RectangleAnnotation { MinimumX = X(from), MaximumX = X(to), Fill = fill, Layer = AnnotationLayer.BelowSeries });
                return;
            }
            if (dark.Dusk > from) { model.Annotations.Add(new RectangleAnnotation { MinimumX = X(from), MaximumX = X(dark.Dusk), Fill = fill, Layer = AnnotationLayer.BelowSeries }); }
            if (dark.Dawn < to) { model.Annotations.Add(new RectangleAnnotation { MinimumX = X(dark.Dawn), MaximumX = X(to), Fill = fill, Layer = AnnotationLayer.BelowSeries }); }
        }

        internal static void Marker(PlotModel model, DateTime at, OxyColor color) => model.Annotations.Add(new LineAnnotation {
            Type = LineAnnotationType.Vertical, X = X(at), Color = OxyColor.FromAColor(90, color), StrokeThickness = 1, LineStyle = LineStyle.Solid, Layer = AnnotationLayer.BelowSeries,
        });

        /// <summary>A dot on the curve, with a label to its right if one is given.</summary>
        private static void Dot(PlotModel model, DateTime at, double altitude, OxyColor color, string label = null, OxyColor? labelColor = null) {
            model.Annotations.Add(new PointAnnotation {
                X = X(at), Y = altitude, Size = 4, Fill = color, Stroke = OxyColors.Transparent, ClipByYAxis = false,
                Text = label == null ? null : $"  {label}", TextColor = labelColor ?? color, FontWeight = FontWeights.Bold,
                TextHorizontalAlignment = HorizontalAlignment.Left, TextVerticalAlignment = VerticalAlignment.Middle,
            });
        }

        /// <summary>"Moon 59° away": the moon's distance from the target at a time, for the panel's header. Null outside the night.</summary>
        public static string MoonDistance(AltitudeNight n, DateTime at) => n?.At(at) is { } s ? $"Moon {s.MoonAngle:0}° away" : null;

        internal static double X(DateTime t) => DateTimeAxis.ToDouble(t);

        /// <summary>Hours between time labels: the smallest of 1, 2, 3, 4 or 6 that keeps them to about five.</summary>
        internal static int HourStep(TimeSpan length) => new[] { 1, 2, 3, 4 }.FirstOrDefault(s => length.TotalHours / s <= 5, 6);

        /// <summary>A piece of the target's curve; its tooltip is the nearest sample's.</summary>
        private sealed class TargetSeries : AreaSeries {
            private readonly AltitudeNight night;
            public TargetSeries(AltitudeNight night) { this.night = night; }

            public override TrackerHitResult GetNearestPoint(ScreenPoint point, bool interpolate) {
                var hit = base.GetNearestPoint(point, false);
                if (hit != null && night.At(DateTimeAxis.ToDateTime(hit.DataPoint.X, TimeSpan.FromSeconds(1))) is { } s) { hit.Text = s.Tip; }
                return hit;
            }
        }
    }
}
