using AlmostCoach.Iracing;

namespace AlmostCoach.Desktop.Model;

public readonly record struct LinePoint(double X, double Y, double Brake, double? Gas);
public sealed record LinePass(int Lap, double? LapTime, LinePoint[] Points, double?[] Events)
{
    public CornerTiming? Timing { get; init; }
}

public sealed class DrivingLine
{
    public SectionLoss Section { get; }
    public LinePass Reference { get; }
    public LinePass[] Passes { get; }
    public LinePass? Typical { get; }
    public LinePoint[] Band { get; } = [];
    public int BestIndex { get; }
    public int BestSectionIndex { get; }
    private const int Intervals = 240;
    private const double DistanceRoundoff = 1e-9; // metres, after scaling lap fractions

    private static double Quantile(double[] sorted, double q)
    {
        double index = (sorted.Length - 1) * q;
        int i = (int)index;
        return sorted[i] + (sorted[(int)Math.Ceiling(index)] - sorted[i]) * (index - i);
    }

    private DrivingLine(SectionLoss section, LinePass reference, LinePass[] passes)
    {
        Section = section;
        Reference = reference;
        Passes = passes;
        BestIndex = Array.IndexOf(passes, passes.Where(p => p.LapTime != null).MinBy(p => p.LapTime));
        BestSectionIndex = Array.IndexOf(passes, passes.Where(p => p.Timing != null).MinBy(p => p.Timing!.Total));
        if (passes.Length < 3) return;

        var median = new LinePoint[Intervals + 1];
        Band = new LinePoint[2 * median.Length];
        for (int i = 0; i < median.Length; i++)
        {
            var centre = reference.Points[i];
            var from = reference.Points[Math.Max(0, i - 2)];
            var to = reference.Points[Math.Min(Intervals, i + 2)];
            double length = double.Hypot(to.X - from.X, to.Y - from.Y);
            if (length < .001) { Band = []; return; }
            double nx = (from.Y - to.Y) / length, ny = (to.X - from.X) / length;
            var points = passes.Select(p => p.Points[i]).ToArray();
            var offsets = points.Select(p => (p.X - centre.X) * nx + (p.Y - centre.Y) * ny).Order().ToArray();
            LinePoint At(double q)
            {
                double d = Quantile(offsets, q);
                return centre with { X = centre.X + nx * d, Y = centre.Y + ny * d };
            }
            var gas = points.Select(p => p.Gas).OfType<double>().Order().ToArray();
            median[i] = At(.5) with
            {
                Brake = Quantile(points.Select(p => p.Brake).Order().ToArray(), .5),
                Gas = gas.Length == 0 ? null : Quantile(gas, .5)
            };
            Band[i] = At(.1);
            Band[Band.Length - 1 - i] = At(.9);
        }

        var events = new double?[4];
        for (int i = 0; i < events.Length; i++)
        {
            var positions = passes.Select(p => p.Events[i]).OfType<double>().Order().ToArray();
            if (positions.Length >= 3 && positions.Length > passes.Length / 2)
                events[i] = Quantile(positions, .5);
        }
        Typical = new(0, null, median, events);
    }

    // During sampling X/Y are longitude/latitude. Project both traces from one common origin.
    internal static DrivingLine? Create(SessionSummary summary, Lap reference, SectionLoss section, LinePass[] passes)
    {
        var samples = reference.FromStartLine().SkipWhile(p => p.LapFraction * summary.LengthMetres < section.Start - 120)
            .TakeWhile(p => p.LapFraction * summary.LengthMetres <= section.End + 6).ToArray();
        var target = SamplePass(section, samples, summary.LengthMetres, reference.SamplePeriodSeconds, 0, null);
        if (target == null) return null;
        var origin = target.Points[0];
        double scale = 111195 * Math.Cos(double.DegreesToRadians(origin.Y));
        void Project(LinePass pass)
        {
            for (int i = 0; i < pass.Points.Length; i++)
            {
                var p = pass.Points[i];
                pass.Points[i] = p with { X = (p.X - origin.X) * scale, Y = (origin.Y - p.Y) * 111195 };
            }
        }
        Project(target);
        foreach (var pass in passes) Project(pass);
        // Reject mismatched coordinates rather than shifting or scaling one lap to fit the other.
        passes = passes.Where(pass => pass.Points.Select((p, i) =>
            double.Hypot(p.X - target.Points[i].X, p.Y - target.Points[i].Y)).All(d => d <= 50)).ToArray();
        return passes.Length == 0 ? null : new(section, target, passes);
    }

    internal static LinePass? FromRecording(SectionLoss section, Queue<DiskFrame> frames, double length,
        int rate, double? seconds)
    {
        var data = frames.SkipWhile(p => p.Fraction * length < section.Start - 120)
            .TakeWhile(p => p.Fraction * length <= section.End + 6).ToArray();
        if (data.Length < 2) return null;
        var samples = data.Select(p => new Sample(p.Fraction, Math.Clamp(p.Brake, 0, 1))
        {
            Latitude = p.Lat, Longitude = p.Lon,
            Throttle = p.Gas is >= -1e-6 and <= 1.000001 ? Math.Clamp(p.Gas, 0, 1) : null
        }).ToArray();
        return SamplePass(section, samples, length, 1d / rate, data[^1].Lap, seconds,
            data.Select(p => p.Time).ToArray());
    }

