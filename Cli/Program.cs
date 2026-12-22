using System.Globalization;
using AlmostCoach;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

if (args.Length > 0 && args[0] == "live")
    return await LiveConsole.Run(args[1..]);

const string usage = """
Usage:
  dotnet run --project Cli -- <reference.csv> <driver.csv> <track-length-metres>
      [--confirm-layout | --layout <track> <configuration>] [--diagnostics] [--sample-rate <Hz>]
  dotnet run --project Cli -- replay <reference.csv> <driver.csv> <track-length-metres>
      [--confirm-layout | --layout <track> <configuration>] [--diagnostics] [--sample-rate <Hz>]
      [--speed <multiplier> | --deterministic]
  dotnet run --project Cli -- live --help

--confirm-layout accepts the matching track and configuration claims in both filenames.
--layout asserts a track and configuration and checks any available filename claims.
""";

if (args.Length == 1 && args[0] == "--help")
{
    Console.WriteLine(usage);
    return 0;
}

bool replay = args.Length > 0 && args[0] == "replay";
if (replay)
    args = args[1..];

try
{
    if (args.Length < 3)
        throw new ArgumentException(usage);
    double length = Number(args[2], "Track length");
    double rate = 60;
    bool diagnostics = false;
    bool deterministic = false;
    double speed = 1;
    bool confirm = false;
    Layout? asserted = null;
    var seen = new HashSet<string>();
    for (int i = 3; i < args.Length; i++)
    {
        string option = args[i];
        if (!seen.Add(option))
            throw new ArgumentException($"Repeated option: {option}");
        switch (option)
        {
            case "--diagnostics":
                diagnostics = true;
                break;
            case "--confirm-layout":
                confirm = true;
                break;
            case "--layout" when i + 2 < args.Length:
                asserted = new Layout(args[++i], args[++i]);
                break;
            case "--sample-rate" when i + 1 < args.Length:
                rate = Number(args[++i], "Sample rate");
                break;
            case "--speed" when replay && i + 1 < args.Length:
                speed = Number(args[++i], "Playback speed");
                break;
            case "--deterministic" when replay:
                deterministic = true;
                break;
            default:
                throw new ArgumentException($"Unknown or incomplete option: {option}");
        }
    }

    if (deterministic && seen.Contains("--speed"))
        throw new ArgumentException("Use one of --speed or --deterministic.");

    var reference = Garage61.Read(args[0], rate);
    if (replay)
    {
        var replayLayout = ConfirmLayout(reference.Claim, Garage61.ParseClaim(args[1]), asserted, confirm);
        var source = new CsvReplaySource(args[1], rate, deterministic ? null : speed);
        return await Replay(reference.Telemetry, replayLayout, length, source, diagnostics);
    }

    var driver = Garage61.Read(args[1], rate);
    var layout = ConfirmLayout(reference.Claim, driver.Claim, asserted, confirm);
    var detection = new DetectionSettings();
    var matching = new MatchingSettings();
    var result = BrakingComparer.Compare(reference.Telemetry, layout, driver.Telemetry, layout, length,
        detection, matching);

    Console.WriteLine("ALMOST COACH\nBraking Point Analysis\n");
    Console.WriteLine($"{layout.Track} ({layout.Configuration}) · {length:G} m");
    Console.WriteLine($"Reference: {Describe(reference.Claim, args[0])}");
    Console.WriteLine($"Driver:    {Describe(driver.Claim, args[1])}\n");

    foreach (var match in result.Matches)
    {
        string zone = match.ReferenceIndex is int referenceIndex
            ? $"Zone {referenceIndex + 1:00}"
            : $"Driver event {match.DriverIndex!.Value + 1:00}";
        string status = match.Kind switch
        {
            MatchKind.Early => $"{Math.Abs(match.DeltaMetres!.Value):F0} m early",
            MatchKind.Late => $"{match.DeltaMetres!.Value:F0} m late",
            MatchKind.OnTarget => "On target",
            MatchKind.DriverDidNotBrake => "Driver didn't brake in comparison region",
            MatchKind.ReferenceDidNotBrake => "Reference didn't brake in comparison region",
            _ => "Ambiguous comparison"
        };
        Console.WriteLine($"{zone,-17} {status}");
    }
    if (result.Matches.Count == 0)
        Console.WriteLine("No braking events detected.");

    if (diagnostics)
    {
        Console.WriteLine(FormattableString.Invariant(
            $"\nThresholds: start {detection.Start:P0}, release {detection.Release:P0}, minimum {detection.MinSeconds:F2} s, gap {detection.MaxGapSeconds:F2} s, sample rate {rate:G} Hz, window {matching.WindowMetres:G} m, on target ±{matching.OnTargetMetres:G} m"));
        PrintEvents("Reference", result.Reference.Accepted, length);
        PrintEvents("Driver", result.Driver.Accepted, length);
        PrintRejected("Reference", result.Reference.Rejected, length);
        PrintRejected("Driver", result.Driver.Rejected, length);
        Console.WriteLine("\nMatching decisions");
        foreach (var match in result.Matches)
        {
            string label = match.ReferenceIndex is int i ? $"Reference {i + 1:00}" : $"Driver {match.DriverIndex!.Value + 1:00}";
            string other = match.ReferenceIndex.HasValue ? "driver" : "reference";
            string candidates = match.Candidates.Count == 0
                ? "none" : string.Join(", ", match.Candidates.Select(index => $"{index + 1:00}"));
            string delta = match.DeltaMetres is double metres ? $", delta {metres:+0.000;-0.000;0.000} m" : "";
            Console.WriteLine($"{label}: {match.Kind}, {other} candidates {candidates}{delta}, evidence {match.Evidence}");
        }
    }
    return 0;
}
catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Error: {error.Message}");
    return 2;
}

