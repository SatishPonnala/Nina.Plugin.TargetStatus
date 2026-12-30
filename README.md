# Target Status (NINA plugin)

An Imaging-tab panel that shows per-filter progress for the target that Target Scheduler (TS) is imaging:
Filter, Exposure, Desired, Acquired, Accepted and % Complete, plus a Total row. The filter in use is highlighted.

The **Night Plan** on its page (Plugins → Target Status → **Target Preview** tab) shows TS's plan for any night as a Gantt chart, so gaps are easy to spot.
Next to it, **Target Altitudes** charts every TS target's altitude on a chosen night, active or not, with each one's imaging window in green.

A second Imaging-tab panel, **Target Altitude**, charts tonight's altitude of the current target.

A third, **Session Timeline**, charts what actually happened tonight, on the same kind of chart as the Night Plan:
every frame, every slew, autofocus, flip and wait, unsafe periods and gaps, with Target Scheduler's plan for the rest of the night.

It only reads. It never changes the sequence or TS's data, and it doesn't reference TS at compile time.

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
to float as its own window.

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
- **Display settings:** the gear in the panel's title bar chooses which columns
  to show (Exposure, Desired, Acquired, Accepted, Remaining, progress bar) and whether to show the Total row and footer.
  Filter and % complete are always shown. Everything is on by default; changes are saved per NINA profile.
- **Failure handling:** every error is logged and shown as "Progress unavailable: …" in the panel. Nothing is thrown
  into NINA's message broker or image pipeline.

## Target Altitude panel

Imaging tab → add **Target Altitude** from the panel menu. It follows the target in TS's TargetStart and WaitStart
messages (coordinates and project altitude limits read from TS's database). Until TS says anything, it uses the target
and coordinates of the last saved image, so it also works for ordinary sequences.

The chart runs from an hour before civil dusk to an hour after civil dawn:

- Time and altitude axes with labels. Daylight and each twilight are shaded. Faint dotted guides at 30° and 60°.
- The target's curve, coloured as in Target Preview: green with a fill below it within the project's altitude limits, grey elsewhere.
- The moon's curve (the moon button at the top right hides it) and, if the profile has one, the custom horizon at the target's azimuth.
- A dot on the highest point, and a dot labelled with the stop time where TS's plan for the target ends while it is imaging it (both in the theme's text colour).
- A dashed vertical line marked "Now" at the current time, moving every minute.
- The moon's distance from the target now, beside the target's name.
- Hover the target's curve for the time, altitude, horizon, and the moon's distance and altitude; hover the moon's curve for the moon's altitude and distance from the target. Drop lines run from the hovered point to both axes.

It is display only. TS also applies rules that aren't drawn, such as the meridian window and moon avoidance.

## Session Timeline panel

Imaging tab → add **Session Timeline** from the panel menu. Where the Night Plan shows what Target Scheduler *plans*, this
shows what *happens*: one picture of the whole night, from dusk to dawn, that answers "what has it done, what is it doing,
what comes next". It uses the Night Plan's colours: one colour per filter, hatching for time not imaging, the same
twilight shading and the orange "now" line. It runs from civil dusk to civil dawn with only a sliver of daylight either
side (under 5% of the width together), even when the sequence was started in the afternoon or has been running for days;
anything done in daylight beyond that is cut off.

- **Not imaging** (top lane): every stretch without a light frame, coloured by what was going on: slew, center (plate
  solve), autofocus, meridian flip, guiding start, dither, calibration frames, camera cooling, saving, other instructions.
  Work started by a trigger names it: "Autofocus (AF After Filter Change)". "Saving" is the time after each frame in which NINA
  detects its stars and saves it: TS waits for that before it plans the next exposure.
  Waits are hatched. Waiting for the safety monitor is hatched in the warning colour, and every unsafe period is shaded
  from top to bottom, every lane and the HFR strip, with bold warning stripes, dashed edges and ⚠ signs. Dark time with nothing going on is hatched too, and its tooltip says why: the sequence wasn't running,
  or nothing was recorded at all (NINA not running).
