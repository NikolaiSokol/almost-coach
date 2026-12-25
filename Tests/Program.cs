using AlmostCoach;

var layout = new Layout("Test Circuit", "Grand Prix");
var tests = new (string Name, Action Run)[]
{
    ("Identical starts", () => CheckDelta(300, MatchKind.OnTarget, 0)),
    ("Earlier start", () => CheckDelta(295, MatchKind.Early, -5)),
    ("Later start", () => CheckDelta(310, MatchKind.Late, 10)),
    ("Near-identical start", () => CheckDelta(302, MatchKind.OnTarget, 2)),
    ("Sustained light brake is accepted and brief brake is recorded as rejected", () =>
    {
        var result = BrakingDetector.Detect(Trace(0, (200, 220, .049), (300, 330, .07), (400, 402, .7)));
        Near(.07, result.Accepted.Single().PeakBrake);
        var rejected = result.Rejected.Single();
        Equal(RejectionReason.BelowMinimumDuration, rejected.Reason);
        Near(.7, rejected.Event.PeakBrake);
        Near(.399 + .001 * .05 / .7, rejected.Event.StartFraction);
        Near(.401 + .001 * (.7 - .02) / .7, rejected.Event.EndFraction);
    }),
    ("Brief interruption is merged", () =>
        Equal(1, BrakingDetector.Detect(Trace(0, (200, 220, .6), (225, 240, .7))).Accepted.Count)),
    ("Sustained release separates applications", () =>
        Equal(2, BrakingDetector.Detect(Trace(0, (200, 220, .6), (232, 250, .7))).Accepted.Count)),
    ("Raw pedal absence supports both directional states", () =>
    {
        var result = Compare(Trace(0, (100, 120, .5), (300, 320, .5)),
            Trace(0, (100, 120, .5), (600, 620, .5)));
        Equal(MatchKind.OnTarget, result.Matches[0].Kind);
        Equal(MatchKind.DriverDidNotBrake, result.Matches[1].Kind);
        Equal(MatchKind.ReferenceDidNotBrake, result.Matches[2].Kind);
    }),
    ("Rejected application prevents absence feedback", () =>
    {
        var result = Compare(Trace(0, (300, 325, .5)), Trace(0, (305, 307, .5)));
        Equal(1, result.Driver.Rejected.Count);
        Equal(MatchKind.Ambiguous, result.Matches.Single().Kind);
        Equal(ComparisonEvidence.PedalInputObserved, result.Matches.Single().Evidence);
    }),
    ("Sub-onset pedal input across the seam prevents absence feedback", () =>
    {
        var result = Compare(Trace(0, (990, 15, .5)), Trace(20, (10, 12, .01)));
        Equal(MatchKind.Ambiguous, result.Matches.Single().Kind);
        Equal(ComparisonEvidence.PedalInputObserved, result.Matches.Single().Evidence);
    }),
    ("Sparse coverage prevents absence feedback", () =>
    {
        var reference = Trace(0, (300, 325, .5));
        var driver = Trace(0);
        var result = BrakingComparer.Compare(reference, layout, driver, layout, 5807);
        Equal(MatchKind.Ambiguous, result.Matches.Single().Kind);
        Equal(ComparisonEvidence.InsufficientCoverage, result.Matches.Single().Evidence);
    }),
    ("Brake inside the event span prevents absence feedback beyond the onset window", () =>
    {
        var result = Compare(Trace(0, (300, 500, .5)), Trace(0, (450, 455, .03)));
        Equal(MatchKind.Ambiguous, result.Matches.Single().Kind);
        Equal(ComparisonEvidence.PedalInputObserved, result.Matches.Single().Evidence);
    }),
    ("Ambiguity is reciprocal", () =>
    {
        var result = Compare(Trace(0, (100, 120, .5), (160, 180, .5)), Trace(0, (130, 150, .5)));
        Equal(3, result.Matches.Count);
        foreach (var match in result.Matches)
            Equal(MatchKind.Ambiguous, match.Kind);
        Equal(2, result.Matches[2].Candidates.Count);
    }),
    ("Multiple driver candidates stay ambiguous", () =>
    {
        var result = Compare(Trace(0, (130, 150, .5)), Trace(0, (100, 120, .5), (160, 180, .5)));
        Equal(2, result.Matches[0].Candidates.Count);
        foreach (var match in result.Matches)
            Equal(MatchKind.Ambiguous, match.Kind);
    }),
    ("Event spans lap boundary and rotated export", () =>
    {
        foreach (int rotation in new[] { 0, 15, 500, 995 })
        {
            var events = BrakingDetector.Detect(Trace(rotation, (985, 20, .5))).Accepted;
            Equal(1, events.Count);
            Near(.9841, events[0].StartFraction);
            Near(.01996, events[0].EndFraction);
        }
    }),
    ("Brief release merges across export seam", () =>
    {
        var events = BrakingDetector.Detect(Trace(0, (980, 998, .5), (3, 25, .6))).Accepted;
        Equal(1, events.Count);
        Near(.9791, events[0].StartFraction);
        Near(.0249666666667, events[0].EndFraction);
    }),
    ("Signed difference wraps across start/finish", () =>
    {
        var match = Compare(Trace(0, (995, 15, .5)), Trace(0, (5, 25, .5))).Matches.Single();
        Equal(MatchKind.Late, match.Kind);
        Near(10, match.DeltaMetres!.Value);
    }),
    ("Duplicate boundary row does not duplicate an event", () =>
    {
        var lap = Trace(0, (995, 15, .5));
        var samples = lap.Samples.Append(lap.Samples[0]).ToArray();
        Equal(BrakingDetector.Detect(lap).Accepted.Single(), BrakingDetector.Detect(lap with { Samples = samples }).Accepted.Single());
    }),
    ("Incomplete lap is rejected", () => Throws<InvalidDataException>(() =>
        BrakingDetector.Detect(new Lap([new(0, 0), new(.001, 0)], 1d / 60)))),
    ("Reversed position is rejected", () => Throws<InvalidDataException>(() =>
        BrakingDetector.Detect(new Lap([new(.002, 0), new(.001, 0)], 1d / 60)))),
    ("Invalid CSV data", () =>
    {
        foreach (string content in new[] { "Speed,Brake\n1,.2", "LapDistPct,Brake\n0,NaN\n.001,0",
            "LapDistPct,Brake\n0,\n.001,0", "LapDistPct,Brake\n0,1.2\n.001,0",
            "LapDistPct,Brake\n0\n.001,0", "LapDistPct,Brake\n0,\"unterminated",
            "LapDistPct,Brake,Brake\n0,.2,.3\n.001,0,0" })
            WithFile("malformed.csv", content, path => Throws<InvalidDataException>(() => Garage61.Read(path)));
    }),
    ("Conflicting optional CSV channels cannot supply a fabricated trace", () =>
        WithFile("channels.csv", "LapDistPct,Brake,Throttle,THROTTLE,Speed\n0,.2,1,0,30\n.001,.3,.9,0,29",
            path =>
            {
                var lap = Garage61.Read(path).Telemetry;
                Equal<double?>(null, lap.Samples[0].Throttle);
                Near(30, lap.Samples[0].SpeedMps!.Value);
                Near(.3, lap.Samples[1].Brake);
            })),
    ("Metadata-free CSV and numerical spill", () =>
        WithFile("lap.csv", "Note,Brake,LapDistPct\n\"has, comma\",-3e-9,0\nend,1.00000001,.001",
            path =>
            {
                var lap = Garage61.Read(path);
                Equal<FilenameClaim?>(null, lap.Claim);
                Near(0, lap.Telemetry.Samples[0].Brake);
                Near(1, lap.Telemetry.Samples[1].Brake);
            })),
    ("Track configuration mismatch", () => Throws<ArgumentException>(() =>
        BrakingComparer.Compare(Trace(0), layout, Trace(0), layout with { Configuration = "Moto" }, 1000))),
    ("Unestablished layout and invalid scale", () =>
    {
        Throws<ArgumentException>(() => BrakingComparer.Compare(Trace(0), layout with { Track = "" },
            Trace(0), layout, 1000));
        Throws<ArgumentOutOfRangeException>(() => BrakingComparer.Compare(Trace(0), layout, Trace(0), layout, double.NaN));
    }),
    ("Different cars on same configuration", () =>
    {
        const string suffix = " - Test Circuit (Grand Prix) - 01.23.456 - 01AAAAAAAAAAAAAAAAAAAAAAAA.csv";
        var trace = Trace(0, (200, 220, .5));
        string content = "LapDistPct,Brake\n" + string.Join('\n', trace.Samples.Select(s =>
            FormattableString.Invariant($"{s.LapFraction},{s.Brake}")));
        WithFile("Garage 61 - Driver A - Car A" + suffix, content, first =>
            WithFile("Garage 61 - Driver B - Car B" + suffix, content, second =>
            {
                var a = Garage61.Read(first);
                var b = Garage61.Read(second);
                Equal("Car A", a.Claim?.Car);
                Equal("Car B", b.Claim?.Car);
                Equal("Driver A", a.Claim?.Driver);
                Near(83.456, a.Claim!.LapTime.TotalSeconds);
                Equal("Grand Prix", b.Claim?.Configuration);
                Equal(true, a.Claim.AgreesWith(layout));
                Equal(false, b.Claim!.AgreesWith(layout with { Configuration = "Moto" }));
                Equal(MatchKind.OnTarget, Compare(a.Telemetry, b.Telemetry).Matches.Single().Kind);
            }));
    })
};

