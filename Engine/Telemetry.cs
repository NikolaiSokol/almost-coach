namespace AlmostCoach;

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
            // Some exports already cover the entire lap before a trailing sample.
            if (1 - Samples[i - 1].LapFraction + Samples[0].LapFraction <= LapDetection.MaxStep)
                return Samples.Take(i).ToArray();
            return Samples.Skip(i).Concat(Samples.Take(i)).ToArray();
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
