using System.Globalization;

namespace AlmostCoach;

public readonly record struct BrakePressure(double DriverPeak, double ReferencePeak);

public readonly record struct BrakeTracePoint(double Seconds, double Brake);
public sealed record BrakeTrace(IReadOnlyList<BrakeTracePoint> Driver, IReadOnlyList<BrakeTracePoint> Reference)
{
    public BrakeTrace? PreviousZone { get; init; }
}

public sealed record FeedbackEvent(MatchKind Kind, double? DeltaMetres, string? ReferenceId,
    string? DriverId, double PositionMetres, double ElapsedSeconds, ComparisonEvidence Evidence,
    double? DistanceSinceOnsetMetres, double? TimeSinceOnsetSeconds, IReadOnlyList<string> Candidates)
{
    public BrakePressure? Pressure { get; init; }
    public BrakeTrace? Trace { get; init; }
    public bool Ordered { get; init; }
}

public sealed class StreamingComparison
{
    private readonly DetectionResult reference;
    private readonly Sample[] referenceSamples;
    private readonly IReadOnlyList<BrakeTracePoint>[] referenceTraces;
    private readonly int[] referenceNumbers;
    private readonly double lengthMetres;
    private readonly double samplePeriod;
    private readonly bool observedLap;
    private readonly DetectionSettings detection;
    private readonly MatchingSettings matching;
    private readonly HashSet<string> emitted = [];
    private LapDetection driver;
    private bool ended;

    public StreamingComparison(Lap referenceLap, Layout referenceLayout, Layout driverLayout, double lengthMetres,
        double samplePeriodSeconds, DetectionSettings? detection = null, MatchingSettings? matching = null)
        : this(referenceLap, referenceLayout, driverLayout, lengthMetres, samplePeriodSeconds, detection, matching, false)
    {
    }

    internal StreamingComparison(Lap referenceLap, Layout referenceLayout, Layout driverLayout, double lengthMetres,
        double samplePeriodSeconds, DetectionSettings? detection, MatchingSettings? matching, bool observedLap)
    {
        this.observedLap = observedLap;
        this.detection = detection ?? new();
        this.matching = matching ?? new();
        BrakingComparer.Validate(referenceLayout, driverLayout, lengthMetres, this.matching);
        var detector = BrakingDetector.Scan(referenceLap, this.detection);
        reference = detector.Complete();
        var raw = detector.Accepted(complete: true);
        var zones = observedLap ? BrakeZones.Group(detector, raw, lengthMetres, this.matching.WindowMetres) : raw;
        referenceNumbers = zones.Select(zone => Array.FindIndex(raw, e => e.OnsetIndex == zone.OnsetIndex) + 1).ToArray();
        if (zones.Length != raw.Length)
            reference = reference with { Accepted = zones.Select(z => z.Event).ToArray() };
        referenceTraces = zones.Select(detector.Trace).ToArray();
        referenceSamples = referenceLap.Samples.OrderBy(sample => sample.LapFraction).ToArray();
        this.lengthMetres = lengthMetres;
        samplePeriod = samplePeriodSeconds;
        driver = new LapDetection(samplePeriod, this.detection, observedLap);
    }

    public FeedbackEvent? LatestFeedback { get; private set; }
    public Comparison? FinalComparison { get; private set; }

    internal bool HasPending => driver.HasPending;
    internal int BufferedSamples => driver.Samples.Count;

    public IReadOnlyList<FeedbackEvent> Add(Sample sample) => Add(sample, null, true);

    internal IReadOnlyList<FeedbackEvent> Add(Sample sample, double? seconds, bool allowOnset, bool publish = true)
    {
        RequireActive();
        driver.Add(sample, seconds, allowOnset);
        if (!publish || driver.ResolvedThrough <= driver.StableFloor)
            return [];

        var timed = DriverEvents(false);
        var events = timed.Select(item => item.Event).ToArray();
        var pairings = BrakingComparer.Match(reference.Accepted, events, lengthMetres, matching.WindowMetres);
        if (observedLap)
            ResolveAdjacentZones(pairings, timed);
        var results = new List<FeedbackEvent>();
        Sample[]? sortedDriver = null;
        foreach (var pairing in pairings)
        {
            if (emitted.Contains(Key(pairing.ReferenceIndex, pairing.DriverIndex, timed)))
                continue;

            if (!Ready(pairing))
                continue;

            // Only a reference event without a candidate needs the driver's raw pedal evidence.
            if (pairing.ReferenceIndex.HasValue && pairing.Candidates.Count == 0)
                sortedDriver ??= driver.EvidenceSamples.OrderBy(sample => sample.LapFraction).ToArray();
            var classified = BrakingComparer.Classify(pairing, reference.Accepted, events, referenceSamples,
                sortedDriver ?? [], lengthMetres, matching);
            Publish(classified, timed, results, pairing.Ordered);
        }
        return results;
    }

