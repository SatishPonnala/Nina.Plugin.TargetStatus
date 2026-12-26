using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Sequence;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Nina.Plugin.TargetStatus.Session {

    /// <summary>A piece of the "Not imaging" lane: an activity, a wait, or a gap with nothing going on.</summary>
    public sealed record IdleBlock(DateTime Start, DateTime End, ActivityKind Kind, string Label, string Tip, bool IsGap) {
        public TimeSpan Duration => End - Start;
    }

    /// <summary>One saved light frame on its target's lane.</summary>
    public sealed record ExposureBar(ExposureRecord Exposure, string Lane, string Tip);

    /// <summary>Back-to-back frames of one filter on one target: outlined and labelled as one.</summary>
    public sealed record ExposureRun(string Lane, DateTime Start, DateTime End, string Filter, double ExposureSeconds, int Count, string Target = null);

    /// <summary>A planned filter run (or a whole visit, when the timing of its filters is unknown).</summary>
    public sealed record PlanPiece(string Lane, DateTime Start, DateTime End, string Filter, string Tip);

    /// <summary>A planned visit: its outline.</summary>
    public sealed record PlanVisit(string Lane, DateTime Start, DateTime End);

    /// <summary>The exposure being taken now.</summary>
    public sealed record InProgress(string Lane, DateTime Start, DateTime? ExpectedEnd, string Filter, string Tip);

    public sealed record HfrPoint(DateTime Time, double Hfr, string Filter, string Tip);

    /// <summary>A humidity reading on the chart; <paramref name="BreakBefore"/>: readings stopped for a while, the line breaks before it.</summary>
    public sealed record HumidityPoint(DateTime Time, double Humidity, string Tip, bool BreakBefore);

    /// <summary>One source's humidity through the night ("Weather", "Power box").</summary>
    public sealed record HumidityLine(string Source, string Device, List<HumidityPoint> Points) {
        public string Label => string.IsNullOrEmpty(Device) || Device == Source ? Source : $"{Source} ({Device})";
    }

    /// <summary>A figure above the chart.</summary>
    public sealed record SummaryItem(string Caption, string Value, string Tip);

    /// <summary>A night's session, laid out for the chart: lane 0 is "Not imaging", then one lane per target.</summary>
    public sealed class SessionNight {
        public DateTime Night { get; init; }
        public bool IsLive { get; init; }
        public DateTime Now { get; init; }
        public DateTime From { get; init; }
        public DateTime To { get; init; }
        public NightTwilight Twilight { get; init; } = NightTwilight.None;
        /// <summary>The darkness gaps are counted in; null when it doesn't get dark.</summary>
        public DarkPeriod Dark { get; init; }

        /// <summary>Target lanes, in order of first appearance; the chart puts "Not imaging" above them.</summary>
        public List<string> Lanes { get; init; } = new();
        public Dictionary<string, string> LaneDetails { get; init; } = new();
        /// <summary>Per lane: tonight's planned subs against those taken, and the project's goal; added to the lane's tooltips.</summary>
        public Dictionary<string, string> LaneNotes { get; init; } = new();
        public List<ExposureBar> Exposures { get; init; } = new();
        public List<ExposureRun> Runs { get; init; } = new();
        public List<IdleBlock> Idle { get; init; } = new();
        public List<TimeRange> Unsafe { get; init; } = new();
        /// <summary>What Target Scheduler still plans (after now), drawn as faint bars.</summary>
        public List<PlanPiece> Plan { get; init; } = new();
        public List<PlanVisit> PlanVisits { get; init; } = new();
        /// <summary>What it had planned for the time already past, drawn as a thin line under the bars.</summary>
        public List<PlanPiece> PastPlan { get; init; } = new();
        /// <summary>Waits still ahead in the plan.</summary>
        public List<IdleBlock> PlannedWaits { get; init; } = new();
        public InProgress Current { get; init; }
        public List<HfrPoint> Hfr { get; init; } = new();
        /// <summary>Relative humidity per source, NINA's Weather device first.</summary>
        public List<HumidityLine> Humidity { get; init; } = new();
        public List<SummaryItem> Summary { get; init; } = new();
        /// <summary>The moon over the chart's range (phase, altitude, rise and set); null when the site is unknown.</summary>
        public MoonNight Moon { get; set; }

        public string Title => IsLive ? $"Tonight · {Night:ddd d MMM}" : $"Night of {Night:ddd d MMM yyyy}";

        /// <summary>Filters in the order they first appear (legend).</summary>
        public List<string> Filters => Exposures.Select(e => e.Exposure.Filter).Concat(Plan.Select(p => p.Filter)).Append(Current?.Filter)
            .Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>Activity kinds that appear, for the legend; gaps and waits share the hatched swatch.</summary>
        public List<ActivityKind> Kinds => Idle.Where(i => !i.IsGap).Select(i => i.Kind).Distinct().OrderBy(k => k).ToList();
    }

    /// <summary>A recorded night in the panel's list: date and what was done.</summary>
    public sealed record NightEntry(DateTime Night, bool IsTonight, string Label, string Details) {
        /// <summary>"Mon 21 Dec 2026 — 142 frames · 6h 10m · M 42, NGC 7380".</summary>
        public static NightEntry Of(DateTime night, SessionLog log, bool tonight) {
            var lights = log?.Exposures ?? new List<ExposureRecord>();
            var targets = lights.Select(e => e.Target).Where(t => !string.IsNullOrEmpty(t)).Distinct().ToList();
            string details = log == null ? "could not be read"
                : lights.Count == 0 ? (log.Unsafe.Count > 0 ? "no frames · unsafe" : "no frames")
                : $"{lights.Count} frames · {TimeText.Duration(TimeSpan.FromSeconds(lights.Sum(e => e.ExposureSeconds)))}" +
                  (targets.Count == 0 ? "" : $" · {string.Join(", ", targets.Take(3))}{(targets.Count > 3 ? $" +{targets.Count - 3}" : "")}");
            return new NightEntry(night, tonight, tonight ? $"Tonight · {night:ddd d MMM}" : $"{night:ddd d MMM yyyy}", details);
        }
    }

    /// <summary>Lays out a <see cref="SessionLog"/>. Pure functions, tested directly.</summary>
    public static class SessionLayout {
        private static readonly TimeSpan Margin = TimeSpan.FromMinutes(30);
        /// <summary>Daylight shown before dusk and after dawn, each as a share of the night: 2.5% each, under 5% of the chart together.</summary>
        internal const double DaylightShare = 0.025;
        private static readonly TimeSpan MinPiece = TimeSpan.FromSeconds(1);
        /// <summary>Frames this close together, of the same filter and length, form one run.</summary>
        private static readonly TimeSpan RunGap = TimeSpan.FromMinutes(3);
        /// <summary>An exposing span counts as running now if the sequence was last seen exposing this recently.</summary>
        private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);

        private static readonly HashSet<ActivityKind> GapKinds = new() { ActivityKind.Waiting, ActivityKind.Unsafe, ActivityKind.Stopped };

        public static string Lane(string project, string target) => string.IsNullOrEmpty(project) ? target ?? "Unknown target" : $"{target} ({project})";

        /// <param name="goalOf">
        /// A target's overall goal, as a line for its tooltips ("Goal: Ha 40/60 · OIII 12/60 · 35% done"), from project and
        /// target name; null or a null answer: not shown.
        /// </param>
        public static SessionNight Build(SessionLog log, NightTwilight twilight, DateTime now, bool live, Func<string, string, string> goalOf = null) {
            twilight ??= NightTwilight.None;
            var dark = twilight.Astronomical ?? twilight.Nautical ?? twilight.Civil;

            // A frame's project: its own, else the plan's if the target name is in exactly one project.
            var planProjects = log.Planned.Where(v => !v.IsWait && !string.IsNullOrEmpty(v.Project)).GroupBy(v => v.Target ?? "")
                .Where(g => g.Select(v => v.Project).Distinct().Count() == 1).ToDictionary(g => g.Key, g => g.First().Project);
            string LaneOf(string project, string target) =>
                Lane(string.IsNullOrEmpty(project) && target != null && planProjects.TryGetValue(target, out var p) ? p : project, target);

            // Range: civil dusk to dawn, with a little daylight either side: together at most 5% of the chart, so a sequence
            // started in the afternoon (or running for days) doesn't spend the chart on daylight. Whatever happens in daylight
            // beyond that is cut off. With no twilight known: whatever was done or planned, with a margin. Waiting doesn't count:
            // Target Scheduler waiting from noon for dusk would otherwise stretch the chart over the whole afternoon.
            var lights = log.Exposures.Where(e => e.End > e.Start).ToList();
            var busy = log.Activities.Where(a => a.Kind != ActivityKind.Stopped).ToList();
            var civil = twilight.Civil ?? dark;
            DateTime from, to;
            if (civil != null && civil.Dawn > civil.Dusk) {
                var daylight = TimeSpan.FromTicks((long)((civil.Dawn - civil.Dusk).Ticks * DaylightShare));
                (from, to) = (civil.Dusk - daylight, civil.Dawn + daylight);
            } else {
                var times = lights.SelectMany(e => new[] { e.Start, e.End }).Concat(busy.Where(a => !GapKinds.Contains(a.Kind)).SelectMany(a => new[] { a.Start, a.End }))
                    .Concat(log.Planned.Where(v => !v.IsWait).SelectMany(v => new[] { v.Start, v.End })).ToList();
                from = times.Count > 0 ? times.Min() - Margin : log.Night.AddHours(18);
                to = times.Count > 0 ? times.Max() + Margin : log.Night.AddDays(1).AddHours(6);
                // Never more than a day: stray records from the next night don't belong here.
                if (to - from > TimeSpan.FromHours(24)) { to = from.AddHours(24); }
            }
            var liveEnd = live ? (now < to ? now : to) : to;

            // Imaging: saved light frames, and the time the sequence was exposing (covers the frame being taken now).
            var exposing = log.Activities.Where(a => a.Kind == ActivityKind.Exposing).Select(a => (a.Start, a.End));
            var imaging = Union(lights.Select(e => (e.Start, e.End)).Concat(exposing));

            // Unsafe periods, clipped to the chart.
            var unsafeRanges = Union(log.Unsafe.Select(u => (u.Start, u.End))).Select(u => Clip(u, from, liveEnd)).Where(u => u != null).Select(u => u.Value).ToList();
            string UnsafeNote(DateTime s, DateTime e) => Overlap(unsafeRanges, s, e) > TimeSpan.Zero ? "\nThe safety monitor reported unsafe during this time" : "";

            // Lane 0: every activity other than exposing, where no frame was being taken.
            var idle = new List<IdleBlock>();
            foreach (var a in busy.Where(a => a.Kind != ActivityKind.Exposing)) {
                if (Clip((a.Start, a.End), from, to) is not { } span) { continue; }
                foreach (var (s, e) in Subtract(new[] { span }, imaging)) {
                    idle.Add(new IdleBlock(s, e, a.Kind, a.Label, $"{a.Label}\n{Range(s, e)}{UnsafeNote(s, e)}", GapKinds.Contains(a.Kind)));
                }
            }
            // Dark time with nothing going on: the sequence was stopped, or nothing was recorded at all (NINA closed).
            if (dark != null && Clip((dark.Dusk, dark.Dawn), from, liveEnd) is { } window) {
                var covered = Union(imaging.Concat(idle.Select(i => (i.Start, i.End))));
                var stopped = Union(log.Activities.Where(a => a.Kind == ActivityKind.Stopped).Select(a => (a.Start, a.End)));
                foreach (var hole in Subtract(new[] { window }, covered)) {
                    foreach (var (s, e) in Intersect(hole, stopped)) {
                        idle.Add(new IdleBlock(s, e, ActivityKind.Stopped, "Sequence not running", $"Not imaging: sequence not running\n{Range(s, e)}{UnsafeNote(s, e)}", true));
                    }
                    foreach (var (s, e) in Subtract(new[] { hole }, stopped)) {
                        idle.Add(new IdleBlock(s, e, ActivityKind.Stopped, "Nothing recorded", $"Not imaging: nothing recorded (NINA not running?)\n{Range(s, e)}{UnsafeNote(s, e)}", true));
                    }
                }
            }
            idle = idle.OrderBy(i => i.Start).ToList();

            // Per target: the subs Target Scheduler planned tonight against those taken, and its overall goal.
            var notes = LaneNotes(log, lights, LaneOf, goalOf, out var plannedCount);
            string WithNote(string tip, string lane) => notes.TryGetValue(lane, out var note) ? $"{tip}\n{note}" : tip;

            // Frames and their runs.
            var bars = new List<ExposureBar>();
            var runs = new List<ExposureRun>();
            var runOf = new List<int>();
            foreach (var e in lights) {
                string lane = LaneOf(e.Project, e.Target);
                var last = runs.Count > 0 ? runs[^1] : null;
                if (last != null && last.Lane == lane && string.Equals(last.Filter, e.Filter, StringComparison.OrdinalIgnoreCase)
                    && Math.Abs(last.ExposureSeconds - e.ExposureSeconds) < 0.5 && e.Start - last.End <= RunGap) {
                    runs[^1] = last with { End = e.End > last.End ? e.End : last.End, Count = last.Count + 1 };
                } else {
                    runs.Add(new ExposureRun(lane, e.Start, e.End, e.Filter, e.ExposureSeconds, 1, e.Target));
                }
                bars.Add(new ExposureBar(e, lane, null));
                runOf.Add(runs.Count - 1);
            }
            for (int i = 0; i < bars.Count; i++) { bars[i] = bars[i] with { Tip = WithNote(ExposureTip(bars[i].Exposure, bars[i].Lane, runs[runOf[i]]), bars[i].Lane) }; }

            // The frame being taken now.
            InProgress current = null;
            if (live && log.Activities.LastOrDefault() is { Kind: ActivityKind.Exposing } x && now - x.End <= Fresh) {
                string lane = LaneOf(x.Project, x.Target);
                var savedEnd = lights.Where(e => LaneOf(e.Project, e.Target) == lane && e.End <= now).Select(e => (DateTime?)e.End).Max();
                var start = savedEnd is DateTime se && se > x.Start ? se : x.Start;
                DateTime? expected = x.ExposureSeconds is double sec && sec > 0 ? start.AddSeconds(sec) : null;
                string what = string.Join(" ", new[] { x.Filter, x.ExposureSeconds is double d ? EntityDetail.FormatExposure(d) : null }.Where(s => s != null));
                current = new InProgress(lane, start, expected, x.Filter, WithNote(
                    $"{lane}\nExposing now{(what.Length > 0 ? $": {what}" : "")}\nSince {start:HH:mm:ss}" + (expected is DateTime end && end > now ? $" · {TimeText.Duration(end - now)} left" : ""), lane));
            }

            // The plan: ahead of now as faint bars, behind it as a thin line under the lane.
            var plan = new List<PlanPiece>();
            var visits = new List<PlanVisit>();
            var pastPlan = new List<PlanPiece>();
            var plannedWaits = new List<IdleBlock>();
            var cut = live ? now : DateTime.MaxValue;
            foreach (var v in log.Planned.Where(v => v.End > v.Start)) {
                if (v.IsWait) {
                    if (Clip((v.Start, v.End), cut, to) is { } w) {
                        plannedWaits.Add(new IdleBlock(w.Start, w.End, ActivityKind.Waiting, "Planned wait", $"Planned wait\n{Range(w.Start, w.End)}", true));
                    }
                    continue;
                }
                string lane = LaneOf(v.Project, v.Target);
                foreach (var (s, e, filter) in Segments(v)) {
                    string tip = WithNote($"Planned: {lane}\n{Range(v.Start, v.End)}\n" + string.Join("\n", v.Filters.Select(f => $"{f.Filter}: {f.Count} × {EntityDetail.FormatExposure(f.ExposureSeconds)}")), lane);
                    if (Clip((s, e), cut, DateTime.MaxValue) is { } ahead) { plan.Add(new PlanPiece(lane, ahead.Start, ahead.End, filter, tip)); }
                    if (live && Clip((s, e), DateTime.MinValue, now) is { } behind) { pastPlan.Add(new PlanPiece(lane, behind.Start, behind.End, filter, tip)); }
                    if (!live) { pastPlan.Add(new PlanPiece(lane, s, e, filter, tip)); }
                }
                if (Clip((v.Start, v.End), cut, DateTime.MaxValue) is { } outline) { visits.Add(new PlanVisit(lane, outline.Start, outline.End)); }
            }

            // Lanes in order of first appearance, done before planned.
            var lanes = bars.Select(b => (b.Exposure.Start, b.Lane))
                .Concat(current == null ? Enumerable.Empty<(DateTime, string)>() : new[] { (current.Start, current.Lane) })
                .Concat(pastPlan.Concat(plan).Select(p => (p.Start, p.Lane)))
                .OrderBy(t => t.Item1).Select(t => t.Item2).Distinct().ToList();
            var details = lanes.ToDictionary(l => l, l => {
                var done = lights.Where(e => LaneOf(e.Project, e.Target) == l).ToList();
                int planned = plannedCount.GetValueOrDefault(l);
                if (done.Count > 0) {
                    return $"{done.Count}{(planned > 0 ? $"/{planned}" : "")} frames · {TimeText.Duration(TimeSpan.FromSeconds(done.Sum(e => e.ExposureSeconds)))}";
                }
                return current?.Lane == l ? "exposing" : planned > 0 ? $"{planned} planned" : "planned";
            });

            var hfr = lights.Where(e => e.Hfr is > 0).Select(e => new HfrPoint(e.Start + (e.End - e.Start) / 2, e.Hfr.Value, e.Filter,
                $"{LaneOf(e.Project, e.Target)}\n{e.Start:HH:mm} {e.Filter} {EntityDetail.FormatExposure(e.ExposureSeconds)}\nHFR {e.Hfr:0.00}" +
                (e.Stars is int st ? $" · {st:N0} stars" : ""))).ToList();

            var humidity = HumidityLines(log.Conditions ?? new List<ConditionsSample>(), from, to);
            var summary = Summarize(log, lights, idle, imaging, unsafeRanges, dark, liveEnd, from, now, live, LaneOf);
            if (HumiditySummary(humidity, now, live) is { } rh) {
                // With the night's other figures, before "Next" and "Dark left".
                int at = summary.FindIndex(i => i.Caption is "Next" or "Dark left");
                summary.Insert(at < 0 ? summary.Count : at, rh);
            }

            return new SessionNight {
                Humidity = humidity,
                Night = log.Night, IsLive = live, Now = now, From = from, To = to, Twilight = twilight, Dark = dark,
                Lanes = lanes, LaneDetails = details, LaneNotes = notes, Exposures = bars, Runs = runs, Idle = idle, Unsafe = unsafeRanges.Select(u => new TimeRange { Start = u.Start, End = u.End }).ToList(),
                Plan = plan, PlanVisits = visits, PastPlan = pastPlan, PlannedWaits = plannedWaits, Current = current, Hfr = hfr,
                Summary = summary,
            };
        }

        /// <summary>Readings stop counting as one line after this long without one, or three of the source's usual intervals.</summary>
        private static readonly TimeSpan HumidityHole = TimeSpan.FromMinutes(5);

        /// <summary>Each source's humidity over the chart's range, NINA's Weather device first; a line breaks where readings stopped.</summary>
        internal static List<HumidityLine> HumidityLines(List<ConditionsSample> samples, DateTime from, DateTime to) {
            var lines = new List<HumidityLine>();
            var shown = samples.Where(c => c.Humidity is double && c.Time >= from - TimeSpan.FromMinutes(10) && c.Time <= to + TimeSpan.FromMinutes(10));
            foreach (var g in shown.GroupBy(c => c.Source ?? "").OrderBy(g => g.Key == Conditions.Weather ? 0 : g.Key == Conditions.PowerBox ? 1 : 2).ThenBy(g => g.Key)) {
                var list = g.OrderBy(c => c.Time).ToList();
                var steps = list.Zip(list.Skip(1), (a, b) => b.Time - a.Time).Where(d => d > TimeSpan.Zero).OrderBy(d => d).ToList();
                var hole = steps.Count == 0 ? HumidityHole : TimeSpan.FromTicks(Math.Max(HumidityHole.Ticks, steps[steps.Count / 2].Ticks * 3));
                var device = list.Select(c => c.Device).LastOrDefault(d => !string.IsNullOrEmpty(d));
                var points = list.Select((c, i) => new HumidityPoint(c.Time, c.Humidity.Value, ConditionsTip(g.Key, c), i > 0 && c.Time - list[i - 1].Time > hole)).ToList();
                lines.Add(new HumidityLine(g.Key, device, points));
            }
            return lines;
        }

        /// <summary>
        /// "Weather (PPBAdvance) · 23:40\nHumidity 82%\nTemperature 4.1 °C · dew point 1.2 °C (2.9° spread)", then whatever
        /// else the device reports (cloud cover, sky quality, wind, rain, pressure).
        /// </summary>
        private static string ConditionsTip(string source, ConditionsSample c) {
            var tip = $"{(string.IsNullOrEmpty(c.Device) || c.Device == source ? source : $"{source} ({c.Device})")} · {c.Time:HH:mm}\nHumidity {c.Humidity:0}%";
            var dew = c.DewPoint ?? Conditions.DewPointOf(c.Temperature, c.Humidity);
            var parts = new List<string>();
            if (c.Temperature is double t) { parts.Add($"Temperature {t:0.0} °C"); }
            if (dew is double d) {
                parts.Add($"dew point {d:0.0} °C{(c.DewPoint == null ? " (calculated)" : "")}" + (c.Temperature is double t2 ? $" ({t2 - d:0.0}° spread)" : ""));
            }
            if (parts.Count > 0) { tip += "\n" + string.Join(" · ", parts); }
            foreach (var extra in Conditions.Extras(c)) { tip += "\n" + extra; }
            return tip;
        }

        /// <summary>The "Humidity" figure: the latest reading while live (the night's range otherwise), with each source's details.</summary>
        private static SummaryItem HumiditySummary(List<HumidityLine> lines, DateTime now, bool live) {
            if (lines.Count == 0 || lines[0].Points.Count == 0) { return null; }
            var main = lines[0].Points;
            var latest = main[^1];
            bool fresh = live && now - latest.Time <= TimeSpan.FromMinutes(15) && latest.Time <= now.AddMinutes(1);
            string value = fresh ? $"{latest.Humidity:0}%" : $"{main.Min(p => p.Humidity):0}–{main.Max(p => p.Humidity):0}%";
            var tip = new List<string>();
            foreach (var line in lines) {
                var p = line.Points;
                tip.Add($"{line.Label}: {p.Min(x => x.Humidity):0}–{p.Max(x => x.Humidity):0}%");
                tip.Add($"  Last reading: {p[^1].Tip.Split('\n').Skip(1).Aggregate((a, b) => $"{a} · {b}")} at {p[^1].Time:HH:mm}");
            }
            return new SummaryItem("Humidity", value, string.Join("\n", tip));
        }

        private static List<SummaryItem> Summarize(SessionLog log, List<ExposureRecord> lights, List<IdleBlock> idle, List<(DateTime Start, DateTime End)> imaging,
                                                   List<(DateTime Start, DateTime End)> unsafeRanges, DarkPeriod dark, DateTime liveEnd, DateTime from, DateTime now, bool live,
                                                   Func<string, string, string> laneOf) {
            var items = new List<SummaryItem>();
            var exposed = TimeSpan.FromSeconds(lights.Sum(e => e.ExposureSeconds));
            var perFilter = lights.GroupBy(e => e.Filter ?? "?", StringComparer.OrdinalIgnoreCase)
                .Select(g => $"{g.Key}: {g.Count()} × · {TimeText.Duration(TimeSpan.FromSeconds(g.Sum(e => e.ExposureSeconds)))}");
            string imagingTip = lights.Count == 0 ? "No light frames saved" : $"{lights.Count} light frames\n" + string.Join("\n", perFilter);

            if (dark != null && Clip((dark.Dusk, dark.Dawn), from, liveEnd) is { } window && window.End > window.Start) {
                var darkElapsed = window.End - window.Start;
                var inDark = Overlap(imaging, window.Start, window.End);
                double share = 100 * inDark.TotalSeconds / darkElapsed.TotalSeconds;
                items.Add(new SummaryItem("Imaging", $"{TimeText.Duration(exposed)} · {share:0}%",
                    $"{imagingTip}\n\n{share:0}% of the dark time{(live && now < dark.Dawn ? " so far" : "")} ({TimeText.Duration(darkElapsed)}) was spent exposing"));
            } else {
                items.Add(new SummaryItem("Imaging", TimeText.Duration(exposed), imagingTip));
            }
            items.Add(new SummaryItem("Frames", lights.Count.ToString(CultureInfo.CurrentCulture), imagingTip));

            TimeSpan Sum(IEnumerable<IdleBlock> blocks) => blocks.Aggregate(TimeSpan.Zero, (t, b) => t + b.Duration);
            var overhead = idle.Where(i => !i.IsGap).ToList();
            if (overhead.Count > 0) {
                items.Add(new SummaryItem("Overhead", TimeText.Duration(Sum(overhead)),
                    "Slews, centering, autofocus, flips, guiding and other work between frames\n" +
                    string.Join("\n", overhead.GroupBy(i => i.Kind).OrderByDescending(g => Sum(g)).Select(g => $"{ActivityClassifier.Name(g.Key)}: {TimeText.Duration(Sum(g))} ({g.Count()}×)"))));
            }
            var waits = idle.Where(i => i.Kind == ActivityKind.Waiting).ToList();
            if (waits.Count > 0) { items.Add(new SummaryItem("Waiting", TimeText.Duration(Sum(waits)), "Waiting for a target, a time or an altitude")); }
            var unsafeTime = unsafeRanges.Aggregate(TimeSpan.Zero, (t, u) => t + (u.End - u.Start));
            if (unsafeTime > TimeSpan.Zero) {
                items.Add(new SummaryItem("Unsafe", TimeText.Duration(unsafeTime), "The safety monitor reported unsafe\n" + string.Join("\n", unsafeRanges.Select(u => Range(u.Start, u.End)))));
            }
            var gaps = idle.Where(i => i.Kind == ActivityKind.Stopped).ToList();
            if (gaps.Count > 0) { items.Add(new SummaryItem("Idle", TimeText.Duration(Sum(gaps)), "Dark time with the sequence stopped or NINA not running")); }

            var hfr = lights.Where(e => e.Hfr is > 0).Select(e => e.Hfr.Value).ToList();
            if (hfr.Count > 0) {
                items.Add(new SummaryItem("HFR", $"{hfr.Average():0.00}", $"Average HFR of {hfr.Count} frames\nBest {hfr.Min():0.00} · worst {hfr.Max():0.00} · last {hfr[^1]:0.00}"));
            }
            if (live) {
                var next = log.Planned.Where(v => !v.IsWait && v.Start > now).OrderBy(v => v.Start).FirstOrDefault();
                if (next != null) {
                    items.Add(new SummaryItem("Next", $"{next.Target} {next.Start:HH:mm}", $"Target Scheduler's next target: {laneOf(next.Project, next.Target)}\n{Range(next.Start, next.End)}"));
                }
                if (dark != null && now < dark.Dawn) {
                    var left = dark.Dawn - (now > dark.Dusk ? now : dark.Dusk);
                    items.Add(new SummaryItem("Dark left", TimeText.Duration(left), $"Until dawn at {dark.Dawn:HH:mm}"));
                }
            }
            return items;
        }

        /// <summary>
        /// Per lane, "Tonight: 9 of 24 planned subs (Ha 6/12 · OIII 3/12)" from every visit Target Scheduler planned tonight
        /// (the plans it made through the night, as kept by the log), and the goal line when there is one.
        /// </summary>
        private static Dictionary<string, string> LaneNotes(SessionLog log, List<ExposureRecord> lights, Func<string, string, string> laneOf,
                                                            Func<string, string, string> goalOf, out Dictionary<string, int> plannedCount) {
            var notes = new Dictionary<string, string>();
            plannedCount = new Dictionary<string, int>();
            var names = new Dictionary<string, (string Project, string Target)>();
            var planned = new Dictionary<string, List<(string Filter, int Count)>>();
            foreach (var v in log.Planned.Where(v => !v.IsWait)) {
                string lane = laneOf(v.Project, v.Target);
                names.TryAdd(lane, (v.Project, v.Target));
                if (!planned.TryGetValue(lane, out var list)) { planned[lane] = list = new(); }
                list.AddRange(v.Filters.Where(f => f.Count > 0).Select(f => (f.Filter ?? "?", f.Count)));
            }
            foreach (var e in lights) { names.TryAdd(laneOf(e.Project, e.Target), (e.Project, e.Target)); }

            foreach (var (lane, (project, target)) in names) {
                var lines = new List<string>();
                var done = lights.Where(e => laneOf(e.Project, e.Target) == lane).GroupBy(e => e.Filter ?? "?", StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                if (planned.TryGetValue(lane, out var filters) && filters.Count > 0) {
                    var perFilter = filters.GroupBy(f => f.Filter, StringComparer.OrdinalIgnoreCase).Select(g => (Filter: g.Key, Count: g.Sum(f => f.Count))).ToList();
                    int total = perFilter.Sum(f => f.Count);
                    plannedCount[lane] = total;
                    var parts = perFilter.Select(f => $"{f.Filter} {done.GetValueOrDefault(f.Filter)}/{f.Count}")
                        .Concat(done.Where(d => !perFilter.Any(f => string.Equals(f.Filter, d.Key, StringComparison.OrdinalIgnoreCase))).Select(d => $"{d.Key} {d.Value}"));
                    lines.Add($"Tonight: {done.Values.Sum()} of {total} planned subs ({string.Join(" · ", parts)})");
                }
                string goal = null;
                try { goal = goalOf?.Invoke(project, target); } catch { }
                if (!string.IsNullOrEmpty(goal)) { lines.Add(goal); }
                if (lines.Count > 0) { notes[lane] = string.Join("\n", lines); }
            }
            return notes;
        }

        internal static string ExposureTip(ExposureRecord e, string lane, ExposureRun run) => string.Join("\n", new[] {
            lane,
            $"{e.Filter} {EntityDetail.FormatExposure(e.ExposureSeconds)} · {e.Start:HH:mm:ss} – {e.End:HH:mm:ss}",
            string.Join(" · ", new[] { e.Hfr is double h ? $"HFR {h:0.00}" : null, e.Stars is int s ? $"{s:N0} stars" : null, e.RmsArcsec is double r ? $"RMS {r:0.00}\"" : null }.Where(x => x != null)),
            run != null && run.Count > 1 ? $"Run: {run.Count} × {EntityDetail.FormatExposure(run.ExposureSeconds)} {run.Filter}, {run.Start:HH:mm} – {run.End:HH:mm}" : null,
        }.Where(s => !string.IsNullOrEmpty(s)));

        private static string Range(DateTime s, DateTime e) => $"{s:HH:mm} – {e:HH:mm} ({TimeText.Duration(e - s)})";

        /// <summary>A visit's filter runs, back to back from its start when they add up to its length; otherwise the visit in its main filter.</summary>
        private static IEnumerable<(DateTime Start, DateTime End, string Filter)> Segments(PlannedVisit v) {
            double total = v.Filters.Sum(f => f.ExposureSeconds * f.Count);
            if (v.Filters.Count > 0 && Math.Abs(total - (v.End - v.Start).TotalSeconds) <= 1) {
                var at = v.Start;
                foreach (var f in v.Filters) {
                    var end = at.AddSeconds(f.ExposureSeconds * f.Count);
                    yield return (at, end, f.Filter);
                    at = end;
                }
            } else {
                yield return (v.Start, v.End, v.Filters.GroupBy(f => f.Filter).OrderByDescending(g => g.Sum(f => f.Count * f.ExposureSeconds)).FirstOrDefault()?.Key);
            }
        }

        /// <summary>Target Scheduler's preview entries as planned visits.</summary>
        public static List<PlannedVisit> FromForecast(IEnumerable<ForecastEntry> entries) => entries.Where(e => e.End > e.Start).Select(e => new PlannedVisit {
            Target = e.IsWait ? null : e.Name, Project = e.Project, Start = e.Start, End = e.End, IsWait = e.IsWait,
            Filters = e.Plan.Select(p => new PlannedFilter { Filter = p.Filter, ExposureSeconds = p.Exposure, Count = p.Count }).ToList(),
        }).ToList();

        #region Time ranges

        internal static (DateTime Start, DateTime End)? Clip((DateTime Start, DateTime End) r, DateTime from, DateTime to) {
            var s = r.Start > from ? r.Start : from;
            var e = r.End < to ? r.End : to;
            return e - s >= MinPiece ? (s, e) : null;
        }

        /// <summary>Overlapping and touching ranges joined, in order.</summary>
        internal static List<(DateTime Start, DateTime End)> Union(IEnumerable<(DateTime Start, DateTime End)> ranges) {
            var merged = new List<(DateTime Start, DateTime End)>();
            foreach (var r in ranges.Where(r => r.End > r.Start).OrderBy(r => r.Start)) {
                if (merged.Count > 0 && r.Start <= merged[^1].End) {
                    if (r.End > merged[^1].End) { merged[^1] = (merged[^1].Start, r.End); }
                } else {
                    merged.Add(r);
                }
            }
            return merged;
        }

        /// <summary>What is left of <paramref name="ranges"/> after cutting out <paramref name="cuts"/>; pieces under a second are dropped.</summary>
        internal static List<(DateTime Start, DateTime End)> Subtract(IEnumerable<(DateTime Start, DateTime End)> ranges, IReadOnlyList<(DateTime Start, DateTime End)> cuts) {
            var result = new List<(DateTime Start, DateTime End)>();
            var sorted = Union(cuts);
            foreach (var r in ranges) {
                var at = r.Start;
                foreach (var c in sorted) {
                    if (c.End <= at) { continue; }
                    if (c.Start >= r.End) { break; }
                    if (c.Start - at >= MinPiece) { result.Add((at, c.Start)); }
                    if (c.End > at) { at = c.End; }
                }
                if (r.End - at >= MinPiece) { result.Add((at, r.End)); }
            }
            return result;
        }

        internal static List<(DateTime Start, DateTime End)> Intersect((DateTime Start, DateTime End) range, IEnumerable<(DateTime Start, DateTime End)> others) =>
            others.Select(o => Clip(o, range.Start, range.End)).Where(o => o != null).Select(o => o.Value).ToList();

        internal static TimeSpan Overlap(IEnumerable<(DateTime Start, DateTime End)> ranges, DateTime from, DateTime to) =>
            Intersect((from, to), Union(ranges)).Aggregate(TimeSpan.Zero, (t, r) => t + (r.End - r.Start));

        #endregion
    }
}
