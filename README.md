# Target Status (NINA plugin)

An Imaging-tab panel that shows per-filter progress for the target that Target Scheduler (TS) is imaging:
Filter, Exposure, Desired, Acquired, Accepted and % Complete, plus a Total row. The filter in use is highlighted.

It only reads. It never changes the sequence or TS's data, and it doesn't reference TS at compile time.
It depends only on TS's SQLite schema and its message-broker topics.

## Versions

| | Built/verified against |
|---|---|
| NINA | 3.2 (.NET 8), built against the `NINA.Plugin 3.2.0.9001` package. Also loads on 3.3 nightlies (.NET 10 runs .NET 8 assemblies) |
| Target Scheduler | 5.11.0.0 (DB schema `user_version` 28) |

The plugin targets `net8.0-windows7.0` and needs NINA 3.2.0.9001 or later (`MinimumApplicationVersion`).

## Build and deploy

```powershell
dotnet test TargetStatus.sln
# Close NINA first, then:
dotnet build TargetStatus -c Release -p:DeployToNina=true
```

The deploy step copies `NINA.Plugin.TargetStatus.dll` and its `.pdb` to
`%LOCALAPPDATA%\NINA\Plugins\3.0.0\TargetStatus\`. Copy the same two files to that folder on the imaging PC.
No other DLLs are needed: System.Data.SQLite ships with NINA.

In NINA, go to Imaging tab → panel list (top-right) → **Target Status**.

## How it works

- **Current target:** the plugin subscribes to `TargetScheduler-TargetStart`, `-NewTargetStart`, `-WaitStart`,
  `-TargetComplete` and `-ContainerStopped`. If no TS message has arrived, it uses the target name from saved-image
  metadata. A target name that exists in several projects is resolved only when exactly one of those projects is active.
- **Progress:** read from `%LOCALAPPDATA%\NINA\SchedulerPlugin\schedulerdb.sqlite`. Each read uses a short-lived
  connection with `ReadOnly=True`, `PRAGMA query_only` and no pooling. TS uses a rollback journal, so the connection
  is closed straight away so it never holds TS up.
  Only enabled exposure plans count, as in the TS planner. `exposure = -1` means "use the template default".
- **% complete:** [CompletionCalculator.cs](TargetStatus/Data/CompletionCalculator.cs) is a port of TS's
  `ExposureCompletionHelper`. Note that `exposurethrottle` and `delayGrading` are stored as **percentages**
  (defaults 125 and 80), and TS divides them by 100. `*` marks a provisional % (grading on, but under the delayed-grading threshold).
- **Refresh triggers:** every TS message; each saved image (after 3 s, so TS has recorded it first); and a 60 s poll
  while the panel is visible (this catches late grading and edits made in the TS UI).
- **Imaging status:** the active filter shows NINA's in-progress spinner only while the status is Imaging. Because TS
  doesn't always announce the end of a session, the status also drops out of Imaging when NINA raises
  `SequenceFinished`, when a 30 s check finds no advanced sequence running, or when the plan's end time (from
  `TargetStart`) is more than 5 minutes past with no new target. A new image of the current target restores Imaging.
- **Display settings:** the gear in the panel's title bar (or Options → Plugins → Target Status) chooses which columns
  to show (Exposure, Desired, Acquired, Accepted, Remaining, progress bar) and whether to show the Total row and footer.
  Filter and % complete are always shown. Settings are saved per NINA profile.
- **Failure handling:** every error is logged and shown as "Progress unavailable: …" in the panel. Nothing is thrown
  into NINA's message broker or image pipeline.

## If TS changes

- Schema change: update the SQL in [TsDatabase.cs](TargetStatus/Data/TsDatabase.cs).
- Topic or header change: update [TsMessageListener.cs](TargetStatus/Messaging/TsMessageListener.cs).
  The image-metadata fallback keeps the panel working in the meantime.
- Completion rule change: compare against TS's `Planning/Exposures/ExposureCompletionHelper.cs`.

## Preview app (no NINA needed)

`tools/` (TargetStatus.Preview) is a small WPF app that hosts the real Target Status panel template inside a
NINA-like window (nav bar, toolbar, dock panels, bottom tab strips, status bar) using NINA's colour-schema
resource keys. Use it to check the panel's look without starting NINA or Target Scheduler.

```
dotnet run --project tools -c Release          # red theme (sampled from NINA)
dotnet run --project tools -c Release -- --theme 1   # 0 Red, 1 Night, 2 Dark, 3 Light
```

The right-hand "Preview controls" panel switches colour schema and sample target, changes the scheduler
status, and simulates image saves, grading, filter changes and a database error. Rows and % complete come
from the plugin's own `BuildRows` / `CompletionCalculator`, so the numbers match what NINA shows.
