using AlmostCoach;
using AlmostCoach.Desktop.Model;
using AlmostCoach.Iracing;

internal static class DesktopTests
{
    internal static (string Name, Action Run)[] Cases =>
    [
        ("Desktop converts raw distances and speeds only for display", Units),
        ("Saved widget sets restore without opening windows and allow no widgets", RestoreWidgets),
        ("A hidden widget reopens in one click while Stop keeps the selection", RestoreHiddenWidget),
        ("The dashboard separates the selected layout from a connected track", DashboardDetails),
        ("Summary removal can distinguish saved reports from empty preferences", SavedReport),
        ("Breakdown gain and loss follow rounded timing and speed signs", DeltaColors),
        ("Unit preference persists and follows the simulator in Auto", UnitSelection),
        ("Adjacent zones publish both traces together after the later window closes", () => Adjacent(220, false)),
        ("Adjacent zones reject two equally possible assignments", () => Adjacent(285, false)),
        ("Adjacent zones await a late third candidate", () => Adjacent(220, true)),
        ("Extended zones recover an isolated early press", () => Adjacent(210, false)),
        ("Extended zones recover an isolated late press", () => Adjacent(302, false, 451)),
        ("Extended zones reject a press beyond 120 m", () => Adjacent(179, false, expectPair: false)),
        ("Extended zones reject another candidate in the extended window", () => Adjacent(210, true, extraStart: 455, expectPair: false)),
        ("Extended zones reject an anchor favouring the wrong zone", () => Adjacent(210, false, 310, expectPair: false)),
        ("Dashboard shows the reference route only offline or with a confirmed layout", Dashboard),
        ("Desktop gates start independently of SDK connection and pit state", Prerequisites),
        ("Desktop validates imported CSVs and explicitly identifies renamed references", Import),
        ("Last reference restores a confirmed layout and the original measured lap", RestoreReference),
        ("Active Reset test archive preserves frame order and decisions", CaptureReset),
        ("Desktop identifies unknown and mismatched layouts and accepts different cars", LayoutCompatibility),
        ("Desktop starts, stops, and toggles the braking module without disconnecting", StartStop),
        ("Desktop disconnect and idle transport clear preview without repeated connection data", Transport),
        ("Desktop clears stale feedback on reference replacement, pits and session changes", StaleFeedback),
        ("Desktop retains diagnostic ambiguity and caps the in-memory log", Diagnostics),
        ("Direct overlay close stops analysis and preserves restart prerequisites", DirectClose),
        ("Repeated starts or stops do not duplicate overlay coaching and shutdown ignores telemetry", IdempotentLifecycle),
        ("Overlay feedback survives ambiguity and resets on continuity rejection", OverlayFeedback),
        ("Overlay position round-trips through durable storage and negative monitors", PositionRoundTrip),
        ("Overlay placement recovers from missing monitors and altered work areas", PlacementRecovery),
        ("Invalid or unsupported overlay position files fall back safely", InvalidPosition),
        ("Overlay opens before iRacing without starting analysis", OpenDisconnected),
        ("Open overlay starts analysis on an out-lap after a compatible connection", ActivateOnConnection),
        ("Disconnect keeps the overlay open and clears feedback", DisconnectWithOverlay),
        ("Reconnect resumes an open overlay before the next crossing", ResumeOnReconnect),
        ("An open overlay never coaches an incompatible layout and recovers automatically", MismatchWithOverlay),
        ("Closing or stopping while waiting prevents later analysis until explicitly reopened", CloseWhileWaiting),
        ("Pressure formatting rounds both values and supports zero, full pressure and empty values", PressureFormatting),
        ("All 128 overlay selections work before connection", ModuleSelection),
        ("Trace closes independently and clears in the pits", TraceLifecycle),
        ("Third widget avoids both existing widgets", () =>
        {
            var next = OverlayPosition.FindAdjacent(new(0, 0, 900, 600), new(500, 300, 294, 90),
                360, 172, 10, [new(500, 400, 294, 67)]);
            Require(next == new DesktopPoint(500, 118));
        }),
        ("Closing and disabling one overlay preserves the remaining overlay and pending analysis", IndependentModules),
        ("Pressure updates as a pair and clears on continuity, session and connection resets", PressureLifecycle),
        ("Both widgets publish fresh measurements after repeated same-lap pit returns", PitRestarts),
        ("Same-run duplicates stay hidden and appear in diagnostics", DuplicateDiagnostic),
        ("Brief SDK outages interrupt measurements without rearming published zones", TransientOutage),
        ("An unverified layout cannot rearm an already measured zone", UnverifiedLayout),
        ("Watching a different session in replay preserves live duplicate protection", ReplaySession),
        ("Overlay stores keep independent positions and first placement avoids overlap", IndependentPositions),
        ("New widget uses remaining space when all adjacent positions are occupied", () =>
        {
            var monitor = new WorkArea(-1200, 0, 1200, 600);
            var neighbour = new WorkArea(-750, 200, 300, 150);
            WorkArea[] occupied = [neighbour, new(-750, 360, 300, 150), new(-750, 40, 300, 150),
                new(-1060, 200, 300, 150), new(-440, 200, 300, 150)];
            var free = OverlayPosition.FindAdjacent(monitor, neighbour, 300, 150, 10, occupied);
            Require(free is { X: >= -1200 and <= -300, Y: >= 0 and <= 450 });
            Require(free is { } p && occupied.All(area => p.X + 300 <= area.Left || p.X >= area.Left + area.Width ||
                p.Y + 150 <= area.Top || p.Y >= area.Top + area.Height));
            Require(OverlayPosition.FindAdjacent(monitor, neighbour, 300, 150, 10, [monitor]) == null);
        })
    ];

