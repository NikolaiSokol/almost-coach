using Timed = AlmostCoach.LapDetection.TimedEvent;

namespace AlmostCoach;

// Live comparison only. Keep the detector's individual applications intact.
internal static class BrakeZones
{
    internal static Timed[] Group(LapDetection source, Timed[] raw, double length, double window,
        IReadOnlyList<BrakingEvent>? reference = null)
    {
        List<Timed>? zones = null;
        for (int i = 1; i < raw.Length; i++)
        {
            var first = raw[i - 1];
            var tap = raw[i];
            var a = first.Event;
            var b = tap.Event;
            double gap = (b.StartFraction - a.EndFraction) * length;
            const double halfSecond = .50 + MeasurementPrecision.Seconds;
            if (gap < 0 || gap > 16 + MeasurementPrecision.Metres ||
                a.EndFraction < a.StartFraction || b.EndFraction < b.StartFraction ||
                tap.OnsetIndex <= first.ReleaseIndex ||
                source.TimeAt(tap.OnsetIndex) - source.TimeAt(first.ReleaseIndex) > halfSecond ||
                b.DurationSeconds > halfSecond || b.DurationSeconds + MeasurementPrecision.Seconds >= a.DurationSeconds ||
                b.PeakBrake > .5 * a.PeakBrake ||
                (b.StartFraction - a.StartFraction) * length > window + MeasurementPrecision.Metres)
                continue;

            // Both driver onsets must be inside the same unique reference window.
            // Ready() waits until all onsets in that window have been resolved.
            if (reference != null)
            {
                int candidate = UniqueReference(a);
                if (candidate < 0 || UniqueReference(b) != candidate) continue;
            }

            zones ??= new List<Timed>(raw);
            int index = i - 1 - (raw.Length - zones.Count);
            zones[index] = first with
            {
                ReleaseIndex = tap.ReleaseIndex,
                Event = a with
                {
                    EndFraction = b.EndFraction,
                    SpanFraction = b.EndFraction - a.StartFraction,
                    DurationSeconds = source.TimeAt(tap.ReleaseIndex) - source.TimeAt(first.OnsetIndex)
                }
            };
            zones.RemoveAt(index + 1);
            i++; // Never chain a series of small applications into a single zone.
        }
        return zones?.ToArray() ?? raw;

        int UniqueReference(BrakingEvent item)
        {
            int result = -1;
            for (int j = 0; j < reference!.Count; j++)
            {
                double delta = BrakingComparer.CircularDelta(reference[j].StartFraction, item.StartFraction, length);
                if (Math.Abs(delta) > window + MeasurementPrecision.Metres) continue;
                if (result >= 0) return -1;
                result = j;
            }
            return result;
        }
    }
}
