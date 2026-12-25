using AlmostCoach;
using AlmostCoach.Desktop.Model;
using AlmostCoach.Iracing;
using System.IO.MemoryMappedFiles;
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

    private static byte[] RecordingHeader(bool overlap, bool includeFlags = false)
    {
        (string Name, int Type)[] fields = [
            ("SessionTick", 2), ("SessionTime", 5), ("SessionNum", 2), ("Lap", 2), ("LapDistPct", 4),
            ("SessionState", 2), ("Speed", 4), ("Brake", 4), ("Throttle", 4), ("Lat", 5), ("Lon", 5),
            ("IsOnTrack", 1), ("IsOnTrackCar", 1), ("OnPitRoad", 1)];
        if (includeFlags) fields = [.. fields, ("IsInGarage", 1), ("IsReplayPlaying", 1)];
        const int table = 144, stride = 128;
        int info = table + fields.Length * 144;
        // Windows-1252 encodes the accented e as one byte. Ignore stale bytes after the first NUL.
        var yaml = Encoding.Latin1.GetBytes("WeekendInfo:\n TrackDisplayName: Circuit privé\n TrackConfigName: Full\n TrackLength: 3 km\n\0\n TrackConfigName: Other");
        int start = info + yaml.Length;
        var bytes = new byte[start + stride];
        void Int(int offset, int value) => BitConverter.TryWriteBytes(bytes.AsSpan(offset), value);
        Int(0, 2); Int(4, 1); Int(8, 60); Int(16, yaml.Length); Int(20, info); Int(24, fields.Length);
        Int(28, table); Int(32, 1); Int(36, stride); Int(52, start);
        bytes[start + 11 * 8] = bytes[start + 12 * 8] = 1;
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
        ("SDK rejects aliased channels, rows and metadata even at in-bounds offsets", () =>
        {
            var bytes = RecordingHeader(false, includeFlags: true);
            using var mapping = MemoryMappedFile.CreateNew(null, bytes.Length);
            using var view = mapping.CreateViewAccessor();
            view.WriteArray(0, bytes, 0, bytes.Length);
            Check(new SdkReader(view).Read()!.Frame.IsOnTrack);
            void Reject(int offset, int value)
            {
                view.WriteArray(0, bytes, 0, bytes.Length);
                view.Write(offset, value);
                try { new SdkReader(view).Read(); }
                catch (InvalidDataException) { return; }
                throw new Exception("Accepted overlapping SDK layout");
            }
            Reject(144 + 7 * 144 + 4, 6 * 8 + 2); // Brake overlaps Speed
            Reject(144 + 8 * 144 + 4, 7 * 8);     // Throttle aliases Brake
            Reject(52, 144);
            Reject(52, BitConverter.ToInt32(bytes, 20));
            Reject(20, 144);
        }),
        ("Ambiguous Monza metadata cannot trigger the blank configuration fallback", () =>
        {
            const string track = "\uFEFFWeekendInfo:\n TrackDisplayName: Autodromo Nazionale Monza\n TrackName: monza full\n TrackConfigName: \"\"\n";
            Check(SessionMetadata.Parse(track).Layout.Configuration == "Grand Prix");
            Check(!SessionMetadata.Parse(track + " TrackConfigName: Junior\n").Layout.IsComplete);
            Check(!SessionMetadata.Parse(track + "WeekendInfo:\n TrackConfigName: Junior\n").Layout.IsComplete);
        }),
        ("IBT preserves pit, garage and replay flags and treats absent throttle as missing", () =>
        {
            string path = Path.GetTempFileName();
            try
            {
                var bytes = RecordingHeader(false, includeFlags: true);
                bytes[144 + 8 * 144 + 16] = 0; // remove the optional throttle descriptor
                int start = BitConverter.ToInt32(bytes, 52);
                DiskFrame Read(int channel)
                {
                    bytes[start + channel * 8] = 1;
                    File.WriteAllBytes(path, bytes);
                    bytes[start + channel * 8] = 0;
                    using var recording = new IbtRecording(path);
                    return recording.Rows(default).Single();
                }
                Check(Read(13) is { Driving: false, OnPitRoad: true, IsReplay: false, InGarage: false });
                Check(Read(14) is { Driving: false, OnPitRoad: false, IsReplay: false, InGarage: true });
                Check(Read(15) is { Driving: false, OnPitRoad: false, IsReplay: true, InGarage: false });
                Check(double.IsNaN(Read(13).Gas));
            }
            finally { File.Delete(path); }
        }),
        ("Offline replay rearms same-lap attempts only on live pit or garage entry", () =>
        {
            var (_, r, frames) = Example(2);
            var reference = r with { Samples = r.Samples.Select((p, i) => p with
                { SpeedMps = 60, YawRate = i is >= 300 and < 430 ? .45 : 0 }).ToArray() };
            var track = new Layout("Track", "Full");
            int Attempts(DiskFrame boundary)
            {
                var rows = frames.Take(601).Append(boundary).Concat(frames.Skip(601));
                return RecordingReplay.Analyze(new(track, 1000, null, "Car", 1, 2), 60, rows,
                    new(new(reference, null), "lap.csv"), track, default).Attempts;
            }
            var off = frames[600] with { Tick = 701, Time = 701d / 60, Driving = false };
            Check(Attempts(off) == 1 && Attempts(off with { OnPitRoad = true }) == 2);
            Check(Attempts(off with { InGarage = true }) == 2 &&
                Attempts(off with { InGarage = true, IsReplay = true }) == 1);
        }),
        ("Missing driver throttle preserves GPS, timings, braking and typical lines", () =>
        {
            var (s, r, f) = Example(3);
            var link = s.Recording!;
            s = s with { Recording = link with { Passes = link.Passes.Select(p =>
                p with { Timing = new(.1, .2, 0) }).ToArray() } };
            var rows = f.Select(x => x.Tick % 1000 == 500 ? x with { Gas = double.NaN } : x);
            var line = RecordingReview.Read(s, r, rows, 60).Lines.Single();
            Check(line.Passes.Length == 3 && line.Passes.All(p => p.Events[0] != null &&
                p.Events[2] == null && p.Events[3] == null && p.Timing != null));
            Check(line.Typical is { } typical && typical.Events[2] == null &&
                typical.Points.Any(p => p.Gas == null) && typical.Points.Any(p => p.Gas == 1));
        }),
        ("A clock restart cannot attach a different lap's time to a GPS pass", () =>
        {
            var (s, r, f) = Example(1);
            var finish = new FinishLink(20, 15) { Lap = 2 };
            s = s with { Recording = s.Recording! with { Finishes = [finish] } };
            var line = RecordingReview.Read(s, r, f, 60).Lines.Single();
            Check(line.Passes.Single().Lap == 1 && line.Passes.Single().LapTime == null && line.BestIndex == -1);
        }),
        ("One finish interval cannot supply two attempts at the same section", () =>
        {
            var (s, r, f) = Example(2);
            s = s with { Recording = s.Recording! with { Finishes = [new(32, 30)] } };
            var line = RecordingReview.Read(s, r, f, 60).Lines.Single();
            Check(line.BestIndex == -1 && line.Passes.Length == 2 && line.Passes.All(p => p.LapTime == null));
            var subset = RecordingReview.Read(s, r, f.Take(601), 60).Lines.Single();
            Check(subset.Passes.Single().LapTime == null);
        }),
        ("Offline replay preserves the measured timing of a partial GPS pass", () =>
        {
            var (_, r, frames) = Example(1);
            var reference = r with { Samples = r.Samples.Select((p, i) => p with
                { SpeedMps = 60, YawRate = i is >= 300 and < 430 ? .45 : 0 }).ToArray() };
            var rows = frames.Select(f => f with { Time = f.Time * 1.03 }).ToArray();
            var track = new Layout("Track", "Full");
            var summary = RecordingReplay.Analyze(new(track, 1000, null, "Car", 0, 0), 60, rows,
                new(new(reference, null), "lap.csv"), track, default);
            var saved = JsonSerializer.Deserialize<SessionSummary>(JsonSerializer.Serialize(summary))!;
            var line = RecordingReview.Read(saved, reference, rows, 60).Lines.Single();
            var timing = line.Passes.Single().Timing;
            Check(line.BestIndex == -1 && line.BestSectionIndex == 0 && timing is { Total: > 0 });
            Check(timing!.Total == line.Section.Delta && timing.Entry == line.Section.MedianEntry &&
                timing.Mid == line.Section.MedianMid && timing.Exit == line.Section.MedianExit);
        }),
        ("Best section follows the reset attempt anchor independently of fastest full lap", () =>
        {
            var (s, r, f) = Example(3);
            var link = s.Recording!;
            CornerTiming[] times = [new(.3, .2, -.1), new(-.3, .1, .1), new(.05, .01, 0)];
            var markers = link.Passes.Select((p, i) => p with { Timing = times[i] }).Reverse().ToArray();
            s = s with { Recording = link with { Passes = markers, Finishes = [new(20, 15), new(55, 16)] } };
            var saved = JsonSerializer.Deserialize<SessionSummary>(JsonSerializer.Serialize(s))!;
            var line = RecordingReview.Read(saved, r, f, 60).Lines.Single();
            Check(line.Passes.All(p => p.Lap == 1) && line.Passes.Select(p => p.Timing).SequenceEqual(times));
            Check(line.BestIndex == 0 && line.BestSectionIndex == 1 && line.Passes[1].LapTime == null);
            Check(line.Typical is { Timing: null } && line.Reference.Timing == null);
            // Losing the fastest pass's GPS must not transfer its timing to another attempt.
            var subset = RecordingReview.Read(saved, r, f.Where(x => x.Tick != 1450), 60).Lines.Single();
            Check(subset.Passes.Length == 2 && subset.Passes[subset.BestSectionIndex].Timing == times[2]);
        }),
        ("Conflicting timings cannot turn the same publication frame into separate passes", () =>
        {
            var (s, r, f) = Example(1);
            var marker = s.Recording!.Passes.Single();
            var link = s.Recording with { Passes = [marker with { Timing = new(.2, 0, 0) },
                marker with { Timing = new(-.1, 0, 0) }] };
            Check(RecordingReview.Read(s with { Recording = link }, r, f, 60).Lines.Count == 0);
        }),
        ("Legacy summaries retain GPS and best lap without invented section timings", () =>
        {
            var (s, r, f) = Example(1);
            s = s with { Recording = s.Recording! with { Finishes = [new(20, 15)] } };
            var json = JsonSerializer.Serialize(s, new JsonSerializerOptions
                { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
            var line = RecordingReview.Read(JsonSerializer.Deserialize<SessionSummary>(json)!, r, f, 60).Lines.Single();
            Check(line.Passes.Single().Timing == null && line.BestIndex == 0 && line.BestSectionIndex == -1);
            Check(line.Section is { MedianEntry: null, MedianMid: null, MedianExit: null });
        }),
        ("Section total and phase medians are computed independently across timed attempts", () =>
        {
            CornerReview Pass(CornerTiming? t) => new(1, 1, 10, 20, new(70, 90), new(75, 95),
                null, null, null, null, null, null, null) { Timing = t };
            var s = SessionSummary.Create(default, "Track", "Car", "Name", null, [],
                [Pass(new(.5, .25, .125)), Pass(new(.25, .5, -.5)), Pass(new(-.5, .75, .25)), Pass(null)]);
            Check(s.Sections.Single() is { Attempts: 3, Delta: .5, MedianEntry: .25, MedianMid: .5,
                MedianExit: .125, Phase: "Mid", PhaseDelta: .5 });
        }),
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
            Check(Empty(f.Append(f[^1] with { Lat = double.NaN })));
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
