using AlmostCoach;
using AlmostCoach.Desktop.Model;
using AlmostCoach.Iracing;
using System.Text;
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
            i >= 300 && i < 400 ? .6 : 0, i >= 500 ? 1 : 0) { SessionState = 4 };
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

    private static byte[] RecordingHeader(bool overlap)
    {
        (string Name, int Type)[] fields = [
            ("SessionTick", 2), ("SessionTime", 5), ("SessionNum", 2), ("Lap", 2), ("LapDistPct", 4),
            ("SessionState", 2), ("Speed", 4), ("Brake", 4), ("Throttle", 4), ("Lat", 5), ("Lon", 5),
            ("IsOnTrack", 1), ("IsOnTrackCar", 1), ("OnPitRoad", 1)];
        const int table = 144, stride = 128;
        int info = table + fields.Length * 144;
        // Windows-1252 encodes the accented e as one byte. Ignore stale bytes after the first NUL.
        var yaml = Encoding.Latin1.GetBytes("WeekendInfo:\n TrackDisplayName: Circuit privé\n TrackConfigName: Full\n TrackLength: 3 km\n\0\n TrackConfigName: Other");
        int start = info + yaml.Length;
        var bytes = new byte[start + stride];
        void Int(int offset, int value) => BitConverter.TryWriteBytes(bytes.AsSpan(offset), value);
        Int(0, 2); Int(8, 60); Int(16, yaml.Length); Int(20, info); Int(24, fields.Length);
        Int(28, table); Int(36, stride); Int(52, start);
        yaml.CopyTo(bytes, info);
        for (int i = 0; i < fields.Length; i++)
        {
            int pos = table + i * 144;
            Int(pos, fields[i].Type);
            Int(pos + 4, overlap && fields[i].Name == "Throttle" ? (i - 1) * 8 : i * 8);
            Int(pos + 8, 1);
            Encoding.ASCII.GetBytes(fields[i].Name).CopyTo(bytes, pos + 16);
        }
        return bytes;
    }

    internal static (string Name, Action Run)[] Cases =>
    [
        ("Brake duration in a recorded line follows the measured session clock", () =>
        {
            var (s, r, f) = Example(1);
            // The same six brake samples last over 100 ms at 60 Hz but less than 100 ms here.
            var shortPress = f.Select(x => x with { Brake = x.Tick is >= 300 and < 306 ? .6 : 0 }).ToArray();
            var fasterTicks = shortPress.Select(x => x with { Time = x.Time + Math.Clamp(306 - x.Tick, 0, 7) * .005 });
            Check(RecordingReview.Read(s, r, shortPress, 60).Lines.Single().Passes.Single().Events[0] != null);
            Check(RecordingReview.Read(s, r, fasterTicks, 60).Lines.Single().Passes.Single().Events[0] == null);
        }),
        ("Recorded racing lines preserve an isolated repeat away from pedal crossings", () =>
        {
            var (s, r, f) = Example(1);
            var repeat = f.Select(x => x.Tick < 350 ? x with { Time = (x.Tick + 1) / 60d } : x);
            var events = RecordingReview.Read(s, r, repeat, 60).Lines.Single().Passes.Single().Events;
            Check(events[0] is > 299 and < 300 && events[1] == 400);
            var atOnset = f.Select(x => x.Tick < 300 ? x with { Time = (x.Tick + 1) / 60d } : x);
            var censored = RecordingReview.Read(s, r, atOnset, 60).Lines.Single().Passes.Single().Events;
            Check(censored[0] == null && censored[1] == null && censored[2] == 500);
        }),
        ("A second eligible release awaiting merge prevents a single-brake comparison", () =>
        {
            var (s, r, f) = Example(1);
            var rows = f.Select(x => x.Tick is >= 650 and < 699 ? x with { Brake = .5 } : x);
            var pass = RecordingReview.Read(s, r, rows, 60).Lines.Single().Passes.Single();
            Check(pass.Events[0] == null && pass.Events[1] == null && pass.Events[2] != null);
        }),
        ("Braking through a shared exit belongs to the next window, brief taps stay rejected", () =>
        {
            var (s, r, f) = Example(1);
            double? Onset(IEnumerable<DiskFrame> rows) =>
                RecordingReview.Read(s, r, rows, 60).Lines.Single().Passes.Single().Events[0];
            var carry = f.Select(x => x.Tick >= 690 ? x with { Brake = .5 } : x).ToArray();
            var tap = f.Select(x => x.Tick == 697 ? x with { Brake = .5 } : x);
            // The endpoint is the anchor. Preserve its true pedal in the link.
            Check(Onset(tap) is > 299 and < 300);
            var last = carry[^1];
            var marker = PassLink.From(1, new LiveFrame(last.Tick, 60, last.Time, 0, last.Lap,
                new Sample(last.Fraction, last.Brake), last.Speed, true, false, false, 4, false));
            s = s with { Recording = s.Recording! with { Passes = [marker] } };
            Check(Onset(carry) is > 299 and < 300);
            Check(Onset(carry.Select(x => x.Tick < 690 ? x with { Brake = 0 } : x)) == null);
        }),
        ("Missing throttle at pedal pickup cannot shift the comparison to the next sample", () =>
        {
            var (s, r, f) = Example(1);
            var samples = r.Samples.ToArray();
            samples[500] = samples[500] with { Throttle = null };
            var changed = r with { Samples = samples };
            s = s with { Recording = s.Recording! with { Reference = RecordingLink.ReferenceKey(changed) } };
            var line = RecordingReview.Read(s, changed, f, 60).Lines.Single();
            Check(line.Reference.Events[2] == null && line.Reference.Events[3] == null);
            Check(line.Reference.Events[0] != null && line.Passes.Single().Events[2] == 500);
        }),
        ("Overlapping lap times do not select a best lap from an ambiguous pass", () =>
        {
            var (s, r, f) = Example(1);
            var link = s.Recording! with { Finishes = [new(20, 15), new(24, 16)] };
            var line = RecordingReview.Read(s with { Recording = link }, r, f, 60).Lines.Single();
            Check(line.BestIndex == -1 && line.Passes.Single().LapTime == null);
            var unique = link with { Finishes = [new(20, 15)] };
            var valid = RecordingReview.Read(s with { Recording = unique }, r, f, 60).Lines.Single();
            Check(valid.BestIndex == 0 && valid.Passes.Single().LapTime == 15);
        }),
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
                Empty(f.Select(x => x.Tick == 450 ? x with { SessionState = 0 } : x)) &&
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
        ("IBT decodes legacy track names and rejects overlapping brake and throttle fields", () =>
        {
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllBytes(path, RecordingHeader(false));
                using (var valid = new IbtRecording(path))
                    Check(valid.Session.Layout == new Layout("Circuit privé", "Full"));
                File.WriteAllBytes(path, RecordingHeader(true));
                try { using var invalid = new IbtRecording(path); }
                catch (InvalidDataException ex) when (ex.Message.Contains("Throttle")) { return; }
                throw new Exception("Overlapping fields accepted");
            }
            finally { File.Delete(path); }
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
