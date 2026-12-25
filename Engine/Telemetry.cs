namespace AlmostCoach;

// Only for round-off at inclusive boundaries. These are much smaller than
// the telemetry resolution and do not define the allowed sensor noise.
internal static class MeasurementPrecision
{
    internal const double Metres = 1e-9;
    internal const double Fraction = 1e-14;
    internal const double Seconds = 1e-10;
}

public readonly record struct Sample(double LapFraction, double Brake)
{
    public double? SpeedMps { get; init; }
    public double? Throttle { get; init; }
    public double? YawRate { get; init; }
    public double? SteeringRadians { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
}
public sealed record Lap(IReadOnlyList<Sample> Samples, double SamplePeriodSeconds)
{
    // Corner windows and maps need a linear traversal. Keep the original order
    // for circular brake detection and never sort away backwards movement.
    public IReadOnlyList<Sample> FromStartLine()
    {
        for (int i = 1; i < Samples.Count; i++)
        {
            if (Samples[i - 1].LapFraction - Samples[i].LapFraction <= .5) continue;
            // As in LapDetection, the traversal ends when the unwrapped position
            // reaches the export origin again. Even a short prefix before it is real.
            double finish = 1 + Samples[0].LapFraction;
            return Samples.Skip(i).TakeWhile(s => 1 + s.LapFraction < finish)
                .Concat(Samples.Take(i)).ToArray();
        }
        return Samples;
    }
}

public sealed record Layout(string Track, string Configuration)
{
    public bool IsComplete => !string.IsNullOrWhiteSpace(Track) && !string.IsNullOrWhiteSpace(Configuration);

    public bool Matches(Layout other) =>
        string.Equals(Track.Trim(), other.Track.Trim(), StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Configuration.Trim(), other.Configuration.Trim(), StringComparison.OrdinalIgnoreCase);
}

public sealed record FilenameClaim(string Driver, string Car, string Track, string? Configuration,
    TimeSpan LapTime, string ExportId)
{
    public bool AgreesWith(Layout layout) =>
        string.Equals(Track, layout.Track.Trim(), StringComparison.OrdinalIgnoreCase) &&
        (Configuration is null ||
         string.Equals(Configuration, layout.Configuration.Trim(), StringComparison.OrdinalIgnoreCase));
}

public sealed record ImportedLap(Lap Telemetry, FilenameClaim? Claim);
