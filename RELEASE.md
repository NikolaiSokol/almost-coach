## Beta 3 · More reliable live feedback and racing line review

Download **[ALMOST-COACH.exe](https://github.com/NikolaiSokol/almost-coach/releases/download/v1.1.0-beta.3/ALMOST-COACH.exe)** for Windows x64. Close the previous version and replace its EXE. The .NET runtime is included. This beta is unsigned. Compare the SHA-256 checksum with the attached file before running.

### Fixes since Beta 2

- **Live feedback** avoids repeat calls after a brief telemetry outage or replay. A new session can show its first braking result even after a gap.
- **Racing lines** stay in view when you zoom into a hairpin. Selecting a pass keeps Lap mode active when you change sections.
- **Recording review** uses recorded timestamps for braking and assigns each release to its section. Uncertain pedal markers and ambiguous best laps are left out. You can cancel a recording analysis even if a live report arrives.
- **Garage 61** preserves the track layout when driver, car or track names contain separators. Invalid search results no longer enter the cache.
- **Widgets** check more free positions before overlapping an existing overlay.

Braking thresholds and live matching windows are unchanged.

[See screenshots and setup instructions](https://github.com/NikolaiSokol/almost-coach/tree/v1.1.0-beta.3#readme)

### Before driving

Enable disk telemetry in iRacing if you want to review racing lines. They require a GPS reference and a matching recording. Older summaries without recording links can be recreated from the original .ibt file. Incomplete or ambiguous measurements may be unavailable.

Garage 61 integration is for non-commercial use. Search covers your own and teammates’ laps. For other drivers, use an authorized CSV export. ALMOST COACH is independent of Garage 61 and iRacing.

Please leave private telemetry and credentials out of issue reports.

© 2026 Nikolai Sokol · GPL-3.0-only. Source is included in the tag archives. The bundled .NET runtime has its own license.
