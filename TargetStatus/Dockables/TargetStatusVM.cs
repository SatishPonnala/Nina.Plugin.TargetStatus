using NINA.Core.Utility;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.ViewModel;
using Nina.Plugin.TargetStatus.Data;
using Nina.Plugin.TargetStatus.Messaging;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace Nina.Plugin.TargetStatus.Dockables {

    /// <summary>
    /// Imaging-tab panel: per-filter progress for the target Target Scheduler is working on.
    /// Everything that can fail is caught here and shown as "unavailable"; nothing is ever thrown back
    /// into NINA's message broker or image-save pipeline. The plugin never touches the sequence.
    /// </summary>
    [Export(typeof(NINA.Equipment.Interfaces.ViewModel.IDockableVM))]
    public sealed class TargetStatusVM : DockableVM, IDisposable {
        private static readonly TimeSpan ImageSavedDelay = TimeSpan.FromSeconds(3);  // let TS record the image first
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(60);    // catches late grading / DB edits
        private static readonly TimeSpan StatusCheckInterval = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan PlanEndGrace = TimeSpan.FromMinutes(5);     // TS normally re-announces before this

        private readonly TsDatabase database = new();
        private readonly TsMessageListener listener;
        private readonly IImageSaveMediator imageSaveMediator;
        private readonly ISequenceMediator sequenceMediator;
        private readonly Timer pollTimer;
        private readonly Timer statusTimer;

        private readonly object gate = new();
        private CurrentTarget current;
        private CancellationTokenSource pendingRefresh;
        private int refreshGeneration;
        private DateTime? planEnd;            // from the last TargetStart; UI thread only
        private bool idledByWatchdog;         // status was dropped from Imaging by CheckStillImaging; UI thread only

        [ImportingConstructor]
        public TargetStatusVM(
            IProfileService profileService,
            IMessageBroker messageBroker,
            IImageSaveMediator imageSaveMediator,
            ISequenceMediator sequenceMediator) : base(profileService) {
            Title = "Target Status";
            ImageGeometry = BuildIcon();
            HasSettings = true; // gear button in the panel's title bar toggles SettingsVisible

            this.imageSaveMediator = imageSaveMediator;
            this.sequenceMediator = sequenceMediator;
            Settings = TargetStatusSettings.ForNina(profileService);

            // Each hook is guarded: a failure must degrade the panel, never stop NINA from loading it.
            try {
                listener = new TsMessageListener(messageBroker);
                listener.EventReceived += OnTsEvent;
            } catch (Exception ex) { Logger.Error($"TargetStatus: could not subscribe to Target Scheduler messages: {ex}"); }
            try { imageSaveMediator.ImageSaved += OnImageSaved; } catch (Exception ex) { Logger.Error($"TargetStatus: could not hook image saved: {ex}"); }
            try { profileService.ProfileChanged += OnProfileChanged; } catch (Exception ex) { Logger.Error($"TargetStatus: could not hook profile changed: {ex}"); }
            TryHookSequenceFinished(); // usually fails here: NINA registers the sequencer after building dockables

            pollTimer = new Timer(_ => { if (current != null && IsVisible) { RequestRefresh(TimeSpan.Zero, "periodic check"); } },
                                  null, PollInterval, PollInterval);
            // Only bother the UI thread when there is an "Imaging" status to verify.
            statusTimer = new Timer(_ => {
                if (!sequenceFinishedHooked) { TryHookSequenceFinished(); }
                if (statusKind == "Imaging") { OnUi(CheckStillImaging); }
            },
                                    null, StatusCheckInterval, StatusCheckInterval);
            Instance = this;
        }

        #region Bindable state

        public ObservableCollection<FilterRowVM> Rows { get; } = new();

        /// <summary>Which columns/rows to show. Shared with the plugin's Options page; saved per profile.</summary>
        public TargetStatusSettings Settings { get; }

        private string targetTitle = "No target";
        public string TargetTitle { get => targetTitle; private set { targetTitle = value; RaisePropertyChanged(); } }

        /// <summary>Short word shown in the status pill.</summary>
        private string statusLabel = "Idle";
        public string StatusLabel { get => statusLabel; private set { statusLabel = value; RaisePropertyChanged(); } }

        /// <summary>Drives the pill colour: Imaging, Waiting, Complete, Stopped or Idle.</summary>
        private string statusKind = "Idle";
        public string StatusKind { get => statusKind; private set { statusKind = value; RaisePropertyChanged(); } }

        /// <summary>Muted text next to the pill, e.g. "Ha · 300s · ends 03:42".</summary>
        private string statusDetail = "Waiting for Target Scheduler";
        public string StatusDetail { get => statusDetail; private set { statusDetail = value; RaisePropertyChanged(); } }

        private string statusSuffix = "Waiting for Target Scheduler";

        private string errorText;
        public string ErrorText {
            get => errorText;
            private set { errorText = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(HasError)); }
        }
        public bool HasError => !string.IsNullOrEmpty(errorText);

        private bool hasProvisional;
        public bool HasProvisional { get => hasProvisional; private set { hasProvisional = value; RaisePropertyChanged(); } }

        private string lastUpdated;
        public string LastUpdated { get => lastUpdated; private set { lastUpdated = value; RaisePropertyChanged(); } }

        private string gradingText;
        public string GradingText { get => gradingText; private set { gradingText = value; RaisePropertyChanged(); } }

        #endregion

        #region Event handlers (any thread)

        private void OnTsEvent(object sender, TsEvent e) {
            switch (e.Kind) {
                case TsEventKind.TargetStart:
                    SetCurrent(e.Target);
                    string ends = e.TargetEndTime is DateTime end ? $"ends {end:HH:mm}" : null;
                    OnUi(() => { planEnd = e.TargetEndTime; SetStatus("Imaging", "Imaging", ends); });
                    RequestRefresh(TimeSpan.Zero, "target start");
                    break;

                case TsEventKind.WaitStart:
                    string until = e.WaitUntil is DateTime w ? $"until {w:HH:mm}" : null;
                    if (e.Target != null) {
                        SetCurrent(e.Target);
                        OnUi(() => SetStatus("Waiting", "Waiting", until == null ? "next target shown" : $"{until} · next target shown"));
                        RequestRefresh(TimeSpan.Zero, "wait start");
                    } else {
                        OnUi(() => SetStatus("Waiting", "Waiting", until));
                    }
                    break;

                case TsEventKind.TargetComplete:
                    OnUi(() => SetStatus("Complete", "Complete", "target complete"));
                    RequestRefresh(TimeSpan.Zero, "target complete");
                    break;

                case TsEventKind.ContainerStopped:
                    OnUi(() => SetStatus("Stopped", "Stopped", "Target Scheduler stopped"));
                    RequestRefresh(TimeSpan.Zero, "scheduler stopped");
                    break;
            }
        }

        private void OnImageSaved(object sender, ImageSavedEventArgs e) {
            try {
                string imageTarget = e?.MetaData?.Target?.Name;
                lock (gate) {
                    // Fallback: if no TS message has told us the target, use the image metadata.
                    if (!string.IsNullOrEmpty(imageTarget) && (current == null || current.Source == TargetSource.ImageMetadata)) {
                        current = new CurrentTarget(null, imageTarget, e.Filter, e.Duration, TargetSource.ImageMetadata);
                    } else if (current != null && string.Equals(imageTarget, current.TargetName, StringComparison.Ordinal)
                               && !string.IsNullOrEmpty(e.Filter)) {
                        // The image that just finished is the ground truth for which filter is in use.
                        current = current with { FilterName = e.Filter, ExposureSeconds = e.Duration };
                    }
                }
                if (current != null) {
                    // A frame for the current target means imaging really is going on: undo a watchdog "Idle".
                    if (string.Equals(imageTarget, current.TargetName, StringComparison.Ordinal)) {
                        OnUi(() => { if (idledByWatchdog) { SetStatus("Imaging", "Imaging", null); } });
                    }
                    RequestRefresh(ImageSavedDelay, "image save");
                }
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: image-saved handler failed: {ex}");
            }
        }

        private volatile bool sequenceFinishedHooked;

        /// <summary>Subscribing throws until NINA's sequencer has registered with the mediator; retried by the status timer.</summary>
        private void TryHookSequenceFinished() {
            try {
                sequenceMediator.SequenceFinished += OnSequenceFinished;
                sequenceFinishedHooked = true;
            } catch {
                // not ready yet
            }
        }

        /// <summary>NINA's advanced sequence ended (completed, stopped or failed): nothing is being imaged any more.</summary>
        private Task OnSequenceFinished(object sender, EventArgs e) {
            OnUi(() => SetStatus("Idle", "Finished", $"sequence ended {DateTime.Now:HH:mm}"));
            if (current != null) { RequestRefresh(TimeSpan.Zero, "sequence end"); }
            return Task.CompletedTask;
        }

        /// <summary>
        /// UI thread. Target Scheduler doesn't always announce the end (e.g. the sequence is stopped, or its
        /// "while targets remain" loop just ends), so don't trust a stale "Imaging": check NINA directly.
        /// </summary>
        private void CheckStillImaging() {
            if (statusKind != "Imaging") { return; }
            bool running = true;
            try { running = sequenceMediator?.IsAdvancedSequenceRunning() ?? true; } catch (Exception ex) { Logger.Debug($"TargetStatus: sequence state check failed: {ex.Message}"); }

            if (!running) {
                SetStatus("Idle", "Not running", "sequence not running");
                idledByWatchdog = true;
            } else if (planEnd is DateTime end && DateTime.Now > end + PlanEndGrace) {
                SetStatus("Idle", "Idle", $"plan ended {end:HH:mm}");
                idledByWatchdog = true;
            }
        }

        private void OnProfileChanged(object sender, EventArgs e) {
            lock (gate) { current = null; }
            OnUi(() => {
                Rows.Clear();
                TargetTitle = "No target";
                SetStatus("Idle", "Idle", "Waiting for Target Scheduler");
                ErrorText = null;
            });
        }

        #endregion

        #region Refresh

        private void SetCurrent(CurrentTarget target) {
            lock (gate) { current = target; }
        }

        /// <summary>UI thread only.</summary>
        private void SetStatus(string kind, string label, string suffix) {
            idledByWatchdog = false;
            if (kind != "Imaging") { planEnd = null; }
            StatusKind = kind;
            StatusLabel = label;
            statusSuffix = suffix;
            UpdateStatusDetail();
        }

        /// <summary>UI thread only. Detail = active filter · exposure · status suffix.</summary>
        private void UpdateStatusDetail() {
            CurrentTarget target;
            lock (gate) { target = current; }
            var parts = new List<string>();
            if (statusKind == "Imaging" && !string.IsNullOrEmpty(target?.FilterName)) {
                parts.Add(target.FilterName);
                if (target.ExposureSeconds is double exp) { parts.Add(FilterRowVM.FormatExposure(exp)); }
            }
            if (!string.IsNullOrEmpty(statusSuffix)) { parts.Add(statusSuffix); }
            StatusDetail = string.Join(" · ", parts);
        }

        /// <summary>Debounced: a burst of events (message + image saved) produces one DB read.</summary>
        private void RequestRefresh(TimeSpan delay, string reason) {
            CancellationTokenSource cts;
            lock (gate) {
                pendingRefresh?.Cancel();
                cts = pendingRefresh = new CancellationTokenSource();
            }
            _ = RefreshAfter(delay, reason, cts.Token);
        }

        private async Task RefreshAfter(TimeSpan delay, string reason, CancellationToken token) {
            try {
                await Task.Delay(delay < TimeSpan.FromMilliseconds(250) ? TimeSpan.FromMilliseconds(250) : delay, token);
                await Task.Run(() => Refresh(reason), token);
            } catch (OperationCanceledException) {
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: refresh failed: {ex}");
            }
        }

        private void Refresh(string reason) {
            CurrentTarget target;
            int generation;
            lock (gate) {
                target = current;
                generation = ++refreshGeneration;
            }
            if (target == null) { return; }

            string profileId = profileService.ActiveProfile?.Id.ToString();
            TargetProgress progress = null;
            string error = null;
            try {
                progress = database.LoadTarget(profileId, target.ProjectName, target.TargetName);
            } catch (TsDatabaseException ex) {
                error = ex.Message;
                Logger.Warning($"TargetStatus: {ex.Message}{(ex.InnerException != null ? " - " + ex.InnerException.Message : "")}");
            }

            var rows = progress == null ? null : BuildRows(progress, target);
            OnUi(() => {
                lock (gate) { if (generation != refreshGeneration) { return; } } // a newer refresh superseded this one
                TargetTitle = progress != null
                    ? $"{progress.ProjectName} / {progress.TargetName}"
                    : (target.ProjectName != null ? $"{target.ProjectName} / {target.TargetName}" : target.TargetName);
                ErrorText = error == null ? null : $"Progress unavailable: {error}";
                Rows.Clear();
                if (rows != null) {
                    foreach (var r in rows) { Rows.Add(r); }
                    HasProvisional = rows.Any(r => r.IsProvisional);
                    GradingText = progress.GradingEnabled
                        ? "Grading on · accepted / desired"
                        : $"Grading off · acquired / desired · {progress.Settings.ExposureThrottlePercent:0}% throttle";
                } else {
                    HasProvisional = false;
                    GradingText = null;
                }
                UpdateStatusDetail();
                LastUpdated = $"Updated {DateTime.Now:HH:mm:ss}" + (string.IsNullOrEmpty(reason) ? "" : $" after {reason}");
            });
        }

        internal static List<FilterRowVM> BuildRows(TargetProgress progress, CurrentTarget target) {
            var calc = new CompletionCalculator(progress.GradingEnabled, progress.Settings);
            var activePlan = FindActivePlan(progress.Plans, target?.FilterName, target?.ExposureSeconds);

            var rows = progress.Plans.Select(p => new FilterRowVM {
                Filter = p.FilterName,
                Exposure = FilterRowVM.FormatExposure(p.ExposureSeconds),
                Desired = p.Desired,
                Acquired = p.Acquired,
                Accepted = p.Accepted,
                Remaining = calc.RemainingExposures(p),
                Percent = calc.PercentComplete(p),
                IsProvisional = calc.IsProvisional(p),
                IsActive = ReferenceEquals(p, activePlan),
            }).ToList();

            rows.Add(new FilterRowVM {
                Filter = "Total",
                Exposure = "",
                Desired = progress.Plans.Sum(p => p.Desired),
                Acquired = progress.Plans.Sum(p => p.Acquired),
                Accepted = progress.Plans.Sum(p => p.Accepted),
                Remaining = progress.Plans.Sum(calc.RemainingExposures),
                Percent = calc.PercentComplete(progress.Plans),
                IsTotal = true,
            });
            return rows;
        }

        /// <summary>Match on filter name; if several plans share a filter, disambiguate by exposure length.</summary>
        internal static ExposurePlanRow FindActivePlan(IReadOnlyList<ExposurePlanRow> plans, string filter, double? exposure) {
            if (string.IsNullOrEmpty(filter)) { return null; }
            var byFilter = plans.Where(p => string.Equals(p.FilterName, filter, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byFilter.Count <= 1 || exposure == null) { return byFilter.FirstOrDefault(); }
            return byFilter.FirstOrDefault(p => Math.Abs(p.ExposureSeconds - exposure.Value) < 0.01) ?? byFilter[0];
        }

        #endregion

        private static void OnUi(Action action) {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) { return; }
            dispatcher.InvokeAsync(() => {
                try { action(); } catch (Exception ex) { Logger.Error($"TargetStatus: UI update failed: {ex}"); }
            });
        }

        private static GeometryGroup BuildIcon() {
            // A small table: header bar plus three rows with progress bars.
            var g = new GeometryGroup();
            g.Children.Add(Geometry.Parse("M0,0 H64 V10 H0 Z"));
            g.Children.Add(Geometry.Parse("M0,18 H18 V28 H0 Z M24,18 H64 V28 H24 Z"));
            g.Children.Add(Geometry.Parse("M0,36 H18 V46 H0 Z M24,36 H50 V46 H24 Z"));
            g.Children.Add(Geometry.Parse("M0,54 H18 V64 H0 Z M24,54 H38 V64 H24 Z"));
            g.Freeze();
            return g;
        }

        /// <summary>Set by the constructor so the plugin's Teardown can unsubscribe on NINA shutdown.</summary>
        internal static TargetStatusVM Instance { get; private set; }

        public void Dispose() {
            // Keep every step independent so one failure can't skip the others.
            Try(() => pollTimer.Dispose());
            Try(() => statusTimer.Dispose());
            if (sequenceFinishedHooked) { Try(() => sequenceMediator.SequenceFinished -= OnSequenceFinished); }
            Try(() => { if (listener != null) { listener.EventReceived -= OnTsEvent; listener.Dispose(); } });
            Try(() => imageSaveMediator.ImageSaved -= OnImageSaved);
            Try(() => profileService.ProfileChanged -= OnProfileChanged);

            static void Try(Action a) {
                try { a(); } catch (Exception ex) { Logger.Warning($"TargetStatus: dispose step failed: {ex.Message}"); }
            }
        }
    }
}
