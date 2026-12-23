## Beta 2 · Corner analysis and session review

Download **[ALMOST-COACH.exe](https://github.com/NikolaiSokol/almost-coach/releases/download/v1.1.0-beta.2/ALMOST-COACH.exe)** for Windows x64. Run it directly. The .NET runtime is included. This beta is unsigned. Compare the SHA-256 checksum with the attached file before running.

### What's new

- **Corner Breakdown** splits your time difference into entry, middle and exit. Choose the metrics you want to see.
- **Speed, throttle and steering** widgets compare your inputs with a reference by track position.
- **Session Summary** shows your pace and consistency on a track map. It runs even with the widgets closed. It saves the latest summary locally by default. Turning it off removes the saved summary.
- **Racing lines** compare a single lap or your typical line with the reference. Zoom in up to 24× and expand the pedal graphs.
- **Offline review** opens an existing iRacing .ibt file without changing your saved summary. Load a matching reference and select **Review .ibt** or **Open .ibt**.
- The main window now previews widgets and offers metric and imperial units.

[See screenshots and setup instructions](https://github.com/NikolaiSokol/almost-coach/tree/v1.1.0-beta.2#readme)

### Before driving

Enable disk telemetry in iRacing if you want to review racing lines. They require a GPS reference and a matching recording. Older summaries without recording links can be recreated from the original .ibt file. Incomplete or ambiguous measurements may be unavailable.

Garage 61 integration is for non-commercial use. Search covers your own and teammates’ laps. For other drivers, use an authorized CSV export. ALMOST COACH is independent of Garage 61 and iRacing.

Please leave private telemetry and credentials out of issue reports.

© 2026 Nikolai Sokol · GPL-3.0-only. Source is included in the tag archives. The bundled .NET runtime has its own license.
