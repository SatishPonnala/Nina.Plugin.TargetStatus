using System.Reflection;
using System.Runtime.InteropServices;

// NINA reads plugin metadata from these attributes.
[assembly: Guid("6f4c1d2e-8a3b-4c5d-9e7f-2b1a0c3d4e5f")]
[assembly: AssemblyTitle("Target Status")]
[assembly: AssemblyDescription("Per-filter progress for the target Target Scheduler is imaging, and Target Scheduler's night shown inside NINA's Sequence panel")]
[assembly: AssemblyCompany("Satish Ponnala")]
[assembly: AssemblyProduct("Target Status")]
[assembly: AssemblyCopyright("Copyright © 2026 Satish Ponnala")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyFileVersion("0.2.0.0")]

// Built against NINA 3.2.0.9001 (.NET 8); also loads on NINA 3.3.
[assembly: AssemblyMetadata("MinimumApplicationVersion", "3.2.0.9001")]
[assembly: AssemblyMetadata("License", "MPL-2.0")]
[assembly: AssemblyMetadata("LicenseURL", "https://www.mozilla.org/en-US/MPL/2.0/")]
[assembly: AssemblyMetadata("Repository", "")]
[assembly: AssemblyMetadata("Homepage", "")]
[assembly: AssemblyMetadata("Tags", "Target Scheduler,Progress,Sequence,Dockable")]
[assembly: AssemblyMetadata("ChangelogURL", "")]
[assembly: AssemblyMetadata("FeaturedImageURL", "")]
[assembly: AssemblyMetadata("ScreenshotURL", "")]
[assembly: AssemblyMetadata("AltScreenshotURL", "")]
[assembly: AssemblyMetadata("LongDescription", @"Adds a 'Target Status' panel to the Imaging tab. For the target Target Scheduler is currently imaging it shows, per filter: exposure, desired, acquired, accepted and % complete (using Target Scheduler's own completion rules), plus a target total, with the active filter highlighted.

Also fills the Target Scheduler Container in NINA's Imaging-tab Sequence panel, which Target Scheduler leaves empty: tonight's plan (from Target Scheduler's preview API), its event containers, the steps it has run and the plan running now, with a spinner on what is running, a tick on what has finished, and start times and durations.

The plugin's page shows the Night Plan: a Gantt chart of Target Scheduler's preview for one or more nights, with the gaps and the moon.

Reads the Target Scheduler database read-only and listens to Target Scheduler's message-broker topics. The plugin never changes the sequence or Target Scheduler's data, and has no compile-time dependency on Target Scheduler.")]
[assembly: ComVisible(false)]
[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows7.0")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Nina.Plugin.TargetStatus.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Nina.Plugin.TargetStatus.Preview")]
