namespace AlmostCoach;

// Owned by one coach. A segment may outlive its lap while a release settles,
// so only reference data (never the driver detector or published IDs) is shared.
internal sealed class BrakingReference
{
    private readonly LapDetection scan;
    private readonly DetectionResult detected;
    private readonly LapDetection.TimedEvent[] applications;
    private Zones? cached;

    internal Lap Lap { get; }
    internal DetectionSettings Detection { get; }
    internal Sample[] Evidence { get; }
    internal sealed record Zones(double Length, double? GroupingWindow, DetectionResult Result,
        string[] Ids, IReadOnlyList<BrakeTracePoint>[] Traces);

    internal BrakingReference(Lap lap, DetectionSettings settings)
    {
        Detection = settings;
        scan = BrakingDetector.Scan(lap, settings);
        detected = scan.Complete();
        applications = scan.Accepted(complete: true);
        Evidence = scan.EvidenceSamples.OrderBy(sample => sample.LapFraction).ToArray();
        Lap = new(scan.Samples, lap.SamplePeriodSeconds);
    }

    // The SDK length can change on reconnect. Keep only the last scaling.
    internal Zones ForTrack(double length, double? groupingWindow)
    {
        if (cached != null && cached.Length == length && cached.GroupingWindow == groupingWindow)
            return cached;

        var zones = groupingWindow is double window
            ? BrakeZones.Group(scan, applications, length, window) : applications;
        var result = zones.Length == applications.Length ? detected
            : detected with { Accepted = zones.Select(z => z.Event).ToArray() };
        var ids = new string[zones.Length];
        int raw = 0;
        for (int i = 0; i < zones.Length; i++)
        {
            // Grouping preserves the first onset and its original reference ID.
            while (applications[raw].OnsetIndex != zones[i].OnsetIndex) raw++;
            ids[i] = FormattableString.Invariant($"R{raw + 1:00}");
        }
        return cached = new(length, groupingWindow, result, ids, zones.Select(scan.Trace).ToArray());
    }
}