    // Passes already have consecutive ticks in one lap. Reproduce the live clock's
    // midpoint only inside a nominal bracket with no pedal threshold crossing.
    private static bool ResolveClock(Sample[] rows, double[] times, double period)
    {
        for (int i = 1; i < times.Length; i++)
        {
            if (times[i] != times[i - 1]) continue;
            if (i < 2 || i + 1 == times.Length ||
                !LiveCoaching.CanBridgeClockStep(rows[i - 1], rows[i], times[i - 1] - times[i - 2], period) ||
                !LiveCoaching.CanBridgeClockStep(rows[i], rows[i + 1], times[i + 1] - times[i], period)) return false;
            times[i] += (times[i + 1] - times[i]) / 2;
            if (!(times[i] > times[i - 1] && times[i] < times[i + 1])) return false;
        }
        return true;
    }

    private static LinePass? SamplePass(SectionLoss section, Sample[] rows,
        double length, double period, int lap, double? seconds, double[]? timestamps = null)
    {
        double D(int index) => rows[index].LapFraction * length;
        if (rows.Length < 2 || D(0) > section.Start || D(rows.Length - 1) < section.End ||
            section.End <= section.Start) return null;
        // The brake detector uses extra rows on either side. Only the samples
        // bracketing the plotted interval need continuous GPS coverage.
        int j = 0;
        while (j + 1 < rows.Length && D(j) < section.Start && D(j + 1) <= section.Start) j++;
        for (int i = 0; i < rows.Length; i++)
        {
            double gap = i == 0 ? 0 : D(i) - D(i - 1);
            if (gap < 0 || gap > 5 + DistanceRoundoff) return null;
            if (i < j || (i > j && D(i - 1) >= section.End)) continue;
            var p = rows[i];
            if (p.Latitude is not (>= -90 and <= 90) || p.Longitude is not (>= -180 and <= 180)) return null;
            if (i == j) continue;
            var prev = rows[i - 1];
            double dx = (p.Longitude.Value - prev.Longitude!.Value) * 111195 * Math.Cos(double.DegreesToRadians(p.Latitude.Value));
            double dy = (p.Latitude.Value - prev.Latitude!.Value) * 111195;
            if (double.Hypot(dx, dy) > 2 * gap + 1) return null;
        }

        var points = new LinePoint[Intervals + 1];
        for (int i = 0; i <= Intervals; i++)
        {
            double d = i == Intervals ? section.End : section.Start + (section.End - section.Start) * i / Intervals;
            while (j + 2 < rows.Length && D(j + 1) < d) j++;
            var a = rows[j];
            var b = rows[j + 1];
            double t = D(j + 1) > D(j) ? Math.Clamp((d - D(j)) / (D(j + 1) - D(j)), 0, 1) : 0;
            double Mix(double x, double y) => x + (y - x) * t;
            double? gas = t == 0 ? a.Throttle : t == 1 ? b.Throttle : a.Throttle + (b.Throttle - a.Throttle) * t;
            points[i] = new(Mix(a.Longitude!.Value, b.Longitude!.Value), Mix(a.Latitude!.Value, b.Latitude!.Value),
                Mix(a.Brake, b.Brake), gas);
        }

        var events = new double?[4];
        if (timestamps == null || ResolveClock(rows, timestamps, period))
        {
            var detection = BrakingDetector.DetectSegment(rows, period, timestamps);
            // The lead-in can include the previous corner. Attribute a press by
            // its release in this section, never by a carry into the next one.
            bool InWindow(double fraction) => fraction * length >= section.Start && fraction * length < section.End;
            var brakes = detection.Closed.Where(b => InWindow(b.EndFraction)).ToArray();
            bool unresolved = detection.PendingRelease is double pending && InWindow(pending);
            if (brakes.Length == 1 && !unresolved)
            {
                var brake = brakes[0];
                events[0] = brake.StartFraction * length;
                int release = Array.FindIndex(rows, p => p.LapFraction >= brake.EndFraction);
                for (int i = release; i >= 0 && i < rows.Length && D(i) <= section.End && rows[i].Brake < .05; i++)
                    if (rows[i].Brake == 0) { events[1] = D(i); break; }
            }
        }

        // Last sustained lift, then 10% held for 10 m. Never look into the next corner for full gas.
        double? start = null;
        int anchor = -1;
        for (int i = 0; i < rows.Length && D(i) <= section.End; i++)
        {
            // A gap can hide the first pickup or another lift. Keep GPS and braking,
            // but never compare a later throttle sample as though it were the first.
            if (D(i) >= section.Start && rows[i].Throttle == null)
                return new(lap, seconds, points, events);
            if (D(i) < section.Start || rows[i].Throttle is not <= .05) start = null;
            else if (D(i) - (start ??= D(i)) >= 5 - DistanceRoundoff) anchor = i;
        }
        if (anchor >= 0)
        {
            int first = anchor + 1;
            for (int i = first; i < rows.Length && D(i) <= section.End; i++)
            {
                if (rows[i].Throttle is not >= .10) first = i + 1;
                else if (D(i) - D(first) >= 10 - DistanceRoundoff)
                {
                    events[2] = D(first);
                    for (int k = first; k < rows.Length && D(k) <= section.End; k++)
                        if (rows[k].Throttle >= .9999) { events[3] = D(k); break; }
                    break;
                }
            }
        }
        return new(lap, seconds, points, events);
    }
}