    // Match returns references first, then all unpaired drivers. Only resolve
    // isolated two-by-two groups with three edges and a unique ordered assignment.
    private void ResolveAdjacentZones(List<BrakingComparer.Pairing> pairs, LapDetection.TimedEvent[] timed)
    {
        int count = reference.Accepted.Count;
        if (pairs.Count == count) return;
        var drivers = pairs.Skip(count).ToDictionary(p => p.DriverIndex!.Value);
        var held = new HashSet<BrakingComparer.Pairing>();
        for (int i = 0; i + 1 < count; i++)
        {
            var a = pairs[i];
            var b = pairs[i + 1];
            if (a.DriverIndex == null && b.DriverIndex == null &&
                a.Candidates.Count <= 1 && b.Candidates.Count <= 1 &&
                TryExtendedPair(i, pairs, drivers, timed, held))
            {
                i++;
                continue;
            }
            if (a.DriverIndex != null || b.DriverIndex != null ||
                a.Candidates.Count is < 1 or > 2 || b.Candidates.Count is < 1 or > 2 ||
                a.Candidates.Count + b.Candidates.Count > 3) continue;
            var shared = a.Candidates.FirstOrDefault(b.Candidates.Contains, -1);
            if (shared < 0 || drivers[shared].Candidates.Count != 2) continue;
            int first = a.Candidates[0], last = b.Candidates[^1];
            if (first == last && a.Candidates.Count + b.Candidates.Count == 3) continue;
            if (a.Candidates.Concat(b.Candidates).Any(d => d != shared && drivers[d].Candidates.Count != 1))
                continue;
            // A second driver application may still arrive in the later window.
            // Hold both reference and driver diagnostics until both windows close.
            if (!Ready(a) || !Ready(b))
            {
                held.Add(a);
                held.Add(b);
                foreach (int d in a.Candidates.Concat(b.Candidates)) held.Add(drivers[d]);
                continue;
            }
            if (last != first + 1 || emitted.Contains(ReferenceId(i)) || emitted.Contains(ReferenceId(i + 1)))
                continue;
            double Delta(int r, int d) =>
                (timed[d].Event.StartFraction - reference.Accepted[r].StartFraction) * lengthMetres;
            double earlier = Delta(i, first), later = Delta(i + 1, last);
            if (Math.Abs(earlier) > matching.WindowMetres || Math.Abs(later) > matching.WindowMetres) continue;
            pairs[i] = new(i, first, earlier, [first]) { Ordered = true };
            pairs[i + 1] = new(i + 1, last, later, [last]) { Ordered = true };
            held.Add(drivers[first]);
            held.Add(drivers[last]);
            i++;
        }
        pairs.RemoveAll(held.Contains);
    }

