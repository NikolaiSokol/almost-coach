using System.Security.Cryptography;
using AlmostCoach.Iracing;

namespace AlmostCoach.Desktop.Model;

// Index a measured pass by its publication frame. Lap numbers alone repeat after Active Reset.
public sealed record PassLink(int Section, int Lap, double Time, string Fingerprint)
{
    public static PassLink From(int section, LiveFrame f) =>
        new(section, f.Lap, f.SessionTime, Key(f.Pedals.LapFraction, f.SpeedMetresPerSecond, f.Pedals.Brake));

    internal bool Matches(DiskFrame f) => Lap == f.Lap && Time == f.Time &&
        Fingerprint == Key(f.Fraction, f.Speed, f.Brake);

    private static string Key(double fraction, double speed, double brake)
    {
        Span<byte> values = stackalloc byte[12];
        BitConverter.TryWriteBytes(values, (float)Math.Clamp(fraction, 0, 1));
        BitConverter.TryWriteBytes(values[4..], (float)speed);
        BitConverter.TryWriteBytes(values[8..], (float)Math.Clamp(brake, 0, 1));
        return Convert.ToHexString(SHA256.HashData(values).AsSpan(0, 12));
    }
}

public sealed record FinishLink(double Time, double Seconds);

public sealed record RecordingLink(int SessionId, int SubSessionId, int Number, string Reference,
    PassLink[] Passes, FinishLink[] Finishes)
{
    public static string ReferenceKey(Lap lap)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(lap.SamplePeriodSeconds);
        foreach (var s in lap.Samples)
        {
            writer.Write(s.LapFraction);
            writer.Write(s.Latitude ?? double.NaN);
            writer.Write(s.Longitude ?? double.NaN);
            writer.Write(s.Brake);
            writer.Write(s.Throttle ?? double.NaN);
        }
        return Convert.ToHexString(SHA256.HashData(data.GetBuffer().AsSpan(0, (int)data.Length)));
    }
}

public sealed class RecordingReview
{
    public IReadOnlyList<DrivingLine> Lines { get; }
    private RecordingReview(List<DrivingLine> lines) => Lines = lines;

    public static RecordingReview Load(SessionSummary summary, Lap reference, IEnumerable<string> paths,
        CancellationToken token)
    {
        if (summary.Recording is not { Passes.Length: > 0, Finishes: not null } link ||
            link.Passes.Any(p => p == null) || link.Finishes.Any(f => f == null || f.Seconds is <= 0 or > 86400) ||
            summary.Sections.Select(s => s.Section).Distinct().Count() != summary.Sections.Length)
            throw new InvalidDataException("This summary has no recording links. Drive a new session with disk telemetry enabled.");
        if (link.Reference != RecordingLink.ReferenceKey(reference))
            throw new InvalidDataException("Load the original reference lap for this summary.");
        if (summary.Route is not { Length: > 1 })
            throw new InvalidDataException("The reference lap needs GPS coordinates.");
        RecordingReview? match = null;
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            RecordingReview? candidate;
            try
            {
                using var file = new IbtRecording(path);
                var session = file.Session;
                if (session.SessionId != link.SessionId || session.SubSessionId != link.SubSessionId ||
                    $"{session.Layout.Track} · {session.Layout.Configuration}" != summary.Track ||
                    (session.Car ?? "Unknown car") != summary.Car ||
                    session.TrackLengthMetres != summary.LengthMetres) continue;
                candidate = Read(summary, reference, file.Rows(token), file.Rate, token);
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                continue;
            }
            if (candidate.Lines.Count == 0) continue;
            if (match != null) throw new InvalidDataException("Multiple recordings match. Select one .ibt file.");
            match = candidate;
        }
        return match ?? throw new InvalidDataException("No matching GPS passes found. Check the .ibt file or retry after iRacing finishes writing.");
    }

    public static RecordingReview Read(SessionSummary summary, Lap reference, IEnumerable<DiskFrame> frames,
        int rate, CancellationToken token = default)
    {
        var link = summary.Recording!;
        var markers = link.Passes.GroupBy(p => p).Where(g => g.Count() == 1).Select(g => g.Key).ToLookup(p => p.Time);
        var sections = summary.Sections.ToDictionary(x => x.Section);
        var matches = new Dictionary<PassLink, LinePass?>();
        var buffer = new Queue<DiskFrame>();
        DiskFrame? last = null;
        foreach (var f in frames)
        {
            token.ThrowIfCancellationRequested();
            if (!f.Driving || f.Session != link.Number || f.SessionState is < 1 or > 6 || !double.IsFinite(f.Time) ||
                !(f.Lat is >= -90 and <= 90 && f.Lon is >= -180 and <= 180 &&
                  f.Speed is >= 0 and < 200 && f.Brake is >= -1e-6 and <= 1.000001 &&
                  f.Gas is >= -1e-6 and <= 1.000001 && f.Fraction is >= 0 and <= 1))
            {
                last = null;
                buffer.Clear();
                continue;
            }
            if (last is {} prev && (f.Lap != prev.Lap || f.Tick != unchecked(prev.Tick + 1) ||
                f.Time < prev.Time || f.Time - prev.Time > 2.01 / rate || f.Fraction < prev.Fraction ||
                (f.Fraction - prev.Fraction) * summary.LengthMetres > 2 + 1.5 * f.Speed / rate))
                buffer.Clear();
            last = f;
            buffer.Enqueue(f);
            if (buffer.Count > rate * 90) buffer.Dequeue();
            foreach (var marker in markers[f.Time])
            {
                if (!marker.Matches(f) || !sections.TryGetValue(marker.Section, out var section)) continue;
                if (!matches.TryAdd(marker, null)) { matches[marker] = null; continue; }
                // Session time can repeat after a reset. Keep the pass but don't invent a
                // fastest lap when more than one measured lap covers its timestamp.
                var finishes = link.Finishes.Where(x => x.Time >= f.Time && x.Time - x.Seconds < f.Time)
                    .Take(2).ToArray();
                matches[marker] = DrivingLine.FromRecording(section, buffer, summary.LengthMetres, rate,
                    finishes.Length == 1 ? finishes[0].Seconds : null);
            }
        }
        var lines = new List<DrivingLine>();
        foreach (var section in summary.Sections.OrderBy(x => x.Start))
        {
            token.ThrowIfCancellationRequested();
            var passes = matches.Where(x => x.Key.Section == section.Section && x.Value != null)
                .OrderBy(x => x.Key.Time).Select(x => x.Value!).ToArray();
            if (passes.Length > 0 && DrivingLine.Create(summary, reference, section, passes) is { } line)
                lines.Add(line);
        }
        return new(lines);
    }
}
