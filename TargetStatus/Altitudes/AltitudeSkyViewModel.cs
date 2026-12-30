using CommunityToolkit.Mvvm.Input;
using NINA.Astrometry;
using NINA.Core.Utility;
using NINA.Profile.Interfaces;
using Nina.Plugin.TargetStatus.Data;
using Nina.Plugin.TargetStatus.MyTargets;
using Nina.Plugin.TargetStatus.NightPlanning;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RelayCommand = CommunityToolkit.Mvvm.Input.RelayCommand;
using TwilightCalculator = Nina.Plugin.TargetStatus.NightPlanning.TwilightCalculator;

namespace Nina.Plugin.TargetStatus.Altitudes {

    /// <summary>What the tab charts: the active profile's site and custom horizon, and its targets in Target Scheduler.</summary>
    public sealed record AltitudeSource(string ProfileName, ObserverSite Site, Func<double, double?> Horizon, IReadOnlyList<SkyTarget> Targets) {
        /// <summary>Something that couldn't be read, while the rest can still be shown.</summary>
        public string Warning { get; init; }
    }

    /// <summary>
    /// The plugin page's Target Altitudes tab: every Target Scheduler target's altitude on a chosen night, active or not,
    /// with each one's imaging window. Read-only. UI thread only, except inside Task.Run.
    /// </summary>
    public sealed class AltitudeSkyViewModel : BaseINPC, IDisposable {
        private const string Prefix = "TargetStatus: Altitudes:";

        private readonly Func<AltitudeSource> load;
        private readonly TwilightCalculator twilightCalculator;
        private readonly MoonCalculator moonCalculator;
        private readonly Func<DateTime, ObserverSite, SkyPosition> moonPosition;
        private readonly Func<DateTime, ObserverSite, double> sunAltitude;
        private readonly Func<DateTime, double, double> siderealTime;
        private readonly Func<DateTime> now;
        private readonly Func<ObserverSite, IFilterRules> filterRules;
        private Action unhook;
        private bool activated;
        private int generation;

        public AltitudeSkyViewModel(Func<AltitudeSource> load, TwilightCalculator twilightCalculator, MoonCalculator moonCalculator,
                                    Func<DateTime, ObserverSite, SkyPosition> moonPosition, Func<DateTime, ObserverSite, double> sunAltitude,
                                    Func<DateTime> now = null, Func<DateTime, double, double> siderealTime = null,
                                    Func<ObserverSite, IFilterRules> filterRules = null) {
            this.filterRules = filterRules; // null: darkness from the sun, no moon avoidance
            this.load = load;
            this.twilightCalculator = twilightCalculator;
            this.moonCalculator = moonCalculator; // null: no moon curve or phase
            this.moonPosition = moonPosition;
            this.sunAltitude = sunAltitude;
            this.siderealTime = siderealTime;
            this.now = now ?? (() => DateTime.Now);
            evening = CurrentNight();

            TonightCommand = new RelayCommand(() => Evening = this.now().Date); // today's date, also before noon
            PreviousCommand = new RelayCommand(() => Evening = Evening.AddDays(-1));
            NextCommand = new RelayCommand(() => Evening = Evening.AddDays(1));
            RefreshCommand = new AsyncRelayCommand(ComputeAsync);
            ClearPinsCommand = new RelayCommand(ClearPins);
            OpenInFramingCommand = new AsyncRelayCommand(() => OpenInFramingAsync(Spotlight));
            ImportCommand = new AsyncRelayCommand(() => MyTargets?.ImportAllAsync() ?? Task.CompletedTask);
            ExportCommand = new AsyncRelayCommand(ExportAsync);
            ReverseCommand = new RelayCommand(() => Descending = !Descending);
            AddCategoryCommand = new RelayCommand(() => AddCategory(selected?.Id));
            RenameCategoryCommand = new RelayCommand(() => BeginRename(selected), () => selected != null);
            Calendar = new MoonCalendarViewModel(() => sky?.Site, moonCalculator, moonPosition, sunAltitude, date => Evening = date, this.now);
        }

