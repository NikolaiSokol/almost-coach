using AlmostCoach;

internal static class EngineStressTests
{
    private const int Variants = 2048;

    internal static (string Name, Action Run)[] Cases =>
    [
        ($"Stress: {Variants} rotated laps publish the batch results exactly once", () => Run(Streaming)),
        ($"Stress: {Variants} live interruptions, recoveries and practice resets", () => Run(Live)),
    ];

    private static readonly Layout Track = new("Test Circuit", "Grand Prix");
    private static readonly double[] Pedals = [0, .000001, .019, .02, .049, .05, .07, .2, .5, .8, 1];

    private static void Run(Action<Random> scenario)
    {
        // Each variant is independent. Reproducing a failure needs just its reported seed.
        for (int seed = 0; seed < Variants; seed++)
        {
            try { scenario(new Random(seed)); }
            catch (Exception error)
            {
                throw new Exception($"{scenario.Method.Name} seed {seed}: {error.Message}", error);
            }
        }
    }

    private static void Streaming(Random random)
    {
        int count = random.Next(200, 261);
        double length = count * random.Next(2, 8);
        var referencePedals = new double[count];
        var driverPedals = new double[count];

        void Pulse(double[] pedals, int start)
        {
            int width = random.Next(1, 22);
            double peak = Pedals[random.Next(Pedals.Length)];
            for (int i = 0; i < width; i++)
                pedals[(start + i + count) % count] = peak;
        }

        // Vary short touches, sub-threshold inputs, reapplications, omissions and extra presses.
        int zones = random.Next(2, 10);
        for (int i = 0; i < zones; i++)
        {
            int start = random.Next(count);
            Pulse(referencePedals, start);
            if (random.Next(4) != 0) Pulse(driverPedals, start + random.Next(-18, 19));
            if (random.Next(3) == 0) Pulse(driverPedals, random.Next(count));
        }

        Lap Rotate(double[] pedals)
        {
            int offset = random.Next(count);
            var samples = new Sample[count + random.Next(2)];
            for (int i = 0; i < samples.Length; i++)
            {
                int position = (offset + i) % count;
                // A contradictory trailing overlap must never supply pedal evidence.
                samples[i] = new(position / (double)count, i == count ? 1 - pedals[position] : pedals[position]);
            }
            return new(samples, 1d / (30 * random.Next(1, 4)));
        }

        var reference = Rotate(referencePedals);
        var driver = Rotate(driverPedals);
        Lap OneTraversal(Lap lap) => lap.Samples.Count == count ? lap :
            lap with { Samples = lap.Samples.Take(count).ToArray() };
        var batch = BrakingComparer.Compare(OneTraversal(reference), Track, OneTraversal(driver), Track, length);
        var stream = new StreamingComparison(reference, Track, Track, length, driver.SamplePeriodSeconds);
        if (random.Next(8) == 0)
        {
            int cut = random.Next(1, count);
            for (int i = 0; i < cut; i++) stream.Add(driver.Samples[i]);
            var previous = stream.LatestFeedback;
            stream.Interrupt();
            Require(stream.LatestFeedback == previous && stream.FinalComparison == null);
            stream.Reset();
            Require(stream.LatestFeedback == null && stream.FinalComparison == null);
        }

        // Complete alone reuses the batch matcher. Check all earlier publications as well.
        var published = new Dictionary<(string?, string?), FeedbackEvent>();
        FeedbackEvent? latest = null;
        void Capture(IReadOnlyList<FeedbackEvent> results, int index)
        {
            foreach (var result in results)
            {
                Require(published.TryAdd((result.ReferenceId, result.DriverId), result));
                Require(result.ElapsedSeconds == index * driver.SamplePeriodSeconds);
                Require(Math.Abs(result.PositionMetres - driver.Samples[index].LapFraction * length) < 1e-9);
                Require(result.TimeSinceOnsetSeconds.HasValue == result.DistanceSinceOnsetMetres.HasValue);
                if (result.TimeSinceOnsetSeconds is double time)
                {
                    Require(time >= 0 && time <= result.ElapsedSeconds);
                    Require(result.DistanceSinceOnsetMetres is >= 0 && result.DistanceSinceOnsetMetres <= length);
                }
                if (result.Kind != MatchKind.Ambiguous) latest = result;
            }
            Require(stream.LatestFeedback == latest);
        }
        for (int i = 0; i < driver.Samples.Count; i++) Capture(stream.Add(driver.Samples[i]), i);
        Capture(stream.Complete(), driver.Samples.Count - 1);
        var final = stream.FinalComparison!;
        Require(batch.Reference.Accepted.SequenceEqual(final.Reference.Accepted));
        Require(batch.Reference.Rejected.SequenceEqual(final.Reference.Rejected));
        Require(batch.Driver.Accepted.SequenceEqual(final.Driver.Accepted));
        Require(batch.Driver.Rejected.SequenceEqual(final.Driver.Rejected));
        Require(batch.Matches.Count == final.Matches.Count && published.Count == batch.Matches.Count);

        string[] driverIds = batch.Driver.Accepted.Select(e => DriverId(driver, count, e)).ToArray();
        static string ReferenceId(int i) => $"R{i + 1:00}";
        foreach (var (expected, actual) in batch.Matches.Zip(final.Matches))
        {
            Require(expected with { Candidates = actual.Candidates } == actual &&
                expected.Candidates.SequenceEqual(actual.Candidates));
            string? r = expected.ReferenceIndex is int ri ? ReferenceId(ri) : null;
            string? d = expected.DriverIndex is int di ? driverIds[di] : null;
            var result = published[(r, d)];
            Require(result.Kind == expected.Kind && result.DeltaMetres == expected.DeltaMetres &&
                result.Evidence == expected.Evidence);
            Require(result.Candidates.SequenceEqual(expected.Candidates.Select(i => r != null ? driverIds[i] : ReferenceId(i))));
            if (expected.Evidence == ComparisonEvidence.UniqueMatch)
            {
                var a = batch.Reference.Accepted[expected.ReferenceIndex!.Value];
                var b = batch.Driver.Accepted[expected.DriverIndex!.Value];
                Require(result.Pressure == new BrakePressure(b.PeakBrake, a.PeakBrake));
                CheckTrace(result.Trace!.Reference, a);
                CheckTrace(result.Trace.Driver, b);
            }
            else Require(result.Trace == null && result.Pressure == null);
        }
    }

