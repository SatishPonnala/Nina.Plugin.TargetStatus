# Target Status (NINA plugin)

An Imaging-tab panel that shows per-filter progress for the target that Target Scheduler (TS) is imaging:
Filter, Exposure, Desired, Acquired, Accepted and % Complete, plus a Total row. The filter in use is highlighted.

It also fills the **Target Scheduler Container** in NINA's own Sequence panel, which TS leaves empty: tonight's plan,
TS's event containers, the steps it has run and the plan running now, with a spinner on what is running and a tick on
everything that has finished.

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

In NINA, go to Imaging tab → panel list (top-right) → **Target Status**. Like any NINA panel, it can be dragged out
to float as its own window. The Target Scheduler block appears in the Imaging tab's **Sequence** panel by itself.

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

## Target Scheduler container in NINA's Sequence panel

TS 5.11 ships no mini-sequencer template for its container, so NINA's Imaging-tab **Sequence** panel shows
"Target Scheduler Container" with nothing under it. The plugin adds
`NINA.Plugin.TargetScheduler.Sequencer.TargetSchedulerContainer_Mini`, the key NINA's `MiniSequencerDataTemplateSelector`
looks up, so that block shows TS's night right in the sequence tree:

- **Event containers** first: the non-empty custom ones (Before Wait, After Wait, Before New Target, After Each
  Exposure, After Each Target, After Target Complete, After All Targets) with their instructions.
- **Then the night, by project and target.** Each project is a parent node; each target appears **once** under it,
  however many times TS planned or visited it. A target node merges:
  - **the plan:** TS's Scheduler Preview (planned window, filter × count). It is fetched from TS's local read-only API
    (`GET http://localhost:{port}/ts/v0/profiles/{id}/preview?startTime=<now>`, TS 5.9+). `startTime` matters: without it
    TS previews from midday of the current date, which after midnight is the next night. The preview names targets
    only, so the plugin also reads `GET /profiles/{id}/projects` and `GET /projects/{id}/targets` (active projects) to
    put each target under its project; if that fails, a target that has run tonight takes its project from TS's log,
    and the rest go under "Other targets". **Turn the API on** in TS → profile preferences → API Preferences; the block
    says so when it's off. Fetched when the sequence starts, when the block first appears and when TS switches target
    (`NewTargetStart`), at most once every 5 minutes, plus on demand with **Refresh plan**. Each fetch keeps the part
    of the night that already ended. Note TS 5.11's known issue: running a preview advances the filter cadence of the
    targets it selects, which can affect TS's next run; the fetch limits above keep that small.
  - **the whole plan per filter:** TS's preview splits a target's night into visits, each with its own exposure list
    (often one filter per visit), so the plugin sums every visit tonight per filter and exposure length. The target
    row shows that total ("R 20×60s · G 20×60s · B 20×60s"), and under it one row per filter ("60s", plan 20,
    5 taken), the filter being exposed now with the spinner. Taken counts come from TS's log
    (finished `TakeExposure` rows of that filter). Filters taken tonight that the plan doesn't list get a row too.
  - **what ran:** TS's own log (`SchedulerProgress.ProgressItemList`, group text "Project / Target : time"), in a
    folded **Steps** group under the target. TS logs one row per exposure, so repeats of the same step and filter
    become one folded group showing how many ("TakeExposure  R · 12"); expand it for every single entry (#1, #2, …)
    with its own times and tick or spinner. The group stays folded while it runs. The target's time span is
    its actual start and its planned (or, once done, actual) end.
  - **status:** running only while TS is imaging it; a tick once it ran and isn't planned again; pending if it is
    still to come; skipped if its planned time passed and TS never imaged it. A project rolls up its targets. Done
    projects and targets start folded; the target being imaged unfolds.

  TS's per-target plan container (which TS runs outside the container's Items) isn't shown: its steps are already in
  the log. Waits aren't shown.

**Planned vs actual:** planned values (from TS's preview) are in their own dim, italic column prefixed "plan"
("plan 17:04–19:53", "plan 20"); actual values (from TS's log) are in the next column ("since 10:53", "10:52–10:53",
"5 taken"). Both columns line up down the block, and each has a tooltip saying where it comes from. A target TS hasn't
started yet has a plan and no actual.

**Layout:** a separator line above each project and between targets of the same project, and an icon per kind of row:
folder (project), bullseye (target), filter wheel (filter, Switch Filter), list (Steps), arrow (Slew), flag
(Before Target), camera (Take Exposure), four-way arrows (Dither), pause bars (Paused).

Each row has a status mark: NINA's spinner while running (only while the sequence is actually running: NINA can
leave items marked running after a stop, and those show as not started), a tick when finished, a red cross if it failed, a double
chevron if skipped, a faint ring if not started; disabled items are dimmed. Rows show start time and duration. Chevrons
fold the block's own rows only, never the sequence.

**Settings** (Options → Plugins → Target Status): show conditions and triggers, hide disabled items, collapse
containers as they finish. Saved per NINA profile.

**How it updates (no polling):** TS is read by property name (no compile-time reference, verified with TS 5.11).
When NINA first draws the block, the plugin subscribes to the change notifications of TS's own objects:
TS's progress list (`ProgressItemList`, an observable collection: a new step) and its unfinished row (`PropertyChanged`
when TS finishes it), the TS container and its event containers with their `Items`, `Conditions` and `Triggers`
collections, and every NINA item, condition and trigger shown (`PropertyChanged`, e.g. `Status`). It also listens to
NINA's `SequenceStarting` / `SequenceFinished`, TS's message-broker topics, a plan fetch finishing and settings
changes. Any of these schedules a rebuild; a burst within 200 ms becomes one. A rebuild reads only getters and the
containers' own `Get*Snapshot()` methods, merges the rows by reference (fold state survives), and re-targets the
subscriptions to what is now shown. Nothing runs while nothing changes, so a running row shows "since 01:01"
rather than a ticking elapsed time, and a planned target turns "skipped" at the next change after its window passes.
Subscriptions are dropped on plugin teardown; they don't keep a replaced sequence alive.
If a later TS version ships its own `TargetSchedulerContainer_Mini`, whichever dictionary NINA merges last wins.

## Panel template

NINA's `PaneTemplateSelector` finds a plugin panel's template only by `<view model full type name>_Dockable`
(e.g. `Nina.Plugin.TargetStatus.Dockables.TargetStatusVM_Dockable`). With any other key the panel shows its type name.
[TemplateKeyTests.cs](TargetStatus.Tests/TemplateKeyTests.cs) checks it and the `_Mini` key above.

## If TS changes

- Schema change: update the SQL in [TsDatabase.cs](TargetStatus/Data/TsDatabase.cs).
- Container change (property names `SchedulerProgress`, `ProgressItemList`, the `…Container` event containers): update
  `TargetSchedulerAdapter` in [SequenceTreeBuilder.cs](TargetStatus/Sequence/SequenceTreeBuilder.cs).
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
status, and simulates image saves, grading, filter changes and a database error. Its "Sequence rows" tab shows the
row template the Target Scheduler block uses, on a sample night built from real NINA container classes. Use **Step**, **Fail next**,
**Auto-run** and **Reset** to walk through it, or start it part-way through:
`dotnet run --project tools -c Release -- --sequence 22 --fail-step 15`. Rows and % complete come
from the plugin's own `BuildRows` / `CompletionCalculator`, so the numbers match what NINA shows.
