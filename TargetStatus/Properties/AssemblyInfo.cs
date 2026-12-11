using System.Reflection;
using System.Runtime.InteropServices;

// NINA reads plugin metadata from these attributes.
[assembly: Guid("6f4c1d2e-8a3b-4c5d-9e7f-2b1a0c3d4e5f")]
[assembly: AssemblyTitle("Target Status")]
[assembly: AssemblyDescription("Imaging-tab panel showing per-filter progress for the target Target Scheduler is imaging")]
[assembly: AssemblyCompany("Satish Ponnala")]
[assembly: AssemblyProduct("Target Status")]
[assembly: AssemblyCopyright("Copyright © 2026 Satish Ponnala")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

// Built against NINA 3.2.0.9001 (.NET 8); also loads on NINA 3.3.
[assembly: AssemblyMetadata("MinimumApplicationVersion", "3.2.0.9001")]
[assembly: AssemblyMetadata("License", "MPL-2.0")]
[assembly: AssemblyMetadata("LicenseURL", "https://www.mozilla.org/en-US/MPL/2.0/")]
[assembly: AssemblyMetadata("Repository", "")]
[assembly: AssemblyMetadata("Homepage", "")]
[assembly: AssemblyMetadata("Tags", "Target Scheduler,Progress,Dockable")]
[assembly: AssemblyMetadata("ChangelogURL", "")]
[assembly: AssemblyMetadata("FeaturedImageURL", "")]
[assembly: AssemblyMetadata("ScreenshotURL", "")]
[assembly: AssemblyMetadata("AltScreenshotURL", "")]
[assembly: AssemblyMetadata("LongDescription", @"Adds a 'Target Status' panel to the Imaging tab. For the target Target Scheduler is currently imaging it shows, per filter: exposure, desired, acquired, accepted and % complete (using Target Scheduler's own completion rules), plus a target total, with the active filter highlighted.

Reads the Target Scheduler database read-only and listens to Target Scheduler's message-broker topics. It never changes the sequence or Target Scheduler's data, and has no compile-time dependency on Target Scheduler.")]
[assembly: ComVisible(false)]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Nina.Plugin.TargetStatus.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Nina.Plugin.TargetStatus.Preview")]
