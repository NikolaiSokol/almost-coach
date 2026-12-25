namespace AlmostCoach;

public sealed record DetectionSettings(double Start = .05, double Release = .02,
    double MinSeconds = .10, double MaxGapSeconds = .12);

public sealed record BrakingEvent(double StartFraction, double EndFraction, double DurationSeconds, double PeakBrake, double SpanFraction);

public enum RejectionReason { BelowMinimumDuration }
public sealed record RejectedBrakingEvent(BrakingEvent Event, RejectionReason Reason);
public sealed record DetectionResult(IReadOnlyList<BrakingEvent> Accepted, IReadOnlyList<RejectedBrakingEvent> Rejected);

public static class BrakingDetector
{
    public static DetectionResult Detect(Lap lap, DetectionSettings? settings = null) =>
        Scan(lap, settings).Complete();

    // Partial telemetry has no circular prefix. Only return events already closed by the merge gap.
    public static BrakingEvent[] ClosedInSegment(IEnumerable<Sample> samples, double period)
        => DetectSegment(samples as IReadOnlyList<Sample> ?? samples.ToArray(), period).Closed;

    // A released application may already meet the duration rule but still be
    // inside the merge delay. Expose it as evidence only, never a final event.
    public static (BrakingEvent[] Closed, double? PendingRelease) DetectSegment(
        IReadOnlyList<Sample> samples, double period, IReadOnlyList<double>? timestamps = null)
    {
        if (timestamps != null && samples.Count != timestamps.Count)
            throw new ArgumentException("Each sample needs a timestamp.", nameof(timestamps));
        var scan = new LapDetection(period, new DetectionSettings(), observedLap: true);
        for (int i = 0; i < samples.Count; i++) scan.Add(samples[i], timestamps?[i]);
        return (scan.Accepted(false).Select(x => x.Event).ToArray(), scan.PendingRelease);
    }

    internal static LapDetection Scan(Lap lap, DetectionSettings? settings)
    {
        var detector = new LapDetection(lap.SamplePeriodSeconds, settings ?? new());
        foreach (var sample in lap.Samples)
            detector.Add(sample);
        return detector;
    }
}

internal sealed class LapDetection
{
    internal const double PositionNoise = 1e-6;
    internal const double MaxStep = .005;

    private readonly double period;
    private readonly bool observedLap;
    private readonly List<double> times = [];
    private double censoredThrough = double.NegativeInfinity;
    private readonly DetectionSettings settings;
    private readonly List<Sample> samples = [];
    private readonly List<double> positions = [];
    private readonly List<Application> closed = [];
    private int wraps;
    private int firstReleased = -1;
    private int count;
    private int inLapCount;
    private Crossing? start;
    private Crossing? release;
    private double peak;

    private readonly record struct Crossing(double Position, double Index, double Seconds);
    private sealed record Application(Crossing Start, Crossing End, double Peak);

    internal LapDetection(double period, DetectionSettings settings, bool observedLap = false)
    {
        if (!(0 < settings.Release && settings.Release < settings.Start && settings.Start <= 1 &&
            double.IsFinite(settings.MinSeconds) && settings.MinSeconds > 0 &&
            double.IsFinite(settings.MaxGapSeconds) && settings.MaxGapSeconds >= 0))
            throw new ArgumentException("Invalid braking thresholds.", nameof(settings));
        if (!double.IsFinite(period) || period <= 0)
            throw new ArgumentException("A lap requires a finite positive sample period.", nameof(period));
        this.period = period;
        this.observedLap = observedLap;
        this.settings = settings;
    }

    internal IReadOnlyList<Sample> Samples => samples;
    internal double Origin => positions[0];
    internal double Position => positions[^1];
    internal bool HasPending => start is not null;
    internal int ClosedCount => closed.Count;
    internal double? PendingRelease => start is { } onset && release is { } end &&
        MeetsMinimum(Duration(onset, end)) ? end.Position : null;
    internal double LastInLapPosition => positions[inLapCount - 1];
    // Exclude the next lap both for a live tail and for a CSV's trailing overlap.
    internal IEnumerable<Sample> EvidenceSamples => samples.Take(observedLap ? inLapCount : count);
    internal double ElapsedSeconds => times[^1];