    // An otherwise unpaired onset may complete a two-zone sequence. Never
    // enlarge the ordinary one-to-one matcher or change its absence window.
    private bool TryExtendedPair(int i, List<BrakingComparer.Pairing> pairs,
        Dictionary<int, BrakingComparer.Pairing> drivers, LapDetection.TimedEvent[] timed,
        HashSet<BrakingComparer.Pairing> held)
    {
        const double limit = 120;
        double left = reference.Accepted[i].StartFraction;
        double right = reference.Accepted[i + 1].StartFraction;
        if ((right - left) * lengthMetres >= 2 * matching.WindowMetres ||
            left - limit / lengthMetres <= driver.StableFloor + LapDetection.PositionNoise ||
            right + limit / lengthMetres >= 1 ||
            emitted.Contains(ReferenceId(i)) || emitted.Contains(ReferenceId(i + 1))) return false;

        var a = pairs[i];
        var b = pairs[i + 1];
        bool closed = right + limit / lengthMetres < driver.ResolvedThrough - LapDetection.PositionNoise;
        int first = -1, last = -1;
        for (int d = 0; d < timed.Length; d++)
        {
            double position = timed[d].Event.StartFraction;
            if ((left - position) * lengthMetres > limit || (position - right) * lengthMetres > limit) continue;
            if (first < 0) first = d;
            last = d;
            // The early press may close before the shared candidate exists.
            if (!closed && drivers.TryGetValue(d, out var orphan) && orphan.Candidates.Count == 0)
                held.Add(orphan);
        }
        if (first < 0 || last - first > 1 || a.Candidates.Count != 1 || b.Candidates.Count != 1 ||
            a.Candidates[0] != b.Candidates[0]) return false;
        int shared = a.Candidates[0];
        if (drivers[shared].Candidates.Count != 2) return false;
        if (!closed)
        {
            held.Add(a);
            held.Add(b);
            held.Add(drivers[shared]);
            return false;
        }
        if (last != first + 1) return false;
        int extra = shared == first ? last : first;
        if (!drivers.TryGetValue(extra, out var unpaired) || unpaired.Candidates.Count != 0 ||
            emitted.Contains(DriverId(timed[extra]))) return false;

        double x = timed[first].Event.StartFraction, y = timed[last].Event.StartFraction;
        double earlier = (x - left) * lengthMetres, later = (y - right) * lengthMetres;
        // Both outer links must be isolated. The ordinary match must also
        // favour its assigned reference over the other one.
        if (Math.Abs(earlier) > limit || Math.Abs(later) > limit ||
            (shared == last ? (right - x) * lengthMetres <= limit || Math.Abs(y - right) >= Math.Abs(y - left)
                            : (y - left) * lengthMetres <= limit || Math.Abs(x - left) >= Math.Abs(x - right)))
            return false;
        for (int r = 0; r < reference.Accepted.Count; r++)
        {
            if (r == i || r == i + 1) continue;
            double other = reference.Accepted[r].StartFraction;
            if (Math.Min(Math.Abs(other - x), Math.Abs(other - y)) * lengthMetres <= limit) return false;
        }
        pairs[i] = new(i, first, earlier, [first]) { Ordered = true };
        pairs[i + 1] = new(i + 1, last, later, [last]) { Ordered = true };
        held.Add(drivers[first]);
        held.Add(drivers[last]);
        return true;
    }

    public IReadOnlyList<FeedbackEvent> Complete()
    {
        RequireActive();
        ended = true;
        var completed = driver.Complete();
        FinalComparison = BrakingComparer.CompareDetected(reference, completed, referenceSamples, driver.Samples,
            lengthMetres, matching);
        var events = driver.Accepted(complete: true);
        var results = new List<FeedbackEvent>();
        foreach (var match in FinalComparison.Matches)
            Publish(match, events, results);
        return results;
    }

    private LapDetection.TimedEvent[] DriverEvents(bool complete)
    {
        var raw = driver.Accepted(complete);
        return observedLap ? BrakeZones.Group(driver, raw, lengthMetres, matching.WindowMetres, reference.Accepted) : raw;
    }

    internal IReadOnlyList<FeedbackEvent> FinishObserved()
    {
        RequireActive();
        ended = true;
        var events = DriverEvents(true);
        var pairings = BrakingComparer.Match(reference.Accepted, events.Select(item => item.Event).ToArray(),
            lengthMetres, matching.WindowMetres);
        var results = new List<FeedbackEvent>();
        foreach (var pairing in pairings)
        {
            if (emitted.Contains(Key(pairing.ReferenceIndex, pairing.DriverIndex, events)))
                continue;
            // A reference zone before a partial segment with no observed candidate has
            // no local result to report. In particular, the next lap cannot supply its onset.
            if (pairing.ReferenceIndex is int referenceIndex && pairing.Candidates.Count == 0 &&
                reference.Accepted[referenceIndex].StartFraction < driver.Origin)
                continue;
            // Decisions left open at the physical lap boundary have insufficient applicable
            // coverage. Publish them as diagnostics without inventing post-finish samples.
            if (pairing.DeltaMetres.HasValue && pairing.DriverIndex is int index)
            {
                // A tentative pair is not an association. Keep both observed IDs distinct.
                Publish(new BrakingMatch(pairing.ReferenceIndex, null, MatchKind.Ambiguous, null,
                    pairing.Candidates, ComparisonEvidence.InsufficientCoverage), events, results);
                Publish(new BrakingMatch(null, index, MatchKind.Ambiguous, null,
                    [pairing.ReferenceIndex!.Value], ComparisonEvidence.InsufficientCoverage), events, results);
            }
            else
            {
                Publish(new BrakingMatch(pairing.ReferenceIndex, pairing.DriverIndex, MatchKind.Ambiguous,
                    null, pairing.Candidates, ComparisonEvidence.InsufficientCoverage), events, results);
            }
        }
        return results;
    }

    public void Interrupt()
    {
        ended = true;
    }

    public void Reset()
    {
        driver = new LapDetection(samplePeriod, detection, observedLap);
        emitted.Clear();
        LatestFeedback = null;
        FinalComparison = null;
        ended = false;
    }

