## ALMOST COACH 1.1 Beta 4 · Review every corner

[Download ALMOST-COACH.exe for Windows x64](https://github.com/NikolaiSokol/almost-coach/releases/download/v1.1.0-beta.4/ALMOST-COACH.exe) · [Screenshots and setup](https://github.com/NikolaiSokol/almost-coach/tree/v1.1.0-beta.4#readme)

Close the previous version and replace its EXE. The .NET runtime is included. This beta is unsigned. The attached SHA-256 file lets you verify the download.

### What's new since Beta 3

- **Dashboard** shows a preview of each widget and remembers your selection. You can leave the overlays closed and still save a session summary.
- **Section review** puts the track map, driving line, brake and throttle together. Move the cursor over a plot to compare both drivers at the same point. Click to pin it.
- **Best section** lets you compare your quickest attempt in a corner with the same corner on your best full lap. Entry, mid-corner and exit times follow the selected attempt. Reopen the original recording if an older summary lacks these timings.

### Engine changes

- The coach reuses reference data across laps and skips redundant matching work between brake applications.
- Better handling of overlapping CSV exports, exact finish crossings, interrupted telemetry and practice resets helps prevent missing or repeated feedback.
- Missing throttle samples no longer hide an otherwise valid GPS line. Ambiguous lap times stay out of the best-lap comparison.

Braking thresholds and matching windows are unchanged. The engine was checked against recorded laps and simulated live input. This build still needs live testing in iRacing.

### Before driving

Enable disk telemetry in iRacing if you want to review racing lines. They require a GPS reference and a matching recording. Older summaries without recording links can be recreated from the original .ibt file. Incomplete or ambiguous measurements may be unavailable.

Garage 61 integration is for non-commercial use. Search covers your own and teammates’ laps. For other drivers, use an authorized CSV export. ALMOST COACH is independent of Garage 61 and iRacing.

Please leave private telemetry and credentials out of issue reports.

© 2026 Nikolai Sokol · GPL-3.0-only. Source is included in the tag archives. The bundled .NET runtime has its own license.