- **One lane per target**, as "Target (Project)": every saved light frame in its filter's colour, each run of frames
  outlined and named. The lane's name is written inside the chart, just above its first bar (no column of names on the
  left, so the chart gets the full width). Hover a frame for its time, HFR, stars and guiding RMS. After the name: frames so far against
  the subs TS planned tonight ("50/115 frames · 50m"), or "45 planned" before the first. Every tooltip of a target also says
  "Tonight: 9 of 24 planned subs (Ha 6/12 · OIII 3/12)", counted over every visit TS planned for it tonight, and the
  target's overall goal from TS's database as it stands now ("Goal: Ha 40/60 · OIII 12/60 · 35% done"). When TS
  grades images, each filter shows its accepted subs, or its captured ones while none are accepted yet (TS waits until
  80% are captured before grading, by default): "Ha 70/100 captured · OIII 40/60 accepted".
  The frame being taken now is drawn up to "now", with a dashed outline to when it will finish.
- **Target Scheduler's plan** (the **Plan** button): what TS still plans after "now" as faint bars with a dashed outline
  (planned waits hatched), and, under each lane, a thin line in the filter's colour for what it had planned for the time
  already past, so plan and outcome can be compared. ⟳ asks TS for a fresh plan. It comes from TS's local read-only API
  (`GET http://localhost:{port}/ts/v0/profiles/{id}/preview?startTime=<now>`, TS 5.9+), so **turn the API on** in TS → profile
  preferences → API Preferences; the panel says so when it's off. `startTime` matters: without it TS previews from midday
  of the current date, which after midnight is the next night. Projects come from `/profiles/{id}/projects` and
  `/projects/{id}/targets`. The plan is fetched when a sequence with a Target Scheduler container is loaded, when the sequence
  starts and when TS switches target (`NewTargetStart`), at most once every 5 minutes, plus on demand with ⟳. Each fetch
  keeps the part of the night that already ended. A TS 5.11 preview saves nothing to TS's database, but it does reset TS's
  in-memory dither state and can advance its in-memory filter rotation; the limits above keep that small. TS before 5.9.6
  (NINA 3.2) or 5.10.4 (NINA 3.3) also saved the advanced filter cadence to the database.
- **HFR** (the **HFR** button): each frame's HFR under the lanes, as a line per filter in its colour, to spot focus drift and cloud.
  A line breaks where imaging stopped for more than 30 minutes; a frame on its own is a dot. Hover a line for the frame's details.