static double Number(string value, string name)
{
    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double result) ||
        !double.IsFinite(result) || result <= 0)
        throw new ArgumentException($"{name} must be a finite positive number.");
    return result;
}

static Layout ConfirmLayout(FilenameClaim? reference, FilenameClaim? driver, Layout? asserted, bool confirm)
{
    if (confirm && asserted is not null)
        throw new ArgumentException("Use one of --confirm-layout or --layout.");
    if (confirm && reference is { Configuration: { } configuration } && driver?.Configuration is not null)
        asserted = new Layout(reference.Track, configuration);
    if (asserted is null || !asserted.IsComplete)
        throw new ArgumentException("Establish compatibility with --confirm-layout or --layout <track> <configuration>.");
    if (reference?.AgreesWith(asserted) == false || driver?.AgreesWith(asserted) == false)
        throw new ArgumentException("Track or configuration mismatch with filename claims.");
    return asserted;
}

static string Describe(FilenameClaim? claim, string path) => claim is null
    ? Path.GetFileName(path)
    : $"{claim.Driver} · {claim.Car} · {claim.LapTime.ToString(@"mm\:ss\.fff")} (filename)";

static void PrintEvents(string label, IReadOnlyList<BrakingEvent> events, double length)
{
    Console.WriteLine($"\n{label} events ({events.Count})");
    for (int i = 0; i < events.Count; i++)
    {
        var item = events[i];
        Console.WriteLine($"{i + 1:00}  {item.StartFraction:F8} → {item.EndFraction:F8}  " +
            $"({item.StartFraction * length:F2} → {item.EndFraction * length:F2} m), " +
            $"{item.DurationSeconds:F3} s, peak {item.PeakBrake:P1}");
    }
}

static void PrintRejected(string label, IReadOnlyList<RejectedBrakingEvent> rejected, double length)
{
    Console.WriteLine($"\n{label} rejected events ({rejected.Count})");
    foreach (var item in rejected)
    {
        var e = item.Event;
        Console.WriteLine($"{e.StartFraction:F8} → {e.EndFraction:F8} " +
            $"({e.StartFraction * length:F2} → {e.EndFraction * length:F2} m), " +
            $"{e.DurationSeconds:F3} s, peak {e.PeakBrake:P1}, reason {item.Reason}");
    }
}
static async Task<int> Replay(Lap reference, Layout layout, double length, ITelemetrySource source, bool diagnostics)
{
    var stream = new StreamingComparison(reference, layout, layout, length, source.SamplePeriodSeconds);
    using var cancellation = new CancellationTokenSource();
    ConsoleCancelEventHandler handler = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        cancellation.Cancel();
    };
    Console.CancelKeyPress += handler;
    Console.WriteLine($"ALMOST COACH · Replay\n{layout.Track} ({layout.Configuration}) · {length:G} m\n");

    void Print(IReadOnlyList<FeedbackEvent> events)
    {
        foreach (var item in events)
        {
            if (item.Kind == MatchKind.Ambiguous && !diagnostics)
                continue;

            string ids = string.Join("/", new[] { item.ReferenceId, item.DriverId }.OfType<string>());
            string delay = item.TimeSinceOnsetSeconds is double seconds
                ? $"{item.DistanceSinceOnsetMetres:F2} m / {seconds:F3} s after onset"
                : "onset delay unavailable";
            string message = FeedbackText.Format(item);
            Console.WriteLine($"{item.ElapsedSeconds,7:F3} s  {item.PositionMetres,7:F2} m  {ids,-10} {message}  [{delay}]");
            if (diagnostics)
                Console.WriteLine($"  Evidence {item.Evidence}, candidates [{string.Join(", ", item.Candidates)}], " +
                    $"delta {item.DeltaMetres?.ToString("+0.000;-0.000;0.000") ?? "n/a"} m");
        }
    }

    try
    {
        await foreach (var sample in source.ReadAsync(cancellation.Token))
            Print(stream.Add(sample));
        cancellation.Token.ThrowIfCancellationRequested();
        Print(stream.Complete());
        return 0;
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
    {
        stream.Interrupt();
        Console.Error.WriteLine("Replay interrupted.");
        return 130;
    }
    finally
    {
        Console.CancelKeyPress -= handler;
    }
}