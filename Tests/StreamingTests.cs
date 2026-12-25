using AlmostCoach;

internal static class StreamingTests
{
    internal static (string Name, Action Run)[] Cases =>
    [
        ("Streaming and batch agree on events, evidence, candidates and results", Consistency),
        ("An interrupted active application produces no finalized result", Incomplete),
        ("Invalid input interrupts even a near-complete stream until reset", InvalidInput),
        ("A pending release merges with a restart before publication", Merge),
        ("Absence waits for the full evidence region", Absence),
        ("Later competing applications prevent early publication", LateAmbiguity),
        ("Finalization and reset produce each result once", Reset),
        ("Boundary application waits for both sides of the export seam", Boundary),
        ("Deterministic replay and cancellation", () => Replay().GetAwaiter().GetResult()),
        ("Ambiguity leaves the latest driver-facing feedback intact", Latest),
        ("Pressure uses the peak of both completed, uniquely matched applications", Pressure),
        ("Trace aligns onsets and preserves merged gaps and distinct durations", TraceShape),
        ("Trace retains chronological samples across the CSV seam", TraceSeam),
        ("Trailing CSV overlap supplies no pedal evidence on either lap", OverlapEvidence),
        ("On-target and candidate windows include their exact boundaries", MatchBoundaries),
        ("Five-metre sample gaps permit absence evidence", CoverageBoundary),
        ("An endpoint touching the padded region still brackets pedal evidence", EvidenceBoundary),
        ("A CSV prefix onset retains its recorded driver ID and latency", PrefixOnset),
        ("The detector accepts exact half-percent position steps", StepBoundary),
        ("An exact 100 ms application qualifies before and after the merge delay", DurationBoundary),
        ("Extended adjacent matches check competing references across start/finish", ExtendedAcrossFinish),
        ("An equidistant shared onset cannot resolve an extended pair", ExtendedTie),
        ("A half-second reapplication groups only after its release settles", TapBoundary),
    ];

    private static readonly Layout Layout = new("Test Circuit", "Grand Prix");
    private const double Period = 1d / 60;

    private static void Consistency()
    {
        foreach (int rotation in new[] { 0, 15, 300, 500, 995 })
        {
            var reference = Trace(0, (14, 35, .3), (150, 182, .09), (330, 355, .6),
                (580, 600, .2), (780, 815, .4), (980, 1000, .3));
            var driver = Trace(rotation, (0, 30, .3), (152, 167, .08), (172, 190, .05),
                (340, 363, .6), (406, 419, .2), (650, 672, .4), (760, 763, .5), (975, 1000, .5));
            var output = Run(reference, driver);
            var batch = BrakingComparer.Compare(reference, Layout, driver, Layout, 1000);
            var final = output.Stream.FinalComparison!;
            Require(batch.Driver.Accepted.SequenceEqual(final.Driver.Accepted));
            Require(batch.Driver.Rejected.SequenceEqual(final.Driver.Rejected));
            Require(batch.Matches.Count == final.Matches.Count && output.Events.Count == batch.Matches.Count);
            foreach (var (expected, actual) in batch.Matches.Zip(final.Matches))
            {
                Require(expected.Kind == actual.Kind && expected.DeltaMetres == actual.DeltaMetres &&
                    expected.Evidence == actual.Evidence && expected.Candidates.SequenceEqual(actual.Candidates));
                var referenceId = actual.ReferenceIndex is int index ? $"R{index + 1:00}" : null;
                string[] expectedCandidates = actual.Candidates.Select(candidate => referenceId is not null
                    ? IdAtOnset(driver, final.Driver.Accepted[candidate])
                    : $"R{candidate + 1:00}").ToArray();
                var driverId = actual.DriverIndex is int driverIndex
                    ? IdAtOnset(driver, final.Driver.Accepted[driverIndex]) : null;
                BrakePressure? pressure = actual.Evidence == ComparisonEvidence.UniqueMatch
                    ? new(final.Driver.Accepted[actual.DriverIndex!.Value].PeakBrake,
                        final.Reference.Accepted[actual.ReferenceIndex!.Value].PeakBrake)
                    : null;
                Require(output.Events.Any(e => e.ReferenceId == referenceId && e.DriverId == driverId &&
                    e.Kind == actual.Kind && e.DeltaMetres == actual.DeltaMetres &&
                    e.Evidence == actual.Evidence && e.Candidates.SequenceEqual(expectedCandidates) && e.Pressure == pressure));
            }
        }
    }

