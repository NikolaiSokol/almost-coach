using System.Text.Json;

namespace AlmostCoach.Desktop.Model;

public sealed record SectionLoss(int Section, int Attempts, int Slower, double Delta, string Phase,
    double PhaseDelta, double ExitKmh, double MinimumKmh, double Spread, double? Trend)
{
    public double Start { get; init; }
    public double End { get; init; }
    public double? Marker { get; init; }
    public double? MedianEntry { get; init; }
    public double? MedianMid { get; init; }
    public double? MedianExit { get; init; }
}

public sealed record SessionSummary(DateTimeOffset Ended, string Track, string Car, string Reference,
    double? ReferenceSeconds, int Laps, double? Best, double? Potential, int Attempts, SectionLoss[] Sections)
{
    public RecordingLink? Recording { get; init; }
    public double LengthMetres { get; init; }
    public MapPoint[] Route { get; init; } = [];
    public SectionLoss[] RecurringLosses() => Sections
        .Where(x => x.Attempts >= 3 && x.Delta >= .0005 && x.Slower * 2 > x.Attempts)
        .OrderByDescending(x => x.Delta).ThenBy(x => x.Section).Take(3)
        .OrderBy(x => x.Marker ?? x.Start).ThenBy(x => x.Section).ToArray();

    public string Location(SectionLoss loss, DistanceUnit unit) => loss.Marker is double m && LengthMetres > 0
        ? unit switch
        {
            DistanceUnit.Miles => FormattableString.Invariant($"{m / 1609.344:F2} mi"),
            DistanceUnit.Percent => FormattableString.Invariant($"{100 * m / LengthMetres:F1}%"),
            _ => FormattableString.Invariant($"{m / 1000:F2} km")
        } : $"#{loss.Section}";

    public static SessionSummary Create(DateTimeOffset ended, string track, string car, string reference,
        double? referenceSeconds, MeasuredLap[] laps, CornerReview[] corners, double length = 0, Lap? lap = null)
    {
        static double Median(IEnumerable<double> values)
        {
            var sorted = values.Order().ToArray();
            return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
        }
        var sections = corners.Where(c => c.Timing != null).GroupBy(c => c.Section).Select(group =>
        {
            var times = group.Select(c => c.Timing!).ToArray();
            double median = Median(times.Select(t => t.Total));
            // Phase medians are independent and need not add up to the median total.
            double entry = Median(times.Select(t => t.Entry));
            double mid = Median(times.Select(t => t.Mid));
            double exit = Median(times.Select(t => t.Exit));
            var phase = new[] { ("Entry", entry), ("Mid", mid), ("Exit", exit) }.MaxBy(p => p.Item2);
            return new SectionLoss(group.Key, times.Length, times.Count(t => t.Total > 0), median,
                phase.Item2 > 0 ? phase.Item1 : "—", Math.Max(0, phase.Item2),
                Median(group.Select(c => c.Driver.ExitKmh - c.Reference.ExitKmh)),
                Median(group.Select(c => c.Driver.MinimumKmh - c.Reference.MinimumKmh)),
                Median(times.Select(t => Math.Abs(t.Total - median))),
                times.Length < 6 ? null : Median(times.TakeLast(3).Select(t => t.Total)) -
                    Median(times.TakeLast(6).Take(3).Select(t => t.Total)))
            {
                Start = group.First().Start, End = group.First().End, Marker = group.First().Reference.MinimumMetres,
                MedianEntry = entry, MedianMid = mid, MedianExit = exit
            };
        }).OrderByDescending(s => s.Delta).ThenBy(s => s.Section).ToArray();
        return new(ended, track, car, reference, referenceSeconds, laps.Length,
            laps.Length == 0 ? null : laps.Min(l => l.Seconds),
            laps.Length < 2 ? null : laps.Min(l => l.First) + laps.Min(l => l.Second) + laps.Min(l => l.Third),
            sections.Sum(s => s.Attempts), sections)
        {
            LengthMetres = length, Route = lap == null ? [] : TrackMap.Build(lap, length)
        };
    }
}

public sealed class SummaryStore(string folder)
{
    private readonly string path = Path.Combine(folder, "session-summary.json");
    public bool HasSavedSummary => File.Exists(path);
    private readonly string preference = Path.Combine(folder, "summary-enabled.txt");
    private readonly string unitPath = Path.Combine(folder, "summary-unit.txt");
    public DistanceUnit LoadUnit(DistanceUnit fallback = DistanceUnit.Kilometres)
    {
        try
        {
            if (File.Exists(unitPath) && Enum.TryParse<DistanceUnit>(File.ReadAllText(unitPath), out var unit) &&
                Enum.IsDefined(unit)) return unit;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return fallback;
    }

    public void SaveUnit(DistanceUnit unit)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(unitPath, unit.ToString());
    }
    public bool Enabled
    {
        get
        {
            if (!File.Exists(preference)) return true;
            return bool.TryParse(File.ReadAllText(preference), out bool enabled) && enabled;
        }
    }
    public SessionSummary? Load()
    {
        if (!Enabled || !File.Exists(path)) return null;
        var saved = JsonSerializer.Deserialize<SessionSummary>(File.ReadAllText(path));
        return saved is { Sections: not null } && saved.Sections.All(s => s != null) ? saved : null;
    }

    public void Save(SessionSummary? summary)
        => WriteAtomic(path, JsonSerializer.Serialize(summary));

    public void Enable() => WriteAtomic(preference, bool.TrueString);

    public bool Disable()
    {
        // Commit the opt-out even if another program holds the report open.
        WriteAtomic(preference, bool.FalseString);
        try { File.Delete(path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private void WriteAtomic(string destination, string text)
    {
        Directory.CreateDirectory(folder);
        string temp = destination + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, destination, true);
        }
        finally { File.Delete(temp); }
    }

}
