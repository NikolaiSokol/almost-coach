using System.Text;

namespace AlmostCoach.Iracing;

public readonly record struct DiskFrame(int Tick, int Session, int Lap, double Time, bool Driving,
    double Fraction, double Speed, double Lat, double Lon, double Brake, double Gas)
{
    public int SessionState { get; init; }
}

// Read only complete rows from the file size observed at open. Never rely on a car-specific layout.
public sealed class IbtRecording : IDisposable
{
    private readonly FileStream file;
    private readonly long start, end;
    private readonly int stride;
    private readonly Dictionary<string, int> fields = [];
    public LiveSession Session { get; }
    public int Rate { get; }

    public IbtRecording(string path)
    {
        file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
        try
        {
            end = file.Length;
            using var reader = new BinaryReader(file, Encoding.UTF8, true);
            int Int(int offset) { file.Position = offset; return reader.ReadInt32(); }
            int size = Int(16), info = Int(20), count = Int(24), table = Int(28);
            Rate = Int(8);
            stride = Int(36);
            start = Int(52);
            if (Int(0) != 2 || Rate is < 1 or > 360 || stride is < 1 or > 1048576 ||
                count is < 1 or > 4096 || table < 112 || table + count * 144L > start ||
                (info < table + count * 144L && table < info + (long)size) ||
                size is < 1 or > 8388608 || info < 112 || info + (long)size > start || start + (long)stride > end)
                throw new InvalidDataException("Invalid or unfinished iRacing recording.");
            file.Position = info;
            Session = SessionMetadata.Parse(reader.ReadBytes(size));
            var schema = new Dictionary<string, int>
            {
                ["SessionTick"]=2, ["SessionTime"]=5, ["SessionNum"]=2, ["Lap"]=2, ["LapDistPct"]=4, ["SessionState"]=2,
                ["Speed"]=4, ["Brake"]=4, ["Throttle"]=4, ["Lat"]=5, ["Lon"]=5,
                ["IsOnTrack"]=1, ["IsOnTrackCar"]=1, ["OnPitRoad"]=1
            };
            var occupied = new List<(int Start, int End)>();
            for (int i = 0; i < count; i++)
            {
                int pos = table + i * 144;
                file.Position = pos + 16;
                string name = Encoding.ASCII.GetString(reader.ReadBytes(32)).Split('\0')[0];
                if (!schema.TryGetValue(name, out int type)) continue;
                int offset = Int(pos + 4);
                int width = type == 5 ? 8 : type == 1 ? 1 : 4;
                if (Int(pos) != type || Int(pos + 8) != 1 || offset < 0 || offset > stride - width ||
                    occupied.Any(field => offset < field.End && field.Start < offset + width) ||
                    !fields.TryAdd(name, offset)) throw new InvalidDataException("Incompatible iRacing field: " + name);
                occupied.Add((offset, offset + width));
            }
            if (fields.Count != schema.Count) throw new InvalidDataException("Recording lacks GPS or driving channels.");
        }
        catch { file.Dispose(); throw; }
    }

    public IEnumerable<DiskFrame> Rows(CancellationToken token)
    {
        file.Position = start;
        var row = new byte[stride];
        int I(string key) => BitConverter.ToInt32(row, fields[key]);
        double F(string key) => BitConverter.ToSingle(row, fields[key]);
        double D(string key) => BitConverter.ToDouble(row, fields[key]);
        bool B(string key) => row[fields[key]] != 0;
        while (file.Position + stride <= end)
        {
            token.ThrowIfCancellationRequested();
            file.ReadExactly(row);
            yield return new(I("SessionTick"), I("SessionNum"), I("Lap"), D("SessionTime"),
                B("IsOnTrack") && B("IsOnTrackCar") && !B("OnPitRoad"), F("LapDistPct"), F("Speed"),
                D("Lat"), D("Lon"), F("Brake"), F("Throttle")) { SessionState = I("SessionState") };
        }
    }

    public void Dispose() => file.Dispose();
}
