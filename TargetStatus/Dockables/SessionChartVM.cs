using NINA.Core.Utility;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.ViewModel;
using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Sequence;
using Nina.Plugin.TargetStatus.Session;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Nina.Plugin.TargetStatus.Dockables {

    /// <summary>
    /// Imaging-tab panel: tonight's session as it actually happened, on the same kind of chart as the Night Plan. Redraws on
    /// every change the recorder reports (a frame saved, a new activity, unsafe, a new plan) and every 30 s to move "now".
    /// Earlier nights can be paged through from their saved records.
    /// </summary>
    /// <summary>What <see cref="SessionChartView"/> draws from; the preview app has its own.</summary>
    public interface ISessionChartModel : System.ComponentModel.INotifyPropertyChanged {
        SessionNight Night { get; }
        bool ShowPlan { get; }
        bool ShowHfr { get; }
        bool ShowMoon { get; }
        /// <summary>The humidity strip at the bottom.</summary>
        bool ShowHumidity { get; }
        /// <summary>Where the strips' heights are kept (dragged with their splitters); null: kept only while the panel is open.</summary>
        ConditionsSettings Settings { get; }
        /// <summary>Lay the night out again (the view calls this when it is shown).</summary>
        void Rebuild();
    }

    [Export(typeof(NINA.Equipment.Interfaces.ViewModel.IDockableVM))]
    public sealed class SessionChartVM : DockableVM, ISessionChartModel, IDisposable {
        private const string Prefix = "TargetStatus: Session:";
        private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(30);

        private readonly TwilightCalculator twilight = new();
        private readonly Dictionary<(DateTime, ObserverSite), NightTwilight> twilightCache = new();
        private readonly MoonCalculator moonCalculator = new();
        private readonly Dictionary<(DateTime, DateTime, ObserverSite), MoonNight> moonCache = new();
        private readonly DispatcherTimer timer;
        private SessionRecorder recorder;
        private LiveStackImages stacks;
        /// <summary>The night shown when it isn't tonight; null: tonight, live.</summary>
        private DateTime? pastNight;
        private SessionLog pastLog;
        /// <summary>Each target's goal line from Target Scheduler's database, read in the background and kept a couple of minutes.</summary>
        private readonly Dictionary<(string, string), (DateTime Read, string Line)> goals = new();
        private readonly HashSet<(string, string)> goalsReading = new();
        private static readonly TimeSpan GoalAge = TimeSpan.FromMinutes(2);
        private readonly ConditionsSettings conditions;

        [ImportingConstructor]
        public SessionChartVM(IProfileService profileService) : base(profileService) {
            Title = "Session Timeline";
            ImageGeometry = BuildIcon();
            PreviousCommand = new SimpleCommand(() => Step(-1));
            NextCommand = new SimpleCommand(() => Step(+1));
            TonightCommand = new SimpleCommand(() => { pastNight = null; pastLog = null; Rebuild(); });
            RefreshPlanCommand = PlanMonitor.RefreshPlanCommand;
            OpenFolderCommand = new SimpleCommand(OpenFolder);

            var dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            timer = new DispatcherTimer(TickInterval, DispatcherPriority.Background, (_, _) => Rebuild(), dispatcher);
            timer.Start();
            try { profileService.ProfileChanged += OnProfileChanged; } catch (Exception ex) { Logger.Warning($"{Prefix} could not hook profile changed: {ex.Message}"); }
            try {
                conditions = ConditionsSettings.ForNina(profileService);
                conditions.PropertyChanged += OnConditionsSettingsChanged;
            } catch (Exception ex) { Logger.Warning($"{Prefix} no humidity settings: {ex.Message}"); }
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Rebuild));
            Instance = this;
        }

        public ICommand PreviousCommand { get; }
        public ICommand NextCommand { get; }
        public ICommand TonightCommand { get; }
        public ICommand RefreshPlanCommand { get; }
        public ICommand OpenFolderCommand { get; }

        /// <summary>Every recorded night with what was done on it, newest first; filled when the list is opened.</summary>
        public ObservableCollection<NightEntry> RecordedNights { get; } = new();

        private bool nightListOpen;
        /// <summary>The list of recorded nights is showing; opening it reads the nights' files afresh.</summary>
        public bool NightListOpen {
            get => nightListOpen;
            set {
                if (nightListOpen == value) { return; }
                nightListOpen = value;
                RaisePropertyChanged();
                if (value) { LoadNightList(); }
            }
        }

        private string nightListStatus;
        public string NightListStatus { get => nightListStatus; private set { nightListStatus = value; RaisePropertyChanged(); } }

        /// <summary>Picking a night in the list shows it.</summary>
        public NightEntry PickedNight {
            get => null;
            set {
                if (value == null) { return; }
                NightListOpen = false;
                Show(value.Night);
                RaisePropertyChanged();
            }
        }

        /// <summary>The panel can list saved nights (the preview app's stand-in can't).</summary>
        public bool HasNightList => true;

        /// <summary>The folder the nights are saved in, for the list's footer.</summary>
        public string FolderText => recorder == null ? null : $"Saved in {recorder.Folder}";

        private SessionNight night;
        /// <summary>The night as laid out for the chart; null until there is a recorder.</summary>
        public SessionNight Night { get => night; private set { night = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(HasNight)); } }
        public bool HasNight => night != null;

        private string message = "Starting…";
        public string Message { get => message; private set { message = value; RaisePropertyChanged(); } }

        private string planNote;
        /// <summary>Tonight only: why Target Scheduler's plan is missing or out of date; null when it isn't.</summary>
        public string PlanNote { get => planNote; private set { if (planNote != value) { planNote = value; RaisePropertyChanged(); } } }

        private bool isLive = true;
        public bool IsLive { get => isLive; private set { isLive = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(IsPast)); } }
        public bool IsPast => !isLive;

        private bool canGoBack, canGoForward;
        public bool CanGoBack { get => canGoBack; private set { canGoBack = value; RaisePropertyChanged(); } }
        public bool CanGoForward { get => canGoForward; private set { canGoForward = value; RaisePropertyChanged(); } }

        // What the chart shows: saved per profile, shared with the plugin's Options page (Plugins → Target Status → Session Timeline).
        private bool showPlan = true, showHfr = true, showMoon = true, showHumidity = true;

        /// <summary>Draw Target Scheduler's plan: what is still to come, and a thin line for what was planned for the time past.</summary>
        public bool ShowPlan { get => conditions?.ShowPlan ?? showPlan; set { if (conditions != null) { conditions.ShowPlan = value; } else { showPlan = value; RaisePropertyChanged(); } } }

        /// <summary>The HFR strip under the lanes.</summary>
        public bool ShowHfr { get => conditions?.ShowHfr ?? showHfr; set { if (conditions != null) { conditions.ShowHfr = value; } else { showHfr = value; RaisePropertyChanged(); } } }

        /// <summary>The moon's altitude curve behind the bars, with moonrise and moonset.</summary>
        public bool ShowMoon { get => conditions?.ShowMoon ?? showMoon; set { if (conditions != null) { conditions.ShowMoon = value; } else { showMoon = value; RaisePropertyChanged(); } } }

        /// <summary>The humidity strip at the bottom.</summary>
        public bool ShowHumidity { get => conditions?.ShowHumidity ?? showHumidity; set { if (conditions != null) { conditions.ShowHumidity = value; } else { showHumidity = value; RaisePropertyChanged(); } } }

        public ConditionsSettings Settings => conditions;

        private void OnConditionsSettingsChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e) {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) { return; }
            dispatcher.BeginInvoke(new Action(() => {
                // A show/hide setting: tell the panel (its button and the chart). Anything else that changes the chart: redraw.
                if (e.PropertyName is nameof(ShowPlan) or nameof(ShowHfr) or nameof(ShowMoon) or nameof(ShowHumidity)) {
                    RaisePropertyChanged(e.PropertyName);
                } else if (e.PropertyName is nameof(ConditionsSettings.HfrStripPixels) or nameof(ConditionsSettings.HumidityStripPixels)) {
                    RaisePropertyChanged(nameof(Settings));
                } else if (string.IsNullOrEmpty(e.PropertyName)) {
                    foreach (var name in new[] { nameof(ShowPlan), nameof(ShowHfr), nameof(ShowMoon), nameof(ShowHumidity), nameof(Settings) }) { RaisePropertyChanged(name); }
                    Rebuild();
                }
            }));
        }

        /// <summary>Lays the shown night out again. UI thread.</summary>
        public void Rebuild() {
            try {
                Attach();
                if (recorder == null) {
                    Night = null;
                    Message = "The session recorder isn't running; see NINA's log";
                    return;
                }
                var now = DateTime.Now;
                var log = pastNight == null ? recorder.Log : pastLog;
                // Before anything can fail: away from tonight there is always a way back.
                IsLive = pastNight == null;
                CanGoForward = !IsLive;
                PlanNote = IsLive && !string.IsNullOrEmpty(recorder.PlanMessage) ? $"Target Scheduler's plan: {recorder.PlanMessage}" : null;
                if (log == null) {
                    Night = null;
                    Message = $"Nothing was recorded on the night of {pastNight:ddd d MMM}";
                    return;
                }
                var nights = recorder.Nights();
                CanGoBack = nights.Any(n => n < log.Night);
                // A night is drawn for the site it was imaged at, if it says; else the active profile's.
                var site = log.Site ?? ProfileSite.Of(profileService.ActiveProfile);
                var laidOut = SessionLayout.Build(log, TwilightOf(log.Night, site), now, IsLive, GoalOf);
                laidOut.Moon = MoonOf(laidOut.From, laidOut.To, site);
                Night = laidOut;
                Message = null;
            } catch (Exception ex) {
                Logger.Error($"{Prefix} could not lay out the session: {ex}");
                Message = $"Session unavailable: {ex.Message}";
            }
        }

        /// <summary>The recorder is made by the plugin, which NINA may build after this panel: pick it up when it appears.</summary>
        private void Attach() {
            if (!ReferenceEquals(LiveStackImages.Current, stacks)) {
                if (stacks != null) { stacks.Changed -= OnStackChanged; }
                stacks = LiveStackImages.Current;
                if (stacks != null) { stacks.Changed += OnStackChanged; }
            }
            var current = SessionRecorder.Instance;
            if (ReferenceEquals(current, recorder)) { return; }
            if (recorder != null) { recorder.Changed -= OnRecorderChanged; }
            recorder = current;
            if (recorder != null) { recorder.Changed += OnRecorderChanged; }
            RaisePropertyChanged(nameof(FolderText));
        }

        private void OnRecorderChanged(object sender, EventArgs e) {
            if (pastNight == null) { Rebuild(); }
        }

        private void OnStackChanged(object sender, EventArgs e) =>
            Application.Current?.Dispatcher?.BeginInvoke(DispatcherPriority.Background, new Action(() => { if (pastNight == null) { Rebuild(); } }));

        /// <summary>
        /// "Goal: Ha 40/60 · OIII 12/60 · 35% done" from Target Scheduler's database (accepted subs when it grades, else
        /// acquired), as it stands now; null until read, or when the target isn't found. Reads happen off the UI thread.
        /// </summary>
        private string GoalOf(string project, string target) {
            if (string.IsNullOrEmpty(target)) { return null; }
            var key = (project ?? "", target);
            bool known = goals.TryGetValue(key, out var cached);
            if ((!known || DateTime.Now - cached.Read > GoalAge) && goalsReading.Add(key)) {
                string profileId = profileService.ActiveProfile?.Id.ToString();
                Task.Run(() => ReadGoal(profileId, project, target)).ContinueWith(t => {
                    goalsReading.Remove(key);
                    goals[key] = (DateTime.Now, t.IsFaulted ? null : t.Result);
                    if (!known || cached.Line != goals[key].Line) { Rebuild(); }
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }
            return known ? (IsLive ? cached.Line : cached.Line?.Replace("Goal:", "Goal today:")) : null;
        }

        /// <summary>
        /// "Goal: Ha 70/100 captured · OIII 40/60 accepted · 52% done". With grading on, a filter counts its accepted subs;
        /// while it has none yet (TS delays grading until 80% are captured, by default), its captured ones instead, so the
        /// count isn't stuck at 0. Without grading, captured subs, as TS counts them.
        /// </summary>
        internal static string GoalLine(Data.TargetProgress progress) {
            if (progress?.Plans == null || progress.Plans.Count == 0) { return null; }
            var calculator = new Data.CompletionCalculator(progress.GradingEnabled, progress.Settings);
            var parts = progress.Plans.GroupBy(r => r.FilterName, StringComparer.OrdinalIgnoreCase).Select(g => {
                int accepted = g.Sum(r => r.Accepted), acquired = g.Sum(r => r.Acquired), desired = g.Sum(r => r.Desired);
                if (!progress.GradingEnabled) { return $"{g.Key} {acquired}/{desired}"; }
                return accepted > 0 ? $"{g.Key} {accepted}/{desired} accepted" : $"{g.Key} {acquired}/{desired} captured";
            });
            return $"Goal: {string.Join(" · ", parts)} · {calculator.PercentComplete(progress.Plans):0}% done";
        }

        private static string ReadGoal(string profileId, string project, string target) {
            try {
                var progress = new Data.TsDatabase().LoadTarget(profileId, string.IsNullOrEmpty(project) ? null : project, target);
                if (progress?.Plans == null || progress.Plans.Count == 0) { return null; }
                return GoalLine(progress);
            } catch (Exception ex) {
                Logger.Debug($"{Prefix} no goal for {target}: {ex.Message}");
                return null;
            }
        }

        private void OnProfileChanged(object sender, EventArgs e) {
            Application.Current?.Dispatcher?.BeginInvoke(new Action(() => { twilightCache.Clear(); moonCache.Clear(); goals.Clear(); Rebuild(); }));
        }

        /// <summary>The previous or next night with a record; past the last one is tonight.</summary>
        private void Step(int direction) {
            if (recorder == null) { return; }
            var shown = pastNight ?? recorder.Log.Night;
            var nights = recorder.Nights();
            DateTime? target = direction < 0 ? nights.Where(n => n < shown).Select(n => (DateTime?)n).LastOrDefault()
                                             : nights.Where(n => n > shown).Select(n => (DateTime?)n).FirstOrDefault();
            // Past the last saved night is tonight, saved or not.
            if (target == null && direction > 0) { target = recorder.Log.Night; }
            if (target != null) { Show(target.Value); }
        }

        /// <summary>Shows a night: tonight live, any other from its saved record.</summary>
        private void Show(DateTime target) {
            if (recorder == null) { return; }
            if (target == recorder.Log.Night) {
                pastNight = null;
                pastLog = null;
            } else {
                pastNight = target;
                pastLog = recorder.Load(target);
            }
            Rebuild();
        }

        /// <summary>Reads every saved night in the background, for the list.</summary>
        private void LoadNightList() {
            Attach();
            if (recorder == null) { return; }
            var source = recorder;
            var tonight = source.Log;
            NightListStatus = "Reading the saved nights…";
            Task.Run(() => source.NightEntries(tonight)).ContinueWith(t => {
                RecordedNights.Clear();
                if (t.IsFaulted) {
                    NightListStatus = $"Could not read the saved nights: {t.Exception?.GetBaseException().Message}";
                    return;
                }
                foreach (var entry in t.Result) { RecordedNights.Add(entry); }
                NightListStatus = t.Result.Count <= 1 ? "No earlier nights recorded yet" : null;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void OpenFolder() {
            try {
                if (recorder == null) { return; }
                System.IO.Directory.CreateDirectory(recorder.Folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{recorder.Folder}\"") { UseShellExecute = true });
            } catch (Exception ex) {
                Logger.Warning($"{Prefix} could not open the sessions folder: {ex.Message}");
            }
        }

        /// <summary>Civil, nautical and astronomical twilight of the evening of a date, at a site.</summary>
        private NightTwilight TwilightOf(DateTime night, ObserverSite site) {
            if (site == null) { return NightTwilight.None; }
            if (!twilightCache.TryGetValue((night, site), out var t)) {
                try {
                    // Noon of that date: the night that follows it.
                    t = twilight.NightOf(night.Date.AddHours(12), site, TwilightKind.Astronomical);
                } catch (Exception ex) {
                    Logger.Warning($"{Prefix} no twilight for {night:yyyy-MM-dd}: {ex.Message}");
                    t = NightTwilight.None;
                }
                twilightCache[(night, site)] = t;
            }
            return t;
        }

        /// <summary>The moon over the chart's range at a site; null without one. The range only changes when the night does.</summary>
        private MoonNight MoonOf(DateTime from, DateTime to, ObserverSite site) {
            if (site == null) { return null; }
            if (!moonCache.TryGetValue((from, to, site), out var moon)) {
                try { moon = moonCalculator.Night(from, to, site); } catch (Exception ex) { Logger.Warning($"{Prefix} no moon: {ex.Message}"); moon = null; }
                if (moonCache.Count > 20) { moonCache.Clear(); }
                moonCache[(from, to, site)] = moon;
            }
            return moon;
        }

        private static GeometryGroup BuildIcon() {
            // Gantt bars over a time axis.
            var g = new GeometryGroup();
            g.Children.Add(Geometry.Parse("M0,60 H64 V64 H0 Z"));
            g.Children.Add(Geometry.Parse("M4,6 H30 V18 H4 Z"));
            g.Children.Add(Geometry.Parse("M24,24 H52 V36 H24 Z"));
            g.Children.Add(Geometry.Parse("M38,42 H60 V54 H38 Z"));
            g.Children.Add(Geometry.Parse("M44,0 H48 V64 H44 Z"));
            g.Freeze();
            return g;
        }

        /// <summary>Set by the constructor so the plugin's Teardown can unsubscribe on NINA shutdown.</summary>
        internal static SessionChartVM Instance { get; private set; }

        public void Dispose() {
            try { timer.Stop(); } catch { }
            try { if (recorder != null) { recorder.Changed -= OnRecorderChanged; } } catch { }
            try { profileService.ProfileChanged -= OnProfileChanged; } catch { }
            try { if (stacks != null) { stacks.Changed -= OnStackChanged; } } catch { }
            try { if (conditions != null) { conditions.PropertyChanged -= OnConditionsSettingsChanged; } } catch { }
        }
    }
}