    private static string IdAtOnset(Lap lap, BrakingEvent e)
    {
        for (int i = 0; i < lap.Samples.Count; i++)
        {
            var previous = lap.Samples[(i - 1 + lap.Samples.Count) % lap.Samples.Count];
            var current = lap.Samples[i];
            double step = current.LapFraction - previous.LapFraction;
            if (step < 0)
                step++;
            if (current.Brake < .05 || previous.Brake >= .05)
                continue;
            double onset = previous.LapFraction + step * (.05 - previous.Brake) / (current.Brake - previous.Brake);
            onset -= Math.Floor(onset);
            if (Math.Abs(onset - e.StartFraction) < 1e-8)
                return $"D{(i == 0 ? lap.Samples.Count : i)}";
        }
        throw new Exception($"No sample crosses onset {e.StartFraction}.");
    }

    private static void Incomplete()
    {
        var stream = New(Trace(0));
        var trace = Trace(0, (300, 1000, .6));
        Require(Add(stream, trace.Samples.Take(650)).Count == 0);
        stream.Interrupt();
        Require(stream.LatestFeedback is null && stream.FinalComparison is null);
        Expect<InvalidOperationException>(() => stream.Complete());
        stream.Reset();
        Require(Add(stream, trace.Samples.Take(650)).Count == 0);
        Expect<InvalidDataException>(() => stream.Complete());
    }

    private static void InvalidInput()
    {
        var lap = Trace(0, (300, 335, .6));
        var stream = New(lap);
        foreach (var invalid in new[] { new Sample(0, double.NaN), new Sample(.008, 0), new Sample(.9, 0) })
        {
            var valid = Add(stream, lap.Samples).Single();
            Expect<InvalidDataException>(() => stream.Add(invalid));
            Expect<InvalidOperationException>(() => stream.Complete());
            Expect<InvalidOperationException>(() => stream.Add(lap.Samples[0]));
            Require(stream.LatestFeedback == valid && stream.FinalComparison == null);
            stream.Reset();
            Require(stream.LatestFeedback == null);
        }
        Require(Add(stream, lap.Samples).Single().Kind == MatchKind.OnTarget);
        Require(stream.Complete().Count == 0);
    }

    private static void Merge()
    {
        var stream = New(Trace(0));
        var trace = Trace(0, (300, 323, .6), (327, 360, .8));
        Require(Add(stream, trace.Samples.Take(366)).Count == 0);
        var output = Add(stream, trace.Samples.Skip(366));
        Require(output.Count == 1 && output[0].DriverId == "D300");
        Require(output[0].PositionMetres >= 367 && output[0].ElapsedSeconds >= 367 * Period);
        Require(stream.Complete().Count == 0);
        var merged = stream.FinalComparison!.Driver.Accepted.Single();
        Require(merged.PeakBrake == .8 && merged.DurationSeconds > .97);
    }

    private static void Absence()
    {
        var reference = Trace(0, (300, 340, .6));
        var pending = New(reference);
        Require(Add(pending, Trace(0).Samples.Take(410)).Count == 0);
        var released = Add(pending, Trace(0).Samples.Skip(410)).Single();
        Require(released.Kind == MatchKind.DriverDidNotBrake && released.PositionMetres > 424);

        var withPedal = New(reference);
        var driver = Trace(0, (419, 422, .01));
        Require(Add(withPedal, driver.Samples.Take(410)).Count == 0);
        var ambiguous = Add(withPedal, driver.Samples.Skip(410)).Single();
        Require(ambiguous.Kind == MatchKind.Ambiguous && ambiguous.Evidence == ComparisonEvidence.PedalInputObserved);
    }

    private static void LateAmbiguity()
    {
        var stream = New(Trace(0, (300, 320, .5)));
        var driver = Trace(0, (260, 282, .6), (371, 400, .4));
        Require(Add(stream, driver.Samples.Take(390)).Count == 0);
        var output = Add(stream, driver.Samples.Skip(390));
        Require(output.Count == 3 && output.All(e => e.Kind == MatchKind.Ambiguous));
        Require(output[0].PositionMetres >= 407 && stream.LatestFeedback is null);
        Require(stream.Complete().Count == 0);
    }

