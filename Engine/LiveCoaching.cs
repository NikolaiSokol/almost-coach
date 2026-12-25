namespace AlmostCoach;

public sealed record LiveSession(Layout Layout, double TrackLengthMetres, double? OfficialLengthMetres,
    string? Car, int SessionId, int SubSessionId);

public readonly record struct LiveFrame(int Tick, int TickRate, double SessionTime, int SessionNumber,
    int Lap, Sample Pedals, double SpeedMetresPerSecond, bool IsOnTrack, bool OnPitRoad, bool InGarage,
    int SessionState, bool IsReplay);

public enum LiveState { Waiting, Incompatible, OffTrack, WaitingForStart, Coaching, ContinuityLost }
public sealed record LiveFeedback(int Lap, double SessionTime, FeedbackEvent Result);
public sealed record LiveContinuity(string Check, LiveFrame? Previous, LiveFrame Current,
    int? ExpectedLap, bool? PositionWrapped, double? PositionStep, string? DetectorDetail = null);

public sealed record LiveAdjustment(string Check, int Tick, double Reported, double Applied);
public sealed record MeasuredLap(double First, double Second, double Third)
{
    public double Seconds => First + Second + Third;
    public int? Number { get; init; }
    public double? FinishSessionTime { get; init; }
}

public sealed record LiveUpdate(LiveState State, string Detail, IReadOnlyList<LiveFeedback> Feedback,
    LiveContinuity? Continuity = null)
{
    public LiveAdjustment? Adjustment { get; init; }
    public CornerResult? Corner { get; init; }
    public MeasuredLap? CompletedLap { get; init; }
    public IReadOnlyList<string> PublicationDiagnostics { get; init; } = [];
}

public sealed class LiveCoaching
{
    private static readonly LiveUpdate Waiting = new(LiveState.WaitingForStart,
        "Waiting for continuous forward on-track telemetry.", []);
    private static readonly LiveUpdate Coaching = new(LiveState.Coaching,
        "Coaching on continuously observed track telemetry.", []);
    private const double ClockToleranceSeconds = 1e-6;
    private const double CrawlSpeedMetresPerSecond = .5;
    private const double CrawlRetreatMetres = .05;
    private static readonly DetectionSettings BrakeSettings = new();
    private static readonly MatchingSettings Matching = new();
    private readonly BrakingReference reference;
    private readonly Layout expected;
    private readonly int maxLapSamples;
    private LiveSession? session;
    private (int Number, int Rate)? sessionKey;
    private LiveFrame? previous;
    private LiveFrame? heldTime;
    private double lastRawInterval;
    private double positionHighWater;
    private bool correctingPosition;
    private ActiveLap? current;
    private ActiveLap? tail;
    private CornerAnalysis? corners;
    private CornerResult? pendingCorner;
    private double? startLine, firstSplit, secondSplit, reachedFinish;
    private int? lapLabel;
    private bool lapLabelTrusted;
    private readonly Dictionary<string, int> publishedReferenceLaps = [];
    // Scratch space only. Published updates always own their own result list.
    private readonly List<LiveFeedback> frameFeedback = [];
    private readonly List<(double Position, double Speed)> practiceHistory = [];
    private LiveFrame? resetAnchor;
    private bool pendingReset;

    private sealed record ActiveLap(int Number, double StartTime, StreamingComparison Stream);

    public LiveCoaching(Lap reference, Layout expected, int maxLapSamples = 60_000)
    {
        if (!expected.IsComplete)
            throw new ArgumentException("An explicitly identified reference track and configuration are required.", nameof(expected));
        if (maxLapSamples < 2)
            throw new ArgumentOutOfRangeException(nameof(maxLapSamples));
        // Reject malformed reference laps at startup, before entering the simulator.
        this.reference = new BrakingReference(reference, BrakeSettings);
        this.expected = expected;
        this.maxLapSamples = maxLapSamples;
    }

    public static bool IsCompatible(Layout expected, LiveSession observed) =>
        observed.Layout.IsComplete && expected.Matches(observed.Layout) &&
        double.IsFinite(observed.TrackLengthMetres) && observed.TrackLengthMetres > 170;

