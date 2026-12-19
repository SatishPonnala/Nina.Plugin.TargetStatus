using CommunityToolkit.Mvvm.Input;
using NINA.Core.Utility;
using NINA.Profile.Interfaces;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RelayCommand = CommunityToolkit.Mvvm.Input.RelayCommand;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>A NINA profile to plan for. Site is read on demand, off the UI thread.</summary>
    public sealed record ProfileChoice(string Id, string Name, bool IsActive, Func<ObserverSite> Site) {
        public string Label => IsActive ? $"{Name} (active)" : Name;
    }

    /// <summary>
    /// The plugin's Options page, the Night Plan: asks Target Scheduler for its preview of a night and works out the gaps.
    /// Never changes the sequence or TS's database. UI thread only, except inside Task.Run.
    /// </summary>
    public sealed class NightPlanViewModel : BaseINPC, IDisposable {
        private const string Prefix = "TargetStatus: NightPlan:";

        private readonly INightPlanSource source;
        private readonly TwilightCalculator twilightCalculator;
        private readonly MoonCalculator moonCalculator;
        private readonly INightRangeSource rangeSource;
        private readonly TargetAltitude targetAltitude;
        private readonly Func<string, IReadOnlyDictionary<string, List<Data.ExposurePlanRow>>> loadProgress;
        private readonly Func<IReadOnlyList<ProfileChoice>> loadProfiles;
        private readonly Func<DateTime> now;
        private Action unhook;

        private CancellationTokenSource running;
        private bool activated;
        private bool startFollowsDusk = true;  // until the user types a time or presses Now
        private int startGeneration;
        private Answers last;

        /// <summary>Each night is a full planner run in Target Scheduler.</summary>
        internal const int MaxNights = 31;

        private sealed record Answer(DateTime Night, DateTime Start, NightPlanSourceResult Source);
        private sealed record Answers(ProfileChoice Profile, IReadOnlyList<Answer> Nights, bool CarriesOver);

        public NightPlanViewModel(INightPlanSource source, TwilightCalculator twilightCalculator, Func<IReadOnlyList<ProfileChoice>> loadProfiles,
                                  Func<DateTime> now = null, MoonCalculator moonCalculator = null,
                                  INightRangeSource rangeSource = null, TargetAltitude targetAltitude = null,
                                  Func<string, IReadOnlyDictionary<string, List<Data.ExposurePlanRow>>> loadProgress = null) {
            this.targetAltitude = targetAltitude; // null: no target curves
            this.loadProgress = loadProgress; // null: tooltips without the subs captured so far
            this.rangeSource = rangeSource; // null: every night of a range is planned from the saved progress
            this.moonCalculator = moonCalculator; // null: no moon
            this.source = source;
            this.twilightCalculator = twilightCalculator;
            this.loadProfiles = loadProfiles;
            this.now = now ?? (() => DateTime.Now);
            startDate = endDate = this.now().Date;

            RunCommand = new AsyncRelayCommand(RunAsync, () => !IsBusy);
            CancelCommand = new RelayCommand(() => running?.Cancel(), () => IsBusy);
            TonightCommand = new AsyncRelayCommand(() => { FollowDusk(true); return SetStartToDuskAsync(this.now()); });
            NowCommand = new RelayCommand(() => { FollowDusk(false); SetStart(this.now()); });
        }

        public static NightPlanViewModel ForNina(IProfileService profileService) {
            IReadOnlyList<ProfileChoice> Profiles() {
                var active = profileService.ActiveProfile;
                return profileService.Profiles.Select(p => p.Id == active?.Id
                    ? new ProfileChoice(p.Id.ToString(), p.Name, true, () => ProfileSite.Of(active))
                    : new ProfileChoice(p.Id.ToString(), p.Name, false, () => ProfileSite.FromFile(p.Location))).ToList();
            }

            var vm = new NightPlanViewModel(new TsRestPlanSource(), new TwilightCalculator(), Profiles, moonCalculator: new MoonCalculator(),
                                            rangeSource: new TsPlannerRange(profileService), targetAltitude: TargetAltitude.FromTargetScheduler(),
                                            loadProgress: profileId => new Data.TsDatabase().LoadAllPlans(profileId));
            EventHandler changed = (_, _) => System.Windows.Application.Current?.Dispatcher.InvokeAsync(vm.OnProfileChanged);
            profileService.ProfileChanged += changed;
            vm.unhook = () => profileService.ProfileChanged -= changed;
            return vm;
        }

        #region Inputs

        private IReadOnlyList<ProfileChoice> profiles = Array.Empty<ProfileChoice>();
        public IReadOnlyList<ProfileChoice> Profiles { get => profiles; private set { profiles = value; RaisePropertyChanged(); } }

        private ProfileChoice selectedProfile;
        public ProfileChoice SelectedProfile {
            get => selectedProfile;
            set {
                if (ReferenceEquals(selectedProfile, value)) { return; }
                selectedProfile = value;
                RaisePropertyChanged();
                if (startFollowsDusk && value != null) { _ = SetStartToDuskAsync(StartDate.AddHours(12)); }
            }
        }

        private DateTime startDate;
        public DateTime StartDate {
            get => startDate;
            set {
                if (startDate == value.Date) { return; }
                MoveStartDate(value.Date);
                if (startFollowsDusk) { _ = SetStartToDuskAsync(startDate.AddHours(12)); }
            }
        }

        private DateTime endDate;
        /// <summary>The evening of the last night to plan.</summary>
        public DateTime EndDate {
            get => endDate;
            set {
                if (endDate == value.Date) { return; }
                endDate = value.Date;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(RangeHint));
            }
        }

        /// <summary>What the start time means for a range; null for one night.</summary>
        public string RangeHint {
            get {
                int count = (EndDate - StartDate).Days + 1;
                return count <= 1 ? null : startFollowsDusk ? $"{count} nights, each from its own dusk" : $"{count} nights: the first from {StartTimeText}, the rest from their own dusk";
            }
        }

        private void FollowDusk(bool follow) {
            startFollowsDusk = follow;
            RaisePropertyChanged(nameof(RangeHint));
        }

        /// <summary>A single night stays a single night; a range keeps its end unless the start passes it.</summary>
        private void MoveStartDate(DateTime date) {
            bool single = endDate == startDate;
            startDate = date;
            RaisePropertyChanged(nameof(StartDate));
            if (single || endDate < date) { EndDate = date; }
            RaisePropertyChanged(nameof(RangeHint));
        }

        private string startTimeText = "18:00";
        public string StartTimeText {
            get => startTimeText;
            set {
                if (startTimeText == value) { return; }
                startTimeText = value;
                startFollowsDusk = false;
                startGeneration++; // a dusk still being computed must not overwrite this
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(RangeHint));
            }
        }

        public IReadOnlyList<TwilightKind> TwilightKinds { get; } = new[] { TwilightKind.Civil, TwilightKind.Nautical, TwilightKind.Astronomical };

        private TwilightKind twilight = TwilightKind.Astronomical;
        /// <summary>Whether the night chart shows the moon's altitude.</summary>
        public bool ShowMoon {
            get => showMoon;
            set {
                if (showMoon == value) { return; }
                showMoon = value;
                RaisePropertyChanged();
            }
        }
        private bool showMoon = true;

        public TwilightKind Twilight {
            get => twilight;
            set {
                if (twilight == value) { return; }
                twilight = value;
                RaisePropertyChanged();
                if (startFollowsDusk) { _ = SetStartToDuskAsync(StartDate.AddHours(12)); }
                if (last != null && !IsBusy) { _ = RebuildAsync(); }
            }
        }

        #endregion

        #region Outputs

        private IReadOnlyList<NightPlan> nights = Array.Empty<NightPlan>();
        /// <summary>Every night planned, in order.</summary>
        public IReadOnlyList<NightPlan> Nights { get => nights; private set { nights = value; RaisePropertyChanged(); } }
        public bool HasRange => nights.Count > 1;
        public string RangeText => nights.Count == 0 ? null
            : $"{nights[0].ProfileName} · {nights[0].Night:ddd d MMM} – {nights[^1].Night:ddd d MMM yyyy} · {nights.Count} nights";
        public string RangeDarkText => Total(n => n.DarkTime);
        public string RangeImagingText => Total(n => n.ImagingTime);
        public string RangeGapText {
            get {
                double dark = nights.Sum(n => n.DarkTime.TotalSeconds), gap = nights.Sum(n => n.GapTime.TotalSeconds);
                return $"{Total(n => n.GapTime)} ({(dark > 0 ? 100 * gap / dark : 0):0}%)";
            }
        }
        private string Total(Func<NightPlan, TimeSpan> of) => TimeText.Duration(TimeSpan.FromTicks(nights.Sum(n => of(n).Ticks)));

        private void Show(IReadOnlyList<NightPlan> built) {
            // Keep the night that was being looked at, if it is still there.
            var selected = built.FirstOrDefault(n => n.Night == plan?.Night) ?? built.FirstOrDefault();
            Nights = built;
            foreach (var name in new[] { nameof(HasRange), nameof(RangeText), nameof(RangeDarkText), nameof(RangeImagingText), nameof(RangeGapText) }) {
                RaisePropertyChanged(name);
            }
            Plan = selected;
        }

        private NightPlan plan;
        /// <summary>The night shown in detail. The list of nights sends null while its rows are replaced: ignored.</summary>
        public NightPlan Plan {
            get => plan;
            set {
                if (value == null || ReferenceEquals(plan, value)) { return; }
                plan = value;
                RaisePropertyChanged();
                foreach (var name in new[] { nameof(HasPlan), nameof(NightText), nameof(DarkText), nameof(ImagingText), nameof(GapText), nameof(GapCountText), nameof(SourceText) }) {
                    RaisePropertyChanged(name);
                }
            }
        }
        public bool HasPlan => plan != null;

        public string NightText {
            get {
                if (plan == null) { return null; }
                string head = $"{plan.ProfileName} · from {plan.RequestedStart:ddd d MMM yyyy HH:mm}";
                return plan.Dusk is DateTime dusk && plan.Dawn is DateTime dawn
                    ? $"{head} · dark {dusk:HH:mm} – {dawn:HH:mm}" : $"{head} · no dusk or dawn at this twilight setting";
            }
        }
        public string DarkText => plan == null ? null : TimeText.Duration(plan.DarkTime);
        public string ImagingText => plan == null ? null : TimeText.Duration(plan.ImagingTime);
        public string GapText => plan == null ? null : $"{TimeText.Duration(plan.GapTime)} ({plan.GapPercent:0}%)";
        public string GapCountText => plan?.Gaps.Count.ToString(CultureInfo.CurrentCulture);
        public string SourceText => plan == null ? "Source: Target Scheduler API" : $"Source: {plan.SourceUsed} · Target Scheduler {plan.TsVersion}";

        private bool isBusy;
        public bool IsBusy {
            get => isBusy;
            private set {
                isBusy = value;
                RaisePropertyChanged();
                RunCommand.NotifyCanExecuteChanged();
                CancelCommand.NotifyCanExecuteChanged();
            }
        }

        private string progress;
        /// <summary>"Night 3 of 7" while a range is being planned.</summary>
        public string Progress { get => progress; private set { progress = value; RaisePropertyChanged(); } }

        private string error;
        /// <summary>Why there is no new plan.</summary>
        public string Error { get => error; private set { error = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(HasError)); } }
        public bool HasError => !string.IsNullOrEmpty(error);

        private string notice;
        /// <summary>Something to know about the plan shown.</summary>
        public string Notice { get => notice; private set { notice = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(HasNotice)); } }
        public bool HasNotice => !string.IsNullOrEmpty(notice);

        public string Caveat => "Estimate only. Like TS Scheduler Preview, this assumes every plan runs exactly its planned duration " +
                                "(no autofocus, meridian flip, or rejected-image overhead).";

        #endregion

        public AsyncRelayCommand RunCommand { get; }
        public RelayCommand CancelCommand { get; }
        public AsyncRelayCommand TonightCommand { get; }
        public RelayCommand NowCommand { get; }

        /// <summary>The page was shown. The first time, fills in the profiles and tonight's dusk.</summary>
        public void Activate() {
            if (activated) { return; }
            activated = true;
            ReloadProfiles();
            if (startFollowsDusk) { _ = SetStartToDuskAsync(now()); }
        }

        internal void OnProfileChanged() {
            if (activated) { ReloadProfiles(); }
        }

        private void ReloadProfiles() {
            try {
                Profiles = loadProfiles();
            } catch (Exception ex) {
                Logger.Error($"{Prefix} could not list the NINA profiles: {ex}");
                Profiles = Array.Empty<ProfileChoice>();
            }
            SelectedProfile = Profiles.FirstOrDefault(p => p.IsActive) ?? Profiles.FirstOrDefault();
        }

        private void SetStart(DateTime start) {
            startGeneration++;
            startTimeText = start.ToString("HH:mm", CultureInfo.InvariantCulture);
            MoveStartDate(start.Date);
            RaisePropertyChanged(nameof(StartTimeText));
        }

        private async Task SetStartToDuskAsync(DateTime at) {
            int generation = ++startGeneration;
            var profile = SelectedProfile;
            var kind = Twilight;
            var (night, _) = await Task.Run(() => NightOf(profile, at, kind));
            if (generation != startGeneration) { return; } // superseded by a newer choice
            // Whole minutes, rounded up so the start isn't just before dusk.
            SetStart(night.For(kind)?.Dusk is DateTime d ? d.AddSeconds(59) : at.Date.AddHours(18));
        }

        /// <summary>Any thread. Null if it can't be worked out: the moon is background information, so that isn't worth a message.</summary>
        // The curves are an extra: without them the plan is still shown.
        private IReadOnlyDictionary<string, SkyPosition> TargetPositions() {
            try {
                return targetAltitude?.LoadPositions();
            } catch (Exception ex) {
                Logger.Error($"{Prefix} target positions could not be read, so no altitude curves: {ex}");
                return null;
            }
        }

        /// <summary>Any thread. The subs captured so far, for the tooltips; empty if they can't be read.</summary>
        private IReadOnlyDictionary<string, List<Data.ExposurePlanRow>> CapturedSubs(ProfileChoice profile) {
            try {
                return (profile == null ? null : loadProgress?.Invoke(profile.Id)) ?? new Dictionary<string, List<Data.ExposurePlanRow>>();
            } catch (Exception ex) {
                Logger.Warning($"{Prefix} captured sub counts could not be read, so tooltips show only the plan: {ex.Message}");
                return new Dictionary<string, List<Data.ExposurePlanRow>>();
            }
        }

        private IReadOnlyDictionary<string, SkyTrack> AltitudesOf(ProfileChoice profile, NightPlan plan, IReadOnlyDictionary<string, SkyPosition> positions) {
            try {
                if (positions != null && profile?.Site() is { } site) { return targetAltitude.Night(plan, positions, site); }
            } catch (Exception ex) {
                Logger.Error($"{Prefix} target altitudes failed for {plan.Night:yyyy-MM-dd}: {ex}");
            }
            return new Dictionary<string, SkyTrack>();
        }

        private MoonNight MoonOf(ProfileChoice profile, NightPlan plan) {
            try {
                if (moonCalculator == null || profile?.Site() is not { } site) { return null; }
                var (from, to) = NightPlanBuilder.ChartRange(plan);
                return moonCalculator.Night(from, to, site);
            } catch (Exception ex) {
                Logger.Error($"{Prefix} moon calculation failed for {plan.Night:yyyy-MM-dd}: {ex}");
                return null;
            }
        }

        /// <summary>Any thread. That night's dusk, or the same clock time when it doesn't get dark.</summary>
        private DateTime DuskNear(ProfileChoice profile, DateTime at, TwilightKind kind) {
            var (night, _) = NightOf(profile, at, kind);
            return night.For(kind)?.Dusk is DateTime dusk && (dusk - at).Duration() < TimeSpan.FromHours(12)
                ? new DateTime(dusk.AddSeconds(59).Ticks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute) : at;
        }

        /// <summary>Any thread. Twilight problems only cost the dark range, never the plan.</summary>
        private (NightTwilight Night, string Problem) NightOf(ProfileChoice profile, DateTime at, TwilightKind kind) {
            try {
                var site = profile?.Site();
                return site == null ? (NightTwilight.None, "This profile has no location, so dusk, dawn and gaps can't be worked out.")
                                    : (twilightCalculator.NightOf(at, site, kind), null);
            } catch (Exception ex) {
                Logger.Error($"{Prefix} twilight calculation failed for profile '{profile?.Name}': {ex}");
                return (NightTwilight.None, $"Dusk and dawn could not be calculated, so gaps aren't shown: {ex.Message}");
            }
        }

        internal bool TryGetStart(out DateTime start) {
            start = default;
            if (!DateTime.TryParseExact(StartTimeText?.Trim(), new[] { "H:mm", "HH:mm", "HH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) { return false; }
            start = StartDate + time.TimeOfDay;
            return true;
        }

        internal async Task RunAsync() {
            Error = null;
            if (!TryGetStart(out var start)) { Error = "Enter the start time as HH:mm, for example 18:30."; return; }
            int count = (EndDate - StartDate).Days + 1;
            if (count < 1) { Error = "The end date is before the start date."; return; }
            if (count > MaxNights) { Error = $"Choose at most {MaxNights} nights: Target Scheduler runs its whole planner for each one."; return; }
            var profile = SelectedProfile;
            if (profile == null) { Error = "No NINA profile is selected."; return; }

            var date = StartDate;
            var kind = Twilight;
            var answers = new List<Answer>();
            INightRange range = null;
            string activeId = Profiles.FirstOrDefault(p => p.IsActive)?.Id ?? profile.Id;
            using var cts = running = new CancellationTokenSource();
            IsBusy = true;
            try {
                // One night at a time: TS's previews share state, so they must not overlap.
                // TS's planner itself, also for one night: only it says why time is left empty. The API is the fallback.
                if (rangeSource != null) {
                    if (count > 1) { Progress = $"Night 1 of {count}"; }
                    range = await Task.Run(() => rangeSource.OpenAsync(profile.Id, cts.Token), cts.Token);
                }
                for (int i = 0; i < count; i++) {
                    if (count > 1) { Progress = $"Night {i + 1} of {count}"; }
                    var from = start.AddDays(i);
                    // A typed start time is for the first night only; later nights start at their own dusk.
                    if (i > 0) { from = await Task.Run(() => DuskNear(profile, start.AddDays(i), kind), cts.Token); }
                    NightPlanSourceResult result = null;
                    if (range != null) {
                        try {
                            result = await Task.Run(() => range.NextAsync(from, cts.Token), cts.Token);
                        } catch (NightPlanException ex) when (i == 0) {
                            Logger.Warning($"{Prefix} {ex.Message} Using the API instead, so nights won't build on each other.");
                            range = null;
                        }
                    }
                    result ??= await Task.Run(() => source.GetPlanAsync(activeId, profile.Id, from, cts.Token), cts.Token);
                    answers.Add(new Answer(date.AddDays(i), from, result));
                }
            } catch (OperationCanceledException) {
                Error = "Cancelled.";
            } catch (NightPlanException ex) {
                Logger.Warning($"{Prefix} {ex.Message}{(ex.InnerException == null ? "" : " - " + ex.InnerException.Message)}");
                Error = ex.Message;
            } catch (Exception ex) {
                Logger.Error($"{Prefix} preview failed: {ex}");
                Error = $"The preview failed: {ex.Message}";
            }
            try {
                // A range that stopped early still shows the nights it finished; with none, the previous plan stays.
                if (answers.Count > 0) {
                    if (Error != null) { Error += $" Stopped after {answers.Count} of {count} nights."; }
                    last = new Answers(profile, answers, range != null);
                    await RebuildAsync();
                }
            } catch (Exception ex) {
                Logger.Error($"{Prefix} could not show the plan: {ex}");
                Error = $"The plan could not be shown: {ex.Message}";
            } finally {
                Progress = null;
                running = null;
                IsBusy = false;
            }
        }

        /// <summary>Works out twilight and gaps for the last answer (also when only the twilight choice changed).</summary>
        private async Task RebuildAsync() {
            while (last is { } answers) {
                var kind = Twilight;
                var active = Profiles.FirstOrDefault(p => p.IsActive);
                var (built, notices) = await Task.Run(() => {
                    var notes = new List<string>();
                    var plans = new List<NightPlan>();
                    var positions = TargetPositions();
                    var progress = CapturedSubs(answers.Profile);
                    foreach (var a in answers.Nights) {
                        var (night, problem) = NightOf(answers.Profile, a.Start, kind);
                        if (problem != null && !notes.Contains(problem)) { notes.Add(problem); }
                        var plan = NightPlanBuilder.Build(a.Start, answers.Profile.Name, a.Source, night, kind, a.Night);
                        plan.Moon = MoonOf(answers.Profile, plan);
                        plan.Altitudes = AltitudesOf(answers.Profile, plan, positions);
                        plan.Progress = progress;
                        plans.Add(plan);
                    }
                    NightPlanBuilder.CountPlannedBefore(plans);
                    if (LocationNotice(answers.Profile, active) is { } location) { notes.Add(location); }
                    var empty = answers.Nights.Where(a => a.Source.Entries.Count == 0).Select(a => $"{a.Night:d MMM}").ToList();
                    if (empty.Count > 0) {
                        string which = plans.Count == 1 ? "this night" : string.Join(", ", empty);
                        notes.Add($"Target Scheduler returned no plan for {which}: nothing left to image then, or its planner failed (see Target Scheduler's log).");
                    }
                    if (plans.Count > 1) {
                        notes.Add(answers.CarriesOver
                            ? "Each night continues from the one before: planned exposures count as taken and accepted, so a target stops appearing once it is complete. " +
                              "Clouds or rejected images will push later nights back."
                            : "Target Scheduler's planner couldn't be used directly (see NINA's log), so every night is planned from the progress saved now. " +
                              "Exposures planned for one night aren't counted on the next, so a finished target can still appear on later nights.");
                    }
                    return (plans, notes);
                });
                if (kind != Twilight || !ReferenceEquals(last, answers)) { continue; } // changed meanwhile: do it again
                Show(built);
                Notice = string.Join(Environment.NewLine, notices);
                return;
            }
        }

        /// <summary>TS's PreviewPlanner always uses the active profile's location, whichever profile is asked for.</summary>
        private static string LocationNotice(ProfileChoice profile, ProfileChoice active) {
            if (profile.IsActive || active == null) { return null; }
            try {
                if (profile.Site()?.IsNear(active.Site()) == true) { return null; }
            } catch (Exception ex) {
                Logger.Debug($"{Prefix} could not compare profile locations: {ex.Message}");
            }
            return $"Target Scheduler plans with the active profile's location ({active.Name}), not {profile.Name}'s. " +
                   $"For a correct plan, make {profile.Name} the active NINA profile.";
        }

        public void Dispose() {
            running?.Cancel();
            unhook?.Invoke();
        }
    }
}
