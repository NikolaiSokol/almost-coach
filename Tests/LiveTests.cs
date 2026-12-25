using System.IO.MemoryMappedFiles;
using System.Text;
using AlmostCoach;
using AlmostCoach.Iracing;

internal static class LiveTests
{
    internal static (string Name, Action Run)[] Cases =>
    [
        ("Live zone retains both reference peaks and the released interval", () => Zone(true)),
        ("Live zone waits for a driver reapplication and publishes only once", () => Zone(false)),
        ("Live zone leaves strong or distant applications ambiguous", SeparateZones),
        ("SDK mapping reads scalar telemetry and current session metadata", Mapping),
        ("SDK identifies the documented Monza Grand Prix layout when its label is blank", MonzaLayout),
        ("SDK reader drains the ring in order and rejects invalid descriptors", Ring),
        ("Windows source waits, connects, disconnects, and reconnects to a simulated map", SourceLifecycle),
        ("Duplicate ticks are ignored and skipped ticks interrupt continuity", Continuity),
        ("Actual variable SDK time controls minimum duration and feedback latency", VariableTiming),
        ("Brake trace uses measured SDK time independently of the reference rate", LiveTrace),
        ("Disconnect, pit entry and reconnect clear pending comparisons", Reconnection),
        ("SDK session changes require a new continuous observation", SessionChange),
        ("A new SDK session after a gap can publish a previously measured zone", SessionChangeAfterGap),
        ("Replay and invalid SDK metadata cannot rearm a live zone", IgnoreUntrustedSession),
        ("A read interruption drops partial measurements and retains duplicate protection", ReadInterruption),
        ("Partial initial laps and consecutive laps each publish once", Consecutive),
        ("Live reuses a snapshot of the reference and rescales when track length changes", ReferenceSnapshot),
        ("Changing the SDK length invalidates cached brake grouping", GroupingScale),
        ("Quiet frames and lap boundaries avoid rebuilding reference data", AllocationGuard),
        ("Out-lap coaching starts after pit exit and withholds feedback for unseen zones", OutLap),
        ("Crash recovery discards interrupted braking and resumes during the same lap", CrashRecovery),
        ("Active Reset publishes each repeated zone once and drops pending braking", ActiveReset),
        ("Active Reset distinguishes long returns from lap crossings", LongReset),
        ("Short practice run-up still requires full window coverage", ShortReset),
        ("Confirmed save point survives a later SDK gap without bridging the gap", ResetAfterGap),
        ("Unconfirmed practice jumps keep duplicate protection", RejectedReset),
        ("Unknown SDK identifiers cannot impersonate a solo practice reset", UnknownPractice),
        ("The inclusive 100 m Active Reset boundary still requires confirmation", ResetDistanceBoundary),
        ("A tick-rate change interrupts measurement without starting a new run", RateChange),
        ("Live position and clock checks accept exactly the documented maximum step", ExactStep),
        ("The 5 cm crawl limit includes its endpoint without admitting more", ExactRetreat),
        ("A sample at 100% followed by zero measures the finish only once", ExactFinish),
        ("A stored finish uses the interpolated time and physical lap despite counter skew", InterpolatedFinish),
        ("Only live garage entry starts a new run when the lap number repeats", GarageRestart),
        ("Lap counter can advance around the start/finish tick", LapCounter),
        ("Incompatible or unknown layouts block live coaching", LayoutMismatch),
        ("Boundary brake remains with the old lap through release and merging", Boundary),
        ("Live seam cannot fabricate absence coverage", NoSyntheticSeam),
        ("An interrupted boundary application never emits stale feedback", InterruptedBoundary),
        ("Live buffer is bounded and reset clears it", Bounded),
        ("An idle connected SDK resumes on a fresh tick without replaying the last frame", IdleConnection),
        ("Live continuity records repeated SDK time and the detector distance baseline", DiagnosticContext),
        ("An isolated repeated timestamp preserves pending braking on the measured clock", IsolatedTimestamp),
        ("Unconfirmed repeated timestamps and interruptions discard pending braking", UnconfirmedTimestamp),
        ("Bounded crawl settling preserves the braking onset and publishes once", CrawlSettling),
        ("Backward progress beyond the crawl envelope still interrupts", CrawlLimits),
    ];

    private static readonly Layout Track = new("Suzuka International Racing Course", "Grand Prix");
    private static readonly LiveSession Session = new(Track, 5807, 5807, "A different car", 123, 456);

    private static void Mapping()
    {
        using var fixture = new Fixture();
        var reader = new SdkReader(fixture.View);
        Require(!reader.IsConnected && reader.Read() is null);
        fixture.View.Write(4, 1);
        fixture.WriteRow(0, 100, 92.123);
        var packet = reader.Read()!;
        Require(packet.Session.Layout == Track && packet.Session.OfficialLengthMetres == 5807);
        Require(packet.Session.TrackLengthMetres == 5810 && packet.Session.Car == "Aston Martin Vantage GT3 EVO");
        Require(packet.Session.SessionId == 123 && packet.Session.SubSessionId == 456);
        Require(packet.Snapshot.EnterExitReset is null && packet.Snapshot.DisplayUnits is null);
        var frame = packet.Frame;
        Require(frame.Tick == 100 && frame.TickRate == 60 && frame.SessionTime == 92.123);
        Require(frame.Lap == 5 && frame.SessionNumber == 2 && frame.SpeedMetresPerSecond == 62.5);
        Require(frame.Pedals.Brake == .25 && frame.Pedals.LapFraction == .5);
        Require(frame.Pedals.Throttle is null);
        Require(packet.Snapshot.LapDistanceMetres == 2905 && packet.Snapshot.RawLapFraction == .5 &&
            packet.Snapshot.RingSlot == 0 && packet.Snapshot.SessionRevision == 1 && packet.Snapshot.UnstableReads == 0);
        Require(frame.IsOnTrack && !frame.OnPitRoad && !frame.InGarage && !frame.IsReplay && frame.SessionState == 4);
        Require(reader.Read() is null);
        fixture.View.Write(24, 14);
        fixture.WriteRow(1, 101, 92.14);
        Require(reader.Read()!.Snapshot.EnterExitReset == 7);
        fixture.View.Write(24, 15);
        fixture.WriteRow(2, 102, 92.16);
        Require(reader.Read()!.Frame.Pedals.Throttle == .75);
        fixture.View.Write(24, 16);
        fixture.WriteRow(0, 103, 92.18);
        Require(reader.Read()!.Frame.Pedals.SteeringRadians == -.5);
        fixture.View.Write(24, 17);
        fixture.WriteRow(1, 104, 92.20);
        Require(reader.Read()!.Snapshot.DisplayUnits == 0);
        fixture.WriteRow(2, 105, 92.22);
        fixture.View.Write(6000 + 2 * 64 + 56, 1);
        Require(reader.Read()!.Snapshot.DisplayUnits == 1);
        fixture.View.Write(4, 0);
        Require(reader.Read() is null);
    }