    public int BufferedSamples => (current?.Stream.BufferedSamples ?? 0) + (tail?.Stream.BufferedSamples ?? 0);

    public LiveUpdate Disconnect(string reason = "Waiting for iRacing…")
    {
        session = null;
        sessionKey = null;
        Interrupt();
        publishedReferenceLaps.Clear();
        return new(LiveState.Waiting, reason, []);
    }

    // A read interruption ends the measurement, but the same run may resume.
    public void Interrupt()
    {
        resetAnchor = null;
        ResetContinuity();
    }

    public LiveUpdate Add(LiveSession observedSession, LiveFrame frame)
    {
        if (!IsCompatible(expected, observedSession))
            return Lose(LiveState.Incompatible, "Reference and SDK track configuration must agree and the SDK must supply a valid length.");

        // A tow can restart the run without advancing the SDK lap counter.
        // Ordinary continuity resets (including spins) must keep duplicate protection.
        if (!frame.IsReplay && (frame.OnPitRoad || frame.InGarage))
            publishedReferenceLaps.Clear();

        if (!frame.IsOnTrack || frame.OnPitRoad || frame.InGarage || frame.IsReplay || frame.SessionState is < 1 or > 6)
            return Lose(LiveState.OffTrack, "Coaching paused while off track, in pits, in the garage, or in replay.");

        if (!(frame.TickRate is > 0 and <= 1000 && double.IsFinite(frame.SessionTime) &&
            frame.SessionNumber >= 0 && frame.Lap >= 0 &&
            frame.Pedals.LapFraction is >= 0 and <= 1 && frame.Pedals.Brake is >= 0 and <= 1 &&
            double.IsFinite(frame.SpeedMetresPerSecond) && frame.SpeedMetresPerSecond >= 0))
            return Lose(LiveState.ContinuityLost, "Invalid SDK sample.",
                new("InvalidFrame", previous, frame, lapLabel, null, null));

        // The last continuous frame can disappear on a gap. Only a trusted live
        // frame can replace the run identity, never replay or invalid metadata.
        var key = (frame.SessionNumber, frame.TickRate);
        if (observedSession != session || sessionKey != key)
        {
            Interrupt();
            // A rate change breaks the sample sequence, not the driver's run.
            if (observedSession != session || sessionKey?.Number != frame.SessionNumber)
                publishedReferenceLaps.Clear();
            session = observedSession;
            sessionKey = key;
            // Interrupt already cleared the driver's pass. The reference
            // windows depend only on this coach's lap and the SDK scale.
            if (corners?.LengthMetres != observedSession.TrackLengthMetres)
                corners = null;
        }

        if (resetAnchor is { } anchor && (anchor.Lap != frame.Lap || anchor.SessionNumber != frame.SessionNumber ||
            anchor.TickRate != frame.TickRate || frame.SessionState != 4))
            resetAnchor = null;

        if (previous is not { } last)
        {
            Seed(frame);
            return Status;
        }

        if (heldTime is { } held)
        {
            uint followTicks = TickDelta(held, frame);
            if (followTicks == 0)
                return Duplicate(held, frame);
            heldTime = null;
            double span = frame.SessionTime - last.SessionTime;
            if (followTicks != 1 || held.Lap != frame.Lap ||
                !CanBridgeClockStep(held.Pedals, frame.Pedals, span, 1d / frame.TickRate))
                return RejectTiming(held, frame, followTicks);

            // The two measured anchors are one SDK period apart in this recorded
            // pattern. Use the tick midpoint only inside the bracket and keep the
            // following anchor unchanged. Publish nothing until that anchor is applied.
            double time = last.SessionTime + span / 2;
            if (!(time > last.SessionTime && time < frame.SessionTime))
                return RejectTiming(held, frame, followTicks);
            var repaired = AddContinuousFrame(observedSession, last, held with { SessionTime = time }, publish: false);
            if (repaired.State == LiveState.ContinuityLost)
                return repaired;
            lastRawInterval = 0;
            var resumed = AddContinuousFrame(observedSession, held with { SessionTime = time }, frame);
            return resumed.State == LiveState.ContinuityLost ? resumed :
                resumed with { Adjustment = new("SessionTimeSeconds", held.Tick, held.SessionTime, time) };
        }

        uint ticks = TickDelta(last, frame);
        if (ticks == 0)
            return Duplicate(last, frame);

        double dt = frame.SessionTime - last.SessionTime;
        if (ticks == 1 && dt == 0 && lapLabelTrusted && last.Lap == frame.Lap &&
            CanBridgeClockStep(last.Pedals, frame.Pedals, lastRawInterval, 1d / frame.TickRate))
        {
            heldTime = frame;
            return Status;
        }
        if (ticks != 1 || !(dt > 0 && dt <= 3d / frame.TickRate))
            return RejectTiming(last, frame, ticks);

        lastRawInterval = dt;
        return AddContinuousFrame(observedSession, last, frame);
    }

