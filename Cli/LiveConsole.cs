using System.Globalization;
using AlmostCoach;
using AlmostCoach.Iracing;

internal static class LiveConsole
{
    private const string Usage = """
        Usage:
          dotnet run --project Cli -- live <reference.csv>
              [--reference-length <metres>] [--layout <track> <configuration>]
              [--sample-rate <reference-Hz>] [--diagnostics]

        --layout explicitly identifies a reference with missing or ambiguous filename metadata.
        --reference-length enables a comparison against the SDK length.
        """;

    public static async Task<int> Run(string[] args)
    {
        if (args is ["--help"])
        {
            Console.WriteLine(Usage);
            return 0;
        }
        try
        {
            if (args.Length == 0)
                throw new ArgumentException(Usage);
            double referenceRate = 60;
            double? nominal = null;
            Layout? asserted = null;
            bool diagnostics = false;
            var options = new HashSet<string>();
            for (int i = 1; i < args.Length; i++)
            {
                string option = args[i];
                if (!options.Add(option))
                    throw new ArgumentException($"Repeated option: {option}");
                switch (option)
                {
                    case "--reference-length" when i + 1 < args.Length:
                        nominal = Number(args[++i]);
                        break;
                    case "--sample-rate" when i + 1 < args.Length:
                        referenceRate = Number(args[++i]);
                        break;
                    case "--layout" when i + 2 < args.Length:
                        asserted = new Layout(args[++i], args[++i]);
                        break;
                    case "--diagnostics":
                        diagnostics = true;
                        break;
                    default:
                        throw new ArgumentException($"Unknown or incomplete option: {option}");
                }
            }

            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("Live iRacing telemetry requires Windows.");

            var imported = Garage61.Read(args[0], referenceRate);
            var claim = imported.Claim;
            var layout = asserted ?? (claim?.Configuration is { } config ? new Layout(claim.Track, config) : null);
            if (layout is null || !layout.IsComplete)
                throw new ArgumentException("Reference layout is unknown. Use --layout <track> <configuration> to confirm it explicitly.");
            if (claim?.AgreesWith(layout) == false)
                throw new ArgumentException("The asserted reference layout conflicts with the original filename.");

            var coach = new LiveCoaching(imported.Telemetry, layout);
            Console.WriteLine("ALMOST COACH — LIVE\n");
            Console.WriteLine(claim is null ? $"Reference: {Path.GetFileName(args[0])}" :
                $"Reference: {claim.Driver} — {claim.LapTime.ToString(@"mm\:ss\.fff")}");
            Console.WriteLine($"Reference layout: {layout.Track} — {layout.Configuration} ({(asserted is null ? "filename" : "explicitly confirmed")})");

            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler handler = (_, e) =>
            {
                e.Cancel = true;
                cancellation.Cancel();
            };
            Console.CancelKeyPress += handler;
            string? lastStatus = null;
            string? lastSdkStatus = null;
            SdkPacket? previousPacket = null;
            LiveSession? lastSession = null;
            int? lastSessionNumber = null;
            int? lastTickRate = null;
            try
            {
                await foreach (var update in new LiveSdkSource().ReadAsync(cancellation.Token))
                {
                    if (update.Status is { } sdkStatus && sdkStatus != lastSdkStatus)
                    {
                        Console.WriteLine(sdkStatus);
                        lastSdkStatus = sdkStatus;
                    }
                    if (update.Packet is not { } packet)
                    {
                        if (update.Kind == SdkUpdateKind.Disconnected)
                        {
                            lastSession = null;
                            lastSessionNumber = null;
                            lastTickRate = null;
                            previousPacket = null;
                        }
                        if (update.Kind is SdkUpdateKind.Disconnected or SdkUpdateKind.Stalled or SdkUpdateKind.ReadError)
                        {
                            if (update.Kind == SdkUpdateKind.Disconnected) coach.Disconnect();
                            else coach.Interrupt();
                            previousPacket = null;
                            lastStatus = null;
                        }
                        continue;
                    }

                    var result = coach.Add(packet.Session, packet.Frame);
                    if (!packet.Frame.IsReplay && packet.Frame.SessionNumber >= 0 &&
                        (lastSession != packet.Session || lastSessionNumber != packet.Frame.SessionNumber ||
                         lastTickRate != packet.Frame.TickRate))
                    {
                        lastSession = packet.Session;
                        lastSessionNumber = packet.Frame.SessionNumber;
                        lastTickRate = packet.Frame.TickRate;
                        Console.WriteLine($"Track: {packet.Session.Layout.Track} — {packet.Session.Layout.Configuration}");
                        Console.WriteLine($"Car: {packet.Session.Car ?? "unavailable"}");
                        Console.WriteLine($"Track compatibility: {(result.State == LiveState.Incompatible ? "blocked" : "confirmed")}");
                        if (double.IsFinite(packet.Session.TrackLengthMetres))
                        {
                            string difference = nominal is double length
                                ? $" (nominal {length:F2} m, difference {packet.Session.TrackLengthMetres - length:+0.00;-0.00;0.00} m)"
                                : "";
                            Console.WriteLine($"SDK racing-line length: {packet.Session.TrackLengthMetres:F2} m{difference}");
                        }
                        if (packet.Session.OfficialLengthMetres is double official)
                            Console.WriteLine($"SDK official course length: {official:F2} m");
                        if (diagnostics)
                            Console.WriteLine($"Session {packet.Frame.SessionNumber}, advertised SDK tick rate {packet.Frame.TickRate} Hz.");
                    }
                    PrintStatus(result.Detail);
                    if (diagnostics)
                    {
                        PrintContinuity(result.Continuity, previousPacket, packet);
                        foreach (var diagnostic in result.PublicationDiagnostics)
                            Console.WriteLine($"  {diagnostic}");
                        if (result.Adjustment is { } correction)
                            Console.WriteLine($"  Continuity adjusted: {correction.Check}, tick {correction.Tick}, " +
                                $"reported {correction.Reported:R}, used {correction.Applied:R}");
                    }
                    previousPacket = packet;
                    foreach (var feedback in result.Feedback)
                        PrintFeedback(feedback, diagnostics);
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            finally
            {
                coach.Disconnect();
                Console.CancelKeyPress -= handler;
            }

            return 0;

            void PrintStatus(string status)
            {
                if (lastStatus == status)
                    return;
                Console.WriteLine(status);
                lastStatus = status;
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException
            or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Console.Error.WriteLine($"Error: {error.Message}");
            return 2;
        }
    }

    private static double Number(string value)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double result) ||
            !double.IsFinite(result) || result <= 0)
            throw new ArgumentException("Expected a finite positive number.");
        return result;
    }

