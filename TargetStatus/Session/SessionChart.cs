using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Sequence;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Series;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.Session {

    /// <summary>
    /// Draws a <see cref="SessionNight"/> the way the Night Plan draws a plan: same filter colours, hatched gaps, twilight
    /// shading and "now" line. Lane 0 shows the time not spent on light frames, coloured by activity; then one lane per target
    /// with each frame in its filter's colour, and what Target Scheduler still plans as faint bars. HFR per frame below.
    /// </summary>
    public static class SessionChart {
        /// <summary>Pixels per lane at the smallest, the HFR strip and the space around them.</summary>
        public const double LanePixels = 52, HfrPixels = 80, HumidityPixels = 70, Chrome = 56;
        /// <summary>The strips together take at most this share of the plot, however far their splitters are dragged.</summary>
        public const double MaxStripShare = 0.6;
        /// <summary>Lanes no taller than this, so a few targets don't become slabs; bars at most this thick.</summary>
        private const double MaxLanePixels = 96, MaxBarPixels = 34;
        /// <summary>The thin "planned for the time past" line under a bar: its gap and thickness, in pixels.</summary>
        private const double PastGap = 3, PastPixels = 4;
        /// <summary>Room above a bar for its lane's name, and below it for the "planned for the time past" line, in pixels.</summary>
        private const double LabelRoom = 15, MinBarPixels = 12;
        public const string IdleLane = "Not imaging";

        /// <summary>The lanes' axis starts this far above the first lane's middle, and runs this much past one unit per lane.</summary>
        private const double LaneTop = -0.85, LaneExtra = 0.4;
        /// <summary>However short the panel, the chart is tall enough for this many lanes above the strips.</summary>
        private const int FewestLanes = 2;

        /// <summary>
        /// How many lanes' worth of the lanes' axis is on show, of how many: all of it while every lane gets its pixels, else what
        /// fits at that size. The rest is scrolled to, while the strips and the time axis below stay put.
        /// </summary>
        public static (double Visible, double All) LaneView(int lanes, double lanesPixels) {
            double all = lanes + LaneExtra;
            return (lanesPixels >= LanePixels * lanes - 1 ? all : Math.Min(all, Math.Max(lanesPixels, 1) / LanePixels), all);
        }

        /// <summary>The same for a night's chart of a given height.</summary>
        public static (double Visible, double All) LaneView(SessionNight n, double height, bool showHfr, bool showHumidity, double hfrPixels = HfrPixels, double rhPixels = HumidityPixels) {
            var (rh, hfr) = StripShares(height, showHfr && n.Hfr.Count > 0, showHumidity && HasHumidity(n), hfrPixels, rhPixels);
            return LaneView(n.Lanes.Count + 1, (height - Chrome) * (1 - rh - hfr));
        }

        /// <summary>The first and last position of the lanes' axis when scrolled down by so many lanes.</summary>
        public static (double Minimum, double Maximum) LaneRange((double Visible, double All) view, double scroll) {
            double top = LaneTop + Math.Clamp(scroll, 0, view.All - view.Visible);
            return (top, top + view.Visible);
        }

        /// <summary>The least height the chart is drawn at: a couple of lanes, which scroll, above the strips.</summary>
        public static double SmallestHeight(SessionNight n, bool showHfr, bool showHumidity, double hfrPixels = HfrPixels, double rhPixels = HumidityPixels) =>
            MinHeight(n, showHfr, showHumidity, hfrPixels, rhPixels) - LanePixels * Math.Max(0, n.Lanes.Count + 1 - FewestLanes);

        /// <summary>The height below which lanes get cramped: they scroll rather than squeeze.</summary>
        public static double MinHeight(SessionNight n, bool showHfr, bool showHumidity = false, double hfrPixels = HfrPixels, double rhPixels = HumidityPixels) =>
            Chrome + LanePixels * (n.Lanes.Count + 1) + (showHfr && n.Hfr.Count > 0 ? hfrPixels : 0) + (showHumidity && HasHumidity(n) ? rhPixels : 0);

        /// <summary>The height above which lanes only spread out: the panel leaves the rest empty below the legend.</summary>
        public static double MaxHeight(SessionNight n, bool showHfr, bool showHumidity = false, double hfrPixels = HfrPixels, double rhPixels = HumidityPixels) =>
            Chrome + MaxLanePixels * (n.Lanes.Count + 1) + (showHfr && n.Hfr.Count > 0 ? hfrPixels : 0) + (showHumidity && HasHumidity(n) ? rhPixels : 0);

        /// <summary>The shares of the plot's height the humidity and HFR strips take, from their heights in pixels.</summary>
        public static (double Rh, double Hfr) StripShares(double height, bool hfr, bool rh, double hfrPixels = HfrPixels, double rhPixels = HumidityPixels) {
            double plot = Math.Max(height - Chrome, 1);
            double rhShare = rh ? Math.Max(rhPixels, 1) / plot : 0;
            double hfrShare = hfr ? Math.Max(hfrPixels, 1) / plot : 0;
            double total = rhShare + hfrShare;
            if (total > MaxStripShare) {
                rhShare *= MaxStripShare / total;
                hfrShare *= MaxStripShare / total;
            }
            return (rhShare, hfrShare);
        }

        /// <summary>Whether there is humidity to draw within the chart's range.</summary>
        public static bool HasHumidity(SessionNight n) => n.Humidity.Any(l => l.Points.Any(p => p.Time >= n.From && p.Time <= n.To));

        /// <summary>A line's colour: NINA's Weather device blue, a power box read separately violet, others after them.</summary>
        public static OxyColor HumidityColor(string source, int index) => source switch {
            Conditions.Weather => OxyColor.Parse("#3FA7D6"),
            Conditions.PowerBox => OxyColor.Parse("#B48EDB"),
            _ => new[] { OxyColor.Parse("#5FB88A"), OxyColor.Parse("#D98C5F"), OxyColor.Parse("#C9C25A") }[index % 3],
        };

        private static readonly Dictionary<ActivityKind, OxyColor> activityColors = new() {
            [ActivityKind.Slewing] = OxyColor.Parse("#5B8DB8"),
            [ActivityKind.Centering] = OxyColor.Parse("#2E9C9C"),
            [ActivityKind.Focusing] = OxyColor.Parse("#D9822B"),
            [ActivityKind.MeridianFlip] = OxyColor.Parse("#C06C84"),
            [ActivityKind.Guiding] = OxyColor.Parse("#8DA34B"),
            [ActivityKind.Dithering] = OxyColor.Parse("#9C8FC2"),
            [ActivityKind.Calibration] = OxyColor.Parse("#6D8B74"),
            [ActivityKind.Camera] = OxyColor.Parse("#7FA7C9"),
            [ActivityKind.Saving] = OxyColor.Parse("#A88F7A"),
            [ActivityKind.Other] = OxyColor.Parse("#8D8D8D"),
        };

        public static OxyColor ActivityColor(ActivityKind kind) => activityColors.TryGetValue(kind, out var c) ? c : activityColors[ActivityKind.Other];

        public static PlotModel Build(SessionNight n, ChartColors colors, bool showPlan, bool showHfr, double height, bool showMoon = true, bool showHumidity = true,
                                      double hfrPixels = HfrPixels, double rhPixels = HumidityPixels, (DateTime From, DateTime To)? view = null, double laneScroll = 0) {
            bool hfr = showHfr && n.Hfr.Count > 0;
            bool rh = showHumidity && HasHumidity(n);
            var lanes = new List<string> { IdleLane }.Concat(n.Lanes).ToList();
            // Each lane's name sits inside the chart, just above its first bar, rather than in a column on the left.
            var labels = lanes.Select((l, i) => i == 0 ? IdleLane
                : n.LaneDetails.GetValueOrDefault(l) is { Length: > 0 } detail ? $"{Trim(l, 60)}  ·  {detail}" : Trim(l, 60)).ToList();
            // From the bottom: the humidity strip, the HFR strip, then the lanes.
            var (rhShare, hfrShare) = StripShares(height, hfr, rh, hfrPixels, rhPixels);
            double share = rhShare + hfrShare;
            DateTime from = n.From, to = n.To;
            // The part of the night on show: all of it, or what the wheel, a drag or a box zoomed to. Bar names and the time
            // steps follow it; the axis can be zoomed and panned within the night, never past it.
            var (viewFrom, viewTo) = View(from, to, view);
            // Pixels per lane at this height: bars and the plan line keep their size in pixels whatever the panel's height.
            double lanesPixels = Math.Max(1, (height - Chrome) * (1 - share));
            var laneView = LaneView(lanes.Count, lanesPixels);
            var (laneMin, laneMax) = LaneRange(laneView, laneScroll);
            double perLane = lanesPixels / laneView.Visible;
            // Bars leave room above for the lane's name and below for the past plan's line.
            double half = Math.Min(0.3, Math.Clamp(perLane - 2 * LabelRoom, MinBarPixels, MaxBarPixels) / 2 / perLane);

            var model = new PlotModel {
                PlotAreaBorderColor = colors.Border, PlotAreaBorderThickness = new OxyThickness(1),
                Background = OxyColors.Transparent, TextColor = colors.Text, Padding = new OxyThickness(0, 4, 8, 0),
            };
            model.Axes.Add(new DateTimeAxis {
                Key = "time", Position = AxisPosition.Bottom, StringFormat = "HH:mm", Minimum = X(viewFrom), Maximum = X(viewTo),
                AbsoluteMinimum = X(from), AbsoluteMaximum = X(to), MinimumRange = MinView.TotalDays, IsZoomEnabled = true, IsPanEnabled = true,
                IntervalType = DateTimeIntervalType.Minutes, MajorStep = TimeStep(viewTo - viewFrom).TotalDays,
                TextColor = colors.Text, TicklineColor = colors.Border, AxislineColor = colors.Border,
                MajorGridlineStyle = LineStyle.Solid, MajorGridlineColor = OxyColor.FromAColor(30, colors.Text), MinorTickSize = 0,
            });
            model.Axes.Add(new LinearAxis {
                Key = "lane", Position = AxisPosition.Left, StartPosition = 1, EndPosition = share, Minimum = laneMin, Maximum = laneMax,
                MajorStep = 1, MinorTickSize = 0, MajorTickSize = 0, IsZoomEnabled = false, IsPanEnabled = false, TextColor = colors.Text,
                LabelFormatter = _ => "", AxislineStyle = LineStyle.None,
            });
            NightPlanChart.AddTwilight(model, n.Twilight, colors, from, to);
            // A faint band behind every other target lane, and a line between "Not imaging" and the targets.
            for (int i = 2; i < lanes.Count; i += 2) {
                model.Annotations.Add(new RectangleAnnotation {
                    XAxisKey = "time", YAxisKey = "lane", MinimumY = i - 0.5, MaximumY = i + 0.5, Fill = OxyColor.FromAColor(14, colors.Text), StrokeThickness = 0, Layer = AnnotationLayer.BelowSeries,
                });
            }
            if (lanes.Count > 1) {
                model.Annotations.Add(new LineAnnotation {
                    XAxisKey = "time", YAxisKey = "lane", Type = LineAnnotationType.Horizontal, Y = 0.5, Color = OxyColor.FromAColor(60, colors.Text), StrokeThickness = 1,
                    LineStyle = LineStyle.Solid, Layer = AnnotationLayer.BelowSeries,
                });
            }
            if (hfr) { AddHfrAxis(model, n, colors, rhShare, share, from, to); }
            if (rh) { AddHumidityAxis(model, n, colors, rhShare, from, to); }
            // The moon's altitude behind the bars, against its own axis on the right, as in the Night Plan.
            if (showMoon && n.Moon != null) { NightPlanChart.AddMoon(model, n.Moon, colors, from, to, 0.08, share); }

            // Unsafe: shaded with warning stripes from top to bottom, whatever was going on, and marked with a warning sign.
            foreach (var u in n.Unsafe) {
                model.Annotations.Add(new UnsafeShade { XAxisKey = "time", YAxisKey = "lane", From = X(u.Start), To = X(u.End), Color = colors.Warning, Layer = AnnotationLayer.BelowSeries });
                model.Annotations.Add(new UnsafeShade { XAxisKey = "time", YAxisKey = "lane", From = X(u.Start), To = X(u.End), Color = colors.Warning, Layer = AnnotationLayer.AboveSeries, SignsOnly = true });
            }

            var bars = new NightPlanChart.BlockSeries {
                XAxisKey = "time", YAxisKey = "lane", TextColor = OxyColors.Black, StrokeThickness = 0, FontSize = 10, NightLength = viewTo - viewFrom, HatchColor = colors.Text, HalfBar = half,
            };
            var warn = new NightPlanChart.BlockSeries {
                XAxisKey = "time", YAxisKey = "lane", TextColor = colors.Text, StrokeThickness = 0, FontSize = 10, NightLength = viewTo - viewFrom, HatchColor = colors.Warning, HalfBar = half,
            };
            var planned = new NightPlanChart.BlockSeries {
                XAxisKey = "time", YAxisKey = "lane", TextColor = colors.Text, StrokeThickness = 0, FontSize = 10, NightLength = viewTo - viewFrom, HatchColor = colors.Text, HalfBar = half,
            };

            // Lane 0: activities in colour, waits and gaps hatched, waiting on safety hatched in the warning colour.
            foreach (var i in n.Idle) {
                if (i.Kind == ActivityKind.Unsafe) {
                    warn.AddGap(0, i.Start, i.End, i.Tip);
                    Box(model, half, 0, i.Start, i.End, OxyColor.FromAColor(70, colors.Warning), OxyColors.Transparent);
                } else if (i.IsGap) {
                    bars.AddGap(0, i.Start, i.End, i.Tip);
                } else {
                    bars.Add(0, i.Start, i.End, ActivityColor(i.Kind), ActivityClassifier.Name(i.Kind), i.Tip);
                }
            }

            // Target lanes: every frame in its filter's colour; each run of frames outlined and named, as a visit is in the Night Plan.
            // A frame or run whose target and filter have a live stack carries it: the tooltip shows it, a click opens it.
            var stacks = LiveStackImages.Current;
            (StackKey Key, string Line) Stack(string target, string filter) {
                var picture = stacks?.Find(n.Night, target, filter);
                return picture == null ? (null, "")
                    : (new StackKey(n.Night, target, filter), $"\nLive stack: {picture.Frames} frames, {picture.Updated:HH:mm} · click to show it in the image panel");
            }
            foreach (var e in n.Exposures) {
                var (key, line) = Stack(e.Exposure.Target, e.Exposure.Filter);
                bars.Add(lanes.IndexOf(e.Lane), e.Exposure.Start, e.Exposure.End, FilterColors.For(e.Exposure.Filter), null, e.Tip + line, key);
            }
            foreach (var r in n.Runs) {
                int lane = lanes.IndexOf(r.Lane);
                string tip = $"{r.Lane}\n{r.Filter}: {r.Count} × {TimeText.Exposure(r.ExposureSeconds)}\n{r.Start:HH:mm} – {r.End:HH:mm} ({TimeText.Duration(r.End - r.Start)})" +
                             (n.LaneNotes.TryGetValue(r.Lane, out var note) ? $"\n{note}" : "");
                var (key, line) = Stack(r.Target, r.Filter);
                bars.Add(lane, r.Start, r.End, OxyColors.Transparent, r.Filter, tip + line, key); // after the frames: its label on top, their tooltips first
                Box(model, half, lane, r.Start, r.End, OxyColors.Transparent, OxyColor.FromAColor(150, colors.Text), layer: AnnotationLayer.AboveSeries);
            }
            if (n.Current is { } c && lanes.IndexOf(c.Lane) is int cl && cl > 0) {
                var color = FilterColors.For(c.Filter);
                var end = n.Now > c.Start ? n.Now : c.Start.AddSeconds(1);
                bars.Add(cl, c.Start, end, OxyColor.FromAColor(170, color), null, c.Tip);
                if (c.ExpectedEnd is DateTime expected && expected > c.Start) {
                    Box(model, half, cl, c.Start, expected, OxyColors.Transparent, colors.Text, LineStyle.Dash, AnnotationLayer.AboveSeries);
                }
            }

            if (showPlan) {
                // Ahead: faint bars with a dashed outline per visit. Behind: a thin line under the lane, to compare with what was done.
                foreach (var p in n.Plan) { planned.Add(lanes.IndexOf(p.Lane), p.Start, p.End, OxyColor.FromAColor(95, FilterColors.For(p.Filter)), p.Filter, p.Tip); }
                foreach (var v in n.PlanVisits) { Box(model, half, lanes.IndexOf(v.Lane), v.Start, v.End, OxyColors.Transparent, OxyColor.FromAColor(170, colors.Text), LineStyle.Dash, AnnotationLayer.AboveSeries); }
                foreach (var w in n.PlannedWaits) { planned.AddGap(0, w.Start, w.End, w.Tip); }
                // Hover it for what was planned: target, time, filters and counts.
                foreach (var p in n.PastPlan) {
                    int lane = lanes.IndexOf(p.Lane);
                    planned.AddStrip(lane + half + PastGap / perLane, lane + half + (PastGap + PastPixels) / perLane, p.Start, p.End,
                                     OxyColor.FromAColor(150, FilterColors.For(p.Filter)), p.Tip);
                }
            }

            model.Series.Add(bars);
            model.Series.Add(warn);
            model.Series.Add(planned);
            if (hfr) { AddHfr(model, n); }
            if (rh) { AddHumidity(model, n); }
            // Names last, over everything: from the lane's first bar (the chart's left edge if that is cut off), kept inside the plot.
            var first = new Dictionary<int, DateTime> { [0] = from };
            void Seen(string lane, DateTime start) {
                int i = lanes.IndexOf(lane);
                if (i > 0 && start < to) { first[i] = first.TryGetValue(i, out var t) && t < start ? t : start < from ? from : start; }
            }
            foreach (var e in n.Exposures) { Seen(e.Lane, e.Exposure.Start); }
            foreach (var r in n.Runs) { Seen(r.Lane, r.Start); }
            if (n.Current is { } now) { Seen(now.Lane, now.Start); }
            if (showPlan) {
                foreach (var p in n.Plan) { Seen(p.Lane, p.Start); }
                foreach (var p in n.PastPlan) { Seen(p.Lane, p.Start); }
            }
            for (int i = 0; i < lanes.Count; i++) {
                model.Annotations.Add(new LaneLabel {
                    XAxisKey = "time", YAxisKey = "lane", Text = labels[i], Lane = i, Half = half, Start = X(first.GetValueOrDefault(i, from)),
                    TextColor = colors.Text, FontSize = 11, Backdrop = OxyColor.FromAColor(150, colors.Background), Layer = AnnotationLayer.AboveSeries,
                });
            }
            if (n.IsLive) { NightPlanChart.AddLine(model, n.Now, "now", colors.Warning, LineStyle.Solid, from, to, thickness: 2); }
            return model;
        }

        private static void Box(PlotModel model, double half, int lane, DateTime from, DateTime to, OxyColor fill, OxyColor stroke, LineStyle style = LineStyle.Solid,
                                AnnotationLayer layer = AnnotationLayer.BelowSeries) {
            // A polygon rather than a rectangle annotation: only it can be outlined with a dashed line.
            var box = new PolygonAnnotation {
                XAxisKey = "time", YAxisKey = "lane", Fill = fill, Stroke = stroke, StrokeThickness = stroke.IsInvisible() ? 0 : 1, LineStyle = style, Layer = layer,
            };
            box.Points.AddRange(new[] { new DataPoint(X(from), lane - half), new DataPoint(X(to), lane - half), new DataPoint(X(to), lane + half), new DataPoint(X(from), lane + half) });
            model.Annotations.Add(box);
        }

        private static void AddHfrAxis(PlotModel model, SessionNight n, ChartColors colors, double start, double share, DateTime from, DateTime to) {
            double max = n.Hfr.Max(h => h.Hfr), min = n.Hfr.Min(h => h.Hfr);
            double pad = Math.Max(0.2, (max - min) * 0.2);
            model.Axes.Add(new LinearAxis {
                Key = "hfr", Position = AxisPosition.Left, StartPosition = start, EndPosition = share, Minimum = Math.Max(0, min - pad), Maximum = max + pad,
                MinorTickSize = 0, MajorTickSize = 3, IsZoomEnabled = false, IsPanEnabled = false, TextColor = OxyColor.FromAColor(170, colors.Text), FontSize = 10,
                Title = "HFR", TitleFontSize = 10, TicklineColor = colors.Border, AxislineColor = colors.Border, LabelFormatter = v => $"{v:0.0}",
                MajorGridlineStyle = LineStyle.Dot, MajorGridlineColor = OxyColor.FromAColor(40, colors.Text),
            });
            NightPlanChart.AddTwilight(model, n.Twilight, colors, from, to, "hfr");
            // The strip's top edge divides it from the lanes.
            model.Annotations.Add(new LineAnnotation {
                XAxisKey = "time", YAxisKey = "hfr", Type = LineAnnotationType.Horizontal, Y = max + pad, Color = colors.Border, StrokeThickness = 1, Layer = AnnotationLayer.AboveSeries,
            });
        }

        /// <summary>
        /// The humidity strip at the bottom: relative humidity from 100% down to a little under the night's lowest reading.
        /// </summary>
        private static void AddHumidityAxis(PlotModel model, SessionNight n, ChartColors colors, double share, DateTime from, DateTime to) {
            var values = n.Humidity.SelectMany(l => l.Points).Where(p => p.Time >= from && p.Time <= to).Select(p => p.Humidity).ToList();
            double min = Math.Max(0, Math.Floor((values.Min() - 5) / 10) * 10);
            model.Axes.Add(new LinearAxis {
                Key = "rh", Position = AxisPosition.Left, StartPosition = 0, EndPosition = share, Minimum = min, Maximum = 100, MajorStep = 100 - min > 40 ? 20 : 10,
                MinorTickSize = 0, MajorTickSize = 3, IsZoomEnabled = false, IsPanEnabled = false, TextColor = OxyColor.FromAColor(170, colors.Text), FontSize = 10,
                Title = "RH %", TitleFontSize = 10, TicklineColor = colors.Border, AxislineColor = colors.Border, LabelFormatter = v => $"{v:0}",
                MajorGridlineStyle = LineStyle.Dot, MajorGridlineColor = OxyColor.FromAColor(40, colors.Text),
            });
            NightPlanChart.AddTwilight(model, n.Twilight, colors, from, to, "rh");
            // The strip's top edge divides it from the HFR strip or the lanes.
            model.Annotations.Add(new LineAnnotation {
                XAxisKey = "time", YAxisKey = "rh", Type = LineAnnotationType.Horizontal, Y = 100, Color = colors.Border, StrokeThickness = 1, Layer = AnnotationLayer.AboveSeries,
            });
        }

        /// <summary>A line per source; it breaks where readings stopped (NINA closed, device disconnected).</summary>
        private static void AddHumidity(PlotModel model, SessionNight n) {
            for (int i = 0; i < n.Humidity.Count; i++) {
                var line = n.Humidity[i];
                var series = new HumiditySeries { XAxisKey = "time", YAxisKey = "rh", Color = HumidityColor(line.Source, i), StrokeThickness = 1.6 };
                foreach (var p in line.Points) {
                    if (p.BreakBefore) { series.Add(DataPoint.Undefined, null); }
                    series.Add(new DataPoint(X(p.Time), p.Humidity), p.Tip);
                }
                model.Series.Add(series);
            }
        }

        /// <summary>Imaging stopped when no frame came for this long, or for three of the night's usual steps: the HFR lines break there.</summary>
        private static readonly TimeSpan HfrHole = TimeSpan.FromMinutes(30);

        /// <summary>
        /// A line per filter, in its colour, through its frames' middles. Other filters' frames in between don't break it, only a
        /// stop in imaging does. A frame with no neighbour to join gets a dot, as a line can't show it.
        /// </summary>
        private static void AddHfr(PlotModel model, SessionNight n) {
            var frames = n.Hfr.OrderBy(h => h.Time).ToList();
            var steps = frames.Zip(frames.Skip(1), (a, b) => b.Time - a.Time).OrderBy(d => d).ToList();
            var hole = steps.Count == 0 ? HfrHole : TimeSpan.FromTicks(Math.Max(HfrHole.Ticks, steps[steps.Count / 2].Ticks * 3));
            int stretch = 0;
            var placed = frames.Select((f, i) => (Frame: f, Stretch: i > 0 && f.Time - frames[i - 1].Time > hole ? ++stretch : stretch)).ToList();

            foreach (var filter in placed.GroupBy(p => p.Frame.Filter ?? "", StringComparer.OrdinalIgnoreCase)) {
                var color = FilterColors.For(filter.Key);
                var line = new HfrSeries { XAxisKey = "time", YAxisKey = "hfr", Color = color, StrokeThickness = 1.6 };
                var lone = new HfrSeries { XAxisKey = "time", YAxisKey = "hfr", Color = color, LineStyle = LineStyle.None,
                                           MarkerType = MarkerType.Circle, MarkerSize = 2.5, MarkerFill = color, MarkerStrokeThickness = 0 };
                foreach (var run in filter.GroupBy(p => p.Stretch).Select(g => g.Select(p => p.Frame).ToList())) {
                    var series = run.Count > 1 ? line : lone;
                    if (series == line && line.Points.Count > 0) { line.Add(DataPoint.Undefined, null); }
                    foreach (var p in run) { series.Add(new DataPoint(X(p.Time), p.Hfr), p.Tip); }
                }
                if (line.Points.Count > 0) { model.Series.Add(line); }
                if (lone.Points.Count > 0) { model.Series.Add(lone); }
            }
        }

        private static double X(DateTime t) => DateTimeAxis.ToDouble(t);

        /// <summary>The shortest stretch the chart zooms to.</summary>
        public static readonly TimeSpan MinView = TimeSpan.FromMinutes(10);

        /// <summary>The zoomed stretch, kept within the night and no shorter than <see cref="MinView"/>; all of the night when not zoomed.</summary>
        public static (DateTime From, DateTime To) View(DateTime from, DateTime to, (DateTime From, DateTime To)? view) {
            if (view is not { } v || v.To <= v.From) { return (from, to); }
            var length = TimeSpan.FromTicks(Math.Min(Math.Max(MinView.Ticks, (v.To - v.From).Ticks), (to - from).Ticks));
            var start = v.From < from ? from : v.From + length > to ? to - length : v.From;
            return (start, start + length);
        }

        /// <summary>Time labels for a stretch: every 1–4 hours for a night, down to every 5 minutes zoomed in.</summary>
        public static TimeSpan TimeStep(TimeSpan length) {
            if (length.TotalHours > 5) { return TimeSpan.FromHours(Dockables.AltitudeChart.HourStep(length)); }
            int minutes = new[] { 5, 10, 15, 30, 60 }.FirstOrDefault(m => length.TotalMinutes / m <= 8, 60);
            return TimeSpan.FromMinutes(minutes);
        }

        private static string Trim(string s, int length) => s.Length <= length ? s : s[..(length - 1)] + "…";

        /// <summary>
        /// A lane's name, just above its bars, starting where its first bar starts; moved left if it would run off the plot.
        /// On a faint backdrop, so it reads over the moon's curve and the twilight shading.
        /// </summary>
        internal sealed class LaneLabel : Annotation {
            public string Text { get; init; }
            public int Lane { get; init; }
            public double Half { get; init; }
            public double Start { get; init; }
            public OxyColor Backdrop { get; init; }

            /// <summary>The lanes' part of the plot: a lane scrolled out of it isn't named over the strips.</summary>
            public override OxyRect GetClippingRect() {
                var area = PlotModel.PlotArea;
                double top = Math.Min(YAxis.ScreenMin.Y, YAxis.ScreenMax.Y), bottom = Math.Max(YAxis.ScreenMin.Y, YAxis.ScreenMax.Y);
                return new OxyRect(area.Left, top, area.Width, bottom - top);
            }

            public override void Render(IRenderContext rc) {
                if (string.IsNullOrEmpty(Text)) { return; }
                var area = PlotModel.PlotArea;
                if (Math.Max(YAxis.Transform(Lane - Half), YAxis.Transform(Lane + Half)) <= area.Top) { return; } // scrolled off the top
                var size = rc.MeasureText(Text, ActualFont, FontSize, FontWeights.Normal);
                double barTop = Math.Min(YAxis.Transform(Lane - Half), YAxis.Transform(Lane + Half));
                double x = Math.Max(area.Left + 4, Math.Min(XAxis.Transform(Start), area.Right - size.Width - 6));
                double y = Math.Max(area.Top + 1, barTop - size.Height - 1);
                rc.DrawRectangle(new OxyRect(x - 2, y, size.Width + 4, size.Height), Backdrop, OxyColors.Undefined, 0, EdgeRenderingMode.PreferSharpness);
                rc.DrawText(new ScreenPoint(x, y), Text, ActualTextColor, ActualFont, FontSize, FontWeights.Normal, 0, HorizontalAlignment.Left, VerticalAlignment.Top);
            }
        }

        /// <summary>
        /// An unsafe period over the whole plot, lanes and HFR strip: a tint with bold warning stripes (below the bars), or
        /// (above them) a warning sign at the top of the band and down it, so the time reads as unsafe at a glance.
        /// </summary>
        internal sealed class UnsafeShade : Annotation {
            public double From { get; init; }
            public double To { get; init; }
            public OxyColor Color { get; init; }
            public bool SignsOnly { get; init; }

            public override OxyRect GetClippingRect() => PlotModel.PlotArea;

            public override void Render(IRenderContext rc) {
                var area = PlotModel.PlotArea;
                double left = Math.Max(area.Left, XAxis.Transform(From)), right = Math.Min(area.Right, XAxis.Transform(To));
                if (right - left < 1) { return; }
                double top = area.Top, bottom = area.Bottom;
                if (!SignsOnly) {
                    rc.DrawRectangle(new OxyRect(left, top, right - left, bottom - top), OxyColor.FromAColor(40, Color), OxyColors.Undefined, 0, EdgeRenderingMode.PreferSharpness);
                    rc.DrawLineSegments(NightPlanChart.Hatch(left, top, right, bottom, 14), OxyColor.FromAColor(70, Color), 4, EdgeRenderingMode.PreferGeometricAccuracy);
                    // Edges, so a short period still shows where it starts and ends.
                    var edge = OxyColor.FromAColor(170, Color);
                    rc.DrawLineSegments(new[] { new ScreenPoint(left, top), new ScreenPoint(left, bottom), new ScreenPoint(right, top), new ScreenPoint(right, bottom) },
                                        edge, 1, EdgeRenderingMode.PreferSharpness, new[] { 4.0, 3.0 });
                    return;
                }
                const double size = 16;
                if (right - left < size + 4) { return; }
                // A row of signs along the top of the band, one more every 240 pixels down a tall chart.
                int across = Math.Max(1, (int)((right - left) / 200));
                for (int i = 0; i < across; i++) {
                    double cx = left + (right - left) * (i + 0.5) / across;
                    for (double cy = top + size; cy < bottom - size / 2; cy += 240) { Sign(rc, cx, cy, size); }
                }
            }

            /// <summary>A warning triangle with an exclamation mark, drawn (fonts may lack the emoji).</summary>
            private void Sign(IRenderContext rc, double cx, double cy, double size) {
                double h = size * 0.87;
                var triangle = new[] { new ScreenPoint(cx, cy - h / 2), new ScreenPoint(cx + size / 2, cy + h / 2), new ScreenPoint(cx - size / 2, cy + h / 2) };
                rc.DrawPolygon(triangle, Color, OxyColors.Black, 1, EdgeRenderingMode.PreferGeometricAccuracy);
                rc.DrawLine(new[] { new ScreenPoint(cx, cy - h / 2 + 5), new ScreenPoint(cx, cy + h / 2 - 6) }, OxyColors.Black, 2, EdgeRenderingMode.PreferGeometricAccuracy);
                rc.DrawLine(new[] { new ScreenPoint(cx, cy + h / 2 - 4), new ScreenPoint(cx, cy + h / 2 - 2.5) }, OxyColors.Black, 2, EdgeRenderingMode.PreferGeometricAccuracy);
            }
        }

        /// <summary>A humidity line whose tooltip is the nearest reading's: humidity, temperature, dew point.</summary>
        internal sealed class HumiditySeries : TipLineSeries { }

        /// <summary>A line whose tooltip is its nearest point's own text.</summary>
        internal abstract class TipLineSeries : LineSeries {
            private readonly List<string> tips = new();

            public void Add(DataPoint p, string tip) {
                Points.Add(p);
                tips.Add(tip);
            }

            public override TrackerHitResult GetNearestPoint(ScreenPoint point, bool interpolate) {
                var hit = base.GetNearestPoint(point, false);
                if (hit != null && (int)Math.Round(hit.Index) is int i && i >= 0 && i < tips.Count && tips[i] != null) { hit.Text = tips[i]; }
                return hit;
            }
        }

        /// <summary>A filter's HFR line whose tooltip is the nearest frame's.</summary>
        internal sealed class HfrSeries : TipLineSeries { }
    }
}