    private LiveUpdate AddContinuousFrame(LiveSession observedSession, LiveFrame last, LiveFrame frame,
        bool publish = true)
    {
        double step = frame.Pedals.LapFraction - last.Pedals.LapFraction;
        bool confirmedReset = pendingReset;
        if (pendingReset)
        {
            pendingReset = false;
            double distance = step * observedSession.TrackLengthMetres;
            double expectedDistance = last.SpeedMetresPerSecond / frame.TickRate;
            if (frame.Lap != last.Lap || frame.SessionState != 4 ||
                !IsNominalInterval(frame.SessionTime - last.SessionTime, frame.TickRate) ||
                distance < expectedDistance * .5 || distance > expectedDistance * 1.5 ||
                Math.Abs(frame.SpeedMetresPerSecond - last.SpeedMetresPerSecond) > 1)
                return Lose(LiveState.ContinuityLost, "Unconfirmed practice reset.",
                    new("PositionStep", last, frame, lapLabel, false, step));
            publishedReferenceLaps.Clear();
            resetAnchor = last;
        }
        // A reset can retreat more than half a lap. Keep the signed movement
        // before normalizing a possible finish-line crossing.
        double rawStep = step;
        bool crossed = step < -.5;
        if (crossed)
            step += 1;
        if (!lapLabelTrusted)
        {
            previous = frame;
            lapLabel = frame.Lap;
            lapLabelTrusted = IsAwayFromSeam(frame.Pedals.LapFraction);
            positionHighWater = frame.Pedals.LapFraction;
            return Status;
        }

        int expectedLap = lapLabel!.Value + (crossed ? 1 : 0);
        if (IsPracticeFrame(observedSession, frame))
        {
            double metres = frame.Pedals.LapFraction * observedSession.TrackLengthMetres;
            // Okayama returns differed from the saved frame by <2 mm and <0.1 m/s.
            // Require a large instantaneous retreat to a previously observed moving
            // frame, then verify forward motion before starting a new attempt.
            if (publish && frame.Lap == last.Lap && frame.Lap == lapLabel &&
                -rawStep * observedSession.TrackLengthMetres >= 100 - MeasurementPrecision.Metres &&
                IsAwayFromSeam(frame.Pedals.LapFraction) &&
                IsNominalInterval(frame.SessionTime - last.SessionTime, frame.TickRate) &&
                MatchesPracticePoint(metres, frame.SpeedMetresPerSecond, observedSession.TrackLengthMetres))
            {
                ResetContinuity();
                Seed(frame);
                pendingReset = true;
                return new(LiveState.WaitingForStart, "Checking possible Active Reset.", []);
            }
        }
        // Lap can change a frame before or after LapDistPct wraps.
        bool lapConsistent = frame.Lap == expectedLap ||
            (frame.Pedals.LapFraction >= 1 - LapDetection.MaxStep && frame.Lap == expectedLap + 1) ||
            (frame.Pedals.LapFraction <= LapDetection.MaxStep && frame.Lap == expectedLap - 1);

        double position = frame.Pedals.LapFraction;
        double retreat = positionHighWater - position;
        bool sameBrakeBand = SameBrakeBand(last.Pedals.Brake, frame.Pedals.Brake);
        bool clampPosition = !crossed && frame.Lap == last.Lap && expectedLap == frame.Lap &&
            IsAwayFromSeam(positionHighWater) && IsAwayFromSeam(position) &&
            (retreat > LapDetection.PositionNoise + MeasurementPrecision.Fraction || (correctingPosition && retreat > 0)) &&
            retreat * observedSession.TrackLengthMetres <= CrawlRetreatMetres + MeasurementPrecision.Metres &&
            Math.Max(last.SpeedMetresPerSecond, frame.SpeedMetresPerSecond) <= CrawlSpeedMetresPerSecond &&
            sameBrakeBand;
        bool leftPositionEnvelope = correctingPosition && !crossed && retreat > 0 && !clampPosition;
        // A threshold crossing must have measured positions on both sides.
        bool crossingFromClampedPosition = correctingPosition && !sameBrakeBand;
        // Track distance is a projection, especially through a corner. Allow
        // 5 m of slack plus twice the distance at the higher endpoint speed.
        double elapsed = frame.SessionTime - last.SessionTime;
        double forwardLimit = 5 + 2 * Math.Max(last.SpeedMetresPerSecond, frame.SpeedMetresPerSecond) * elapsed;
        if (step * observedSession.TrackLengthMetres > forwardLimit + MeasurementPrecision.Metres)
            return Lose(LiveState.ContinuityLost, "Forward jump exceeds plausible travel for this interval.",
                new("ForwardJump", last, frame, expectedLap, crossed, step));
        if (!lapConsistent || step > LapDetection.MaxStep + MeasurementPrecision.Fraction ||
            leftPositionEnvelope || crossingFromClampedPosition ||
            (step < -LapDetection.PositionNoise - MeasurementPrecision.Fraction && !clampPosition))
            return Lose(LiveState.ContinuityLost, "Lap counter or position discontinuity.",
                new(!lapConsistent ? "LapCounter" : "PositionStep", last, frame, expectedLap, crossed, step));

        if (crossed)
            practiceHistory.Clear();
        if (IsPracticeFrame(observedSession, last) && !crossed && last.Lap == frame.Lap &&
            step > 0 && practiceHistory.Count < maxLapSamples)
            practiceHistory.Add((last.Pedals.LapFraction * observedSession.TrackLengthMetres, last.SpeedMetresPerSecond));
        previous = frame;
        lapLabel = expectedLap;
        LiveAdjustment? adjustment = clampPosition && !correctingPosition ?
            new("LapFraction", frame.Tick, position, positionHighWater) : null;
        correctingPosition = clampPosition;
        positionHighWater = crossed ? position : Math.Max(positionHighWater, position);
        var measuredFrame = clampPosition ? frame with { Pedals = frame.Pedals with { LapFraction = positionHighWater } } : frame;
        if (crossed)
        {
            if (tail is not null)
                return Lose(LiveState.ContinuityLost, "A brake application remained unresolved across two start/finish crossings.");
            // At most the previous lap is retained to settle its outstanding release or merge.
            tail = current;
            current = StartSegment(observedSession, expectedLap, frame);
        }

        corners ??= new CornerAnalysis(reference.Lap, observedSession.TrackLengthMetres);
        if (crossed) corners.Reset();
        frameFeedback.Clear();
        try
        {
            if (current is null)
            {
                if (step <= LapDetection.PositionNoise || clampPosition)
                    return adjustment == null ? Status : Status with { Adjustment = adjustment };
                // Seed with the preceding validated sample. Coverage begins here, even
                // if this is an out-lap or the car has just recovered from a spin.
                current = StartSegment(observedSession, expectedLap, last);
                corners.Add(last.Pedals.LapFraction, last.SpeedMetresPerSecond, last.Pedals.Throttle, last.Pedals.SteeringRadians, last.SessionTime);
                AddFrame(current, last, allowOnset: true, publish);
            }
            if (tail is not null)
            {
                if (tail.Stream.BufferedSamples >= maxLapSamples)
                    return Lose(LiveState.ContinuityLost, "Live lap buffer limit reached while settling a boundary application.");
                AddFrame(tail, measuredFrame, allowOnset: true, publish);
                if (publish && !tail.Stream.HasPending)
                {
                    foreach (var result in tail.Stream.FinishObserved())
                        frameFeedback.Add(new(tail.Number, frame.SessionTime, result));
                    tail = null;
                }
            }
            if (current.Stream.BufferedSamples >= maxLapSamples)
                return Lose(LiveState.ContinuityLost, "Live lap buffer limit reached.");
            AddFrame(current, measuredFrame, allowOnset: tail is null, publish);
        }
        catch (InvalidDataException error)
        {
            return Lose(LiveState.ContinuityLost, "Braking detector rejected lap continuity.",
                new("Detector", last, frame, expectedLap, crossed, step, error.Message));
        }
        List<string>? diagnostics = null;
        if (confirmedReset)
            diagnostics = [FormattableString.Invariant($"Active Reset · new attempt · tick {last.Tick} · lap {last.Lap} · {last.Pedals.LapFraction * observedSession.TrackLengthMetres:F2} m")];
        List<LiveFeedback>? published = null;
        foreach (var item in frameFeedback)
        {
            if (ShouldPublish(item))
                (published ??= []).Add(item);
            else
                (diagnostics ??= []).Add($"Duplicate suppressed · lap {item.Lap} · {item.Result.ReferenceId} already published in this run.");
        }
        var corner = corners.Add(measuredFrame.Pedals.LapFraction, frame.SpeedMetresPerSecond, frame.Pedals.Throttle,
            frame.Pedals.SteeringRadians, frame.SessionTime);
        pendingCorner ??= corner;
        CornerResult? completed = null;
        if (publish && pendingCorner is { } ready)
        {
            pendingCorner = null;
            string id = $"Corner-{ready.Window.Number}";
            if (!publishedReferenceLaps.TryGetValue(id, out int lap) || lap != expectedLap)
            {
                publishedReferenceLaps[id] = expectedLap;
                completed = ready;
            }
        }
        var completedLap = MeasureLap(last, measuredFrame, crossed);
        if (published == null && diagnostics == null && adjustment == null && completed == null && completedLap == null)
            return Status;
        return Status with { Feedback = published ?? [], Adjustment = adjustment, PublicationDiagnostics = diagnostics ?? [],
            Corner = completed, CompletedLap = completedLap };
    }