        public static AltitudeSkyViewModel ForNina(IProfileService profileService, ITargetExchange exchange) {
            var store = new MyTargetStore();
            AltitudeSource Load() {
                var profile = profileService.ActiveProfile ?? throw new InvalidOperationException("No NINA profile is active.");
                var site = ProfileSite.Of(profile) ?? throw new InvalidOperationException("The active profile has no location.");
                var horizon = profile.AstrometrySettings?.Horizon;
                var mine = store.Load().Select(ToSkyTarget).ToList();
                var targets = new List<SkyTarget>();
                string warning = null;
                try {
                    targets.AddRange(new TsDatabase().LoadSkyTargets(profile.Id.ToString()).Select(ToSkyTarget));
                } catch (TsDatabaseException ex) when (mine.Count > 0) {
                    Logger.Warning($"{Prefix} only your own targets are shown: {ex.Message}");
                    warning = $"Only your own targets are shown. {ex.Message}";
                }
                targets.AddRange(mine);
                return new AltitudeSource(profile.Name, site, horizon == null ? null : az => horizon.GetAltitude(az), targets) { Warning = warning };
            }

            var vm = new AltitudeSkyViewModel(Load, new TwilightCalculator(), new MoonCalculator(), TargetAltitude.NinaMoon,
                (t, s) => AstroUtil.GetSunAltitude(t, new ObserverInfo { Latitude = s.Latitude, Longitude = s.Longitude, Elevation = s.Elevation }),
                filterRules: site => TsFilterRules.TryCreate(site)) { Categories = TargetCategories.ForNina() };
            EventHandler changed = (_, _) => System.Windows.Application.Current?.Dispatcher.InvokeAsync(vm.OnProfileChanged);
            profileService.ProfileChanged += changed;
            vm.unhook = () => profileService.ProfileChanged -= changed;
            var catalogue = new ObjectCatalogue();
            vm.Use(new MyTargetsViewModel(store, catalogue.Find, exchange));
            return vm;
        }

        /// <summary>The user's own targets, for their window; null where they aren't available.</summary>
        public MyTargetsViewModel MyTargets { get; private set; }

        internal void Use(MyTargetsViewModel myTargets) {
            MyTargets = myTargets;
            myTargets.Scheduled = () => sky == null ? Array.Empty<ImportedTarget>() : sky.Targets.Where(t => !t.Target.IsMine).Select(t => ToImported(t.Target)).ToList();
            myTargets.Changed += (name, added) => {
                if (name == null) { if (activated) { _ = ComputeAsync(); } return; } // several: pinning them all would crowd the chart
                // A new target is pinned, so it is seen at once.
                pins.RemoveAll(p => p.Name == name && p.Project == MyProject);
                if (added) {
                    AddPin(name, MyProject);
                    var target = new SkyTarget(name, MyProject, 0, 0) { IsMine = true };
                    if (!Categories.IsTicked(target)) { ChangeCategories(() => Categories.Tick(new[] { target }, true)); }
                }
                ApplyPins();
                if (activated) { _ = ComputeAsync(); }
            };
        }

        /// <summary>Goes to NINA's Framing tab with a target, at its rotation in Target Scheduler.</summary>
        internal async Task OpenInFramingAsync(AltitudeRow row) {
            if (row == null || MyTargets == null) { return; }
            var t = row.Target;
            var j2000 = J2000(t);
            if (await MyTargets.FrameAsync(t.Name, j2000.RA, j2000.Dec, t.Rotation) is { } problem) { Error = problem; }
        }

        private static Coordinates J2000(SkyTarget t) =>
            new Coordinates(Angle.ByHours(t.CatalogRaHours), Angle.ByDegree(t.CatalogDecDegrees), (Epoch)t.EpochCode).Transform(Epoch.J2000);

        private static ImportedTarget ToImported(SkyTarget t) {
            var position = J2000(t);
            return new ImportedTarget(t.Name, position.RA, position.Dec) { Rotation = t.Rotation };
        }

        /// <summary>Saves the ticked targets, Target Scheduler's and the user's own, in the order of the tree.</summary>
        private async Task ExportAsync() {
            if (MyTargets == null) { return; }
            var ticked = rows.Where(r => r.IsTicked).Select(r => ToImported(r.Target)).ToList();
            Error = ticked.Count == 0 ? "Tick the targets to export first." : await MyTargets.ExportAsync(ticked) ?? sourceWarning;
        }

        /// <summary>Deletes one of the user's own targets; Target Scheduler's are never touched.</summary>
        internal void Delete(AltitudeRow row) {
            if (row is not { IsMine: true } || MyTargets == null) { return; }
            if (MyTargets.Delete(row.Name) is { } problem) { Error = problem; }
        }

        /// <summary>Where Target Scheduler's targets have their project.</summary>
        internal const string MyProject = "My target";

        /// <summary>One of the user's own, precessed to today by NINA. It has no exposure templates, so it needs full darkness.</summary>
        internal static SkyTarget ToSkyTarget(MyTarget t) {
            var jnow = new Coordinates(Angle.ByHours(t.RaHours), Angle.ByDegree(t.DecDegrees), Epoch.J2000).Transform(Epoch.JNOW);
            return new SkyTarget(t.Name, MyProject, jnow.RA, jnow.Dec) {
                IsMine = true, MinAltitude = t.MinAltitude, UseCustomHorizon = true, CatalogRaHours = t.RaHours, CatalogDecDegrees = t.DecDegrees, Rotation = t.Rotation,
            };
        }