    private static readonly Layout Track = new("Test Circuit", "Grand Prix");
    private static readonly LiveSession Session = new(Track, 1000, null, "Different car", 42, 10);
    private static readonly Lap Lap = new(Enumerable.Range(0, 1000)
        .Select(i => new Sample(i / 1000d, i is >= 300 and < 330 ? .5 : 0)).ToArray(), 1d / 60);

    private static ReferenceLap Known(string driver = "Test Driver") => new(new ImportedLap(Lap,
        new FilenameClaim(driver, "Reference car", Track.Track, Track.Configuration, TimeSpan.FromSeconds(117.035), "test")), "reference.csv");

    private static void Prerequisites()
    {
        var state = new DesktopState();
        Require(!state.Snapshot().Connected && !state.Snapshot().CanToggle);
        state.Accept(Packet(900, kind: SdkUpdateKind.Connected));
        state.SetBrakingEnabled(false);
        Require(state.Snapshot().Connected && !state.Snapshot().CanToggle);
        Require(state.SetReference(Known()));
        Require(!state.Snapshot().CanToggle);
        state.SetBrakingEnabled(true);
        Require(state.Snapshot().CanToggle);
        state.Toggle();
        state.Accept(Packet(901, pit: true));
        Require(state.Snapshot().Connected && state.Snapshot().Running &&
            state.Snapshot().CoachingStatus.StartsWith("Coaching paused", StringComparison.Ordinal));
    }