    // Only validated intervals reach here. A partial first lap cannot set splits.
    private MeasuredLap? MeasureLap(LiveFrame last, LiveFrame frame, bool crossed)
    {
        double a = last.Pedals.LapFraction, b = frame.Pedals.LapFraction + (crossed ? 1 : 0);
        double At(double x) => last.SessionTime + (frame.SessionTime - last.SessionTime) * (x - a) / (b - a);
        if (crossed)
        {
            // The SDK can report both 1 and 0 at the same physical line.
            // Confirm the wrap first, then time the lap to its first arrival.
            double finish = reachedFinish ?? (b > a ? At(1) : last.SessionTime);
            MeasuredLap? lap = startLine is double s && firstSplit is double t && secondSplit is double u &&
                s < t && t < u && u < finish
                ? new(t - s, u - t, finish - u) { Number = lapLabel - 1, FinishSessionTime = finish }
                : null;
            startLine = finish;
            firstSplit = secondSplit = reachedFinish = null;
            return lap;
        }
        if (b == 1) reachedFinish ??= frame.SessionTime;
        if (startLine != null && b > a)
        {
            if (a < 1d / 3 && b >= 1d / 3) firstSplit ??= At(1d / 3);
            if (a < 2d / 3 && b >= 2d / 3) secondSplit ??= At(2d / 3);
        }
        return null;
    }

