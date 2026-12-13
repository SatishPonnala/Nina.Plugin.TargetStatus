using NINA.Astrometry;
using NINA.Core.Enum;
using NINA.Core.Model;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.Container;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Trigger;
using Nina.Plugin.TargetStatus.Dockables;
using Nina.Plugin.TargetStatus.Sequence;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;

namespace Nina.Plugin.TargetStatus.Preview {

    /// <summary>
    /// Sample night for the row template: the "advanced sequence" is built from
    /// real NINA container classes and advanced by buttons instead of NINA's sequencer. The plugin's own
    /// SequenceTreeBuilder and SequenceTracker read it, so rows look as they do in the Target Scheduler block in NINA.
    /// </summary>
    public sealed class SequencePreviewVM : INotifyPropertyChanged {
        private SequenceRootContainer root;
        private IEnumerator<bool> runner;
        private bool running;
        private bool failNext;
        private DateTime clock;
        private readonly DispatcherTimer autoTimer;
        private readonly DispatcherTimer secondTimer;

        public SequencePreviewVM() {
            Settings.PropertyChanged += (_, _) => { ApplySettings(); Refresh(); };
            ExpandAllCommand = new SimpleCommand(() => Tracker.SetAllExpanded(true));
            CollapseAllCommand = new SimpleCommand(() => Tracker.SetAllExpanded(false));
            ShowCurrentCommand = new SimpleCommand(() => Tracker.ScrollToCurrent());
            autoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            autoTimer.Tick += (_, _) => Step();
            secondTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            secondTimer.Tick += (_, _) => Refresh();
            secondTimer.Start();
            ApplySettings();
            Reset();
        }

        #region Bindable state

        public SequenceTracker Tracker { get; } = new();
        public TargetStatusSettings Settings { get; } = TargetStatusSettings.InMemory();
        public ICommand ExpandAllCommand { get; }
        public ICommand CollapseAllCommand { get; }
        public ICommand ShowCurrentCommand { get; }

        private bool settingsVisible;
        public bool SettingsVisible { get => settingsVisible; set => Set(ref settingsVisible, value); }

        private string errorText;
        public string ErrorText { get => errorText; private set { Set(ref errorText, value); OnChanged(nameof(HasError)); } }
        public bool HasError => !string.IsNullOrEmpty(errorText);

        private bool autoRun;
        public bool AutoRun {
            get => autoRun;
            set { if (Set(ref autoRun, value)) { autoTimer.IsEnabled = value; } }
        }

        #endregion

        #region Actions

        public void Reset() {
            AutoRun = false;
            root = BuildNight();
            runner = null;
            running = false;
            failNext = false;
            clock = DateTime.Today.AddHours(20).AddMinutes(30);
            // A fresh tracker state: forget the old rows.
            Tracker.Apply(Array.Empty<NodeSnapshot>(), clock);
            Refresh();
        }

        /// <summary>One status change: finish the running instruction and start the next.</summary>
        public void Step() {
            if (runner == null) {
                runner = Run(root).GetEnumerator();
                running = true;
                Tracker.MarkStarted(clock);
            }
            clock = clock.AddMinutes(4);
            if (!runner.MoveNext()) {
                running = false;
                AutoRun = false;
                Tracker.MarkFinished(clock);
            }
            Refresh();
        }

        public void FailNext() => failNext = true;

        public void ToggleError() =>
            ErrorText = HasError ? null : "Sequence unavailable: the Advanced Sequencer could not be read";

        #endregion

        private void ApplySettings() {
            Tracker.CollapseFinished = Settings.SeqCollapseFinished;
            Tracker.FollowRunning = false;
        }

        private void Refresh() => Tracker.Update(root, running,
            new SequenceTreeBuilder.Options(Settings.SeqShowConditions, !Settings.SeqHideDisabled), clock);

        #region A tiny sequencer for the sample (sets statuses the way NINA does)

        private IEnumerable<bool> Run(ISequenceContainer container) {
            container.Status = SequenceEntityStatus.RUNNING;
            var loop = (container as IConditionable)?.Conditions.OfType<LoopCondition>().FirstOrDefault();
            int iterations = loop?.Iterations ?? 1;
            for (int i = 0; i < iterations; i++) {
                if (i > 0) { ResetChildren(container); }
                foreach (var item in container.Items.ToList()) {
                    if (item.Status == SequenceEntityStatus.DISABLED) { continue; }
                    if (item is ISequenceContainer child) {
                        foreach (var s in Run(child)) { yield return s; }
                    } else {
                        item.Status = SequenceEntityStatus.RUNNING;
                        yield return true;
                        item.Status = failNext ? SequenceEntityStatus.FAILED : SequenceEntityStatus.FINISHED;
                        failNext = false;
                    }
                }
                if (loop != null) { loop.CompletedIterations++; }
            }
            container.Status = SequenceEntityStatus.FINISHED;
        }

        private static void ResetChildren(ISequenceContainer container) {
            foreach (var item in container.Items) {
                if (item.Status != SequenceEntityStatus.DISABLED) { item.Status = SequenceEntityStatus.CREATED; }
                if (item is ISequenceContainer c) { ResetChildren(c); }
            }
        }