        /// <summary>TS's row, precessed to today by NINA, with why TS won't image it if it is switched off.</summary>
        internal static SkyTarget ToSkyTarget(TsSkyTarget r) {
            var jnow = new Coordinates(Angle.ByHours(r.RaHours), Angle.ByDegree(r.DecDegrees), (Epoch)r.EpochCode).Transform(Epoch.JNOW);
            return new SkyTarget(r.Name, r.ProjectName, jnow.RA, jnow.Dec) {
                Inactive = InactiveReason(r.TargetActive, r.ProjectState), MinAltitude = r.MinAltitude, MaxAltitude = r.MaxAltitude,
                UseCustomHorizon = r.UseCustomHorizon, HorizonOffset = r.HorizonOffset, MeridianWindowMinutes = r.MeridianWindowMinutes,
                MinimumMinutes = r.MinimumMinutes, Twilight = (TwilightLevel)Math.Clamp(r.TwilightLevel ?? 0, 0, 3),
                CatalogRaHours = r.RaHours, CatalogDecDegrees = r.DecDegrees, EpochCode = r.EpochCode, Rotation = r.Rotation, Filters = ToFilterPlans(r.Filters),
            };
        }

        /// <summary>Labelled by filter, with the template's name too where the same filter appears twice.</summary>
        internal static List<FilterPlan> ToFilterPlans(IReadOnlyList<TsFilterPlan> plans) {
            var repeated = plans.GroupBy(p => p.FilterName).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            return plans.Select(p => new FilterPlan(p.FilterName, p.TemplateName) {
                Label = repeated.Contains(p.FilterName) ? $"{p.FilterName} · {p.TemplateName}" : p.FilterName,
                Twilight = (TwilightLevel)Math.Clamp(p.TwilightLevel, 0, 3), MinutesOffset = p.MinutesOffset, MoonAvoidance = p.MoonAvoidanceEnabled,
                MoonSeparation = p.MoonAvoidanceSeparation, MoonWidth = p.MoonAvoidanceWidth, MoonRelaxScale = p.MoonRelaxScale,
                MoonRelaxMaxAltitude = p.MoonRelaxMaxAltitude, MoonRelaxMinAltitude = p.MoonRelaxMinAltitude, MoonDownEnabled = p.MoonDownEnabled,
            }).ToList();
        }

        internal static string InactiveReason(bool targetActive, int projectState) => projectState switch {
            0 => "draft project",
            2 => "project inactive",
            3 => "project closed",
            _ when !targetActive => "target disabled",
            _ => null,
        };

        /// <summary>The evening the tab opens on, that of the night under way: yesterday's until noon.</summary>
        private DateTime CurrentNight() {
            var t = now();
            return (t.Hour < 12 ? t.AddDays(-1) : t).Date;
        }

        #region Inputs

        private DateTime evening;
        public DateTime Evening {
            get => evening;
            set {
                if (evening == value.Date) { return; }
                evening = value.Date;
                RaiseEvening();
                if (activated) { _ = ComputeAsync(); }
            }
        }

        /// <summary>"2026-12-29 ▾", for the button that opens the calendar.</summary>
        public string EveningText => $"{evening:yyyy-MM-dd}  ▾";

        private void RaiseEvening() {
            RaisePropertyChanged(nameof(Evening));
            RaisePropertyChanged(nameof(EveningText));
        }

        /// <summary>The moon calendar, to pick the evening from.</summary>
        public MoonCalendarViewModel Calendar { get; }

        public IReadOnlyList<SortChoice> SortChoices { get; } = new[] {
            new SortChoice(AltitudeSort.Status, "Enabled first", "enabled first, each A to Z", "disabled first, each A to Z"),
            new SortChoice(AltitudeSort.Name, "Name", "A to Z", "Z to A"),
            new SortChoice(AltitudeSort.Project, "Project", "A to Z", "Z to A"),
            new SortChoice(AltitudeSort.WindowStart, "Window start", "earliest first", "latest first"),
            new SortChoice(AltitudeSort.WindowLength, "Window length", "shortest first", "longest first") { StartsDescending = true },
            new SortChoice(AltitudeSort.Transit, "Transit time", "earliest first", "latest first"),
            new SortChoice(AltitudeSort.Altitude, "Highest altitude", "lowest first", "highest first") { StartsDescending = true },
        };

        private SortChoice sort;
        public SortChoice Sort {
            get => sort ??= SortChoices[0];
            set {
                if (value == null || value == Sort) { return; }
                sort = value;
                descending = value.StartsDescending;
                RaisePropertyChanged();
                RaiseDirection();
                Arrange();
            }
        }