    private bool MatchesPracticePoint(double metres, double speed, double length)
    {
        // A dropped tick invalidates the measurement, but a confirmed save point
        // is still useful for identifying a later, independently verified return.
        bool Matches(double position, double velocity) =>
            Math.Abs(position - metres) <= .01 + MeasurementPrecision.Metres && Math.Abs(velocity - speed) <= .15;
        if (resetAnchor is { } anchor && Matches(anchor.Pedals.LapFraction * length, anchor.SpeedMetresPerSecond))
            return true;
        return practiceHistory.Exists(point => Matches(point.Position, point.Speed));
    }

    private static bool IsPracticeFrame(LiveSession session, LiveFrame frame) =>
        session.SessionId == 0 && session.SubSessionId == 0 && frame.SessionState == 4 &&
        frame.SpeedMetresPerSecond >= 5;

    private static uint TickDelta(LiveFrame from, LiveFrame to) => unchecked((uint)(to.Tick - from.Tick));

    private static bool IsNominalInterval(double dt, int rate) => Math.Abs(dt - 1d / rate) <= ClockToleranceSeconds;

    // Both sides of a repeated SessionTime must pass this check. The caller
    // verifies consecutive ticks, session and lap identity before using it.
    public static bool CanBridgeClockStep(Sample from, Sample to, double anchorInterval, double period) =>
        Math.Abs(anchorInterval - period) <= ClockToleranceSeconds &&
        IsAwayFromSeam(from.LapFraction) && IsAwayFromSeam(to.LapFraction) &&
        to.LapFraction - from.LapFraction is > 0 and <= LapDetection.MaxStep + MeasurementPrecision.Fraction &&
        SameBrakeBand(from.Brake, to.Brake);