tests = [.. tests, .. StreamingTests.Cases, .. LiveTests.Cases, .. DesktopTests.Cases, .. GarageTests.Cases,
    .. CornerTests.Cases, .. RecordingTests.Cases, .. MeasurementRegressionTests.Cases, .. EngineStressTests.Cases];
int failures = 0;
foreach (var (name, run) in tests)
{
    try
    {
        run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception error)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {name}: {error.Message}");
    }
}
Console.WriteLine($"{tests.Length - failures}/{tests.Length} tests passed.");
return failures == 0 ? 0 : 1;

Comparison Compare(Lap reference, Lap driver) =>
    BrakingComparer.Compare(reference, layout, driver, layout, 1000);

void CheckDelta(int driverStart, MatchKind expected, double delta)
{
    var match = Compare(Trace(0, (300, 325, .5)), Trace(0, (driverStart, driverStart + 25, .5))).Matches.Single();
    Equal(expected, match.Kind);
    Near(delta, match.DeltaMetres!.Value);
}

static Lap Trace(int rotation, params (int Start, int End, double Pedal)[] ranges)
{
    var samples = new Sample[1000];
    for (int i = 0; i < samples.Length; i++)
    {
        int position = (i + rotation) % samples.Length;
        var range = ranges.FirstOrDefault(r => r.Start < r.End
            ? position >= r.Start && position < r.End
            : position >= r.Start || position < r.End);
        samples[i] = new Sample(position / 1000d, range.Pedal);
    }
    return new Lap(samples, 1d / 60);
}

static void WithFile(string name, string content, Action<string> use)
{
    var folder = Directory.CreateTempSubdirectory("almost-coach-tests-");
    try
    {
        string path = Path.Combine(folder.FullName, name);
        File.WriteAllText(path, content);
        use(path);
    }
    finally
    {
        folder.Delete(recursive: true);
    }
}

static void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"Expected {expected}, got {actual}.");
}

static void Near(double expected, double actual)
{
    if (!double.IsFinite(actual) || Math.Abs(expected - actual) > 1e-8)
        throw new Exception($"Expected {expected}, got {actual}.");
}
