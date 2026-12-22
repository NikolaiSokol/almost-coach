using AlmostCoach.Iracing;

namespace AlmostCoach.Desktop.Model;

public sealed record ReferenceLap(ImportedLap Imported, string FileName)
{
    public static ReferenceLap Read(string path)
    {
        var lap = Garage61.Read(path);
        BrakingDetector.Detect(lap.Telemetry);
        return new(lap, Path.GetFileName(path));
    }
}

public enum Compatibility { Unknown, Mismatch, Confirmed }

[Flags]
public enum OverlayModule { None = 0, BrakingPoint = 1, BrakePressure = 2, BrakeTrace = 4 }

public sealed record DesktopSnapshot(
    string Connection, bool Connected, string SimulatorTrack, string SimulatorCar,
    string ReferenceTime, string ReferenceName, string ReferenceTrack, string ReferenceCar,
    bool HasReference, string? ImportError, Compatibility Compatibility, string CompatibilityText,
    OverlayModule EnabledModules, OverlayModule ActiveModules, bool CanToggle, string CoachingStatus,
    string? Feedback, BrakePressure? Pressure, BrakeTrace? Trace)
{
    public bool BrakingEnabled => EnabledModules.HasFlag(OverlayModule.BrakingPoint);
    public bool Running => ActiveModules != OverlayModule.None;
    public string ActionLabel => Running ? "Stop overlay" : "Start overlay";
    public bool Compatible => Compatibility == Compatibility.Confirmed;
}

public sealed class DesktopState
{
    private const int DiagnosticLimit = 250;
    private readonly Queue<string> diagnostics = new();
    private ReferenceLap? reference;
    private Layout? layout;
    private string? importError;
    private LiveSession? session;
    private (int Number, int Rate)? sessionKey;
    private bool connected;
    private bool fresh;
    private OverlayModule enabledModules = OverlayModule.BrakingPoint;
    private OverlayModule activeModules;
    private bool Running => activeModules != OverlayModule.None;
    private bool shutDown;
    private LiveCoaching? coach;
    private string? feedback;
    private BrakePressure? pressure;
    private BrakeTrace? trace;
    private string? coachingState;
    private string? lastConnectionStatus;
    private Compatibility lastCompatibility;


    public event Action<string>? DiagnosticAdded;
    public int DiagnosticRevision { get; private set; }
    public string[] DiagnosticLines() => diagnostics.ToArray();

    public DesktopSnapshot Snapshot()
    {
        var compatibility = GetCompatibility();
        var claim = reference?.Imported.Claim;
        string connection = !connected ? "Waiting for iRacing" : fresh ? "Connected" : "Connected · telemetry idle";
        string status = Running ? coachingState ?? AnalysisStatus(compatibility) : StartStatus();
        return new DesktopSnapshot(connection, connected,
            session is { } live ? TrackText(live.Layout) : "—", session?.Car ?? "—",
            claim?.LapTime.ToString(@"mm\:ss\.fff") ?? "—",
            claim?.Driver ?? reference?.FileName ?? "No reference imported",
            layout is not null ? TrackText(layout) : "Import a Garage61 lap to compare braking points.",
            claim?.Car ?? "", reference is not null, importError, compatibility,
            compatibility switch
            {
                Compatibility.Confirmed => "Track compatibility confirmed",
                Compatibility.Mismatch => "Reference and simulator layouts differ",
                _ => "Track compatibility unknown"
            }, enabledModules, activeModules, Running || CanOpenOverlay(), status, feedback, pressure, trace);
    }

    public bool SetReference(ReferenceLap lap, Layout? identification = null)
    {
        var claim = lap.Imported.Claim;
        Layout? candidate = identification ?? (claim?.Configuration is not null
            ? new Layout(claim.Track, claim.Configuration) : null);
        if (candidate is null || !candidate.IsComplete)
        {
            SetImportError("Confirm the reference track and configuration to use this lap.");
            return false;
        }
        if (claim?.AgreesWith(candidate) == false)
        {
            SetImportError("The track or configuration conflicts with the reference filename.");
            return false;
        }

        Stop();
        reference = lap;
        layout = candidate;
        importError = null;
        AddDiagnostic($"Reference validated · {lap.FileName} · {TrackText(candidate)}" +
            (identification is null ? " (filename)" : " (confirmed manually)"));
        UpdateCompatibility();
        return true;
    }

    public void SetImportError(string message)
    {
        importError = message;
        AddDiagnostic($"Reference rejected · {message}");
    }

