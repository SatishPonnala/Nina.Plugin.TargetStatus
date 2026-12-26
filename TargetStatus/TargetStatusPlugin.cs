using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Plugin;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.Mediator;
using Nina.Plugin.TargetStatus.Altitudes;
using Nina.Plugin.TargetStatus.Dockables;
using Nina.Plugin.TargetStatus.NightPlanning;
using Nina.Plugin.TargetStatus.Sequence;
using Nina.Plugin.TargetStatus.Session;
using System;
using System.ComponentModel.Composition;
using System.Threading.Tasks;

namespace Nina.Plugin.TargetStatus {

    [Export(typeof(IPluginManifest))]
    public sealed class TargetStatusPlugin : PluginBase {
        /// <summary>Must match the [assembly: Guid] in Properties/AssemblyInfo.cs.</summary>
        public const string PluginGuid = "6f4c1d2e-8a3b-4c5d-9e7f-2b1a0c3d4e5f";

        private readonly SequenceMonitor sequenceMonitor;
        private readonly SessionRecorder sessionRecorder;
        private readonly LiveStackListener liveStackListener;
        private readonly ConditionsMonitor conditionsMonitor;

        [ImportingConstructor]
        public TargetStatusPlugin(IProfileService profileService, ISequenceMediator sequenceMediator, IMessageBroker messageBroker, IImageSaveMediator imageSaveMediator,
                                  ISafetyMonitorMediator safetyMonitorMediator, IFilterWheelMediator filterWheelMediator,
                                  IImagingMediator imagingMediator, ISwitchMediator switchMediator, IWeatherDataMediator weatherDataMediator) {
            var settings = TargetStatusSettings.ForNina(profileService);
            try {
                // Fills the Target Scheduler container's block in NINA's Sequence panel.
                sequenceMonitor = new SequenceMonitor(profileService, sequenceMediator, messageBroker, settings);
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: could not start the Target Scheduler sequence monitor: {ex}");
            }
            try {
                // Humidity for the Session Timeline: the power box (its ASCOM driver, or NINA's Switch device) and NINA's Weather device.
                var conditions = ConditionsSettings.ForNina(profileService);
                conditionsMonitor = ConditionsMonitor.ForNina(conditions, switchMediator, weatherDataMediator);
                Conditions = new ConditionsOptionsVM(conditions, conditionsMonitor);
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: could not start reading humidity: {ex}");
            }
            try {
                // Records the night as it happens, for the Session Timeline panel; runs whether or not the panel is open.
                sessionRecorder = new SessionRecorder(profileService, sequenceMediator, messageBroker, imageSaveMediator, safetyMonitorMediator, filterWheelMediator,
                                                      conditions: conditionsMonitor);
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: could not start the session recorder: {ex}");
            }
            try {
                // The Live Stack plugin's stacks, for the Session Timeline's tooltips; a click shows one in the image panel.
                LiveStackImages.Current = new LiveStackImages(new SessionStore().Folder);
                LiveStackImages.Opener = picture => imagingMediator.SetImage(picture.Original ?? picture.Picture);
                liveStackListener = new LiveStackListener(messageBroker, LiveStackImages.Current);
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: could not listen to Live Stack: {ex}");
            }
            try {
                NightPlan = NightPlanViewModel.ForNina(profileService);
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: NightPlan: could not start: {ex}");
            }
            try {
                Altitudes = AltitudeSkyViewModel.ForNina(profileService);
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: Altitudes: could not start: {ex}");
            }
        }

        /// <summary>The Options page, bound by its template ("Target Status_Options").</summary>
        public NightPlanViewModel NightPlan { get; }

        /// <summary>The Options page's Target Altitudes tab: every target's altitude on a chosen night.</summary>
        public AltitudeSkyViewModel Altitudes { get; }

        /// <summary>The Options page's Session Timeline tab: where humidity is read from.</summary>
        public ConditionsOptionsVM Conditions { get; }

        public override Task Teardown() {
            TargetStatusVM.Instance?.Dispose();
            AltitudeChartVM.Instance?.Dispose();
            SessionChartVM.Instance?.Dispose();
            sessionRecorder?.Dispose();
            Conditions?.Dispose();
            conditionsMonitor?.Dispose();
            liveStackListener?.Dispose();
            sequenceMonitor?.Dispose();
            NightPlan?.Dispose();
            Altitudes?.Dispose();
            return base.Teardown();
        }
    }
}
