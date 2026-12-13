using NINA.Core.Enum;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.Sequence {

    /// <summary>
    /// Merges Target Scheduler's plan for the night (its preview) with what it actually ran (its progress log) into
    /// projects → targets → steps, one node per target however many times TS planned or visited it.
    /// Pure function of its inputs, so it is tested directly.
    /// </summary>
    internal static class NightPlan {

        /// <summary>A step of TS's log. Repeats of the same step and filter are one Step whose Children are the single entries.</summary>
        internal sealed record Step(object Key, string Name, string Detail, SequenceEntityStatus Status, DateTime? Start, DateTime? End,
                                    IReadOnlyList<Step> Children = null);

        /// <summary>A stable identity for a run of repeated steps (keyed by its first log row), so its fold state survives.</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> runKeys = new();
        private static object RunKey(object firstRow) => runKeys.GetValue(firstRow, _ => new object());

        /// <summary>One planned filter of a target, summed over all of tonight's visits, with what has been taken.</summary>
        internal sealed record FilterPlan(string Id, string Filter, double Exposure, int Planned, int Taken, SequenceEntityStatus Status) {
            public string Detail => Exposure > 0 ? EntityDetail.FormatExposure(Exposure) : null;
            /// <summary>Planned count ("plan 15"), shown in the plan column.</summary>
            public string PlanText => Planned > 0 ? $"plan {Planned}" : null;
            /// <summary>Actual count, from TS's log.</summary>
            public string ActualText => $"{Taken} taken";
        }

        internal sealed class Target {
            public string Name { get; init; }
            public string Project { get; init; }
            public SequenceEntityStatus Status { get; set; }
            public string Detail { get; set; }
            /// <summary>Planned window from TS's preview ("plan 17:04–19:53"); null when TS hasn't planned it.</summary>
            public string PlanText { get; set; }
            /// <summary>What actually happened, from TS's log ("since 10:53", "10:52–10:53"); empty until it runs.</summary>
            public string TimeText { get; set; }
            public DateTime? Start { get; set; }
            public DateTime? End { get; set; }
            public DateTime? PlannedStart { get; set; }
            public DateTime? PlannedEnd { get; set; }
            public DateTime? ActualStart { get; set; }
            public DateTime? ActualEnd { get; set; }
            public List<Step> Steps { get; } = new();
            public List<FilterPlan> Filters { get; } = new();
            /// <summary>The "Steps" group: finished once every step is, else not started (the filter rows carry the spinner).</summary>
            public SequenceEntityStatus StepsStatus => Steps.Count > 0 && Steps.All(s => s.Status == SequenceEntityStatus.FINISHED)
                ? SequenceEntityStatus.FINISHED : SequenceEntityStatus.CREATED;
            public int StepCount => Rows.Count;
            internal readonly List<TargetSchedulerAdapter.ProgressRow> Rows = new();
            internal readonly List<ForecastEntry> Windows = new();
        }

        internal sealed class Project {
            public string Name { get; init; }
            public SequenceEntityStatus Status { get; set; }
            public string Detail { get; set; }
            public string PlanText { get; set; }
            public string TimeText { get; set; }
            public List<Target> Targets { get; } = new();
        }

        /// <summary>TS's step label for an exposure (SchedulerProgressVM.TakeExposureLabel).</summary>
        private const string TakeExposure = "TakeExposure";

        /// <param name="imaging">The sequence is running and the TS container is running: only then is anything "running".</param>
        public static List<Project> Build(IReadOnlyList<ForecastEntry> forecast, IReadOnlyList<TargetSchedulerAdapter.ProgressRow> rows,
                                          bool imaging, DateTime now) {
            var targets = new Dictionary<string, Target>(StringComparer.OrdinalIgnoreCase);
            Target Get(string project, string name) {
                string key = (project ?? "") + "\u0001" + name;
                if (!targets.TryGetValue(key, out var t)) { targets[key] = t = new Target { Name = name, Project = project }; }
                return t;
            }

            // What ran: TS's log, group "Project / Target : start time".
            TargetSchedulerAdapter.ProgressRow lastRow = null;
            Target lastTarget = null;
            foreach (var r in rows ?? Array.Empty<TargetSchedulerAdapter.ProgressRow>()) {
                var parsed = ParseGroup(r.Group);
                if (parsed == null) { continue; }
                lastTarget = Get(parsed.Value.Project, parsed.Value.Target);
                lastTarget.Rows.Add(r);
                lastRow = r;
            }

            // The plan: TS's preview. Its entries have no project unless the projects API answered; then use the
            // project the target ran under tonight, if exactly one.
            foreach (var e in forecast ?? Array.Empty<ForecastEntry>()) {
                if (e.IsWait) { continue; }
                string project = e.Project;
                if (project == null) {
                    var ran = targets.Values.Where(t => t.Project != null && string.Equals(t.Name, e.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (ran.Count == 1) { project = ran[0].Project; }
                }
                Get(project, e.Name).Windows.Add(e);
            }

            // TS keeps the step it is on as the last, unfinished row.
            var current = imaging && lastRow != null && !lastRow.Complete ? lastTarget : null;

            foreach (var t in targets.Values) {
                Finish(t, ReferenceEquals(t, current), current != null ? lastRow : null, now);
            }

            return targets.Values
                .GroupBy(t => t.Project ?? "", StringComparer.OrdinalIgnoreCase)
                .Select(g => MakeProject(g.Key.Length == 0 ? null : g.Key, g.OrderBy(SortTime).ThenBy(t => t.Name).ToList(), now))
                .OrderBy(p => p.Targets.Min(SortTime))
                .ThenBy(p => p.Name)
                .ToList();
        }

        private static DateTime SortTime(Target t) => t.Start ?? DateTime.MaxValue;

        private static void Finish(Target t, bool isCurrent, TargetSchedulerAdapter.ProgressRow runningRow, DateTime now) {
            // Steps: TS logs one row per step (one per exposure); repeats of the same step and filter become one row.
            SequenceEntityStatus RowStatus(TargetSchedulerAdapter.ProgressRow r) =>
                r.Complete ? SequenceEntityStatus.FINISHED
                : ReferenceEquals(r, runningRow) ? SequenceEntityStatus.RUNNING
                : SequenceEntityStatus.CREATED; // left unfinished when the sequence stopped

            foreach (var run in RunsOfSameStep(t.Rows)) {
                var first = run[0];
                string name = first.Item ?? "Step";
                if (run.Count == 1) {
                    t.Steps.Add(new Step(first.Key, name, first.Filter, RowStatus(first), first.Start, first.Complete ? first.End : null));
                    continue;
                }
                // Repeats (one log row per exposure): one folded group showing how many, the single entries inside.
                bool done = run.All(r => r.Complete);
                var status = done ? SequenceEntityStatus.FINISHED
                           : run.Any(r => ReferenceEquals(r, runningRow)) ? SequenceEntityStatus.RUNNING
                           : SequenceEntityStatus.CREATED;
                var children = run.Select((r, i) => new Step(r.Key, $"#{i + 1}", null, RowStatus(r), r.Start, r.Complete ? r.End : null)).ToList();
                string detail = string.IsNullOrEmpty(first.Filter) ? $"{run.Count}" : $"{first.Filter} · {run.Count}";
                t.Steps.Add(new Step(RunKey(first.Key), name, detail, status, first.Start, done ? run[^1].End : null, children));
            }

            bool ran = t.Rows.Count > 0;
            bool plannedLater = t.Windows.Any(w => w.End > now);
            t.Status = isCurrent ? SequenceEntityStatus.RUNNING
                     : ran ? (plannedLater ? SequenceEntityStatus.CREATED : SequenceEntityStatus.FINISHED)
                     : plannedLater || t.Windows.Count == 0 ? SequenceEntityStatus.CREATED
                     : SequenceEntityStatus.SKIPPED; // planned, the time passed, and TS never imaged it

            // The whole plan for tonight: TS's preview lists a target's exposures per visit (often one filter per visit),
            // so sum every visit, per filter and exposure, in the order TS first plans them.
            var planned = new List<(string Filter, double Exposure, int Count)>();
            foreach (var p in t.Windows.OrderBy(w => w.Start).SelectMany(w => w.Plan)) {
                int i = planned.FindIndex(x => string.Equals(x.Filter, p.Filter, StringComparison.OrdinalIgnoreCase) && x.Exposure == p.Exposure);
                if (i >= 0) { planned[i] = (planned[i].Filter, p.Exposure, planned[i].Count + p.Count); } else { planned.Add((p.Filter, p.Exposure, p.Count)); }
            }

            // Taken: TS's log rows for finished exposures, by filter (the log has no exposure length; a filter planned with
            // two lengths gets its count filled in plan order).
            var taken = t.Rows.Where(r => r.Complete && r.Item == TakeExposure)
                .GroupBy(r => r.Filter ?? "", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            string exposingFilter = isCurrent && runningRow?.Item == TakeExposure ? runningRow.Filter ?? "" : null;
            foreach (var (filter, exposure, count) in planned) {
                taken.TryGetValue(filter ?? "", out int have);
                int mine = Math.Min(have, count);
                taken[filter ?? ""] = have - mine;
                bool exposing = exposingFilter != null && string.Equals(exposingFilter, filter ?? "", StringComparison.OrdinalIgnoreCase) && mine < count;
                if (exposing) { exposingFilter = null; } // one spinner
                var status = exposing ? SequenceEntityStatus.RUNNING : mine >= count && count > 0 ? SequenceEntityStatus.FINISHED : SequenceEntityStatus.CREATED;
                t.Filters.Add(new FilterPlan($"{filter}|{exposure}", filter, exposure, count, mine, status));
            }
            // More taken than the (re-fetched, remaining-only) plan lists: add to that filter's last row.
            foreach (var (filter, have) in taken.Where(kv => kv.Value > 0).ToList()) {
                int i = t.Filters.FindLastIndex(f => string.Equals(f.Filter ?? "", filter, StringComparison.OrdinalIgnoreCase));
                if (i < 0) { continue; }
                var f = t.Filters[i];
                t.Filters[i] = f with { Taken = f.Taken + have, Status = f.Status == SequenceEntityStatus.RUNNING ? f.Status : SequenceEntityStatus.FINISHED };
                taken[filter] = 0;
            }
            // Filters TS imaged tonight that the plan doesn't list at all.
            foreach (var (filter, have) in taken.Where(kv => kv.Value > 0)) {
                bool exposing = exposingFilter != null && string.Equals(exposingFilter, filter, StringComparison.OrdinalIgnoreCase);
                if (exposing) { exposingFilter = null; }
                t.Filters.Add(new FilterPlan($"{filter}|taken", filter, 0, 0, have, exposing ? SequenceEntityStatus.RUNNING : SequenceEntityStatus.FINISHED));
            }
            // Filters started tonight with nothing planned or finished yet (an interrupted exposure, or the one exposing now).
            foreach (var filter in t.Rows.Where(r => r.Item == TakeExposure).Select(r => r.Filter ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList()) {
                if (t.Filters.Any(f => string.Equals(f.Filter ?? "", filter, StringComparison.OrdinalIgnoreCase))) { continue; }
                bool exposing = exposingFilter != null && string.Equals(exposingFilter, filter, StringComparison.OrdinalIgnoreCase);
                if (exposing) { exposingFilter = null; }
                t.Filters.Add(new FilterPlan($"{filter}|taken", filter, 0, 0, 0, exposing ? SequenceEntityStatus.RUNNING : SequenceEntityStatus.CREATED));
            }

            // Detail: the night's plan for the target ("R 20×60s · G 20×60s · B 20×60s"); counts are on the filter rows.
            t.Detail = planned.Count == 0 ? null : string.Join(" · ", planned.Select(p => $"{p.Filter} {p.Count}×{EntityDetail.FormatExposure(p.Exposure)}"));

            // Planned (TS's preview) and actual (TS's log) times, shown in separate columns.
            t.PlannedStart = t.Windows.Count > 0 ? t.Windows.Min(w => w.Start) : null;
            t.PlannedEnd = t.Windows.Count > 0 ? t.Windows.Max(w => w.End) : null;
            t.ActualStart = t.Rows.Select(r => r.Start).FirstOrDefault(s => s != null);
            t.ActualEnd = isCurrent ? null : t.Rows.Where(r => r.Complete).Select(r => r.End).LastOrDefault(e => e != null);
            t.PlanText = PlanSpan(t.PlannedStart, t.PlannedEnd);
            t.TimeText = ran ? Span(t.ActualStart, t.ActualEnd, isCurrent) ?? "" : "";
            // For ordering: when it started (actual, else planned) and ends.
            t.Start = ran ? t.ActualStart ?? t.PlannedStart : t.PlannedStart;
            t.End = t.Status == SequenceEntityStatus.FINISHED ? t.ActualEnd ?? t.PlannedEnd : t.PlannedEnd ?? t.ActualEnd;
        }

        private static Project MakeProject(string name, List<Target> targets, DateTime now) {
            var statuses = targets.Select(t => t.Status).ToList();
            var status = statuses.Contains(SequenceEntityStatus.RUNNING) ? SequenceEntityStatus.RUNNING
                       : statuses.All(s => s is SequenceEntityStatus.FINISHED or SequenceEntityStatus.SKIPPED)
                           ? (statuses.Contains(SequenceEntityStatus.FINISHED) ? SequenceEntityStatus.FINISHED : SequenceEntityStatus.SKIPPED)
                       : SequenceEntityStatus.CREATED;
            static DateTime? Min(IEnumerable<DateTime?> v) { var l = v.Where(x => x != null).ToList(); return l.Count > 0 ? l.Min() : null; }
            static DateTime? Max(IEnumerable<DateTime?> v) { var l = v.Where(x => x != null).ToList(); return l.Count > 0 ? l.Max() : null; }
            bool running = status == SequenceEntityStatus.RUNNING;
            var actualStart = Min(targets.Select(t => t.ActualStart));
            var p = new Project {
                Name = name,
                Status = status,
                Detail = targets.Count == 1 ? "1 target" : $"{targets.Count} targets",
                PlanText = PlanSpan(Min(targets.Select(t => t.PlannedStart)), Max(targets.Select(t => t.PlannedEnd))),
                TimeText = actualStart == null ? "" : Span(actualStart, running ? null : Max(targets.Select(t => t.ActualEnd)), running) ?? "",
            };
            p.Targets.AddRange(targets);
            return p;
        }

        private static string Span(DateTime? start, DateTime? end, bool running) =>
            start is DateTime s
                ? end is DateTime e ? $"{s:HH:mm}–{e:HH:mm}" : running ? $"since {s:HH:mm}" : $"{s:HH:mm}"
                : end is DateTime e2 ? $"until {e2:HH:mm}" : null;

        private static string PlanSpan(DateTime? start, DateTime? end) =>
            start is DateTime s && end is DateTime e ? $"plan {s:HH:mm}–{e:HH:mm}" : null;

        /// <summary>"Project / Target : 2026-12-12 01:01:13" (SchedulerProgressVM.TargetStart). Null for waits and unknown text.</summary>
        internal static (string Project, string Target)? ParseGroup(string group) {
            if (string.IsNullOrWhiteSpace(group) || group.StartsWith("Waiting", StringComparison.OrdinalIgnoreCase)) { return null; }
            int colon = group.LastIndexOf(" : ", StringComparison.Ordinal);
            string head = colon > 0 ? group[..colon] : group;
            int slash = head.LastIndexOf(" / ", StringComparison.Ordinal);
            if (slash <= 0) { return (null, head.Trim()); }
            return (head[..slash].Trim(), head[(slash + 3)..].Trim());
        }

        private static IEnumerable<List<TargetSchedulerAdapter.ProgressRow>> RunsOfSameStep(List<TargetSchedulerAdapter.ProgressRow> rows) {
            List<TargetSchedulerAdapter.ProgressRow> current = null;
            foreach (var r in rows) {
                if (current == null || current[0].Item != r.Item || current[0].Filter != r.Filter) {
                    if (current != null) { yield return current; }
                    current = new List<TargetSchedulerAdapter.ProgressRow>();
                }
                current.Add(r);
            }
            if (current != null) { yield return current; }
        }
    }
}
