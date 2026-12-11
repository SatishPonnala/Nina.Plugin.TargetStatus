using NINA.Plugin;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;
using Nina.Plugin.TargetStatus.Dockables;
using System.ComponentModel.Composition;
using System.Threading.Tasks;

namespace Nina.Plugin.TargetStatus {

    [Export(typeof(IPluginManifest))]
    public sealed class TargetStatusPlugin : PluginBase {
        /// <summary>Must match the [assembly: Guid] in Properties/AssemblyInfo.cs.</summary>
        public const string PluginGuid = "6f4c1d2e-8a3b-4c5d-9e7f-2b1a0c3d4e5f";

        [ImportingConstructor]
        public TargetStatusPlugin(IProfileService profileService) {
            Settings = TargetStatusSettings.ForNina(profileService);
        }

        /// <summary>Bound by the Options page template ("Target Status_Options").</summary>
        public TargetStatusSettings Settings { get; }

        public override Task Teardown() {
            TargetStatusVM.Instance?.Dispose();
            return base.Teardown();
        }
    }
}