- **Humidity** (the **RH** button): a strip at the bottom with the night's relative humidity from NINA's Weather device
  (blue line), and a violet line for a power box read separately, if set. Hover a line for the reading's time,
  humidity, temperature, dew point and how far the temperature is above it (worked out from temperature and humidity when the device gives no dew point), and
  whatever else the device reports: cloud cover, sky temperature, sky quality, wind, rain, pressure. The
  **Humidity** figure shows the latest reading (the night's range for an earlier night); its tooltip gives each
  source's range and last reading. Where readings stopped (NINA closed, device disconnected) the line breaks.
- **Zoom and pan**, as in a trading chart: the mouse wheel zooms the time around the pointer (down to 10 minutes), a drag
  pans along the night, Shift+drag draws a box to zoom to. **Reset zoom** (top right, while zoomed) or a double-click shows
  the whole night again. The zoom stays while the chart refreshes, and bar names and time
  labels follow what is on show. Clicking a frame still opens its live stack.
- **Pointer line:** a vertical line follows the pointer through the lanes and the strips, with its time on the time axis.
- **Many targets:** when the lanes don't all fit the panel, they scroll inside the chart, by the bar at their right or Shift+wheel,
  while the HFR and humidity strips, the time axis and the legend stay in view. Only a very short panel scrolls as a whole.
- **Splitters:** drag the grip on the edge above the strips to make them taller or shorter than the lanes, and the grip
  between the HFR and humidity strips to share their room differently. The heights are saved per NINA profile.
- **Moon:** its phase beside the night's name ("Waxing gibbous 72% · sets 03:40") and as the icon of the moon button,
  which shows or hides its altitude curve behind the bars (right-hand axis, with moonrise and moonset), as in the Night Plan.
  Worked out for the active profile's site with NINA's own astronomy.
- **Figures** above the chart (hover for details): imaging time and its share of the dark time so far, frames,
  overhead (by kind), waiting, unsafe and idle time, average HFR, humidity, TS's next target and the dark time left.
- **Refresh:** on every change: a frame saved, a new activity, the safety monitor changing, a new plan from TS. And
  every 30 seconds, so "now" moves on.
- **Earlier nights:** **Nights ▾** lists every recorded night, newest first, with its frames, exposure time and
  targets ("Mon 21 Dec 2026 — 142 frames · 6h 10m · M 42, NGC 7380"); pick one to see it again, drawn with that night's
  twilight and moon at the site it was imaged from. ◀ and ▶ step to the previous and next night (▶ from the last saved
  night goes to tonight); **Tonight** returns.
- **Live stacks** (with the [Live Stack](https://github.com/isbeorn/nina.plugin.livestack) plugin): hover a frame and its
  tooltip shows the latest stack of that target and filter, with its frame count; click the frame to put the stack in the
  Imaging tab's image panel (until NINA's next frame replaces it). Live Stack needs nothing set for this: the panel listens
  to the stack updates it sends every time it adds a frame, so it only has to be running (its panel's **Start**, or a
  start live stack instruction in the sequence), with its calibration frames set up as usual. *Save stacked lights* is not
  needed. Each stack is also saved, up to 1600 pixels, as a JPEG in `Sessions\stacks\yyyy-MM-dd\`, so earlier
  nights show theirs too; a click on an earlier night shows that copy.
  **Open folder** opens the folder the nights are saved in.

### Settings: Plugins → Target Status → Session Timeline

The plugin's Options page has three tabs: **Night Plan**, **Target Altitudes** and **Session Timeline**. The last has a section per part of
the panel's chart, saved per NINA profile. The panel's **Plan**, **HFR**, **RH** and moon buttons change the same
settings, so what is hidden stays hidden the next time NINA starts.

- **Timeline chart:** show Target Scheduler's plan; show the moon's altitude.
- **HFR strip:** show it; its height in pixels (or drag its splitter).
- **Humidity strip:** show it (readings are taken and saved even while it is hidden); its height; **Read every**
  10–900 seconds (60 by default); and where humidity is read from:
  - **Weather device** (on by default): read NINA's Weather device (Equipment → Weather), whatever is connected there,
    such as a Pegasus power box's ObservingConditions driver; it only has to be connected. Humidity is drawn; temperature,
    dew point and anything else it reports go in the tooltip.
  - **Power box, read separately** (off by default), only if the power box isn't already NINA's Weather device:
    - through **its ASCOM ObservingConditions driver**. Pegasus Unity installs one for the Ultimate Powerbox v2/v3 and the
      Pocket Powerbox Advance. The plugin connects to it itself, alongside NINA's own connections (Unity's drivers serve
      several programs at once), and leaves the device connected if it already was. Pick the driver from the list of
      installed ObservingConditions drivers, or leave **Automatic** to use the first one with "Pegasus" in its name.
      **Setup…** opens the driver's own dialog. If it can't connect, it says why and tries again two minutes later. If the
      driver turns out to be NINA's Weather device, it is read once, there.
    - through **NINA's Switch device**: the gauges named *Humidity*, *Temperature* and *Dew point* of the power box connected
      in Equipment → Switch. Nothing to set up, but Pegasus's Switch driver reports whole numbers only.
  - **Last readings** shows what each source last read, or why it read nothing (not connected, no driver, an error);
    **Read now** reads at once.

Readings are taken on a thread of their own (ASCOM drivers want an STA thread), so a slow driver never holds NINA up.
They are kept in the night's file with the rest.

How it is recorded ([Session](TargetStatus/Session)):

- The plugin records from the moment NINA starts, whether or not the panel is open. A night runs from noon to noon.
- Every 2 seconds, while an advanced sequence runs, it reads the running items: NINA's own list, plus the running
  instructions and triggers under the running containers (autofocus, flips and dithers run as triggers, which NINA's list
  leaves out). Each item is named by its class and display name ([ActivityClassifier.cs](TargetStatus/Session/ActivityClassifier.cs)),
  so other plugins' instructions (Target Scheduler's, for one) are recognised without referencing them; anything unknown shows
  as "Other" with its own name.
- Frames come from NINA's image-saved event (light frames only; flats and darks show as calibration). The safety monitor
  is read on the same 2-second tick and through its `IsSafeChanged` event. Target Scheduler's messages give the project
  and the waits' targets.
- **Saved as JSON**, one file per night: `%LOCALAPPDATA%\NINA\TargetStatus\Sessions\yyyy-MM-dd.json` (the date the
  evening falls on). It is written on every saved frame, every minute, at the noon change of night and when NINA closes,
  through a temporary file that replaces the old one in one step, so a crash can't leave half a file; at most the last
  minute of activity is lost. A night with nothing done (NINA open, no sequence) writes no file.
- **Restarts:** when NINA starts it reads tonight's file and carries on recording into it; the time it wasn't running shows
  as "nothing recorded".
- The file holds the frames (time, target, project, filter, exposure, HFR, stars, RMS), the activities, the unsafe periods,
  Target Scheduler's plan, the humidity readings (time, source, device, humidity, temperature, dew point), the profile's name and the site (latitude, longitude, elevation). Twilight and the moon are
  worked out again from the date and site when the night is shown.
- A file that can't be read is never overwritten: it is renamed `yyyy-MM-dd.unreadable-<time>.json`, NINA's log says so,
  and recording starts afresh.
- Nights older than 180 days are deleted when NINA starts.
- Read-only: it never changes the sequence, the equipment or TS's data.

## Night Plan

Options → Plugins → Target Status. Choose a profile, date, start time (filled in with that night's
dusk, or 18:00 if there is none) and which twilight counts as dark, then **Run Preview**. The chart has one lane per
target with a colour per filter, a lane for gaps (hatched), twilight shading, and the moon's altitude behind the bars
with moonrise and moonset times (the **Moon altitude** button hides or shows it). Above each target's bar is its altitude curve (0° at the bar) with its highest point and its
rise and set times; hover over it for the altitude at that moment. The curve is green where the target is within its
project's minimum and maximum altitude in TS, and grey elsewhere. Under each
target's name is its angle from the moon, "Moon 84°": the smallest while the target is being imaged with the moon up, or
"(down)" if the moon is below the horizon all that time. Hover over the curve for the angle at that moment. Other TS rules (custom horizon, meridian window, moon) aren't drawn,
so green doesn't promise that TS can image it then. Below it are the totals and a list of gaps.

For several nights, set an **End date** (the evening of the last night, up to 31 nights). The page then also shows one row
per night with its moon phase, coloured by target with gaps hatched, with its gap time at the end of the row, plus totals; click a night to see its details below.
Every night starts at its own dusk. A start time you type or set with **Now** is for the first night only; the later nights still start at their own dusk.

- **The plan is TS's own.** It comes from the same local API as above
  (`GET /ts/v0/profiles/{id}/preview?startTime=…`), so the API must be on in the **active** profile's TS preferences.
  The plugin only lays out the result and works out the gaps; it makes no planning decisions.
- **Read-only.** It needs TS 5.9.6 or later (NINA 3.2) or 5.10.4 or later (NINA 3.3), because earlier previews wrote
  to TS's database. Previews also run while a sequence is running. TS shares some memory between a
  preview and its live run (dither count, smart-exposure filter rotation), so a dither or the filter order can shift once.
- **Nights in a range build on each other.** Exposures planned for one night count as taken (and accepted) on the next, so
  a finished target stops appearing and TS gives the time to others. TS's API can't do this: it reloads the saved progress
  for every preview. So for a range the plugin runs TS's own `PreviewPlanner` inside NINA, through reflection, and gives
  it the same in-memory project list night after night ([TsPlannerRange.cs](TargetStatus/NightPlanning/TsPlannerRange.cs)).
  Targets are marked as a preview, as TS's API does, so nothing is saved. If a TS version doesn't allow this, the page
  falls back to the API, plans every night from the saved progress, and says so.
- **Why a gap is there.** TS's planner keeps a report of each look it takes: every target's state then ("not yet visible",
  "moon avoidance", "complete", "max altitude", "meridian window" and so on). TS's API doesn't return it, so the page runs TS's
  planner directly for single nights too, and shows, for each gap, the targets grouped by TS's reason, under the gap in the
  list and in its tooltip. These are TS's words, from the wait (or stop) that left the time empty. The report isn't part
  of TS's API: if a TS version changes it, or the API has to be used, gaps simply have no reasons from TS.
- Nights are planned one at a time. If you cancel, the finished nights are still shown.
- **Location:** TS always plans with the active profile's location. For a profile at another site the page says so; make
  that profile active to get a correct plan.
- **Cancel** stops waiting. TS finishes the calculation in the background.
- **Partial plans:** if TS's planner fails part-way it returns the plan up to that point with no error, which shows here
  as one long gap until dawn. If a gap looks wrong, check TS's log.
- **It's an estimate.** Every plan is assumed to take exactly its planned time: no autofocus, flips or rejected images.

The code is in [NightPlanning](TargetStatus/NightPlanning). Dusk, dawn, the moon and the altitudes come from NINA's `AstroUtil`; the chart uses
the OxyPlot that ships with NINA.

## Target Altitudes

Plugins → Target Status → **Target Altitudes** tab. Every target of the active profile in TS's database, whatever the state of
the target or its project, over one night: pick the evening in the moon calendar (◀ ▶ step a night, **Tonight** goes to today's date). Eighteen curves on one chart
would be a tangle, so the tab draws them to stay readable:

- **One altitude chart, quiet by default.** Every target is a faint hairline, for context only: no colours, no labels. The moon is
  a faint dashed curve (the **Moon** button hides it), and daylight and each twilight are shaded as in the Target Altitude panel.
- **Pin to compare.** Click a target in the list, the strip or the chart to pin it: it is drawn in its own colour, with a thick
  stroke over its imaging windows, green shading below them and its name at its peak. Pin up to six (a seventh lets the oldest
  go); click again to unpin, or **Clear pins**. A coloured dot in the list marks each pinned target, and its row in the strip is
  tinted. Pins are kept by name, so they stay through another night, another order or hiding inactive targets.
- **Moon calendar.** Click the date, or the moon's phase above the chart, for a month with each night's moon. Click a day to go to that
  night. Under the month are the current night's (or, while you hover over a day, that day's) phase, moon age (to about a day), moonrise and moonset with their azimuths,
  sunrise, sunset and the start of morning and end of evening astronomical twilight. ◀ ▶ step a month, « » a year. Each moon is that of the
  middle of the night that starts on the day. Picking a day, a click outside or Esc closes it.
- **Drag a peak to find its date.** Every curve that peaks during the night has a dot at its peak (faint on unpinned targets). Drag it, or
  the target's row in the strip, left for a later date or right for an earlier one: a target peaks 3 min 56 s earlier each day, so
  an hour is about 15 days. While you drag, the date box, the moon's phase and the twilight shading follow, only that target is drawn in both charts,
  and the pointer line stays on its peak with the time on both time axes. Its green window follows too, paler at first: moon
  avoidance (and any minutes offset of a template's twilight) is checked in the background when the pointer rests, and the green
  then takes its full colour. Let go and every target is worked out for the new date; the
  dragged one is pinned, so its curve and green window stay. To go further than the chart is wide, let go
  and drag again. Times are local clock times, so the peak jumps an hour where the clocks change. A click still pins.
- **Hover** shows a target the same way without pinning it. The card beside the chart describes the hovered target, or the last
  one pinned: its window(s), transit time and altitude, the moon's smallest distance while it can be imaged, and the project
  rules behind the window.
- **Window strip.** Under the chart, one row per target on the same time axis: a thin line while it is above the horizon, a green
  bar per imaging window, a tick at transit. At the right, the first window's start and the last's end, and the total length.
- **Categories.** The list is a tree. Target Scheduler's targets start in **Target scheduler targets** and your own in **My targets**; make others
  with the icons just above the tree: **new category** (inside the selected category, or at the top when none is selected, so they can be as many levels deep
  as you like), **edit** the selected one's name, **move** the pinned targets to a category, and **delete** the selected one (what is in it is kept). Click a category to
  select it, double-click it to rename it, and click its arrow to open or close it. Drag a target onto a category (or onto a target in it) to move it there, or right-click it to choose one or a new one. Target Scheduler's targets belong to its projects, so they stay in **Target scheduler targets**, or in categories made inside it; your own targets go anywhere else.
  The two built-in categories can be renamed but not deleted. Categories only arrange this list: nothing changes in Target Scheduler.
- **Ticks.** An unticked target stays in the list, dimmed, but isn't drawn on either chart. A category's box does all that is in it, and shows a dash
  when only some are ticked. Pinning an unticked target ticks it. Categories, ticks and closed categories are kept in
  `%LocalAppData%\NINA\TargetStatus\TargetCategories.json`, for every session and profile. Targets are known by their project and name, so one renamed in Target Scheduler
  goes back to where it started.
- **Order.** Within each category. Enabled targets first, then disabled ones (switched off, or in a project that isn't active), each A to Z, is the default.
  The others are name, project, window start, window length, transit time and highest altitude. **▲ ▼** beside the box turns the order
  round. Targets without a window (or never up) stay last in the orders that go by one. The numbers follow the order. The first three
  don't depend on the night, so with them the rows stay where they are when the date changes; with the others they sort again.
- **Both charts stay in view.** When there are more rows than fit, the list, the strip and the window times scroll together in their
  own area, by the scroll bar at their right or the wheel, while the altitude chart above and the time axis below stay put. The
  area follows the height of NINA's window. The wheel over the rows first brings the charts fully into view, then scrolls the
  rows; anywhere else it scrolls the page. Pinning a target on the chart scrolls to its row.
- **Pointer line.** Over either chart, one vertical line follows the pointer through both, with its time on both time axes.
- **Filters.** **+** beside a target opens a sub-row per exposure template of its enabled exposure plans, under the target in the list
  and the strip: a bar in the filter's colour (as on the Night Plan tab) for each window that filter has, after its own darkness
  and moon avoidance, with its times at the right. **−** closes them. Pinning a target leaves its filters as they are. The target's green window
  is when at least one filter can be used. Hover a filter row for its rules and what holds it back most ("the moon", "too
  bright"); hover the chart for each filter's state at that moment. The card lists every filter's window.
- **Inactive targets** (disabled, or in a draft, inactive or closed project) are dimmed, italic and dashed. **Inactive targets** hides them.

**My targets.** **+ My targets** opens a window to add targets that aren't in Target Scheduler. Type or paste either

- coordinates (J2000): `22h 57m 26s · +62° 33′ 25″`, `22 57 26.4, +62 33 25.2` or `22:57:26.4 +62:33:25.2` in hours and degrees, or `344.36, 62.557`
  in degrees (labels such as "RA", "Dec" or "Sexagesimal:" are ignored); or
- a designation or name: `Sh2-155`, `Sh2-155 Cave Nebula`, `California Nebula`. It is looked up in the catalogue NINA installs, so it works offline.

It is checked as you type: the window shows the position it understood, in both notations, or what is wrong. **Framing**, **Mount** and
**Planetarium** import the position from NINA's Framing tab, the connected mount (which doesn't move) or the object selected in the planetarium
software set in NINA's options. From Framing it is the frame itself: its centre, wherever you dragged it, and its rotation (of a mosaic, the
whole of it). **Rotation** can also be typed. **Open in Framing** goes to the Framing tab with the target, added or not, at that position and rotation. A name you
already have updates that target.

**File…** imports targets from files NINA saved, and from Stellarium's observing lists. Framing has no save of its own: send the frame to the sequencer, and save the target or the sequence there.
It reads advanced sequencer targets, templates and whole sequences (`.json`) and the simple sequencer's targets and target sets (`.xml`, `.ninaTargetSet`), with each target's name,
position and rotation; targets left at 0h, 0° are skipped. One target goes into the fields, to look over and add. Several, from one file or more, are added
at once with the minimum altitude in the field, without duplicates, and a summary is shown.

From a Stellarium observing list (`.sol`; also `.ol`, and Stellarium's own `observingList.json`) each object's position is used where the list has it. Stellarium leaves it out unless
"coordinates" is ticked when the object is added; then the designation is looked up in NINA's catalogue. The summary names any that aren't in it, and planets
and comets, which have no fixed position. A list has no rotation.

**Import in bulk.** The down-arrow icon above the target tree adds every target of one or more observing lists (or files NINA saved) to My targets, with a minimum altitude of 30°.
Duplicates are skipped, whether the target is in My targets, in Target Scheduler (the active profile's) or twice in the files: the same name however it is spelt (`SH 2-155`, `Sh2-155`), the same object
(`SH 2-155` and "Sh2-155 Cave Nebula", less than 1° apart) or the same place (within 3′). Panels of a mosaic aren't duplicates of each other. A window then lists what was added, what was skipped
and as what you already have it, and what was left out and why.

**Export to Stellarium.** The up-arrow icon above the target tree saves the ticked targets, Target Scheduler's and your own, as an observing list (`.sol`). Inactive targets are
included unless they are hidden. In Stellarium, open **Observing lists** (Alt+B) and import it. Each target has its exact position, which Stellarium highlights. One at a
known object goes by its designation (`Sh2-155` for "Sh2-155 Cave Nebula"); any other, such as a mosaic panel, gets "(marker)" after its name, which makes Stellarium put a marker
at that place. Saving over a list exported before makes Stellarium offer to replace it. Rotation isn't exported, as Stellarium's lists have no place for it.

**Remove** puts a target's values back
in the fields, so it can be changed and added again. The window belongs to this page: it closes when you go to Framing or any other tab, and what
you typed is still there when you open it again.

The **bin** before one of these targets in the list deletes it, after asking. Target Scheduler's targets have no bin.

**Open in Framing**, in the card beside the chart, goes to NINA's Framing tab with the selected target, Target Scheduler's or your own: the last
one pinned, at its rotation.

These targets are drawn in blue: the name, the curve (until pinned) and the window, instead of green. They have no filters, so their window is
when they are above their own minimum altitude (30° unless you change it) and the custom horizon, in full darkness; moon avoidance doesn't apply.
A new one is pinned at once. They are kept in `%LocalAppData%\NINA\TargetStatus\MyTargets.json`, for every session and profile; Target Scheduler's
database isn't touched. The code is in [MyTargets](TargetStatus/MyTargets).

**The imaging window** of Target Scheduler's targets is when all of these hold, each read from TS's database (read-only):

- altitude between the project's minimum and maximum altitude;
- above the profile's custom horizon plus the project's horizon offset, if the project uses the custom horizon (the minimum altitude still applies when it is higher);
- within the project's meridian window, if set;
- for at least one of its exposure templates: dark enough for the template's twilight level (and minutes offset), and not
  rejected by the template's moon avoidance;
- for at least the project's minimum time. Shorter windows show as an outline only.

**Darkness and moon avoidance come from Target Scheduler itself.** Rather than copying TS's formulas, the tab calls TS's own
code in the running NINA, by reflection, so a TS update that changes them is followed without a plugin update:

- darkness: `Astrometry.TwilightCircumstances.AdjustTwilightCircumstances` and `CheckTwilightWithOffset`;
- moon avoidance: `Planning.MoonAvoidanceExpert.Evaluate` (TS 5.10 and later, for NINA 3.3), or `IsRejected` (TS 5.9, for
  NINA 3.2), with the template's separation, width, relaxation and moon-down settings (TS's own rules, including the
  Lorentzian avoidance curve). `Evaluate` also gives the separation that was needed, shown as "moon 32° away, needs 60°";
  with TS 5.9 the reason reads "moon avoidance (32° away)".

TS works the moon out afresh on every call, which is slow, so the tab first draws the night without moon avoidance, then
adds it ("Checking moon avoidance…" below the strip). The moon is asked once an hour per target and template, and where the
verdict changes the moment is found by bisection, to 5 minutes. A note below the strip says which rules were used. If TS isn't
loaded, or one of these members changes, NINA's log says so (lines starting "TargetStatus: Altitudes:") and the tab falls back to the sun's altitude for darkness
(sun below −18° for full darkness, −12° astronomical, −6° nautical, sunset for civil) and leaves moon avoidance out.

Humidity limits and finished exposure plans aren't drawn, so TS can still pass over a green target. Positions are worked out
every 5 minutes, so window edges are good to about 2½ minutes. The code is in [Altitudes](TargetStatus/Altitudes).

## Panel template

NINA's `PaneTemplateSelector` finds a plugin panel's template only by `<view model full type name>_Dockable`
(e.g. `Nina.Plugin.TargetStatus.Dockables.TargetStatusVM_Dockable`). With any other key the panel shows its type name.
[TemplateKeyTests.cs](TargetStatus.Tests/TemplateKeyTests.cs) checks it.

## If TS changes

- Planner change: if multi-night plans fall back to the API, NINA's log says why. The TS members used are all in
  [TsPlannerRange.cs](TargetStatus/NightPlanning/TsPlannerRange.cs).
- Darkness or moon avoidance change: the Target Altitudes tab calls TS's own code, so a changed formula is followed as is. If
  a member it calls is renamed, NINA's log says so and the tab falls back to the sun; the members are all in
  [TsFilterRules.cs](TargetStatus/Altitudes/TsFilterRules.cs). To check another TS build without NINA, list its DLL(s) in
  `TARGETSCHEDULER_DLLS` (separated by `;`) and run `TsFilterRulesTests`.
- Schema change: update the SQL in [TsDatabase.cs](TargetStatus/Data/TsDatabase.cs).
- Container type renamed (`TargetSchedulerContainer`): update `SchedulerLoaded` in [PlanMonitor.cs](TargetStatus/Sequence/PlanMonitor.cs).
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

`dotnet run --project tools -c Release -- --night-plan` (optionally with `--theme n`) opens the Night Plan instead,
on sample nights: one with gaps, one fully booked and one with the API off. `--tab 1` opens the Target Altitudes tab on sample
targets, `--pin 2,5` pins those targets, `--targets 40` makes a long list, `--at 22:30` shows the pointer line at that time, `--drag -90` drags the last pinned target's peak by that many minutes, `--my-targets "M 31"` opens the My targets window with that typed, `--calendar` opens the moon calendar (and `--png` then saves that), and `--png file.png` saves a picture of the page and exits.

`dotnet run --project tools -c Release -- --session` opens the **Session Timeline simulator** (also from the main preview
window: Preview controls → *Open the Session Timeline simulator…*). It is the plugin's real panel fed by a simulated night,
through the plugin's own `SessionLog` and `SessionLayout`, so it shows what NINA would at any time of day:

- **Scenarios:** a typical night, clouded out (unsafe, parked, TS re-plans), NINA restarted mid-night, just after dusk,
  morning review at 09:20, a sequence stopped by an error, and *Build your own* (nothing done yet, TS has a plan).
- **Clock:** drag the slider to any moment from 17:00 to noon (the chart shows the session as it stood then), jump by
  15 minutes or an hour, or **Play** at ×1 to ×1800.
- **Act now:** start exposing (target, filter and length are picked with the buttons above), slew, center, autofocus,
  meridian flip, start guiding, TS wait, flats, park, other, stop the sequence, close NINA (nothing recorded), go unsafe or
  safe again, and have TS re-plan from now. An action replaces the scenario from that moment on and lasts until the next one.
- **Nights ▾** in the panel lists the nights the plugin has recorded in NINA (read-only), as it does in NINA; pick one to
  look at it, and **Tonight** (or ▶) to go back to the simulation.
- **Humidity:** a made-up Weather device (a power box's driver: temperature, humidity and dew point) and, when turned on in
  the settings, a separately read power box, every minute; humidity climbs through the night and jumps while it is unsafe. **Session Timeline settings…** opens the plugin's real settings tab over these made-up
  sources: turning a source off and the interval change the chart as they would in NINA.
- **Live Stack running** (on by default): made-up stacks that grow with every frame, to try the tooltip pictures; a click
  opens the stack in a window (in NINA: the image panel). The goals in the tooltips are made up too.
- **View:** the moon's age (click through new, crescent, quarter, gibbous and full); show the night as a past night; open a night the plugin recorded in NINA
  (`%LOCALAPPDATA%\NINA\TargetStatus\Sessions\*.json`); save the simulated record as JSON or the panel as a PNG.

Command-line options for screenshots: `--theme n`, `--scenario n` (0–6, in the order above), `--at HH:mm` and `--png file.png`
(save a picture of the panel and exit; with `--settings`, of the settings tab instead; `--zoom 22:30-00:30` zooms the chart first, `--pointer 23:10` shows the pointer line there), e.g. `-- --session --scenario 1 --at 00:30 --png clouds.png`.

The right-hand "Preview controls" panel switches colour schema and sample target, changes the scheduler
status, and simulates image saves, grading, filter changes and a database error. Rows and % complete come
from the plugin's own `BuildRows` / `CompletionCalculator`, so the numbers match what NINA shows.
