using NINA.Core.Enum;
using NINA.Sequencer;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.Container;
using NINA.Sequencer.DragDrop;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Trigger;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Nina.Plugin.TargetStatus.Sequence {

    /// <summary>
    /// Reads an advanced sequence into a flat, pre-order list of <see cref="NodeSnapshot"/>s.
    /// Read-only: it only calls getters and the containers' own Get*Snapshot methods (which take NINA's lock),
    /// so it never changes the sequence.
    /// </summary>
    public static class SequenceTreeBuilder {
        private const int MaxDepth = 48; // guard against a malformed (cyclic) tree

        /// <param name="RunningItems">
        /// NINA's currently running items. Items that run without being in their parent's Items (Target Scheduler's
        /// per-target plan, instructions run by triggers) are found through these and shown under that parent.
        /// </param>
        /// <param name="Forecast">Target Scheduler's night preview, shown as "Tonight's plan" under its container.</param>
        /// <param name="Now">Clock for forecast row status (tests pass a fixed time).</param>
        /// <param name="Active">The sequence is running. When false, nothing shows a spinner.</param>
        public sealed record Options(bool IncludeConditionsAndTriggers = true, bool IncludeDisabled = true,
                                     IReadOnlyCollection<ISequenceItem> RunningItems = null,
                                     TsForecast Forecast = null, DateTime? Now = null, bool Active = true);

        /// <summary>The root itself is not a row: its triggers and its items (Start / Target / End areas) are at depth 0.</summary>
        public static List<NodeSnapshot> Build(ISequenceContainer root, Options options) {
            var walk = new Walk(options ?? new Options());
            if (root != null) {
                walk.FindDetached();
                walk.AddChildren(root, 0);
            }
            return walk.List;
        }

        /// <summary>
        /// NINA can leave items marked running after a sequence stops. A spinner means imaging is happening, so when the
        /// sequence isn't running, show such items as not started.
        /// </summary>
        public static SequenceEntityStatus Displayed(SequenceEntityStatus status, bool sequenceRunning) =>
            !sequenceRunning && status == SequenceEntityStatus.RUNNING ? SequenceEntityStatus.CREATED : status;

        public static List<NodeSnapshot> WithoutRunning(IReadOnlyList<NodeSnapshot> rows) =>
            rows.Select(r => r.Status == SequenceEntityStatus.RUNNING ? r with { Status = SequenceEntityStatus.CREATED } : r).ToList();

        private sealed class Walk {
            private readonly Options options;
            private readonly HashSet<object> visited = new(ReferenceEqualityComparer.Instance);
            private readonly Dictionary<ISequenceContainer, List<ISequenceItem>> detached = new(ReferenceEqualityComparer.Instance);
            public readonly List<NodeSnapshot> List = new();

            public Walk(Options options) { this.options = options; }

            /// <summary>For each running item, the highest ancestor that its parent doesn't list as a child.</summary>
            public void FindDetached() {
                foreach (var running in options.RunningItems ?? Array.Empty<ISequenceItem>()) {
                    ISequenceItem e = running;
                    (ISequenceContainer parent, ISequenceItem child) highest = default;
                    for (int i = 0; e != null && i <= MaxDepth; i++) {
                        var p = ParentOf(e);
                        if (p == null) { break; }
                        if (!IsListedChild(p, e)) { highest = (p, e); }
                        e = p;
                    }
                    if (highest.parent != null) {
                        if (!detached.TryGetValue(highest.parent, out var list)) { detached[highest.parent] = list = new List<ISequenceItem>(); }
                        if (!list.Any(x => ReferenceEquals(x, highest.child))) { list.Add(highest.child); }
                    }
                }
            }

            private static bool IsListedChild(ISequenceContainer parent, ISequenceItem child) =>
                SafeSnapshot(parent.GetItemsSnapshot).Any(x => ReferenceEquals(x, child))
                || TargetSchedulerAdapter.EventContainers(parent).Any(x => ReferenceEquals(x.Container, child));

            public void AddChildren(ISequenceContainer container, int depth) {
                if (depth > MaxDepth) { return; }

                if (options.IncludeConditionsAndTriggers) {
                    if (container is IConditionable conditionable) {
                        foreach (var c in SafeSnapshot(conditionable.GetConditionsSnapshot)) {
                            if (c == null || (!options.IncludeDisabled && c.Status == SequenceEntityStatus.DISABLED)) { continue; }
                            List.Add(new NodeSnapshot(c, depth, SequenceNodeKind.Condition, NameOf(c), c.Status, c.Icon, EntityDetail.Describe(c)));
                        }
                    }
                    if (container is ITriggerable triggerable) {
                        foreach (var t in SafeSnapshot(triggerable.GetTriggersSnapshot)) {
                            if (t == null || (!options.IncludeDisabled && t.Status == SequenceEntityStatus.DISABLED)) { continue; }
                            List.Add(new NodeSnapshot(t, depth, SequenceNodeKind.Trigger, NameOf(t), t.Status, t.Icon, EntityDetail.Describe(t)));
                        }
                    }
                }

                // Target Scheduler: its custom event containers (non-empty ones), then the night by project and target.
                bool isTs = TargetSchedulerAdapter.IsSchedulerContainer(container);
                foreach (var (eventContainer, label) in TargetSchedulerAdapter.EventContainers(container)) {
                    if (SafeSnapshot(eventContainer.GetItemsSnapshot).Count > 0) { AddItem(eventContainer, depth, label); }
                }
                if (isTs) { AddNight(container, depth); }

                foreach (var item in SafeSnapshot(container.GetItemsSnapshot)) { AddItem(item, depth); }

                // Running children the container doesn't list (trigger work). TS's per-target plan is left out: its
                // steps already show under the target, from TS's own log.
                if (detached.TryGetValue(container, out var extra)) {
                    foreach (var item in extra) {
                        if (isTs && TargetSchedulerAdapter.IsPlanContainer(item)) { continue; }
                        AddItem(item, depth);
                    }
                }
            }

            private void AddItem(ISequenceItem item, int depth, string nameOverride = null) {
                if (item == null || TargetSchedulerAdapter.IsBookkeeping(item) || !visited.Add(item)) { return; }
                if (!options.IncludeDisabled && item.Status == SequenceEntityStatus.DISABLED) { return; }
                if (item is ISequenceContainer child) {
                    bool isTarget = child is IDeepSkyObjectContainer;
                    List.Add(new NodeSnapshot(child, depth, SequenceNodeKind.Container, nameOverride ?? ContainerName(child), child.Status, child.Icon,
                                              EntityDetail.Describe(child), isTarget, StartCollapsed: EntityDetail.IsCompactContainer(child)));
                    AddChildren(child, depth + 1);
                } else {
                    List.Add(new NodeSnapshot(item, depth, SequenceNodeKind.Instruction, nameOverride ?? NameOf(item), item.Status, item.Icon, EntityDetail.Describe(item)));
                }
            }

            /// <summary>
            /// Target Scheduler's night, one node per project and one per target: the plan (TS's preview) and what ran
            /// (TS's log) merged, so a target appears once however many times TS planned or visited it.
            /// </summary>
            private void AddNight(ISequenceContainer container, int depth) {
                var now = options.Now ?? DateTime.Now;
                var forecast = options.Forecast;
                var rows = TargetSchedulerAdapter.Progress(container);
                // A spinner only while imaging really happens: the sequence is running and TS is in charge.
                bool imaging = options.Active && container.Status == SequenceEntityStatus.RUNNING;
                var keys = NightKeys(container);

                if (forecast?.Message != null) {
                    List.Add(new NodeSnapshot(forecast.Key, depth, SequenceNodeKind.Instruction, "Tonight's plan", SequenceEntityStatus.CREATED,
                                              NightIcons.Info, forecast.Message, IsHistory: true));
                }

                var night = NightPlan.Build(forecast?.Entries ?? Array.Empty<ForecastEntry>(), rows, imaging, now);
                // Planned values (TS's preview) go in PlanText, actual ones (TS's log) in the time column, so they never mix.
                foreach (var project in night) {
                    List.Add(new NodeSnapshot(Key(keys, "p|" + project.Name), depth, SequenceNodeKind.Container, project.Name ?? "Other targets",
                                              project.Status, NightIcons.Project, project.Detail, IsHistory: true,
                                              StartCollapsed: project.Status is SequenceEntityStatus.FINISHED or SequenceEntityStatus.SKIPPED,
                                              FixedTimeText: project.TimeText, PlanText: project.PlanText, SeparatorAbove: true,
                                              ExpandWhenRunning: true));
                    bool firstTarget = true;
                    foreach (var target in project.Targets) {
                        List.Add(new NodeSnapshot(Key(keys, "t|" + project.Name + "|" + target.Name), depth + 1, SequenceNodeKind.Container,
                                                  target.Name, target.Status, NightIcons.Target, target.Detail, IsTarget: true, IsHistory: true,
                                                  StartCollapsed: target.Status != SequenceEntityStatus.RUNNING, FixedTimeText: target.TimeText,
                                                  PlanText: target.PlanText, SeparatorAbove: !firstTarget, ExpandWhenRunning: true));
                        firstTarget = false;
                        string targetId = project.Name + "|" + target.Name;
                        // The plan, one row per filter: planned count in the plan column, taken in the actual column.
                        foreach (var f in target.Filters) {
                            List.Add(new NodeSnapshot(Key(keys, "f|" + targetId + "|" + f.Id), depth + 2, SequenceNodeKind.Instruction, f.Filter ?? "Exposure",
                                                      f.Status, NightIcons.Filter, f.Detail, IsHistory: true, FixedTimeText: f.ActualText, PlanText: f.PlanText));
                        }
                        // What TS did, step by step (folded).
                        if (target.Steps.Count > 0) {
                            List.Add(new NodeSnapshot(Key(keys, "s|" + targetId), depth + 2, SequenceNodeKind.Container, "Steps", target.StepsStatus,
                                                      NightIcons.Steps, target.StepCount == 1 ? "1 step" : $"{target.StepCount} steps", IsHistory: true,
                                                      StartCollapsed: true, FixedTimeText: ""));
                            foreach (var step in target.Steps) {
                                var icon = NightIcons.ForStep(step.Name);
                                if (step.Children == null) {
                                    List.Add(new NodeSnapshot(step.Key, depth + 3, SequenceNodeKind.Instruction, step.Name, step.Status, icon,
                                                              step.Detail, IsHistory: true, StartTime: step.Start, EndTime: step.End));
                                    continue;
                                }
                                // Repeated step (e.g. TakeExposure × 12): folded, its detail shows how many; expand for each one.
                                List.Add(new NodeSnapshot(step.Key, depth + 3, SequenceNodeKind.Container, step.Name, step.Status, icon,
                                                          step.Detail, IsHistory: true, StartCollapsed: true, StartTime: step.Start, EndTime: step.End));
                                foreach (var single in step.Children) {
                                    List.Add(new NodeSnapshot(single.Key, depth + 4, SequenceNodeKind.Instruction, single.Name, single.Status, icon,
                                                              single.Detail, IsHistory: true, StartTime: single.Start, EndTime: single.End));
                                }
                            }
                        }
                    }
                }
            }
        }

        /// <summary>Stable row identities for a TS container's project and target nodes, so they keep their fold state.</summary>
        private static readonly ConditionalWeakTable<object, Dictionary<string, object>> nightKeys = new();
        private static Dictionary<string, object> NightKeys(object container) => nightKeys.GetValue(container, _ => new Dictionary<string, object>());
        private static object Key(Dictionary<string, object> keys, string name) {
            lock (keys) {
                if (!keys.TryGetValue(name, out var k)) { keys[name] = k = new object(); }
                return k;
            }
        }

        private static string NameOf(ISequenceEntity e) => string.IsNullOrWhiteSpace(e.Name) ? e.GetType().Name : e.Name;

        private static string ContainerName(ISequenceContainer c) {
            bool isTsPlan = TargetSchedulerAdapter.IsPlanContainer(c);
            if (c is IDeepSkyObjectContainer dso && (isTsPlan || string.IsNullOrWhiteSpace(c.Name))) {
                string target = null;
                try { target = dso.Target?.TargetName; } catch { }
                if (!string.IsNullOrWhiteSpace(target)) { return target; }
            }
            return isTsPlan ? "Current plan" : NameOf(c);
        }

        internal static List<T> SafeSnapshot<T>(Func<ICollection<T>> snapshot) {
            try { return snapshot()?.ToList() ?? new List<T>(); } catch { return new List<T>(); }
        }

        /// <summary>Walks Parent links up to the root container (or the topmost container found).</summary>
        public static ISequenceContainer FindRoot(ISequenceEntity entity) {
            ISequenceContainer top = entity as ISequenceContainer;
            var current = ParentOf(entity);
            for (int i = 0; current != null && i <= MaxDepth; i++) {
                top = current;
                if (current is ISequenceRootContainer) { break; }
                current = ParentOf(current);
            }
            return top;
        }

        private static ISequenceContainer ParentOf(object entity) {
            try { return (entity as IDroppable)?.Parent; } catch { return null; }
        }
    }

    /// <summary>
    /// Target Scheduler support, read by property name so the plugin keeps no compile-time reference to TS
    /// (verified against TS 5.11). Any mismatch just means the extra rows don't appear.
    /// </summary>
    internal static class TargetSchedulerAdapter {
        private static readonly (string Property, string Label)[] EventContainerProperties = {
            ("BeforeWaitContainer", "Before Wait"),
            ("AfterWaitContainer", "After Wait"),
            ("BeforeTargetContainer", "Before New Target"),
            ("AfterEachExposureContainer", "After Each Exposure"),
            ("AfterTargetContainer", "After Each Target"),
            ("AfterTargetCompleteContainer", "After Target Complete"),
            ("AfterAllTargetsContainer", "After All Targets"),
        };

        public sealed record ProgressRow(object Key, string Group, string Item, string Filter, DateTime? Start, DateTime? End, bool Complete);

        /// <summary>The per-target plan Target Scheduler builds and runs.</summary>
        public static bool IsPlanContainer(object c) => c?.GetType().Name == "PlanContainer";

        /// <summary>TS's internal progress-log steps inside a plan: not imaging work, so not shown.</summary>
        public static bool IsBookkeeping(object item) => item?.GetType().Name == "PlanSchedulerProgress";

        public static bool IsSchedulerContainer(object c) => c?.GetType().Name is "TargetSchedulerContainer" or "TargetSchedulerSyncContainer";

        public static IEnumerable<(ISequenceContainer Container, string Label)> EventContainers(object container) {
            if (!IsSchedulerContainer(container)) { yield break; }
            foreach (var (property, label) in EventContainerProperties) {
                if (EntityDetail.Get(container, property) is ISequenceContainer c) { yield return (c, label); }
            }
        }

        /// <summary>TS's live progress list itself (an observable collection), to watch for new rows.</summary>
        public static object ProgressList(object container) =>
            IsSchedulerContainer(container) ? EntityDetail.Get(EntityDetail.Get(container, "SchedulerProgress"), "ProgressItemList") : null;

        public static IReadOnlyList<ProgressRow> Progress(object container) {
            if (!IsSchedulerContainer(container)) { return Array.Empty<ProgressRow>(); }
            try {
                if (EntityDetail.Get(EntityDetail.Get(container, "SchedulerProgress"), "ProgressItemList") is not System.Collections.IEnumerable list) {
                    return Array.Empty<ProgressRow>();
                }
                var rows = new List<ProgressRow>();
                foreach (var r in list.Cast<object>().ToList()) {
                    if (r == null) { continue; }
                    rows.Add(new ProgressRow(r,
                        EntityDetail.Get(r, "Group") as string,
                        EntityDetail.Get(r, "ItemName") as string,
                        EntityDetail.Get(r, "FilterName") as string,
                        Time(EntityDetail.Get(r, "StartTime")),
                        Time(EntityDetail.Get(r, "EndTime")),
                        EntityDetail.Get(r, "IsComplete") is true));
                }
                return rows;
            } catch {
                return Array.Empty<ProgressRow>();
            }
        }

        public static string Detail(object container) =>
            IsSchedulerContainer(container) && EntityDetail.Get(container, "ProjectTargetDisplay") is string s && !string.IsNullOrWhiteSpace(s) ? s : null;

        private static DateTime? Time(object value) => value is DateTime t && t != default && t != DateTime.MinValue ? t : null;
    }

    /// <summary>
    /// Short, generic detail text for well-known NINA items, read by property name so no item type is referenced.
    /// Unknown items simply get no detail.
    /// </summary>
    internal static class EntityDetail {
        private static readonly ConcurrentDictionary<(Type, string), PropertyInfo> props = new();

        /// <summary>Smart Exposure and Take Many Exposures look like one instruction in the Advanced Sequencer: fold them by default.</summary>
        public static bool IsCompactContainer(object container) {
            string n = container?.GetType().Name;
            return n is "SmartExposure" or "TakeManyExposures";
        }

        public static string Describe(object entity) {
            try {
                if (entity is ISequenceCondition) { return DescribeCondition(entity); }
                if (entity is ISequenceContainer container) {
                    if (IsCompactContainer(container)) { return DescribeCompact(container); }
                    return TargetSchedulerAdapter.IsPlanContainer(container) ? "current plan" : TargetSchedulerAdapter.Detail(container);
                }
                return DescribeInstruction(entity);
            } catch {
                return null;
            }
        }

        private static string DescribeCondition(object c) {
            if (Get(c, "Iterations") is int total && Get(c, "CompletedIterations") is int done) {
                return $"{done} / {total}";
            }
            if (Get(c, "RemainingTime") is TimeSpan left && left > TimeSpan.Zero) {
                return $"{FormatSpan(left)} left";
            }
            return null;
        }

        private static string DescribeInstruction(object item) {
            var parts = new List<string>();
            string filter = FilterName(item);
            if (filter != null) { parts.Add(filter); }
            if (Get(item, "ExposureTime") is double exp && exp > 0) { parts.Add(FormatExposure(exp)); }
            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }

        /// <summary>"Ha · 300s · 12 / 40" from the container's Switch Filter, Take Exposure and loop condition.</summary>
        private static string DescribeCompact(ISequenceContainer container) {
            var items = SequenceTreeBuilder.SafeSnapshot(container.GetItemsSnapshot);
            var parts = new List<string>();
            string filter = items.Select(FilterName).FirstOrDefault(f => f != null);
            if (filter != null) { parts.Add(filter); }
            var exposure = items.Select(i => Get(i, "ExposureTime")).OfType<double>().FirstOrDefault();
            if (exposure > 0) { parts.Add(FormatExposure(exposure)); }
            if (container is IConditionable conditionable) {
                string loop = SequenceTreeBuilder.SafeSnapshot(conditionable.GetConditionsSnapshot).Select(DescribeCondition).FirstOrDefault(s => s != null);
                if (loop != null) { parts.Add(loop); }
            }
            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }

        private static string FilterName(object item) {
            var filter = Get(item, "Filter");
            if (filter == null || filter is string) { return filter as string; }
            return Get(filter, "Name") as string;
        }

        internal static string FormatExposure(double seconds) =>
            seconds.ToString(seconds % 1 == 0 ? "0" : "0.##", CultureInfo.CurrentCulture) + "s";

        /// <summary>"45s", "4m 05s" (seconds only while short), "36m", "2h 05m".</summary>
        internal static string FormatSpan(TimeSpan t) {
            if (t < TimeSpan.Zero) { t = TimeSpan.Zero; }
            if (t.TotalHours >= 1) { return $"{(int)t.TotalHours}h {t.Minutes:00}m"; }
            if (t.TotalMinutes >= 10) { return $"{(int)t.TotalMinutes}m"; }
            if (t.TotalMinutes >= 1) { return $"{(int)t.TotalMinutes}m {t.Seconds:00}s"; }
            return $"{t.Seconds}s";
        }

        internal static object Get(object o, string name) {
            if (o == null) { return null; }
            var pi = props.GetOrAdd((o.GetType(), name), key => {
                try { return key.Item1.GetProperty(key.Item2, BindingFlags.Public | BindingFlags.Instance); } catch { return null; }
            });
            if (pi == null || pi.GetIndexParameters().Length > 0) { return null; }
            try { return pi.GetValue(o); } catch { return null; }
        }
    }
}
