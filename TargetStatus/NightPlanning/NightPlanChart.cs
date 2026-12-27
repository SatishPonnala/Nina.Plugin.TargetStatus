using Nina.Plugin.TargetStatus.Sequence;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Series;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>The theme colours the chart uses.</summary>
    public sealed record ChartColors(OxyColor Text, OxyColor Background, OxyColor Border, OxyColor Warning) {
        /// <summary>
        /// The theme's warning colour, lightened (or darkened on a light background) in its own hue until it stands out from
        /// the background: some NINA themes have a dark brown warning colour meant for a light text on top, which drawn as
        /// a line on black is invisible. Used for "now", unsafe time and other alerts on the charts.
        /// </summary>
        public OxyColor Warning { get; init; } = Legible(Warning, Background);

        /// <summary>WCAG contrast this colour needs against the background: well above the 3 a graphic needs, as a thin line must read at night.</summary>
        private const double MinContrast = 7;

        internal static OxyColor Legible(OxyColor color, OxyColor background) {
            if (color.IsUndefined() || color.A < 128) { color = OxyColor.Parse("#FF9900"); }
            if (Contrast(color, background) >= MinContrast) { return color; }
            var (h, sat, l) = ToHsl(color);
            sat = Math.Max(sat, 0.85);
            bool dark = Luminance(background) < 0.4;
            for (int i = 0; i < 40; i++) {
                l = Math.Clamp(l + (dark ? 0.02 : -0.02), 0, 1);
                var c = FromHsl(h, sat, l);
                if (Contrast(c, background) >= MinContrast || l is <= 0 or >= 1) { return c; }
            }
            return color;
        }

        private static double Luminance(OxyColor c) {
            static double Channel(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        }

        internal static double Contrast(OxyColor a, OxyColor b) {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        private static (double H, double S, double L) ToHsl(OxyColor c) {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), l = (max + min) / 2, d = max - min;
            if (d < 1e-9) { return (0, 0, l); }
            double s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            return (h / 6, s, l);
        }

        private static OxyColor FromHsl(double h, double s, double l) {
            double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
            static double Hue(double p, double q, double t) {
                if (t < 0) { t += 1; }
                if (t > 1) { t -= 1; }
                return t < 1 / 6.0 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2 / 3.0 ? p + (q - p) * (2 / 3.0 - t) * 6 : p;
            }
            return OxyColor.FromRgb((byte)Math.Round(Hue(p, q, h + 1 / 3.0) * 255), (byte)Math.Round(Hue(p, q, h) * 255), (byte)Math.Round(Hue(p, q, h - 1 / 3.0) * 255));
        }
    }

    /// <summary>
    /// Filter → colour, the same on every night. The hues follow imaging convention, so red/green can't be told apart by
    /// colour alone with some colour vision: the bars, legend and tooltips also name the filter.
    /// </summary>
    public static class FilterColors {
        private static readonly Dictionary<string, OxyColor> known = new(StringComparer.OrdinalIgnoreCase);
        private static readonly OxyColor[] others = { OxyColor.Parse("#A08060"), OxyColor.Parse("#8FA86A"), OxyColor.Parse("#7F8FB5"), OxyColor.Parse("#B58F9F") };

        static FilterColors() {
            void Add(string hex, params string[] names) { foreach (var n in names) { known[n] = OxyColor.Parse(hex); } }
            Add("#E4E2DA", "L", "Lum", "Luminance", "Clear", "C");
            Add("#E5484D", "R", "Red");
            Add("#55A83A", "G", "Green");
            Add("#3B6FE0", "B", "Blue");
            Add("#B04FC0", "Ha", "H", "H-alpha", "Halpha", "Hydrogen");
            Add("#4FD3E0", "OIII", "O3", "O", "Oxygen");
            Add("#E8B23A", "SII", "S2", "S", "Sulfur", "Sulphur");
        }

        public static OxyColor For(string filter) {
            if (string.IsNullOrWhiteSpace(filter)) { return others[0]; }
            if (known.TryGetValue(filter.Trim(), out var color)) { return color; }
            // Stable across runs (string.GetHashCode isn't).
            return others[filter.Trim().ToUpperInvariant().Aggregate(0, (h, c) => (h * 31 + c) & 0xFFFF) % others.Length];
        }
    }

    /// <summary>Draws a <see cref="NightPlan"/> as a Gantt chart with the OxyPlot that NINA ships.</summary>
    public static class NightPlanChart {
        // The night chart, in pixels at its normal height. A target's altitude curve stands on its bar: 0° at the bar, 90° at Curve above it.
        private const double Bar = 14, Curve = 72, CurveLabel = 13, CurveGap = 3;
        /// <summary>Above the first bar (the "start" and "now" labels), below the last one, the moonrise and moonset times, and the time axis.</summary>
        private const double Top = 20, Bottom = 5, MoonStrip = 20, TimeAxis = 30;
        /// <summary>Space around the overview's rows: the labels beside it line up with them.</summary>
        internal const double OverviewTop = 4, OverviewBottom = 26, OverviewRow = 26;
        private const double OverviewHalfBar = 0.34;

        /// <summary>Distance between two lanes' bars.</summary>
        private static double LaneHeight(NightPlan plan) => plan.Altitudes.Count > 0 ? Bar + CurveGap + Curve + CurveLabel + 2 : 26;

        /// <summary>The night chart's height for its lanes.</summary>
        public static double Height(NightPlan plan, bool showMoon = true) =>
            Top + Bar + LaneHeight(plan) * (Lanes(plan).Count - 1) + Bottom + (showMoon && plan.Moon != null ? MoonStrip : 0) + TimeAxis;

        /// <summary>Lane labels, top to bottom: gaps, then targets by first start.</summary>
        public static List<string> Lanes(NightPlan plan) =>
            new[] { "Gaps" }.Concat(plan.Blocks.Where(b => !b.IsWait).OrderBy(b => b.Start).Select(b => b.Lane).Distinct()).ToList();

        /// <summary>Filters in the order they first appear (legend).</summary>
        public static List<string> Filters(NightPlan plan) =>
            plan.Blocks.Where(b => !b.IsWait).SelectMany(b => b.Filters).Select(f => f.FilterName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        public static PlotModel Build(NightPlan plan, ChartColors colors, DateTime now, bool showMoon = true) {
            var moon = showMoon ? plan.Moon : null;
            var lanes = Lanes(plan);
            var labels = lanes.Select(l => MoonAngleText(plan, l) is { } angle ? $"{Trim(l)}\n{angle}" : Trim(l)).ToList();
            var (start, end) = NightPlanBuilder.ChartRange(plan);
            double x0 = X(start), x1 = X(end);
            double pixel = 1 / LaneHeight(plan), halfBar = Bar / 2 * pixel; // in lanes
            double strip = moon == null ? 0 : MoonStrip * pixel;
            double laneMin = -(Top + Bar / 2) * pixel, laneMax = lanes.Count - 1 + (Bar / 2 + Bottom) * pixel + strip;
            var model = new PlotModel {
                PlotAreaBorderColor = colors.Border, PlotAreaBorderThickness = new OxyThickness(1),
                Background = OxyColors.Transparent, TextColor = colors.Text, Padding = new OxyThickness(0, 4, 8, 0),
            };
            model.Axes.Add(new DateTimeAxis {
                Key = "time", Position = AxisPosition.Bottom, StringFormat = "HH:mm", Minimum = x0, Maximum = x1, IsZoomEnabled = false, IsPanEnabled = false,
                TextColor = colors.Text, TicklineColor = colors.Border, AxislineColor = colors.Border,
                MajorGridlineStyle = LineStyle.Solid, MajorGridlineColor = OxyColor.FromAColor(30, colors.Text), MinorTickSize = 0,
            });
            model.Axes.Add(new LinearAxis {
                Key = "lane", Position = AxisPosition.Left, StartPosition = 1, EndPosition = 0, Minimum = laneMin, Maximum = laneMax,
                MajorStep = 1, MinorTickSize = 0, MajorTickSize = 0, IsZoomEnabled = false, IsPanEnabled = false, TextColor = colors.Text,
                LabelFormatter = v => Math.Abs(v - Math.Round(v)) < 1e-6 && v > -0.5 && v < lanes.Count - 0.5 ? labels[(int)Math.Round(v)] : "",
            });

            AddTwilight(model, plan.Twilight, colors, start, end);
            AddMoon(model, moon, colors, start, end, strip / (laneMax - laneMin - strip));
            for (int i = 0; i < lanes.Count; i++) {
                if (plan.Altitudes.TryGetValue(lanes[i], out var track)) { AddAltitude(model, lanes[i], track, i, pixel, colors, start, end); }
            }

            var bars = new BlockSeries { XAxisKey = "time", YAxisKey = "lane", TextColor = OxyColors.Black, StrokeThickness = 0, FontSize = 10, NightLength = end - start, HatchColor = colors.Text, HalfBar = halfBar };
            foreach (var g in plan.Gaps) { bars.AddGap(0, g.Start, g.End, GapTip(g)); }
            foreach (var b in plan.Blocks.Where(b => !b.IsWait)) {
                int lane = lanes.IndexOf(b.Lane);
                string tip = BlockTip(b, plan.Progress);
                if (b.Filters.Count > 0 && b.Filters.All(f => f.Start != null)) {
                    foreach (var f in b.Filters) { bars.Add(lane, f.Start.Value, f.End.Value, FilterColors.For(f.FilterName), f.FilterName, tip); }
                } else {
                    var main = b.Filters.GroupBy(f => f.FilterName).OrderByDescending(g => g.Sum(f => f.Count * f.ExposureSeconds)).FirstOrDefault()?.Key;
                    bars.Add(lane, b.Start, b.End, FilterColors.For(main), main, tip);
                }
                // An outline keeps pale filters visible on light themes and shows where one visit ends.
                model.Annotations.Add(new RectangleAnnotation {
                    XAxisKey = "time", YAxisKey = "lane", MinimumX = X(b.Start), MaximumX = X(b.End), MinimumY = lane - halfBar, MaximumY = lane + halfBar,
                    Fill = OxyColors.Transparent, Stroke = OxyColor.FromAColor(150, colors.Text), StrokeThickness = 1, Layer = AnnotationLayer.AboveSeries,
                });
            }
            model.Series.Add(bars);

            AddLine(model, plan.RequestedStart, "start", colors.Text, LineStyle.Dash, start, end);
            AddLine(model, now, "now", colors.Warning, LineStyle.Solid, start, end);
            return model;
        }

        #region Overview of several nights

        // Seven hues (no red, which reads as a fault here); further targets share a neutral and are told apart by name.
        private static readonly OxyColor[] targetColors = new[] { "#338CED", "#E76624", "#00A888", "#D28E05", "#E24D8B", "#0AAC23", "#9887EF" }.Select(OxyColor.Parse).ToArray();
        private static readonly OxyColor otherTarget = OxyColor.Parse("#9C9C9C");

        /// <summary>Target → colour, in order of first appearance.</summary>
        public static List<(string Lane, OxyColor Color)> TargetColors(IEnumerable<NightPlan> nights) =>
            nights.SelectMany(n => n.Blocks.Where(b => !b.IsWait).OrderBy(b => b.Start)).Select(b => b.Lane).Distinct()
                .Select((lane, i) => (lane, i < targetColors.Length ? targetColors[i] : otherTarget)).ToList();

        /// <summary>One row per night on a shared time-of-night axis: what is imaged, and the gaps. The view labels the rows (date, moon, gap time).</summary>
        public static PlotModel BuildOverview(IReadOnlyList<NightPlan> nights, NightPlan selected, ChartColors colors) {
            var first = nights[0].Night;
            // Every night is drawn as if it were the first one.
            DateTime Shift(NightPlan n, DateTime t) => t - (n.Night - first);
            var ranges = nights.Select(n => (Night: n, Range: NightPlanBuilder.ChartRange(n))).ToList();
            var start = ranges.Min(r => Shift(r.Night, r.Range.Start));
            var end = ranges.Max(r => Shift(r.Night, r.Range.End));

            var model = new PlotModel {
                PlotAreaBorderColor = colors.Border, PlotAreaBorderThickness = new OxyThickness(1),
                Background = OxyColors.Transparent, TextColor = colors.Text, Padding = new OxyThickness(0),
                PlotMargins = new OxyThickness(0, OverviewTop, 0, OverviewBottom),
            };
            model.Axes.Add(new DateTimeAxis {
                Key = "time", Position = AxisPosition.Bottom, StringFormat = "HH:mm", Minimum = X(start), Maximum = X(end), IsZoomEnabled = false, IsPanEnabled = false,
                TextColor = colors.Text, TicklineColor = colors.Border, AxislineColor = colors.Border,
                MajorGridlineStyle = LineStyle.Solid, MajorGridlineColor = OxyColor.FromAColor(30, colors.Text), MinorTickSize = 0,
            });
            model.Axes.Add(new LinearAxis {
                Key = "lane", Position = AxisPosition.Left, StartPosition = 1, EndPosition = 0, Minimum = -0.5, Maximum = nights.Count - 0.5,
                MajorStep = 1, MinorTickSize = 0, MajorTickSize = 0, IsZoomEnabled = false, IsPanEnabled = false, TextColor = colors.Text,
                LabelFormatter = _ => "",
            });

            var palette = TargetColors(nights).ToDictionary(t => t.Lane, t => t.Color);
            var bars = new BlockSeries {
                XAxisKey = "time", YAxisKey = "lane", TextColor = OxyColors.Black, StrokeColor = colors.Background, StrokeThickness = 1, FontSize = 11, NightLength = end - start, HatchColor = colors.Text, HalfBar = OverviewHalfBar,
            };
            for (int i = 0; i < nights.Count; i++) {
                var n = nights[i];
                int row = i;
                void Box(DateTime from, DateTime to, double half, OxyColor fill, OxyColor stroke, double thickness) => model.Annotations.Add(new RectangleAnnotation {
                    XAxisKey = "time", YAxisKey = "lane", MinimumX = X(from), MaximumX = X(to), MinimumY = row - half, MaximumY = row + half,
                    Fill = fill, Stroke = stroke, StrokeThickness = thickness, Layer = AnnotationLayer.BelowSeries,
                });
                if (ReferenceEquals(n, selected)) { Box(start, end, 0.48, OxyColor.FromAColor(30, colors.Text), OxyColor.FromAColor(170, colors.Text), 1.5); }
                foreach (var g in n.Gaps) { bars.AddGap(row, Shift(n, g.Start), Shift(n, g.End), $"{n.NightLabel}\n{GapTip(g)}"); }
                foreach (var b in NightPlanBuilder.TargetRuns(n.Blocks)) {
                    bars.Add(row, Shift(n, b.Start), Shift(n, b.End), palette[b.Lane], b.TargetName, $"{n.NightLabel}\n{BlockTip(b, n.Progress)}");
                }
            }
            model.Series.Add(bars);
            return model;
        }

        #endregion

        /// <summary>One target's altitude over the night, standing on its bar. The lane names it, so all curves share two colours: green at the altitudes its project allows, grey elsewhere.</summary>
        private static void AddAltitude(PlotModel model, string name, SkyTrack track, int lane, double pixel, ChartColors colors, DateTime start, DateTime end) {
            double ground = lane - (Bar / 2 + CurveGap) * pixel;
            double Y(double altitude) => ground - Math.Max(0, altitude) / 90 * Curve * pixel;

            foreach (var (allowed, points) in track.Pieces()) {
                var color = allowed ? AllowedColor(colors) : colors.Text;
                var piece = new AltitudeSeries(name, track) {
                    XAxisKey = "time", YAxisKey = "lane", Color = OxyColor.FromAColor((byte)(allowed ? 255 : 130), color), Fill = OxyColor.FromAColor((byte)(allowed ? 60 : 22), color),
                    Color2 = OxyColor.FromAColor(70, colors.Text), StrokeThickness = allowed ? 2 : 1.5, ConstantY2 = ground,
                };
                piece.Points.AddRange(points.Select(p => new DataPoint(X(p.Time), Y(p.Altitude))));
                model.Series.Add(piece);
            }

            void Label(DateTime at, double y, string text, HorizontalAlignment side) => model.Annotations.Add(new TextAnnotation {
                XAxisKey = "time", YAxisKey = "lane", TextPosition = new DataPoint(X(at), y), Text = text, TextColor = OxyColor.FromAColor(200, colors.Text), FontSize = 10,
                StrokeThickness = 0, TextHorizontalAlignment = side, TextVerticalAlignment = VerticalAlignment.Bottom, Layer = AnnotationLayer.AboveSeries,
            });
            double Share(DateTime t) => (t - start) / (end - start);
            var top = track.Highest;
            if (top.Altitude > 0) {
                Label(top.Time, Y(top.Altitude), $"\u00A0{top.Altitude:0}°\u00A0", Share(top.Time) < 0.04 ? HorizontalAlignment.Left : Share(top.Time) > 0.96 ? HorizontalAlignment.Right : HorizontalAlignment.Center);
            }
            // Beside the curve, where the sky below the horizon is empty. Where the chart ends there, above the curve instead.
            var width = (end - start) * 0.09;
            if (track.Rise is DateTime rise) { bool edge = Share(rise) < 0.1; Label(rise, edge ? Y(track.At(rise + width)) : ground, $"rises {rise:HH:mm}\u00A0", edge ? HorizontalAlignment.Left : HorizontalAlignment.Right); }
            if (track.Set is DateTime set) { bool edge = Share(set) > 0.9; Label(set, edge ? Y(track.At(set - width)) : ground, $"\u00A0sets {set:HH:mm}", edge ? HorizontalAlignment.Right : HorizontalAlignment.Left); }
        }

        /// <summary>"Moon 84°": the closest the moon gets while the target is imaged, counting only the time the moon is up if there is any. Null if unknown.</summary>
        internal static string MoonAngleText(NightPlan plan, string lane) {
            if (!plan.Altitudes.TryGetValue(lane, out var track) || track.MoonAngles.Count == 0) { return null; }
            var times = new List<DateTime>();
            foreach (var b in plan.Blocks.Where(b => !b.IsWait && b.Lane == lane)) {
                for (var t = b.Start; t < b.End; t = t.AddMinutes(10)) { times.Add(t); }
                times.Add(b.End);
            }
            var up = plan.Moon is { Track.Count: > 1 } moon ? times.Where(t => SkyTrack.At(moon.Track, t) > MoonCalculator.Horizon).ToList() : times;
            return $"Moon {(up.Count > 0 ? up : times).Min(t => track.MoonAngleAt(t)):0}°{(up.Count > 0 ? "" : " (down)")}";
        }

        internal static string AltitudeTip(string lane, SkyTrack track, DateTime at) => string.Join("\n", new[] {
            lane, $"{at:HH:mm}: altitude {track.At(at):0}°", track.MoonAngleAt(at) is double moon ? $"Moon {moon:0}° away" : null, $"Highest {track.Highest.Altitude:0}° at {track.Highest.Time:HH:mm}",
            track.Rise is DateTime rise ? $"Rises {rise:HH:mm}" : null, track.Set is DateTime set ? $"Sets {set:HH:mm}" : null,
        }.Where(s => s != null).Concat(track.Pieces().Where(p => p.Allowed).Select(p => $"{Limits(track)}: {p.Points[0].Time:HH:mm} – {p.Points[^1].Time:HH:mm}")));

        private static string Limits(SkyTrack track) => track.MaxAltitude < 90 ? $"Within {track.MinAltitude:0}°–{track.MaxAltitude:0}°" : $"Above {track.MinAltitude:0}°";

        /// <summary>An altitude curve in lane units; its tooltip gives degrees.</summary>
        private sealed class AltitudeSeries : AreaSeries {
            private readonly SkyTrack track;
            private readonly string lane;
            public AltitudeSeries(string lane, SkyTrack track) { this.lane = lane; this.track = track; }

            public override TrackerHitResult GetNearestPoint(ScreenPoint point, bool interpolate) {
                var hit = base.GetNearestPoint(point, interpolate);
                if (hit != null) { hit.Text = AltitudeTip(lane, track, DateTimeAxis.ToDateTime(hit.DataPoint.X, TimeSpan.FromSeconds(1))); }
                return hit;
            }
        }

        /// <summary>The moon's path across the night, behind the bars: altitude against the right-hand axis.</summary>
        /// <param name="strip">Room below the horizon for the moonrise and moonset labels, as a share of the axis.</param>
        /// <param name="startPosition">Where the moon's axis starts, as a share of the plot's height (the session chart keeps it above its HFR strip).</param>
        internal static void AddMoon(PlotModel model, MoonNight moon, ChartColors colors, DateTime start, DateTime end, double strip, double startPosition = 0) {
            if (moon == null) { return; }
            model.Axes.Add(new LinearAxis {
                Key = "moon", Position = AxisPosition.Right, StartPosition = startPosition, EndPosition = 1, Minimum = -90 * strip, Maximum = 90, MajorStep = 30, MinorTickSize = 0, MajorTickSize = 0,
                IsZoomEnabled = false, IsPanEnabled = false, TextColor = OxyColor.FromAColor(140, colors.Text), FontSize = 10,
                LabelFormatter = v => v < -1 ? "" : $"{v:0}°",
            });
            var color = MoonColor(colors);
            AreaSeries up = null;
            void Point(DateTime t, double altitude) => up.Points.Add(new DataPoint(X(t), Math.Max(0, altitude)));
            foreach (var p in moon.Track) {
                if (p.Altitude <= MoonCalculator.Horizon) {
                    if (up != null && moon.Set is DateTime set && set <= p.Time) { Point(set, 0); }
                    up = null;
                    continue;
                }
                if (up == null) {
                    up = new AreaSeries {
                        XAxisKey = "time", YAxisKey = "moon", Color = OxyColor.FromAColor(125, color), Color2 = OxyColors.Transparent, Fill = OxyColor.FromAColor(30, color), StrokeThickness = 1.25,
                        ConstantY2 = 0, TrackerFormatString = "Moon {2:HH:mm}\nAltitude {4:0}°",
                    };
                    model.Series.Add(up);
                    if (moon.Rise is DateTime rise && rise <= p.Time && p.Time - rise < TimeSpan.FromMinutes(11)) { Point(rise, 0); }
                }
                Point(p.Time, p.Altitude);
            }

            void Label(DateTime? at, string text) {
                if (at is not DateTime t) { return; }
                // Keep the text inside the chart at either end of the night.
                double share = (t - start) / (end - start);
                model.Annotations.Add(new TextAnnotation {
                    XAxisKey = "time", YAxisKey = "moon", TextPosition = new DataPoint(X(t), 0), Text = $"{text} {t:HH:mm}", TextColor = colors.Text, FontSize = 11, StrokeThickness = 0,
                    TextHorizontalAlignment = share < 0.08 ? HorizontalAlignment.Left : share > 0.92 ? HorizontalAlignment.Right : HorizontalAlignment.Center,
                    TextVerticalAlignment = VerticalAlignment.Top, Layer = AnnotationLayer.AboveSeries,
                });
            }
            Label(moon.Rise, "Moonrise");
            Label(moon.Set, "Moonset");
        }

        internal static OxyColor MoonColor(ChartColors colors) => IsLight(colors) ? OxyColor.Parse("#8A6D1F") : OxyColor.Parse("#F3E3A6");

        internal static OxyColor AllowedColor(ChartColors colors) => IsLight(colors) ? OxyColor.Parse("#1E8A3C") : OxyColor.Parse("#3DBE5E");

        internal static bool IsLight(ChartColors c) => 0.299 * c.Background.R + 0.587 * c.Background.G + 0.114 * c.Background.B > 128;

        /// <summary>One tint per twilight step, so daylight is lightest and astronomical night darkest on every theme.</summary>
        internal static void AddTwilight(PlotModel model, NightTwilight t, ChartColors colors, DateTime start, DateTime end, string yKey = "lane") {
            bool lightTheme = IsLight(colors);
            var tint = OxyColor.FromAColor((byte)(lightTheme ? 18 : 28), colors.Text);
            foreach (var p in new[] { t.Civil, t.Nautical, t.Astronomical }.Where(p => p != null)) {
                if (lightTheme) {
                    model.Annotations.Add(Band(p.Dusk, p.Dawn, tint, yKey)); // darken the night
                } else {
                    if (p.Dusk > start) { model.Annotations.Add(Band(start, p.Dusk, tint, yKey)); } // lighten the twilight
                    if (p.Dawn < end) { model.Annotations.Add(Band(p.Dawn, end, tint, yKey)); }
                }
            }
        }

        private static RectangleAnnotation Band(DateTime from, DateTime to, OxyColor fill, string yKey = "lane") => new() {
            XAxisKey = "time", YAxisKey = yKey, MinimumX = X(from), MaximumX = X(to), Fill = fill, StrokeThickness = 0, Layer = AnnotationLayer.BelowSeries,
        };

        internal static void AddLine(PlotModel model, DateTime at, string text, OxyColor color, LineStyle style, DateTime start, DateTime end, double thickness = 1.5) {
            if (at < start || at > end) { return; }
            model.Annotations.Add(new LineAnnotation {
                XAxisKey = "time", YAxisKey = "lane", Type = LineAnnotationType.Vertical, X = X(at), Color = color, LineStyle = style, StrokeThickness = thickness,
                Text = $"\u00A0{text}\u00A0", TextColor = color, TextOrientation = AnnotationTextOrientation.Horizontal, TextLinePosition = 0,
                TextHorizontalAlignment = at > start + (end - start) / 2 ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                TextVerticalAlignment = VerticalAlignment.Bottom, Layer = AnnotationLayer.AboveSeries,
            });
        }

        internal static string BlockTip(PlanBlock b, IReadOnlyDictionary<string, List<Data.ExposurePlanRow>> progress = null) => string.Join("\n",
            new[] { b.TargetName, string.IsNullOrEmpty(b.ProjectName) ? null : $"Project: {b.ProjectName}", $"{b.Start:HH:mm} – {b.End:HH:mm} ({TimeText.Duration(b.End - b.Start)})" }
            .Where(s => s != null)
            .Concat(b.Filters.GroupBy(f => (f.FilterName, f.ExposureSeconds)).Select(g =>
                $"{g.Key.FilterName}{Captured(b, g.Key.FilterName, g.Key.ExposureSeconds, g.Min(f => f.PlannedBefore), progress)}: {g.Sum(f => f.Count)} × {TimeText.Exposure(g.Key.ExposureSeconds)}")));

        /// <summary>" (captured/wanted)" for a filter of a target: TS's database count plus what earlier nights plan; empty when unknown.</summary>
        private static string Captured(PlanBlock b, string filter, double exposure, int plannedBefore, IReadOnlyDictionary<string, List<Data.ExposurePlanRow>> progress) {
            if (b.TargetId == null || progress == null || !progress.TryGetValue(b.TargetId, out var rows)) { return ""; }
            var same = rows.Where(r => string.Equals(r.FilterName, filter, StringComparison.OrdinalIgnoreCase)).ToList();
            var exact = same.Where(r => Math.Abs(r.ExposureSeconds - exposure) < 0.5).ToList();
            if (exact.Count > 0) { same = exact; }
            return same.Count == 0 ? "" : $" ({same.Sum(r => r.Acquired) + plannedBefore}/{same.Sum(r => r.Desired)})";
        }

        internal static string GapTip(GapBlock g) => $"Gap {g.StartText} – {g.EndText} ({g.DurationText})\n{g.Reason}" +
            (g.HasSkipped ? "\n\nTarget Scheduler:" + string.Concat(g.SkippedGroups.Select(r => $"\n{r.Label}\n" + string.Concat(r.Targets.Select(t => $"   • {t}\n")).TrimEnd('\n'))) : "");

        internal static double X(DateTime t) => DateTimeAxis.ToDouble(t);

        internal static string Trim(string s) => s.Length <= 38 ? s : s[..37] + "…";

        /// <summary>Rising diagonals inside a rectangle, as pairs of end points. On one grid for all rectangles.</summary>
        internal static List<ScreenPoint> Hatch(double left, double top, double right, double bottom, double step = 8) {
            var lines = new List<ScreenPoint>();
            double height = bottom - top;
            for (double x = Math.Ceiling((left - height) / step) * step; x < right; x += step) {
                // From (x, bottom) to (x + height, top), cut off at the sides.
                double from = Math.Max(x, left), to = Math.Min(x + height, right);
                if (to <= from) { continue; }
                lines.Add(new ScreenPoint(from, bottom - (from - x)));
                lines.Add(new ScreenPoint(to, bottom - (to - x)));
            }
            return lines;
        }

        /// <summary>Rectangles that each carry their own tooltip.</summary>
        internal sealed class BlockSeries : RectangleBarSeries {
            private const double TypicalPlotWidth = 850, CharWidth = 7;
            private readonly Dictionary<RectangleBarItem, string> tips = new();
            private readonly List<RectangleBarItem> gaps = new();
            private readonly Dictionary<RectangleBarItem, object> payloads = new();
            private readonly List<RectangleBarItem> strips = new();
            /// <summary>A thin strip is hovered from this many pixels above or below it, so a line a few pixels high can be pointed at.</summary>
            private const double StripReach = 5;
            public TimeSpan NightLength { get; init; }
            public OxyColor HatchColor { get; init; }
            /// <summary>Half a bar's thickness, in lanes.</summary>
            public double HalfBar { get; init; }

            /// <summary>Whether the name fits inside its bar; otherwise the tooltip and legend name it.</summary>
            private bool Fits(string label, TimeSpan length) => label != null && length / NightLength * TypicalPlotWidth >= label.Length * CharWidth + 6;

            /// <param name="payload">What the bar stands for, handed out as the hit's Item (hover and click); null: the bar itself.</param>
            public void Add(int lane, DateTime from, DateTime to, OxyColor color, string label, string tip, object payload = null) {
                var item = new RectangleBarItem(X(from), lane - HalfBar, X(to), lane + HalfBar) { Color = color, Title = Fits(label, to - from) ? label : null };
                tips[item] = tip;
                if (payload != null) { payloads[item] = payload; }
                Items.Add(item);
            }

            /// <summary>A thin strip between two lane positions (not a lane's bar), with its tooltip.</summary>
            public void AddStrip(double y0, double y1, DateTime from, DateTime to, OxyColor color, string tip) {
                var item = new RectangleBarItem(X(from), y0, X(to), y1) { Color = color };
                tips[item] = tip;
                strips.Add(item);
                Items.Add(item);
            }

            /// <summary>Empty time: no fill, only an outline and light hatching.</summary>
            public void AddGap(int lane, DateTime from, DateTime to, string tip) {
                Add(lane, from, to, OxyColors.Transparent, null, tip);
                gaps.Add(Items[^1]);
            }

            public override void Render(IRenderContext rc) {
                var pen = OxyColor.FromAColor(75, HatchColor);
                var area = PlotModel.PlotArea;
                foreach (var g in gaps) {
                    double left = Math.Max(area.Left, XAxis.Transform(g.X0)), right = Math.Min(area.Right, XAxis.Transform(g.X1));
                    double y0 = YAxis.Transform(g.Y0), y1 = YAxis.Transform(g.Y1), top = Math.Min(y0, y1), bottom = Math.Max(y0, y1);
                    if (right - left < 1) { continue; }
                    rc.DrawLineSegments(Hatch(left, top, right, bottom), pen, 1, EdgeRenderingMode.PreferGeometricAccuracy);
                    rc.DrawRectangle(new OxyRect(left, top, right - left, bottom - top), OxyColors.Transparent, pen, 1, EdgeRenderingMode.PreferSharpness);
                }
                base.Render(rc);
            }

            public override TrackerHitResult GetNearestPoint(ScreenPoint point, bool interpolate) {
                // Lanes scrolled out of view reach on under the strips below: not hovered there.
                if (point.Y < Math.Min(YAxis.ScreenMin.Y, YAxis.ScreenMax.Y) || point.Y > Math.Max(YAxis.ScreenMin.Y, YAxis.ScreenMax.Y)) { return null; }
                var hit = base.GetNearestPoint(point, interpolate) ?? StripNear(point);
                if (hit?.Item is RectangleBarItem item) {
                    if (tips.TryGetValue(item, out var tip)) { hit.Text = tip; }
                    if (payloads.TryGetValue(item, out var payload)) { hit.Item = payload; }
                }
                return hit;
            }

            /// <summary>A strip within reach of the pointer, though not under it.</summary>
            private TrackerHitResult StripNear(ScreenPoint point) {
                foreach (var s in strips) {
                    double left = XAxis.Transform(s.X0), right = XAxis.Transform(s.X1);
                    double y0 = YAxis.Transform(s.Y0), y1 = YAxis.Transform(s.Y1);
                    if (point.X < Math.Min(left, right) || point.X > Math.Max(left, right)) { continue; }
                    if (point.Y < Math.Min(y0, y1) - StripReach || point.Y > Math.Max(y0, y1) + StripReach) { continue; }
                    return new TrackerHitResult { Series = this, Item = s, Index = Items.IndexOf(s), Position = point, DataPoint = InverseTransform(point) };
                }
                return null;
            }
        }
    }
}