    internal double TimeAt(double index)
    {
        if (!observedLap)
            return index * period;
        int previous = (int)Math.Floor(index);
        int next = (int)Math.Ceiling(index);
        return times[previous] + (index - previous) * (times[next] - times[previous]);
    }

    // Applications starting before this floor may still merge across the export seam.
    internal double StableFloor
    {
        get
        {
            if (observedLap)
                return firstReleased < 0 ? double.PositiveInfinity : Math.Max(positions[firstReleased], censoredThrough);
            double index = firstReleased + Math.Floor(settings.MaxGapSeconds / period) + 1;
            return firstReleased < 0 || index >= count ? double.PositiveInfinity : positions[(int)index];
        }
    }

    internal double ResolvedThrough
    {
        get
        {
            // An unobserved crossing can first occur in the next sample interval.
            double latest = observedLap ? Math.Min(Position, 1) : positions[count - 1];
            return start?.Position ?? latest;
        }
    }

    internal sealed record TimedEvent(BrakingEvent Event, double OnsetIndex, double OnsetPosition, double ReleaseIndex);

    internal IReadOnlyList<BrakeTracePoint> Trace(TimedEvent item)
    {
        double origin = TimeAt(item.OnsetIndex);
        var points = new List<BrakeTracePoint> { new(0, settings.Start) };
        // Circular CSV events can extend beyond the final row. Live samples already
        // carry unwrapped SDK times, including any tail across start/finish.
        for (int i = (int)Math.Floor(item.OnsetIndex) + 1; i < item.ReleaseIndex; i++)
            points.Add(new(TimeAt(i) - origin, samples[i % count].Brake));
        points.Add(new(item.Event.DurationSeconds, settings.Release));
        return points.AsReadOnly();
    }

    internal TimedEvent[] Accepted(bool complete)
    {
        double floor = complete ? double.NegativeInfinity : StableFloor;
        return closed.Where(a => a.Start.Position > floor || (observedLap && a.Start.Position == floor))
            .Select(ToTimedEvent)
            .Where(item => MeetsMinimum(item.Event.DurationSeconds))
            .OrderBy(item => item.Event.StartFraction).ToArray();
    }

    private TimedEvent ToTimedEvent(Application item)
    {
        // Complete revisits an initially unreleased CSV prefix. Crossings between
        // two prefix rows belong to their recorded indices, one traversal earlier.
        bool prefix = item.Start.Index > count;
        int offset = prefix ? count : 0;
        return new(ToEvent(item), item.Start.Index - offset, item.Start.Position - (prefix ? 1 : 0),
            item.End.Index - offset);
    }

    internal double? IndexAt(double fraction)
    {
        double target = observedLap ? fraction : Origin + UnitFraction(fraction - Origin);
        if (observedLap && (target < Origin || target > LastInLapPosition))
            return null;
        int index = positions.BinarySearch(target);
        if (index >= 0)
            return index;
        index = ~index;
        if (index == 0 || index == positions.Count)
            return null;
        return index - 1 + (target - positions[index - 1]) / (positions[index] - positions[index - 1]);
    }

    internal void Add(Sample sample, double? seconds = null, bool allowOnset = true)
    {
        double time = seconds ?? samples.Count * period;
        if (!double.IsFinite(time) || (times.Count > 0 && time <= times[^1]))
            throw new InvalidDataException("Telemetry timestamps must be finite and strictly increasing.");
        if (!(sample.LapFraction >= 0 && sample.LapFraction <= 1 && sample.Brake >= 0 && sample.Brake <= 1))
            throw new InvalidDataException($"Sample {samples.Count + 1}: position and pedal must be finite fractions.");

        double position = sample.LapFraction + wraps;
        if (samples.Count > 0)
        {
            double previous = Position;
            bool crossed = position - previous < -.5 && wraps == 0;
            if (crossed)
                position += 1;
            double change = position - previous;
            string? violation = change < -PositionNoise - MeasurementPrecision.Fraction ? "reversed distance" :
                change > MaxStep + MeasurementPrecision.Fraction ? "position gap" :
                position - Origin > (observedLap ? 2 : 1 + MaxStep) + MeasurementPrecision.Fraction ? "lap span exceeded" : null;
            if (violation is not null)
                throw new InvalidDataException(FormattableString.Invariant(
                    $"Sample {samples.Count + 1}: {violation}; unwrapped={position:R}, previous accepted={previous:R}, step={change:R}, origin={Origin:R}, wraps={wraps}."));
            if (crossed) wraps++;
            position = Math.Max(previous, position);
        }

        int index = samples.Count;
        samples.Add(sample);
        positions.Add(position);
        times.Add(time);
        if (position < 1)
            inLapCount++;
        if (observedLap && !allowOnset)
            censoredThrough = position;
        if (!observedLap && position >= Origin + 1)
            return;

        count++;
        if (firstReleased < 0)
        {
            if (sample.Brake < settings.Release)
                firstReleased = index;
            return;
        }

        Feed(index - 1, index, allowOnset);
    }