    // Recover the recorded sample ID directly from the raw upward crossing, even at the seam.
    private static string DriverId(Lap lap, int count, BrakingEvent application)
    {
        for (int i = 1; i <= count; i++)
        {
            var from = lap.Samples[i - 1];
            var to = lap.Samples[i % count];
            if (from.Brake >= .05 || to.Brake < .05) continue;
            double step = to.LapFraction - from.LapFraction;
            if (step < 0) step++;
            double onset = from.LapFraction + step * (.05 - from.Brake) / (to.Brake - from.Brake);
            double delta = application.StartFraction - onset;
            if (Math.Abs(delta - Math.Round(delta)) < 1e-12) return $"D{i}";
        }
        throw new Exception($"Missing raw crossing for driver onset {application.StartFraction}.");
    }

    private static void CheckTrace(IReadOnlyList<BrakeTracePoint> trace, BrakingEvent application)
    {
        Require(trace[0] == new BrakeTracePoint(0, .05));
        Require(trace[^1] == new BrakeTracePoint(application.DurationSeconds, .02));
        Require(trace.Max(point => point.Brake) == application.PeakBrake);
        for (int i = 1; i < trace.Count; i++) Require(trace[i].Seconds > trace[i - 1].Seconds);
    }

    private static void Live(Random random)
    {
        // Three non-overlapping candidate windows. Break observation during the second
        // application or its release delay, then recover in time to measure the third.
        const int count = 256;
        const int metresPerSample = 3;
        int first = random.Next(50, 63), interrupted = random.Next(123, 132), last = random.Next(198, 212);
        int width = random.Next(5, 15);
        int rate = random.Next(20, 31);
        int lap = random.Next(1, 50);
        int tick = random.Next(2) == 0 ? random.Next(5000) : int.MaxValue - random.Next(250);
        int speed = metresPerSample * rate;
        double time = random.Next(1000);
        double peak = random.Next(2, 11) / 10d;
        int shift = random.Next(-5, 6);
        double delta = (shift + .05 / peak - .05 / .5) * metresPerSample;
        var kind = Math.Abs(delta) <= 3 + 1e-9 ? MatchKind.OnTarget : delta < 0 ? MatchKind.Early : MatchKind.Late;
        bool Braking(int i) => i - first >= 0 && i - first < width ||
            i - interrupted >= 0 && i - interrupted < width || i - last >= 0 && i - last < width;

        var reference = new Lap(Enumerable.Range(0, count)
            .Select(i => new Sample(i / (double)count, Braking(i) ? .5 : 0)).ToArray(), 1d / rate);
        var session = new LiveSession(Track, count * metresPerSample, null, "Test car", 0, 0);
        var coach = new LiveCoaching(reference, Track);
        var published = new List<string>();
        int suppressed = 0;

        LiveFrame Frame(int i) => new(unchecked(++tick), rate, time += 1d / rate, 1, lap,
            new Sample(i / (double)count, Braking(i - shift) ? peak : 0), speed, true, false, false, 4, false);

        void Drive(int from, int through)
        {
            for (int i = from; i <= through; i++)
            {
                var frame = Frame(i);
                var update = coach.Add(session, frame);
                Require(update.State == LiveState.Coaching || i == from && update.State == LiveState.WaitingForStart);
                Require(update.CompletedLap == null);
                suppressed += update.PublicationDiagnostics.Count;
                foreach (var feedback in update.Feedback)
                {
                    var result = feedback.Result;
                    Require(feedback.Lap == lap && feedback.SessionTime == frame.SessionTime);
                    Require(result.Kind == kind && result.Evidence == ComparisonEvidence.UniqueMatch);
                    Require(result.DeltaMetres is double measured && Math.Abs(measured - delta) < 1e-9);
                    Require(result.Pressure == new BrakePressure(peak, .5));
                    Require(result.Trace != null && result.Candidates.Single() == result.DriverId);
                    double onset = (result.ReferenceId == "R01" ? first : last) + shift - 1 + .05 / peak;
                    Require(result.TimeSinceOnsetSeconds is double elapsed && Math.Abs(elapsed - (i - onset) / rate) < 1e-9);
                    Require(result.DistanceSinceOnsetMetres is double metres &&
                        Math.Abs(metres - (i - onset) * metresPerSample) < 1e-9);
                    published.Add(result.ReferenceId!);
                }
                if (random.Next(12) == 0)
                {
                    int buffered = coach.BufferedSamples;
                    var duplicate = coach.Add(session, frame);
                    Require(duplicate.Feedback.Count == 0 && coach.BufferedSamples == buffered);
                }
            }
        }

        int anchor = first - random.Next(32, 42);
        int cut = interrupted + shift + random.Next(2, width + 2);
        Drive(anchor, cut - 1);
        Require(published.SequenceEqual(["R01"]));
        var next = Frame(cut);
        var (fault, check) = random.Next(8) switch
        {
            0 => (next with { Tick = unchecked(++tick) }, "TickSequence"),
            1 => (next with { Tick = unchecked(tick - 1) }, "ConflictingTick"),
            2 => (next with { SessionTime = time += 4d / rate }, "SessionTime"),
            3 => (next with { Pedals = new((cut - random.Next(2, 8)) / (double)count, peak) }, "PositionStep"),
            4 => (next with { Pedals = next.Pedals with { Brake = double.NaN } }, "InvalidFrame"),
            5 => (next with { IsReplay = true }, null),
            6 => (next with { IsOnTrack = false }, null),
            _ => (next with { Lap = lap + 2 }, "LapCounter")
        };
        var loss = coach.Add(session, fault);
        Require(loss.State == (check == null ? LiveState.OffTrack : LiveState.ContinuityLost));
        Require(loss.Continuity?.Check == check);
        Require(loss.Feedback.Count == 0 && loss.CompletedLap == null && coach.BufferedSamples == 0);
        Drive(cut + 1, last + 34);
        Require(published.SequenceEqual(["R01", "R03"]) && suppressed == 0);

        // Re-observing the same lap after a read interruption must not rearm R01.
        coach.Interrupt();
        Require(coach.BufferedSamples == 0);
        Drive(anchor, first + 34);
        Require(published.Count == 2 && suppressed == 1);

        // Jump back with an unfinished application. Only a confirmed Active Reset
        // should rearm R01. A failed confirmation preserves duplicate protection.
        var pending = Frame(first + 35) with { Pedals = new((first + 35) / (double)count, 1) };
        Require(coach.Add(session, pending).Feedback.Count == 0);
        var jump = coach.Add(session, Frame(anchor));
        Require(jump.State == LiveState.WaitingForStart && jump.Feedback.Count == 0 && coach.BufferedSamples == 0);
        bool confirm = random.Next(2) == 0;
        var forward = Frame(anchor + 1);
        var reset = coach.Add(session, confirm ? forward : forward with { SpeedMetresPerSecond = speed + 2 });
        Require(reset.State == (confirm ? LiveState.Coaching : LiveState.ContinuityLost));
        Require(reset.Feedback.Count == 0 && reset.PublicationDiagnostics.Count == (confirm ? 1 : 0));
        Drive(anchor + 2, first + 34);
        if (confirm) Require(published.SequenceEqual(["R01", "R03", "R01"]) && suppressed == 1);
        else Require(published.SequenceEqual(["R01", "R03"]) && suppressed == 2);
    }

    private static void Require(bool condition,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? detail = null)
    {
        if (!condition) throw new Exception($"Assertion failed: {detail}");
    }
}