    private static bool SameBrakeBand(double a, double b) =>
        (a < BrakeSettings.Release) == (b < BrakeSettings.Release) &&
        (a < BrakeSettings.Start) == (b < BrakeSettings.Start);

    private LiveUpdate Duplicate(LiveFrame last, LiveFrame frame) => frame == last ? Status :
        Lose(LiveState.ContinuityLost, "An SDK tick was repeated with different values.",
            new("ConflictingTick", last, frame, lapLabel, null, null));

    private LiveUpdate RejectTiming(LiveFrame last, LiveFrame frame, uint ticks)
    {
        string reason = ticks is > 1 and < int.MaxValue
            ? $"{ticks - 1} SDK tick(s) skipped."
            : "SDK tick or SessionTime discontinuity.";
        var result = Lose(LiveState.ContinuityLost, reason,
            new(ticks != 1 ? "TickSequence" : "SessionTime", last, frame, lapLabel, null, null));
        Seed(frame);
        return result;
    }

    private void Seed(LiveFrame frame)
    {
        previous = frame;
        lapLabel = frame.Lap;
        positionHighWater = frame.Pedals.LapFraction;
        lapLabelTrusted = IsAwayFromSeam(positionHighWater);
    }

    private ActiveLap StartSegment(LiveSession observedSession, int lap, LiveFrame first) =>
        new(lap, first.SessionTime, new StreamingComparison(reference, expected, observedSession.Layout,
            observedSession.TrackLengthMetres, 1d / first.TickRate, Matching, observedLap: true));

    private bool ShouldPublish(LiveFeedback item)
    {
        if (item.Result.Kind == MatchKind.Ambiguous || item.Result.ReferenceId is not { } id)
            return true;
        if (publishedReferenceLaps.TryGetValue(id, out int previousLap) && previousLap == item.Lap)
            return false;
        publishedReferenceLaps[id] = item.Lap;
        return true;
    }

    private static bool IsAwayFromSeam(double fraction) =>
        fraction > LapDetection.MaxStep && fraction < 1 - LapDetection.MaxStep;

    private void AddFrame(ActiveLap lap, LiveFrame frame, bool allowOnset, bool publish)
    {
        foreach (var result in lap.Stream.Add(frame.Pedals, frame.SessionTime - lap.StartTime, allowOnset, publish))
            frameFeedback.Add(new(lap.Number, frame.SessionTime, result));
    }

    private LiveUpdate Status => current == null ? Waiting : Coaching;

    private LiveUpdate Lose(LiveState state, string detail, LiveContinuity? continuity = null)
    {
        if (state != LiveState.ContinuityLost)
            resetAnchor = null;
        ResetContinuity();
        return new(state, detail, [], continuity);
    }

    private void ResetContinuity()
    {
        frameFeedback.Clear();
        startLine = firstSplit = secondSplit = reachedFinish = null;
        pendingCorner = null;
        corners?.Reset();
        practiceHistory.Clear();
        pendingReset = false;
        current?.Stream.Interrupt();
        tail?.Stream.Interrupt();
        current = null;
        tail = null;
        previous = null;
        heldTime = null;
        lastRawInterval = 0;
        positionHighWater = 0;
        correctingPosition = false;
        lapLabel = null;
        lapLabelTrusted = false;
    }
}