    private void RequireActive()
    {
        if (ended)
            throw new InvalidOperationException("The stream has ended. Reset before adding samples or completing another lap.");
    }

    private bool Ready(BrakingComparer.Pairing pairing)
    {
        if (pairing.ReferenceIndex is int index)
        {
            var observed = reference.Accepted[index];
            double window = matching.WindowMetres / lengthMetres;
            double first = (observedLap ? observed.StartFraction : ToStreamPosition(observed.StartFraction)) - window;
            double last = first + 2 * window;
            if (first <= driver.StableFloor + LapDetection.PositionNoise ||
                last >= driver.ResolvedThrough - LapDetection.PositionNoise)
                return false;

            // A candidate-free reference event needs coverage through the end of its padded span.
            return pairing.Candidates.Count > 0 ||
                last + observed.SpanFraction < (observedLap ? driver.LastInLapPosition : Math.Min(driver.Position, driver.Origin + 1)) - LapDetection.PositionNoise;
        }

        // A driver-only result is safe once every reference to which it could pair has
        // a closed candidate window (or immediately if there is no reference candidate).
        return pairing.Candidates.All(index =>
        {
            double window = matching.WindowMetres / lengthMetres;
            double fraction = reference.Accepted[index].StartFraction;
            double onset = observedLap ? fraction : ToStreamPosition(fraction);
            return onset - window > driver.StableFloor + LapDetection.PositionNoise &&
                onset + window < driver.ResolvedThrough - LapDetection.PositionNoise;
        });
    }

    private double ToStreamPosition(double fraction) =>
        driver.Origin + LapDetection.UnitFraction(fraction - driver.Origin);

    private void Publish(BrakingMatch match, LapDetection.TimedEvent[] timed, List<FeedbackEvent> results, bool ordered = false)
    {
        string? referenceId = match.ReferenceIndex is int r ? ReferenceId(r) : null;
        var driverEvent = match.DriverIndex is int d ? timed[d] : null;
        string? driverId = driverEvent is null ? null : DriverId(driverEvent);
        // A resolved pair consumes both onsets. The next frame and FinishObserved
        // rebuild the raw candidate list and may list the driver separately.
        if ((referenceId != null && emitted.Contains(referenceId)) ||
            (driverId != null && emitted.Contains(driverId)))
            return;
        if (referenceId != null) emitted.Add(referenceId);
        if (driverId != null) emitted.Add(driverId);

        int currentIndex = driver.Samples.Count - 1;
        double? onsetIndex = driverEvent?.OnsetIndex;
        double? onsetPosition = driverEvent?.OnsetPosition;
        if (onsetIndex is null && match.ReferenceIndex is int i)
        {
            double fraction = reference.Accepted[i].StartFraction;
            onsetIndex = driver.IndexAt(fraction);
            onsetPosition = observedLap ? fraction : ToStreamPosition(fraction);
        }

        bool observedOnset = onsetIndex.HasValue && onsetIndex <= currentIndex;
        var candidateIds = match.Candidates.Select(i => referenceId is not null ? DriverId(timed[i]) : ReferenceId(i)).ToArray();
        var feedback = new FeedbackEvent(match.Kind, match.DeltaMetres, referenceId, driverId,
            LapDetection.UnitFraction(driver.Position) * lengthMetres, driver.ElapsedSeconds, match.Evidence,
            observedOnset ? (driver.Position - onsetPosition) * lengthMetres : null,
            observedOnset ? driver.ElapsedSeconds - driver.TimeAt(onsetIndex!.Value) : null, candidateIds);
        if (match.Evidence == ComparisonEvidence.UniqueMatch &&
            match.ReferenceIndex is int referenceIndex && driverEvent is not null)
        {
            feedback = feedback with
            {
                Ordered = ordered,
                Pressure = new BrakePressure(driverEvent.Event.PeakBrake, reference.Accepted[referenceIndex].PeakBrake),
                Trace = new BrakeTrace(driver.Trace(driverEvent), referenceTraces[referenceIndex])
            };
        }

        results.Add(feedback);
        if (feedback.Kind != MatchKind.Ambiguous)
            LatestFeedback = feedback;
    }

    private string Key(int? reference, int? driver, LapDetection.TimedEvent[] events) =>
        reference is int i ? ReferenceId(i) : DriverId(events[driver!.Value]);

    private string ReferenceId(int index) => FormattableString.Invariant($"R{referenceNumbers[index]:00}");

    private static string DriverId(LapDetection.TimedEvent item) =>
        "D" + Math.Ceiling(item.OnsetIndex).ToString("F0", CultureInfo.InvariantCulture);
}
