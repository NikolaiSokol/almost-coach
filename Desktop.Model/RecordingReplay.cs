using AlmostCoach.Iracing;

namespace AlmostCoach.Desktop.Model;

public static class RecordingReplay
{
    public static SessionSummary Open(string path, ReferenceLap reference, Layout? layout, CancellationToken token)
    {
        using var file = new IbtRecording(path);
        var report = Analyze(file.Session, file.Rate, file.Rows(token), reference, layout, token);
        return report with { Ended = File.GetLastWriteTime(path) };
    }

    public static SessionSummary Analyze(LiveSession session, int rate, IEnumerable<DiskFrame> rows,
        ReferenceLap reference, Layout? layout, CancellationToken token)
    {
        if (layout == null && reference.Imported.Claim is { Configuration: { } config } claim)
            layout = new Layout(claim.Track, config);
        var state = new DesktopState();
        if (layout == null || !state.SetReference(reference, layout) || !LiveCoaching.IsCompatible(layout, session))
            throw new InvalidDataException($"Load a matching reference for {session.Layout.Track} · {session.Layout.Configuration}.");
        state.SetBackgroundSummary(true);
        static double Unit(double value) => value is >= -1e-6 and <= 1.000001 ? Math.Clamp(value, 0, 1) : value;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var pedals = new Sample(Unit(row.Fraction), Unit(row.Brake))
            {
                Throttle = Unit(row.Gas) is >= 0 and <= 1 ? Unit(row.Gas) : null
            };
            var frame = new LiveFrame(row.Tick, rate, row.Time, row.Session, row.Lap, pedals, row.Speed,
                row.Driving, row.OnPitRoad, row.InGarage, row.SessionState, row.IsReplay);
            state.Accept(new(new SdkPacket(session, frame, new SdkSnapshot(0, 0, 0, row.Fraction, null)), null, SdkUpdateKind.Data));
        }
        token.ThrowIfCancellationRequested();
        return state.TakeSummary(true)?.Invoke() ??
            throw new InvalidDataException("No complete measured sections or laps in this recording.");
    }
}
