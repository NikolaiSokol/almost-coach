namespace AlmostCoach;

public sealed record CornerWindow(int Number, double EntryMetres, double ExitMetres);
public sealed record CornerSpeeds(double MinimumKmh, double ExitKmh)
{
    public double? MinimumMetres { get; init; }
}
public sealed record TracePoint(double Metres, double Driver, double Reference);
public sealed record CornerTiming(double Entry, double Mid, double Exit)
{
    public double Total => Entry + Mid + Exit;
}
public sealed record CornerResult(CornerWindow Window, CornerSpeeds Driver, CornerSpeeds Reference,
    IReadOnlyList<TracePoint> Throttle, IReadOnlyList<TracePoint> Steering)
{
    public CornerTiming? Timing { get; init; }
}

// Windows come entirely from the reference. Live yaw and braking are never used
// to move the measurement points to fit a particular driver's line.
public sealed class CornerAnalysis
{
    private readonly record struct Point(double X, double V, double? Gas, double? Wheel, double? Time);
    private sealed record Section(CornerWindow Window, Point[] Reference);
    private readonly List<Section> sections = [];
    private readonly List<Point> observed = [];
    private readonly double length;
    private int next;
    private Point? previous;
    public IReadOnlyList<CornerWindow> Windows => sections.Select(s => s.Window).ToArray();

    public CornerAnalysis(Lap lap, double lengthMetres)
    {
        length = lengthMetres;
        var samples = lap.FromStartLine();
        if (samples.Count < 3 || !double.IsFinite(length) || length <= 0 ||
            !double.IsFinite(lap.SamplePeriodSeconds) || lap.SamplePeriodSeconds <= 0) return;
        var points = new List<Point>();
        var angles = new List<double> { 0 };
        foreach (var sample in samples)
        {
            double x = sample.LapFraction * length;
            if (sample.SpeedMps is not double v || !double.IsFinite(v) || v < 0 ||
                sample.YawRate is not double yaw || !double.IsFinite(yaw)) return;
            points.Add(new(Math.Max(x, points.Count == 0 ? 0 : points[^1].X), v, sample.Throttle, sample.SteeringRadians,
                points.Count * lap.SamplePeriodSeconds));
            angles.Add(angles[^1] + yaw * lap.SamplePeriodSeconds);
        }

        // Smooth yaw over +/- 150 ms. Reject small course corrections using
        // both peak angular speed and total signed heading change.
        int radius = (int)Math.Clamp(Math.Round(.15 / lap.SamplePeriodSeconds), 1, points.Count);
        var turns = new List<(double Start, double End)>();
        int start = 0, direction = 0;
        double peak = 0;
        for (int i = 0; i <= points.Count; i++)
        {
            int lo = Math.Max(0, i - radius), hi = Math.Min(points.Count, i + radius + 1);
            double yaw = i == points.Count ? 0 : (angles[hi] - angles[lo]) / ((hi - lo) * lap.SamplePeriodSeconds);
            int sign = Math.Abs(yaw) >= .085 ? Math.Sign(yaw) : 0;
            if (sign != direction)
            {
                if (direction != 0 && start > 0 && i < points.Count && peak >= .14 &&
                    Math.Abs(angles[i] - angles[start]) >= .32 && points[i].X - points[start].X >= 18)
                    turns.Add((points[start].X, points[i].X));
                start = i;
                direction = sign;
                peak = 0;
            }
            peak = Math.Max(peak, Math.Abs(yaw));
        }

        int cursor = 0;
        for (int i = 0; i < turns.Count; i++)
        {
            var (a, b) = turns[i];
            double entry = Math.Max(a - 20, i == 0 ? points[0].X : (turns[i - 1].End + a) / 2);
            double exit = Math.Min(b + 30, i + 1 == turns.Count ? points[^1].X : (b + turns[i + 1].Start) / 2);
            while (cursor + 1 < points.Count && points[cursor + 1].X < entry) cursor++;
            int end = cursor;
            while (end < points.Count && points[end].X < exit) end++;
            if (end >= points.Count || exit <= entry) continue;
            var reference = points.GetRange(cursor, end - cursor + 1).ToArray();
            if (HasGap(reference)) continue;
            sections.Add(new(new(sections.Count + 1, entry, exit), reference));
        }
    }

    public void Reset()
    {
        next = 0;
        previous = null;
        observed.Clear();
    }

