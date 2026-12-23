using System.Globalization;

namespace AlmostCoach.Desktop.Model;

public static class CornerReport
{
    public static IEnumerable<string> Csv(IEnumerable<CornerReview> rows)
    {
        yield return "lap,section,start_m,end_m,delta_s,entry_delta_s,mid_delta_s,exit_delta_s,min_kmh,ref_min_kmh,exit_kmh,ref_exit_kmh," +
            "gas10_m,ref_gas10_m,gas95_m,ref_gas95_m,wheel_at_ref95_deg,ref_wheel_at_ref95_deg,gas_at_ref95_pct";
        foreach (var r in rows)
        {
            double?[] cells = [r.Lap, r.Section, r.Start, r.End,
                r.Timing?.Total, r.Timing?.Entry, r.Timing?.Mid, r.Timing?.Exit,
                r.Driver.MinimumKmh, r.Reference.MinimumKmh, r.Driver.ExitKmh, r.Reference.ExitKmh,
                r.Driver10, r.Reference10, r.Driver95, r.Reference95,
                r.DriverAngleAtRef95, r.ReferenceAngleAtRef95, r.DriverGasAtRef95 * 100];
            yield return string.Join(",", cells.Select(v => v?.ToString("0.###", CultureInfo.InvariantCulture)));
        }
    }
}
