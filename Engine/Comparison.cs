namespace AlmostCoach;

public enum MatchKind { Early, OnTarget, Late, ReferenceDidNotBrake, DriverDidNotBrake, Ambiguous }
public enum ComparisonEvidence { UniqueMatch, CompetingCandidates, PedalInputObserved, InsufficientCoverage, NoPedalInputObserved }

public sealed record MatchingSettings(double WindowMetres = 85, double OnTargetMetres = 3);
public sealed record BrakingMatch(int? ReferenceIndex, int? DriverIndex, MatchKind Kind,
    double? DeltaMetres, IReadOnlyList<int> Candidates, ComparisonEvidence Evidence);
public sealed record Comparison(DetectionResult Reference, DetectionResult Driver, IReadOnlyList<BrakingMatch> Matches);

public static class BrakingComparer
{
    internal const double AbsenceNoiseFloor = 1e-6;
    internal const double MaximumAbsenceSampleGapMetres = 5;

    internal static double CircularDelta(double from, double to, double lengthMetres)
    {
        double difference = to - from;
        return (difference - Math.Round(difference)) * lengthMetres;
    }

    internal sealed record Pairing(int? ReferenceIndex, int? DriverIndex,
        double? DeltaMetres, IReadOnlyList<int> Candidates)
    {
        public bool Ordered { get; init; }
    }

    public static Comparison Compare(Lap reference, Layout referenceLayout, Lap driver,
        Layout driverLayout, double lengthMetres, DetectionSettings? detection = null,
        MatchingSettings? matching = null)
    {
        matching ??= new();
        Validate(referenceLayout, driverLayout, lengthMetres, matching);

        var first = BrakingDetector.Scan(reference, detection);
        var second = BrakingDetector.Scan(driver, detection);
        return CompareDetected(first.Complete(), second.Complete(), first.EvidenceSamples, second.EvidenceSamples,
            lengthMetres, matching);
    }

    internal static void Validate(Layout referenceLayout, Layout driverLayout, double lengthMetres, MatchingSettings matching)
    {
        if (!referenceLayout.IsComplete || !driverLayout.IsComplete || !referenceLayout.Matches(driverLayout))
            throw new ArgumentException("Both laps require the same explicitly established track and configuration.");
        if (!double.IsFinite(lengthMetres) || lengthMetres <= 0)
            throw new ArgumentOutOfRangeException(nameof(lengthMetres), "Track length must be finite and positive.");

        if (!(matching.OnTargetMetres >= 0 && matching.OnTargetMetres <= matching.WindowMetres &&
            matching.WindowMetres > 0 && matching.WindowMetres < lengthMetres / 2))
            throw new ArgumentException("Match window must be positive and below half the track length. On-target tolerance must be within the window.");

    }

    internal static Comparison CompareDetected(DetectionResult first, DetectionResult second,
        IEnumerable<Sample> reference, IEnumerable<Sample> driver, double lengthMetres, MatchingSettings matching)
    {
        var pairings = Match(first.Accepted, second.Accepted, lengthMetres, matching.WindowMetres);
        var referenceSamples = reference.OrderBy(sample => sample.LapFraction).ToArray();
        var driverSamples = driver.OrderBy(sample => sample.LapFraction).ToArray();
        var feedback = pairings.Select(pair => Classify(pair, first.Accepted, second.Accepted,
            referenceSamples, driverSamples, lengthMetres, matching)).ToArray();
        return new Comparison(first, second, feedback);
    }

