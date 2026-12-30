using NINA.Astrometry;
using NINA.Core.Enum;
using NINA.Core.Utility;
using NINA.Core.Utility.Notification;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.ViewModel;
using System;
using System.Threading.Tasks;

namespace Nina.Plugin.TargetStatus.MyTargets {

    /// <summary>A position (J2000) taken from elsewhere, with its name if it has one; or why there is none.</summary>
    public sealed record ImportedTarget(string Name, double RaHours, double DecDegrees, string Problem = null) {
        public static ImportedTarget None(string problem) => new(null, 0, 0, problem);
    }

    /// <summary>Takes a position from NINA or a planetarium, and hands one to the Framing Assistant.</summary>
    public interface ITargetExchange {
        ImportedTarget FromFraming();
        ImportedTarget FromMount();
        Task<ImportedTarget> FromPlanetariumAsync();
        /// <summary>Goes to the Framing tab with the target. Null, or what went wrong.</summary>
        /// <param name="rotation">Position angle, degrees.</param>
        Task<string> OpenInFramingAsync(string name, double raHours, double decDegrees, double rotation = 0);
    }

    /// <summary>The same sources as the Framing tab's own buttons. Moves nothing: it only reads the mount's position.</summary>
    public sealed class NinaTargetExchange : ITargetExchange {
        private readonly IProfileService profileService;
        private readonly ITelescopeMediator telescope;
        private readonly IPlanetariumFactory planetariums;
        private readonly IApplicationMediator application;
        private readonly IFramingAssistantVM framing;

        public NinaTargetExchange(IProfileService profileService, ITelescopeMediator telescope, IPlanetariumFactory planetariums, IApplicationMediator application, IFramingAssistantVM framing) {
            this.profileService = profileService;
            this.telescope = telescope;
            this.planetariums = planetariums;
            this.application = application;
            this.framing = framing;
        }

        private static ImportedTarget Of(string name, Coordinates position) {
            var j2000 = position.Transform(Epoch.J2000);
            return new ImportedTarget(string.IsNullOrWhiteSpace(name) ? null : name.Trim(), j2000.RA, j2000.Dec);
        }

        public ImportedTarget FromFraming() {
            // Framing keeps this at the middle of its rectangle, also after a drag; it starts out at 0h, 0°.
            var dso = framing.DSO;
            return dso?.Coordinates is not { } c || (string.IsNullOrWhiteSpace(dso.Name) && c.RA == 0 && c.Dec == 0)
                ? ImportedTarget.None("The Framing tab has no target yet.") : Of(dso.Name, c);
        }

        public ImportedTarget FromMount() {
            var info = telescope.GetInfo();
            return info is not { Connected: true } ? ImportedTarget.None("The mount isn't connected.")
                 : info.Coordinates == null ? ImportedTarget.None("The mount doesn't report its position.") : Of(null, info.Coordinates);
        }

        public async Task<ImportedTarget> FromPlanetariumAsync() {
            string name = "The planetarium";
            try {
                var planetarium = planetariums.GetPlanetarium();
                if (planetarium == null) { return ImportedTarget.None("No planetarium is set in NINA's options."); }
                name = planetarium.Name;
                var target = await Task.Run(() => planetarium.GetTarget());
                return target?.Coordinates == null ? ImportedTarget.None($"{name} didn't give a target.") : Of(target.Name, target.Coordinates);
            } catch (Exception ex) {
                Logger.Warning($"TargetStatus: My targets: no target from {name}: {ex.GetType().Name} {ex.Message}");
                return ImportedTarget.None(ex.GetType().Name switch {
                    "PlanetariumObjectNotSelectedException" => $"No object is selected in {name}.",
                    "PlanetariumFailedToConnect" => $"Couldn't connect to {name}. Is it running, with its remote control or server on?",
                    _ => $"Couldn't get a target from {name}: {ex.Message}",
                });
            }
        }

        public async Task<string> OpenInFramingAsync(string name, double raHours, double decDegrees, double rotation = 0) {
            try {
                var target = new DeepSkyObject(name ?? "", new Coordinates(Angle.ByHours(raHours), Angle.ByDegree(decDegrees), Epoch.J2000), profileService.ActiveProfile?.AstrometrySettings?.Horizon) {
                    RotationPositionAngle = rotation, // Framing turns its rectangle to this
                };
                application.ChangeTab(ApplicationTab.FRAMINGASSISTANT); // first: Framing waits until it is on screen
                System.Windows.Application.Current?.MainWindow?.Activate();
                await framing.SetCoordinates(target);
                return null;
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: My targets: could not open {name} in Framing: {ex}");
                var problem = $"Couldn't open {name} in Framing: {ex.Message}";
                Notification.ShowError(problem); // the page that asked may be out of sight by now
                return problem;
            }
        }
    }
}