    private static void Reset()
    {
        var trace = Trace(0, (300, 320, .5));
        var stream = New(trace);
        var published = Add(stream, trace.Samples).Single();
        Require(stream.LatestFeedback == published);
        Require(stream.Complete().Count == 0);
        Expect<InvalidOperationException>(() => stream.Complete());
        stream.Reset();
        Require(stream.LatestFeedback is null && stream.FinalComparison is null);
        var again = Add(stream, trace.Samples).Single();
        Require(again.ReferenceId == published.ReferenceId && again.ElapsedSeconds == published.ElapsedSeconds);
        stream.Interrupt();
        Require(stream.LatestFeedback == again);
        Expect<InvalidOperationException>(() => stream.Add(trace.Samples[0]));
    }

    private static void Boundary()
    {
        var trace = Trace(0, (980, 998, .5), (3, 25, .6));
        var stream = New(trace);
        Require(Add(stream, trace.Samples).Count == 0);
        var output = stream.Complete().Single();
        Require(output.Kind == MatchKind.OnTarget && output.PositionMetres == 999);
        Require(stream.FinalComparison!.Driver.Accepted.Single().EndFraction < .03);
    }

    private static async Task Replay()
    {
        var folder = Directory.CreateTempSubdirectory("almost-coach-replay-");
        try
        {
            var reference = Trace(0, (300, 330, .5));
            string path = Path.Combine(folder.FullName, "replay.csv");
            string header = "LapDistPct,Brake\n";
            File.WriteAllText(path, header + string.Join('\n', reference.Samples.Select(s =>
                FormattableString.Invariant($"{s.LapFraction},{s.Brake}"))));
            var source = new CsvReplaySource(path);

            async Task<FeedbackEvent> ReadOnce()
            {
                var stream = New(reference);
                var output = new List<FeedbackEvent>();
                await foreach (var sample in source.ReadAsync())
                    output.AddRange(stream.Add(sample));
                output.AddRange(stream.Complete());
                return output.Single();
            }

            var first = await ReadOnce();
            var second = await ReadOnce();
            Require(first.ElapsedSeconds == second.ElapsedSeconds && first.PositionMetres == second.PositionMetres &&
                first.DriverId == second.DriverId && first.Candidates.SequenceEqual(second.Candidates));

            // A malformed later row must not prevent delivery of the first row.
            File.WriteAllText(path, header + "0,0\n.001,invalid");
            using var cancellation = new CancellationTokenSource();
            await using var reader = source.ReadAsync(cancellation.Token).GetAsyncEnumerator();
            Require(await reader.MoveNextAsync() && reader.Current == new Sample(0, 0));
            cancellation.Cancel();
            try { await reader.MoveNextAsync(); }
            catch (OperationCanceledException) { return; }
            throw new Exception("Replay ignored cancellation.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void Latest()
    {
        var reference = Trace(0, (100, 120, .5), (410, 430, .5), (460, 480, .5));
        var driver = Trace(0, (100, 120, .5), (435, 450, .5));
        var result = Run(reference, driver);
        Require(result.Events[0].Kind == MatchKind.OnTarget);
        Require(result.Events.Skip(1).All(e => e.Kind == MatchKind.Ambiguous));
        Require(result.Stream.LatestFeedback == result.Events[0]);
    }

    private static void TraceShape()
    {
        var reference = Trace(0, (300, 330, .8));
        var driver = Trace(0, (310, 330, .5), (333, 370, .9));
        var (stream, events) = Run(reference, driver);
        var pair = events.Single().Trace!;
        Require(pair.Driver[0] == new BrakeTracePoint(0, .05) && pair.Reference[0] == pair.Driver[0]);
        Require(pair.Driver[^1].Brake == .02 && pair.Reference[^1].Brake == .02);
        Require(pair.Driver.Count(p => p.Brake == 0) == 3 && pair.Driver.Max(p => p.Brake) == .9);
        Require(pair.Driver[^1].Seconds == stream.FinalComparison!.Driver.Accepted.Single().DurationSeconds);
        Require(pair.Reference[^1].Seconds == BrakingDetector.Detect(reference).Accepted.Single().DurationSeconds);
        Require(pair.Driver[^1].Seconds > pair.Reference[^1].Seconds);
    }

    private static void TraceSeam()
    {
        var lap = Trace(0, (980, 1000, .6), (0, 20, .4));
        var pair = Run(lap, lap).Events.Single().Trace!;
        Require(pair.Driver.SequenceEqual(pair.Reference));
        Require(pair.Driver.Count == 42 && pair.Driver[1].Brake == .6 && pair.Driver[^2].Brake == .4);
        Require(pair.Driver.Zip(pair.Driver.Skip(1)).All(p => p.First.Seconds < p.Second.Seconds));
    }

    private static void OverlapEvidence()
    {
        var clean = Trace(0);
        var overlap = clean with { Samples = [.. clean.Samples, new(0, .8), new(.001, .8)] };
        var braking = Trace(0, (50, 80, .5));
        foreach (var (reference, driver, kind) in new[]
        {
            (braking, overlap, MatchKind.DriverDidNotBrake),
            (overlap, braking, MatchKind.ReferenceDidNotBrake)
        })
        {
            var batch = BrakingComparer.Compare(reference, Layout, driver, Layout, 1000);
            Require(batch.Matches.Single().Kind == kind);
            var replay = Run(reference, driver);
            Require(replay.Events.Single().Kind == kind && replay.Stream.FinalComparison!.Matches.Single().Kind == kind);
        }
    }

    private static void MatchBoundaries()
    {
        var reference = Trace(0, (150, 170, .5));
        foreach (var (offset, kind) in new[] { (3, MatchKind.OnTarget), (4, MatchKind.Late), (85, MatchKind.Late) })
        {
            var driver = Trace(0, (150 + offset, 170 + offset, .5));
            var output = Run(reference, driver);
            Require(output.Events.Single().Kind == kind && output.Stream.FinalComparison!.Matches.Single().Kind == kind);
        }
        Require(Run(reference, Trace(0, (236, 256, .5))).Events.All(e => !e.DeltaMetres.HasValue));
    }

    private static void CoverageBoundary()
    {
        var reference = Trace(0, (300, 340, .6));
        var driver = Trace(0);
        var stream = new StreamingComparison(reference, Layout, Layout, 5000, Period);
        Require(Add(stream, driver.Samples).Single().Kind == MatchKind.DriverDidNotBrake);
        Require(stream.Complete().Count == 0);
        var sparse = BrakingComparer.Compare(reference, Layout, driver, Layout, 5000.01);
        Require(sparse.Matches.Single().Evidence == ComparisonEvidence.InsufficientCoverage);
    }

    private static void StepBoundary()
    {
        var lap = new Lap(Enumerable.Range(0, 200).Select(i => new Sample(i / 200d, 0)).ToArray(), Period);
        Require(BrakingDetector.Detect(lap).Accepted.Count == 0);
        Expect<InvalidDataException>(() => BrakingDetector.Detect(lap with { Samples = lap.Samples.Skip(1).ToArray() }));
    }

    private static void EvidenceBoundary()
    {
        var reference = Trace(0, (555, 575, .05));
        // The 469-470 m segment ends exactly 85 m before the reference onset.
        var result = Run(reference, Trace(0, (469, 470, .01)));
        Require(result.Events.Single().Evidence == ComparisonEvidence.PedalInputObserved);
        Require(result.Stream.FinalComparison!.Matches.Single().Evidence == ComparisonEvidence.PedalInputObserved);
    }

    private static void PrefixOnset()
    {
        var lap = Trace(0, (0, 1, .03), (1, 30, .5));
        var result = Run(lap, lap).Events.Single();
        Require(result.DriverId == "D1" && result.DistanceSinceOnsetMetres is > 998 and < 999);
        Require(result.TimeSinceOnsetSeconds is > 16 and < 17 && result.Trace!.Driver.Count == 31);
    }

    private static void DurationBoundary()
    {
        var samples = Trace(0, (30, 36, .07)).Samples;
        var pending = BrakingDetector.DetectSegment(samples.Take(38).ToArray(), Period);
        Require(pending.PendingRelease.HasValue && pending.Closed.Length == 0);
        Require(BrakingDetector.DetectSegment(samples, Period).Closed.Length == 1);
        Require(BrakingDetector.DetectSegment(samples, Period - .000001).Closed.Length == 0);
    }

    private static void ExtendedAcrossFinish()
    {
        var reference = Trace(0, (150, 170, .5), (260, 280, .5), (940, 960, .5));
        var driver = Trace(0, (40, 60, .5), (220, 240, .5));
        var results = RunLive(reference, driver);
        Require(results.All(e => !e.Ordered && e.Trace is null));
        Require(results.Count(e => e.Evidence == ComparisonEvidence.CompetingCandidates) == 3);
    }

    private static void ExtendedTie()
    {
        var reference = Trace(0, (142, 162, .5), (252, 272, .5));
        var results = RunLive(reference, Trace(0, (32, 52, .5), (197, 217, .5)));
        Require(results.All(e => !e.Ordered && e.Trace is null));
        Require(results.Count(e => e.Evidence == ComparisonEvidence.CompetingCandidates) == 3);
    }

    private static void TapBoundary()
    {
        var reference = Trace(0, (390, 440, .5));
        var grouped = RunLive(reference, Trace(0, (390, 440, .5), (453, 483, .07))).Single();
        Require(grouped.Kind == MatchKind.OnTarget && grouped.PositionMetres > 489);
        Require(grouped.Trace!.Driver.Any(point => point.Brake == .07));
        var longer = RunLive(reference, Trace(0, (390, 440, .5), (453, 484, .07)));
        Require(longer.Length == 3 && longer.All(e => e.Kind == MatchKind.Ambiguous));
    }

    private static FeedbackEvent[] RunLive(Lap reference, Lap driver)
    {
        var coach = new LiveCoaching(reference, Layout);
        var session = new LiveSession(Layout, 1000, null, "Test car", 1, 1);
        return Enumerable.Range(10, 550).SelectMany(i => coach.Add(session,
            new LiveFrame(i, 60, i * Period, 1, 1, driver.Samples[i], 60, true, false, false, 4, false)).Feedback)
            .Select(f => f.Result).ToArray();
    }

    private static void Pressure()
    {
        var reference = Trace(0, (300, 335, .8), (600, 625, .7));
        var driver = Trace(0, (300, 325, .4), (328, 360, 1), (600, 603, .9), (800, 825, .6));
        var stream = New(reference);
        Require(Add(stream, driver.Samples.Take(335)).Count == 0);
        var finished = Add(stream, driver.Samples.Skip(335));
        var paired = finished.Single(e => e.Pressure.HasValue);
        Require(paired.Pressure == new BrakePressure(1, .8) && paired.ReferenceId == "R01" && paired.DriverId == "D300");
        Require(finished.Where(e => e.Pressure is null).All(e => e.Trace is null));
        Require(finished.Any(e => e.Kind == MatchKind.Ambiguous && e.Pressure is null));
        Require(finished.Any(e => e.Kind == MatchKind.ReferenceDidNotBrake && e.Pressure is null));
        Require(stream.Complete().Count == 0);

        var incomplete = New(reference);
        Require(Add(incomplete, driver.Samples.Take(345)).All(e => e.Pressure is null));
        incomplete.Interrupt();
        Require(incomplete.LatestFeedback is null);
    }

    private static StreamingComparison New(Lap reference) => new(reference, Layout, Layout, 1000, Period);

    private static List<FeedbackEvent> Add(StreamingComparison stream, IEnumerable<Sample> samples) =>
        samples.SelectMany(stream.Add).ToList();

    private static (StreamingComparison Stream, List<FeedbackEvent> Events) Run(Lap reference, Lap driver)
    {
        var stream = New(reference);
        var events = Add(stream, driver.Samples);
        events.AddRange(stream.Complete());
        return (stream, events);
    }

    private static Lap Trace(int rotation, params (int Start, int End, double Pedal)[] ranges) => new(
        Enumerable.Range(0, 1000).Select(i =>
        {
            int position = (i + rotation) % 1000;
            double pedal = ranges.FirstOrDefault(r => position >= r.Start && position < r.End).Pedal;
            return new Sample(position / 1000d, pedal);
        }).ToArray(), Period);

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private static void Require(bool condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? detail = null)
    {
        if (!condition)
            throw new Exception($"Assertion failed: {detail}");
    }
}
