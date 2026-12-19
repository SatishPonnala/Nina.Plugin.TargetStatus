using Nina.Plugin.TargetStatus.Sequence;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>Turns TS's preview entries into a <see cref="NightPlan"/>. Pure functions, tested directly.</summary>
    public static class NightPlanBuilder {
        /// <summary>Shorter holes are rounding, not gaps.</summary>
        private static readonly TimeSpan MinGap = TimeSpan.FromSeconds(1);
        internal static readonly TimeSpan ChartMargin = TimeSpan.FromMinutes(30);

        public static NightPlan Build(DateTime requestedStart, string profileName, NightPlanSourceResult source, NightTwilight twilight, TwilightKind kind, DateTime? night = null) {
            var blocks = ToBlocks(source.Entries);
            var dark = twilight.For(kind);
            var gaps = FindGaps(blocks, dark, requestedStart);
            Explain(gaps, blocks, source.Checks);
            var imaging = Merge(blocks);
            return new NightPlan {
                Night = (night ?? requestedStart).Date,
                RequestedStart = requestedStart,
                Dusk = dark?.Dusk,
                Dawn = dark?.Dawn,
                ProfileName = profileName,
                SourceUsed = source.SourceName,
                TsVersion = source.TsVersion,
                Blocks = blocks,
                Gaps = gaps,
                Twilight = twilight,
                DarkTime = UsableDark(dark, requestedStart) is (DateTime from, DateTime to) ? to - from : TimeSpan.Zero,
                ImagingTime = Sum(imaging.Select(b => b.End - b.Start)),
                GapTime = Sum(gaps.Select(g => g.Duration)),
            };
        }

        public static List<PlanBlock> ToBlocks(IEnumerable<ForecastEntry> entries) =>
            entries.Where(e => e.End > e.Start).OrderBy(e => e.Start).Select(e => new PlanBlock {
                ProjectName = e.IsWait ? null : e.Project,
                TargetName = e.IsWait ? null : e.Name,
                TargetId = e.IsWait ? null : e.TargetId,
                Start = e.Start,
                End = e.End,
                IsWait = e.IsWait,
                Filters = e.IsWait ? new() : Segments(e),
            }).ToList();

        /// <summary>
        /// TS plans exposures back to back with no overhead, so a visit's filter runs follow each other from its start.
        /// That is only trusted when they add up to the visit's length.
        /// </summary>
        private static List<FilterSegment> Segments(ForecastEntry e) {
            double total = e.Plan.Sum(p => p.Exposure * p.Count);
            bool timed = Math.Abs(total - (e.End - e.Start).TotalSeconds) <= 1;
            var at = e.Start;
            var list = new List<FilterSegment>();
            foreach (var p in e.Plan) {
                var end = at.AddSeconds(p.Exposure * p.Count);
                list.Add(new FilterSegment {
                    FilterName = p.Filter, ExposureSeconds = p.Exposure, Count = p.Count,
                    Start = timed ? at : null, End = timed ? end : null,
                });
                at = end;
            }
            return list;
        }

        /// <summary>
        /// Every dark period without a plan: TS's waits, dusk to the first plan, and the last plan to dawn. Limited to
        /// darkness, and to after the requested start (TS wasn't asked about earlier). Without darkness there are no gaps.
        /// </summary>
        public static List<GapBlock> FindGaps(IReadOnlyList<PlanBlock> blocks, DarkPeriod dark, DateTime requestedStart) {
            var gaps = new List<GapBlock>();
            if (UsableDark(dark, requestedStart) is not (DateTime from, DateTime to)) { return gaps; }

            var imaging = Merge(blocks);
            var at = from;
            PlanBlock NextAfter(DateTime t) => blocks.Where(b => !b.IsWait && b.Start >= t).OrderBy(b => b.Start).FirstOrDefault();

            void Add(DateTime end) {
                if (end > to) { end = to; }
                if (end - at < MinGap) { return; }
                var next = NextAfter(end);
                bool any = imaging.Count > 0;
                bool before = !any || imaging[0].Start >= end;
                gaps.Add(new GapBlock {
                    Start = at,
                    End = end,
                    Reason = !any ? "Target Scheduler planned nothing for this night"
                           : next == null ? "Nothing left to image before dawn"
                           : before ? $"Nothing ready yet; first target is {next.TargetName} at {next.Start:HH:mm}"
                           : $"Waiting for {next.TargetName} at {next.Start:HH:mm}",
                });
            }

            foreach (var (start, end) in imaging) {
                if (end <= at) { continue; }
                if (start >= to) { break; }
                if (start > at) { Add(start); }
                at = end;
            }
            if (at < to) { Add(to); }
            return gaps;
        }

        /// <summary>
        /// Gives each gap TS's reasons: the planner's last look before the gap ends that came after the imaging before it.
        /// That is the wait (or stop) that left the time empty.
        /// </summary>
        public static void Explain(IReadOnlyList<GapBlock> gaps, IReadOnlyList<PlanBlock> blocks, IReadOnlyList<PlannerCheck> checks) {
            if (checks == null || checks.Count == 0) { return; }
            foreach (var g in gaps) {
                var after = blocks.Where(b => !b.IsWait && b.End <= g.Start).Select(b => (DateTime?)b.End).Max() - MinGap ?? DateTime.MinValue;
                var check = checks.Where(c => c.At >= after && c.At < g.End).OrderBy(c => c.At).LastOrDefault();
                if (check != null) { g.Skipped = check.Targets; }
            }
        }

        /// <summary>Chart range: dusk − 30 min to dawn + 30 min, widened to the plan if that is larger.</summary>
        public static (DateTime Start, DateTime End) ChartRange(NightPlan plan) {
            var imaging = plan.Blocks.Where(b => !b.IsWait).ToList();
            DateTime? start = plan.Dusk - ChartMargin, end = plan.Dawn + ChartMargin;
            if (imaging.Count > 0) {
                var first = imaging.Min(b => b.Start);
                var last = imaging.Max(b => b.End);
                if (start == null || first < start) { start = start == null ? first - ChartMargin : first; }
                if (end == null || last > end) { end = end == null ? last + ChartMargin : last; }
            }
            var s = start ?? plan.RequestedStart;
            return (s, end ?? s.AddHours(12));
        }

        /// <summary>Back-to-back visits to the same target joined into one block (overview: filters don't matter there).</summary>
        /// <summary>Sets <see cref="FilterSegment.PlannedBefore"/>: a running total over the nights, in time order.</summary>
        public static void CountPlannedBefore(IEnumerable<NightPlan> nights) {
            var planned = new Dictionary<(string, string, long), int>();
            static (string, string, long) Key(PlanBlock b, FilterSegment f) =>
                (b.TargetId.ToLowerInvariant(), f.FilterName?.ToUpperInvariant(), (long)Math.Round(f.ExposureSeconds));
            foreach (var b in nights.SelectMany(n => n.Blocks).Where(b => !b.IsWait && b.TargetId != null).OrderBy(b => b.Start)) {
                foreach (var f in b.Filters) { f.PlannedBefore = planned.GetValueOrDefault(Key(b, f)); }
                foreach (var f in b.Filters) { planned[Key(b, f)] = planned.GetValueOrDefault(Key(b, f)) + f.Count; }
            }
        }

        public static List<PlanBlock> TargetRuns(IEnumerable<PlanBlock> blocks) {
            var runs = new List<PlanBlock>();
            foreach (var b in blocks.Where(b => !b.IsWait).OrderBy(b => b.Start)) {
                if (runs.Count > 0 && runs[^1] is var p && p.Lane == b.Lane && b.Start - p.End < MinGap) {
                    runs[^1] = new PlanBlock {
                        ProjectName = p.ProjectName, TargetName = p.TargetName, TargetId = p.TargetId, Start = p.Start, End = b.End > p.End ? b.End : p.End,
                        Filters = p.Filters.Concat(b.Filters).ToList(),
                    };
                } else {
                    runs.Add(b);
                }
            }
            return runs;
        }

        private static (DateTime From, DateTime To)? UsableDark(DarkPeriod dark, DateTime requestedStart) {
            if (dark == null) { return null; }
            var from = requestedStart > dark.Dusk ? requestedStart : dark.Dusk;
            return from < dark.Dawn ? (from, dark.Dawn) : null;
        }

        /// <summary>Imaging periods with overlapping and touching blocks joined.</summary>
        private static List<(DateTime Start, DateTime End)> Merge(IEnumerable<PlanBlock> blocks) {
            var merged = new List<(DateTime Start, DateTime End)>();
            foreach (var b in blocks.Where(b => !b.IsWait && b.End > b.Start).OrderBy(b => b.Start)) {
                if (merged.Count > 0 && b.Start - merged[^1].End < MinGap) {
                    if (b.End > merged[^1].End) { merged[^1] = (merged[^1].Start, b.End); }
                } else {
                    merged.Add((b.Start, b.End));
                }
            }
            return merged;
        }

        private static TimeSpan Sum(IEnumerable<TimeSpan> spans) => spans.Aggregate(TimeSpan.Zero, (a, b) => a + b);
    }
}