    internal static List<Pairing> Match(IReadOnlyList<BrakingEvent> first, IReadOnlyList<BrakingEvent> second,
        double lengthMetres, double windowMetres)
    {
        var fromReference = first.Select(_ => new List<int>()).ToArray();
        var fromDriver = second.Select(_ => new List<int>()).ToArray();

        double Delta(int i, int j) => CircularDelta(first[i].StartFraction, second[j].StartFraction, lengthMetres);

        for (int i = 0; i < first.Count; i++)
        for (int j = 0; j < second.Count; j++)
        {
            if (Math.Abs(Delta(i, j)) <= windowMetres + MeasurementPrecision.Metres)
            {
                fromReference[i].Add(j);
                fromDriver[j].Add(i);
            }
        }

        var pairings = new List<Pairing>();
        var pairedDrivers = new HashSet<int>();
        for (int i = 0; i < first.Count; i++)
        {
            var candidates = fromReference[i];
            if (candidates.Count == 1 && fromDriver[candidates[0]].Count == 1)
            {
                int j = candidates[0];
                pairings.Add(new(i, j, Delta(i, j), candidates.AsReadOnly()));
                pairedDrivers.Add(j);
            }
            else
            {
                pairings.Add(new(i, null, null, candidates.AsReadOnly()));
            }
        }

        for (int j = 0; j < second.Count; j++)
        {
            if (!pairedDrivers.Contains(j))
                pairings.Add(new(null, j, null, fromDriver[j].AsReadOnly()));
        }
        return pairings;
    }

    internal static BrakingMatch Classify(Pairing pair, IReadOnlyList<BrakingEvent> first,
        IReadOnlyList<BrakingEvent> second, Sample[] referenceSamples, Sample[] driverSamples,
        double lengthMetres, MatchingSettings settings)
    {
        BrakingMatch Result(MatchKind kind, ComparisonEvidence evidence) =>
            new(pair.ReferenceIndex, pair.DriverIndex, kind, pair.DeltaMetres, pair.Candidates, evidence);

        if (pair.DeltaMetres is double delta)
        {
            var kind = Math.Abs(delta) <= settings.OnTargetMetres + MeasurementPrecision.Metres ? MatchKind.OnTarget :
                delta < 0 ? MatchKind.Early : MatchKind.Late;
            return Result(kind, ComparisonEvidence.UniqueMatch);
        }

        if (pair.Candidates.Count > 0)
            return Result(MatchKind.Ambiguous, ComparisonEvidence.CompetingCandidates);

        bool referenceHasEvent = pair.ReferenceIndex.HasValue;
        var observed = referenceHasEvent ? first[pair.ReferenceIndex!.Value] : second[pair.DriverIndex!.Value];
        var other = referenceHasEvent ? driverSamples : referenceSamples;
        var evidence = CheckAbsence(observed, other, lengthMetres, settings.WindowMetres);
        if (evidence != ComparisonEvidence.NoPedalInputObserved)
            return Result(MatchKind.Ambiguous, evidence);

        return Result(referenceHasEvent ? MatchKind.DriverDidNotBrake : MatchKind.ReferenceDidNotBrake, evidence);
    }

    private static ComparisonEvidence CheckAbsence(BrakingEvent observed, Sample[] other,
        double lengthMetres, double paddingMetres)
    {
        double padding = paddingMetres / lengthMetres;
        double regionStart = observed.StartFraction - padding;
        regionStart -= Math.Floor(regionStart);
        double span = Math.Min(1, observed.SpanFraction + 2 * padding);
        bool hasGap = false;

        for (int i = 0; i < other.Length; i++)
        {
            var from = other[i];
            var to = other[(i + 1) % other.Length];
            double step = to.LapFraction - from.LapFraction;
            if (i == other.Length - 1)
                step += 1;
            double offset = from.LapFraction - regionStart;
            offset -= Math.Floor(offset);
            // A segment can overlap from inside the region or cross its start from behind.
            if (offset > span + MeasurementPrecision.Fraction && offset + step < 1 - MeasurementPrecision.Fraction)
                continue;

            if (Math.Max(from.Brake, to.Brake) > AbsenceNoiseFloor)
                return ComparisonEvidence.PedalInputObserved;
            hasGap |= step * lengthMetres > MaximumAbsenceSampleGapMetres + MeasurementPrecision.Metres;
        }

        return hasGap ? ComparisonEvidence.InsufficientCoverage : ComparisonEvidence.NoPedalInputObserved;
    }
}