    private static void Ring()
    {
        using var fixture = new Fixture();
        fixture.View.Write(4, 1);
        var reader = new SdkReader(fixture.View);
        fixture.WriteRow(0, int.MaxValue, 92);
        Require(reader.Read()!.Frame.Tick == int.MaxValue);
        fixture.WriteRow(2, int.MinValue + 1, 92.04);
        fixture.WriteRow(1, int.MinValue, 92.02);
        Require(reader.Read()!.Frame.Tick == int.MinValue);
        Require(reader.Read()!.Frame.Tick == int.MinValue + 1);
        fixture.View.Write(12, 2);
        fixture.WriteMetadata("Moto");
        fixture.WriteRow(0, int.MinValue + 2, 92.06);
        Require(reader.Read()!.Session.Layout.Configuration == "Moto");
        fixture.View.Write(112, 5); // Brake must be a float.
        Expect<InvalidDataException>(() => new SdkReader(fixture.View).Read());
    }

    private static void MonzaLayout()
    {
        using var fixture = new Fixture();
        fixture.View.Write(4, 1);
        var reader = new SdkReader(fixture.View);
        var expected = new Layout("Autodromo Nazionale Monza", "Grand Prix");

        LiveSession Read(int tick, string track, string sdkName, string config)
        {
            fixture.WriteMetadata(config, track, sdkName);
            fixture.View.Write(12, tick);
            fixture.WriteRow(0, tick, 92 + tick / 60d);
            return reader.Read()!.Session;
        }

        Require(LiveCoaching.IsCompatible(expected, Read(100, expected.Track, "monza full", "\"\"")));
        Require(!LiveCoaching.IsCompatible(expected, Read(101, expected.Track, "monza junior", "\"\"")));
        Require(!LiveCoaching.IsCompatible(expected, Read(102, expected.Track, "monza full", "Junior")));
        Require(!Read(103, Track.Track, "monza full", "\"\"").Layout.IsComplete);
    }

