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
public enum OverlayModule { None = 0, BrakingPoint = 1, BrakePressure = 2, BrakeTrace = 4, CornerSpeed = 8, ThrottleTrace = 16, SteeringTrace = 32, Breakdown = 64 }

public sealed record DesktopSnapshot(
    string Connection, bool Connected, string SimulatorTrack, string SimulatorCar,
    string ReferenceTime, string ReferenceName, string ReferenceTrack, string ReferenceCar,
    bool HasReference, string? ImportError, Compatibility Compatibility, string CompatibilityText,
    OverlayModule EnabledModules, OverlayModule ActiveModules, bool CanToggle, string CoachingStatus,
    string? Feedback, BrakePressure? Pressure, BrakeTrace? Trace, CornerResult? Speed = null, CornerResult? Throttle = null)
{
    public DisplayUnits Units { get; init; }
    public string TrackLabel => Connected ? SimulatorTrack : HasReference ? ReferenceTrack : "Choose a reference lap";
    public string CarLabel => Connected ? SimulatorCar : HasReference ? ReferenceCar : "";
    public bool ShowRoute => HasReference && (!Connected || Compatible);
    public string? ReferenceDetails => !Connected || !HasReference ? null :
        !Compatible ? ReferenceTrack : ReferenceCar.Length > 0 && ReferenceCar != SimulatorCar ? ReferenceCar : null;
    public bool BrakingEnabled => EnabledModules.HasFlag(OverlayModule.BrakingPoint);
    public bool Running => ActiveModules != OverlayModule.None;
    public string SummaryStatus { get; init; } = "";
    public bool HasSummaryData { get; init; }
    public string ActionLabel => Running ? "Stop overlay" : "Start overlay";
    public OverlayModule CheckedModules => Running ? ActiveModules : EnabledModules;
    public string ActionCaption => System.Numerics.BitOperations.PopCount((uint)CheckedModules) switch
    {
        0 => ActionLabel,
        1 => $"{ActionLabel} · 1 widget",
        int n => $"{ActionLabel} · {n} widgets"
    };
    public Layout? DisplayLayout { get; init; }
    public string TrackHeading => string.IsNullOrWhiteSpace(DisplayLayout?.Track) ? TrackLabel : DisplayLayout.Track;
    public string TrackDetails => string.Join(" · ", new[] { DisplayLayout?.Configuration, CarLabel }
        .Where(s => !string.IsNullOrWhiteSpace(s)));
    public string CardHeading => Connected ? "IRACING SESSION" : "REFERENCE LAP";
    public string? TrackStatus => !Connected || !HasReference ? null : Compatible ? "✓  Compatible" : CompatibilityText;
    public string? OverlayNotice => Running && Connected || !CanToggle && HasReference ? CoachingStatus : null;
    public bool Compatible => Compatibility == Compatibility.Confirmed;
    public string? CornerNotice { get; init; }
    public CornerResult? Steering { get; init; }
    public CornerReview? Breakdown { get; init; }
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
    private OverlayModule enabledModules;
    public DesktopState(OverlayModule selected = WidgetSettings.Default) => enabledModules = selected;
    private OverlayModule activeModules;
    private bool Running => activeModules != OverlayModule.None;
    private bool backgroundSummary;
    private bool AnalysisRequested => !shutDown && (Running || backgroundSummary) && reference != null;
    private LiveState? analysisState;

    public void SetBackgroundSummary(bool enabled)
    {
        if (shutDown || backgroundSummary == enabled) return;
        backgroundSummary = enabled;
        if (!enabled && !Running)
        {
            FinishSummary();
            ResetCoaching(null);
        }
        AddDiagnostic(enabled ? "Background summary enabled." : "Background summary disabled.");
    }
    private bool shutDown;
    private LiveCoaching? coach;
    private FeedbackEvent? feedback;
    private int? sdkUnits;
    public UnitPreference Preference { get; set; }
    private DisplayUnits Units => DisplayUnits.Resolve(Preference, sdkUnits);
    private BrakePressure? pressure;
    private BrakeTrace? trace;
    private CornerResult? speed;
    private CornerResult? throttle;
    private CornerResult? steering;
    private CornerReview? breakdown;
    private bool hasReferenceWheel;
    private readonly Queue<(CornerReview Review, PassLink Pass)> reviews = new();
    private readonly Queue<(MeasuredLap Lap, double Finish)> measuredLaps = new();
    private bool summaryDirty;
    private Func<SessionSummary>? pendingSummary;
    public Func<SessionSummary>? TakeSummary(bool includeCurrent = false)
    {
        if (includeCurrent) FinishSummary();
        var pending = pendingSummary;
        pendingSummary = null;
        return pending;
    }

    private void FinishSummary()
    {
        if (!summaryDirty || reviewSession is not { } identity || reference == null) return;
        summaryDirty = false;
        var laps = measuredLaps.Select(x => x.Lap).ToArray();
        var corners = CornerReviews();
        var links = reviews.Where(x => x.Review.Timing != null).Select(x => x.Pass).ToArray();
        var finishes = measuredLaps.Select(x => new FinishLink(x.Finish, x.Lap.Seconds) { Lap = x.Lap.Number }).ToArray();
        var ended = DateTimeOffset.Now;
        var claim = reference.Imported.Claim;
        string name = claim?.Driver ?? reference.FileName;
        var telemetry = reference.Imported.Telemetry;
        pendingSummary = () => SessionSummary.Create(ended, TrackText(identity.Session.Layout),
            identity.Session.Car ?? "Unknown car", name, claim?.LapTime.TotalSeconds, laps, corners,
            identity.Session.TrackLengthMetres, telemetry) with
        {
            Recording = new RecordingLink(identity.Session.SessionId, identity.Session.SubSessionId,
                identity.Number, RecordingLink.ReferenceKey(telemetry), links, finishes)
        };
    }
    public CornerReview[] CornerReviews() => reviews.Select(x => x.Review).ToArray();
    private (LiveSession Session, int Number)? reviewSession;
    private string? cornerNotice;
    private bool hasReferenceGas;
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
            layout is not null ? TrackText(layout) : "Import a Garage 61 lap to compare your driving.",
            claim?.Car ?? "", reference is not null, importError, compatibility,
            compatibility switch
            {
                Compatibility.Confirmed => "Track compatibility confirmed",
                Compatibility.Mismatch => "Reference and simulator layouts differ",
                _ => "Track compatibility unknown"
            }, enabledModules, activeModules, Running || CanOpenOverlay(), status,
            feedback is null ? null : Units.Feedback(feedback), pressure, trace, speed, throttle)
        {
            Units = Units,
            DisplayLayout = connected ? session?.Layout : layout,
            Steering = steering,
            SummaryStatus = SummaryStatus(compatibility),
            HasSummaryData = summaryDirty || pendingSummary != null,
            Breakdown = breakdown,
            CornerNotice = !backgroundSummary && (enabledModules & (OverlayModule.CornerSpeed | OverlayModule.ThrottleTrace | OverlayModule.SteeringTrace | OverlayModule.Breakdown)) == 0
                ? null : cornerNotice ?? (reference != null && !hasReferenceGas && enabledModules.HasFlag(OverlayModule.ThrottleTrace)
                    ? "Throttle trace needs a reference with Throttle data."
                    : reference != null && !hasReferenceWheel && enabledModules.HasFlag(OverlayModule.SteeringTrace)
                    ? "For steering, reimport a lap with SteeringWheelAngle data." : null)
        };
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

        Stop(force: true);
        reference = lap;
        var samples = lap.Imported.Telemetry.Samples;
        cornerNotice = samples.Any(s => s.SpeedMps == null || s.YawRate == null)
            ? "For corner analysis, reimport a lap with Speed and YawRate data." : null;
        hasReferenceGas = samples.Any(s => s.Throttle != null);
        hasReferenceWheel = samples.Any(s => s.SteeringRadians != null);
        reviews.Clear();
        measuredLaps.Clear();
        reviewSession = null;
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
        // Closing one floating window hides it for this run. Clicking its
        // unchecked switch must reopen it even though it is still preferred.
        if (enabledModules.HasFlag(module) == enabled && !(enabled && Running && !activeModules.HasFlag(module)))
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
            OverlayModule.CornerSpeed => "Corner speed",
            OverlayModule.ThrottleTrace => "Throttle trace",
            OverlayModule.SteeringTrace => "Steering trace",
            OverlayModule.Breakdown => "Corner breakdown",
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
        if (coach == null) coachingState = AnalysisStatus(GetCompatibility());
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
        if (module == OverlayModule.CornerSpeed) speed = null;
        if (module == OverlayModule.ThrottleTrace) throttle = null;
        if (module == OverlayModule.SteeringTrace) steering = null;
        if (module == OverlayModule.Breakdown) breakdown = null;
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
                FinishSummary();
                // Offline test sessions reuse (0, 0) across simulator launches.
                // Missing IDs also cannot establish that a fresh launch is the same run.
                // Keep the finished review accessible until new measurements arrive.
                if (reviewSession is { Session.SessionId: <= 0, Session.SubSessionId: <= 0 })
                    reviewSession = null;
                connected = false;
                session = null;
                sessionKey = null;
            }
            if (update.Kind is SdkUpdateKind.Disconnected or SdkUpdateKind.Stalled or SdkUpdateKind.ReadError)
            {
                fresh = false;
                if (connected)
                    InterruptCoaching("Coaching paused while telemetry is unavailable.");
                else
                    ResetCoaching("Coaching paused while iRacing is disconnected.");
            }
            UpdateCompatibility();
            return;
        }

        connected = true;
        sdkUnits = packet.Snapshot.DisplayUnits;
        fresh = true;
        var key = (packet.Frame.SessionNumber, packet.Frame.TickRate);
        // A replay can refer to an earlier session. Don't let it replace live identity.
        if (session == null || (!packet.Frame.IsReplay && key.SessionNumber >= 0 &&
            (session != packet.Session || sessionKey != key)))
        {
            FinishSummary();
            session = packet.Session;
            sessionKey = key;
            // LiveCoaching validates the first frame before rearming published zones.
            InterruptCoaching(AnalysisStatus(GetCompatibility()));
            AddDiagnostic($"Simulator session {key.SessionNumber} · {TrackText(session.Layout)} · {session.Car ?? "Unknown car"}");
            UpdateCompatibility();
        }
        if (!AnalysisRequested)
            return;
        var compatibility = GetCompatibility();
        if (!CanAnalyze(compatibility))
        {
            // Unverified metadata interrupts measurement. Only a validated
            // session change or a new run can rearm previously published zones.
            InterruptCoaching(AnalysisStatus(compatibility));
            return;
        }

        coach ??= new LiveCoaching(reference!.Imported.Telemetry, layout!);
        var result = coach.Add(packet.Session, packet.Frame);
        analysisState = result.State;
        if (result.State == LiveState.OffTrack && !packet.Frame.IsReplay)
            FinishSummary();
        if (result.CompletedLap != null || result.Corner != null)
        {
            var identity = (packet.Session, packet.Frame.SessionNumber);
            if (reviewSession != identity)
            {
                reviews.Clear();
                measuredLaps.Clear();
                reviewSession = identity;
            }
            if (result.CompletedLap is { } lap)
            {
                if (measuredLaps.Count >= 1000) measuredLaps.Dequeue();
                measuredLaps.Enqueue((lap, lap.FinishSessionTime ?? packet.Frame.SessionTime));
            }
            summaryDirty = true;
        }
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
        if (result.Corner is { } corner)
        {
            if (reviews.Count >= 1000) reviews.Dequeue();
            var review = CornerReview.Measure(packet.Frame.Lap, corner);
            reviews.Enqueue((review, PassLink.From(review.Section, packet.Frame, review.Timing)));
            if (activeModules.HasFlag(OverlayModule.Breakdown)) breakdown = review;
            if (activeModules.HasFlag(OverlayModule.SteeringTrace)) steering = corner.Steering.Count > 0 ? corner : null;
            if (activeModules.HasFlag(OverlayModule.CornerSpeed)) speed = corner;
            if (activeModules.HasFlag(OverlayModule.ThrottleTrace)) throttle = corner.Throttle.Count > 0 ? corner : null;
            if (speed != null || throttle != null || steering != null)
                AddDiagnostic($"Corner {corner.Window.Number} · {corner.Window.EntryMetres:F0}–{corner.Window.ExitMetres:F0} m · " +
                    $"min {corner.Driver.MinimumKmh:F1}/{corner.Reference.MinimumKmh:F1} · exit {corner.Driver.ExitKmh:F1}/{corner.Reference.ExitKmh:F1} km/h · throttle {corner.Throttle.Count} points");
        }
        LiveFeedback? previousZone = null;
        foreach (var item in result.Feedback)
        {
            var entry = item.Result;
            if (activeModules.HasFlag(OverlayModule.BrakingPoint) && entry.Kind != MatchKind.Ambiguous)
                feedback = entry;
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
        AnalysisRequested && connected && fresh && compatibility == Compatibility.Confirmed;

    private string SummaryStatus(Compatibility compatibility)
    {
        if (!backgroundSummary) return Running ? "Overlay only · available until app closes" : "Analyze without overlays and save the latest review.";
        if (reference == null) return "Background · import a reference";
        if (!connected) return "Background · waiting for iRacing";
        if (!fresh) return "Background · waiting for telemetry";
        if (compatibility == Compatibility.Mismatch) return "Paused · track mismatch";
        if (compatibility != Compatibility.Confirmed) return "Background · checking track";
        if (cornerNotice != null) return "Lap times only · reimport for corner analysis";
        return analysisState switch
        {
            LiveState.Coaching => "Background analysis active",
            LiveState.OffTrack => "Background · waiting for track entry",
            _ => "Background · waiting for continuous driving"
        };
    }

    private string StartStatus()
    {
        if (reference is null)
            return importError is null ? "Import a reference to get started." : "Import a valid reference to get started.";
        return enabledModules != OverlayModule.None ? "Ready to open overlay" :
            backgroundSummary ? "Overlays are optional for Session Summary." : "Enable an overlay module to start.";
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

    private void Stop(bool force = false)
    {
        FinishSummary();
        bool keepAnalyzing = !force && backgroundSummary && !shutDown;
        if (Running)
            AddDiagnostic(keepAnalyzing ? "Overlay closed. Background summary remains enabled." : "Coaching stopped.");
        activeModules = OverlayModule.None;
        if (keepAnalyzing) ClearFeedback();
        else ResetCoaching(null);
    }

    private void ResetCoaching(string? state)
    {
        coach = null;
        InterruptCoaching(state);
    }

    private void InterruptCoaching(string? state)
    {
        coach?.Interrupt();
        analysisState = null;
        ClearFeedback();
        coachingState = state;
    }

    private void ClearFeedback()
    {
        speed = throttle = steering = null;
        breakdown = null;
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