    public CornerResult? Add(double fraction, double speedMps, double? throttle, double? steeringRadians = null,
        double? sessionTime = null)
    {
        if (next >= sections.Count) return null;
        if (!double.IsFinite(speedMps) || speedMps < 0 || !(fraction is >= 0 and <= 1))
        {
            Reset();
            return null;
        }
        var point = new Point(fraction * length, speedMps, throttle, steeringRadians, sessionTime);
        var last = previous;
        previous = point;
        if (last is not Point p) return null;
        if (point.X < p.X) { previous = p; return null; }
        // Never interpolate across missing track coverage. Start searching for
        // the next complete section from this new anchor on the following tick.
        if (point.X - p.X > MaxGap)
        {
            observed.Clear();
            return null;
        }
        if (observed.Count == 0)
            while (next < sections.Count && p.X > sections[next].Window.EntryMetres) next++;
        if (next >= sections.Count || point.X < sections[next].Window.EntryMetres) return null;
        if (observed.Count == 0) observed.Add(p);
        observed.Add(point);
        var section = sections[next];
        if (point.X < section.Window.ExitMetres) return null;
        var result = Compare(section, observed);
        observed.Clear();
        next++;
        // Adjacent sections can share an interpolated boundary.
        if (next < sections.Count && point.X >= sections[next].Window.EntryMetres)
        {
            observed.Add(p);
            observed.Add(point);
        }
        return result;
    }

    private const double MaxGap = 5;
    private static bool HasGap(Point[] points)
    {
        for (int i = 1; i < points.Length; i++)
            if (points[i].X - points[i - 1].X > MaxGap) return true;
        return false;
    }

    private static Point At(IReadOnlyList<Point> points, double x, ref int index)
    {
        while (index + 1 < points.Count - 1 && points[index + 1].X < x) index++;
        var a = points[index];
        var b = points[index + 1];
        double t = b.X == a.X ? 0 : (x - a.X) / (b.X - a.X);
        return new(x, a.V + (b.V - a.V) * t, a.Gas + (b.Gas - a.Gas) * t,
            a.Wheel + (b.Wheel - a.Wheel) * t, a.Time + (b.Time - a.Time) * t);
    }

    // Interpolate crossing times independently. Driver and reference clocks
    // may have different origins and sampling intervals.
    private static CornerTiming? Timing(Section section, List<Point> driver)
    {
        double previous = double.NegativeInfinity;
        foreach (var p in driver)
        {
            if (p.Time is not double t || !double.IsFinite(t) || t <= previous) return null;
            previous = t;
        }
        var w = section.Window;
        int di = 0, ri = 0;
        Span<double> offsets = stackalloc double[4];
        for (int i = 0; i <= 3; i++)
        {
            double x = i == 3 ? w.ExitMetres : w.EntryMetres + (w.ExitMetres - w.EntryMetres) * i / 3;
            offsets[i] = At(driver, x, ref di).Time!.Value - At(section.Reference, x, ref ri).Time!.Value;
        }
        return new(offsets[1] - offsets[0], offsets[2] - offsets[1], offsets[3] - offsets[2]);
    }

    private static CornerResult Compare(Section section, List<Point> driver)
    {
        var window = section.Window;
        double start = window.EntryMetres, end = window.ExitMetres;
        CornerSpeeds Speeds(IReadOnlyList<Point> points)
        {
            int index = 0;
            double minimum = At(points, start, ref index).V;
            double position = start;
            double exit = At(points, end, ref index).V;
            foreach (var point in points)
                if (point.X >= start && point.X <= end && point.V < minimum)
                    (minimum, position) = (point.V, point.X);
            return new(Math.Min(minimum, exit) * 3.6, exit * 3.6) { MinimumMetres = exit < minimum ? end : position };
        }

        var trace = new List<TracePoint>();
        var steering = new List<TracePoint>();
        static bool Valid(Point p) => p.Gas is >= 0 and <= 1;
        static bool HasWheel(Point p) => p.Wheel is double angle && double.IsFinite(angle);
        bool gas = driver.TrueForAll(Valid) && Array.TrueForAll(section.Reference, Valid);
        bool wheel = driver.TrueForAll(HasWheel) && Array.TrueForAll(section.Reference, HasWheel);
        if (gas || wheel)
        {
            int di = 0, ri = 0;
            int count = (int)Math.Clamp(Math.Ceiling(end - start), 1, 600);
            for (int i = 0; i <= count; i++)
            {
                double x = i == count ? end : start + (end - start) * i / count;
                var d = At(driver, x, ref di);
                var r = At(section.Reference, x, ref ri);
                if (gas) trace.Add(new(x - start, d.Gas!.Value, r.Gas!.Value));
                if (wheel) steering.Add(new(x - start, double.RadiansToDegrees(d.Wheel!.Value),
                    double.RadiansToDegrees(r.Wheel!.Value)));
            }
        }
        return new(window, Speeds(driver), Speeds(section.Reference), trace, steering) { Timing = Timing(section, driver) };
    }
}
