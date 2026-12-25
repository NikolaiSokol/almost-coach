using AlmostCoach;
using System.Runtime.CompilerServices;

internal static class MeasurementRegressionTests
{
    internal static (string Name, Action Run)[] Cases =>
    [
        ("Sparse live laps preserve brake latency, traces, corner measurements and splits", FullLaps),
        ("Active Reset repeats the partial pass without carrying pending measurements", PartialPasses)
    ];

    private static readonly Layout Track = new("Synthetic", "Full");
    private static readonly LiveSession Session = new(Track, 1000, 1017, "Car", 0, 0);
    private static readonly Lap Reference = new(Enumerable.Range(0, 250)
        .Select(i => SampleAt(i * 4, false)).ToArray(), 1d / 16);

    private static Sample SampleAt(double x, bool driver)
    {
        bool first = x < 500;
        double apex = first ? (driver ? 255 : 248) : (driver ? 653 : 664);
        double d = x - apex;
        double peak = first ? (driver ? .8 : .75) : (driver ? .63 : .71);
        double rise = (d + (first ? 90 : 116)) / 10;
        double fall = (-d - (first ? 30 : 10)) / 16;
        return new Sample(x / 1000, peak * Math.Clamp(Math.Min(rise, fall), 0, 1))
        {
            YawRate = Math.Abs(d) < 48 ? (first ? .48 : -.55) : 0,
            SpeedMps = Math.Min(62, (driver ? 29 : 32) + Math.Abs(d) * (first ? .28 : .32)),
            Throttle = Math.Clamp((d + 8) / (driver ? 65 : 54), 0, 1),
            SteeringRadians = double.DegreesToRadians((first ? 1 : -1) * (42 - Math.Abs(d) / 2))
        };
    }

    // Key every publication by its actual SDK tick so an extra, missing or delayed result fails.
    private static (Dictionary<int, LiveFeedback> Brakes, Dictionary<int, CornerResult> Corners,
        Dictionary<int, MeasuredLap> Laps) Drive(params (int Start, int End)[] runs)
    {
        var coach = new LiveCoaching(Reference, Track);
        var brakes = new Dictionary<int, LiveFeedback>();
        var corners = new Dictionary<int, CornerResult>();
        var laps = new Dictionary<int, MeasuredLap>();
        int tick = 0;
        double time = 100;
        foreach (var (start, end) in runs)
        for (int i = start; i < end; i++)
        {
            int row = i % 400;
            var sample = SampleAt(row * 2.5 + .75, true);
            time += row switch { >= 84 and < 130 => .044, >= 240 and < 285 => .038, _ => .040 };
            // The second full lap skips the second brake and takes longer on the final straight.
            if (i / 400 == 2 && row >= 200) sample = sample with { Brake = 0 };
            if (i / 400 == 2 && row >= 320) time += .002;
            var frame = new LiveFrame(++tick, 25, time, 0, i / 400, sample, sample.SpeedMps!.Value,
                true, false, false, 4, false);
            var update = coach.Add(Session, frame);
            if (update.State == LiveState.ContinuityLost) throw new Exception($"Tick {tick}: {update.Detail}");
            foreach (var item in update.Feedback) brakes.Add(tick, item);
            if (update.Corner is { } corner) corners.Add(tick, corner);
            if (update.CompletedLap is { } lap) laps.Add(tick, lap);
        }
        return (brakes, corners, laps);
    }

    // Values captured from the pre-change engine. The 16 Hz reference and variable SDK clock
    // use different grids, with the finish, pedal thresholds and section splits between samples.
    private static void FullLaps()
    {
        var (brakes, corners, laps) = Drive((380, 1205));
        Check(brakes.Count == 4 && corners.Count == 4 && laps.Count == 2);
        Check(brakes[118].Lap == 1 && brakes[518].Lap == 2);
        Near(104.776, brakes[118].SessionTime);
        Near(120.870, brakes[518].SessionTime);
        FirstBrake(brakes[118].Result, 3.936);
        FirstBrake(brakes[518].Result, 3.936);

        // This longer application defers publication until the release can no longer merge.
        var early = brakes[281].Result;
        Check(brakes[281].Lap == 1 && early is { ReferenceId: "R02", Kind: MatchKind.Early,
            Evidence: ComparisonEvidence.UniqueMatch, Pressure: { DriverPeak: .63, ReferencePeak: .71 } });
        Near(111.382, brakes[281].SessionTime);
        Near(-11.366923764811, early.DeltaMetres);
        Near(650.75, early.PositionMetres);
        Near(10.542, early.ElapsedSeconds);
        Near(113.412698412699, early.DistanceSinceOnsetMetres);
        Near(1.772603174603, early.TimeSinceOnsetSeconds);
        Trace(early.Trace!.Driver, 44, .07875, 1.650024691358);
        Trace(early.Trace.Reference, 28, .284, 1.662411971831);

        var missed = brakes[717].Result;
        Check(brakes[717].Lap == 2 && missed is { ReferenceId: "R02", Kind: MatchKind.DriverDidNotBrake,
            Evidence: ComparisonEvidence.NoPedalInputObserved, DeltaMetres: null, Pressure: null, Trace: null });
        Near(128.868, brakes[717].SessionTime);
        Near(740.75, missed.PositionMetres);
        Near(192.045774647887, missed.DistanceSinceOnsetMetres);
        Near(2.982732394366, missed.TimeSinceOnsetSeconds);

        for (int lap = 1; lap <= 2; lap++)
        {
            int offset = (lap - 1) * 400;
            Corner(corners[155 + offset], true);
            Corner(corners[321 + offset], false);
            var result = laps[421 + offset];
            Check(result.Number == lap);
            Near(5.517333333333, result.First);
            Near(5.2786, result.Second);
            Near(lap == 1 ? 5.298066666667 : 5.458066666667, result.Third);
            Near(lap == 1 ? 16.094 : 16.254, result.Seconds);
            Near(lap == 1 ? 116.922 : 133.176, result.FinishSessionTime);
        }
    }

