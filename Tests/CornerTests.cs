using AlmostCoach;
using AlmostCoach.Desktop.Model;
using AlmostCoach.Iracing;
using System.Text;

internal static class CornerTests
{
    private static readonly Layout Track = new("Example", "Full");
    private static readonly LiveSession Session = new(Track, 1000, null, "Car", 0, 0);
    private static readonly Lap Reference = new(Enumerable.Range(0, 1000)
        .Select(i => new Sample(i / 1000d, 0)
        {
            YawRate = i is >= 250 and < 340 ? .45 : i is >= 360 and < 450 ? -.45 : 0,
            SteeringRadians = double.DegreesToRadians(i - 300),
            SpeedMps = 20 + Math.Abs(i - 300) / 10d, Throttle = i / 1000d
        }).ToArray(), 1d / 60);

    private static LiveFrame Frame(int tick, int x) => new(tick, 60, tick / 60d, 0, x / 1000,
        new Sample(x % 1000 / 1000d, 0) { Throttle = x % 1000 / 1000d, SteeringRadians = -.5 }, 60, true, false, false, 4, false);
    private static LiveCoaching Coach() => new(Reference, Track);

    private static DrivingLine? ReadLine(int? gpsJump = null, int? missingThrottle = null)
    {
        var reference = Reference with { Samples = Reference.Samples.Select((s, i) => s with
        {
            Latitude = 45 + i / 111195d, Longitude = 3, Throttle = i == missingThrottle ? null : s.Throttle
        }).ToArray() };
        var frames = reference.Samples.Take(441).Select((p, i) => new DiskFrame(i, 0, 0, i / 60d, true,
            p.LapFraction, 60, p.Latitude!.Value, i == gpsJump ? 4 : 3, 0, .5) { SessionState = 4 });
        var summary = new SessionSummary(default, "Track", "Car", "Name", null, 0, null, null, 1,
            [new SectionLoss(1, 1, 0, 0, "", 0, 0, 0, 0, null) { Start = 200, End = 440 }])
        {
            LengthMetres = 1000,
            Recording = new(0, 0, 0, RecordingLink.ReferenceKey(reference), [PassLink.From(1, Frame(440, 440))], [])
        };
        return RecordingReview.Read(summary, reference, frames, 60).Lines.SingleOrDefault();
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new Exception("Corner assertion failed");
    }

