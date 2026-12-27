using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>Target Scheduler's plan for one night, independent of TS's own types. Times are local.</summary>
    public sealed class NightPlan {
        /// <summary>The date the night is listed under. Consecutive in a range, even where dusk falls after midnight.</summary>
        public DateTime Night { get; init; }
        public DateTime RequestedStart { get; init; }
        /// <summary>Start and end of darkness for the chosen twilight; null when it doesn't get that dark.</summary>
        public DateTime? Dusk { get; init; }
        public DateTime? Dawn { get; init; }
        public string ProfileName { get; init; }
        public string SourceUsed { get; init; }
        public string TsVersion { get; init; }
        /// <summary>In time order, wait periods included (<see cref="PlanBlock.IsWait"/>).</summary>
        public List<PlanBlock> Blocks { get; init; } = new();
        public List<GapBlock> Gaps { get; init; } = new();
        /// <summary>All three twilights of the same night (chart shading).</summary>
        public NightTwilight Twilight { get; init; } = NightTwilight.None;
        /// <summary>Null when the profile has no location or the calculation failed.</summary>
        public MoonNight Moon { get; internal set; }
        /// <summary>Altitude curves by <see cref="PlanBlock.Lane"/>. A target whose position is unknown has none.</summary>
        public IReadOnlyDictionary<string, SkyTrack> Altitudes { get; internal set; } = new Dictionary<string, SkyTrack>();
        /// <summary>Target GUID → its exposure plans with the subs captured so far, from TS's database. Empty if unknown.</summary>
        public IReadOnlyDictionary<string, List<Data.ExposurePlanRow>> Progress { get; internal set; } = new Dictionary<string, List<Data.ExposurePlanRow>>();

        /// <summary>Dark time that could be used: dusk (or the requested start, if later) to dawn.</summary>
        public TimeSpan DarkTime { get; init; }
        public TimeSpan ImagingTime { get; init; }
        public TimeSpan GapTime { get; init; }
        /// <summary>Gap share of <see cref="DarkTime"/>, 0 to 100.</summary>
        public double GapPercent => DarkTime > TimeSpan.Zero ? 100 * GapTime.TotalSeconds / DarkTime.TotalSeconds : 0;

        public bool HasGaps => Gaps.Count > 0;
        /// <summary>Shown in place of the gap table when it would be empty; null when there are gaps.</summary>
        public string NoGapsText => HasGaps ? null
            : DarkTime > TimeSpan.Zero ? "No gaps: imaging is planned for all of the dark time."
            : "No dark time at this twilight setting, so there are no gaps to list.";

        // The night's row in the overview.
        public string NightLabel => $"{Night:ddd d MMM}";
        public string GapLabel => DarkTime > TimeSpan.Zero ? $"{TimeText.Duration(GapTime)} ({GapPercent:0}%)" : "–";
        public string Summary {
            get {
                var targets = Blocks.Where(b => !b.IsWait).Select(b => b.TargetName).Distinct().ToList();
                return string.Join("\n", new[] {
                    Dusk is DateTime dusk && Dawn is DateTime dawn ? $"Dark {dusk:HH:mm} – {dawn:HH:mm}" : "No darkness at this twilight setting",
                    targets.Count == 0 ? "Nothing planned" : $"Planned {TimeText.Duration(ImagingTime)}: {string.Join(", ", targets)}",
                    Moon?.Text,
                }.Where(s => s != null));
            }
        }
    }

    public sealed class PlanBlock {
        public string ProjectName { get; init; }
        public string TargetName { get; init; }
        /// <summary>TS's target GUID.</summary>
        public string TargetId { get; init; }
        public DateTime Start { get; init; }
        public DateTime End { get; init; }
        public bool IsWait { get; init; }
        /// <summary>Runs of one filter, in the order TS takes them.</summary>
        public List<FilterSegment> Filters { get; init; } = new();

        /// <summary>"Target (Project)": the chart's lane.</summary>
        public string Lane => string.IsNullOrEmpty(ProjectName) ? TargetName : $"{TargetName} ({ProjectName})";
    }

    public sealed class FilterSegment {
        public string FilterName { get; init; }
        public double ExposureSeconds { get; init; }
        public int Count { get; init; }
        /// <summary>Exposures of this target, filter and length planned before this visit, on earlier nights or earlier the same night.</summary>
        public int PlannedBefore { get; internal set; }
        /// <summary>Null when the exposures don't add up to the block's length, so the timing is unknown.</summary>
        public DateTime? Start { get; init; }
        public DateTime? End { get; init; }
    }

    public sealed class GapBlock {
        public DateTime Start { get; init; }
        public DateTime End { get; init; }
        public string Reason { get; init; }
        public TimeSpan Duration => End - Start;

        public string StartText => $"{Start:HH:mm}";
        public string EndText => $"{End:HH:mm}";
        public string DurationText => TimeText.Duration(Duration);

        /// <summary>Each target's state in TS's planner when it left this time empty; empty when TS's report isn't available.</summary>
        public IReadOnlyList<TargetReason> Skipped { get; internal set; } = Array.Empty<TargetReason>();
        public bool HasSkipped => Skipped.Count > 0;

        /// <summary>Targets grouped by TS's reason, in TS's order, with finished targets last: they say least about the gap.</summary>
        public IReadOnlyList<ReasonGroup> SkippedGroups => Skipped.GroupBy(s => s.Reason)
            .Select(g => new ReasonGroup(g.Key, g.Select(s => s.Target).Distinct().ToList()))
            .OrderBy(g => g.Reason == "complete").ToList();

        /// <summary>"not yet visible: M 42, M 81 · complete: M 31".</summary>
        public string SkippedText => string.Join(" · ", SkippedGroups.Select(g => $"{g.Reason}: {string.Join(", ", g.Targets)}"));
    }

    /// <summary>Targets that TS gave the same reason.</summary>
    public sealed record ReasonGroup(string Reason, IReadOnlyList<string> Targets) {
        /// <summary>"Moon avoidance (10)".</summary>
        public string Label => $"{char.ToUpperInvariant(Reason[0])}{Reason[1..]} ({Targets.Count})";
        /// <summary>A middle dot between names, which have spaces and commas of their own; no-break spaces keep each name on one line.</summary>
        public string TargetsText => string.Join("   ·   ", Targets.Select(t => t.Replace(' ', '\u00A0')));
    }

    internal static class TimeText {
        /// <summary>"2h 05m", "12m", "40s".</summary>
        public static string Duration(TimeSpan t) =>
            t.TotalMinutes < 1 ? $"{Math.Round(t.TotalSeconds):0}s"
            : t.TotalMinutes < 59.5 ? $"{Math.Round(t.TotalMinutes):0}m"
            : $"{(int)Math.Round(t.TotalMinutes) / 60}h {(int)Math.Round(t.TotalMinutes) % 60:00}m";

        /// <summary>"300s", "0.5s".</summary>
        public static string Exposure(double seconds) =>
            seconds.ToString(seconds % 1 == 0 ? "0" : "0.##", System.Globalization.CultureInfo.CurrentCulture) + "s";
    }
}