    internal DetectionResult Complete()
    {
        if (count < 2 || Origin + 1 - positions[count - 1] > MaxStep + MeasurementPrecision.Fraction)
            throw new InvalidDataException("A near-complete lap with samples spanning start/finish is required.");
        if (firstReleased < 0)
            throw new InvalidDataException("No released brake sample. The braking onset cannot be determined.");

        // Finish the circular scan by visiting only the prefix not yet fed through the detector.
        for (int index = count; index <= count + firstReleased; index++)
            Feed(index - 1, index);

        ClosePending();
        if (closed.Count > 1)
        {
            var first = closed[0];
            var last = closed[^1];
            var shiftedStart = Shift(first.Start);
            if (IsBrief(last.End, shiftedStart))
            {
                closed[^1] = new Application(last.Start, Shift(first.End), Math.Max(first.Peak, last.Peak));
                closed.RemoveAt(0);
            }
        }

        var events = closed.Select(ToEvent).OrderBy(e => e.StartFraction).ToArray();
        return new DetectionResult(
            events.Where(e => MeetsMinimum(e.DurationSeconds)).ToArray(),
            events.Where(e => !MeetsMinimum(e.DurationSeconds))
                .Select(e => new RejectedBrakingEvent(e, RejectionReason.BelowMinimumDuration)).ToArray());
    }

    private void Feed(int previousIndex, int index, bool allowOnset = true)
    {
        double from = samples[previousIndex % count].Brake;
        double to = samples[index % count].Brake;
        double fromPosition = positions[previousIndex % count] + previousIndex / count;
        double toPosition = positions[index % count] + index / count;
        double fromTime = observedLap ? times[previousIndex] : previousIndex * period;
        double toTime = observedLap ? times[index] : index * period;

        Crossing Interpolate(double threshold)
        {
            double weight = (threshold - from) / (to - from);
            return new Crossing(fromPosition + weight * (toPosition - fromPosition), previousIndex + weight,
                fromTime + weight * (toTime - fromTime));
        }

        if ((start is null || release is not null) && to >= settings.Start && (allowOnset || start is not null))
        {
            var onset = Interpolate(settings.Start);
            if (release is not { } end || !IsBrief(end, onset))
            {
                ClosePending();
                if (observedLap && onset.Position >= 1)
                    return;
                start = onset;
                peak = 0;
            }
            release = null;
            peak = Math.Max(peak, to);
        }
        else if (start is not null && release is null)
        {
            if (to < settings.Release)
                release = Interpolate(settings.Release);
            else
                peak = Math.Max(peak, to);
        }

        if (release is { } pending && !IsBrief(pending, new Crossing(toPosition, index, toTime)))
            ClosePending();
    }

    private void ClosePending()
    {
        if (start is not { } onset || release is not { } end)
            return;
        closed.Add(new Application(onset, end, peak));
        start = null;
        release = null;
    }

    private bool IsBrief(Crossing end, Crossing onset) =>
        Duration(end, onset) <= settings.MaxGapSeconds + MeasurementPrecision.Seconds;

    private bool MeetsMinimum(double seconds) => seconds + MeasurementPrecision.Seconds >= settings.MinSeconds;

    private Crossing Shift(Crossing crossing) => new(crossing.Position + 1, crossing.Index + count, crossing.Seconds + count * period);

    private double Duration(Crossing start, Crossing end) =>
        observedLap ? end.Seconds - start.Seconds : (end.Index - start.Index) * period;

    private BrakingEvent ToEvent(Application item) => new(
        UnitFraction(item.Start.Position), UnitFraction(item.End.Position),
        Duration(item.Start, item.End), item.Peak, item.End.Position - item.Start.Position);

    internal static double UnitFraction(double position) => position - Math.Floor(position);
}
