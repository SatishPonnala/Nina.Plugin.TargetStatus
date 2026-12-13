using NINA.Core.Utility;
using NINA.Plugin;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;
using NINA.Sequencer.Interfaces.Mediator;
using Nina.Plugin.TargetStatus.Dockables;
using Nina.Plugin.TargetStatus.Sequence;
using System;
using System.ComponentModel.Composition;
using System.Threading.Tasks;

namespace Nina.Plugin.TargetStatus {

    [Export(typeof(IPluginManifest))]
    public sealed class TargetStatusPlugin : PluginBase {
        /// <summary>Must match the [assembly: Guid] in Properties/AssemblyInfo.cs.</summary>
        public const string PluginGuid = "6f4c1d2e-8a3b-4c5d-9e7f-2b1a0c3d4e5f";

        private readonly SequenceMonitor sequenceMonitor;

        [ImportingConstructor]
        public TargetStatusPlugin(IProfileService profileService, ISequenceMediator sequenceMediator, IMessageBroker messageBroker) {
            Settings = TargetStatusSettings.ForNina(profileService);
            try {
                // Fills the Target Scheduler container's block in NINA's Sequence panel.
                sequenceMonitor = new SequenceMonitor(profileService, sequenceMediator, messageBroker, Settings);
            } catch (Exception ex) {
                Logger.Error($"TargetStatus: could not start the Target Scheduler sequence monitor: {ex}");
            }
        }

        /// <summary>Bound by the Options page template ("Target Status_Options").</summary>
        public TargetStatusSettings Settings { get; }

        public override Task Teardown() {
            TargetStatusVM.Instance?.Dispose();
            sequenceMonitor?.Dispose();
            return base.Teardown();
        }
    }
}