    public void SetBrakingEnabled(bool enabled) => SetModuleEnabled(OverlayModule.BrakingPoint, enabled);

    public void SetModuleEnabled(OverlayModule module, bool enabled)
    {
        if (enabledModules.HasFlag(module) == enabled)
            return;
        if (enabled)
        {
            enabledModules |= module;
            if (Running)
                activeModules |= module;
        }
        else
        {
            enabledModules &= ~module;
            CloseModule(module);
        }
        string name = module switch
        {
            OverlayModule.BrakingPoint => "Braking point",
            OverlayModule.BrakePressure => "Brake pressure",
            OverlayModule.BrakeTrace => "Brake trace",
            _ => throw new ArgumentOutOfRangeException(nameof(module))
        };
        AddDiagnostic($"{name} {(enabled ? "enabled" : "disabled")}.");
    }

    public void Toggle()
    {
        if (Running)
            Stop();
        else
            StartBrakingOverlay();
    }

    public bool StartBrakingOverlay()
    {
        if (Running || !CanOpenOverlay())
            return false;

        activeModules = enabledModules;
        coachingState = AnalysisStatus(GetCompatibility());
        AddDiagnostic($"Overlay opened · {coachingState}");
        return true;
    }

    public void StopBrakingOverlay() => CloseModule(OverlayModule.BrakingPoint);

    public void CloseModule(OverlayModule module)
    {
        if (!activeModules.HasFlag(module))
            return;
        if (activeModules == module)
        {
            Stop();
            return;
        }
        activeModules &= ~module;
        if (module == OverlayModule.BrakingPoint)
            feedback = null;
        if (module == OverlayModule.BrakeTrace)
            trace = null;
        if (module == OverlayModule.BrakePressure)
            pressure = null;
    }

    public void OverlayPositionSaveFailed() =>
        AddDiagnostic("Could not save overlay position. Check access to the ALMOST COACH local settings folder.");

    public void Shutdown()
    {
        shutDown = true;
        Stop();
        connected = false;
        fresh = false;
        session = null;
        sessionKey = null;
    }

    public void Accept(SdkUpdate update)
    {
        if (shutDown)
            return;
        if (update.Status is { } status && status != lastConnectionStatus)
        {
            AddDiagnostic(status);
            lastConnectionStatus = status;
        }

        if (update.Packet is not { } packet)
        {
            if (update.Kind == SdkUpdateKind.Disconnected)
            {
                connected = false;
                session = null;
                sessionKey = null;
            }
            if (update.Kind is SdkUpdateKind.Disconnected or SdkUpdateKind.Stalled or SdkUpdateKind.ReadError)
            {
                fresh = false;
                ResetCoaching(connected ? "Coaching paused while telemetry is unavailable." :
                    "Coaching paused while iRacing is disconnected.");
            }
            UpdateCompatibility();
            return;
        }

        connected = true;
        fresh = true;
        var key = (packet.Frame.SessionNumber, packet.Frame.TickRate);
        if (session != packet.Session || sessionKey != key)
        {
            session = packet.Session;
            sessionKey = key;
            ResetCoaching(AnalysisStatus(GetCompatibility()));
            AddDiagnostic($"Simulator session {key.SessionNumber} · {TrackText(session.Layout)} · {session.Car ?? "Unknown car"}");
            UpdateCompatibility();
        }
        if (!Running)
            return;
        var compatibility = GetCompatibility();
        if (!CanAnalyze(compatibility))
        {
            ResetCoaching(AnalysisStatus(compatibility));
            return;
        }

        coach ??= new LiveCoaching(reference!.Imported.Telemetry, layout!);
        var result = coach.Add(packet.Session, packet.Frame);
        if (result.State != LiveState.Coaching)
            ClearFeedback();
        string state = result.State switch
        {
            LiveState.Coaching => "Coaching active",
            LiveState.WaitingForStart => result.Detail,
            LiveState.OffTrack => "Coaching paused · waiting for on-track telemetry.",
            _ => "Coaching paused · waiting for continuous on-track telemetry."
        };
        if (state != coachingState)
        {
            AddDiagnostic(result.Detail);
            coachingState = state;
        }
        if (result.Continuity is { } issue)
        {
            AddDiagnostic($"Continuity {issue.Check} · expected lap {issue.ExpectedLap} · step {issue.PositionStep:R} · " +
                $"{ShortFrame(issue.Previous)} → {ShortFrame(issue.Current)} · slot {packet.Snapshot.RingSlot} · " +
                $"unstable reads {packet.Snapshot.UnstableReads}" +
                (issue.DetectorDetail is null ? "" : $" · {issue.DetectorDetail}"));
        }
        if (result.Adjustment is { } correction)
            AddDiagnostic($"Continuity adjusted · {correction.Check} · tick {correction.Tick} · " +
                $"reported {correction.Reported:R} → used {correction.Applied:R}");
        foreach (var diagnostic in result.PublicationDiagnostics)
            AddDiagnostic(diagnostic);
        LiveFeedback? previousZone = null;
        foreach (var item in result.Feedback)
        {
            var entry = item.Result;
            if (activeModules.HasFlag(OverlayModule.BrakingPoint) && entry.Kind != MatchKind.Ambiguous)
                feedback = FeedbackText.Format(entry);
            if (activeModules.HasFlag(OverlayModule.BrakePressure) && entry.Pressure is { } pair)
                pressure = pair;
            if (activeModules.HasFlag(OverlayModule.BrakeTrace) && entry.Trace is { } curves)
                trace = entry.Ordered && previousZone?.Lap == item.Lap
                    ? curves with { PreviousZone = previousZone.Result.Trace } : curves;
            previousZone = entry.Ordered && previousZone == null ? item : null;
            AddDiagnostic($"Lap {item.Lap} · {entry.ReferenceId ?? entry.DriverId} · {FeedbackText.Format(entry)} · " +
                $"{entry.Evidence} · candidates {string.Join(", ", entry.Candidates)} · " +
                $"{entry.PositionMetres:F2} m · latency {entry.TimeSinceOnsetSeconds:F3} s · Δ {entry.DeltaMetres:+0.000;-0.000;0.000} m");
        }
    }

