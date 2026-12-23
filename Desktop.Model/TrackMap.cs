namespace AlmostCoach.Desktop.Model;

public enum DistanceUnit { Kilometres, Miles, Percent }
public readonly record struct MapPoint(double Metres, double X, double Y);

public static class TrackMap
{
    // Local projection, then keep at most 1200 intervals in the saved summary.
    // Only the reference supplies geometry. Drop incomplete or broken routes.
    public static MapPoint[] Build(Lap lap, double length)
    {
        if (!(length > 0 && double.IsFinite(length)) || lap.Samples.Count == 0) return [];
        var samples = lap.FromStartLine();
        var first = samples[0];
        if (first.Latitude is not double lat || first.Longitude is not double lon) return [];
        double scale = Math.Cos(double.DegreesToRadians(lat));
        var route = new List<MapPoint>();
        foreach (var sample in samples)
        {
            double m = sample.LapFraction * length;
            if (sample.Latitude is not double y || sample.Longitude is not double x ||
                !(y is >= -90 and <= 90 && x is >= -180 and <= 180 && sample.LapFraction is >= 0 and <= 1)) return [];
            var p = new MapPoint(m, (x - lon) * scale * 111195, (lat - y) * 111195);
            if (route.Count > 0)
            {
                var prev = route[^1];
                double gap = m - prev.Metres;
                if (gap < -1 || gap > Math.Max(20, length / 100) ||
                    double.Hypot(p.X - prev.X, p.Y - prev.Y) > gap * 3 + 15) return [];
                if (gap <= 0) continue;
            }
            route.Add(p);
        }
        if (route.Count < 3 || route[0].Metres > length * .01 || route[^1].Metres < length * .99 ||
            double.Hypot(route[^1].X, route[^1].Y) > Math.Max(40, length * .03)) return [];
        double width = route.Max(p => p.X) - route.Min(p => p.X);
        double height = route.Max(p => p.Y) - route.Min(p => p.Y);
        if (Math.Min(width, height) < 1) return [];
        int index = 0;
        int n = Math.Min(route.Count - 1, 1200);
        var points = new MapPoint[n + 1];
        for (int i = 0; i <= n; i++)
        {
            var p = Interpolate(route, i * length / n, ref index);
            points[i] = height > width ? new(p.Metres, p.Y, -p.X) : p;
        }
        return points;
    }

    public static MapPoint Interpolate(IReadOnlyList<MapPoint> route, double metres, ref int index)
    {
        while (index + 2 < route.Count && route[index + 1].Metres < metres) index++;
        var a = route[index];
        var b = route[index + 1];
        double t = Math.Clamp((metres - a.Metres) / (b.Metres - a.Metres), 0, 1);
        return new(metres, a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y));
    }
}
