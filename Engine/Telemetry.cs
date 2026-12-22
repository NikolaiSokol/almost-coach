namespace AlmostCoach;

public readonly record struct Sample(double LapFraction, double Brake);
public sealed record Lap(IReadOnlyList<Sample> Samples, double SamplePeriodSeconds);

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