        private bool descending;
        public bool Descending { get => descending; set { if (descending == value) { return; } descending = value; RaiseDirection(); Arrange(); } }
        public string DirectionText => descending ? "▼" : "▲";
        public string DirectionToolTip => $"{(descending ? "Descending" : "Ascending")}: {(descending ? Sort.Descending : Sort.Ascending)}. Click to reverse.";
        public RelayCommand ReverseCommand { get; }

        private void RaiseDirection() {
            RaisePropertyChanged(nameof(Descending));
            RaisePropertyChanged(nameof(DirectionText));
            RaisePropertyChanged(nameof(DirectionToolTip));
        }

        private bool showInactive = true;
        /// <summary>Targets Target Scheduler won't image: disabled, or in a project that isn't active. Dimmed and dashed.</summary>
        public bool ShowInactive { get => showInactive; set { if (showInactive == value) { return; } showInactive = value; RaisePropertyChanged(); Arrange(); } }

        private bool showMoon = true;
        public bool ShowMoon { get => showMoon; set { if (showMoon == value) { return; } showMoon = value; RaisePropertyChanged(); } }

        public RelayCommand TonightCommand { get; }
        public RelayCommand PreviousCommand { get; }
        public RelayCommand NextCommand { get; }
        public AsyncRelayCommand RefreshCommand { get; }
        public RelayCommand ClearPinsCommand { get; }
        /// <summary>Goes to Framing with the target in the spotlight.</summary>
        public AsyncRelayCommand OpenInFramingCommand { get; }
        /// <summary>Adds the targets of Stellarium observing lists, or of files NINA saved, to the user's own.</summary>
        public AsyncRelayCommand ImportCommand { get; }
        /// <summary>Exports the ticked targets to an observing list for Stellarium.</summary>
        public AsyncRelayCommand ExportCommand { get; }

        #endregion

        #region Outputs

        private AltitudeSky sky;
        public AltitudeSky Sky { get => sky; private set { sky = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(HasSky)); RaisePropertyChanged(nameof(NightText)); RaisePropertyChanged(nameof(Moon)); RaisePropertyChanged(nameof(RulesNote)); } }
        public bool HasSky => sky != null;
        /// <summary>While a peak is dragged, the moon of the evening reached, a moment behind.</summary>
        public MoonNight Moon => preview != null ? dragMoon : sky?.Moon;

        private string profileName;

        /// <summary>"Home · Fri 25 Dec 2026 · dark 18:40 – 05:52".</summary>
        public string NightText {
            get {
                if (sky == null) { return null; }
                string head = $"{profileName} · {preview?.Evening ?? sky.Evening:ddd d MMM yyyy}";
                return (preview?.Twilight ?? sky.Twilight).Astronomical is { } dark ? $"{head} · dark {dark.Dusk:HH:mm} – {dark.Dawn:HH:mm}" : $"{head} · no astronomical darkness";
            }
        }

