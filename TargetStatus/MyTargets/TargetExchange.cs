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
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Nina.Plugin.TargetStatus.MyTargets {

    /// <summary>A position (J2000) taken from elsewhere, with its name if it has one; or why there is none.</summary>
    public sealed record ImportedTarget(string Name, double RaHours, double DecDegrees, string Problem = null) {
        /// <summary>The frame's position angle, degrees; 0 where there is no frame.</summary>
        public double Rotation { get; init; }
        public static ImportedTarget None(string problem) => new(null, 0, 0, problem);
    }

    /// <summary>Takes a position from NINA or a planetarium, and hands one to the Framing Assistant.</summary>
    public interface ITargetExchange {
        ImportedTarget FromFraming();
        ImportedTarget FromMount();
        Task<ImportedTarget> FromPlanetariumAsync();
        /// <summary>Asks for files with targets; none when cancelled.</summary>
        /// <param name="lists">Shows observing lists first.</param>
        IReadOnlyList<string> PickFiles(bool lists = false);
        /// <summary>Shows what an import did, until it is closed.</summary>
        void Show(ImportSummary summary);
        /// <summary>Asks where to save an observing list for Stellarium; null when cancelled.</summary>
        string PickListToSave();
        /// <summary>Says that something was done, where the page itself has no place for it.</summary>
        void Tell(string message);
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
            // The rectangle is the frame as it is drawn, with its rotation; a mosaic's is the whole of it. Before an image is loaded there is only the target.
            var frame = framing.RectangleCalculated ? framing.Rectangle : null;
            var dso = framing.DSO;
            if ((frame?.Coordinates ?? dso?.Coordinates) is not { } c || (string.IsNullOrWhiteSpace(dso?.Name) && c.RA == 0 && c.Dec == 0)) {
                return ImportedTarget.None("The Framing tab has no target yet.");
            }
            // Framing turns its rectangle the other way round from a position angle.
            return Of(dso?.Name, c) with { Rotation = frame == null ? 0 : AstroUtil.EuclidianModulus(360 - frame.TotalRotation, 360) };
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

        /// <summary>What Windows remembers the dialogs' folder by.</summary>
        private static readonly Guid FilesDialog = new("5b0d7a52-3f0e-4c55-9d0b-6a1c2f8e4d17");

        public string PickListToSave() {
            var dialog = new Microsoft.Win32.SaveFileDialog {
                Title = "Export to a Stellarium observing list", Filter = "Stellarium observing list|*.sol", DefaultExt = ".sol", FileName = "observingList_NINA targets.sol", ClientGuid = FilesDialog,
            };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        public void Tell(string message) => Notification.ShowSuccess(message);

        public void Show(ImportSummary summary) => new ImportSummaryWindow(summary).ShowDialog();

        public IReadOnlyList<string> PickFiles(bool lists = false) {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Import targets", Filter = TargetFile.Filter, FilterIndex = lists ? 3 : 1, Multiselect = true, ClientGuid = FilesDialog };
            // Only the first time; after that Windows opens it where it was last used.
            if (profileService.ActiveProfile?.SequenceSettings?.SequencerTargetsFolder is { Length: > 0 } folder && Directory.Exists(folder)) { dialog.DefaultDirectory = folder; }
            return dialog.ShowDialog() == true ? dialog.FileNames : Array.Empty<string>();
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
