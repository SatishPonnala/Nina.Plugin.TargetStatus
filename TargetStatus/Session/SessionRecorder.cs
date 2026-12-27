using NINA.Core.Enum;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Equipment.Interfaces.ViewModel;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;
using NINA.Sequencer;
using NINA.Sequencer.Container;
using NINA.Sequencer.Interfaces.Mediator;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Trigger;
using NINA.WPF.Base.Interfaces.Mediator;
using Nina.Plugin.TargetStatus.Data;
using Nina.Plugin.TargetStatus.Messaging;
using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Sequence;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Nina.Plugin.TargetStatus.Session {

    /// <summary>
    /// Records what actually happens during the night, from plugin start to shutdown, whether or not the panel is open:
    /// the running sequence item every couple of seconds, each saved light frame, the safety monitor, Target Scheduler's
    /// messages and its plan. Each night is saved to disk. Read-only towards NINA: it only subscribes and reads.
    /// All state is changed on the UI thread.
    /// </summary>
    public sealed class SessionRecorder : IDisposable {
        private const string Prefix = "TargetStatus: Session:";
        private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan KeepNights = TimeSpan.FromDays(180);

        private readonly IProfileService profileService;
        private readonly ISequenceMediator sequenceMediator;
        private readonly IImageSaveMediator imageSaveMediator;
        private readonly ISafetyMonitorMediator safetyMonitorMediator;
        private readonly IFilterWheelMediator filterWheelMediator;
        private readonly ConditionsMonitor conditions;
        private readonly TsMessageListener listener;
        private readonly SessionStore store;
        private readonly Dispatcher dispatcher;
        private readonly DispatcherTimer sampler;
        private readonly object saveGate = new();

        private PlanMonitor forecastSource;
        private IReadOnlyList<ForecastEntry> takenPlan;
        private DateTime lastSave = DateTime.MinValue;
        private bool dirty;

        // What Target Scheduler last said (UI thread).
        private CurrentTarget tsTarget;
        private DateTime? tsWaitUntil;
        private string tsWaitFor;
        private string lastImageTarget;

        /// <summary>A light frame was being taken and hasn't been saved yet (UI thread).</summary>
        private bool frameUnsaved;

        public static SessionRecorder Instance { get; private set; }

        /// <summary>Tonight's record. UI thread only.</summary>
        public SessionLog Log { get; private set; }

        /// <summary>Why Target Scheduler's plan is missing or out of date; null when it isn't. UI thread only.</summary>
        public string PlanMessage { get; private set; }

        /// <summary>Something the chart shows changed shape: a new activity, frame, unsafe period or plan. UI thread.</summary>
        public event EventHandler Changed;

        public SessionRecorder(IProfileService profileService, ISequenceMediator sequenceMediator, IMessageBroker messageBroker, IImageSaveMediator imageSaveMediator,
                               ISafetyMonitorMediator safetyMonitorMediator, IFilterWheelMediator filterWheelMediator, SessionStore store = null,
                               ConditionsMonitor conditions = null) {
            this.profileService = profileService;
            this.sequenceMediator = sequenceMediator;
            this.imageSaveMediator = imageSaveMediator;
            this.safetyMonitorMediator = safetyMonitorMediator;
            this.filterWheelMediator = filterWheelMediator;
            this.store = store ?? new SessionStore();
            dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

            Log = LoadOrNew(SessionLog.NightOf(DateTime.Now));
            try { this.store.Prune(KeepNights, DateTime.Today); } catch (Exception ex) { Logger.Warning($"{Prefix} could not tidy old nights: {ex.Message}"); }

            try {
                listener = new TsMessageListener(messageBroker);
                listener.EventReceived += OnTsEvent;
            } catch (Exception ex) { Logger.Error($"{Prefix} could not subscribe to Target Scheduler messages: {ex}"); }
            try { imageSaveMediator.ImageSaved += OnImageSaved; } catch (Exception ex) { Logger.Error($"{Prefix} could not hook image saved: {ex}"); }
            try { safetyMonitorMediator.IsSafeChanged += OnIsSafeChanged; } catch (Exception ex) { Logger.Warning($"{Prefix} could not hook the safety monitor: {ex.Message}"); }
            this.conditions = conditions;
            if (conditions != null) { conditions.Reading += OnConditions; }

            sampler = new DispatcherTimer(SampleInterval, DispatcherPriority.Background, (_, _) => Sample(), dispatcher);
            sampler.Start();
            Instance = this;
        }

        /// <summary>Nights with a saved record, and tonight, oldest first.</summary>
        public List<DateTime> Nights() {
            var nights = new List<DateTime>();
            try { nights = store.Nights(); } catch (Exception ex) { Logger.Warning($"{Prefix} could not list saved nights: {ex.Message}"); }
            if (!nights.Contains(Log.Night)) { nights.Add(Log.Night); }
            return nights.OrderBy(n => n).ToList();
        }

        /// <summary>A past night's record from disk; tonight's live record for tonight. Null if there is none.</summary>
        public SessionLog Load(DateTime night) {
            if (night == Log.Night) { return Log; }
            try { return store.Load(night); } catch (Exception ex) { Logger.Warning($"{Prefix} could not read the night of {night:yyyy-MM-dd}: {ex.Message}"); return null; }
        }

        private SessionLog LoadOrNew(DateTime night) {
            SessionLog log = null;
            try {
                log = store.Load(night);
            } catch (Exception ex) {
                // Never overwrite what can't be read: move it aside, keep it for a look, and start afresh.
                string aside = null;
                try { aside = store.SetAside(night); } catch (Exception moveEx) { Logger.Warning($"{Prefix} could not move the unreadable record aside: {moveEx.Message}"); }
                Logger.Warning($"{Prefix} could not read the saved record of {night:yyyy-MM-dd} ({ex.Message}); kept it as {aside ?? "?"} and started afresh");
            }
            log ??= new SessionLog { Night = night };
            log.ProfileName ??= profileService?.ActiveProfile?.Name;
            log.Site ??= ProfileSite.Of(profileService?.ActiveProfile);
            return log;
        }

        /// <summary>The recorded nights with what was done on each, newest first. Reads every file: call it off the UI thread.</summary>
        public List<NightEntry> NightEntries(SessionLog tonight) {
            var list = new List<NightEntry>();
            foreach (var night in Nights().OrderByDescending(n => n)) {
                if (night == tonight.Night) { list.Add(NightEntry.Of(night, tonight, true)); continue; }
                SessionLog log = null;
                try { log = store.Load(night); } catch (Exception ex) { Logger.Warning($"{Prefix} could not read the night of {night:yyyy-MM-dd}: {ex.Message}"); }
                list.Add(NightEntry.Of(night, log, false));
            }
            return list;
        }

        /// <summary>The folder the nights are saved in.</summary>
        public string Folder => store.Folder;

        #region Sampling the sequence

        internal void Sample() {
            try {
                var now = DateTime.Now;
                bool changed = Rollover(now);
                HookForecast();

                bool running = false;
                try { running = sequenceMediator.IsAdvancedSequenceRunning(); } catch { /* sequencer not ready yet */ }
                var sample = running
                    ? ActivityClassifier.Pick(RunningEntities().Select(Describe), new ActivitySample(ActivityKind.Other, "Sequence running"))
                    : new ActivitySample(ActivityKind.Stopped, "Sequence not running");
                if (sample.Kind == ActivityKind.Exposing) {
                    frameUnsaved = true;
                } else if (frameUnsaved && sample.Label == ActivityClassifier.Planning) {
                    // After each frame Target Scheduler does nothing until NINA has measured and saved it.
                    sample = new ActivitySample(ActivityKind.Saving, ActivityClassifier.SavingFrame);
                }
                changed |= Log.Record(now, sample);
                changed |= Log.RecordSafety(now, SafetyState());
                if (Log.Site == null && Log.HasContent) { Log.Site = ProfileSite.Of(profileService?.ActiveProfile); }
                dirty = true;
                if (changed) { RaiseChanged(); }
                if (now - lastSave >= SaveInterval) { Save(); }
            } catch (Exception ex) {
                Logger.Debug($"{Prefix} sample failed: {ex.Message}");
            }
        }

        /// <summary>
        /// The items running now, deepest first: NINA's own list of running items, plus every running instruction and trigger
        /// under the running containers. NINA's list leaves out triggers, which is where autofocus, flips and re-centering run, and it
        /// is empty while only a trigger runs, so the sequence is then found through its targets.
        /// </summary>
        private List<ISequenceEntity> RunningEntities() {
            var found = new List<ISequenceEntity>();
            IReadOnlyCollection<ISequenceItem> items = null;
            try { items = sequenceMediator.GetAdvancedSequencerCurrentRunningItems(); } catch { }
            var roots = new HashSet<ISequenceContainer>(ReferenceEqualityComparer.Instance);
            foreach (var item in (items ?? Array.Empty<ISequenceItem>()).Where(i => i != null)) {
                if (item is not ISequenceContainer) { found.Add(item); }
                AddRoot(item as ISequenceContainer ?? item.Parent);
            }
            if (roots.Count == 0) {
                IList<IDeepSkyObjectContainer> targets = null;
                try { targets = sequenceMediator.GetAllTargetsInAdvancedSequence(); } catch { }
                foreach (var target in Snapshot(targets)) { AddRoot(target); }
            }
            foreach (var root in roots) { Walk(root, found, 0); }
            return found.Distinct(ReferenceEqualityComparer.Instance).Cast<ISequenceEntity>().ToList();

            void AddRoot(ISequenceContainer top) {
                for (int guard = 0; top?.Parent != null && guard < 64; guard++) { top = top.Parent; }
                if (top != null) { roots.Add(top); }
            }
        }

        /// <summary>Adds the running leaves under a container; true if anything under it runs.</summary>
        private static bool Walk(ISequenceContainer container, List<ISequenceEntity> found, int depth) {
            if (depth > 32) { return false; }
            bool any = false;
            if (container is ITriggerable triggerable) {
                foreach (var t in Snapshot(triggerable.Triggers)) {
                    if (t?.Status == SequenceEntityStatus.RUNNING) { found.Add(t); any = true; }
                }
            }
            ICollection<ISequenceItem> children;
            try { children = container.GetItemsSnapshot(); } catch { children = Snapshot(container.Items); }
            foreach (var child in children) {
                if (child?.Status != SequenceEntityStatus.RUNNING) { continue; }
                any = true;
                if (child is ISequenceContainer c) {
                    if (!Walk(c, found, depth + 1)) { found.Add(c); }
                } else {
                    found.Add(child);
                }
            }
            return any;
        }

        private static List<T> Snapshot<T>(IEnumerable<T> list) {
            try { return list?.ToList() ?? new List<T>(); } catch { return new List<T>(); } // changed while copying: next sample
        }

        /// <summary>What a running item is doing, with the exposure's filter, length and target where it is one.</summary>
        private ActivitySample Describe(ISequenceEntity entity) {
            var (kind, label) = ActivityClassifier.Classify(entity.GetType().Name, entity.Name);
            if (kind == ActivityKind.Exposing) {
                string imageType = Property(entity, "ImageType") as string;
                kind = ActivityClassifier.ForImageType(kind, imageType);
                if (kind == ActivityKind.Calibration) {
                    return new ActivitySample(kind, $"{char.ToUpperInvariant(imageType[0])}{imageType[1..].ToLowerInvariant()} frames", CurrentFilter());
                }
                double? seconds = Property(entity, "ExposureTime") is double d && d > 0 ? d : null;
                var (target, project) = TargetOf(entity);
                return new ActivitySample(kind, label, CurrentFilter(), target, project, seconds);
            }
            if (kind == ActivityKind.Waiting && tsWaitUntil is DateTime until && until > DateTime.Now) {
                return new ActivitySample(kind, $"Target Scheduler waiting{(string.IsNullOrEmpty(tsWaitFor) ? "" : $" for {tsWaitFor}")} until {until:HH:mm}");
            }
            // A trigger's own name says why it runs: "Autofocus (AF After Filter Change)".
            if (entity is ISequenceTrigger && !string.IsNullOrWhiteSpace(entity.Name) && entity.Name.Trim() != label) { label = $"{label} ({entity.Name.Trim()})"; }
            return new ActivitySample(kind, label);
        }

        /// <summary>Target Scheduler's current target if it is running; else the target of the enclosing target container, else the last image's.</summary>
        private (string Target, string Project) TargetOf(ISequenceEntity entity) {
            if (tsTarget != null) { return (tsTarget.TargetName, tsTarget.ProjectName); }
            for (var p = (entity as ISequenceItem)?.Parent ?? (entity as ISequenceTrigger)?.Parent; p != null; p = p.Parent) {
                if (p is IDeepSkyObjectContainer dso && !string.IsNullOrWhiteSpace(dso.Target?.TargetName)) { return (dso.Target.TargetName, null); }
            }
            return (lastImageTarget, null);
        }

        private string CurrentFilter() {
            try {
                var info = filterWheelMediator?.GetInfo();
                if (info?.Connected == true && !string.IsNullOrEmpty(info.SelectedFilter?.Name)) { return info.SelectedFilter.Name; }
            } catch { }
            return tsTarget?.FilterName;
        }

        private bool? SafetyState() {
            try {
                var info = safetyMonitorMediator?.GetInfo();
                return info?.Connected == true ? info.IsSafe : null;
            } catch { return null; }
        }

        private static object Property(object o, string name) {
            try { return o.GetType().GetProperty(name)?.GetValue(o); } catch { return null; }
        }

        #endregion

        #region Events

        private void OnImageSaved(object sender, ImageSavedEventArgs e) {
            try {
                var meta = e?.MetaData;
                string type = meta?.Image?.ImageType;
                if (!string.IsNullOrEmpty(type) && !string.Equals(type, "LIGHT", StringComparison.OrdinalIgnoreCase)) { return; } // calibration shows as an activity
                var now = DateTime.Now;
                double seconds = e.Duration > 0 ? e.Duration : meta?.Image?.ExposureTime ?? 0;
                var start = ExposureStart(meta?.Image?.ExposureStart, seconds, now);
                double? rms = meta?.Image?.RecordedRMS is { Total: > 0 } r && r.Scale > 0 ? r.Total * r.Scale : null;
                var record = new ExposureRecord {
                    Start = start, End = start.AddSeconds(seconds), Target = meta?.Target?.Name, Filter = e.Filter ?? meta?.FilterWheel?.Filter,
                    ExposureSeconds = seconds, Hfr = e.StarDetectionAnalysis?.HFR is double h && h > 0 && !double.IsNaN(h) ? Math.Round(h, 3) : null,
                    Stars = e.StarDetectionAnalysis?.DetectedStars is int s && s > 0 ? s : null, RmsArcsec = rms is double x ? Math.Round(x, 3) : null,
                };
                OnUi(() => {
                    Rollover(DateTime.Now);
                    if (tsTarget != null && string.Equals(tsTarget.TargetName, record.Target, StringComparison.Ordinal)) { record.Project = tsTarget.ProjectName; }
                    lastImageTarget = record.Target ?? lastImageTarget;
                    frameUnsaved = false;
                    Log.AddExposure(record);
                    dirty = true;
                    RaiseChanged();
                    Save();
                });
            } catch (Exception ex) {
                Logger.Warning($"{Prefix} could not record a saved image: {ex.Message}");
            }
        }

        /// <summary>
        /// The exposure's start from its metadata, which may be in UTC or local time; checked against "now minus the exposure",
        /// which is used instead when the metadata has nothing sensible.
        /// </summary>
        internal static DateTime ExposureStart(DateTime? metadata, double seconds, DateTime now) {
            var expected = now.AddSeconds(-seconds);
            if (metadata is not DateTime m || m.Year < 2000) { return expected; }
            var candidates = m.Kind switch {
                DateTimeKind.Utc => new[] { m.ToLocalTime() },
                DateTimeKind.Local => new[] { m },
                _ => new[] { m, DateTime.SpecifyKind(m, DateTimeKind.Utc).ToLocalTime() },
            };
            var best = candidates.Select(c => DateTime.SpecifyKind(c, DateTimeKind.Local)).OrderBy(c => Math.Abs((c - expected).TotalSeconds)).First();
            return Math.Abs((best - expected).TotalMinutes) <= 30 && best <= now ? best : expected;
        }

        private void OnIsSafeChanged(object sender, IsSafeEventArgs e) => OnUi(() => {
            if (Log.RecordSafety(DateTime.Now, e.IsSafe)) { RaiseChanged(); }
        });

        /// <summary>Humidity and temperature from the power box or the weather device (on the monitor's thread).</summary>
        private void OnConditions(ConditionsSample sample) => OnUi(() => {
            Rollover(DateTime.Now);
            if (Log.RecordConditions(sample)) {
                dirty = true;
                RaiseChanged();
            }
        });

        private void OnTsEvent(object sender, TsEvent e) => OnUi(() => {
            switch (e.Kind) {
                case TsEventKind.TargetStart:
                    tsTarget = e.Target;
                    tsWaitUntil = null;
                    tsWaitFor = null;
                    break;
                case TsEventKind.WaitStart:
                    tsWaitUntil = e.WaitUntil;
                    tsWaitFor = e.Target?.TargetName;
                    break;
                case TsEventKind.ContainerStopped:
                    tsTarget = null;
                    tsWaitUntil = null;
                    tsWaitFor = null;
                    break;
            }
        });

        /// <summary>Follows Target Scheduler's plan once the plan monitor exists, and lets it look for the sequencer, which NINA makes ready after its plugins.</summary>
        private void HookForecast() {
            if (forecastSource == null && PlanMonitor.Instance is { } monitor) {
                forecastSource = monitor;
                monitor.ForecastChanged += OnForecastChanged;
                OnForecastChanged(monitor, EventArgs.Empty);
            }
            forecastSource?.Poll();
        }

        private void OnForecastChanged(object sender, EventArgs e) {
            try {
                if (forecastSource?.Forecast is not { } forecast) { return; }
                bool changed = PlanMessage != forecast.Message;
                PlanMessage = forecast.Message;
                // TS previews from "now"; in the daytime that is the coming night, which belongs to the next record.
                if (!ReferenceEquals(takenPlan, forecast.Entries)) {
                    takenPlan = forecast.Entries;
                    var visits = SessionLayout.FromForecast(forecast.Entries).Where(v => SessionLog.NightOf(v.Start) == Log.Night).ToList();
                    if (Log.SetPlan(visits, DateTime.Now)) { dirty = changed = true; }
                }
                if (changed) { RaiseChanged(); }
            } catch (Exception ex) {
                Logger.Warning($"{Prefix} could not take Target Scheduler's plan: {ex.Message}");
            }
        }

        #endregion

        /// <summary>At noon the night is over: save it and start the next one.</summary>
        private bool Rollover(DateTime now) {
            var night = SessionLog.NightOf(now);
            if (night == Log.Night) { return false; }
            Save();
            Log = LoadOrNew(night);
            takenPlan = null; // take the plan again, for the new night
            OnForecastChanged(this, EventArgs.Empty);
            RaiseChanged();
            return true;
        }

        private void Save() {
            if (!dirty || !Log.HasContent) { return; }
            dirty = false;
            lastSave = DateTime.Now;
            var night = Log.Night;
            string json;
            try { json = SessionStore.Serialize(Log); } catch (Exception ex) { Logger.Warning($"{Prefix} could not serialize the night: {ex.Message}"); return; }
            Task.Run(() => {
                lock (saveGate) {
                    try { store.Write(night, json); } catch (Exception ex) { Logger.Warning($"{Prefix} could not save the night: {ex.Message}"); }
                }
            });
        }

        private void RaiseChanged() {
            try { Changed?.Invoke(this, EventArgs.Empty); } catch (Exception ex) { Logger.Warning($"{Prefix} listener failed: {ex.Message}"); }
        }

        private void OnUi(Action action) {
            dispatcher.InvokeAsync(() => {
                try { action(); } catch (Exception ex) { Logger.Error($"{Prefix} update failed: {ex}"); }
            });
        }

        public void Dispose() {
            Try(() => sampler.Stop());
            Try(() => { if (listener != null) { listener.EventReceived -= OnTsEvent; listener.Dispose(); } });
            Try(() => imageSaveMediator.ImageSaved -= OnImageSaved);
            Try(() => safetyMonitorMediator.IsSafeChanged -= OnIsSafeChanged);
            Try(() => { if (conditions != null) { conditions.Reading -= OnConditions; } });
            Try(() => { if (forecastSource != null) { forecastSource.ForecastChanged -= OnForecastChanged; } });
            // Last save in place: NINA is closing.
            Try(() => {
                if (Log.HasContent) { lock (saveGate) { store.Write(Log.Night, SessionStore.Serialize(Log)); } }
            });
            if (ReferenceEquals(Instance, this)) { Instance = null; }

            static void Try(Action a) {
                try { a(); } catch (Exception ex) { Logger.Warning($"{Prefix} dispose step failed: {ex.Message}"); }
            }
        }
    }
}
