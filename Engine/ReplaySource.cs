using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace AlmostCoach;

public interface ITelemetrySource
{
    double SamplePeriodSeconds { get; }
    IAsyncEnumerable<Sample> ReadAsync(CancellationToken cancellationToken = default);
}

public sealed class CsvReplaySource : ITelemetrySource
{
    private readonly string path;
    private readonly double? speed;

    // A null speed delivers all samples deterministically without wall-clock delay.
    public CsvReplaySource(string path, double sampleRateHz = 60, double? speed = null)
    {
        if (speed is double rate && (!double.IsFinite(rate) || rate <= 0))
            throw new ArgumentOutOfRangeException(nameof(speed), "Playback speed must be finite and positive.");
        this.path = path;
        this.speed = speed;
        SamplePeriodSeconds = Garage61.SamplePeriod(sampleRateHz);
    }

    public double SamplePeriodSeconds { get; }

    public async IAsyncEnumerable<Sample> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        long started = Stopwatch.GetTimestamp();
        long index = 0;
        using var rows = Garage61.ReadSamples(path).GetEnumerator();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!rows.MoveNext())
                yield break;
            if (speed is double rate)
            {
                double dueSeconds = index * SamplePeriodSeconds / rate;
                double wait = dueSeconds - Stopwatch.GetElapsedTime(started).TotalSeconds;
                while (wait > 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait, .001, 1)), cancellationToken);
                    wait = dueSeconds - Stopwatch.GetElapsedTime(started).TotalSeconds;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            yield return rows.Current;
            index++;
        }
    }
}