    private static void SourceLifecycle()
    {
        if (OperatingSystem.IsWindows())
            WindowsConnection().GetAwaiter().GetResult();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task WindowsConnection()
    {
        string name = $@"Local\AlmostCoach-Test-{Guid.NewGuid():N}";
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await using var updates = new LiveSdkSource(name).ReadAsync(cancel.Token).GetAsyncEnumerator();
        Require(await updates.MoveNextAsync() && updates.Current.Packet is null);
        using var fixture = new Fixture(name);
        fixture.View.Write(4, 1);
        fixture.WriteRow(0, 100, 92);
        Require(await updates.MoveNextAsync() && updates.Current.Packet?.Frame.Tick == 100);
        fixture.View.Write(4, 0);
        Require(await updates.MoveNextAsync() && updates.Current.Packet is null &&
            updates.Current.Status!.Contains("reconnection"));
        fixture.WriteRow(0, 5, 0);
        fixture.View.Write(4, 1);
        Require(await updates.MoveNextAsync() && updates.Current.Packet?.Frame.Tick == 5);
    }

    private static void IdleConnection()
    {
        if (OperatingSystem.IsWindows())
            WindowsIdleConnection().GetAwaiter().GetResult();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task WindowsIdleConnection()
    {
        string name = $@"Local\AlmostCoach-Idle-{Guid.NewGuid():N}";
        using var fixture = new Fixture(name);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await using var updates = new LiveSdkSource(name, TimeSpan.FromMilliseconds(50))
            .ReadAsync(cancel.Token).GetAsyncEnumerator();
        Require(await updates.MoveNextAsync() && updates.Current.Kind == SdkUpdateKind.Waiting);
        fixture.View.Write(4, 1);
        fixture.WriteRow(0, 100, 92);
        Require(await updates.MoveNextAsync() && updates.Current.Kind == SdkUpdateKind.Connected);
        Require(await updates.MoveNextAsync() && updates.Current.Kind == SdkUpdateKind.Stalled &&
            updates.Current.Packet is null && fixture.View.ReadInt32(4) == 1);
        fixture.WriteRow(1, 101, 92.02);
        Require(await updates.MoveNextAsync() && updates.Current.Kind == SdkUpdateKind.Resumed &&
            updates.Current.Packet?.Frame.Tick == 101);
        fixture.View.Write(0, 3);
        Require(await updates.MoveNextAsync() && updates.Current.Kind == SdkUpdateKind.ReadError);
        fixture.View.Write(0, 2);
        fixture.WriteRow(2, 102, 92.04);
        Require(await updates.MoveNextAsync() && updates.Current.Kind == SdkUpdateKind.Resumed &&
            updates.Current.Packet?.Frame.Tick == 102);
        fixture.View.Write(4, 0);
        Require(await updates.MoveNextAsync() && updates.Current.Kind == SdkUpdateKind.Disconnected);
    }

    private static void DiagnosticContext()
    {
        var drive = new Drive(BrakeAt(300, 330));
        drive.Sweep(990, 1310, BrakeAt(300, 330));
        var repeated = drive.Last with { Tick = drive.Last.Tick + 1 };
        var invalid = drive.Coach.Add(drive.Session, repeated);
        Require(invalid.State == LiveState.ContinuityLost && invalid.Feedback.Count == 0);
        Require(invalid.Continuity is { Check: "SessionTime" } issue &&
            issue.Previous == drive.Last && issue.Current == repeated);

        drive = new Drive(BrakeAt(300, 330));
        drive.Sweep(990, 1400, _ => 0);
        var one = drive.Last with
        {
            Tick = drive.Last.Tick + 1,
            SessionTime = drive.Last.SessionTime + 1d / 60,
            Pedals = new Sample(.3999993, 0)
        };
        Require(drive.Coach.Add(drive.Session, one).State == LiveState.Coaching);
        var two = one with { Tick = one.Tick + 1, SessionTime = one.SessionTime + 1d / 60,
            Pedals = new Sample(.3999986, 0) };
        var detector = drive.Coach.Add(drive.Session, two);
        Require(detector.State == LiveState.ContinuityLost && detector.Feedback.Count == 0);
        Require(detector.Continuity is { Check: "Detector", ExpectedLap: 1, PositionWrapped: false } details &&
            details.Previous == one && details.Current == two &&
            details.DetectorDetail!.Contains("previous accepted=0.4"));
    }

    private static void Continuity()
    {
        var drive = new Drive(BrakeAt(300, 330));
        var last = drive.Sweep(990, 1340, BrakeAt(300, 330));
        Require(last.State == LiveState.Coaching);
        int buffered = drive.Coach.BufferedSamples;
        Require(drive.Coach.Add(drive.Session, drive.Last).Feedback.Count == 0);
        Require(drive.Coach.BufferedSamples == buffered);
        drive.Tick++;
        Require(drive.Step(1341, 0).State == LiveState.ContinuityLost);
        Require(drive.Coach.BufferedSamples == 0);
        var resumed = drive.Step(1342, 0);
        Require(resumed.State == LiveState.Coaching && resumed.Feedback.Count == 0);
        var invalid = drive.Last with { Tick = drive.Last.Tick + 1, Pedals = new Sample(.344, double.NaN) };
        Require(drive.Coach.Add(drive.Session, invalid).State == LiveState.ContinuityLost);
    }

    private static void IsolatedTimestamp()
    {
        var drive = new Drive(BrakeAt(300, 330));
        drive.Sweep(990, 1310, BrakeAt(300, 330));
        int samples = drive.Coach.BufferedSamples;
        var held = drive.Step(1311, .5, dt: 0);
        double time = drive.Last.SessionTime;
        int tick = drive.Last.Tick;
        Require(held.State == LiveState.Coaching && held.Feedback.Count == 0 && held.Adjustment is null);
        Require(drive.Coach.BufferedSamples == samples);
        Require(drive.Coach.Add(drive.Session, drive.Last).Feedback.Count == 0);
        var anchor = drive.Step(1312, .5);
        Require(anchor.Adjustment is { Check: "SessionTimeSeconds" } repair && repair.Tick == tick &&
            repair.Reported == time && Math.Abs(repair.Applied - (time + 1d / 120)) < 1e-10);
        Require(drive.Coach.BufferedSamples == samples + 2);
        drive.Sweep(1313, 1450, BrakeAt(300, 330));
        var result = drive.Feedback.Single();
        Require(result.Result.Kind == MatchKind.OnTarget && Math.Abs(result.Result.DeltaMetres!.Value) < 1e-9);
        Require(Math.Abs(result.SessionTime - (drive.FirstLapStartTime + result.Result.ElapsedSeconds)) < 1e-9);
    }

    private static void UnconfirmedTimestamp()
    {
        foreach (string interruption in new[] { "frozen", "reversed", "missing", "pedal", "pit", "session" })
        {
            var drive = new Drive(BrakeAt(300, 330));
            drive.Sweep(990, 1310, BrakeAt(300, 330));
            Require(drive.Step(1311, .5, dt: 0).State == LiveState.Coaching);
            var result = interruption switch
            {
                "frozen" => drive.Step(1312, .5, dt: 0),
                "reversed" => drive.Step(1312, .5, dt: -.001),
                "missing" => Skip(),
                "pedal" => drive.Step(1312, 0),
                "pit" => drive.Step(1312, .5, pit: true),
                _ => ChangeSession(),
            };
            Require(result.State != LiveState.Coaching && result.Adjustment is null &&
                result.Feedback.Count == 0 && drive.Coach.BufferedSamples == 0);
            if (interruption == "missing")
                Require(result.Continuity?.Check == "TickSequence");

            LiveUpdate Skip()
            {
                drive.Tick++;
                return drive.Step(1312, .5);
            }

            LiveUpdate ChangeSession()
            {
                drive.SessionNumber++;
                return drive.Step(1312, .5);
            }
        }
    }

    private static void CrawlSettling()
    {
        var drive = new Drive(BrakeAt(390, 430));
        drive.Sweep(990, 1399, BrakeAt(390, 430));
        drive.Step(1400, .5, speed: .4);
        var baseline = drive.Last;
        var first = CrawlFrame(baseline, .39999);
        var adjusted = drive.Coach.Add(drive.Session, first);
        Require(adjusted.State == LiveState.Coaching &&
            adjusted.Adjustment is { Check: "LapFraction", Applied: .4 });
        var second = CrawlFrame(first, .39996);
        Require(drive.Coach.Add(drive.Session, second).State == LiveState.Coaching);
        drive.Tick += 2;
        drive.Step(1401, .5, dt: 3d / 60);
        drive.Sweep(1402, 1540, BrakeAt(390, 430));
        var result = drive.Feedback.Single();
        Require(result.Result.Kind == MatchKind.OnTarget && Math.Abs(result.Result.DeltaMetres!.Value) < 1e-9);
    }

    private static void CrawlLimits()
    {
        foreach (string violation in new[] { "total retreat", "new pedal crossing", "pedal at recovery", "moving" })
        {
            var drive = new Drive(BrakeAt(390, 430));
            drive.Sweep(990, 1399, _ => 0);
            drive.Step(1400, 0, speed: .4);
            var first = CrawlFrame(drive.Last, .39997);
            Require(drive.Coach.Add(drive.Session, first).State == LiveState.Coaching);
            var reject = violation switch
            {
                "total retreat" => CrawlFrame(first, .39994),
                "new pedal crossing" => CrawlFrame(first, .39997) with { Pedals = new Sample(.39997, .5) },
                "pedal at recovery" => CrawlFrame(first, .401) with { Pedals = new Sample(.401, .5) },
                _ => CrawlFrame(first, .39997) with { SpeedMetresPerSecond = 10 },
            };
            var result = drive.Coach.Add(drive.Session, reject);
            Require(result.State == LiveState.ContinuityLost && result.Continuity?.Check == "PositionStep");
        }
    }

    private static LiveFrame CrawlFrame(LiveFrame previous, double position) => previous with
    {
        Tick = previous.Tick + 1,
        SessionTime = previous.SessionTime + 1d / 60,
        Pedals = previous.Pedals with { LapFraction = position },
    };

    private static void LiveTrace()
    {
        var brake = BrakeAt(300, 330);
        var drive = new Drive(brake);
        drive.Sweep(200, 450, brake, dt: .025);
        var pair = drive.Feedback.Single().Result.Trace!;
        Require(Math.Abs(pair.Driver[2].Seconds - pair.Driver[1].Seconds - .025) < 1e-9);
        Require(Math.Abs(pair.Driver[^1].Seconds - 1.5 * pair.Reference[^1].Seconds) < 1e-9);
    }

    private static void VariableTiming()
    {
        var slow = new Drive(BrakeAt(600, 625));
        slow.Sweep(990, 1400, BrakeAt(300, 306), .025);
        var feedback = slow.Feedback.Single(item => item.Result.Kind == MatchKind.ReferenceDidNotBrake);
        Require(feedback.Result.TimeSinceOnsetSeconds > .25 && feedback.Result.TimeSinceOnsetSeconds < .30);
        Require(Math.Abs(feedback.SessionTime - (slow.FirstLapStartTime + feedback.Result.ElapsedSeconds)) < 1e-8);

        var fast = new Drive(BrakeAt(600, 625));
        fast.Sweep(990, 1400, BrakeAt(300, 306), .010);
        Require(fast.Feedback.Count == 0);
    }

    private static void Reconnection()
    {
        var drive = new Drive(BrakeAt(300, 330));
        drive.Sweep(990, 1310, BrakeAt(300, 400));
        Require(drive.Coach.Disconnect().State == LiveState.Waiting && drive.Coach.BufferedSamples == 0);
        Require(drive.Step(1311, .5).State == LiveState.WaitingForStart);
        var pit = drive.Last with { Tick = drive.Last.Tick + 1, OnPitRoad = true };
        Require(drive.Coach.Add(drive.Session, pit).State == LiveState.OffTrack);
        drive.Tick++;
        drive.Sweep(1320, 1440, BrakeAt(300, 400));
        Require(drive.Feedback.Count == 0);
        drive.Sweep(1441, 2500, BrakeAt(300, 330));
        Require(drive.Feedback.Count(item => item.Lap == 2 && item.Result.Kind == MatchKind.OnTarget) == 1);
    }

    private static void SessionChange()
    {
        var drive = new Drive(BrakeAt(300, 330));
        drive.Sweep(990, 1310, BrakeAt(300, 330));
        drive.SessionNumber = 1;
        Require(drive.Step(1311, .5).State == LiveState.WaitingForStart && drive.Coach.BufferedSamples == 0);
        drive.Sweep(1312, 1500, BrakeAt(300, 330));
        Require(drive.Feedback.Count == 0);
        drive.Session = Session with { SubSessionId = 987 };
        Require(drive.Step(1501, 0).State == LiveState.WaitingForStart);
    }

    private static void SessionChangeAfterGap()
    {
        var brake = BrakeAt(300, 330);
        var drive = new Drive(brake);
        drive.Sweep(1200, 1450, brake);
        Require(drive.Feedback.Count == 1);
        Require(drive.Step(1440, 0).State == LiveState.ContinuityLost);
        drive.SessionNumber++;
        drive.Sweep(1200, 1450, brake);
        Require(drive.Feedback.Count == 2);
    }

    private static void ReadInterruption()
    {
        double Brake(int i) => BrakeAt(300, 330)(i) + BrakeAt(600, 630)(i);
        var drive = new Drive(Brake);
        drive.Sweep(1200, 1615, Brake);
        Require(drive.Feedback.Count == 1);
        drive.Coach.Interrupt();
        Require(drive.Coach.BufferedSamples == 0);
        drive.Sweep(1616, 1750, Brake);
        Require(drive.Feedback.Count == 1);
        drive.Coach.Interrupt();
        drive.Sweep(1200, 1750, Brake);
        Require(drive.Feedback.Select(x => x.Result.ReferenceId).SequenceEqual(["R01", "R02"]));
    }

    private static void IgnoreUntrustedSession()
    {
        foreach (bool replay in new[] { true, false })
        {
            var brake = BrakeAt(300, 330);
            var drive = new Drive(brake);
            drive.Sweep(1200, 1450, brake);
            Require(drive.Feedback.Count == 1);
            var sample = drive.Last with { Tick = ++drive.Tick, IsReplay = replay,
                SessionNumber = replay ? 2 : -1 };
            Require(drive.Coach.Add(drive.Session, sample).State ==
                (replay ? LiveState.OffTrack : LiveState.ContinuityLost));
            drive.Sweep(1200, 1450, brake);
            Require(drive.Feedback.Count == 1);
        }
    }

    private static void Consecutive()
    {
        var drive = new Drive(BrakeAt(300, 330));
        drive.Sweep(200, 999, BrakeAt(300, 330));
        Require(drive.Feedback.Single().Lap == 0 && drive.Coach.BufferedSamples > 0);
        drive.Sweep(1000, 3390, BrakeAt(300, 330));
        var valid = drive.Feedback.Where(item => item.Result.Kind == MatchKind.OnTarget).ToArray();
        Require(valid.Select(item => item.Lap).SequenceEqual([0, 1, 2, 3]));
        Require(valid.Select(item => item.Result.ReferenceId).All(id => id == "R01"));
    }

    private static void ReferenceSnapshot()
    {
        var reference = Enumerable.Range(0, 1000)
            .Select(i => new Sample(i / 1000d, i is >= 300 and < 330 ? .5 : 0)).ToArray();
        var coach = new LiveCoaching(new Lap(reference, 1d / 60), Track);
        var results = new List<LiveFeedback>();
        void Sweep(int length)
        {
            var session = Session with { TrackLengthMetres = length };
            for (int i = 100; i <= 450; i++)
            {
                var sample = new Sample(i / 1000d, i is >= 310 and < 340 ? .5 : 0);
                var frame = new LiveFrame(i, 60, i / 60d, 0, 1, sample, 60, true, false, false, 4, false);
                results.AddRange(coach.Add(session, frame).Feedback);
            }
        }
        Sweep(1000);
        coach.Disconnect();
        // After construction, later driver segments must never reread caller-owned samples.
        for (int i = 300; i < 330; i++) reference[i] = reference[i] with { Brake = 0 };
        Sweep(1000);
        coach.Disconnect();
        Sweep(2000);
        Require(results.Count == 3 && results.All(f => f.Result is { Kind: MatchKind.Late, Pressure.ReferencePeak: .5 }));
        Require(results.Select(f => Math.Round(f.Result.DeltaMetres!.Value, 6)).SequenceEqual([10, 10, 20]));
    }

    private static void GroupingScale()
    {
        // The same release gap is about 10 m on the first layout scale and
        // 20 m on the second. Only the former qualifies as one reference zone.
        var drive = new Drive(i => i is >= 300 and < 330 ? .6 : i is >= 340 and < 350 ? .2 : 0);
        var pedal = BrakeAt(300, 330);
        drive.Sweep(100, 520, pedal);
        var first = drive.Feedback.Single().Result;
        Require(first.Kind == MatchKind.OnTarget && first.Trace!.Reference.Any(p => p.Brake == .2));
        drive.Session = drive.Session with { TrackLengthMetres = 2000 };
        drive.Sweep(100, 520, pedal);
        Require(drive.Feedback.Count == 4 && drive.Feedback.Skip(1).All(f => f.Result.Kind == MatchKind.Ambiguous));
        drive.Session = drive.Session with { TrackLengthMetres = 1000 };
        drive.Sweep(100, 520, pedal);
        Require(drive.Feedback.Count == 5 && drive.Feedback[^1].Result.Kind == MatchKind.OnTarget);
    }

    private static void AllocationGuard()
    {
        var pedal = BrakeAt(300, 330);
        var drive = new Drive(pedal);
        drive.Sweep(990, 2640, pedal);
        // The driver buffers have already grown to 1,024 slots. Measure a
        // straight without resizing, then the first tick of a new lap.
        long before = GC.GetAllocatedBytesForCurrentThread();
        drive.Sweep(2641, 2768, pedal);
        long straight = GC.GetAllocatedBytesForCurrentThread() - before;
        drive.Sweep(2769, 2999, pedal);
        before = GC.GetAllocatedBytesForCurrentThread();
        var finish = drive.Step(3000, 0);
        long crossing = GC.GetAllocatedBytesForCurrentThread() - before;
        Require(finish.CompletedLap?.Number == 2 && drive.Feedback.Count == 2);
        // Broad ceilings below one copied 1,000-row reference. Avoid a
        // machine-dependent stopwatch assertion or exact runtime byte counts.
        Require(straight < 64 * 1024 && crossing < 64 * 1024);
    }

    private static void OutLap()
    {
        double Reference(int i) => BrakeAt(100, 125)(i) + BrakeAt(400, 430)(i);
        var drive = new Drive(Reference, length: 5807);
        Require(drive.Step(359, 0, pit: true).State == LiveState.OffTrack);
        Require(drive.Step(360, 0).State == LiveState.WaitingForStart);
        Require(drive.Step(360, 0).State == LiveState.WaitingForStart);
        drive.Sweep(361, 999, Reference);
        var feedback = drive.Feedback.Single();
        Require(feedback.Lap == 0 && feedback.Result is { Kind: MatchKind.OnTarget, ReferenceId: "R02" });
        drive.Step(1000, 0);
        Require(drive.Feedback.Count == 1);
    }

    private static void GarageRestart()
    {
        var brake = BrakeAt(300, 330);
        foreach (bool replay in new[] { false, true })
        {
            var drive = new Drive(brake);
            drive.Sweep(1200, 1450, brake);
            Require(drive.Feedback.Count == 1);
            var garage = drive.Last with { Tick = ++drive.Tick, IsOnTrack = false, InGarage = true, IsReplay = replay };
            Require(drive.Coach.Add(drive.Session, garage).State == LiveState.OffTrack);
            drive.Sweep(1200, 1450, brake);
            Require(drive.Feedback.Count == (replay ? 1 : 2));
        }
    }

    private static Drive Practice()
    {
        var drive = new Drive(BrakeAt(300, 330));
        drive.Session = drive.Session with { SessionId = 0, SubSessionId = 0 };
        drive.Sweep(1100, 1450, BrakeAt(300, 330));
        Require(drive.Feedback.Count == 1);
        return drive;
    }

    private static void LongReset()
    {
        foreach (int finish in new[] { 1600, 1650, 1800 })
        {
            var drive = Practice();
            drive.Sweep(1451, finish, _ => 0);
            Require(drive.Step(1150, 0).State == LiveState.WaitingForStart);
            Require(drive.Step(1151, 0).PublicationDiagnostics.Single().Contains("Active Reset"));
            drive.Sweep(1152, 1450, BrakeAt(300, 330));
            Require(drive.Feedback.Count == 2);
        }
        var lap = Practice();
        lap.Sweep(1451, 1999, _ => 0);
        Require(lap.Step(2000, 0).Continuity == null);
        Require(lap.Step(2150, 0).State == LiveState.ContinuityLost);
    }

    private static void ActiveReset()
    {
        var drive = Practice();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            drive.Sweep(1451, 1460, _ => 1);
            var jump = drive.Step(1150, 0);
            Require(jump.State == LiveState.WaitingForStart && drive.Coach.BufferedSamples == 0);
            var forward = drive.Step(1151, 0);
            Require(forward.PublicationDiagnostics.Single().Contains("Active Reset"));
            drive.Sweep(1152, 1450, BrakeAt(300, 330));
            Require(drive.Feedback.Count == attempt + 2);
            Require(drive.Feedback.Last().Result.Pressure?.DriverPeak == .5);
        }
    }

    private static void ResetAfterGap()
    {
        var drive = Practice();
        drive.Step(1150, 0);
        drive.Step(1151, 0);
        drive.Tick += 7;
        Require(drive.Step(1152, 0).Continuity?.Check == "TickSequence");
        drive.Sweep(1153, 1450, BrakeAt(300, 330));
        Require(drive.Feedback.Count == 2);
        drive.Step(1150, 0);
        Require(drive.Step(1151, 0).PublicationDiagnostics.Count == 1);
        drive.Sweep(1152, 1450, BrakeAt(300, 330));
        Require(drive.Feedback.Count == 3);
    }

    private static void ShortReset()
    {
        var drive = Practice();
        drive.Step(1225, 0);
        Require(drive.Step(1226, 0).PublicationDiagnostics.Count == 1);
        drive.Sweep(1227, 1450, BrakeAt(300, 330));
        Require(drive.Feedback.Count == 1);
    }

    private static void RejectedReset()
    {
        foreach (string scenario in new[] { "speed", "stopped", "skipped", "unseen", "bounce" })
        {
            var drive = Practice();
            if (scenario == "skipped")
                drive.Tick++;
            var jump = drive.Step(scenario == "unseen" ? 1080 : 1150, 0,
                speed: scenario switch { "speed" => 40, "stopped" => 0, _ => 50 });
            if (scenario == "bounce")
                Require(drive.Step(1451, 0).State == LiveState.ContinuityLost);
            else
                Require(jump.State == LiveState.ContinuityLost);
            drive.Sweep(1151, 1450, BrakeAt(300, 330));
            Require(drive.Feedback.Count == 1);
        }
    }

    private static void UnknownPractice()
    {
        foreach (string identifiers in new[] { "", " SessionID: 0\n SubSessionID: unknown\n",
            " SessionID: 0\n SessionID: 99\n SubSessionID: 0\n" })
        {
            var session = SessionMetadata.Parse("WeekendInfo:\n TrackDisplayName: Suzuka International Racing Course\n" +
                " TrackConfigName: Grand Prix\n TrackLength: 1 km\n" + identifiers);
            var drive = new Drive(BrakeAt(300, 330)) { Session = session };
            drive.Sweep(1100, 1450, BrakeAt(300, 330));
            Require(drive.Feedback.Count == 1);
            Require(drive.Step(1150, 0).State == LiveState.ContinuityLost);
            drive.Sweep(1151, 1450, BrakeAt(300, 330));
            Require(drive.Feedback.Count == 1);
        }
    }

    private static void ResetDistanceBoundary()
    {
        var drive = Practice();
        drive.Sweep(1451, 1470, _ => 0);
        Require(drive.Step(1370, 0).State == LiveState.WaitingForStart);
        Require(drive.Step(1371, 0).PublicationDiagnostics.Single().Contains("Active Reset"));
        drive.Sweep(1372, 1470, _ => 0);
        Require(drive.Step(1371, 0).State == LiveState.ContinuityLost);
    }

    private static void RateChange()
    {
        var brake = BrakeAt(300, 330);
        var drive = new Drive(brake);
        drive.Sweep(1200, 1450, brake);
        Require(drive.Feedback.Count == 1);
        var changed = drive.Last with { Tick = ++drive.Tick, TickRate = 120 };
        Require(drive.Coach.Add(drive.Session, changed).State == LiveState.WaitingForStart);
        Require(drive.Coach.BufferedSamples == 0);
        drive.Sweep(1200, 1450, brake);
        Require(drive.Feedback.Count == 1);
        drive.SessionNumber++;
        drive.Sweep(1200, 1450, brake);
        Require(drive.Feedback.Count == 2);
    }

    private static void ExactStep()
    {
        var drive = new Drive(_ => 0);
        drive.Step(1203, 0);
        drive.Step(1204, 0);
        var previous = drive.Last;
        Require(drive.Step(1209, 0).State == LiveState.Coaching);
        Require(LiveCoaching.CanBridgeClockStep(previous.Pedals, drive.Last.Pedals, 1d / 60, 1d / 60));
        Require(drive.Step(1215, 0).Continuity?.Check == "PositionStep");
    }

    private static void ExactRetreat()
    {
        var drive = new Drive(_ => 0);
        drive.Step(1199, 0, speed: .4);
        drive.Step(1200, 0, speed: .4);
        var limit = CrawlFrame(drive.Last, .19995);
        Require(drive.Coach.Add(drive.Session, limit).Adjustment?.Check == "LapFraction");
        Require(drive.Coach.Add(drive.Session, CrawlFrame(limit, .199949)).State == LiveState.ContinuityLost);
    }

    private static void ExactFinish()
    {
        var drive = new Drive(_ => 0);
        drive.Sweep(990, 1999, _ => 0);
        var finish = CrawlFrame(drive.Last, 1);
        Require(drive.Coach.Add(drive.Session, finish).CompletedLap == null);
        var wrap = CrawlFrame(finish, 0) with { Lap = 2 };
        var lap = drive.Coach.Add(drive.Session, wrap).CompletedLap;
        Require(lap != null && Math.Abs(lap.Seconds - 1000d / 60) < 1e-9);
        Require(lap!.FinishSessionTime == finish.SessionTime);
        Require(lap.Number == 1);
    }

    private static void InterpolatedFinish()
    {
        foreach (int lag in new[] { -1, 1 })
        {
            var drive = new Drive(_ => 0);
            drive.Sweep(990, 1998, _ => 0);
            drive.Step(1999, 0, lap: lag < 0 ? 2 : 1);
            var before = drive.Last;
            var after = CrawlFrame(before, .001) with { Lap = lag < 0 ? 2 : 1 };
            var result = drive.Coach.Add(drive.Session, after);
            Require(result.CompletedLap is { Number: 1, FinishSessionTime: double time } &&
                Math.Abs(time - (before.SessionTime + after.SessionTime) / 2) < 1e-9);
        }
    }

    private static void CrashRecovery()
    {
        double Reference(int i) => BrakeAt(200, 230)(i) + BrakeAt(400, 440)(i) + BrakeAt(650, 680)(i);
        var drive = new Drive(Reference, length: 5807);
        drive.Sweep(1100, 1415, Reference);
        Require(drive.Feedback.Single().Result.ReferenceId == "R01");
        var spin = drive.Step(1412, .5);
        Require(spin.State == LiveState.ContinuityLost && spin.Continuity?.Check == "PositionStep");
        Require(spin.Feedback.Count == 0 && drive.Coach.BufferedSamples == 0);
        drive.Sweep(1413, 1499, Reference);
        Require(drive.Feedback.Count == 1);

        // Re-observe the first zone after another discontinuity. Its valid feedback is
        // already published for this lap. Keep the final zone safely ahead of the reset.
        Require(drive.Step(1100, 0).State == LiveState.ContinuityLost);
        drive.Sweep(1101, 1250, Reference);
        Require(drive.Step(1550, 0).State == LiveState.ContinuityLost);
        drive.Sweep(1551, 1700, Reference);
        var feedback = drive.Feedback.Where(item => item.Result.Kind != MatchKind.Ambiguous).ToArray();
        Require(feedback.All(item => item.Lap == 1));
        Require(feedback.Select(item => item.Result.ReferenceId).SequenceEqual(["R01", "R03"]));
        Require(feedback.All(item => item.Result.Kind == MatchKind.OnTarget));
    }

    private static void LapCounter()
    {
        foreach (int shift in new[] { -1, 1 })
        {
            var drive = new Drive(BrakeAt(300, 330));
            for (int i = 990; i <= 1440; i++)
            {
                double pedal = BrakeAt(300, 330)(i % 1000);
                drive.Step(i, pedal, lap: (i - shift) / 1000);
            }
            Require(drive.Feedback.Single(item => item.Result.Kind == MatchKind.OnTarget).Lap == 1);
        }
    }

    private static void LayoutMismatch()
    {
        var drive = new Drive(BrakeAt(300, 330));
        foreach (string config in new[] { "Moto", "" })
        {
            drive.Session = Session with { Layout = Track with { Configuration = config } };
            Require(drive.Step(990, 0).State == LiveState.Incompatible);
            Require(drive.Coach.BufferedSamples == 0);
        }
    }

    private static void Boundary()
    {
        double Driver(int i) => (i >= 970 || i < 10 || i is >= 15 and < 30) ? .55 : 0;
        var drive = new Drive(BrakeAt(970, 996), length: 5807);
        drive.Sweep(990, 1980, Driver);
        Require(!drive.Feedback.Any(item => item.Result.Kind == MatchKind.OnTarget));
        drive.Sweep(1981, 2034, Driver);
        Require(!drive.Feedback.Any(item => item.Result.Kind == MatchKind.OnTarget));
        drive.Sweep(2035, 2450, Driver);
        var paired = drive.Feedback.Single(item => item.Result.Kind == MatchKind.OnTarget);
        Require(paired.Lap == 1 && paired.Result.PositionMetres < 250 && paired.Result.TimeSinceOnsetSeconds > 1);
        Require(!drive.Feedback.Any(item => item.Lap == 2 && item.Result.DriverId is not null));
    }

    private static void NoSyntheticSeam()
    {
        var drive = new Drive(BrakeAt(975, 990));
        drive.Sweep(990, 1999, _ => 0);
        Require(drive.Feedback.Count == 0);
        drive.Step(2000, 0);
        var diagnostic = drive.Feedback.Single();
        Require(diagnostic.Lap == 1 && diagnostic.Result.Kind == MatchKind.Ambiguous &&
            diagnostic.Result.Evidence == ComparisonEvidence.InsufficientCoverage);
    }

    private static void InterruptedBoundary()
    {
        var drive = new Drive(BrakeAt(970, 996), length: 5807);
        drive.Sweep(990, 2006, i => i >= 970 || i < 30 ? .55 : 0);
        Require(drive.Coach.BufferedSamples > 1000);
        drive.Coach.Disconnect();
        drive.Sweep(2007, 2120, i => i < 30 ? .55 : 0);
        Require(drive.Feedback.Count == 0 && drive.Coach.BufferedSamples > 0);
    }

    private static void Bounded()
    {
        var drive = new Drive(BrakeAt(300, 330), limit: 32);
        drive.Sweep(990, 1031, BrakeAt(300, 330));
        Require(drive.Coach.BufferedSamples == 32);
        Require(drive.Step(1032, 0).State == LiveState.ContinuityLost);
        Require(drive.Coach.BufferedSamples == 0);
        Require(drive.Step(1033, 0).State == LiveState.WaitingForStart);
    }

    private static Func<int, double> BrakeAt(int start, int end) => i => i >= start && i < end ? .5 : 0;

    private sealed class Drive
    {
        public readonly LiveCoaching Coach;
        public readonly List<LiveFeedback> Feedback = [];
        public LiveSession Session;
        public int SessionNumber;
        public int Tick;
        public LiveFrame Last;
        public double FirstLapStartTime;
        private double time;

        internal Drive(Func<int, double> reference, double length = 1000, int limit = 60_000)
        {
            var samples = Enumerable.Range(0, 1000).Select(i => new Sample(i / 1000d, reference(i))).ToArray();
            Coach = new(new Lap(samples, 1d / 60), Track, limit);
            Session = LiveTests.Session with { TrackLengthMetres = length };
        }

        internal LiveUpdate Step(int position, double brake, double dt = 1d / 60, int? lap = null, bool pit = false,
            double speed = 50)
        {
            time += dt;
            if (position == 1000)
                FirstLapStartTime = time;
            Last = new LiveFrame(++Tick, 60, time, SessionNumber, lap ?? position / 1000,
                new Sample((position % 1000) / 1000d, brake), speed, true, pit, false, 4, false);
            var update = Coach.Add(Session, Last);
            Feedback.AddRange(update.Feedback);
            return update;
        }

        internal LiveUpdate Sweep(int first, int last, Func<int, double> brake, double dt = 1d / 60)
        {
            LiveUpdate? result = null;
            for (int i = first; i <= last; i++)
                result = Step(i, brake(i % 1000), dt);
            return result!;
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly MemoryMappedFile map;
        internal MemoryMappedViewAccessor View { get; }

        internal Fixture(string? mapName = null)
        {
            map = MemoryMappedFile.CreateNew(mapName, 8192);
            View = map.CreateViewAccessor();
            View.Write(0, 2);
            View.Write(8, 60);
            View.Write(12, 1);
            View.Write(20, 3000);
            View.Write(24, 13);
            View.Write(28, 112);
            View.Write(32, 3);
            View.Write(36, 64);
            (string Name, int Type, int Offset)[] fields =
            [
                ("Brake", 4, 0), ("LapDistPct", 4, 4), ("SessionTime", 5, 8), ("Speed", 4, 16),
                ("Lap", 2, 20), ("SessionNum", 2, 24), ("SessionState", 2, 28),
                ("IsOnTrack", 1, 32), ("IsOnTrackCar", 1, 33), ("OnPitRoad", 1, 34),
                ("IsInGarage", 1, 35), ("IsReplayPlaying", 1, 36), ("LapDist", 4, 40),
                ("EnterExitReset", 2, 44), ("Throttle", 4, 48), ("SteeringWheelAngle", 4, 52), ("DisplayUnits", 2, 56)
            ];
            for (int i = 0; i < fields.Length; i++)
            {
                var field = fields[i];
                int offset = 112 + i * 144;
                View.Write(offset, field.Type);
                View.Write(offset + 4, field.Offset);
                View.Write(offset + 8, 1);
                var name = Encoding.ASCII.GetBytes(field.Name);
                View.WriteArray(offset + 16, name, 0, name.Length);
            }
            WriteMetadata("Grand Prix");
        }

        internal void WriteMetadata(string config, string track = "Suzuka International Racing Course", string sdkName = "")
        {
            var yaml = Encoding.UTF8.GetBytes($"""
                WeekendInfo:
                 TrackDisplayName: "{track}"
                 TrackName: "{sdkName}"
                 TrackConfigName: {config}
                 TrackLength: 5.81 km
                 TrackLengthOfficial: 5.807 km
                 SessionID: 123
                 SubSessionID: 456
                DriverInfo:
                 DriverCarIdx: 3
                 Drivers:
                 - CarIdx: 0
                   CarScreenName: Other
                 - CarIdx: 3
                   CarScreenName: Aston Martin Vantage GT3 EVO
                """ + "\0");
            View.Write(16, yaml.Length);
            View.WriteArray(3000, yaml, 0, yaml.Length);
        }

        internal void WriteRow(int slot, int tick, double time)
        {
            int offset = 6000 + slot * 64;
            View.Write(offset, .25f);
            View.Write(offset + 4, .5f);
            View.Write(offset + 8, time);
            View.Write(offset + 16, 62.5f);
            View.Write(offset + 48, .75f);
            View.Write(offset + 52, -.5f);
            View.Write(offset + 20, 5);
            View.Write(offset + 24, 2);
            View.Write(offset + 28, 4);
            View.Write(offset + 32, (byte)1);
            View.Write(offset + 33, (byte)1);
            View.Write(offset + 40, 2905f);
            View.Write(offset + 44, 7);
            View.Write(48 + slot * 16 + 4, offset);
            View.Write(48 + slot * 16, tick);
        }

        public void Dispose()
        {
            View.Dispose();
            map.Dispose();
        }
    }

    private static FeedbackEvent[] ZoneReplay(bool referenceTap, double tapPeak, int tapStart)
    {
        double Brake(int i, bool withTap) => i is >= 300 and < 360 ? .6 :
            withTap && i >= tapStart && i < tapStart + 15 ? tapPeak : 0;
        var samples = Enumerable.Range(0, 2000).Select(i => new Sample(i / 2000d, Brake(i, referenceTap))).ToArray();
        var lap = new Lap(samples, 1d / 60);
        Require(BrakingDetector.Detect(lap).Accepted.Count == (referenceTap ? 2 : 1));
        var engine = new LiveCoaching(lap, Track);
        var session = Session with { TrackLengthMetres = 1000 };
        var result = new List<FeedbackEvent>();
        // Cover the final 205 m onset plus the full 120 m late-candidate window.
        for (int i = 0; i < 652; i++)
        {
            var update = engine.Add(session, new LiveFrame(i, 60, i / 60d, 1, 1,
                new Sample(i / 2000d, Brake(i, !referenceTap)), 30, true, false, false, 4, false));
            result.AddRange(update.Feedback.Select(f => f.Result));
            if (i < 460) Require(result.All(f => f.Trace == null));
        }
        return result.ToArray();
    }

    private static void Zone(bool referenceTap)
    {
        var result = ZoneReplay(referenceTap, .2, 380).Single();
        Require(result.Kind == MatchKind.OnTarget && result.ReferenceId == "R01");
        Require(result.Pressure == new BrakePressure(.6, .6));
        var points = referenceTap ? result.Trace!.Reference : result.Trace!.Driver;
        Require(points.Any(p => p.Seconds > 1 && p.Brake == 0));
        Require(points.Any(p => p.Seconds > 1.3 && p.Brake == .2));
    }

    private static void SeparateZones()
    {
        foreach (var events in new[] { ZoneReplay(false, .55, 380), ZoneReplay(true, .2, 410) })
            Require(events.Length == 3 && events.All(f => f.Kind == MatchKind.Ambiguous && f.Trace == null));
    }

    private static void Require(bool condition,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? detail = null)
    {
        if (!condition)
            throw new Exception($"Assertion failed: {detail}");
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }
}