        private static SequenceRootContainer BuildNight() {
            var root = new SequenceRootContainer { SequenceTitle = "Wizard + Elephant's Trunk (SHO)" };
            root.Add(Area("Start", I("Cool Camera"), I("Unpark Scope"), I("Wait for Time"), Disabled(I("Connect Equipment"))));
            root.Add(Area("Targets",
                Target("NGC 7380 Wizard nebula",
                    new MeridianFlipTrigger(), I("Slew, center and rotate"), I("Run Autofocus"),
                    Smart("Ha", 300, 3), Smart("OIII", 300, 2), Smart("SII", 300, 2)),
                Target("IC 1396 Elephant's Trunk",
                    new MeridianFlipTrigger(), I("Slew, center and rotate"), I("Run Autofocus"),
                    Smart("Ha", 300, 2), Smart("OIII", 600, 2))));
            root.Add(Area("End", I("Warm Camera"), I("Park Scope")));
            return root;
        }

        private static ISequenceItem Disabled(ISequenceItem item) { item.Status = SequenceEntityStatus.DISABLED; return item; }

        // Stand-ins for NINA's item icons (NINA supplies its own GeometryGroups).
        private static readonly System.Windows.Media.GeometryGroup ItemIcon = Icon("M0,2 H16 V14 H0 Z M5,5 V11 L11,8 Z");
        private static readonly System.Windows.Media.GeometryGroup ContainerIcon = Icon("M0,0 H16 V4 H0 Z M0,6 H16 V10 H0 Z M0,12 H16 V16 H0 Z");
        private static readonly System.Windows.Media.GeometryGroup TargetIcon = Icon("M8,0 A8,8 0 1 1 7.99,0 Z M8,4 A4,4 0 1 0 8.01,4 Z");

        private static System.Windows.Media.GeometryGroup Icon(string data) {
            var g = new System.Windows.Media.GeometryGroup { FillRule = System.Windows.Media.FillRule.EvenOdd };
            g.Children.Add(System.Windows.Media.Geometry.Parse(data));
            g.Freeze();
            return g;
        }

        private static Instruction I(string name, double exposure = 0, string filter = null) =>
            new() { Name = name, ExposureTime = exposure, Filter = filter, Icon = ItemIcon };

        private static SequentialContainer Area(string name, params ISequenceItem[] items) {
            var c = new SequentialContainer { Name = name, Icon = ContainerIcon };
            foreach (var i in items.Where(i => i != null)) { c.Add(i); }
            return c;
        }

        private static ISequenceContainer Target(string name, MeridianFlipTrigger trigger, params ISequenceItem[] items) {
            var c = new TargetContainer { Name = name, Icon = TargetIcon };
            c.Add(trigger);
            foreach (var i in items) { c.Add(i); }
            return c;
        }

        private static ISequenceContainer Smart(string filter, double exposure, int count) {
            var c = new SmartExposure { Name = "Smart Exposure", Icon = ItemIcon };
            c.Add(new LoopCondition { Iterations = count });
            c.Add(I("Switch Filter", filter: filter));
            c.Add(I("Take Exposure", exposure));
            c.Add(I("Dither"));
            return c;
        }

        // Same property names NINA's items use, so the plugin's detail reader picks them up.
        private sealed class Instruction : SequenceItem {
            public double ExposureTime { get; set; }
            public string Filter { get; set; }
            public override Task Execute(IProgress<ApplicationStatus> progress, CancellationToken token) => Task.CompletedTask;
            public override object Clone() => new Instruction { Name = Name, ExposureTime = ExposureTime, Filter = Filter };
        }

        /// <summary>Named like NINA's Smart Exposure so the panel folds it into one line, as the Advanced Sequencer does.</summary>
        private sealed class SmartExposure : SequentialContainer { }

        private sealed class TargetContainer : SequentialContainer, IDeepSkyObjectContainer {
            public InputTarget Target { get; set; }
            public NighttimeData NighttimeData => null;
        }

        private sealed class LoopCondition : SequenceCondition {
            public LoopCondition() { Name = "Loop For Iterations"; }
            public int Iterations { get; set; }
            public int CompletedIterations { get; set; }
            public override bool Check(ISequenceItem previousItem, ISequenceItem nextItem) => CompletedIterations < Iterations;
            public override object Clone() => new LoopCondition { Iterations = Iterations };
        }

        private sealed class MeridianFlipTrigger : SequenceTrigger {
            public MeridianFlipTrigger() { Name = "Meridian Flip"; }
            public override Task Execute(ISequenceContainer context, IProgress<ApplicationStatus> progress, CancellationToken token) => Task.CompletedTask;
            public override bool ShouldTrigger(ISequenceItem previousItem, ISequenceItem nextItem) => false;
            public override object Clone() => new MeridianFlipTrigger();
        }

        #endregion

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnChanged([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        private bool Set<T>(ref T field, T value, [CallerMemberName] string name = null) {
            if (EqualityComparer<T>.Default.Equals(field, value)) { return false; }
            field = value;
            OnChanged(name);
            return true;
        }
    }
}
