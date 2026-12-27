using NINA.Core.Utility;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Interfaces.Mediator;
using Nina.Plugin.TargetStatus.Data;
using Nina.Plugin.TargetStatus.Messaging;
using Nina.Plugin.TargetStatus.NightPlanning;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Nina.Plugin.TargetStatus.Sequence {

    /// <summary>
    /// Keeps Target Scheduler's plan of the night (its preview, from its local API) for the Session Timeline. It is fetched
    /// when a sequence with a Target Scheduler container is loaded, when the sequence starts, when TS switches target, and
    /// on demand; never on a timer. Never changes the sequence.
    /// </summary>
    public sealed class PlanMonitor : IDisposable {
        /// <summary>Automatic fetches at most this often: each one is a full planner run in TS and touches its in-memory dither and rotation state.</summary>
        private static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(5);

        private readonly IProfileService profileService;
        private readonly ISequenceMediator sequenceMediator;
        private readonly TsMessageListener listener;
        private readonly TsDatabase database = new();
        private readonly Func<string, Task<List<ForecastEntry>>> fetch;
        private readonly Dispatcher dispatcher;

        // UI thread only.
        private bool eventsHooked;
        private bool fetchedSinceLoad;
        private bool busy;
        private DateTime? lastFetch;

        public static PlanMonitor Instance { get; private set; }

        /// <summary>The timeline's ⟳ button: ask TS for a fresh preview of the night now.</summary>
        public static ICommand RefreshPlanCommand { get; } = new SimpleCommand(() => Instance?.Request("manual", force: true));

        /// <param name="fetch">Gets the preview for a profile id (tests); null: Target Scheduler's API.</param>
        internal PlanMonitor(IProfileService profileService, ISequenceMediator sequenceMediator, IMessageBroker messageBroker,
                             Func<string, Task<List<ForecastEntry>>> fetch = null) {
            this.profileService = profileService;
            this.sequenceMediator = sequenceMediator;
            this.fetch = fetch ?? FetchFromApi;
            dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

            try {
                listener = new TsMessageListener(messageBroker);
                listener.EventReceived += OnTsEvent;
            } catch (Exception ex) { Logger.Error($"TargetStatus: could not subscribe to Target Scheduler messages: {ex}"); }
            try { profileService.ProfileChanged += OnProfileChanged; } catch (Exception ex) { Logger.Error($"TargetStatus: could not hook profile changed: {ex}"); }
            Instance = this;
        }

        /// <summary>The night's plan as last fetched, or why there is none. UI thread.</summary>
        internal TsForecast Forecast { get; private set; } = TsForecast.Empty(null);

        /// <summary>Raised on the UI thread when <see cref="Forecast"/> is replaced.</summary>
        internal event EventHandler ForecastChanged;

        /// <summary>
        /// Called every couple of seconds by the session recorder. NINA builds plugins before the sequencer registers with
        /// the mediator, and until then subscribing throws, so this retries until it works. It also gets the first plan once a
        /// Target Scheduler container is loaded. UI thread.
        /// </summary>
        internal void Poll() {
            TryHookSequenceEvents();
            if (!fetchedSinceLoad && !busy && SchedulerLoaded()) { Request("sequence loaded", force: false); }
        }

        private bool SchedulerLoaded() {
            try {
                return sequenceMediator.GetAllTargetsInAdvancedSequence()?.Any(t => t?.GetType().Name is "TargetSchedulerContainer" or "TargetSchedulerSyncContainer") == true;
            } catch {
                return false; // sequencer not ready yet
            }
        }

        private void SetForecast(TsForecast next) {
            Forecast = next;
            try { ForecastChanged?.Invoke(this, EventArgs.Empty); } catch (Exception ex) { Logger.Warning($"TargetStatus: forecast listener failed: {ex.Message}"); }
        }

        private string ActiveProfileId() => profileService.ActiveProfile?.Id.ToString();

        /// <summary>Asks TS for the rest of the night. UI thread.</summary>
        private void Request(string reason, bool force) {
            if (busy || (!force && lastFetch is DateTime last && DateTime.Now - last < MinInterval)) { return; }
            busy = true;
            fetchedSinceLoad = true;
            lastFetch = DateTime.Now;
            string profileId = ActiveProfileId();
            SetForecast(Forecast.WithMessage(Forecast.Entries.Count > 0 ? null : "asking Target Scheduler…"));
            _ = Task.Run(async () => {
                List<ForecastEntry> entries = null;
                string problem = null;
                try {
                    entries = await fetch(profileId).ConfigureAwait(false);
                    Logger.Info($"TargetStatus: night forecast from Target Scheduler ({reason}): {entries.Count} entries");
                } catch (NightPlanException ex) {
                    problem = ex.Message;
                } catch (Exception ex) {
                    Logger.Warning($"TargetStatus: Target Scheduler preview failed: {ex.Message}");
                    problem = $"preview unavailable ({ex.Message})";
                }
                OnUiThread(() => {
                    busy = false;
                    if (ActiveProfileId() != profileId) { return; } // another profile's plan by now
                    if (entries == null) { lastFetch = null; }      // a failure doesn't hold up the next automatic fetch
                    SetForecast(entries == null ? Forecast.WithMessage(problem) : Forecast.Merge(entries, DateTime.Now));
                });
            });
        }

        private Task<List<ForecastEntry>> FetchFromApi(string profileId) {
            var api = database.LoadApiSettings(profileId);
            if (api == null || !api.Enabled || api.Port <= 0) {
                throw new NightPlanException("turn on Target Scheduler's API to see it (TS profile preferences → API Preferences), then press ⟳");
            }
            return TsPreviewClient.FetchAsync(api.Port, profileId, DateTime.Now, CancellationToken.None);
        }

        private void OnTsEvent(object sender, TsEvent e) {
            if (e.Kind == TsEventKind.TargetStart && e.IsNewTarget) { OnUiThread(() => Request("new target", force: false)); }
        }

        private void OnProfileChanged(object sender, EventArgs e) => OnUiThread(() => {
            lastFetch = null;
            fetchedSinceLoad = false;
            SetForecast(TsForecast.Empty(null));
        });

        private void TryHookSequenceEvents() {
            if (eventsHooked) { return; }
            try {
                sequenceMediator.SequenceStarting += OnSequenceStarting;
                eventsHooked = true;
            } catch {
                // not ready yet
            }
        }

        private Task OnSequenceStarting(object sender, EventArgs e) {
            OnUiThread(() => Request("sequence start", force: false));
            return Task.CompletedTask;
        }

        private void OnUiThread(Action action) => dispatcher.InvokeAsync(() => {
            try { action(); } catch (Exception ex) { Logger.Error($"TargetStatus: plan update failed: {ex}"); }
        });

        public void Dispose() {
            Try(() => { if (listener != null) { listener.EventReceived -= OnTsEvent; listener.Dispose(); } });
            Try(() => profileService.ProfileChanged -= OnProfileChanged);
            if (eventsHooked) { Try(() => sequenceMediator.SequenceStarting -= OnSequenceStarting); }
            if (ReferenceEquals(Instance, this)) { Instance = null; }

            static void Try(Action a) {
                try { a(); } catch (Exception ex) { Logger.Warning($"TargetStatus: dispose step failed: {ex.Message}"); }
            }
        }
    }
}