    private static void PrintContinuity(LiveContinuity? issue, SdkPacket? prior, SdkPacket current)
    {
        var frame = current.Frame;
        if (issue is not null)
        {
            string timing = issue.Previous is { } before
                ? $"tick delta {unchecked((uint)(frame.Tick - before.Tick))}, dt {frame.SessionTime - before.SessionTime:R} s"
                : "no preceding coaching frame";
            Console.WriteLine($"  Continuity {issue.Check}: {timing}, expected lap {issue.ExpectedLap?.ToString() ?? "n/a"}, " +
                $"wrapped {issue.PositionWrapped?.ToString() ?? "n/a"}, step {issue.PositionStep?.ToString("R") ?? "n/a"}");
            if (issue.Previous is { } previous)
                PrintFrame("previous", previous, prior?.Frame == previous ? prior.Snapshot : null);
            PrintFrame("current", frame, current.Snapshot);
            if (issue.DetectorDetail is not null)
                Console.WriteLine($"  Detector: {issue.DetectorDetail}");
            return;
        }

        if (prior is null || !IsDriving(prior.Frame) || !IsDriving(frame) ||
            prior.Session != current.Session || prior.Frame.SessionNumber != frame.SessionNumber)
            return;

        double previousPosition = prior.Frame.Pedals.LapFraction;
        double position = frame.Pedals.LapFraction;
        bool Crosses(double marker) => previousPosition < marker && position >= marker;
        if (prior.Frame.Lap != frame.Lap || position - previousPosition < -.5)
        {
            Console.WriteLine("  Start/finish counter or position transition:");
            PrintFrame("previous", prior.Frame, prior.Snapshot);
            PrintFrame("current", frame, current.Snapshot);
        }
        else if (current.Snapshot.LapDistanceMetres is double distance &&
            (Crosses(.25) || Crosses(.50) || Crosses(.75)))
        {
            Console.WriteLine($"  Distance check: lap {frame.Lap}, fraction {position:R}, SDK LapDist {distance:F3} m, " +
                $"fraction × racing-line length {position * current.Session.TrackLengthMetres:F3} m, " +
                $"difference {distance - position * current.Session.TrackLengthMetres:+0.000;-0.000;0.000} m.");
        }
    }

    private static bool IsDriving(LiveFrame frame) =>
        frame.IsOnTrack && !frame.OnPitRoad && !frame.InGarage && !frame.IsReplay;

    private static void PrintFrame(string label, LiveFrame frame, SdkSnapshot? snapshot)
    {
        Console.WriteLine($"  {label}: tick {frame.Tick}, SDK time {frame.SessionTime:R} s, session {frame.SessionNumber}, " +
            $"lap {frame.Lap}, fraction {frame.Pedals.LapFraction:R}, speed {frame.SpeedMetresPerSecond:F3} m/s, " +
            $"brake {frame.Pedals.Brake:R}, on track {frame.IsOnTrack}, pit {frame.OnPitRoad}, " +
            $"garage {frame.InGarage}, replay {frame.IsReplay}, state {frame.SessionState}");
        if (snapshot is not null)
            Console.WriteLine($"    slot {snapshot.RingSlot}, metadata revision {snapshot.SessionRevision}, " +
                $"unstable reads rejected {snapshot.UnstableReads}, raw fraction {snapshot.RawLapFraction:R}, " +
                $"SDK LapDist {snapshot.LapDistanceMetres?.ToString("R") ?? "n/a"} m");
    }

    private static void PrintFeedback(LiveFeedback feedback, bool diagnostics)
    {
        var item = feedback.Result;
        if (item.Kind == MatchKind.Ambiguous && !diagnostics)
            return;
        string label = item.ReferenceId is { } referenceId ? $"Zone {referenceId[1..]}" : $"Driver {item.DriverId}";
        Console.WriteLine($"Lap {feedback.Lap} | {label} | {FeedbackText.Format(item)}");
        if (diagnostics)
        {
            Console.WriteLine($"  SDK time {feedback.SessionTime:F3} s, position {item.PositionMetres:F2} m, " +
                $"latency {item.TimeSinceOnsetSeconds?.ToString("F3") ?? "n/a"} s / " +
                $"{item.DistanceSinceOnsetMetres?.ToString("F2") ?? "n/a"} m, " +
                $"delta {item.DeltaMetres?.ToString("+0.000;-0.000;0.000") ?? "n/a"} m, " +
                $"evidence {item.Evidence}, candidates [{string.Join(", ", item.Candidates)}]");
        }
    }
}
