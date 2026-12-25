namespace AlmostCoach;

// Short summaries keep post-drive review independent of the visible widgets.
// All distances are measured from the same section entry, angles in degrees.
public sealed record CornerReview(int Lap, int Section, double Start, double End,
    CornerSpeeds Driver, CornerSpeeds Reference, double? Driver10, double? Reference10,
    double? Driver95, double? Reference95, double? DriverAngleAtRef95, double? ReferenceAngleAtRef95,
    double? DriverGasAtRef95)
{
    public CornerTiming? Timing { get; init; }

    public static CornerReview Measure(int lap, CornerResult result)
    {
        var gas = result.Throttle;
        (int Low, int High) Find(bool driver)
        {
            double Value(int i) => driver ? gas[i].Driver : gas[i].Reference;
            // Anchor on the last sustained lift. Ignore short downshift blips.
            int anchor = -1, start = 0;
            for (int i = 0; i < gas.Count; i++)
            {
                if (Value(i) > .05) start = i + 1;
                else if (gas[i].Metres - gas[start].Metres >= 5 - MeasurementPrecision.Metres) anchor = i;
            }
            if (anchor < 0) return (-1, -1);
            int Sustained(double threshold)
            {
                int first = anchor;
                for (int i = anchor; i < gas.Count; i++)
                {
                    if (Value(i) < threshold) first = i + 1;
                    else if (gas[i].Metres - gas[first].Metres >= 10 - MeasurementPrecision.Metres) return first;
                }
                return -1;
            }
            return (Sustained(.10), Sustained(.95));
        }
        var d = Find(true);
        var r = Find(false);
        double? Distance(int i) => i >= 0 ? gas[i].Metres : null;
        var wheel = r.High >= 0 && result.Steering.Count == gas.Count ? result.Steering[r.High] : null;
        return new(lap, result.Window.Number, result.Window.EntryMetres, result.Window.ExitMetres,
            result.Driver, result.Reference, Distance(d.Low), Distance(r.Low), Distance(d.High), Distance(r.High),
            wheel?.Driver, wheel?.Reference, r.High >= 0 ? gas[r.High].Driver : null) { Timing = result.Timing };
    }
}