    private bool CanOpenOverlay() => !shutDown && reference is not null && enabledModules != OverlayModule.None;

    private bool CanAnalyze(Compatibility compatibility) =>
        Running && connected && fresh && compatibility == Compatibility.Confirmed;

    private string StartStatus()
    {
        if (reference is null)
            return importError is null ? "Import a reference to get started." : "Import a valid reference to get started.";
        return enabledModules != OverlayModule.None ? "Ready to open overlay" : "Enable an overlay module to start.";
    }

    private string AnalysisStatus(Compatibility compatibility)
    {
        if (!connected)
            return "Overlay open · waiting for iRacing.";
        if (!fresh)
            return "Coaching paused · waiting for fresh simulator telemetry.";
        return compatibility switch
        {
            Compatibility.Mismatch => "Coaching paused · reference and simulator layouts differ.",
            Compatibility.Unknown => "Coaching paused · waiting for a verified simulator layout and track length.",
            _ => "Waiting for continuous forward on-track telemetry."
        };
    }

    private Compatibility GetCompatibility()
    {
        if (layout is null || session is null || !session.Layout.IsComplete)
            return Compatibility.Unknown;
        if (!layout.Matches(session.Layout))
            return Compatibility.Mismatch;
        return LiveCoaching.IsCompatible(layout, session) ? Compatibility.Confirmed : Compatibility.Unknown;
    }

    private void UpdateCompatibility()
    {
        var current = GetCompatibility();
        if (current == lastCompatibility)
            return;
        lastCompatibility = current;
        AddDiagnostic($"Track compatibility · {current}");
    }

    private void Stop()
    {
        if (Running)
            AddDiagnostic("Coaching stopped.");
        activeModules = OverlayModule.None;
        ResetCoaching(null);
    }

    private void ResetCoaching(string? state)
    {
        coach?.Disconnect();
        coach = null;
        ClearFeedback();
        coachingState = state;
    }

    private void ClearFeedback()
    {
        feedback = null;
        pressure = null;
        trace = null;
    }

    private void AddDiagnostic(string message)
    {
        if (diagnostics.Count == DiagnosticLimit)
            diagnostics.Dequeue();
        diagnostics.Enqueue($"{DateTime.Now:HH:mm:ss}  {message}");
        DiagnosticAdded?.Invoke(message);
        DiagnosticRevision++;
    }

    private static string TrackText(Layout layout) => $"{layout.Track} · {layout.Configuration}";

    private static string ShortFrame(LiveFrame? frame) => frame is { } f
        ? $"tick {f.Tick}, t {f.SessionTime:R}, lap {f.Lap}, pos {f.Pedals.LapFraction:R}, speed {f.SpeedMetresPerSecond:F2} m/s"
        : "no previous frame";
}