    internal static (string Name, Action Run)[] Cases =>
    [
        ("Offline recording reconstructs measured sections without a connected simulator", () =>
        {
            var rows = Enumerable.Range(0, 2000).Select(i => new DiskFrame(i, 0, i / 1000, i / 60d, true,
                i % 1000 / 1000d, 60, 35, 130, 0, .5) { SessionState = 4 });
            var report = RecordingReplay.Analyze(Session, 60, rows, new(new(Reference, null), "lap.csv"), Track, default);
            Check(report.Attempts > 0 && report.Recording!.Passes.Length == report.Attempts);
        }),
        ("Offline recording rejects incompatible track before reading samples", () =>
        {
            try { RecordingReplay.Analyze(Session, 60, [], new(new(Reference, null), "lap.csv"), new("Other", "Full"), default); }
            catch (InvalidDataException ex) when (ex.Message.Contains("matching reference")) { return; }
            throw new Exception("Missing compatibility check");
        }),
        ("Pace reports a single pass, fades two and uses rounded signs", () =>
        {
            var x = new SectionLoss(1, 0, 0, -.0004, "Entry", 0, 0, 0, 0, null);
            SectionHeat Pace(int count) => SectionHeat.For(x with { Attempts = count }, SummaryMode.Pace);
            Check(Pace(0).Seconds == null);
            Check(Pace(1) == new SectionHeat(0, true) && Pace(2).Limited);
            x = x with { Delta = -.042 };
            Check(Pace(3) == new SectionHeat(-.042, false));
        }),
        ("Consistency starts at three and loses limited status at six passes per section", () =>
        {
            var x = new SectionLoss(1, 1, 0, .2, "Entry", 0, 0, 0, .072, null);
            SectionHeat Spread(int count) => SectionHeat.For(x with { Attempts = count }, SummaryMode.Consistency);
            Check(Spread(1).Seconds == null && Spread(2).Seconds == null);
            Check(Spread(3) == new SectionHeat(.072, true) && Spread(5).Limited);
            Check(Spread(6) == new SectionHeat(.072, false));
        }),
        ("Repeated attempts on one lap count separately and incomplete timings are ignored", () =>
        {
            CornerReview Pass(int section, double? delta) => new(1, section, 0, 100, new(70, 90), new(75, 95),
                null, null, null, null, null, null, null) { Timing = delta.HasValue ? new(delta.Value, 0, 0) : null };
            var summary = SessionSummary.Create(default, "Track", "Car", "Ref", null, [],
                [Pass(1, .1), Pass(1, .2), Pass(1, 2), Pass(2, .01), Pass(2, null)]);
            var first = summary.Sections.Single(x => x.Section == 1);
            var second = summary.Sections.Single(x => x.Section == 2);
            Check(summary.Attempts == 4 && summary.Laps == 0 && summary.RecurringLosses().Single() == first);
            Check(SectionHeat.For(first, SummaryMode.Consistency) == new SectionHeat(.1, true));
            Check(SectionHeat.For(first, SummaryMode.Pace) == new SectionHeat(.2, false));
            Check(SectionHeat.For(second, SummaryMode.Consistency).Seconds == null);
            Check(SectionHeat.For(second, SummaryMode.Pace).Limited);
        }),
        ("Offline simulator restarts split summaries but pits, stalls and identified reconnects keep them", () =>
        {
            foreach (var mode in new[] { "offline", "pit", "stall", "online" })
            {
                var session = mode == "online" ? Session with { SessionId = 123, SubSessionId = 456 } : Session;
                var state = new DesktopState();
                state.SetReference(new(new(Reference, null), "lap.csv"), Track);
                state.SetBackgroundSummary(true);
                void Send(LiveFrame f) => state.Accept(new(new SdkPacket(session, f,
                    new SdkSnapshot(0,0,0,f.Pedals.LapFraction,null)), null, SdkUpdateKind.Data));
                for (int i = 100; i <= 2010; i++) Send(Frame(i,i));
                if (mode == "pit") Send(Frame(2011,2011) with { OnPitRoad = true });
                else state.Accept(new(null, null, mode == "stall" ? SdkUpdateKind.Stalled : SdkUpdateKind.Disconnected));
                Check(state.TakeSummary(true)!() is { Laps: 1, Attempts: 4 });
                for (int i = 100; i < 380; i++) Send(mode == "offline" ? Frame(i,i) : Frame(2000+i,2000+i));
                var review = state.TakeSummary(true)!();
                Check(mode == "offline" ? review is { Laps: 0, Attempts: 1, Best: null }
                    : review is { Laps: 1, Attempts: 5 });
            }
        }),
        ("Forward teleport invalidates lap timing and permits the next clean lap", () =>
        {
            var coach = Coach();
            var session = Session with { TrackLengthMetres = 5751 };
            var completed = new List<MeasuredLap>();
            int tick = 0;
            for (int m = 5500; m <= 17254; m++)
            {
                if (m > 8600 && m < 8621) continue;
                var frame = Frame(++tick, m) with { Lap = m / 5751, Pedals = new((m % 5751) / 5751d, 0) };
                var result = coach.Add(session, frame);
                if (m == 8621) Check(result is { State: LiveState.ContinuityLost, Continuity.Check: "ForwardJump" });
                if (result.CompletedLap != null) completed.Add(result.CompletedLap);
            }
            Check(completed.Count == 1 && Math.Abs(completed[0].Seconds - 5751d / 60) < 1e-8);
        }),
        ("Background-only summary warns about brake-only references and clears warning on reimport", () =>
        {
            var state = new DesktopState();
            var old = Reference with { Samples = Reference.Samples.Select(x => new Sample(x.LapFraction, x.Brake)).ToArray() };
            state.SetReference(new(new(old, null), "old.csv"), Track);
            state.SetBrakingEnabled(false);
            state.SetBackgroundSummary(true);
            state.Accept(new(new SdkPacket(Session, Frame(100,100), new SdkSnapshot(0,0,0,.1,null)), null, SdkUpdateKind.Data));
            Check(state.Snapshot().CornerNotice?.Contains("reimport") == true);
            Check(state.Snapshot().SummaryStatus.Contains("Lap times only"));
            state.SetReference(new(new(Reference, null), "new.csv"), Track);
            Check(state.Snapshot().CornerNotice == null && !state.Snapshot().SummaryStatus.Contains("Lap times only"));
        }),
        ("Cyclic CSV order preserves reference turns, map and timing on both sides of the seam", () =>
        {
            var gps = Reference.Samples.Select(s => s with
            {
                Latitude = 45 + .001 * Math.Sin(s.LapFraction * Math.Tau),
                Longitude = 3 + .002 * Math.Cos(s.LapFraction * Math.Tau)
            }).ToArray();
            var normal = Reference with { Samples = gps };
            var original = new CornerAnalysis(normal, 1000);
            var map = TrackMap.Build(normal, 1000);
            Check(map.Length > 0 && original.Windows.Count == 2);
            foreach (var start in new[] { 0, 3, 300, 950 })
            foreach (var overlap in new[] { 0, 2 })
            {
                var rows = gps.Skip(start).Concat(gps.Take(start)).Concat(gps.Skip(start).Take(overlap)).ToArray();
                var rotated = normal with { Samples = rows };
                BrakingDetector.Detect(rotated);
                var analysis = new CornerAnalysis(rotated, 1000);
                Check(analysis.Windows.SequenceEqual(original.Windows));
                Check(TrackMap.Build(rotated, 1000).SequenceEqual(map));
                Check(rotated.FromStartLine().SequenceEqual(gps));
                int count = 0;
                for (int i = 0; i < gps.Length; i++)
                    if (analysis.Add(i / 1000d, 60, null, sessionTime: i / 60d) is { } r)
                    {
                        Check(Math.Abs(r.Timing!.Total) < 1e-8);
                        count++;
                    }
                Check(count == 2);
            }
        }),
        ("A repeated export prefix with missing yaw cannot erase measured corners", () =>
        {
            var samples = Reference.Samples;
            var rotated = Reference with { Samples = [.. samples.Skip(300), .. samples.Take(300),
                new(.300, 0), new(.301, 0)] };
            BrakingDetector.Detect(rotated);
            Check(new CornerAnalysis(rotated, 1000).Windows.SequenceEqual(new CornerAnalysis(Reference, 1000).Windows));
            Check(rotated.FromStartLine().SequenceEqual(samples));
            Check(rotated.Samples[0] == samples[300] && rotated.Samples[^1].YawRate == null);
        }),
        ("Summary preference survives a locked report and missing report independently", () =>
        {
            var dir = Directory.CreateTempSubdirectory();
            try
            {
                var store = new SummaryStore(dir.FullName);
                store.Enable();
                Check(new SummaryStore(dir.FullName).Enabled && store.Load() == null);
                store.Save(SessionSummary.Create(DateTimeOffset.Now, "Track", "Car", "Ref", 90, [], []));
                if (OperatingSystem.IsWindows())
                {
                    using var locked = File.Open(Path.Combine(dir.FullName, "session-summary.json"),
                        FileMode.Open, FileAccess.Read, FileShare.Read);
                    Check(!store.Disable());
                    var restarted = new SummaryStore(dir.FullName);
                    Check(!restarted.Enabled && restarted.Load() == null);
                }
                Check(store.Disable() && !store.Enabled);
            }
            finally { dir.Delete(true); }
        }),
        ("Background analysis requires opt-in and compatible reference but no widgets", () =>
        {
            var state = new DesktopState();
            state.SetBrakingEnabled(false);
            void Drive(LiveSession session, int start, int end)
            {
                for (int i = start; i < end; i++)
                    state.Accept(new(new SdkPacket(session, Frame(i, i),
                        new SdkSnapshot(0,0,0,0,null)), null, SdkUpdateKind.Data));
            }
            state.SetBackgroundSummary(true);
            Drive(Session, 100, 500);
            state.SetReference(new(new(Reference, null), "lap.csv"), Track);
            Drive(Session with { Layout = new("Example", "Short") }, 500, 1500);
            Check(!state.Snapshot().HasSummaryData && state.TakeSummary(true) == null);
            Drive(Session, 1500, 2400);
            Check(state.Snapshot() is { Running: false, CanToggle: false, HasSummaryData: true, Breakdown: null });
            Check(state.TakeSummary(true)!() is { Attempts: 1, Laps: 0 });
            Drive(Session, 2400, 3100);
            state.SetBackgroundSummary(false);
            Check(state.TakeSummary()!() is { Attempts: 2, Laps: 1 });
            Drive(Session, 3100, 4500);
            Check(state.TakeSummary(true) == null);
        }),
        ("Overlay toggles preserve background lap timing, counts and shutdown summary", () =>
        {
            var state = new DesktopState();
            state.SetReference(new(new(Reference, null), "lap.csv"), Track);
            state.SetBackgroundSummary(true);
            state.SetModuleEnabled(OverlayModule.Breakdown, true);
            for (int i = 100; i <= 2100; i++)
            {
                if (i == 1150 || i == 1400) state.Toggle();
                if (i == 1399) Check(state.Snapshot().Breakdown != null);
                if (i == 1400) Check(state.Snapshot() is { Running: false, Breakdown: null });
                state.Accept(new(new SdkPacket(Session, Frame(i, i),
                    new SdkSnapshot(0,0,0,0,null)), null, SdkUpdateKind.Data));
            }
            state.Shutdown();
            Check(state.TakeSummary()!() is { Attempts: 4, Laps: 1 });
        }),
        ("Turning off background keeps an open overlay active, changing reference resets timing", () =>
        {
            var state = new DesktopState();
            state.SetReference(new(new(Reference, null), "one.csv"), Track);
            state.SetBackgroundSummary(true);
            for (int i = 100; i <= 2100; i++)
            {
                if (i == 1100) state.SetReference(new(new(Reference, null), "two.csv"), Track);
                if (i == 1200) state.Toggle();
                if (i == 1300) state.SetBackgroundSummary(false);
                state.Accept(new(new SdkPacket(Session, Frame(i, i),
                    new SdkSnapshot(0,0,0,0,null)), null, SdkUpdateKind.Data));
            }
            Check(state.Snapshot().Running);
            Check(state.TakeSummary(true)!() is { Reference: "two.csv", Attempts: 2, Laps: 0 });
        }),
        ("Summary selects the three biggest recurring losses before sorting by lap position", () =>
        {
            SectionLoss Loss(int id, double delta) => new(id, 4, 3, delta, "Mid", delta, 0, 0, 0, null)
                { Marker = id * 100 };
            var summary = new SessionSummary(DateTimeOffset.Now, "Track", "Car", "Ref", null, 0, null, null, 20,
                [Loss(4, .461), Loss(1, .1), Loss(3, .348), Loss(2, .278), Loss(5, .8) with { Slower = 2 }]);
            Check(summary.RecurringLosses().Select(x => x.Section).SequenceEqual([2, 3, 4]));
        }),
        ("Map uses optional valid GPS pairs and ignores wrap after finish", () =>
        {
            var csv = "LapDistPct,Brake,Lat,Lon\n0,0,45,3\n0.1,0,NaN,300";
            var parsed = Garage61.ReadTelemetry(new MemoryStream(Encoding.UTF8.GetBytes(csv)));
            Check(parsed.Samples[0] is { Latitude: 45, Longitude: 3 });
            Check(parsed.Samples[1] is { Latitude: null, Longitude: null });
            Check(TrackMap.Build(Reference, 1000).Length == 0);
            var gps = Enumerable.Range(0, 2001).Select(i => new Sample(i / 2000d, 0)
            {
                Latitude = 45 + .001 * Math.Sin(i * Math.PI / 1000),
                Longitude = 3 + .002 * Math.Cos(i * Math.PI / 1000)
            }).ToArray();
            var map = TrackMap.Build(new([.. gps, new Sample(.001, 0)], .016), 1000);
            Check(map.Length == 1201 && map[0].Metres == 0 && map[^1].Metres == 1000);
            int index = 0;
            var point = TrackMap.Interpolate(map, 500.1, ref index);
            Check(point.X < -300 && Math.Abs(point.Y) < 1);
            gps[300] = gps[300] with { Longitude = 4 };
            Check(TrackMap.Build(new(gps, .016), 1000).Length == 0);
        }),
        ("Reference minimum locates loss in all units and survives summary restore", () =>
        {
            var analysis = new CornerAnalysis(Reference, 1000);
            CornerResult? result = null;
            for (int i = 100; i < 380; i++)
                result = analysis.Add(i / 1000d, 20 + Math.Abs(i - 320), null, sessionTime: i / 60d) ?? result;
            Check(result!.Driver.MinimumMetres == 320 && result.Reference.MinimumMetres == 300);
            var summary = SessionSummary.Create(DateTimeOffset.Now, "Test", "car", "ref", null,
                [], [CornerReview.Measure(1, result)], 1000, Reference) with { Route = [new(0,0,0), new(1000,1,1)] };
            var dir = Directory.CreateTempSubdirectory();
            try
            {
                var store = new SummaryStore(dir.FullName);
                store.Save(summary);
                var saved = store.Load()!;
                var loss = saved.Sections.Single();
                Check(loss.Start < 300 && loss.End > 300 && saved.Route.Length == 2);
                Check(saved.Location(loss, store.LoadUnit()) == "0.30 km");
                Check(saved.Location(loss, DistanceUnit.Miles) == "0.19 mi");
                Check(saved.Location(loss, DistanceUnit.Percent) == "30.0%");
                store.SaveUnit(DistanceUnit.Miles);
                store.Disable();
                Check(new SummaryStore(dir.FullName).LoadUnit() == DistanceUnit.Miles);
            }
            finally { dir.Delete(true); }
        }),
        ("Session lap splits exclude initial partial laps, dropped ticks and pit laps", () =>
        {
            var coach = Coach();
            var laps = new List<MeasuredLap>();
            for (int i = 100; i <= 5010; i++)
            {
                if (i == 2400) continue;
                var update = coach.Add(Session, Frame(i, i) with { OnPitRoad = i == 3200 });
                if (update.CompletedLap is not { } lap) continue;
                Check(i is 2000 or 5000);
                laps.Add(lap);
                Check(Math.Abs(lap.Seconds - 1000d / 60) < 1e-8);
                Check(Math.Abs(lap.First - lap.Third) < 1e-8 && Math.Abs(lap.Second - lap.Third) < 1e-8);
            }
            Check(laps.Count == 2);
        }),
        ("Summary stays quiet on continuity loss and checkpoints once on stop, pits or disconnect", () =>
        {
            var state = new DesktopState();
            state.SetReference(new(new(Reference, null), "lap.csv"), Track);
            state.Toggle();
            void Send(LiveFrame f, LiveSession? session = null) => state.Accept(new(new SdkPacket(session ?? Session, f,
                new SdkSnapshot(0,0,0,f.Pedals.LapFraction,null)), null, SdkUpdateKind.Data));
            for (int i = 100; i < 380; i++) Send(Frame(i, i));
            Send(Frame(400,400));
            Check(state.TakeSummary() == null);
            Send(Frame(401,401) with { OnPitRoad = true });
            var summary = state.TakeSummary()!();
            Check(summary is { Attempts: 1, Laps: 0, Best: null, Potential: null });
            Send(Frame(402,402) with { OnPitRoad = true });
            Check(state.TakeSummary() == null);
            for (int i = 403; i <= 2010; i++) Send(Frame(i, i));
            state.Toggle();
            Check(state.TakeSummary()!() is { Laps: 1, Attempts: 3, Potential: null });
            state.Toggle();
            for (int i = 2100; i < 2380; i++) Send(Frame(i, i), Session with { SessionId = 2 });
            state.Accept(new(null, null, SdkUpdateKind.Disconnected));
            Check(state.TakeSummary()!() is { Laps: 0, Attempts: 1 });
            state.Shutdown();
            Check(state.TakeSummary() == null);
        }),
        ("Summary measures typical time, recent trend and best full-lap splits", () =>
        {
            var rows = new[] { .4, .5, 8, .2, .3, .4 }.Select(d => new CornerReview(1, 2, 0, 60,
                new(100, 130), new(110, 132), null, null, null, null, null, null, null)
                { Timing = new(0, d, 0) }).ToArray();
            var summary = SessionSummary.Create(DateTimeOffset.Now, "track", "car", "ref", 88,
                [new(30, 30, 33), new(32, 29, 30)], [.. rows, rows[0] with { Timing = null }]);
            Check(summary is { Laps: 2, Best: 91, Potential: 89, Attempts: 6 });
            var s = summary.Sections.Single();
            Check(s is { Delta: .4, Slower: 6, Phase: "Mid", ExitKmh: -2, MinimumKmh: -10 });
            Check(Math.Abs(s.Trend!.Value + .2) < 1e-8);
        }),
        ("Summary defaults on, replaces one aggregate and respects an explicit opt-out after restart", () =>
        {
            var dir = Directory.CreateTempSubdirectory();
            try
            {
                var store = new SummaryStore(dir.FullName);
                Check(store.Enabled && store.Load() == null);
                store.Save(null);
                Check(store.Enabled && store.Load() == null);
                var summary = SessionSummary.Create(DateTimeOffset.Now, "track", "car", "ref", 88, [new(30, 30, 33)], []);
                store.Save(summary);
                store.Save(summary with { Car = "New car" });
                Check(new SummaryStore(dir.FullName).Load() is { Car: "New car", Best: 93 });
                Check(dir.GetFiles().Length == 1);
                store.Disable();
                Check(!store.Enabled && store.Load() == null);
                Check(!new SummaryStore(dir.FullName).Enabled);
                store.Enable();
                Check(new SummaryStore(dir.FullName).Enabled);
            }
            finally { dir.Delete(true); }
        }),
        ("Breakdown uses independent clocks and interpolated distance thirds", () =>
        {
            var c = new CornerAnalysis(Reference, 1000);
            var w = c.Windows[0];
            double third = (w.ExitMetres - w.EntryMetres) / 3;
            CornerResult? result = null;
            for (double x = 100.25; x < 380; x += 1.25)
            {
                double Ramp(double start) => Math.Clamp((x - start - 4) / 12, 0, 1);
                double t = 500 + x / 60 + .060 * Ramp(w.EntryMetres) - .036 * Ramp(w.EntryMetres + third);
                result = c.Add(x / 1000, 60, null, sessionTime: t) ?? result;
            }
            var time = result!.Timing!;
            Check(Math.Abs(time.Entry - .060) < 1e-8 && Math.Abs(time.Mid + .036) < 1e-8);
            Check(Math.Abs(time.Exit) < 1e-8 && Math.Abs(time.Total - .024) < 1e-8);
        }),
        ("Incomplete clocks suppress only timing", () =>
        {
            var c = new CornerAnalysis(Reference, 1000);
            CornerResult? result = null;
            for (int i = 100; i < 380; i++)
                result = c.Add(i / 1000d, 60, null, sessionTime: i == 300 ? null : i / 60d) ?? result;
            Check(result is { Timing: null });
        }),
        ("An exact entry sample isolates both windows from earlier missing channels", () =>
        {
            foreach (var window in new CornerAnalysis(Reference, 1000).Windows)
            {
                int entry = (int)window.EntryMetres;
                Check(entry == window.EntryMetres);
                var samples = Reference.Samples.ToArray();
                samples[entry - 1] = samples[entry - 1] with { Throttle = null, SteeringRadians = null };
                var analysis = new CornerAnalysis(Reference with { Samples = samples }, 1000);
                CornerResult? result = null;
                for (int i = 100; i < 550; i++)
                {
                    var s = samples[i];
                    var r = analysis.Add(s.LapFraction, 60, s.Throttle, s.SteeringRadians,
                        i == entry - 1 ? null : i / 60d);
                    if (r?.Window == window) result = r;
                    else if (r != null) Check(r is { Timing: null, Throttle.Count: 0, Steering.Count: 0 });
                    if (result != null) break;
                }
                Check(result is { Timing: not null, Throttle.Count: > 0, Steering.Count: > 0 });
                Check(Math.Abs(result!.Timing!.Total) < 1e-8);
            }
        }),
        ("A reference gap before an exact entry sample is outside the measured window", () =>
        {
            var windows = new CornerAnalysis(Reference, 1000).Windows;
            int entry = (int)windows[0].EntryMetres;
            var samples = Reference.Samples.Where((_, i) => i < entry - 5 || i >= entry).ToArray();
            Check(new CornerAnalysis(Reference with { Samples = samples }, 1000).Windows.SequenceEqual(windows));
        }),
        ("A bad GPS lead-in does not remove valid section coverage", () =>
        {
            Check(ReadLine(gpsJump: 150) != null);
            Check(ReadLine(gpsJump: 250) == null);
        }),
        ("Exact pedal samples stay visible beside a missing neighbour", () =>
        {
            var start = ReadLine(missingThrottle: 199)!.Reference;
            Check(start.Points[0].Gas == .2);
            var inside = ReadLine(missingThrottle: 300)!.Reference;
            Check(inside.Points[100].Gas == null && inside.Points[101].Gas == .301);
        }),
        ("Accepted position noise retains the sampled speed and missing throttle", () =>
        {
            var coach = Coach();
            CornerResult? result = null;
            for (int i = 100; i < 380; i++)
            {
                var f = Frame(i, i);
                if (i == 301) f = f with { Pedals = new(.2999999, 0), SpeedMetresPerSecond = 55 };
                result = coach.Add(Session, f).Corner ?? result;
            }
            Check(result is { Timing: not null, Driver.MinimumKmh: 198, Throttle.Count: 0 });
        }),
        ("Five metres of corner coverage are inclusive after fraction scaling", () =>
        {
            bool Published(double extra)
            {
                var analysis = new CornerAnalysis(Reference, 1000);
                for (int i = 200; i < 370; i++)
                {
                    if (i is > 249 and < 254) continue;
                    double x = i + .3 + (i == 254 ? extra : 0);
                    if (analysis.Add(x / 1000, 60, .5) != null) return true;
                }
                return false;
            }
            Check(Published(0) && !Published(.0001));
        }),
        ("Throttle holds include exactly five metres of lift and ten of pickup", () =>
        {
            CornerReview Measure(double lift, double last)
            {
                TracePoint[] gas = [new(3.2, 0, 1), new(lift, .05, 1), new(9.4, .1, 1),
                    new(14.4, .1, 1), new(last, .1, 1)];
                return CornerReview.Measure(1, new(new(1, 100, 120), new(90, 90), new(90, 90), gas, []));
            }
            Check(Measure(8.2, 19.4).Driver10 == 9.4);
            Check(Measure(8.1999, 19.4).Driver10 == null && Measure(8.2, 19.3999).Driver10 == null);
        }),
        ("An exact ten-percent sample preserves the start of a sustained pickup", () =>
        {
            var analysis = new CornerAnalysis(Reference, 1000);
            CornerResult? result = null;
            for (int i = 200; i < 370; i++)
                result ??= analysis.Add(i / 1000d, 60, i < 300 ? 0 : i == 300 ? .8 : .1);
            Check(CornerReview.Measure(1, result!).Driver10 == 300 - result!.Window.EntryMetres);
        }),
        ("Breakdown works alone and clears on interrupted coverage and pits", () =>
        {
            var state = new DesktopState();
            state.SetReference(new(new(Reference, null), "lap.csv"), Track);
            state.SetBrakingEnabled(false);
            state.SetModuleEnabled(OverlayModule.Breakdown, true);
            state.Toggle();
            void Send(LiveFrame f) => state.Accept(new(new SdkPacket(Session, f,
                new SdkSnapshot(0,0,0,f.Pedals.LapFraction,null)), null, SdkUpdateKind.Data));
            for (int i = 100; i < 380; i++) Send(Frame(i, i));
            Check(state.Snapshot() is { Breakdown.Timing: not null, Speed: null, Throttle: null });
            Check(BreakdownSettings.Value(BreakdownField.ExitSpeed, null) == "—");
            Send(Frame(400,400));
            Check(state.Snapshot().Breakdown == null);
            for (int i = 401; i < 1380; i++) Send(Frame(i, i));
            Check(state.Snapshot().Breakdown != null);
            Send(Frame(1380,1380) with { OnPitRoad = true });
            Check(state.Snapshot() is { Running: true, Breakdown: null });
        }),
        ("Breakdown persists selected fields and rejects invalid settings", () =>
        {
            var dir = Directory.CreateTempSubdirectory();
            try
            {
                var settings = new BreakdownSettings(dir.FullName);
                Check(settings.Load() == BreakdownSettings.Default);
                var fields = BreakdownField.Mid | BreakdownField.ExitSpeed;
                settings.Save(fields);
                Check(new BreakdownSettings(dir.FullName).Load() == fields);
                Check(!BreakdownSettings.Valid(0));
                File.WriteAllText(Path.Combine(dir.FullName, "corner-breakdown.txt"), "Mid, ExitSpeed, Throttle10, Throttle95");
                Check(settings.Load() == fields);
                File.WriteAllText(Path.Combine(dir.FullName, "corner-breakdown.txt"), "Throttle95");
                Check(settings.Load() == BreakdownSettings.Default);
                File.WriteAllText(Path.Combine(dir.FullName, "corner-breakdown.txt"), "256");
                Check(settings.Load() == BreakdownSettings.Default);
            }
            finally { dir.Delete(true); }
        }),
        ("CSV reads optional corner channels and preserves legacy brake samples", () =>
        {
            Lap Read(string text) => Garage61.ReadTelemetry(new MemoryStream(Encoding.UTF8.GetBytes(text)));
            var s = Read("Throttle,Brake,YawRate,LapDistPct,Speed,SteeringWheelAngle\n0.4,0,-0.2,0,40,-.7").Samples.Single();
            Check(s is { Throttle: .4, YawRate: -.2, SpeedMps: 40, SteeringRadians: -.7 });
            Check(Read("LapDistPct,Brake\n0,.5").Samples.Single() == new Sample(0,.5));
            Check(Read("LapDistPct,Brake,Throttle\n0,.5,NaN").Samples.Single().Throttle == null);
        }),
        ("Opposite turns without braking share a boundary and compare gas by distance", () =>
        {
            var c = new CornerAnalysis(Reference, 1000);
            Check(c.Windows.Count == 2 && c.Windows[0].ExitMetres == c.Windows[1].EntryMetres);
            var results = new List<CornerResult>();
            for (double x = .25; x < 600; x += 1.5)
                if (c.Add(x / 1000, 30 + Math.Abs(x - 291.25) / 10, x / 1000) is { } r)
                {
                    Check(x >= r.Window.ExitMetres && x < r.Window.ExitMetres + 1.5);
                    Check(r.Throttle.Count > 50 && r.Throttle.All(p => Math.Abs(p.Driver - p.Reference) < 1e-9));
                    results.Add(r);
                }
            var first = results.First();
            Check(results.Count == 2 && first.Driver.MinimumKmh == 108 && first.Reference.MinimumKmh == 72);
            Check(Math.Abs(first.Driver.ExitKmh - (30 + (first.Window.ExitMetres - 291.25) / 10) * 3.6) < 1e-7);
        }),
        ("Steering preserves sign and compares degrees at identical positions", () =>
        {
            var c = new CornerAnalysis(Reference, 1000);
            CornerResult? result = null;
            for (double x = 180.5; x < 370; x += 1.5)
                result ??= c.Add(x / 1000, 30, .5, double.DegreesToRadians(x - 300));
            var wheel = result!.Steering;
            Check(wheel[0].Driver < 0 && wheel[^1].Driver > 0 && wheel.Count == result.Throttle.Count);
            Check(wheel.All(p => Math.Abs(p.Driver - p.Reference) < 1e-8 &&
                Math.Abs(p.Driver - (result.Window.EntryMetres + p.Metres - 300)) < 1e-8));
        }),
        ("Invalid steering only suppresses its own chart", () =>
        {
            var c = new CornerAnalysis(Reference, 1000);
            CornerResult? result = null;
            for (int x = 180; x < 370; x++)
                result ??= c.Add(x / 1000d, 30, .5, x == 310 ? double.NaN : 0);
            Check(result is { Steering.Count: 0, Throttle.Count: > 0 });
        }),
        ("Report ignores blips and compares wheel angles at reference 95 percent", () =>
        {
            var gas = Enumerable.Range(0,101).Select(i => new TracePoint(i,
                i is 12 or 13 ? 1 : i < 45 ? 0 : i < 65 ? .4 : 1, i < 30 ? 0 : i < 55 ? .7 : 1)).ToArray();
            var result = new CornerResult(new(1, 100, 200), new(90, 120), new(92, 123), gas,
                gas.Select(p => new TracePoint(p.Metres, -p.Metres, 10)).ToArray());
            var row = CornerReview.Measure(3, result);
            Check(row is { Driver10: 45, Reference10: 30, Driver95: 65, Reference95: 55,
                DriverAngleAtRef95: -55, ReferenceAngleAtRef95: 10, DriverGasAtRef95: .4 });
            var missing = CornerReview.Measure(4, result with { Throttle = [], Steering = [] });
            Check(missing is { Driver10: null, Driver95: null, DriverAngleAtRef95: null });
            var lines = CornerReport.Csv([row, missing]).ToArray();
            Check(lines.Length == 3 && lines[1].EndsWith(",-55,10,40") && lines[2].EndsWith(",,,,,,,"));
        }),
        ("Missing gas withholds the chart without disabling speed", () =>
        {
            var c = new CornerAnalysis(Reference, 1000);
            CornerResult? r = null;
            for (int i = 150; i < 360; i++) r ??= c.Add(i / 1000d, 30, i == 300 ? null : .5);
            Check(r?.Throttle.Count == 0 && r.Driver.ExitKmh == 108);
        }),
        ("Partial entry and gaps discard only affected windows", () =>
        {
            foreach (int start in new[] { 100, 300 })
            {
                var coach = Coach();
                var found = new List<int>();
                for (int i = start; i < 550; i++)
                    if ((start == 300 || i != 310) && coach.Add(Session, Frame(i, i)).Corner is { } r) found.Add(r.Window.Number);
                Check(found.SequenceEqual(new[] { 2 }));
            }
        }),
        ("Incomplete reference and missing distance coverage cannot invent comparisons", () =>
        {
            var old = Reference with { Samples = Reference.Samples.Select(s => new Sample(s.LapFraction, s.Brake)).ToArray() };
            Check(new CornerAnalysis(old, 1000).Windows.Count == 0);
            var c = new CornerAnalysis(Reference, 1000);
            var found = new List<int>();
            for (int i = 100; i < 500; i++)
                if ((i < 300 || i > 310) && c.Add(i / 1000d, 50, .5) is { } r) found.Add(r.Window.Number);
            Check(found.SequenceEqual(new[] { 2 }));
        }),
        ("Corner publication survives lap crossings and ignores duplicate ticks", () =>
        {
            var coach = Coach();
            int count = 0;
            for (int i = 100; i <= 1550; i++)
            {
                if (coach.Add(Session, Frame(i, i)).Corner != null) count++;
                Check(coach.Add(Session, Frame(i, i)).Corner == null);
            }
            Check(count == 4);
        }),
        ("Active Reset measures both corners again on the same lap", () =>
        {
            var coach = Coach();
            int tick = 0, count = 0;
            for (int attempt = 0; attempt < 2; attempt++)
                for (int i = 100; i < 800; i++)
                    if (coach.Add(Session, Frame(++tick, i)).Corner != null) count++;
            Check(count == 4);
        }),
        ("Speed and throttle widgets close independently and clear on pit entry", () =>
        {
            var state = new DesktopState();
            state.SetReference(new(new(Reference, null), "lap.csv"), Track);
            state.SetBrakingEnabled(false);
            state.SetModuleEnabled(OverlayModule.CornerSpeed, true);
            state.SetModuleEnabled(OverlayModule.ThrottleTrace, true);
            state.Toggle();
            void Send(LiveFrame f) => state.Accept(new(new SdkPacket(Session, f,
                new SdkSnapshot(0,0,0,f.Pedals.LapFraction,null)), null, SdkUpdateKind.Data));
            for (int i = 100; i < 380; i++) Send(Frame(i, i));
            Check(state.Snapshot() is { Speed: not null, Throttle: not null });
            Check(state.Snapshot().Steering == null && state.CornerReviews().Length == 1);
            state.SetModuleEnabled(OverlayModule.SteeringTrace, true);
            state.CloseModule(OverlayModule.ThrottleTrace);
            Check(state.Snapshot() is { Speed: not null, Throttle: null });
            for (int i = 380; i < 510; i++) Send(Frame(i, i));
            Check(state.Snapshot().Steering?.Steering.Count > 0);
            Send(Frame(510,510) with { OnPitRoad = true });
            Check(state.Snapshot() is { Running: true, Speed: null, Throttle: null, Steering: null });
            state.StopBrakingOverlay();
            state.Toggle();
            Check(state.CornerReviews().Length == 2);
            state.SetReference(new(new(Reference, null), "another.csv"), Track);
            Check(state.CornerReviews().Length == 0);
        })
    ];
}
