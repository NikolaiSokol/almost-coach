using AlmostCoach;
using AlmostCoach.Desktop.Model;
using AlmostCoach.Iracing;
using System.Text.Json;

internal static class RecordingTests
{
    private static void Check(bool condition)
    {
        if (!condition) throw new Exception("Unexpected racing line result");
    }

    private static (SessionSummary Summary, Lap Reference, DiskFrame[] Frames) Example(int count)
    {
        DiskFrame Row(int i, int attempt) => new(attempt * 1000 + i, 0, 1, (attempt * 1000 + i) / 60d,
            true, i / 1000d, 60, 35 + i / 111195d, 130 + attempt / 91000d,
            i >= 300 && i < 400 ? .6 : 0, i >= 500 ? 1 : 0);
        var reference = new Lap(Enumerable.Range(0, 1000).Select(i => Row(i, 0))
            .Select(f => new Sample(f.Fraction, f.Brake)
                { Latitude = f.Lat, Longitude = f.Lon, Throttle = f.Gas }).ToArray(), 1d / 60);
        var frames = Enumerable.Range(0, count).SelectMany(n =>
            Enumerable.Range(100, 601).Select(i => Row(i, n))).ToArray();
        var markers = frames.Where(f => f.Fraction == .7).Select(f => PassLink.From(1,
            new LiveFrame(f.Tick, 60, f.Time, 0, f.Lap, new Sample(f.Fraction, f.Brake), f.Speed,
                true, false, false, 4, false))).ToArray();
        var summary = new SessionSummary(default, "Track", "Car", "Name", null, 0, null, null, count,
            [new SectionLoss(1, count, 0, 0, "", 0, 0, 0, 0, null) { Start = 250, End = 700 }])
        {
            LengthMetres = 1000,
            Recording = new(0, 0, 0, RecordingLink.ReferenceKey(reference), markers, [])
        };
        return (JsonSerializer.Deserialize<SessionSummary>(JsonSerializer.Serialize(summary))!, reference, frames);
    }

    internal static (string Name, Action Run)[] Cases =>
    [
        ("Repeated lap numbers retain distinct GPS passes and a median with spread", () =>
        {
            var (s, r, f) = Example(3);
            var line = RecordingReview.Read(s, r, f, 60).Lines.Single();
            Check(line.Passes.Length == 3 && line.BestIndex == -1);
            Check(line.Typical!.Points[120].X is > .99 and < 1.01);
            Check(line.Band.Min(p => p.X) > .19 && line.Band.Max(p => p.X) < 1.81);
            Check(line.Typical.Events[0] is > 299 and < 300 && line.Typical.Events[1] == 400 &&
                line.Typical.Events[2] == 500 && line.Typical.Events[3] == 500);
        }),
        ("Two passes allow lap review only and a partial throttle stays partial", () =>
        {
            var (s, r, f) = Example(2);
            var line = RecordingReview.Read(s, r, f.Select(x => x with { Gas = x.Gas * .75 }), 60).Lines.Single();
            Check(line.Typical == null && line.Passes.All(p => p.Events[2] == 500 && p.Events[3] == null));
        }),
        ("GPS review rejects a duplicate anchor, wrong frame, session or location", () =>
        {
            var (s, r, f) = Example(1);
            bool Empty(IEnumerable<DiskFrame> rows) => RecordingReview.Read(s, r, rows, 60).Lines.Count == 0;
            Check(Empty(f.Concat(f)) && Empty(f.Select(x => x with { Speed = 59 })) &&
                Empty(f.Select(x => x with { Session = 1 })) && Empty(f.Select(x => x with { Lon = 131 })));
        }),
        ("Dropped frames, pit visits and missing GPS break section coverage", () =>
        {
            var (s, r, f) = Example(1);
            bool Empty(IEnumerable<DiskFrame> rows) => RecordingReview.Read(s, r, rows, 60).Lines.Count == 0;
            Check(Empty(f.Where(x => x.Tick != 450)) &&
                Empty(f.Select(x => x.Tick == 450 ? x with { Driving = false } : x)) &&
                Empty(f.Select(x => x.Tick == 450 ? x with { Lat = double.NaN } : x)));
        }),
        ("A stale reference is rejected before opening any recording", () =>
        {
            var (s, r, _) = Example(1);
            try { RecordingReview.Load(s with { Recording = s.Recording! with { Reference = "other" } }, r, [], default); }
            catch (InvalidDataException e) when (e.Message.Contains("original reference")) { return; }
            throw new Exception("Wrong reference accepted");
        }),
        ("Truncated disk telemetry fails safely and releases the file", () =>
        {
            string path = Path.GetTempFileName();
            try
            {
                using var file = new IbtRecording(path);
                throw new Exception("Truncated recording accepted");
            }
            catch (EndOfStreamException) { }
            finally { File.Delete(path); }
        })
    ];
}