    private static void Import()
    {
        var folder = Directory.CreateTempSubdirectory("almost-coach-desktop-");
        try
        {
            string path = Path.Combine(folder.FullName, "renamed.csv");
            File.WriteAllText(path, "LapDistPct,Brake\n" +
                string.Join('\n', Lap.Samples.Select(point => FormattableString.Invariant($"{point.LapFraction},{point.Brake}"))));
            var reference = ReferenceLap.Read(path);
            Require(reference.Imported.Claim is null);
            var state = new DesktopState();
            Require(!state.SetReference(reference));
            Require(state.Snapshot().ImportError is not null && !state.Snapshot().HasReference);
            Require(state.SetReference(reference, Track));
            Require(state.Snapshot().HasReference && state.Snapshot().ImportError is null);
            File.WriteAllText(path, "LapDistPct,Brake\n0,nope");
            try { ReferenceLap.Read(path); }
            catch (InvalidDataException error)
            {
                state.SetImportError(error.Message);
                Require(state.Snapshot().HasReference && state.Snapshot().ImportError is not null);
                return;
            }
            throw new Exception("Invalid CSV was accepted.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void RestoreReference()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new ReferenceStore(folder.FullName);
            Require(store.Load() is null);
            store.Save(new ReferenceLap(new ImportedLap(Lap, null), "custom.csv"), Track);
            var (reference, layout) = new ReferenceStore(folder.FullName).Load()!.Value;
            Require(layout == Track && reference.Imported.Telemetry.Samples.SequenceEqual(Lap.Samples));
            var state = new DesktopState();
            Require(state.SetReference(reference, layout) && !state.Snapshot().Running);
            const string name = "Garage 61 - Test - Car - Test Circuit (GP) - 01.23.456 - 12345678901234567890123456.csv";
            store.Save(new ReferenceLap(new ImportedLap(Lap, Garage61.ParseClaim(name)), name), null);
            var next = store.Load()!.Value;
            Require(next.Reference.Imported.Claim?.Driver == "Test" && next.Identification is null);
            File.WriteAllText(Path.Combine(folder.FullName, "last-reference.json"), "{}");
            try { store.Load(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Incomplete reference restored.");
        }
        finally { folder.Delete(true); }
    }

    private static void CaptureReset()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var capture = new ResetTestCapture();
            capture.Observe(Packet(450));
            capture.Note("reset");
            capture.Observe(Packet(200));
            capture.Save(folder.FullName);
            using var file = folder.GetFiles("*.json.gz").Single().OpenRead();
            using var zip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
            using var data = System.Text.Json.JsonDocument.Parse(zip);
            var entries = data.RootElement;
            int Tick(int i) => entries[i].GetProperty("Update").GetProperty("Packet").GetProperty("Frame").GetProperty("Tick").GetInt32();
            Require(Tick(0) == 450 && entries[1].GetProperty("Diagnostic").GetString() == "reset" && Tick(2) == 200);
        }
        finally { folder.Delete(true); }
    }

    private static void Dashboard()
    {
        var state = new DesktopState();
        Require(!state.Snapshot().ShowRoute);
        Require(state.SetReference(Known()));
        var offline = state.Snapshot();
        Require(offline.ShowRoute && offline.TrackLabel == offline.ReferenceTrack && offline.CarLabel == offline.ReferenceCar);
        state.Accept(Packet(900, Session with { Layout = Track with { Configuration = "Moto" } }));
        var wrong = state.Snapshot();
        Require(!wrong.ShowRoute && wrong.TrackLabel == wrong.SimulatorTrack && wrong.ReferenceDetails == wrong.ReferenceTrack);
        state.Accept(Packet(901));
        var ready = state.Snapshot();
        Require(ready.ShowRoute && ready.CarLabel == ready.SimulatorCar && ready.ReferenceDetails == ready.ReferenceCar);
    }

    private static void RestoreWidgets()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new WidgetSettings(dir.FullName);
            Require(store.Load() == OverlayModule.BrakingPoint);
            foreach (var set in new[] { OverlayModule.None, OverlayModule.Breakdown | OverlayModule.ThrottleTrace,
                Enum.GetValues<OverlayModule>().Aggregate((a, b) => a | b) })
            {
                store.Save(set);
                var restart = new DesktopState(new WidgetSettings(dir.FullName).Load());
                Require(restart.SetReference(Known()));
                restart.Accept(Packet(900));
                var view = restart.Snapshot();
                Require(view.CheckedModules == set && view.EnabledModules == set && !view.Running &&
                    view.CanToggle == (set != OverlayModule.None));
            }
            var path = dir.GetFiles().Single().FullName;
            File.WriteAllText(path, "128");
            Require(store.Load() == WidgetSettings.Default);
            File.WriteAllText(path, "Broken");
            Require(store.Load() == WidgetSettings.Default);
        }
        finally { dir.Delete(true); }
    }

    private static void RestoreHiddenWidget()
    {
        var pair = OverlayModule.Breakdown | OverlayModule.BrakeTrace;
        var state = new DesktopState(pair);
        Require(state.SetReference(Known()) && state.Snapshot().ActionCaption == "Start overlay · 2 widgets");
        state.Toggle();
        state.CloseModule(OverlayModule.BrakeTrace);
        Require(state.Snapshot() is { CheckedModules: OverlayModule.Breakdown, ActionCaption: "Stop overlay · 1 widget" });
        state.SetModuleEnabled(OverlayModule.BrakeTrace, true);
        Require(state.Snapshot().ActiveModules == pair);
        state.CloseModule(OverlayModule.BrakeTrace);
        state.Toggle();
        Require(!state.Snapshot().Running && state.Snapshot().CheckedModules == pair);
        state.SetModuleEnabled(OverlayModule.BrakeTrace, false);
        state.Toggle();
        Require(state.Snapshot().ActiveModules == OverlayModule.Breakdown);
        state.CloseModule(OverlayModule.Breakdown);
        Require(!state.Snapshot().Running && state.Snapshot().EnabledModules == OverlayModule.Breakdown);
        state.Toggle();
        state.SetModuleEnabled(OverlayModule.BrakeTrace, true);
        state.SetModuleEnabled(OverlayModule.Breakdown, false);
        Require(state.Snapshot().CheckedModules == OverlayModule.BrakeTrace);
        state.Shutdown();
        Require(!state.Snapshot().Running && state.Snapshot().EnabledModules == OverlayModule.BrakeTrace);
    }

    private static void DashboardDetails()
    {
        var state = new DesktopState();
        Require(state.SetReference(Known()));
        var before = state.Snapshot();
        Require(before.TrackHeading == Track.Track && before.TrackDetails == $"{Track.Configuration} · Reference car");
        Require(before.TrackStatus == null && before.OverlayNotice == null);
        state.Accept(Packet(900, Session with { Layout = Track with { Configuration = "Other layout" } }));
        state.Toggle();
        var after = state.Snapshot();
        Require(after.TrackDetails == "Other layout · Different car" && after.TrackStatus == after.CompatibilityText &&
            after.OverlayNotice == after.CoachingStatus && after.ReferenceDetails == before.ReferenceTrack);
    }

    private static void SavedReport()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new SummaryStore(dir.FullName);
            store.Enable();
            Require(!store.HasSavedSummary);
            store.Save(new SessionSummary(DateTimeOffset.Now, "Test", "Car", "Driver",
                null, 1, 92, null, 0, []));
            Require(store.HasSavedSummary);
            Require(store.Disable() && !store.HasSavedSummary);
        }
        finally { dir.Delete(true); }
    }

    private static void LayoutCompatibility()
    {
        var state = new DesktopState();
        Require(!state.SetReference(Known(), Track with { Configuration = "Moto" }));
        Require(state.SetReference(Known()));
        state.Accept(Packet(900, Session with { Layout = Track with { Configuration = "" } }));
        Require(state.Snapshot().Compatibility == Compatibility.Unknown && state.Snapshot().CanToggle);
        state.Accept(Packet(901, Session with { Layout = Track with { Configuration = "Moto" } }));
        Require(state.Snapshot().Compatibility == Compatibility.Mismatch && state.Snapshot().CanToggle);
        state.Accept(Packet(902));
        Require(state.Snapshot().Compatible && state.Snapshot().CanToggle &&
            state.Snapshot().ReferenceCar != state.Snapshot().SimulatorCar);
    }

    private static void StartStop()
    {
        var state = FeedbackReady();
        Require(state.Snapshot().Feedback == "On target" && state.Snapshot().ActionLabel == "Stop overlay");
        state.Toggle();
        Require(state.Snapshot().HasReference && state.Snapshot().Connected &&
            state.Snapshot().Feedback is null && !state.Snapshot().Running && state.Snapshot().CanToggle);
        state.Toggle();
        state.SetBrakingEnabled(false);
        Require(!state.Snapshot().Running && state.Snapshot().Connected && !state.Snapshot().CanToggle);
        state.SetBrakingEnabled(true);
        Require(state.Snapshot().CanToggle && !state.Snapshot().Running);
    }

    private static void Transport()
    {
        var state = FeedbackReady();
        state.Accept(new(null, "Idle", SdkUpdateKind.Stalled));
        Require(state.Snapshot().Connected && state.Snapshot().Running && state.Snapshot().Feedback is null);
        state.Accept(Packet(1501, kind: SdkUpdateKind.Resumed));
        Require(state.Snapshot().CoachingStatus.Contains("continuous forward", StringComparison.Ordinal));
        state.Accept(new(null, "SDK disconnected", SdkUpdateKind.Disconnected));
        Require(!state.Snapshot().Connected && state.Snapshot().Running && state.Snapshot().HasReference);
        state.Accept(Packet(0, kind: SdkUpdateKind.Connected));
        Require(state.Snapshot().Connected && state.Snapshot().Feedback is null);
    }

    private static void StaleFeedback()
    {
        var state = FeedbackReady();
        state.Accept(Packet(1501, pit: true));
        Require(state.Snapshot().Feedback is null && state.Snapshot().Running);

        state = FeedbackReady();
        state.Accept(Packet(1501, sessionNumber: 1));
        Require(state.Snapshot().Feedback is null && state.Snapshot().Running);

        state = FeedbackReady();
        Require(state.SetReference(Known("Replacement driver")));
        Require(state.Snapshot().ReferenceName == "Replacement driver" && !state.Snapshot().Running &&
            state.Snapshot().Feedback is null && state.Snapshot().Connected);
    }

    private static void Diagnostics()
    {
        var state = new DesktopState();
        state.SetReference(Known());
        state.Accept(Packet(900));
        state.Toggle();
        for (int i = 901; i <= 1500; i++)
        {
            int position = i % 1000;
            bool pedal = position is >= 255 and < 280 or >= 337 and < 368;
            state.Accept(Packet(i, brake: pedal ? .5 : 0));
        }

        Require(state.Snapshot().Feedback is null);
        Require(state.DiagnosticLines().Any(line => line.Contains("Ambiguous comparison", StringComparison.Ordinal)));
        for (int i = 0; i < 400; i++)
            state.Accept(new(null, $"Read failure {i}", SdkUpdateKind.ReadError));
        Require(state.DiagnosticLines().Length == 250);
        Require(state.DiagnosticLines()[^1].Contains("Read failure 399", StringComparison.Ordinal));
    }

    private static void DirectClose()
    {
        var state = FeedbackReady();
        int before = state.DiagnosticLines().Count(line => line.StartsWith("Lap ", StringComparison.Ordinal) ||
            line.Contains("  Lap ", StringComparison.Ordinal));
        state.StopBrakingOverlay();
        var snapshot = state.Snapshot();
        Require(!snapshot.Running && snapshot.ActionLabel == "Start overlay" && snapshot.Feedback is null);
        Require(snapshot.HasReference && snapshot.Connected && snapshot.BrakingEnabled && snapshot.CanToggle);
        for (int tick = 1501; tick <= 2500; tick++)
            state.Accept(Packet(tick));
        Require(state.DiagnosticLines().Count(line => line.Contains("  Lap ", StringComparison.Ordinal)) == before);
        Require(state.StartBrakingOverlay() && state.Snapshot().Feedback is null);
    }

    private static void IdempotentLifecycle()
    {
        var state = new DesktopState();
        Require(!state.StartBrakingOverlay());
        state.SetReference(Known());
        state.Accept(Packet(900, kind: SdkUpdateKind.Connected));
        Require(state.StartBrakingOverlay() && !state.StartBrakingOverlay());
        state.StopBrakingOverlay();
        state.StopBrakingOverlay();
        Require(state.DiagnosticLines().Count(line => line.Contains("Coaching stopped.", StringComparison.Ordinal)) == 1);
        Require(state.StartBrakingOverlay());
        state.Shutdown();
        int revision = state.DiagnosticRevision;
        state.Accept(Packet(901));
        Require(!state.StartBrakingOverlay() && !state.Snapshot().Connected && !state.Snapshot().Running);
        Require(state.Snapshot().Feedback is null && state.DiagnosticRevision == revision);
    }

    private static void Units()
    {
        var units = new DisplayUnits(true);
        Require(Math.Abs(units.Speed(160.9344) - 100) < .0001 && units.SpeedLabel == "mph");
        Require(units.SpeedDelta(-5) == "-3 mph");
        var sample = new FeedbackEvent(MatchKind.Early, -4.4, null, null, 0, 0,
            ComparisonEvidence.UniqueMatch, null, null, []);
        Require(units.Feedback(sample) == "14 ft early");
        Require(default(DisplayUnits).Feedback(sample) == "4 m early");
        Require(units.Feedback(sample with { Kind = MatchKind.Late, DeltaMetres = 10 }) == "33 ft late");
        Require(units.Feedback(sample with { Kind = MatchKind.OnTarget }) == "On target");
    }

    private static void DeltaColors()
    {
        Require(BreakdownSettings.Gain(BreakdownField.Entry, "-0.001") == 1);
        Require(BreakdownSettings.Gain(BreakdownField.Total, "+0.001") == -1);
        Require(BreakdownSettings.Gain(BreakdownField.Exit, "0.000") == 0);
        Require(BreakdownSettings.Gain(BreakdownField.ExitSpeed, "+4 mph") == 1);
        Require(BreakdownSettings.Gain(BreakdownField.MinimumSpeed, "-1 km/h") == -1);
        Require(BreakdownSettings.Gain(BreakdownField.ExitSpeed, new DisplayUnits(true).SpeedDelta(-.6)) == 0);
    }

    private static void UnitSelection()
    {
        var state = new DesktopState();
        var update = Packet(1);
        void Send(int sdk)
        {
            var packet = update.Packet!;
            state.Accept(update with { Packet = packet with { Snapshot = packet.Snapshot with { DisplayUnits = sdk } } });
        }
        Require(!state.Snapshot().Units.Imperial);
        Send(0);
        Require(state.Snapshot().Units.Imperial);
        state.Preference = UnitPreference.Metric;
        Require(!state.Snapshot().Units.Imperial);
        state.Preference = UnitPreference.Auto;
        Send(1);
        Require(!state.Snapshot().Units.Imperial);
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var settings = new UnitSettings(dir.FullName);
            Require(settings.Load() == UnitPreference.Auto);
            settings.Save(UnitPreference.Imperial);
            Require(DisplayUnits.Resolve(new UnitSettings(dir.FullName).Load(), 1).Imperial);
        }
        finally { dir.Delete(true); }
    }

    private static void OverlayFeedback()
    {
        var state = new DesktopState();
        var extended = new Lap(Lap.Samples.Select((sample, i) => i is >= 650 and < 680
            ? sample with { Brake = .5 } : sample).ToArray(), Lap.SamplePeriodSeconds);
        var known = Known();
        state.SetReference(known with { Imported = known.Imported with { Telemetry = extended } });
        state.Accept(Packet(900));
        Require(state.StartBrakingOverlay());
        for (int tick = 901; tick <= 1800; tick++)
        {
            int position = tick % 1000;
            double? pedal = position is >= 590 and < 620 or >= 690 and < 720 ? .5 : null;
            state.Accept(Packet(tick, brake: pedal));
        }
        Require(state.DiagnosticLines().Any(line => line.Contains("Ambiguous comparison", StringComparison.Ordinal)));
        Require(state.Snapshot().Feedback == "On target");
        state.Accept(Packet(1803));
        Require(state.Snapshot().Feedback is null && state.Snapshot().Running);
    }

    private static void PositionRoundTrip()
    {
        var folder = Directory.CreateTempSubdirectory("almost-coach-position-");
        try
        {
            string file = Path.Combine(folder.FullName, "nested", "braking.json");
            var store = new OverlayPositionStore(file);
            Require(store.Load() is null);
            var work = new WorkArea(-1920, -180, 1920, 1040);
            var location = new DesktopPoint(-1221, 503);
            var placement = OverlayPosition.Capture("DISPLAY2", work, 310, 68, location);
            Require(store.Save(placement));
            var restored = new OverlayPositionStore(file).Load();
            Require(placement == restored);
            Require(OverlayPosition.Restore(restored, "display2", work, 310, 68, 20) == location);
            var second = new OverlayPosition("DISPLAY2", .8, .2);
            Require(store.Save(second) && new OverlayPositionStore(file).Load() == second);
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void PlacementRecovery()
    {
        var original = new OverlayPosition("DISPLAY2", 1, 1);
        var smaller = new WorkArea(-1024, -80, 1024, 728);
        // A different physical window size reflects moving to another scale or changing DPI.
        Require(OverlayPosition.Restore(original, "DISPLAY2", smaller, 400, 90, 20) == new DesktopPoint(-400, 558));
        Require(OverlayPosition.Restore(original, "PRIMARY", new(0, 0, 1280, 720), 310, 68, 20) == new DesktopPoint(950, 20));
        Require(OverlayPosition.Restore(original, "DISPLAY2", new(-100, 12, 20, 20), 310, 68, 20) == new DesktopPoint(-100, 12));
        Require(OverlayPosition.Capture("M", smaller, 400, 90, new(-5000, 99999)) == new OverlayPosition("M", 0, 1));
    }

    private static void InvalidPosition()
    {
        var folder = Directory.CreateTempSubdirectory("almost-coach-invalid-position-");
        try
        {
            string file = Path.Combine(folder.FullName, "braking.json");
            var store = new OverlayPositionStore(file);
            foreach (string invalid in new[] { "{", "null", "{}", "{\"Monitor\":\"M\",\"Horizontal\":2,\"Vertical\":0}",
                "{\"Monitor\":\"M\",\"Horizontal\":1e309,\"Vertical\":0}", new string(' ', 4100) })
            {
                File.WriteAllText(file, invalid);
                Require(store.Load() is null);
            }
            Require(!store.Save(new OverlayPosition("M", double.NaN, 0)));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void OpenDisconnected()
    {
        var state = new DesktopState();
        Require(state.SetReference(Known()));
        Require(state.Snapshot().CanToggle && !state.Snapshot().Connected);
        Require(state.StartBrakingOverlay());
        var view = state.Snapshot();
        Require(view.Running && view.ActionLabel == "Stop overlay" && view.Feedback is null);
        Require(view.CoachingStatus.Contains("waiting for iRacing", StringComparison.Ordinal));
    }

    private static void ActivateOnConnection()
    {
        var state = OpenWaitingOverlay();
        state.Accept(Packet(200, kind: SdkUpdateKind.Connected));
        Require(state.Snapshot().Running && state.Snapshot().Compatible && state.Snapshot().Feedback is null);
        Feed(state, 201, 315);
        Require(state.Snapshot().Feedback is null);
        Feed(state, 316, 500);
        Require(state.Snapshot().Feedback == "On target");
    }

    private static void DisconnectWithOverlay()
    {
        var state = FeedbackReady();
        state.Accept(new(null, "SDK disconnected", SdkUpdateKind.Disconnected));
        var view = state.Snapshot();
        Require(view.Running && !view.Connected && view.Feedback is null && view.Compatibility == Compatibility.Unknown);
        Require(view.ActionLabel == "Stop overlay" && view.HasReference && view.BrakingEnabled);
    }

    private static void ResumeOnReconnect()
    {
        var state = FeedbackReady();
        state.Accept(new(null, "SDK disconnected", SdkUpdateKind.Disconnected));
        state.Accept(Packet(2200, kind: SdkUpdateKind.Connected));
        Require(state.Snapshot().Running && state.Snapshot().Feedback is null);
        Feed(state, 2201, 2315);
        Require(state.Snapshot().Feedback is null);
        Feed(state, 2316, 2500);
        Require(state.Snapshot().Feedback == "On target");
    }

    private static void MismatchWithOverlay()
    {
        var state = FeedbackReady();
        var mismatch = Session with { Layout = Track with { Configuration = "Moto" } };
        int comparisons = ComparisonCount(state);
        Feed(state, 1900, 2500, mismatch);
        var view = state.Snapshot();
        Require(view.Running && view.Compatibility == Compatibility.Mismatch && view.Feedback is null);
        Require(view.CoachingStatus.Contains("layouts differ", StringComparison.Ordinal));
        Require(ComparisonCount(state) == comparisons);
        Feed(state, 2900, 3500);
        Require(state.Snapshot().Running && state.Snapshot().Compatible && state.Snapshot().Feedback == "On target");
    }

    private static void CloseWhileWaiting()
    {
        foreach (bool closeDirectly in new[] { true, false })
        {
            var state = OpenWaitingOverlay();
            if (closeDirectly)
                state.StopBrakingOverlay();
            else
                state.Toggle();

            Feed(state, 900, 1500);
            var view = state.Snapshot();
            Require(!view.Running && view.Connected && view.Compatible && view.Feedback is null && view.CanToggle);
            Require(ComparisonCount(state) == 0);
            Require(state.StartBrakingOverlay());
            Feed(state, 1900, 2500);
            Require(state.Snapshot().Feedback == "On target");
        }
    }

    private static DesktopState OpenWaitingOverlay()
    {
        var state = new DesktopState();
        Require(state.SetReference(Known()) && state.StartBrakingOverlay());
        return state;
    }

    private static void PressureFormatting()
    {
        Require(BrakePressureDisplay.From(null) == new BrakePressureDisplay("—", "—", false));
        Require(BrakePressureDisplay.From(new(0, 1)) == new BrakePressureDisplay("0%", "100%", true));
        Require(BrakePressureDisplay.From(new(.995, .145)) == new BrakePressureDisplay("100%", "15%", true));
        Require(BrakePressureDisplay.From(new(.6049, .8051)) == new BrakePressureDisplay("60%", "81%", true));
    }

    private static void TraceLifecycle()
    {
        var state = OpenWaitingOverlay();
        state.SetModuleEnabled(OverlayModule.BrakeTrace, true);
        Feed(state, 200, 320);
        Require(state.Snapshot().Trace is null);
        Feed(state, 321, 450);
        Require(state.Snapshot().Trace!.Driver.Max(p => p.Brake) == .5);
        state.CloseModule(OverlayModule.BrakeTrace);
        Require(state.Snapshot() is { Trace: null, Feedback: "On target", Running: true });
        state.StopBrakingOverlay();
        state.SetBrakingEnabled(false);
        state.Toggle();
        Feed(state, 1200, 1450);
        Require(state.Snapshot() is { Trace: not null, Feedback: null, Pressure: null });
        state.Accept(Packet(1451, pit: true));
        Require(state.Snapshot() is { Trace: null, Running: true });
    }

    private static void ModuleSelection()
    {
        foreach (OverlayModule modules in Enumerable.Range(0, 128).Select(i => (OverlayModule)i))
        {
            var state = new DesktopState();
            state.SetReference(Known());
            state.SetBrakingEnabled(modules.HasFlag(OverlayModule.BrakingPoint));
            state.SetModuleEnabled(OverlayModule.BrakePressure, modules.HasFlag(OverlayModule.BrakePressure));
            state.SetModuleEnabled(OverlayModule.BrakeTrace, modules.HasFlag(OverlayModule.BrakeTrace));
            state.SetModuleEnabled(OverlayModule.CornerSpeed, modules.HasFlag(OverlayModule.CornerSpeed));
            state.SetModuleEnabled(OverlayModule.ThrottleTrace, modules.HasFlag(OverlayModule.ThrottleTrace));
            state.SetModuleEnabled(OverlayModule.SteeringTrace, modules.HasFlag(OverlayModule.SteeringTrace));
            state.SetModuleEnabled(OverlayModule.Breakdown, modules.HasFlag(OverlayModule.Breakdown));
            state.Toggle();
            var view = state.Snapshot();
            Require(!view.Connected && view.EnabledModules == modules && view.ActiveModules == modules &&
                view.Running == (modules != OverlayModule.None) && view.CanToggle == view.Running &&
                view.Pressure is null && view.Feedback is null);
        }
    }

    private static void IndependentModules()
    {
        var state = OpenWaitingOverlay();
        state.SetModuleEnabled(OverlayModule.BrakePressure, true);
        Feed(state, 200, 315);
        state.StopBrakingOverlay();
        Require(state.Snapshot().ActiveModules == OverlayModule.BrakePressure);
        Feed(state, 316, 480);
        Require(state.Snapshot().Pressure == new BrakePressure(.5, .5) && state.Snapshot().Feedback is null);
        state.SetBrakingEnabled(false);
        state.SetBrakingEnabled(true);
        Require(state.Snapshot().ActiveModules == (OverlayModule.BrakingPoint | OverlayModule.BrakePressure));
        state.SetModuleEnabled(OverlayModule.BrakePressure, false);
        Require(state.Snapshot().ActiveModules == OverlayModule.BrakingPoint && state.Snapshot().Pressure is null);
        state.StopBrakingOverlay();
        Require(!state.Snapshot().Running && state.Snapshot().CanToggle);

        // Closing a single window keeps its selection for the next explicit Start.
        state.SetModuleEnabled(OverlayModule.BrakePressure, true);
        state.Toggle();
        state.CloseModule(OverlayModule.BrakePressure);
        Require(state.Snapshot().ActiveModules == OverlayModule.BrakingPoint &&
            state.Snapshot().EnabledModules.HasFlag(OverlayModule.BrakePressure));
        state.Toggle();
        Require(!state.Snapshot().Running);
    }

    private static void PitRestarts()
    {
        var state = OpenWaitingOverlay();
        state.SetModuleEnabled(OverlayModule.BrakePressure, true);
        Feed(state, 200, 450);
        Require(state.Snapshot().Pressure == new BrakePressure(.5, .5));
        int tick = 450;
        foreach (double peak in new[] { .7, .9 })
        {
            state.Accept(Packet(++tick, pit: true));
            Require(state.Snapshot() is { Running: true, Feedback: null, Pressure: null });
            for (int position = 200; position <= 450; position++)
            {
                var update = Packet(position, brake: position is >= 300 and < 330 ? peak : 0);
                var packet = update.Packet!;
                var frame = packet.Frame with { Tick = ++tick, SessionTime = tick / 60d };
                state.Accept(update with { Packet = packet with { Frame = frame } });
                if (position == 315)
                    Require(state.Snapshot() is { Feedback: null, Pressure: null });
            }
            Require(state.Snapshot().Feedback == "On target");
            Require(state.Snapshot().Pressure == new BrakePressure(peak, .5));
        }
        Require(ComparisonCount(state) == 3);
    }

    private static void DuplicateDiagnostic()
    {
        var state = OpenWaitingOverlay();
        Feed(state, 200, 450);
        Feed(state, 200, 450);
        Require(ComparisonCount(state) == 1 && state.Snapshot().Feedback is null);
        Require(state.DiagnosticLines().Count(line => line.Contains("Duplicate suppressed") && line.Contains("R01")) == 1);
    }

    private static void TransientOutage()
    {
        foreach (var kind in new[] { SdkUpdateKind.Stalled, SdkUpdateKind.ReadError })
        {
            var state = OpenWaitingOverlay();
            Feed(state, 200, 450);
            state.Accept(new(null, "No frames", kind));
            Require(state.Snapshot() is { Connected: true, Feedback: null });
            Feed(state, 200, 450);
            Require(ComparisonCount(state) == 1 && state.Snapshot().Feedback == null);
            state.Accept(Packet(451, pit: true));
            Feed(state, 200, 450);
            Require(ComparisonCount(state) == 2);
        }
    }

    private static void UnverifiedLayout()
    {
        var state = OpenWaitingOverlay();
        Feed(state, 200, 450);
        Require(ComparisonCount(state) == 1);
        state.Accept(Packet(451, Session with { Layout = Track with { Configuration = "" } }));
        Require(state.Snapshot() is { Compatibility: Compatibility.Unknown, Feedback: null });
        Feed(state, 200, 450);
        Require(ComparisonCount(state) == 1 && state.Snapshot().Feedback == null);
        Feed(state, 200, 450, Session with { SubSessionId = 11 });
        Require(ComparisonCount(state) == 2 && state.Snapshot().Feedback == "On target");
    }

    private static void ReplaySession()
    {
        var state = OpenWaitingOverlay();
        Feed(state, 200, 450);
        var replay = Packet(451, pit: true, sessionNumber: 7);
        var packet = replay.Packet!;
        state.Accept(replay with { Packet = packet with { Frame = packet.Frame with { IsReplay = true } } });
        Require(state.Snapshot() is { Connected: true, Feedback: null });
        Feed(state, 200, 450);
        Require(ComparisonCount(state) == 1 && state.Snapshot().Feedback == null);
        Require(!state.DiagnosticLines().Any(line => line.Contains("Simulator session 7")));
    }

    private static void PressureLifecycle()
    {
        var state = OpenWaitingOverlay();
        var reference = Known();
        var points = Lap.Samples.Select((sample, i) => i is >= 650 and < 680 ? sample with { Brake = .8 } : sample).ToArray();
        state.SetReference(reference with { Imported = reference.Imported with { Telemetry = new Lap(points, Lap.SamplePeriodSeconds) } });
        state.SetModuleEnabled(OverlayModule.BrakePressure, true);
        state.Toggle();
        for (int tick = 200; tick <= 800; tick++)
        {
            double pedal = tick is >= 300 and < 330 ? .6 : tick is >= 650 and < 680 ? .7 : 0;
            state.Accept(Packet(tick, brake: pedal));
            var pair = state.Snapshot().Pressure;
            Require(pair is null || pair == new BrakePressure(.6, .5) || pair == new BrakePressure(.7, .8));
            if (tick == 500)
                Require(pair == new BrakePressure(.6, .5));
        }
        Require(state.Snapshot().Pressure == new BrakePressure(.7, .8));
        state.Accept(Packet(803));
        Require(state.Snapshot().Pressure is null && state.Snapshot().Feedback is null && state.Snapshot().Running);
        Feed(state, 804, 1450);
        Require(state.Snapshot().Pressure == new BrakePressure(.5, .5));
        state.Accept(Packet(1451, sessionNumber: 1));
        Require(state.Snapshot().Pressure is null && state.Snapshot().Running);
        Feed(state, 1460, 2450);
        Require(state.Snapshot().Pressure == new BrakePressure(.5, .5));
        state.Accept(new(null, "Disconnected", SdkUpdateKind.Disconnected));
        Require(state.Snapshot().Pressure is null && state.Snapshot().Feedback is null && state.Snapshot().Running);
    }

    private static void IndependentPositions()
    {
        var folder = Directory.CreateTempSubdirectory("almost-coach-modules-");
        try
        {
            var point = new OverlayPositionStore(Path.Combine(folder.FullName, "point.json"));
            var pressure = new OverlayPositionStore(Path.Combine(folder.FullName, "pressure.json"));
            var work = new WorkArea(-800, 0, 800, 600);
            var pointRect = new WorkArea(-320, 18, 294, 67);
            Require(OverlayPosition.FindAdjacent(work, pointRect, 294, 88, 10) == new DesktopPoint(-320, 95));
            Require(OverlayPosition.FindAdjacent(work, pointRect with { Top = 520 }, 294, 88, 10) == new DesktopPoint(-320, 422));
            var start = OverlayPosition.Capture("A", work, 294, 67, new(-320, 18));
            var next = OverlayPosition.Capture("B", new WorkArea(0, 0, 800, 600), 294, 88, new(30, 40));
            Require(point.Save(start) && pressure.Load() is null && pressure.Save(next));
            Require(point.Save(start with { Vertical = .2 }) && pressure.Load() == next);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void Feed(DesktopState state, int first, int last, LiveSession? session = null)
    {
        for (int tick = first; tick <= last; tick++)
            state.Accept(Packet(tick, session));
    }

    private static int ComparisonCount(DesktopState state) =>
        state.DiagnosticLines().Count(line => line.Contains("  Lap ", StringComparison.Ordinal));

    private static void Adjacent(int first, bool extra, int second = 357, int extraStart = 422, bool? expectPair = null)
    {
        var state = new DesktopState();
        var reference = Known();
        var lap = new Lap(Enumerable.Range(0, 1000)
            .Select(i => new Sample(i / 1000d, i is >= 300 and < 316 or >= 360 and < 380 ? .5 : 0)).ToArray(), 1d / 60);
        state.SetReference(reference with { Imported = reference.Imported with { Telemetry = lap } });
        state.SetModuleEnabled(OverlayModule.BrakeTrace, true);
        state.Accept(Packet(100, kind: SdkUpdateKind.Connected));
        state.Toggle();
        for (int i = 101; i < 550; i++)
        {
            double pedal = i >= first && i < first + 16 ? .4 : i >= second && i < second + 20 ? .7 :
                extra && i >= extraStart && i < extraStart + 28 ? .6 : 0;
            state.Accept(Packet(i, brake: pedal));
            if (i == 440 && first >= 180) Require(state.Snapshot().Trace == null && state.Snapshot().Feedback == null);
            if (i == 470 && (first == 210 || second == 451)) Require(state.Snapshot().Trace == null);
        }
        var trace = state.Snapshot().Trace;
        if (!(expectPair ?? (!extra && first != 285)))
        {
            Require(trace == null);
            if (expectPair == null) Require(state.Snapshot().Feedback == null);
            Require(state.DiagnosticLines().Any(line => line.Contains("CompetingCandidates")));
            return;
        }
        Require(trace?.PreviousZone?.Driver.Max(p => p.Brake) == .4 && trace.Driver.Max(p => p.Brake) == .7);
        Require(state.DiagnosticLines().Count(line => line.Contains("UniqueMatch")) == 2);
        Require(ComparisonCount(state) == 2);
        // Finishing the segment must not re-emit either driver as ambiguous.
        for (int i = 550; i <= 1005; i++)
            state.Accept(Packet(i, brake: 0));
        Require(ComparisonCount(state) == 2);
    }

    private static DesktopState FeedbackReady()
    {
        var state = new DesktopState();
        state.SetReference(Known());
        state.Accept(Packet(900, kind: SdkUpdateKind.Connected));
        state.Toggle();
        for (int i = 901; i <= 1500; i++)
            state.Accept(Packet(i));
        Require(state.Snapshot().Feedback == "On target");
        return state;
    }

    private static SdkUpdate Packet(int tick, LiveSession? session = null, SdkUpdateKind kind = SdkUpdateKind.Data,
        bool pit = false, int sessionNumber = 0, double? brake = null)
    {
        var point = Lap.Samples[tick % 1000];
        if (brake is double input)
            point = point with { Brake = input };
        var frame = new LiveFrame(tick, 60, tick / 60d, sessionNumber, tick / 1000, point,
            35, true, pit, false, 4, false);
        return new(new SdkPacket(session ?? Session, frame, new SdkSnapshot(0, 0, 0, point.LapFraction, null)), null, kind);
    }

    private static void Require(bool condition,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? detail = null)
    {
        if (!condition)
            throw new Exception($"Assertion failed: {detail}");
    }
}
