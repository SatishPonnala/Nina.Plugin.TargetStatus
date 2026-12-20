using NINA.Astrometry;
using NINA.Core.Utility;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.ViewModel;
using Nina.Plugin.TargetStatus.Data;
using Nina.Plugin.TargetStatus.Messaging;
using Nina.Plugin.TargetStatus.NightPlanning;
using System;
using System.ComponentModel.Composition;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace Nina.Plugin.TargetStatus.Dockables {

    /// <summary>
    /// Imaging-tab panel: tonight's altitude of the target Target Scheduler is working on (or, before TS says anything, of
    /// the last saved image's target). Read-only: it never touches TS's database for writing or the sequence.
    /// </summary>
    [Export(typeof(NINA.Equipment.Interfaces.ViewModel.IDockableVM))]
    public sealed class AltitudeChartVM : DockableVM, IDisposable {
        private const string Prefix = "TargetStatus: Altitude:";
        private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(1);

        private readonly TsDatabase database = new();
        private readonly NightPlanning.TwilightCalculator twilight = new();
        private readonly MoonCalculator moonCalculator = new();
        private readonly TsMessageListener listener;
        private readonly IImageSaveMediator imageSaveMediator;
        private readonly Timer timer;
        private readonly object gate = new();
        private Subject subject;
        private int generation;

        /// <summary>What to chart: a TS target (looked up in its database) or coordinates from an image.</summary>
        private sealed record Subject(string Title, string ProjectName, string TargetName, Coordinates Coordinates, DateTime? PlanEnd = null);

        [ImportingConstructor]
        public AltitudeChartVM(IProfileService profileService, IMessageBroker messageBroker, IImageSaveMediator imageSaveMediator) : base(profileService) {
            Title = "Target Altitude";
            ImageGeometry = BuildIcon();
            this.imageSaveMediator = imageSaveMediator;

            try {
                listener = new TsMessageListener(messageBroker);
                listener.EventReceived += OnTsEvent;
            } catch (Exception ex) { Logger.Error($"{Prefix} could not subscribe to Target Scheduler messages: {ex}"); }
            try { imageSaveMediator.ImageSaved += OnImageSaved; } catch (Exception ex) { Logger.Error($"{Prefix} could not hook image saved: {ex}"); }
            try { profileService.ProfileChanged += OnProfileChanged; } catch (Exception ex) { Logger.Error($"{Prefix} could not hook profile changed: {ex}"); }

            timer = new Timer(_ => Tick(), null, TickInterval, TickInterval);
            Instance = this;
        }

        /// <summary>Tonight's data for the chart; null until there is a target.</summary>
        private AltitudeNight night;
        public AltitudeNight Night { get => night; private set { night = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(HasNight)); MoonDistance = AltitudeChart.MoonDistance(value, DateTime.Now); } }
        public bool HasNight => night != null;

        /// <summary>Changes every minute, so the view moves its "Now" line.</summary>
        private DateTime now = DateTime.Now;
        public DateTime Now { get => now; private set { now = value; RaisePropertyChanged(); } }

        /// <summary>"Moon 59° away", beside the target's name; kept current every minute.</summary>
        private string moonDistance;
        public string MoonDistance { get => moonDistance; private set { moonDistance = value; RaisePropertyChanged(); } }

        /// <summary>The moon's phase now, for the toggle's icon.</summary>
        private MoonNight moon;
        public MoonNight Moon { get => moon; private set { moon = value; RaisePropertyChanged(); } }

        /// <summary>Whether the chart shows the moon's curve; off until switched on.</summary>
        private bool showMoon;
        public bool ShowMoon { get => showMoon; set { showMoon = value; RaisePropertyChanged(); } }

        private string message = "Waiting for Target Scheduler or a saved image";
        public string Message { get => message; private set { message = value; RaisePropertyChanged(); } }

        private void OnTsEvent(object sender, TsEvent e) {
            if (e.Kind == TsEventKind.TargetStart && e.Target != null) {
                Show(new Subject(Name(e.Target.ProjectName, e.Target.TargetName), e.Target.ProjectName, e.Target.TargetName, null, e.TargetEndTime));
            } else if (e.Kind == TsEventKind.WaitStart && e.Target != null) {
                Show(new Subject(Name(e.Target.ProjectName, e.Target.TargetName) + " (next)", e.Target.ProjectName, e.Target.TargetName, null));
            }
        }

        private void OnImageSaved(object sender, ImageSavedEventArgs e) {
            try {
                var target = e?.MetaData?.Target;
                if (string.IsNullOrEmpty(target?.Name) || target.Coordinates == null) { return; }
                lock (gate) {
                    // Target Scheduler's messages come first; an image only fills in when nothing (or another target) is shown.
                    if (subject != null && string.Equals(subject.TargetName, target.Name, StringComparison.Ordinal)) { return; }
                }
                Show(new Subject(target.Name, null, target.Name, target.Coordinates));
            } catch (Exception ex) {
                Logger.Warning($"{Prefix} could not read the saved image's target: {ex.Message}");
            }
        }

        private void OnProfileChanged(object sender, EventArgs e) {
            lock (gate) { subject = null; generation++; }
            OnUi(() => { Night = null; Message = "Waiting for Target Scheduler or a saved image"; });
        }

        private void Show(Subject next) {
            int mine;
            bool same;
            lock (gate) {
                same = subject != null && night != null && next.Coordinates == null && subject.Coordinates == null
                       && subject.ProjectName == next.ProjectName && subject.TargetName == next.TargetName;
                subject = next;
                mine = same ? generation : ++generation;
            }
            if (same) {
                // TS announces its target before every exposure: only the title and the end of its plan can change.
                OnUi(() => {
                    lock (gate) {
                        if (mine == generation && night != null && (night.Title != next.Title || night.PlanEnd != next.PlanEnd)) { Night = night with { Title = next.Title, PlanEnd = next.PlanEnd }; }
                    }
                });
                return;
            }
            _ = Task.Run(() => Compute(next, mine));
        }

        /// <summary>Keeps the moon distance current; works out the next night once this one is over.</summary>
        private void Tick() {
            Subject current;
            int mine;
            lock (gate) { current = subject; mine = generation; }
            var shown = night;
            if (current != null && shown != null && DateTime.Now > shown.To) { Compute(current, mine); return; }
            OnUi(() => { Now = DateTime.Now; MoonDistance = AltitudeChart.MoonDistance(night, Now); });
        }

        private void Compute(Subject s, int mine) {
            try {
                var profile = profileService.ActiveProfile;
                var site = ProfileSite.Of(profile) ?? throw new InvalidOperationException("the profile has no location");
                double minAlt = 0, maxAlt = 0;
                Coordinates coordinates = s.Coordinates;
                if (coordinates == null) {
                    var sky = database.LoadTargetSky(profile.Id.ToString(), s.ProjectName, s.TargetName);
                    coordinates = new Coordinates(Angle.ByHours(sky.RaHours), Angle.ByDegree(sky.DecDegrees), (Epoch)sky.EpochCode);
                    minAlt = sky.MinAltitude;
                    maxAlt = sky.MaxAltitude;
                }
                var jnow = coordinates.Transform(Epoch.JNOW);
                var at = DateTime.Now;
                var horizon = profile.AstrometrySettings?.Horizon;
                Func<double, double?> horizonAt = horizon == null ? null : az => horizon.GetAltitude(az);
                var result = AltitudeChart.Compute(s.Title, jnow.RA, jnow.Dec, minAlt, maxAlt, site, twilight.NightOf(at, site, TwilightKind.Astronomical),
                                                   at, horizonAt, TargetAltitude.NinaMoon) with { PlanEnd = s.PlanEnd };
                MoonNight phase = null;
                try { phase = moonCalculator.Night(at, at.AddMinutes(10), site); } catch (Exception ex) { Logger.Warning($"{Prefix} no moon phase: {ex.Message}"); }
                OnUi(() => {
                    lock (gate) { if (mine != generation) { return; } }
                    Now = DateTime.Now;
                    Night = result;
                    Moon = phase;
                    Message = null;
                });
            } catch (Exception ex) {
                Logger.Warning($"{Prefix} no chart for {s.Title}: {ex.Message}");
                OnUi(() => {
                    lock (gate) { if (mine != generation) { return; } }
                    Night = null;
                    Message = $"No altitude for {s.Title}: {ex.Message}";
                });
            }
        }

        private static string Name(string project, string target) => string.IsNullOrEmpty(project) ? target : $"{target} ({project})";

        private static void OnUi(Action action) {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) { return; }
            dispatcher.InvokeAsync(() => {
                try { action(); } catch (Exception ex) { Logger.Error($"{Prefix} UI update failed: {ex}"); }
            });
        }

        private static GeometryGroup BuildIcon() {
            // An arc over a horizon line.
            var g = new GeometryGroup();
            g.Children.Add(Geometry.Parse("M0,58 H64 V64 H0 Z"));
            g.Children.Add(Geometry.Parse("M2,54 C14,6 50,6 62,54 L57,54 C46,16 18,16 7,54 Z"));
            g.Freeze();
            return g;
        }

        /// <summary>Set by the constructor so the plugin's Teardown can unsubscribe on NINA shutdown.</summary>
        internal static AltitudeChartVM Instance { get; private set; }

        public void Dispose() {
            Try(() => timer.Dispose());
            Try(() => { if (listener != null) { listener.EventReceived -= OnTsEvent; listener.Dispose(); } });
            Try(() => imageSaveMediator.ImageSaved -= OnImageSaved);
            Try(() => profileService.ProfileChanged -= OnProfileChanged);

            static void Try(Action a) {
                try { a(); } catch (Exception ex) { Logger.Warning($"{Prefix} dispose step failed: {ex.Message}"); }
            }
        }
    }
}
