# ALMOST COACH technical guide

[Back to the quick start](../README.md)

[Desktop controls](#windows-desktop) · [Garage 61](#importing-a-lap-from-garage-61) · [Active Reset](#practicing-one-corner) · [Build and test](#build-and-test) · [Replay](#replay-a-lap) · [Live checks](#live-overlay-check)

## Run on Windows x64

Download **ALMOST-COACH.exe** from the desired [GitHub release](https://github.com/NikolaiSokol/almost-coach/releases) for Windows x64. The standalone build includes the .NET runtime. The beta is unsigned and Windows may display a warning. Verify the source and compare `Get-FileHash .\ALMOST-COACH.exe` with the release's `.sha256` file before launching.

Double-click the EXE. Import a reference, enable at least one widget and select **Start overlay**. You can position the widgets before launching iRacing. The app stores settings and the last imported reference in your Windows profile. Hover over **v1.1 Beta** to see the exact build version.

## Package the desktop app

Source builds work offline by default. For online imports, register your own application in the [Garage 61 developer portal](https://garage61.net/developer) with driving data access and the callback `http://127.0.0.1:53621/oauth/garage61/callback`. Set `GARAGE61_CLIENT_ID` to its public client ID in the build environment or as a GitHub Actions repository variable. Never use a personal token or a client secret here. The desktop uses OAuth with PKCE. Anyone can read the client ID from a compiled app.

With the .NET 10 SDK installed, run this in PowerShell from the repository root on Windows.

```powershell
./Package.ps1
```

The script builds the solution, runs the test suite and writes `artifacts/ALMOST-COACH.exe` and its SHA-256 checksum. The source archive does not include the executable.

Pushing a version tag such as `v1.1.0-beta.4` triggers the Windows release workflow. The tag must match the version in `Desktop/Desktop.csproj` prefixed with `v`. After a successful build and test run, GitHub publishes the EXE and checksum. Tags with a prerelease suffix are marked as pre-releases. Ordinary branch pushes do not publish a release.

## Build and test

Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). Run the following in the project folder.

```sh
dotnet build
dotnet run --project Tests --no-build
```

The test executable includes 2,048 seeded CSV comparisons and 2,048 simulated live scenarios. A failure reports the scenario and seed. The CSV cases check early publications against the complete batch analysis. The live cases cover interruptions, repeated attempts, recovery and duplicate suppression. No driver files or simulator connection are required.

Fixed synthetic laps also check publication ticks, measured deltas, brake traces, corner splits, speeds and finish times against values captured before the engine optimizations. Investigate any difference before updating those expected values. A separate allocation test guards against rebuilding the full reference during quiet frames or at the lap boundary.

The Windows engine workflow runs the suite on branch pushes and pull requests. It has read-only repository access and does not publish a build.

The test executable prints each result and exits with a nonzero status on failure. The projects use the .NET standard library and require no third-party packages.

## Compare laps

Keep the original export filenames when available. Put the reference CSV first and supply the circuit length in metres.

```sh
dotnet run --project Cli -- "reference.csv" "driver.csv" 5807 --confirm-layout --diagnostics
```

Use `--confirm-layout` after checking that the track and configuration in both filenames are correct. If either filename lacks that information, use an explicit layout assertion.

```sh
dotnet run --project Cli -- "reference.csv" "driver.csv" 5807 --layout "Suzuka International Racing Course" "Grand Prix"
```

Use `--sample-rate <Hz>` if the exports share a sample rate other than 60 Hz. `--diagnostics` prints event positions, duration estimates, peak pedal input, matching candidates and signed deltas. A negative delta means earlier relative to the reference lap. “On target” means within 3 m. Ambiguous means multiple plausible pairings or insufficient evidence to establish whether the other lap braked in the comparison region. The CLI reports absence only when raw pedal samples adequately cover that region and show no input above the noise floor. Unpaired driver applications are listed by driver event number. Diagnostics also list rejected applications and their rejection reasons.

See [SPEC.md](../SPEC.md) for the input contract and algorithm.

## Replay a lap

Load the reference and replay the driver file at the inferred 60 Hz.

```sh
dotnet run --project Cli -- replay "reference.csv" "driver.csv" 5807 --confirm-layout
```

Add `--speed 20` to replay at 20×, or use `--deterministic` to omit the playback delay. The recorded time and position on each output line identify when the result became available. Latency is measured from the driver's onset when available, or from the driver's crossing of the reference onset for a reference-only result.

Add `--diagnostics` to show ambiguous results, candidate IDs, and the evidence used for classification. Without diagnostics, replay prints driver-facing feedback as it becomes available. Ctrl+C interrupts playback without finalizing pending events. The batch comparison command remains available.

## Windows live test

For the optional console test, install the .NET 10 SDK and open PowerShell in the project folder. This example uses a Suzuka Grand Prix reference from Downloads.

```powershell
$reference = (Get-ChildItem "$HOME/Downloads" -Filter 'Garage 61 - *Suzuka*Grand Prix*01.57.035*.csv' -File | Select-Object -First 1).FullName
if (!$reference) { throw 'Set $reference to the full path of your Suzuka Grand Prix CSV.' }
dotnet run --project Cli -- live "$reference" --reference-length 5807 --diagnostics
```

Keep the original CSV filename. Omit `--diagnostics` for driver-facing feedback and connection status only. For a CSV whose filename lacks layout metadata, add `--layout "Suzuka International Racing Course" "Grand Prix"` after verifying where the lap was recorded.

1. Start the command with iRacing closed and check that it reports **Waiting for iRacing**.
2. Launch an iRacing Test Drive at **Suzuka International Racing Course — Grand Prix** in the Aston Martin Vantage GT3 EVO or another car. Confirm that the console displays the SDK track, car and **Track compatibility: confirmed**. With the command above it also prints the SDK racing-line length and its signed difference from 5,807 m.
3. Drive out of the pits and look for feedback at a braking zone fully observed after pit exit. Complete two uninterrupted laps and confirm that the displayed lap advances.
4. Return to the pits during braking. Check that coaching pauses and no result arrives for the interrupted application. Rejoin and verify that feedback returns at a fully observed braking zone, even before start/finish.
5. Exit the simulator with the console still running. Check that it waits for reconnection. Start a test at Suzuka **Moto** and verify that live telemetry connects but coaching is blocked. Return to **Grand Prix** and verify reconnection and coaching after a new crossing.
6. Press Ctrl+C to exit. If reporting the live test, include the two SDK lengths if shown, the SDK tick rate, and any continuity messages.

The original live build was verified while driving at Suzuka. The revised connection behavior was verified on a simulated Windows SDK mapping and needs a live retest.

For the stabilization retest, leave the console open while the simulator is idle, drive an out-lap and several timed laps, then come to a controlled stop before leaving the car. With diagnostics enabled, save the output around the stop, exit, and any continuity warning. Idle telemetry and resumed telemetry are reported separately from SDK disconnection and connection. Diagnostic frame pairs include SDK slot information and start/finish checks. When the SDK supplies LapDist, the console also prints quarter-lap comparisons with the racing-line estimate.

The live console and desktop diagnostics identify continuity adjustments separately from resets. An isolated repeated SDK timestamp can be resolved once the next consecutive frame confirms the recorded clock pattern. At crawl speed, a same-lap retreat of up to 5 cm can be held at the last forward position when no braking threshold is crossed. A skipped tick, sustained or reversed clock, larger retreat, or driving-state interruption still clears pending comparisons.

## Windows desktop

Run the WPF application from the project folder with the .NET 10 SDK installed.

```powershell
dotnet run --project Desktop
```

The desktop restores the last successful import on launch. It saves the reference filename, confirmed layout if supplied, sample period, lap fractions and pedal values in `%LOCALAPPDATA%\ALMOST COACH\last-reference.json`. Moving the CSV is safe. Import again to pick up edits. Delete this settings file while the app is closed to forget the lap.

The widget cards show static examples. Only floating overlays display your live measurements. The track outline comes from the reference GPS data and hides when the connected layout is unconfirmed or incompatible.

1. Select **Import CSV** and choose the original Garage61 CSV on your computer, or select **Garage 61** to find a lap online. If the filename lacks track information, confirm the track and configuration in the import dialog.
2. Choose your widgets and select **Start overlay**. Your choices are remembered, including when all widgets are off. The app never reopens floating windows automatically. You can open and position them while disconnected. The main window stays open and the widgets show em dashes until data is available.
3. Enter iRacing. The application automatically connects and shows the track, car, and compatibility in the main window. On a compatible layout, coaching starts once continuous forward on-track telemetry is available. Braking zones need enough observed telemetry to give feedback, including on the out-lap.
4. The widgets stay open with em dashes in the pits, on an incompatible layout, or after a disconnect. Coaching resumes when conditions are met again. Closing one widget with its X hides it for this run. While others are running, click its switch to bring it back. Use the switches to change the saved selection. **Stop overlay** closes all widgets. Background analysis continues if **Session Summary** is on.
5. Open **Diagnostics** for recent connection, compatibility, continuity, and comparison entries.

**Brake pressure** shows **YOU** and **REFERENCE** as whole percentages from the peak recorded brake input of the same completed, uniquely matched application. Ambiguity and unmatched events leave the last valid pressure reading visible until a new pressure pair or a coaching reset. The readings describe the normalized brake input, with no recommendation about how much pressure to apply.

**Brake trace** overlays your brake input (lime) and the reference (grey). Both start at their own brake onset. The chart uses one time scale in seconds and a fixed 0–100% height. Dots mark release and the header shows peak inputs. The chart updates after a completed unique match. Use Braking point for where you started. Hold Ctrl and scroll over the chart to resize it.

If two nearby zones can only be matched together, both charts appear once the second comparison window closes. Read them left to right in driving order. Each chart has its own time axis. The point and pressure widgets show the later zone. For an isolated pair with one shared candidate, live analysis can wait until 120 m past the second reference onset to check for an unusually early or late press. The normal window remains 85 m.

Drag any widget by its label, feedback, or background to save its own position. On first use, a widget without a saved position opens beside an open widget if space allows. All positions restore independently on reopen or app restart and can be on different monitors. If a saved monitor disappears, its widget starts near the primary monitor’s upper-right corner. The latest 250 diagnostic entries are kept in memory. The batch, replay, and live console commands are still available.

## Live overlay check

Use an authorized Garage 61 reference for **Suzuka Grand Prix**. Start iRacing in windowed or borderless windowed mode.

1. Before launching iRacing, enable **Braking point** and select **Start overlay**. Position the empty overlay, then launch iRacing and check that the SDK connects and confirms the track layout.
2. Check for feedback above iRacing on the out-lap, then cross start/finish and follow the widget through a complete lap. Check that the overlay has no separate taskbar or Alt+Tab entry.
   Return to the pits after a valid comparison and drive out again. Both widgets should clear in the pits and show fresh measurements at the next fully observed unique match, even if iRacing reuses the lap number. Diagnostics identify duplicate zones suppressed within the same run.
3. Hover and drag the overlay from its label, feedback, and background. Check whether the simulator retains keyboard focus. Close the widget using its hover button and verify coaching stops while the main window stays in its current state.
4. Start again from the main window. Verify the dragged position is restored. After a spin or interruption, check that the overlay clears and then resumes at a fully observed braking zone once you are back on track. Return to the pits and exit iRacing to verify the overlay stays visible with an em dash. Reconnect on an incompatible layout and verify it stays empty. Return to Grand Prix and verify coaching resumes when track telemetry is continuous again. Stop the overlay and verify further connection changes leave it closed.

### Active Reset diagnostic run

Close any previous instance and run **Active Reset Test.cmd** from the project root after a Release build. In solo practice, start the widgets with a compatible reference. Save a point several seconds before braking. Repeat the same corner 3–5 times, letting the car exit the corner before each reset. Include one reset while braking. Close ALMOST COACH normally after the run. The test saves the latest 60,000 SDK updates and diagnostic messages combined in a local `active-reset-*.json.gz` file under `%LOCALAPPDATA%\ALMOST COACH\Diagnostics`. Normal launches skip this recording.

### Practicing one corner

Start coaching before driving through the save point in solo practice. Save while moving on a straight, ideally 3–4 seconds before the reference braking point. The full ±85 m comparison window must be observed. After a confirmed return, diagnostics show "Active Reset · new attempt". The overlays clear and can publish the same zone again on the same lap. Short returns under 100 m, returns across start/finish and unobserved save points may be treated as ordinary discontinuities. The normal executable includes this behavior. The diagnostic launcher is optional.

### Importing a lap from Garage 61

**Search and lap links are limited to your laps and your teammates’ laps.** For a driver outside your team, download the lap CSV from the Garage 61 website if the driver allows exports. Keep the original filename and select **Import CSV** in the main window.

Select **Garage 61** in the Reference lap section. Choose **Connect Garage 61** and approve access in your browser.

Type part of the track name and select a layout. Choose a car or **All cars**. The session filter starts at **All setups** and remembers your last choice (**Fixed**, **Open** or **All setups**) in your Windows profile. Fixed means the session required a fixed setup. Using a default setup in an open session still counts as Open.

Select **Search** and choose a lap. Use **Previous** and **Next** to browse up to 50 results per page. You can also paste one Garage 61 lap ID or link directly.

The track and car lists refresh on demand after seven days. Identical searches can reuse results for five minutes, so a newly uploaded lap may take a few minutes to appear. New searches are limited to one per second. If Garage 61 asks the app to pause, wait for the indicated time and try again manually.

Select **Use as reference** once. The app downloads and validates the lap automatically. A failed or cancelled import leaves the current reference active. You can still import a CSV directly.

The app uses the system browser and a temporary loopback listener at http://127.0.0.1:53621/oauth/garage61/callback. **Disconnect** deletes the local Windows-protected login. Imported references are saved separately. Garage 61 API access is for non-commercial use under the terms communicated to this project. A lap visible on the website may be outside the API permissions granted to this app.

## Garage 61 access

Use **Import CSV** for offline comparison. **Garage 61** is optional and available for non-commercial use. Search and lap links are limited to your own laps and your teammates’ laps. For other drivers, use a CSV export only where permitted.

ALMOST COACH is an independent project. Thanks to the Garage 61 team for providing API access. The code license grants no rights to their services, credentials or other drivers’ data. Respect sharing permissions, caching and rate limits. Do not use this integration to bulk-download laps or bypass access controls.

## License

Copyright © 2026 Nikolai Sokol. ALMOST COACH is distributed under the [GNU General Public License version 3 only](../LICENSE) (GPL-3.0-only), without warranty. The bundled .NET runtime is covered by its [own license](../DOTNET-LICENSE.txt).

## Corner Analysis · local 1.1 beta

Enable **Corner speed** or **Throttle trace** under **Corner Analysis**. Reimport older references once if prompted. Use a full Garage 61 lap with Speed, YawRate and Throttle. Corner comparisons work in lift-only turns and flat-out bends. Drive through an entire section to see a result.

* **Min** compares the lowest speeds through the same section. Each minimum may occur at a different position.
* **Exit** compares speeds at the same estimated exit point. Both readings use the selected speed unit.
* **Throttle trace** shows your throttle in lime and the reference in grey. Zero metres marks the start of the common section. A rise farther to the right means throttle was applied later along the track. Hold Ctrl and scroll to resize.
* **Brake trace** keeps its existing time alignment from each brake onset.

Diagnostics show the detected section boundaries, speeds and number of throttle points. The section number is local to the selected reference. Continuous turns in the same direction can share a section. An estimated exit is not an official circuit marker.

### Steering and post-drive review

**Steering trace** shows the signed steering wheel angle in degrees against distance. Both charts share the same section and horizontal scale. Use Ctrl + wheel to resize. Reimport older laps to include SteeringWheelAngle.

You can leave the charts off. Run any widget, then select **Diagnostics → Save corner report** before closing ALMOST COACH or changing references. The report includes up to 1,000 recent measurements. Compare minimum speed, exit speed and the distance to sustained 10% and 95% throttle. Both wheel angles are sampled where the reference reached sustained 95%. Blank cells indicate unavailable measurements. Short pedal blips are ignored. Section numbers follow the reference and can differ from official circuit numbering.
### Units

Open the settings gear in the title bar for **Units** and **Diagnostics**. **Auto** follows the live iRacing display setting when available and defaults to metric. **Metric** shows km/h and metres. **Imperial** shows mph and feet. The app remembers your choice. Session Summary uses the same speed units and keeps its own map location selector (km, mi or %).

### Corner Breakdown

Enable **Corner Breakdown** on its own for a quick read after each corner. Open the gear on the **Corner Breakdown** card, toggle any combination of fields and check the example. **Apply** saves your selection across restarts. **Defaults** selects all four times. You can change the selection while the overlay is running.

The large number is your time relative to the reference through the measured section. Red +0.120 means you lost 0.120 seconds. Green -0.120 means you gained that much. Entry, Mid and Exit cover equal thirds of the same distance for both laps. Mid may differ from the geometric apex.

Optional rows compare minimum and exit speeds. Higher speed is green and lower speed is red. A higher speed alone does not guarantee a faster corner. All deltas that round to zero are white. A dash means the measurement is unavailable. Use **Throttle trace** or the saved corner report to investigate throttle differences.

### Session Summary

Use **Review** to switch between three views. Focus highlights up to three recurring losses. Pace opens by default when there are timed sections but no recurring loss. It shows median time relative to the reference, including after one pass. Consistency shows the median absolute deviation of section times from your median. A smaller value means more repeatable driving, even if you are slower than the reference.

Each section counts its own completed timed passes, including practice repeats. Pace fades 1–2 passes. Consistency needs 3 and fades 3–5. A grey stretch has no qualifying measurement for that view. Hover a coloured section for details or a row to pick it out on the map. With no GPS the table still works. The bars compare magnitudes within the current view. Map colours use fixed scales across sessions.

Turn on **Save session summary**, load a compatible reference and drive. Leave the app running or minimized. No widgets are required. The status below the switch shows whether the app is waiting or analyzing. Select **?** for help. **Review** opens the latest results once a measured corner or full lap is available. No window opens automatically. The next stint in the same simulator session continues the totals.

The switch is on by default and keeps one local summary across restarts. Your choice is remembered if you turn it off. If a saved summary exists, turning the switch off asks for confirmation. Cancel keeps background analysis and the saved report. Confirming disables background saving and removes the saved summary. Your .ibt recordings are untouched. If another app holds the report open, a warning tells you the file remains on disk. The app ignores that file while the switch is off. Running widgets still build a review in memory until you close the app. To stop all analysis, turn off Session Summary and close the overlays.

Pit stops and brief telemetry stalls preserve session totals. In offline testing, iRacing may reuse both session IDs. When both are zero, a full SDK disconnect separates the next run from the previous review. If the status says **Lap times only**, reimport a reference with Speed and YawRate to enable corner analysis.

Best and Potential use uninterrupted finish-line to finish-line laps. Potential adds the fastest time for each distance third over at least two full laps. These are measured times, without official incident or lap validity checks. A dash means there is insufficient data.

Recurring time loss shows the three largest recurring median losses in driving order. Amber marks the largest loss. Each section needs at least three timed passes with a majority slower than the reference. Check the phase and speed differences for context. Individual passes count even on partial laps and repeated practice attempts. Consistency compares recent passes and highlights the section with the widest typical variation.

### Finding a corner in Review

Choose **km**, **mi** or **%** beside Recurring time loss. The selection is remembered separately from the summary. Each location is the distance from start/finish to the first minimum reference speed inside the measured window. The time difference covers the entire highlighted window. These locations are independent of official sectors and turn numbers.

With a complete Lat/Lon reference, the red arrow marks start/finish and points in the direction of travel. Green lines show where time was lost repeatedly. Hover over a loss or a consistency note to isolate that section. Older saved summaries retain numeric labels. Reimport a pre-map reference once for GPS support on the next drive. New summaries still show distances without GPS.

## Racing lines

**Review** works immediately after startup if the last summary was saved. During a drive, it becomes available after a measured corner or full lap. To analyze a separate recording, load a matching reference and choose **Review .ibt** or **Open .ibt** in Session Summary. This works with iRacing closed and the summary switch off. It uses the latest measured session in that file and does not replace your saved report. The displayed date comes from the recording's modification time.

Select **Compare sections** or click a map segment or row in Summary to see the line and pedal charts together. When you open a separate .ibt file, the comparison opens directly if available. Select **‹ Summary** to return to Focus, Pace and Consistency.

Hover over a graph or the line to inspect both cars at the same track position. Click to pin or release the cursor. Use the left and right arrow keys on a focused plot to step through the samples. Hold Shift for larger steps. Scroll over the line to zoom up to 24×, drag to pan and choose **Fit** to reset. Changing passes preserves the view. Selecting a different section refits the line.

Enable disk telemetry in iRacing before the session. Keep the original GPS reference loaded. In **Review**, select **Pace** to see all measured sections. Click a highlighted segment or a section row. The first click checks the latest 64 `.ibt` files in Documents/iRacing/telemetry. If the recording is elsewhere or several recordings match, use **Choose .ibt**. If iRacing is still writing, wait for it to finish and reopen Review. Summaries saved before this feature lack the required pass identifiers.

Use the arrows by the section name or the map to move between sections. The left column always shows median time differences over all timed passes. Only passes with a continuous matched GPS line can be selected on the right.

- **Typical** shows the median line and the middle 80% of positions after three GPS passes. Timing uses all measured passes. The phase medians can add up to a different value than the median total.
- **Best lap** shows this section on the quickest complete lap available here.
- **Best section** shows your quickest timed pass here, including partial laps and Active Reset attempts. The comparison between the two best passes uses unrounded times.
- **Pass** lists individual attempts. Use the arrows beside it to step through them. For older summaries without individual times, reopen the original .ibt with the matching reference.

Click a pedal event to jump to the reference point. The shaded span marks the distance between events. The cursor uses the nearest chart sample, so its position can differ slightly from the event. If braking started before the plot, you can still compare positions. **Full throttle** means the first input of at least 99.99% after pickup. Check the graph too, since holding 99% can move this marker much later. A dash means the measurement is unavailable or ambiguous.

The summary stores timing and matching identifiers locally when enabled. The app reads the original recording on demand and never copies or deletes it.
