using Nina.Plugin.TargetStatus.Dockables;
using Nina.Plugin.TargetStatus.NightPlanning;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Series;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.Altitudes {

    /// <summary>
    /// The Target Altitudes tab's two charts. The altitude chart draws every target as a faint hairline, for context, and in
    /// full only the targets pinned to it (each in its own colour, its windows stroked and shaded green) and the one under the
    /// pointer. The strip below has one row per target with its windows as green bars; it can scroll, so its time axis is a
    /// chart of its own that stays put. All have the same side margins, so their times line up.
    /// </summary>
    public static class AltitudeSkyChart {
        /// <summary>Left, top, right and bottom margins of the altitude chart; the strip uses the same sides.</summary>
        public static readonly OxyThickness Margins = new(40, 8, 14, 24);
        public const double RowHeight = 20;
        /// <summary>The strip's time axis: its labels, and a sliver of plot area to hang them on.</summary>
        public const double AxisHeight = 26;

        public static double StripHeight(int rows) => RowHeight * Math.Max(1, rows);

        /// <summary>The pinned targets' colours, by slot: apart from the windows' green and the moon's yellow, readable on dark and light themes.</summary>
        public static readonly OxyColor[] PinColors = {
            OxyColor.Parse("#4E9BFF"), OxyColor.Parse("#FF9F40"), OxyColor.Parse("#E066E0"),
            OxyColor.Parse("#2EC4C4"), OxyColor.Parse("#FF6B6B"), OxyColor.Parse("#A78BFA"),
        };

        /// <summary>The user's own targets: their windows, and their curves until pinned.</summary>
        public static OxyColor MineColor(ChartColors colors) => NightPlanChart.IsLight(colors) ? OxyColor.Parse("#0B7FA8") : OxyColor.Parse("#38C6F4");

        /// <summary>A target's windows: green for Target Scheduler's, the other colour for the user's own.</summary>
        private static OxyColor WindowColor(AltitudeRow row, ChartColors colors) => row.IsMine ? MineColor(colors) : NightPlanChart.AllowedColor(colors);
        private static OxyColor LineColor(AltitudeRow row, ChartColors colors) => row.IsPinned ? PinColor(row.Pin) : row.IsMine ? MineColor(colors) : colors.Text;

        public static OxyColor PinColor(int slot) => PinColors[Math.Abs(slot) % PinColors.Length];

        /// <param name="hovered">The target under the pointer, drawn in full with its window filled; null for none.</param>
        public static PlotModel BuildMain(AltitudeSky sky, IReadOnlyList<AltitudeRow> rows, AltitudeRow hovered, ChartColors colors, bool showMoon,
                                          double width, double height) {
            var model = Model(sky, colors, Margins);
            model.Axes.Add(AltitudeAxis(colors));
            AltitudeLines(model, colors);
            rows = rows.Where(r => r.IsTicked).ToList();
            if (hovered is { IsTicked: false }) { hovered = null; }

            // Every target that isn't pinned or hovered: a faint hairline, for context only.
            foreach (var row in rows.Where(r => !r.IsPinned && r != hovered)) {
                model.Series.Add(Curve(row, OxyColor.FromAColor((byte)(row.IsMine ? 120 : 42), LineColor(row, colors)), 0.8));
                // A small dot to drag its peak by, unless it peaks outside the night.
                if (row.Night.Highest is { Altitude: > 3 } top && top.Time > sky.From && top.Time < sky.To) { PeakDot(model, row, top.Time, top.Altitude, 2, OxyColor.FromAColor((byte)(row.IsMine ? 200 : 110), LineColor(row, colors))); }
            }

            if (showMoon && sky.Moon is { Track.Count: > 1 } moon) {
                var line = new TipLine(t => $"Moon\n{t:HH:mm}\nAltitude {SkyTrack.At(moon.Track, t):0}°") {
                    Title = "Moon", Color = OxyColor.FromAColor(150, NightPlanChart.MoonColor(colors)), StrokeThickness = 1.2, LineStyle = LineStyle.Dash,
                };
                line.Points.AddRange(moon.Track.Select(p => new DataPoint(X(p.Time), p.Altitude)));
                model.Series.Add(line);
            }

            // Pinned targets in their own colours, the hovered one last so it is on top. Each: a thin curve, a thick stroke over its
            // windows and green below them.
            var shown = rows.Where(r => r.IsPinned && r != hovered).Append(hovered).Where(r => r != null).ToList();
            foreach (var row in shown) {
                bool lit = row == hovered;
                var color = LineColor(row, colors);
                model.Series.Add(Curve(row, OxyColor.FromAColor((byte)(lit ? 230 : 150), color), lit ? 1.6 : 1.2));
                Windows(model, row, color, WindowColor(row, colors), lit ? 60 : 26, t => Tip(row, t));
            }

            Labels(model, sky, shown, colors, width, height);
            Cursor(model, colors, strip: false);
            return model;
        }

        /// <summary>
        /// The altitude chart while a peak is dragged: only that target's curve and windows (paler until moon avoidance is checked),
        /// on the evening reached, with that evening's twilight. The time axis stays the shown night's, so the chart doesn't move under the pointer.
        /// </summary>
        public static PlotModel BuildPeak(AltitudeSky sky, PeakPreview preview, ChartColors colors, double width) {
            var model = Model(sky with { Twilight = preview.Twilight }, colors, Margins);
            model.Axes.Add(AltitudeAxis(colors));
            AltitudeLines(model, colors);
            var row = preview.Shown;
            var color = LineColor(row, colors);
            string Tip(DateTime t) => $"{row.Name}\n{preview.Evening:ddd d MMM yyyy}\n{t:HH:mm}  Altitude {row.Night.At(t)?.Altitude:0}°";
            var curve = new TipLine(Tip) {
                Title = row.Name, LineStyle = row.IsActive ? LineStyle.Solid : LineStyle.Dash, StrokeThickness = 1.6, Color = color,
            };
            curve.Points.AddRange(row.Night.Moments.Select(m => m.Altitude > 0 ? new DataPoint(X(m.Time), m.Altitude) : DataPoint.Undefined));
            model.Series.Add(curve);
            Windows(model, row, color, WindowColor(row, colors), preview.MoonPending ? 34 : 60, Tip);

            var peak = preview.Peak;
            if (peak.Altitude > 0 && peak.Time >= sky.From && peak.Time <= sky.To) {
                PeakDot(model, row, peak.Time, peak.Altitude, 5, color);
                string text = $"{row.Name} · peaks {peak.Time:HH:mm} · {preview.Evening:ddd d MMM yyyy}";
                double plotWidth = Math.Max(100, width - Margins.Left - Margins.Right), span = X(sky.To) - X(sky.From);
                double half = Math.Min(0.5, (3.4 * text.Length + 6) / plotWidth) * span;
                bool below = peak.Altitude > 78; // no room above it
                model.Annotations.Add(new TextAnnotation {
                    Text = text, TextColor = color, Stroke = OxyColors.Transparent, Background = OxyColor.FromAColor(200, colors.Background), FontSize = 12, FontWeight = FontWeights.Bold,
                    TextPosition = new DataPoint(Math.Clamp(X(peak.Time), X(sky.From) + half, X(sky.To) - half), peak.Altitude + (below ? -4 : 3)),
                    TextHorizontalAlignment = HorizontalAlignment.Center, TextVerticalAlignment = below ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                });
            }
            Cursor(model, colors, strip: false);
            return model;
        }

        /// <summary>The strip while a peak is dragged: only that target's row and its filters', on the evening reached.</summary>
        public static PlotModel BuildStripPeak(AltitudeSky sky, IReadOnlyList<object> lines, PeakPreview preview, ChartColors colors) {
            var filters = preview.Row.Filters.ToList();
            var shown = lines.Select(line => line == preview.Row ? preview.Shown
                                           : line is FilterRow f && filters.IndexOf(f) is int i and >= 0 ? (object)preview.Shown.Filters[i] : null).ToList();
            return BuildStrip(sky with { Twilight = preview.Twilight }, shown, null, colors, preview.MoonPending ? 0.6 : 1);
        }

        /// <summary>A target's windows on the altitude chart: a thick stroke along its curve and green below it.</summary>
        private static void Windows(PlotModel model, AltitudeRow row, OxyColor color, OxyColor green, int shade, Func<DateTime, string> tip) {
            var track = row.Night.Moments.Select(m => new SkyPoint(m.Time, m.Altitude)).ToList();
            foreach (var w in row.Night.Usable) {
                var points = Piece(track, w.Start, w.End);
                var fill = new AreaSeries { Color = OxyColors.Transparent, Fill = OxyColor.FromAColor((byte)shade, green), ConstantY2 = 0, Color2 = OxyColors.Transparent, Tag = row };
                fill.Points.AddRange(points);
                model.Series.Add(fill);
                var piece = new TipLine(tip) {
                    Title = row.Name, Tag = row, LineStyle = row.IsActive ? LineStyle.Solid : LineStyle.Dash, StrokeThickness = 3,
                    Color = row.IsPinned ? color : green,
                };
                piece.Points.AddRange(points);
                model.Series.Add(piece);
            }
        }

        private static void AltitudeLines(PlotModel model, ChartColors colors) {
            foreach (var alt in new[] { 30.0, 60.0 }) {
                model.Annotations.Add(new LineAnnotation {
                    Type = LineAnnotationType.Horizontal, Y = alt, Color = OxyColor.FromAColor(70, colors.Text), LineStyle = LineStyle.Dot,
                    StrokeThickness = 1, Layer = AnnotationLayer.BelowSeries,
                });
            }
        }

        private static void PeakDot(PlotModel model, AltitudeRow row, DateTime time, double altitude, double size, OxyColor color) =>
            model.Annotations.Add(new PointAnnotation { X = X(time), Y = altitude, Size = size, Fill = color, Stroke = OxyColors.Transparent, Tag = row });

        /// <summary>The target whose peak dot is under a point of the altitude chart, a pinned one first; null for none.</summary>
        public static AltitudeRow PeakAt(PlotModel model, double x, double y) {
            if (model == null || model.PlotArea.Width <= 0) { return null; }
            var time = model.Axes.First(a => a.Position == AxisPosition.Bottom);
            var altitude = model.Axes.First(a => a.Position == AxisPosition.Left);
            return model.Annotations.OfType<PointAnnotation>().Where(d => d.Tag is AltitudeRow)
                .Select(d => (Row: (AltitudeRow)d.Tag, Distance: Math.Sqrt(Math.Pow(time.Transform(d.X) - x, 2) + Math.Pow(altitude.Transform(d.Y) - y, 2))))
                .Where(d => d.Distance <= 8).OrderByDescending(d => d.Row.IsPinned).ThenBy(d => d.Distance).Select(d => d.Row).FirstOrDefault();
        }

        private static LinearAxis AltitudeAxis(ChartColors colors) => new() {
            Position = AxisPosition.Left, Minimum = 0, Maximum = 90, MajorStep = 30, MinorTickSize = 0, LabelFormatter = v => v <= 0 ? "" : $"{v:0}°",
            TextColor = colors.Text, AxislineColor = colors.Border, TicklineColor = colors.Border, IsZoomEnabled = false, IsPanEnabled = false,
        };

        /// <summary>A target's whole curve above the horizon (NaN breaks the line below it, so hovering there finds nothing).</summary>
        private static TipLine Curve(AltitudeRow row, OxyColor color, double thickness) {
            var curve = new TipLine(t => Tip(row, t)) {
                Title = row.Name, Tag = row, LineStyle = row.IsActive ? LineStyle.Solid : LineStyle.Dash, StrokeThickness = thickness, Color = color,
            };
            curve.Points.AddRange(row.Night.Moments.Select(m => m.Altitude > 0 ? new DataPoint(X(m.Time), m.Altitude) : DataPoint.Undefined));
            return curve;
        }

        /// <param name="lines">Row by row: a target (<see cref="AltitudeRow"/>), one of its filters (<see cref="FilterRow"/>) under it, or a category
        /// (<see cref="CategoryRow"/>), which is a plain band; null leaves a row empty, as does an unticked target.</param>
        /// <param name="strength">Below 1 makes the bars paler.</param>
        public static PlotModel BuildStrip(AltitudeSky sky, IReadOnlyList<object> lines, AltitudeRow hovered, ChartColors colors, double strength = 1) {
            var model = Model(sky, colors, new OxyThickness(Margins.Left, 0, Margins.Right, 0));
            model.Axes[0].IsAxisVisible = false; // drawn by BuildStripAxis
            int n = Math.Max(1, lines.Count);
            model.Axes.Add(new LinearAxis {
                Key = "row", Position = AxisPosition.Left, Minimum = -0.5, Maximum = n - 0.5, StartPosition = 1, EndPosition = 0, IsAxisVisible = false,
                IsZoomEnabled = false, IsPanEnabled = false,
            });
            for (int i = 0; i < lines.Count; i++) {
                if (lines[i] is null or AltitudeRow { IsTicked: false } or FilterRow { IsTicked: false }) { continue; }
                if (lines[i] is CategoryRow) { Box(model, sky.From, sky.To, i, 0.5, OxyColor.FromAColor(16, colors.Text)); continue; }
                if (lines[i] is FilterRow filter) {
                    // A filter: a faint tint groups it under its target; thinner bars in the filter's colour.
                    var parent = filter.Parent;
                    Box(model, sky.From, sky.To, i, 0.5, OxyColor.FromAColor((byte)(parent == hovered ? 26 : 10), colors.Text));
                    var color = FilterColors.For(filter.Plan.FilterName);
                    foreach (var w in filter.Night.Windows) {
                        if (w.TooShort) { Box(model, w.Start, w.End, i, 0.2, OxyColors.Transparent, OxyColor.FromAColor(170, color)); continue; }
                        Box(model, w.Start, w.End, i, 0.2, OxyColor.FromAColor((byte)((parent.IsActive ? 230 : 120) * strength), color));
                    }
                    continue;
                }
                var row = (AltitudeRow)lines[i];
                var green = WindowColor(row, colors);
                if (row.IsPinned) { Box(model, sky.From, sky.To, i, 0.5, OxyColor.FromAColor(40, PinColor(row.Pin))); }
                if (row == hovered) { Box(model, sky.From, sky.To, i, 0.5, OxyColor.FromAColor(22, colors.Text)); }
                if (i > 0) {
                    model.Annotations.Add(new LineAnnotation {
                        Type = LineAnnotationType.Horizontal, Y = i - 0.5, Color = OxyColor.FromAColor(18, colors.Text), StrokeThickness = 1, Layer = AnnotationLayer.BelowSeries,
                    });
                }
                // A thin line while it is above the horizon, a bar for each window.
                foreach (var (a, b) in Runs(row.Night.Moments, m => m.Altitude > 0, sky.From, sky.To)) {
                    Box(model, a, b, i, 0.05, OxyColor.FromAColor(80, colors.Text));
                }
                foreach (var w in row.Night.Windows) {
                    if (w.TooShort) {
                        Box(model, w.Start, w.End, i, 0.25, OxyColors.Transparent, OxyColor.FromAColor(160, green));
                        continue;
                    }
                    Box(model, w.Start, w.End, i, 0.28, OxyColor.FromAColor((byte)((row.IsActive ? 230 : 110) * strength), green), row.IsActive ? OxyColors.Transparent : OxyColor.FromAColor(200, green));
                }
                if (row.Night.Highest is { Altitude: > 0 } top && top.Time > sky.From && top.Time < sky.To) {
                    model.Annotations.Add(new LineAnnotation {
                        Type = LineAnnotationType.Vertical, X = X(top.Time), MinimumY = i - 0.36, MaximumY = i + 0.36, StrokeThickness = 1.5, YAxisKey = "row",
                        Color = OxyColor.FromAColor(170, colors.Text), LineStyle = LineStyle.Solid,
                    });
                }
            }
            Cursor(model, colors, strip: true);
            return model;
        }

        /// <summary>The strip's time axis on its own, to stay in place while the rows scroll above it.</summary>
        public static PlotModel BuildStripAxis(AltitudeSky sky, ChartColors colors) {
            var model = Model(sky, colors, new OxyThickness(Margins.Left, 0, Margins.Right, Margins.Bottom));
            model.PlotAreaBorderThickness = new OxyThickness(0, 0, 0, 1);
            model.Axes.Add(new LinearAxis { Position = AxisPosition.Left, Minimum = 0, Maximum = 1, IsAxisVisible = false, IsZoomEnabled = false, IsPanEnabled = false });
            return model;
        }

        /// <summary>The row under a point of the strip, or -1.</summary>
        public static int RowAt(PlotModel strip, double y, int rows) {
            if (strip?.Axes.FirstOrDefault(a => a.Key == "row") is not { } axis || rows == 0) { return -1; }
            int row = (int)Math.Round(axis.InverseTransform(y));
            return row >= 0 && row < rows ? row : -1;
        }

        internal static string Tip(AltitudeRow row, DateTime t) {
            if (row.Night.At(t) is not { } m) { return row.Name; }
            var window = row.Night.Windows.FirstOrDefault(w => t >= w.Start && t <= w.End);
            string where = m.InWindow && window is { TooShort: false } ? $"Imaging window {window.Start:HH:mm}–{window.End:HH:mm}"
                         : m.InWindow ? $"Window under the project's {row.Target.MinimumMinutes:0} min minimum"
                         : $"Not imageable: {m.Blocked}";
            // While the sky allows the target, each filter: usable, or what holds it back.
            int i = row.Night.IndexAt(t);
            var filters = row.Night.Filters.Count == 0 || i < 0 || !(m.InWindow || m.Blocked.StartsWith("too bright") || m.Blocked.StartsWith("moon") || m.Blocked == "no filter can be used")
                ? Enumerable.Empty<string>()
                : row.Night.Filters.Select(f => $"  {f.Plan.Label}: {f.Blocked[i] ?? "usable"}");
            return string.Join("\n", new[] { $"{row.Number}  {row.Name}", row.Subtitle, $"{t:HH:mm}  Altitude {m.Altitude:0}°", where }.Concat(filters).Append($"Moon {m.MoonAngle:0}° away"));
        }

        /// <summary>
        /// "Number  Name" at the peak of each pinned or hovered curve, in its colour, where it fits: a label that would overlap one
        /// already placed tries above, higher, below, then lower, and is left out if none fit. The hovered one is placed first.
        /// </summary>
        private static void Labels(PlotModel model, AltitudeSky sky, IReadOnlyList<AltitudeRow> shown, ChartColors colors, double width, double height) {
            double plotWidth = Math.Max(100, width - Margins.Left - Margins.Right), plotHeight = Math.Max(60, height - Margins.Top - Margins.Bottom);
            double span = X(sky.To) - X(sky.From);
            var placed = new List<OxyRect>();
            foreach (var row in shown.AsEnumerable().Reverse()) {
                if (row.Night.Highest is not { Altitude: > 3 } top) { continue; }
                string text = $"{row.Number}  {row.Name}";
                double w = 6.8 * text.Length + 6, h = 15;
                double x = (X(top.Time) - X(sky.From)) / span * plotWidth, y = (1 - top.Altitude / 90) * plotHeight;
                double left = Math.Clamp(x - w / 2, 0, plotWidth - w);
                OxyRect? spot = null;
                foreach (double dy in new[] { -6.0, -22, 8, 24 }) {
                    var box = new OxyRect(left, Math.Clamp(y + dy - h, 0, plotHeight - h), w, h);
                    if (!placed.Any(p => Overlap(p, box))) { spot = box; break; }
                }
                var color = LineColor(row, colors);
                PeakDot(model, row, top.Time, top.Altitude, 3.5, color);
                if (spot is not { } chosen) { continue; }
                placed.Add(chosen);
                model.Annotations.Add(new TextAnnotation {
                    Text = text, TextColor = color, Stroke = OxyColors.Transparent, FontSize = 11.5, FontWeight = FontWeights.Bold,
                    TextPosition = new DataPoint(X(sky.From) + (chosen.Left + w / 2) / plotWidth * span, 90 * (1 - chosen.Bottom / plotHeight)),
                    TextHorizontalAlignment = HorizontalAlignment.Center, TextVerticalAlignment = VerticalAlignment.Bottom,
                });
            }

            static bool Overlap(OxyRect a, OxyRect b) => a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;
        }

        private static PlotModel Model(AltitudeSky sky, ChartColors colors, OxyThickness margins) {
            var model = new PlotModel {
                Background = OxyColors.Transparent, TextColor = colors.Text, PlotAreaBorderColor = colors.Border, PlotAreaBorderThickness = new OxyThickness(1),
                Padding = new OxyThickness(0), PlotMargins = margins,
            };
            model.Axes.Add(new DateTimeAxis {
                Position = AxisPosition.Bottom, Minimum = X(sky.From), Maximum = X(sky.To), StringFormat = "HH:mm",
                IntervalType = DateTimeIntervalType.Hours, MajorStep = AltitudeChart.HourStep(sky.To - sky.From) / 24.0, MinorTickSize = 0,
                TextColor = colors.Text, AxislineColor = colors.Border, TicklineColor = colors.Border, IsZoomEnabled = false, IsPanEnabled = false,
            });
            // Daylight and twilight shaded, lighter the brighter the sky, as in the Target Altitude panel.
            AltitudeChart.Shade(model, sky.From, sky.To, sky.Twilight.Civil, OxyColor.FromAColor(34, colors.Text));
            AltitudeChart.Shade(model, sky.From, sky.To, sky.Twilight.Nautical, OxyColor.FromAColor(22, colors.Text));
            AltitudeChart.Shade(model, sky.From, sky.To, sky.Twilight.Astronomical, OxyColor.FromAColor(12, colors.Text));
            if (sky.Twilight.Astronomical is { } dark) {
                AltitudeChart.Marker(model, dark.Dusk, colors.Text);
                AltitudeChart.Marker(model, dark.Dawn, colors.Text);
            }
            return model;
        }

        private const string CursorTag = "cursor";

        /// <summary>A vertical line that follows the pointer, hidden until <see cref="MoveCursor"/> places it.</summary>
        private static void Cursor(PlotModel model, ChartColors colors, bool strip) =>
            model.Annotations.Add(new LineAnnotation {
                Type = LineAnnotationType.Vertical, X = model.Axes.First(a => a.Position == AxisPosition.Bottom).ActualMinimum, Tag = CursorTag,
                Color = OxyColors.Transparent, StrokeThickness = 1, LineStyle = LineStyle.Solid, YAxisKey = strip ? "row" : null, Layer = AnnotationLayer.AboveSeries,
                // The colour to show it in, kept while it is hidden.
                ToolTip = OxyColor.FromAColor(150, colors.Text).ToString(),
            });

        /// <summary>The time under a point of a chart, or null outside its plot area.</summary>
        public static DateTime? TimeAt(PlotModel model, double x, double y) {
            if (model == null || !model.PlotArea.Contains(x, y) || model.Axes.FirstOrDefault(a => a.Position == AxisPosition.Bottom) is not { } axis) { return null; }
            return DateTimeAxis.ToDateTime(axis.InverseTransform(x));
        }

        /// <summary>Where a time is across a chart that has been drawn, or null.</summary>
        public static double? XAt(PlotModel model, DateTime time) =>
            model != null && model.PlotArea.Width > 0 && model.Axes.FirstOrDefault(a => a.Position == AxisPosition.Bottom) is { } axis ? axis.Transform(X(time)) : null;

        /// <summary>Moves a chart's pointer line to a time, or hides it for null. True if it changed.</summary>
        public static bool MoveCursor(PlotModel model, DateTime? time) {
            if (model?.Annotations.OfType<LineAnnotation>().FirstOrDefault(a => Equals(a.Tag, CursorTag)) is not { } line) { return false; }
            var color = time == null ? OxyColors.Transparent : OxyColor.Parse(line.ToolTip);
            double x = time is DateTime t ? X(t) : line.X;
            if (line.Color == color && line.X == x) { return false; }
            line.Color = color;
            line.X = x;
            model.InvalidatePlot(false);
            return true;
        }

        private static void Box(PlotModel model, DateTime from, DateTime to, int row, double half, OxyColor fill, OxyColor? stroke = null) =>
            model.Annotations.Add(new RectangleAnnotation {
                MinimumX = X(from), MaximumX = X(to), MinimumY = row - half, MaximumY = row + half, Fill = fill, YAxisKey = "row",
                Stroke = stroke ?? OxyColors.Transparent, StrokeThickness = stroke == null ? 0 : 1, Layer = AnnotationLayer.BelowSeries,
            });

        /// <summary>Stretches where a condition holds, each edge half a sample from its moment.</summary>
        internal static List<(DateTime From, DateTime To)> Runs(IReadOnlyList<SkyMoment> moments, Func<SkyMoment, bool> holds, DateTime from, DateTime to) {
            var runs = new List<(DateTime, DateTime)>();
            var half = AltitudeSkyCalculator.Step / 2;
            int start = -1;
            for (int i = 0; i <= moments.Count; i++) {
                bool inside = i < moments.Count && holds(moments[i]);
                if (inside && start < 0) { start = i; }
                if (!inside && start >= 0) {
                    runs.Add((start == 0 ? from : moments[start].Time - half, i == moments.Count ? to : moments[i - 1].Time + half));
                    start = -1;
                }
            }
            return runs;
        }

        /// <summary>The curve from one time to another, with its ends interpolated.</summary>
        private static List<DataPoint> Piece(IReadOnlyList<SkyPoint> track, DateTime from, DateTime to) {
            var points = new List<DataPoint> { new(X(from), SkyTrack.At(track, from)) };
            points.AddRange(track.Where(p => p.Time > from && p.Time < to).Select(p => new DataPoint(X(p.Time), p.Altitude)));
            points.Add(new DataPoint(X(to), SkyTrack.At(track, to)));
            return points;
        }

        internal static double X(DateTime t) => DateTimeAxis.ToDouble(t);

        /// <summary>A line whose tooltip is worked out for the hovered time.</summary>
        private sealed class TipLine : LineSeries {
            private readonly Func<DateTime, string> tip;
            public TipLine(Func<DateTime, string> tip) { this.tip = tip; CanTrackerInterpolatePoints = false; }

            public override TrackerHitResult GetNearestPoint(ScreenPoint point, bool interpolate) {
                var hit = base.GetNearestPoint(point, false);
                if (hit != null) { hit.Text = tip(DateTimeAxis.ToDateTime(hit.DataPoint.X, TimeSpan.FromSeconds(1))); }
                return hit;
            }
        }
    }
}