        private IReadOnlyList<AltitudeRow> rows = Array.Empty<AltitudeRow>();
        /// <summary>The targets shown, numbered in the chosen order.</summary>
        public IReadOnlyList<AltitudeRow> Rows { get => rows; private set { rows = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(Summary)); } }

        /// <summary>"18 targets · 11 with a window · 4 inactive".</summary>
        public string Summary {
            get {
                if (sky == null) { return null; }
                int inactive = sky.Targets.Count(t => !t.Target.IsActive);
                int windows = rows.Count(r => r.Night.HasWindow);
                int mine = rows.Count(r => r.IsMine), unticked = rows.Count(r => !r.IsTicked);
                string hidden = !showInactive && inactive > 0 ? $" · {inactive} inactive hidden" : inactive > 0 ? $" · {inactive} inactive" : "";
                return $"{rows.Count} target{(rows.Count == 1 ? "" : "s")} · {windows} with an imaging window{hidden}{(unticked > 0 ? $" · {unticked} unticked" : "")}{(mine > 0 ? $" · {mine} your own" : "")}";
            }
        }

        private AltitudeRow hovered;
        /// <summary>The row under the pointer, in the list or the strip.</summary>
        public AltitudeRow Hovered { get => hovered; set { if (hovered == value) { return; } hovered = value; RaisePropertyChanged(); RaiseSpotlight(); } }

        /// <summary>How many targets can be pinned to the chart at once; pinning one more lets the oldest go.</summary>
        public const int MaxPins = 6;

        /// <summary>The pinned targets, oldest first, each with its colour slot. Kept by name, so they survive another night or order.</summary>
        private readonly List<(string Name, string Project, int Slot)> pins = new();

        /// <summary>The pinned targets that are in the list, in the order they were pinned.</summary>
        public IReadOnlyList<AltitudeRow> Pinned => pins.Select(p => rows.FirstOrDefault(r => Is(r.Target, p))).Where(r => r != null).ToList();
        public bool HasPins => pins.Count > 0;

        /// <summary>The target described beside the chart: the hovered one, else the last one pinned.</summary>
        public AltitudeRow Spotlight => hovered ?? Pinned.LastOrDefault();
        public bool HasSpotlight => Spotlight != null;

        private void RaiseSpotlight() {
            RaisePropertyChanged(nameof(Spotlight));
            RaisePropertyChanged(nameof(HasSpotlight));
        }

        /// <summary>Pins a target to the chart, or unpins it if it is pinned already. Pinning ticks it, as it couldn't be seen otherwise.</summary>
        public void Toggle(AltitudeRow row) {
            if (row == null) { return; }
            if (!row.IsTicked) { Tick(new[] { row }, true); }
            int i = pins.FindIndex(p => Is(row.Target, p));
            if (i >= 0) {
                pins.RemoveAt(i);
            } else {
                AddPin(row.Target.Name, row.Target.Project);
            }
            ApplyPins();
        }

        private void AddPin(string name, string project) {
            if (pins.Count >= MaxPins) { pins.RemoveAt(0); }
            int slot = Enumerable.Range(0, MaxPins).First(s => pins.All(p => p.Slot != s));
            pins.Add((name, project, slot));
        }

        public void ClearPins() {
            pins.Clear();
            ApplyPins();
        }

        private static bool Is(SkyTarget t, (string Name, string Project, int Slot) pin) => t.Name == pin.Name && t.Project == pin.Project;

        /// <summary>Expanded targets, by name, so they stay expanded through another night or order.</summary>
        private readonly HashSet<(string, string)> expanded = new();

        private IReadOnlyList<object> lines = Array.Empty<object>();
        /// <summary>The tree and the strip, row by row: each category, then while it is open the categories in it and its targets, each with its filters while it is expanded.</summary>
        public IReadOnlyList<object> Lines { get => lines; private set { lines = value; RaisePropertyChanged(); } }

        /// <summary>Shows or hides a target's filters.</summary>
        public void ToggleExpanded(AltitudeRow row) {
            if (row == null || !row.HasFilters) { return; }
            var key = (row.Target.Name, row.Target.Project);
            if (!expanded.Remove(key)) { expanded.Add(key); }
            ApplyExpanded();
        }

        private void ApplyExpanded() {
            foreach (var r in rows) { r.IsExpanded = r.HasFilters && expanded.Contains((r.Target.Name, r.Target.Project)); }
            var list = new List<object>();
            void Add(CategoryRow category) {
                list.Add(category);
                if (!category.IsOpen) { return; }
                category.Categories.ForEach(Add);
                foreach (var r in category.Targets) {
                    list.Add(r);
                    if (r.IsExpanded) { list.AddRange(r.Filters); }
                }
            }
            tree.ForEach(Add);
            Lines = list;
        }

        #region Categories

        /// <summary>The user's categories; in memory only, unless replaced.</summary>
        internal TargetCategories Categories { get; set; } = new(null);

        private List<CategoryRow> tree = new();
        /// <summary>Every category, down the tree, also those in closed ones.</summary>
        public IReadOnlyList<CategoryRow> AllCategories => tree.SelectMany(c => c.WithSubcategories()).ToList();

        /// <summary>Adds a category in the selected one, or at the top, and starts typing its name.</summary>
        public RelayCommand AddCategoryCommand { get; }
        public RelayCommand RenameCategoryCommand { get; }

        private CategoryRow selected;
        /// <summary>The category the icons above the tree work on; null for none.</summary>
        public CategoryRow SelectedCategory {
            get => selected;
            set {
                if (selected == value) { return; }
                if (selected != null) { selected.IsSelected = false; }
                selected = value;
                if (selected != null) { selected.IsSelected = true; }
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(CanDeleteCategory));
                RenameCategoryCommand.NotifyCanExecuteChanged();
            }
        }
        public bool CanDeleteCategory => selected != null && !TargetCategories.IsBuiltIn(selected.Id);

        /// <summary>Changes the categories; the chart's error line says so if they can't be saved.</summary>
        private bool ChangeCategories(Action change) {
            try { change(); return true; } catch (Exception ex) {
                Logger.Error($"{Prefix} the categories couldn't be saved: {ex}");
                Error = $"The categories couldn't be saved: {ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// Adds a category, with targets moved into it if any are given, and starts typing its name. For Target Scheduler's targets it is
        /// made in their category; of a mixture only the user's own are moved.
        /// </summary>
        public void AddCategory(string parent, IEnumerable<AltitudeRow> targets = null) {
            var moved = targets?.Select(r => r.Target).ToList();
            if (moved?.Count > 0 && moved.All(t => !t.IsMine)) { parent = TargetCategories.SchedulerId; }
            string id = null;
            if (sky == null || !ChangeCategories(() => {
                id = Categories.Add(parent);
                if (moved != null) { Categories.Move(moved, id); }
            })) { return; }
            Arrange();
            var row = AllCategories.First(c => c.Id == id);
            Reveal(row.Parent);
            SelectedCategory = row;
            BeginRename(row);
        }

        public void BeginRename(CategoryRow row) {
            if (row == null) { return; }
            foreach (var c in AllCategories) { c.IsEditing = c == row; }
        }

        /// <param name="save">False leaves the name as it was, as does an empty one.</param>
        public void EndRename(CategoryRow row, bool save) {
            if (row is not { IsEditing: true }) { return; }
            string name = row.EditText?.Trim();
            row.IsEditing = false;
            if (save && !string.IsNullOrEmpty(name) && name != row.Name && ChangeCategories(() => Categories.Rename(row.Id, name))) { Arrange(); }
        }

        /// <summary>Deletes a category of the user's; its targets are kept.</summary>
        public void DeleteCategory(CategoryRow row) {
            if (row == null || TargetCategories.IsBuiltIn(row.Id)) { return; }
            if (ChangeCategories(() => Categories.Delete(row.Id))) { Arrange(); }
        }

        public void MoveTo(IEnumerable<AltitudeRow> targets, string category) {
            var moved = targets.Select(r => r.Target).ToList();
            if (ChangeCategories(() => Categories.Move(moved, category))) { Arrange(); }
        }

        /// <summary>Why a target can't go to a category; null when it can.</summary>
        public string WhyNot(AltitudeRow target, CategoryRow category) =>
            Categories.Allows(category.Id, target.Target) ? null
            : target.IsMine ? "Only Target Scheduler's own targets can be here" : "It belongs to a Target Scheduler project, so it stays in that category";

        public void ToggleOpen(CategoryRow row) {
            if (!ChangeCategories(() => Categories.Open(new[] { row.Id }, !row.IsOpen))) { return; }
            row.IsOpen = !row.IsOpen;
            ApplyExpanded();
        }

        /// <summary>Opens a category and those around it.</summary>
        public void Reveal(CategoryRow row) {
            var closed = new List<CategoryRow>();
            for (; row != null; row = row.Parent) { if (!row.IsOpen) { closed.Add(row); } }
            if (closed.Count == 0 || !ChangeCategories(() => Categories.Open(closed.Select(c => c.Id), true))) { return; }
            closed.ForEach(c => c.IsOpen = true);
            ApplyExpanded();
        }

        /// <summary>Ticks every target in a category, or unticks them if all are ticked.</summary>
        public void ToggleTicked(CategoryRow row) => Tick(row.AllTargets.ToList(), row.IsTicked != true);
        public void ToggleTicked(AltitudeRow row) => Tick(new[] { row }, !row.IsTicked);

        /// <summary>Shows targets on the charts, or takes them off, with their pins. The rows stay the same ones.</summary>
        private void Tick(IReadOnlyList<AltitudeRow> targets, bool ticked) {
            if (targets.Count == 0 || !ChangeCategories(() => Categories.Tick(targets.Select(r => r.Target), ticked))) { return; }
            foreach (var r in targets) { r.IsTicked = ticked; }
            foreach (var c in AllCategories) { c.RaiseTicked(); }
            if (!ticked) { pins.RemoveAll(p => targets.Any(r => Is(r.Target, p))); }
            ApplyPins();
            RaisePropertyChanged(nameof(Rows));
            RaisePropertyChanged(nameof(Summary));
        }

        #endregion

        private void ApplyPins() {
            foreach (var r in rows) { r.Pin = pins.FirstOrDefault(p => Is(r.Target, p)) is { Name: not null } p ? p.Slot : -1; }
            RaisePropertyChanged(nameof(Pinned));
            RaisePropertyChanged(nameof(HasPins));
            RaiseSpotlight();
        }

        #region Dragging a peak to another date

        private bool dragging;
        private bool recompute;       // a computation was stopped by the drag, or asked for during it
        private int drag;             // which drag it is
        private int following;        // the drag FollowAsync is working for; 0: none
        private Func<double, double?> horizon; // of the night on the chart
        private MoonNight dragMoon;

        private PeakPreview preview;
        /// <summary>The curve being dragged, kept after the drag until its night is worked out; null otherwise.</summary>
        public PeakPreview Preview {
            get => preview;
            private set {
                if (preview == value) { return; }
                bool toggled = (preview == null) != (value == null);
                preview = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(NightText));
                if (toggled) { RaisePropertyChanged(nameof(Moon)); }
            }
        }

        /// <summary>Starts dragging a target's peak from the night on the chart, and pins the target, so it stays drawn afterwards. Until it ends only the date and this curve change.</summary>
        public bool BeginPeakDrag(AltitudeRow row) {
            if (row == null || sky == null || preview != null) { return false; }
            generation++; // whatever is being worked out would replace the chart during the drag
            recompute = IsBusy;
            IsBusy = false;
            Progress = null;
            dragging = true;
            drag++;
            dragMoon = sky.Moon;
            if (!row.IsPinned) { Toggle(row); }
            Preview = new PeakPreview(row, WithNight(row, row.Night), sky.Evening, sky.Twilight, AltitudeSkyCalculator.PeakOn(sky, row.Target, 0), !sky.HasMoonAvoidance && AvoidsMoon(row));
            if (evening != sky.Evening) { evening = sky.Evening; recompute = true; RaiseEvening(); }
            return true;
        }

        /// <summary>Goes to the date on which the target peaks this much later (or earlier) than on the night on the chart.</summary>
        public void MovePeak(TimeSpan moved) {
            if (!dragging) { return; }
            int days = AltitudeSkyCalculator.DaysFor(moved);
            if (sky.Evening.AddDays(days) == evening) { return; }
            ShowPeak(preview.Row, days, preview.Twilight);
            _ = FollowAsync(drag);
        }

        /// <summary>Ends the drag and works out every target on the date reached.</summary>
        public Task EndPeakDrag() {
            if (!dragging) { return Task.CompletedTask; }
            dragging = false;
            if (evening != sky.Evening || recompute) { return ComputeAsync(); }
            Preview = null;
            return Task.CompletedTask;
        }

        private static AltitudeRow WithNight(AltitudeRow row, TargetNight night) => new(row.Number, night) { Pin = row.Pin };
        private static bool AvoidsMoon(AltitudeRow row) => row.Target.Filters.Any(f => f.MoonAvoidance);

        /// <param name="twilight">With the chart's dates.</param>
        private void ShowPeak(AltitudeRow row, int days, NightTwilight twilight) {
            var night = AltitudeSkyCalculator.OnDate(sky, row.Target, days, AltitudeSkyCalculator.Shifted(twilight, days), horizon);
            var date = sky.Evening.AddDays(days);
            if (evening != date) { evening = date; RaiseEvening(); }
            Preview = new PeakPreview(row, WithNight(row, night), date, twilight, AltitudeSkyCalculator.PeakOn(sky, row.Target, days), filterRules != null && AvoidsMoon(row));
        }

        /// <summary>
        /// Follows the drag in the background, one date at a time, skipping those passed meanwhile: each date's twilight and moon, and once
        /// the pointer rests, the target's windows by the full rules, whose moon avoidance is too slow to follow the mouse.
        /// </summary>
        private async Task FollowAsync(int mine) {
            if (following == mine) { return; }
            following = mine;
            bool On(DateTime date) => dragging && drag == mine && evening == date;
            try {
                var (night, target, land) = (sky, preview.Row.Target, horizon);
                IFilterRules rules = null; // its own: they aren't safe to share with a computation still running
                while (dragging && drag == mine) {
                    var date = evening;
                    int days = (date - night.Evening).Days;
                    var (twilight, moon) = await Task.Run(() => {
                        var tw = twilightCalculator.NightOf(date.AddHours(12), night.Site, TwilightKind.Civil);
                        var (from, to) = AltitudeSkyCalculator.Range(date, tw);
                        try { return (tw, moonCalculator?.Night(from, to, night.Site)); } catch (Exception) { return (tw, null); } // logged when the night is worked out
                    });
                    if (!dragging || drag != mine) { return; }
                    dragMoon = moon;
                    RaisePropertyChanged(nameof(Moon));
                    ShowPeak(preview.Row, (evening - night.Evening).Days, AltitudeSkyCalculator.Shifted(twilight, -days));
                    if (!On(date)) { continue; }
                    await Task.Delay(150);
                    if (!On(date)) { continue; }
                    var full = await Task.Run(() => AltitudeSkyCalculator.OnDate(night, target, days, twilight, land, moonPosition, t => sunAltitude(t, night.Site),
                                                                                  rules ??= filterRules?.Invoke(night.Site)));
                    if (!On(date)) { continue; }
                    Preview = preview with { Shown = WithNight(preview.Row, full), MoonPending = false };
                    break;
                }
                if (following == mine) { following = 0; }
            } catch (Exception ex) {
                // Not tried again during this drag.
                Logger.Warning($"{Prefix} the drag shows no exact twilight or moon avoidance: {ex.Message}");
            }
        }

        #endregion

        private string progress;
        /// <summary>What is still being worked out, such as moon avoidance.</summary>
        public string Progress { get => progress; private set { progress = value; RaisePropertyChanged(); } }

        /// <summary>Whose rules decided the filters' windows.</summary>
        public string RulesNote => sky == null ? null
            : sky.RulesSource == null ? "Target Scheduler's own darkness and moon avoidance rules couldn't be used (NINA's log says why), so moon avoidance isn't shown and darkness comes from the sun's altitude."
            : sky.HasMoonAvoidance || !sky.Targets.Any(t => t.Target.Filters.Any(f => f.MoonAvoidance))
                ? $"Darkness and moon avoidance per filter: {sky.RulesSource}'s own rules."
                : $"Darkness per filter: {sky.RulesSource}'s own rules. Moon avoidance comes next.";

        private bool isBusy;
        public bool IsBusy { get => isBusy; private set { isBusy = value; RaisePropertyChanged(); } }

        private string sourceWarning; // about the targets on the chart; stays when another message goes
        private string error;
        public string Error { get => error; private set { error = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(HasError)); } }
        public bool HasError => !string.IsNullOrEmpty(error);

        public string Caveat =>
            "Green is when Target Scheduler could image the target: within its project's altitude limits, above the custom horizon (plus its offset) " +
            "if the project uses it, inside the meridian window if one is set, dark enough and clear of the moon for at least one of its exposure " +
            "templates, and for at least the project's minimum time. + opens a target's filters, each with its own window. Humidity and completed " +
            "exposure plans aren't drawn, so TS may still pass a target over. " +
            "Dashed: targets TS won't image (disabled, or in a project that isn't active). " +
            "Blue: your own targets, which TS doesn't know; their window is above their minimum altitude and the custom horizon, in full darkness, without moon avoidance.";

        #endregion

        /// <summary>The tab was shown. The first time, works out tonight.</summary>
        public void Activate() {
            if (activated) { return; }
            activated = true;
            _ = ComputeAsync();
        }

        internal void OnProfileChanged() {
            if (activated) { _ = ComputeAsync(); }
        }

        /// <summary>
        /// Works out the night in two passes when Target Scheduler's rules are there: first without moon avoidance (quick), shown
        /// at once, then with it, which asks TS about the moon and takes a few seconds.
        /// </summary>
        internal async Task ComputeAsync() {
            if (dragging) { recompute = true; return; } // when the drag ends
            int mine = ++generation;
            var date = Evening;
            IsBusy = true;
            Progress = null;
            try {
                var (source, night, moon, rules) = await Task.Run(() => {
                    var src = load();
                    var tw = twilightCalculator.NightOf(date.AddHours(12), src.Site, TwilightKind.Civil);
                    var (from, to) = AltitudeSkyCalculator.Range(date, tw);
                    MoonNight m = null;
                    try { m = moonCalculator?.Night(from, to, src.Site); } catch (Exception ex) { Logger.Warning($"{Prefix} no moon: {ex.Message}"); }
                    return (src, tw, m, filterRules?.Invoke(src.Site));
                });
                if (mine != generation) { return; }
                AltitudeSky Run(IFilterRules r) => AltitudeSkyCalculator.Compute(date, source.Targets, source.Site, night, moon, source.Horizon, moonPosition,
                                                                               t => sunAltitude(t, source.Site), siderealTime, r);
                bool moonLater = rules != null && source.Targets.Any(t => t.Filters.Any(f => f.MoonAvoidance));
                var first = await Task.Run(() => Run(moonLater ? new WithoutMoon(rules) : rules));
                if (mine != generation) { return; }
                profileName = source.ProfileName;
                Error = sourceWarning = first.Targets.Count == 0 ? "Target Scheduler has no targets with coordinates for the active profile." : source.Warning;
                horizon = source.Horizon;
                Sky = first;
                Arrange();
                if (!moonLater) { return; }

                Progress = $"Checking moon avoidance with {rules.Source}…";
                var full = await Task.Run(() => Run(rules));
                if (mine != generation) { return; }
                Sky = full;
                Arrange();
            } catch (Exception ex) {
                if (mine != generation) { return; }
                Logger.Error($"{Prefix} could not work out {date:yyyy-MM-dd}: {ex}");
                Error = $"The altitudes could not be worked out: {ex.Message}";
            } finally {
                if (mine == generation) { IsBusy = false; Progress = null; Preview = null; }
            }
        }

        /// <summary>Numbers and orders the rows again; pinned targets stay pinned.</summary>
        private void Arrange() {
            if (sky == null) { return; }
            hovered = null;
            Preview = null;
            tree = CategoryRow.Build(Categories, AltitudeRow.Build(sky.Targets, Sort.Sort, showInactive, descending));
            SelectedCategory = selected == null ? null : AllCategories.FirstOrDefault(c => c.Id == selected.Id);
            Rows = tree.SelectMany(c => c.AllTargets).ToList();
            RaisePropertyChanged(nameof(Hovered));
            ApplyExpanded();
            ApplyPins();
        }

        public void Dispose() => unhook?.Invoke();
    }
}