    private static void PartialPasses()
    {
        // Reset while braking for turn two, returning to a moving point on the same lap.
        var (brakes, corners, laps) = Drive((20, 240), (20, 170));
        Check(brakes.Count == 2 && corners.Count == 2 && laps.Count == 0);
        Check(brakes[78].Lap == 0 && brakes[298].Lap == 0);
        Near(103.176, brakes[78].SessionTime);
        Near(112.160, brakes[298].SessionTime);
        FirstBrake(brakes[78].Result, 3.136);
        FirstBrake(brakes[298].Result, 3.136);
        Corner(corners[115], true);
        Corner(corners[335], true);
    }

    private static void FirstBrake(FeedbackEvent result, double elapsed)
    {
        Check(result is { ReferenceId: "R01", Kind: MatchKind.Late, Evidence: ComparisonEvidence.UniqueMatch,
            Pressure: { DriverPeak: .8, ReferencePeak: .75 } });
        Near(8, result.DeltaMetres);
        Near(243.25, result.PositionMetres);
        Near(elapsed, result.ElapsedSeconds);
        Near(77.916666666667, result.DistanceSinceOnsetMetres);
        Near(1.302666666667, result.TimeSinceOnsetSeconds);
        Trace(result.Trace!.Driver, 26, .06, .984609523810);
        Trace(result.Trace.Reference, 17, .15, .965833333333);
    }

    private static void Trace(IReadOnlyList<BrakeTracePoint> points, int count, double first, double duration)
    {
        Check(points.Count == count && points[0] == new BrakeTracePoint(0, .05));
        Near(first, points[1].Brake);
        Near(duration, points[^1].Seconds);
        Near(.02, points[^1].Brake);
    }

    private static void Corner(CornerResult result, bool first)
    {
        Check(result.Window == (first ? new CornerWindow(1, 176, 334) : new CornerWindow(2, 592, 750)));
        Near(first ? .052416666667 : -.017383333333, result.Timing?.Entry);
        Near(first ? .104016666667 : -.022383333333, result.Timing?.Mid);
        Near(first ? .086816666667 : .009016666667, result.Timing?.Exit);
        Near(first ? .24325 : -.03075, result.Timing?.Total);
        Near(first ? 255.75 : 653.25, result.Driver.MinimumMetres);
        Near(first ? 105.156 : 104.688, result.Driver.MinimumKmh);
        Near(first ? 184.032 : 216.144, result.Driver.ExitKmh);
        Near(first ? 248 : 664, result.Reference.MinimumMetres);
        Near(115.2, result.Reference.MinimumKmh);
        Near(first ? 201.888 : 214.272, result.Reference.ExitKmh);
        Check(result.Throttle.Count == 159 && result.Steering.Count == 159);
        Near(first ? .123076923077 : .4, result.Throttle[79].Driver);
        Near(.277777777778, result.Throttle[79].Reference);
        Near(first ? 41.475 : -33, result.Steering[79].Driver);
        Near(first ? 38.5 : -38.5, result.Steering[79].Reference);
    }

    private static void Check(bool condition, [CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (!condition) throw new Exception($"Failed {expression}");
    }

    private static void Near(double expected, double? actual, [CallerArgumentExpression(nameof(actual))] string? name = null)
    {
        if (actual is not double value || !double.IsFinite(value) || Math.Abs(value - expected) > 1e-9)
            throw new Exception($"{name} expected {expected:R}, got {actual:R}");
    }
}
