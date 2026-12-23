# ALMOST COACH

Compare your driving with a reference lap in **iRacing**. See where you brake, how you release the pedal and when you get back on the throttle. After the stint, pick a corner on the map and compare your lines.

[![Download ALMOST COACH for Windows x64](docs/download.svg)](https://github.com/NikolaiSokol/almost-coach/releases/download/v1.1.0-beta.2/ALMOST-COACH.exe)

**Windows x64** · [Beta 2 release notes and checksum](https://github.com/NikolaiSokol/almost-coach/releases/tag/v1.1.0-beta.2) · [Technical guide](docs/technical-guide.md)

<p>
  <img src="screenshots/dashboard.png" width="38%" alt="Choose braking and corner widgets in ALMOST COACH">
  &nbsp;
  <img src="screenshots/line-detail.png" width="50%" alt="A lap at Okayama zoomed to 5× with brake and throttle traces">
</p>

## Get on track

1. Run **ALMOST-COACH.exe**. No installation required. The beta is unsigned, so Windows may show a warning.
2. Select **Import CSV** or **Garage 61** and load a lap for your track layout.
3. Choose your widgets, click **Start overlay** and drag them into place. Run iRacing in windowed or borderless mode.

Start with **Corner Breakdown** to see how much time you gained or lost on entry, mid-corner and exit. Add a brake, steering or throttle trace when you want a closer look.

**Garage 61** search covers your laps and your teammates’ laps. For another driver, import a CSV they allow you to export. Thanks to the [Garage 61 team](https://garage61.net/) for providing API access for non-commercial use.

## Review a stint

<p>
  <img src="screenshots/pace.png" width="47%" alt="Pace map with median time differences for ten sections at Okayama">
  &nbsp;
  <img src="screenshots/racing-line.png" width="47%" alt="Median driving line and spread across 18 passes compared with a reference">
</p>

**Session Summary** is on by default. It runs with the overlays closed and keeps your latest summary on this PC. Select **Review → Pace** to find time losses, or **Consistency** to see where your results vary.

For racing lines, enable disk telemetry in iRacing before driving and use a reference with GPS. Click a highlighted section. **Lap** shows one pass. **Typical** shows your median line and the middle 80% of your positions after three valid passes. Scroll to zoom, drag to move and choose **Fit** to reset.

Already have a recording? Load a matching reference and select **Review .ibt** or **Open .ibt**. You can do this with iRacing closed.

[Recording guide](docs/technical-guide.md#racing-lines) · [Report a bug](https://github.com/NikolaiSokol/almost-coach/issues) · [GPL-3.0-only](LICENSE) · © 2026 Nikolai Sokol
