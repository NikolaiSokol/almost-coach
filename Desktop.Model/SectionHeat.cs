namespace AlmostCoach.Desktop.Model;

public enum SummaryMode { Focus, Pace, Consistency }

public readonly record struct SectionHeat(double? Seconds, bool Limited)
{
    public static SectionHeat For(SectionLoss section, SummaryMode mode)
    {
        int n = section.Attempts;
        double? seconds = mode switch
        {
            SummaryMode.Pace when n >= 1 => section.Delta,
            SummaryMode.Consistency when n >= 3 => section.Spread,
            _ => null
        };
        if (seconds is not double value || !double.IsFinite(value)) return default;
        // Use the displayed precision so a rounded zero never appears as a gain or loss.
        return new(Math.Round(value, 3, MidpointRounding.AwayFromZero), n < (mode == SummaryMode.Pace ? 3 : 6));
    }
}
