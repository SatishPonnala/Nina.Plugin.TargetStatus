using NINA.Core.Utility;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;
using NINA.Sequencer;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.Container;
using NINA.Sequencer.Interfaces.Mediator;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Trigger;
using Nina.Plugin.TargetStatus.Data;
using Nina.Plugin.TargetStatus.Messaging;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Nina.Plugin.TargetStatus.Sequence {

    /// <summary>One feed per Target Scheduler container shown in NINA's Sequence panel. UI thread only.</summary>
    public static class MiniFeeds {
        private static readonly ConditionalWeakTable<object, TsContainerFeed> feeds = new();
        private static readonly List<WeakReference<TsContainerFeed>> all = new();

        /// <summary>The feed for a container, created (and subscribed to the container's objects) on first use.</summary>
        public static TsContainerFeed For(object container) {
            if (container is not ISequenceContainer c) { return null; }
            if (!feeds.TryGetValue(c, out var feed)) {
                feed = new TsContainerFeed(c);
                feeds.Add(c, feed);
                all.Add(new WeakReference<TsContainerFeed>(feed));
                SequenceMonitor.Instance?.OnFeedCreated(c);
                feed.Invalidate();
            }
            return feed;
        }

        /// <summary>Every feed whose container still exists.</summary>
        public static List<TsContainerFeed> Live() {
            all.RemoveAll(w => !w.TryGetTarget(out _));
            return all.Select(w => w.TryGetTarget(out var f) ? f : null).Where(f => f != null).ToList();
        }
    }

    /// <summary>
    /// The rows of one Target Scheduler container's block, kept up to date by change notifications from TS's own objects
    /// (no polling): TS's progress list and its current row, the container and its event containers with their items,
    /// conditions and triggers. A burst of changes is coalesced into one rebuild. Read-only: it only subscribes and reads.
    /// </summary>
    public sealed class TsContainerFeed {
        private static readonly TimeSpan Coalesce = TimeSpan.FromMilliseconds(200);

        private readonly ISequenceContainer container;
        private readonly Dispatcher dispatcher;
        private readonly DispatcherTimer debounce;
        private readonly HashSet<INotifyPropertyChanged> watchedObjects = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<INotifyCollectionChanged> watchedLists = new(ReferenceEqualityComparer.Instance);

        public TsContainerFeed(ISequenceContainer container) {
            this.container = container;
            dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            debounce = new DispatcherTimer(Coalesce, DispatcherPriority.Background, (_, _) => RebuildNow(), dispatcher);
            debounce.Stop();
        }

        /// <summary>Bound by the "_Mini" template.</summary>
        public SequenceTracker Tracker { get; } = new() { FollowRunning = false, ShowElapsed = false };

        /// <summary>A rebuild is scheduled (tests).</summary>
        internal bool IsRebuildPending => debounce.IsEnabled;

        /// <summary>Something changed: rebuild shortly. Any thread.</summary>
        public void Invalidate() {
            if (dispatcher.CheckAccess()) {
                if (!debounce.IsEnabled) { debounce.Start(); }
            } else {
                dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Invalidate));
            }
        }

        /// <summary>Reads the container (read-only), updates the rows, and re-targets the subscriptions. UI thread.</summary>
        internal void RebuildNow() {
            debounce.Stop();
            try {
                var monitor = SequenceMonitor.Instance;
                bool running = monitor?.IsSequenceRunning() ?? false;
                var options = monitor?.CurrentOptions(running) ?? new SequenceTreeBuilder.Options(Active: running);
                Tracker.CollapseFinished = monitor?.CollapseFinished ?? false;
                Tracker.OwnerStatus = SequenceTreeBuilder.Displayed(container.Status, running);

                var rows = SequenceTreeBuilder.Build(container, options);
                Tracker.Apply(running ? rows : SequenceTreeBuilder.WithoutRunning(rows), DateTime.Now, running);
                Watch(rows);
            } catch (Exception ex) {
                Logger.Debug($"TargetStatus: Target Scheduler block update failed: {ex.Message}");
            }
        }

        #region Subscriptions

        private void Watch(IReadOnlyList<NodeSnapshot> rows) {
            var objects = new HashSet<INotifyPropertyChanged>(ReferenceEqualityComparer.Instance);
            var lists = new HashSet<INotifyCollectionChanged>(ReferenceEqualityComparer.Instance);

            void AddContainer(ISequenceContainer c) {
                if (c is INotifyPropertyChanged p) { objects.Add(p); }
                if (c.Items is INotifyCollectionChanged items) { lists.Add(items); }
                if (c is IConditionable { Conditions: INotifyCollectionChanged conditions }) { lists.Add(conditions); }
                if (c is ITriggerable { Triggers: INotifyCollectionChanged triggers }) { lists.Add(triggers); }
            }

            AddContainer(container);
            foreach (var (eventContainer, _) in TargetSchedulerAdapter.EventContainers(container)) { AddContainer(eventContainer); }

            // TS adds a row per step; the unfinished row is the one TS will mark finished.
            if (TargetSchedulerAdapter.ProgressList(container) is INotifyCollectionChanged log) { lists.Add(log); }
            foreach (var r in TargetSchedulerAdapter.Progress(container)) {
                if (!r.Complete && r.Key is INotifyPropertyChanged row) { objects.Add(row); }
            }

            // Everything shown that is a NINA item, condition or trigger (status, iterations, ...).
            foreach (var s in rows) {
                if (s.Entity is ISequenceContainer c) { AddContainer(c); } else if (s.Entity is ISequenceEntity and INotifyPropertyChanged p) { objects.Add(p); }
            }

            foreach (var o in watchedObjects.Where(o => !objects.Contains(o)).ToList()) { o.PropertyChanged -= OnObjectChanged; watchedObjects.Remove(o); }
            foreach (var o in objects.Where(o => !watchedObjects.Contains(o))) { o.PropertyChanged += OnObjectChanged; watchedObjects.Add(o); }
            foreach (var l in watchedLists.Where(l => !lists.Contains(l)).ToList()) { l.CollectionChanged -= OnListChanged; watchedLists.Remove(l); }
            foreach (var l in lists.Where(l => !watchedLists.Contains(l))) { l.CollectionChanged += OnListChanged; watchedLists.Add(l); }
        }

        private void OnObjectChanged(object sender, PropertyChangedEventArgs e) => Invalidate();
        private void OnListChanged(object sender, NotifyCollectionChangedEventArgs e) => Invalidate();

        /// <summary>Drops every subscription (plugin teardown).</summary>
        public void Detach() {
            void Run() {
                debounce.Stop();
                foreach (var o in watchedObjects) { o.PropertyChanged -= OnObjectChanged; }
                foreach (var l in watchedLists) { l.CollectionChanged -= OnListChanged; }
                watchedObjects.Clear();
                watchedLists.Clear();
            }
            if (dispatcher.CheckAccess()) { Run(); } else { dispatcher.BeginInvoke(new Action(Run)); } // never block NINA's shutdown
        }

        internal int WatchCount => watchedObjects.Count + watchedLists.Count;

        #endregion
    }

    /// <summary>
    /// What the Target Scheduler blocks share: the sequence's running state (NINA's sequence events), Target Scheduler's
    /// preview of the night (fetched on events, never on a timer), and the display settings. Each change tells the feeds
    /// to rebuild. Never changes the sequence.
    /// </summary>
    public sealed class SequenceMonitor : IDisposable {
        /// <summary>Automatic forecasts at most this often: each one is a full planner run in TS and touches its in-memory dither and rotation state.</summary>
        private static readonly TimeSpan ForecastMinInterval = TimeSpan.FromMinutes(5);

        private readonly IProfileService profileService;
        private readonly ISequenceMediator sequenceMediator;
        private readonly TargetStatusSettings settings;
        private readonly TsMessageListener listener;
        private readonly TsDatabase database = new();
        private bool eventsHooked;

        public static SequenceMonitor Instance { get; private set; }

        /// <summary>"Refresh plan" in the Target Scheduler block: ask TS for a fresh preview of the night now.</summary>
        public static ICommand RefreshPlanCommand { get; } = new SimpleCommand(() => Instance?.RequestForecast("manual", force: true));

        public SequenceMonitor(IProfileService profileService, ISequenceMediator sequenceMediator, IMessageBroker messageBroker, TargetStatusSettings settings) {
            this.profileService = profileService;
            this.sequenceMediator = sequenceMediator;
            this.settings = settings;
            settings.PropertyChanged += OnSettingsChanged;

            try {
                listener = new TsMessageListener(messageBroker);
                listener.EventReceived += OnTsEvent;
            } catch (Exception ex) { Logger.Error($"TargetStatus: could not subscribe to Target Scheduler messages: {ex}"); }
            try { profileService.ProfileChanged += OnProfileChanged; } catch (Exception ex) { Logger.Error($"TargetStatus: could not hook profile changed: {ex}"); }

            TryHookSequenceEvents();
            Instance = this;
        }

        #region What the feeds read

        internal bool IsSequenceRunning() {
            try { return sequenceMediator.IsAdvancedSequenceRunning(); } catch { return false; }
        }

        internal bool CollapseFinished => settings.SeqCollapseFinished;

        internal SequenceTreeBuilder.Options CurrentOptions(bool running) {
            TryHookSequenceEvents();
            IReadOnlyCollection<ISequenceItem> runningItems = null;
            try { runningItems = sequenceMediator.GetAdvancedSequencerCurrentRunningItems()?.ToList(); } catch { }
            return new SequenceTreeBuilder.Options(IncludeConditionsAndTriggers: settings.SeqShowConditions,
                IncludeDisabled: !settings.SeqHideDisabled, RunningItems: runningItems, Forecast: forecast, Active: running);
        }

        /// <summary>A Target Scheduler block appeared: get the night's plan the first time.</summary>
        internal void OnFeedCreated(ISequenceContainer container) {
            TryHookSequenceEvents();
            if (forecastLastAttempt == null && TargetSchedulerAdapter.IsSchedulerContainer(container)) {
                RequestForecast("sequence loaded", force: false);
            }
        }

        private static void InvalidateAll() {
            OnUiThread(() => { foreach (var feed in MiniFeeds.Live()) { feed.Invalidate(); } });
        }

        #endregion

        #region Target Scheduler night forecast

        private TsForecast forecast = TsForecast.Empty("waiting for Target Scheduler");  // UI thread only

        /// <summary>The night's plan as last fetched from Target Scheduler (UI thread). The session chart draws what is still to come from it.</summary>
        internal TsForecast Forecast => forecast;

        /// <summary>Raised on the UI thread when <see cref="Forecast"/> is replaced.</summary>
        internal event EventHandler ForecastChanged;

        private void SetForecast(TsForecast next) {
            forecast = next;
            try { ForecastChanged?.Invoke(this, EventArgs.Empty); } catch (Exception ex) { Logger.Warning($"TargetStatus: forecast listener failed: {ex.Message}"); }
        }
        private DateTime? forecastLastAttempt;                                          // UI thread only
        private int forecastBusy;

        /// <summary>
        /// Gets the whole night's plan from Target Scheduler's own preview (its local API). Requests come only from: the
        /// sequence starting, the first TS block appearing, TS switching to a new target (at most once per
        /// <see cref="ForecastMinInterval"/>), and the Refresh plan button. UI thread.
        /// </summary>
        private void RequestForecast(string reason, bool force) {
            var now = DateTime.Now;
            if (!force && forecastLastAttempt is DateTime last && now - last < ForecastMinInterval) { return; }
            if (Interlocked.Exchange(ref forecastBusy, 1) == 1) { return; }
            forecastLastAttempt = now;
            string profileId = profileService.ActiveProfile?.Id.ToString();
            forecast = forecast.WithMessage(forecast.Entries.Count > 0 ? null : "asking Target Scheduler...");
            InvalidateAll();
            _ = Task.Run(async () => {
                TsForecast next;
                try {
                    var api = database.LoadApiSettings(profileId);
                    if (api == null || !api.Enabled || api.Port <= 0) {
                        next = forecast.WithMessage("turn on Target Scheduler's API to see the plan (TS profile preferences → API Preferences)");
                    } else {
                        var entries = await TsPreviewClient.FetchAsync(api.Port, profileId, DateTime.Now, CancellationToken.None);
                        next = forecast.Merge(entries, DateTime.Now);
                        Logger.Info($"TargetStatus: night forecast from Target Scheduler ({reason}): {entries.Count} entries");
                    }
                } catch (Exception ex) {
                    Logger.Warning($"TargetStatus: Target Scheduler preview failed: {ex.Message}");
                    next = forecast.WithMessage($"Target Scheduler preview unavailable: {ex.Message}");
                } finally {
                    Interlocked.Exchange(ref forecastBusy, 0);
                }
                OnUiThread(() => { SetForecast(next); InvalidateAll(); });
            });
        }

        private void OnTsEvent(object sender, TsEvent e) {
            if (e.Kind == TsEventKind.TargetStart && e.IsNewTarget) {
                OnUiThread(() => RequestForecast("new target", force: false));
            }
            InvalidateAll();
        }

        private void OnProfileChanged(object sender, EventArgs e) {
            OnUiThread(() => {
                SetForecast(TsForecast.Empty("waiting for Target Scheduler"));
                forecastLastAttempt = null;
                InvalidateAll();
            });
        }

        #endregion

        /// <summary>
        /// NINA builds plugins before the sequencer registers with the mediator, and until then subscribing throws.
        /// So this is retried whenever a block appears or rebuilds, until it works.
        /// </summary>
        private void TryHookSequenceEvents() {
            if (eventsHooked) { return; }
            try {
                sequenceMediator.SequenceStarting += OnSequenceStarting;
                try {
                    sequenceMediator.SequenceFinished += OnSequenceFinished;
                } catch {
                    sequenceMediator.SequenceStarting -= OnSequenceStarting;
                    throw;
                }
                eventsHooked = true;
            } catch {
                // not ready yet
            }
        }

        private Task OnSequenceStarting(object sender, EventArgs e) {
            OnUiThread(() => RequestForecast("sequence start", force: false));
            InvalidateAll();
            return Task.CompletedTask;
        }

        private Task OnSequenceFinished(object sender, EventArgs e) {
            InvalidateAll();
            return Task.CompletedTask;
        }

        private void OnSettingsChanged(object sender, PropertyChangedEventArgs e) => InvalidateAll();

        private static void OnUiThread(Action action) {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) { return; }
            dispatcher.InvokeAsync(() => {
                try { action(); } catch (Exception ex) { Logger.Error($"TargetStatus: UI update failed: {ex}"); }
            });
        }

        public void Dispose() {
            Try(() => settings.PropertyChanged -= OnSettingsChanged);
            Try(() => { if (listener != null) { listener.EventReceived -= OnTsEvent; listener.Dispose(); } });
            Try(() => profileService.ProfileChanged -= OnProfileChanged);
            if (eventsHooked) {
                Try(() => sequenceMediator.SequenceStarting -= OnSequenceStarting);
                Try(() => sequenceMediator.SequenceFinished -= OnSequenceFinished);
            }
            Try(() => { foreach (var feed in MiniFeeds.Live()) { feed.Detach(); } });
            if (ReferenceEquals(Instance, this)) { Instance = null; }

            static void Try(Action a) {
                try { a(); } catch (Exception ex) { Logger.Warning($"TargetStatus: dispose step failed: {ex.Message}"); }
            }
        }
    }

    /// <summary>Minimal ICommand.</summary>
    public sealed class SimpleCommand : ICommand {
        private readonly Action execute;
        public SimpleCommand(Action execute) { this.execute = execute; }
        public bool CanExecute(object parameter) => true;
        public void Execute(object parameter) => execute();
        public event EventHandler CanExecuteChanged { add { } remove { } }
    }
}
