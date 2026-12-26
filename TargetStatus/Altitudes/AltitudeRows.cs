using NINA.Core.Utility;
using Nina.Plugin.TargetStatus.NightPlanning;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nina.Plugin.TargetStatus.Altitudes {

    public enum AltitudeSort { WindowStart, Transit, WindowLength, Name }

    /// <summary>A sort order for the list, with its label.</summary>
    public sealed record SortChoice(AltitudeSort Sort, string Label) {
        public override string ToString() => Label;
    }

    /// <summary>One target in the list under the chart, numbered by its place in the list.</summary>
    public sealed class AltitudeRow : BaseINPC {
        public AltitudeRow(int number, TargetNight night) {
            Number = number;
            Night = night;
            Filters = night.Filters.Select(f => new FilterRow(this, f)).ToList();
        }

        /// <summary>One per exposure template, shown under the row while it is expanded.</summary>
        public IReadOnlyList<FilterRow> Filters { get; }
        public bool HasFilters => Filters.Count > 0;

        private bool isExpanded;
        public bool IsExpanded { get => isExpanded; set { if (isExpanded == value) { return; } isExpanded = value; RaisePropertyChanged(); } }

        /// <summary>"Ha 19:05–05:40  10h 35m", a line per filter; null without exposure plans.</summary>
        public string FiltersDetail => HasFilters ? string.Join("\n", Filters.Select(f => $"{f.Label}  {f.WindowText}  {f.WindowTimeText}".TrimEnd())) : null;

        public int Number { get; }

        private int pin = -1;
        /// <summary>Its colour slot while pinned to the chart; -1 when it isn't.</summary>
        public int Pin { get => pin; set { if (pin == value) { return; } pin = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(IsPinned)); } }
        public bool IsPinned => pin >= 0;
        public TargetNight Night { get; }
        public SkyTarget Target => Night.Target;
        public string Name => Target.Name;
        public bool IsActive => Target.IsActive;

        /// <summary>"Project · project inactive".</summary>
        public string Subtitle => Target.IsActive ? Target.Project : $"{Target.Project} · {Target.Inactive}";

        /// <summary>"21:10–00:50", or why there is none.</summary>
        public string WindowText {
            get {
                var usable = Night.Usable.ToList();
                if (usable.Count > 0) { return $"{usable[0].Start:HH:mm}–{usable[^1].End:HH:mm}"; }
                return !Night.EverUp ? "never up" : Night.Windows.Count > 0 ? "too short" : "no window";
            }
        }

        public string WindowTimeText => Night.HasWindow ? TimeText.Duration(Night.WindowTime) : "";

        /// <summary>"Transit 23:42 at 71°", or the highest point when it doesn't transit during the night.</summary>
        public string TransitText {
            get {
                var top = Night.Highest;
                if (top == null || top.Altitude <= 0) { return "Below the horizon all night"; }
                bool edge = top.Time == Night.Moments[0].Time || top.Time == Night.Moments[^1].Time;
                return edge ? $"Highest {top.Altitude:0}° at {top.Time:HH:mm}" : $"Transit {top.Time:HH:mm} at {top.Altitude:0}°";
            }
        }

        /// <summary>Each window on its own line, with its length; windows too short for TS are marked.</summary>
        public string WindowsDetail => Night.Windows.Count == 0 ? "No imaging window"
            : string.Join("\n", Night.Windows.Select(w => $"{w.Start:HH:mm}–{w.End:HH:mm}  {TimeText.Duration(w.Length)}{(w.TooShort ? $"  (under the {Target.MinimumMinutes:0} min minimum)" : "")}"));

        public string MoonText => Night.ClosestMoon is double m ? $"Moon at least {m:0}° away while imageable" : null;

        /// <summary>The project's rules that make the window: "≥ 30° · ≤ 80° · horizon +5° · meridian ±60 min · full darkness · 30 min minimum".</summary>
        public string RulesText {
            get {
                var t = Target;
                var parts = new List<string> { $"≥ {Math.Max(0, t.MinAltitude):0}°" };
                if (t.MaxAltitude > 0) { parts.Add($"≤ {t.MaxAltitude:0}°"); }
                if (t.UseCustomHorizon) { parts.Add(t.HorizonOffset == 0 ? "custom horizon" : $"custom horizon {t.HorizonOffset:+0;-0}°"); }
                if (t.MeridianWindowMinutes > 0) { parts.Add($"meridian ±{t.MeridianWindowMinutes:0} min"); }
                parts.Add(AltitudeSkyCalculator.Darkness(t.Twilight));
                if (t.MinimumMinutes > 0) { parts.Add($"{t.MinimumMinutes:0} min minimum"); }
                return string.Join(" · ", parts);
            }
        }

        public string ToolTip => string.Join("\n", new[] { $"{Number}  {Name}", Subtitle, TransitText, WindowsDetail, MoonText, RulesText,
                                                             HasFilters ? "Filters:\n" + FiltersDetail : null }.Where(s => s != null));

        /// <summary>Numbered rows in the chosen order, without inactive targets unless asked for.</summary>
        public static List<AltitudeRow> Build(IEnumerable<TargetNight> nights, AltitudeSort sort, bool includeInactive) {
            var shown = nights.Where(n => includeInactive || n.Target.IsActive);
            // Never-up targets last whatever the order; ties by name.
            var ordered = (sort switch {
                AltitudeSort.Transit => shown.OrderBy(n => n.EverUp ? 0 : 1).ThenBy(n => n.Highest?.Time ?? DateTime.MaxValue),
                AltitudeSort.WindowLength => shown.OrderBy(n => n.EverUp ? 0 : 1).ThenByDescending(n => n.WindowTime).ThenBy(n => n.Highest?.Time ?? DateTime.MaxValue),
                AltitudeSort.Name => shown.OrderBy(n => n.EverUp ? 0 : 1).ThenBy(n => n.Target.Name, StringComparer.CurrentCultureIgnoreCase),
                _ => shown.OrderBy(n => n.HasWindow ? 0 : n.EverUp ? 1 : 2).ThenBy(n => n.Usable.FirstOrDefault()?.Start ?? DateTime.MaxValue)
                          .ThenBy(n => n.Highest?.Time ?? DateTime.MaxValue),
            }).ThenBy(n => n.Target.Name, StringComparer.CurrentCultureIgnoreCase);
            return ordered.Select((n, i) => new AltitudeRow(i + 1, n)).ToList();
        }
    }

    /// <summary>One filter (exposure template) of a target, a sub-row under it in the list and the strip.</summary>
    public sealed class FilterRow {
        public FilterRow(AltitudeRow parent, FilterNight night) { Parent = parent; Night = night; }

        public AltitudeRow Parent { get; }
        public FilterNight Night { get; }
        public FilterPlan Plan => Night.Plan;
        public string Label => Plan.Label ?? Plan.FilterName;
        public bool IsActive => Parent.IsActive;

        public string WindowText {
            get {
                var usable = Night.Usable.ToList();
                return usable.Count > 0 ? $"{usable[0].Start:HH:mm}–{usable[^1].End:HH:mm}" : Night.Windows.Count > 0 ? "too short" : "none";
            }
        }

        public string WindowTimeText => Night.HasWindow ? TimeText.Duration(Night.WindowTime) : "";

        /// <summary>What stops this filter most while the target itself could be imaged: "moon 32° away, needs 60°".</summary>
        public string MainBlock {
            get {
                var moments = Parent.Night.Moments;
                var reasons = Enumerable.Range(0, moments.Count)
                    .Where(i => Night.Blocked[i] != null && (moments[i].Blocked == null || moments[i].Blocked.StartsWith("too bright") || moments[i].Blocked == "no filter can be used"
                                                             || moments[i].Blocked.StartsWith("moon")))
                    .Select(i => Night.Blocked[i].StartsWith("moon") ? "the moon" : Night.Blocked[i]).ToList();
                return reasons.Count == 0 ? null : reasons.GroupBy(r => r).MaxBy(g => g.Count()).Key;
            }
        }

        public string ToolTip => string.Join("\n", new[] {
            $"{Label} · {Parent.Name}", Plan.TemplateName == Plan.FilterName ? null : $"Template {Plan.TemplateName}", Plan.RulesText,
            Night.Windows.Count == 0 ? "No window" : string.Join("\n", Night.Windows.Select(w => $"{w.Start:HH:mm}–{w.End:HH:mm}  {TimeText.Duration(w.Length)}{(w.TooShort ? "  (too short)" : "")}")),
            MainBlock is { } block ? $"Otherwise held back by {block}" : null,
        }.Where(x => x != null));
    }
}
