using NINA.Core.Enum;
using NINA.Sequencer.Container;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Nina.Plugin.TargetStatus.Sequence {

    /// <summary>
    /// The rows of a sequence (sub)tree as a flat list, plus a summary.
    /// Each rebuild's snapshot is merged into the existing rows (matched by entity reference), so rows keep their
    /// fold state and timings and the UI only re-renders what changed. UI thread only.
    /// </summary>
    public sealed class SequenceTracker : INotifyPropertyChanged {
        private readonly Dictionary<object, SequenceNodeVM> byEntity = new(ReferenceEqualityComparer.Instance);
        private SequenceNodeVM current;
        private SequenceNodeVM highlighted;
        private bool wasRunning;
        private DateTime? runStartedAt;
        private DateTime? runEndedAt;

        public ObservableCollection<SequenceNodeVM> Nodes { get; } = new();

        /// <summary>Fold a container away when it finishes.</summary>
        public bool CollapseFinished { get; set; }

        /// <summary>Scroll the running item into view whenever it changes.</summary>
        public bool FollowRunning { get; set; } = true;

        /// <summary>
        /// Show a running row's elapsed time ("21:01 · 4m 05s"). Only meaningful when something re-applies the rows on a
        /// clock; the Target Scheduler block updates on changes only, so it shows "since 21:01" instead.
        /// </summary>
        public bool ShowElapsed { get; set; } = true;

        #region Summary (bindable)

        private SequenceEntityStatus ownerStatus = SequenceEntityStatus.CREATED;
        /// <summary>Status of the container these rows belong to, as displayed (no spinner unless the sequence runs).</summary>
        public SequenceEntityStatus OwnerStatus { get => ownerStatus; set => Set(ref ownerStatus, value); }

        private bool hasSequence;
        public bool HasSequence { get => hasSequence; private set => Set(ref hasSequence, value); }

        private string title = "No sequence";
        public string Title { get => title; private set => Set(ref title, value); }

        /// <summary>Drives the pill colour: Running, Complete, Failed, Ended, Idle or None.</summary>
        private string statusKind = "None";
        public string StatusKind { get => statusKind; private set => Set(ref statusKind, value); }

        private string statusLabel = "No sequence";
        public string StatusLabel { get => statusLabel; private set => Set(ref statusLabel, value); }

        private string statusDetail;
        public string StatusDetail { get => statusDetail; private set => Set(ref statusDetail, value); }

        private string currentText;
        /// <summary>"M 31 › Take Exposure · Ha · 300s" while running.</summary>
        public string CurrentText { get => currentText; private set { if (Set(ref currentText, value)) { OnChanged(nameof(HasCurrent)); } } }
        public bool HasCurrent => !string.IsNullOrEmpty(currentText);

        private double progressPercent;
        public double ProgressPercent { get => progressPercent; private set => Set(ref progressPercent, value); }

        private string progressText;
        public string ProgressText { get => progressText; private set => Set(ref progressText, value); }

        private int totalInstructions;
        public int TotalInstructions { get => totalInstructions; private set => Set(ref totalInstructions, value); }

        private int finishedInstructions;
        public int FinishedInstructions { get => finishedInstructions; private set => Set(ref finishedInstructions, value); }

        private int failedInstructions;
        public int FailedInstructions { get => failedInstructions; private set => Set(ref failedInstructions, value); }

        private int skippedInstructions;
        public int SkippedInstructions { get => skippedInstructions; private set => Set(ref skippedInstructions, value); }

        #endregion

        /// <summary>Optional: the exact start/end from NINA's SequenceStarting / SequenceFinished events.</summary>
        public void MarkStarted(DateTime at) { runStartedAt = at; runEndedAt = null; }
        public void MarkFinished(DateTime at) { runEndedAt = at; }

        /// <summary>Reads the live sequence and updates rows and summary.</summary>
        public IReadOnlyList<NodeSnapshot> Update(ISequenceContainer root, bool running, SequenceTreeBuilder.Options options, DateTime now) {
            if (root == null) {
                Apply(Array.Empty<NodeSnapshot>(), now);
                HasSequence = false;
                Title = "No sequence";
                SetStatus("None", "No sequence", "Open the Advanced Sequencer to load one");
                wasRunning = false;
                return Array.Empty<NodeSnapshot>();
            }
            var snapshot = SequenceTreeBuilder.Build(root, options);
            string name = (root as ISequenceRootContainer)?.SequenceTitle;
            Apply(snapshot, now, running, string.IsNullOrWhiteSpace(name) ? root.Name : name);
            return snapshot;
        }

        /// <summary>Merges a snapshot (pre-order) into the rows. Public for tests and the preview app.</summary>
        public void Apply(IReadOnlyList<NodeSnapshot> snapshot, DateTime now, bool running = false, string sequenceTitle = null) {
            MergeStructure(snapshot);
            for (int i = 0; i < snapshot.Count; i++) {
                UpdateNode(Nodes[i], snapshot[i], now);
            }
            RecomputeVisibility();
            UpdateCurrent();
            UpdateSummary(running, sequenceTitle, now);
        }

        #region Structure

        private void MergeStructure(IReadOnlyList<NodeSnapshot> snapshot) {
            bool same = snapshot.Count == Nodes.Count;
            for (int i = 0; same && i < snapshot.Count; i++) {
                var n = Nodes[i];
                same = ReferenceEquals(n.Entity, snapshot[i].Entity) && n.Depth == snapshot[i].Depth && n.Kind == snapshot[i].Kind;
            }
            if (same) { return; }

            var next = new List<SequenceNodeVM>(snapshot.Count);
            var map = new Dictionary<object, SequenceNodeVM>(ReferenceEqualityComparer.Instance);
            foreach (var s in snapshot) {
                SequenceNodeVM node;
                if (byEntity.TryGetValue(s.Entity, out var existing) && existing.Depth == s.Depth && existing.Kind == s.Kind
                    && !map.ContainsKey(s.Entity)) {
                    node = existing;
                } else {
                    node = new SequenceNodeVM(s.Entity, s.Depth, s.Kind, expanded: !s.StartCollapsed, OnExpandedChanged);
                }
                map.TryAdd(s.Entity, node);
                next.Add(node);
            }

            // Parents and HasChildren from depths (pre-order).
            var stack = new List<SequenceNodeVM>();
            foreach (var node in next) {
                while (stack.Count > 0 && stack[^1].Depth >= node.Depth) { stack.RemoveAt(stack.Count - 1); }
                node.Parent = stack.Count > 0 ? stack[^1] : null;
                node.HasChildren = false;
                if (node.Parent != null) { node.Parent.HasChildren = true; }
                if (node.IsContainer) { stack.Add(node); }
            }

            // Sync the collection with as few changes as possible so unchanged rows keep their visuals.
            var keep = new HashSet<SequenceNodeVM>(next);
            for (int i = Nodes.Count - 1; i >= 0; i--) {
                if (!keep.Contains(Nodes[i])) { Nodes.RemoveAt(i); }
            }
            for (int i = 0; i < next.Count; i++) {
                if (i < Nodes.Count && ReferenceEquals(Nodes[i], next[i])) { continue; }
                int j = IndexOf(next[i], i + 1);
                if (j >= 0) { Nodes.Move(j, i); } else { Nodes.Insert(i, next[i]); }
            }
            while (Nodes.Count > next.Count) { Nodes.RemoveAt(Nodes.Count - 1); }

            byEntity.Clear();
            foreach (var kv in map) { byEntity[kv.Key] = kv.Value; }
            if (current != null && !keep.Contains(current)) { current = null; }
            if (highlighted != null && !keep.Contains(highlighted)) { highlighted = null; }
        }

        private int IndexOf(SequenceNodeVM node, int from) {
            for (int k = from; k < Nodes.Count; k++) {
                if (ReferenceEquals(Nodes[k], node)) { return k; }
            }
            return -1;
        }

        private void UpdateNode(SequenceNodeVM node, NodeSnapshot s, DateTime now) {
            var previous = node.Status;
            bool firstSeen = node.Name == null;
            node.Name = s.Name;
            node.Detail = s.Detail;
            node.Icon = s.Icon;
            node.IsTarget = s.IsTarget;
            node.IsHistory = s.IsHistory;
            node.PlanText = s.PlanText;
            node.SeparatorAbove = s.SeparatorAbove;
            node.Status = s.Status;

            // A Target Scheduler project or target that TS starts imaging unfolds, so its filters show (step groups stay folded).
            if (!firstSeen && s.ExpandWhenRunning && node.IsContainer && previous != SequenceEntityStatus.RUNNING
                && s.Status == SequenceEntityStatus.RUNNING) {
                node.IsExpanded = true;
            }

            if (s.FixedTimeText != null) {
                node.TimeText = s.FixedTimeText; // e.g. a forecast's planned "23:40–02:15"
                return;
            }
            if (s.StartTime != null) {
                // The source knows the real times (Target Scheduler's log): use them instead of what the panel saw.
                node.StartedAt = s.StartTime;
                node.EndedAt = s.EndTime;
                if (!firstSeen && previous == SequenceEntityStatus.RUNNING && s.Status == SequenceEntityStatus.FINISHED
                    && CollapseFinished && node.IsContainer) {
                    node.IsExpanded = false;
                }
                node.TimeText = FormatTimes(node, now);
                return;
            }

            if (!firstSeen && previous != s.Status) {
                if (s.Status == SequenceEntityStatus.RUNNING) {
                    node.StartedAt = now;
                    node.EndedAt = null;
                } else if (previous == SequenceEntityStatus.RUNNING && IsDone(s.Status)) {
                    node.EndedAt = now;
                    if (CollapseFinished && node.IsContainer && s.Status == SequenceEntityStatus.FINISHED) {
                        node.IsExpanded = false;
                    }
                } else if (s.Status == SequenceEntityStatus.CREATED) {
                    node.StartedAt = node.EndedAt = null; // a loop reset it
                }
            } else if (firstSeen && s.Status == SequenceEntityStatus.RUNNING) {
                node.StartedAt = now; // already running when the panel first saw it: "since" is approximate
            }

            node.TimeText = FormatTimes(node, now);
        }

        private string FormatTimes(SequenceNodeVM node, DateTime now) =>
            node.StartedAt is DateTime start
                ? node.Status == SequenceEntityStatus.RUNNING
                    ? ShowElapsed ? $"{start:HH:mm} · {EntityDetail.FormatSpan(now - start)}" : $"since {start:HH:mm}"
                    : node.EndedAt is DateTime end ? $"{start:HH:mm} · {EntityDetail.FormatSpan(end - start)}" : $"{start:HH:mm}"
                : null;

        private static bool IsDone(SequenceEntityStatus s) =>
            s is SequenceEntityStatus.FINISHED or SequenceEntityStatus.FAILED or SequenceEntityStatus.SKIPPED;

        #endregion

        #region Folding, current item, scrolling

        private void OnExpandedChanged(SequenceNodeVM node) {
            RecomputeVisibility();
            UpdateHighlight();
        }

        private void RecomputeVisibility() {
            // Pre-order: a row is visible when no ancestor is collapsed.
            int hiddenBelow = int.MaxValue; // depth of the collapsed ancestor, if any
            foreach (var node in Nodes) {
                if (node.Depth <= hiddenBelow) { hiddenBelow = int.MaxValue; }
                node.IsVisible = hiddenBelow == int.MaxValue;
                if (node.IsVisible && node.IsContainer && !node.IsExpanded) { hiddenBelow = node.Depth; }
            }
        }

        public void SetAllExpanded(bool expanded) {
            foreach (var node in Nodes.Where(n => n.IsContainer)) {
                node.IsExpanded = expanded;
            }
        }

        /// <summary>Scrolls to the running item (or its nearest visible ancestor).</summary>
        public void ScrollToCurrent() {
            var target = VisibleRepresentative(current);
            if (target == null) { return; }
            target.ScrollRequested = false;
            target.ScrollRequested = true;
        }

        private static SequenceNodeVM VisibleRepresentative(SequenceNodeVM node) {
            while (node != null && !node.IsVisible) { node = node.Parent; }
            return node;
        }

        private void UpdateHighlight() {
            var next = VisibleRepresentative(current);
            if (ReferenceEquals(next, highlighted)) { return; }
            if (highlighted != null) { highlighted.IsHighlighted = false; }
            highlighted = next;
            if (highlighted != null) { highlighted.IsHighlighted = true; }
        }

        private void UpdateCurrent() {
            // The innermost running item: the last running instruction/trigger in pre-order, else the last running container.
            // Sequence items win over informational rows (Target Scheduler's log and forecast).
            SequenceNodeVM leaf = null, container = null, infoLeaf = null;
            foreach (var node in Nodes) {
                if (node.Status != SequenceEntityStatus.RUNNING) { continue; }
                if (node.IsHistory) {
                    if (!node.IsContainer) { infoLeaf = node; }
                } else if (node.Kind is SequenceNodeKind.Instruction or SequenceNodeKind.Trigger) {
                    leaf = node;
                } else if (node.IsContainer) {
                    container = node;
                }
            }
            var next = leaf ?? infoLeaf ?? container;
            if (ReferenceEquals(next, current)) { UpdateHighlight(); return; }
            if (current != null) { current.IsCurrent = false; current.ScrollRequested = false; }
            current = next;
            if (current != null) { current.IsCurrent = true; }
            UpdateHighlight();
            if (current != null && FollowRunning) { ScrollToCurrent(); }
        }

        #endregion

        #region Summary

        private void UpdateSummary(bool running, string sequenceTitle, DateTime now) {
            if (sequenceTitle != null) { Title = sequenceTitle; }
            HasSequence = true;

            foreach (var node in Nodes) { node.HasFailedDescendant = false; }
            foreach (var node in Nodes.Where(x => x.Status == SequenceEntityStatus.FAILED)) {
                foreach (var a in Ancestors(node)) { a.HasFailedDescendant = true; }
            }

            int total = 0, finished = 0, failed = 0, skipped = 0, historyTotal = 0, historyDone = 0;
            int disabledBelow = int.MaxValue; // instructions inside a disabled container don't run
            foreach (var node in Nodes) {
                if (node.Depth <= disabledBelow) { disabledBelow = int.MaxValue; }
                if (disabledBelow != int.MaxValue) { continue; }
                if (node.Status == SequenceEntityStatus.DISABLED) {
                    if (node.IsContainer) { disabledBelow = node.Depth; }
                    continue;
                }
                if (node.Kind != SequenceNodeKind.Instruction) { continue; }
                if (node.IsHistory) {
                    historyTotal++;
                    if (node.Status == SequenceEntityStatus.FINISHED) { historyDone++; }
                    continue;
                }
                total++;
                switch (node.Status) {
                    case SequenceEntityStatus.FINISHED: finished++; break;
                    case SequenceEntityStatus.FAILED: failed++; break;
                    case SequenceEntityStatus.SKIPPED: skipped++; break;
                }
            }
            TotalInstructions = total;
            FinishedInstructions = finished;
            FailedInstructions = failed;
            SkippedInstructions = skipped;
            ProgressPercent = total == 0 ? 0 : Math.Min(100, 100.0 * (finished + failed + skipped) / total);
            var parts = new List<string> { total == 0 ? "No instructions" : $"{finished} of {total} instructions done" };
            if (historyTotal > 0) {
                // Target Scheduler plans as it goes, so its log is the only record of the night's work.
                parts.Add($"{historyDone} Target Scheduler steps done");
                if (total == 0) { parts.RemoveAt(0); }
            }
            if (failed > 0) { parts.Add($"{failed} failed"); }
            if (skipped > 0) { parts.Add($"{skipped} skipped"); }
            ProgressText = string.Join(" · ", parts);

            if (current != null) {
                var target = current.IsTarget ? current : Ancestors(current).FirstOrDefault(a => a.IsTarget);
                string what = string.IsNullOrEmpty(current.Detail) ? current.Name : $"{current.Name} · {current.Detail}";
                CurrentText = target != null && !ReferenceEquals(target, current) ? $"{target.Name} › {what}" : what;
            } else {
                CurrentText = null;
            }

            if (running && !wasRunning) { runStartedAt ??= now; runEndedAt = null; }
            if (!running && wasRunning) { runEndedAt ??= now; }
            wasRunning = running;

            if (running) {
                SetStatus("Running", "Running", runStartedAt is DateTime s
                    ? $"started {s:HH:mm} · {EntityDetail.FormatSpan(now - s)} elapsed" : null);
            } else if (runEndedAt is DateTime end) {
                string detail = runStartedAt is DateTime s2
                    ? $"{s2:HH:mm} – {end:HH:mm} · {EntityDetail.FormatSpan(end - s2)}" : $"ended {end:HH:mm}";
                if (failed > 0) {
                    SetStatus("Failed", "Ended with errors", detail);
                } else if (total > 0 && finished + skipped == total) {
                    SetStatus("Complete", "Complete", detail);
                } else {
                    SetStatus("Ended", "Ended", detail);
                }
            } else {
                SetStatus("Idle", "Not running", total > 0 ? "waiting to start" : null);
            }
        }

        private static IEnumerable<SequenceNodeVM> Ancestors(SequenceNodeVM node) {
            for (var p = node.Parent; p != null; p = p.Parent) { yield return p; }
        }

        private void SetStatus(string kind, string label, string detail) {
            StatusKind = kind;
            StatusLabel = label;
            StatusDetail = detail;
        }

        #endregion

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        private bool Set<T>(ref T field, T value, [CallerMemberName] string propertyName = null) {
            if (EqualityComparer<T>.Default.Equals(field, value)) { return false; }
            field = value;
            OnChanged(propertyName);
            return true;
        }
    }
}
