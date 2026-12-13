using NINA.Core.Enum;
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace Nina.Plugin.TargetStatus.Sequence {

    public enum SequenceNodeKind { Container, Instruction, Condition, Trigger }

    /// <summary>
    /// One entity of the advanced sequence as read on one rebuild. IsHistory marks rows from Target Scheduler's log of the
    /// night (not sequence items): they carry their own StartTime/EndTime and aren't counted as instructions. Entity is the live NINA object and is used only
    /// as an identity key (compared by reference), so a row keeps its expanded state and timings across rebuilds.
    /// </summary>
    public sealed record NodeSnapshot(
        object Entity,
        int Depth,
        SequenceNodeKind Kind,
        string Name,
        SequenceEntityStatus Status,
        Geometry Icon = null,
        string Detail = null,
        bool IsTarget = false,
        bool StartCollapsed = false,
        bool IsHistory = false,
        DateTime? StartTime = null,
        DateTime? EndTime = null,
        string FixedTimeText = null,
        string PlanText = null,
        bool SeparatorAbove = false,
        bool ExpandWhenRunning = false);

    /// <summary>One row of the Sequence Status tree. Lives as long as its entity stays in the sequence.</summary>
    public sealed class SequenceNodeVM : INotifyPropertyChanged {
        private readonly Action<SequenceNodeVM> expandedChanged;

        internal SequenceNodeVM(object entity, int depth, SequenceNodeKind kind, bool expanded, Action<SequenceNodeVM> expandedChanged) {
            Entity = entity;
            Depth = depth;
            Kind = kind;
            isExpanded = expanded;
            this.expandedChanged = expandedChanged;
        }

        internal object Entity { get; }
        internal SequenceNodeVM Parent { get; set; }

        public int Depth { get; }
        public SequenceNodeKind Kind { get; }
        public bool IsContainer => Kind == SequenceNodeKind.Container;
        public bool IsConditionOrTrigger => Kind is SequenceNodeKind.Condition or SequenceNodeKind.Trigger;

        /// <summary>A deep-sky-object (target) container.</summary>
        /// <summary>A row from Target Scheduler's log of the night rather than a sequence item.</summary>
        public bool IsHistory { get; internal set; }

        private bool isTarget;
        public bool IsTarget { get => isTarget; internal set => Set(ref isTarget, value); }

        private string name;
        public string Name { get => name; internal set => Set(ref name, value); }

        private string detail;
        public string Detail { get => detail; internal set => Set(ref detail, value); }

        private Geometry icon;
        public Geometry Icon { get => icon; internal set { if (Set(ref icon, value)) { OnChanged(nameof(HasIcon)); } } }
        public bool HasIcon => icon != null;

        private SequenceEntityStatus status;
        public SequenceEntityStatus Status {
            get => status;
            internal set {
                if (Set(ref status, value)) {
                    OnChanged(nameof(StatusText));
                }
            }
        }

        public string StatusText => status switch {
            SequenceEntityStatus.RUNNING => "Running",
            SequenceEntityStatus.FINISHED => "Finished",
            SequenceEntityStatus.FAILED => "Failed",
            SequenceEntityStatus.SKIPPED => "Skipped",
            SequenceEntityStatus.DISABLED => "Disabled",
            _ => "Not started",
        };

        private bool hasChildren;
        public bool HasChildren { get => hasChildren; internal set => Set(ref hasChildren, value); }

        private bool isExpanded;
        /// <summary>The panel's own fold state; it never changes the Advanced Sequencer's.</summary>
        public bool IsExpanded {
            get => isExpanded;
            set { if (Set(ref isExpanded, value)) { expandedChanged?.Invoke(this); } }
        }

        private bool isVisible = true;
        /// <summary>False while an ancestor is collapsed.</summary>
        public bool IsVisible { get => isVisible; internal set => Set(ref isVisible, value); }

        private bool isCurrent;
        /// <summary>The innermost running item: highlighted, and what "follow" scrolls to.</summary>
        public bool IsCurrent { get => isCurrent; internal set => Set(ref isCurrent, value); }

        private bool hasFailedDescendant;
        /// <summary>Something inside this container failed: shown on the row while it is folded, so a failure is never hidden.</summary>
        public bool HasFailedDescendant { get => hasFailedDescendant; internal set => Set(ref hasFailedDescendant, value); }

        private bool isHighlighted;
        /// <summary>The row that stands for the running item: the item itself, or its nearest visible ancestor when folded away.</summary>
        public bool IsHighlighted { get => isHighlighted; internal set => Set(ref isHighlighted, value); }

        private bool scrollRequested;
        /// <summary>Set to true to ask the view to bring this row into view (the view behaviour reacts to the rising edge).</summary>
        public bool ScrollRequested { get => scrollRequested; internal set => Set(ref scrollRequested, value); }

        /// <summary>When the panel first saw this entity running, during the current run of it.</summary>
        internal DateTime? StartedAt { get; set; }
        /// <summary>When the panel saw it end (finished, failed or skipped).</summary>
        internal DateTime? EndedAt { get; set; }

        private string planText;
        /// <summary>What Target Scheduler planned ("plan 17:04–19:53", "plan 15"), shown apart from what actually happened.</summary>
        public string PlanText { get => planText; internal set { if (Set(ref planText, value)) { OnChanged(nameof(HasPlanText)); } } }
        public bool HasPlanText => !string.IsNullOrEmpty(planText);

        private bool separatorAbove;
        /// <summary>Draw a separator line above this row (between Target Scheduler projects and targets).</summary>
        public bool SeparatorAbove { get => separatorAbove; internal set => Set(ref separatorAbove, value); }

        private string timeText;
        /// <summary>"since 21:04" while running; "21:04 · 33m" when done.</summary>
        public string TimeText { get => timeText; internal set => Set(ref timeText, value); }

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        private bool Set<T>(ref T field, T value, [CallerMemberName] string propertyName = null) {
            if (Equals(field, value)) { return false; }
            field = value;
            OnChanged(propertyName);
            return true;
        }
    }
}
