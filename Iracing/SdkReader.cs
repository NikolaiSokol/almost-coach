using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Text;
using AlmostCoach;

namespace AlmostCoach.Iracing;

public sealed record SdkSnapshot(int RingSlot, int SessionRevision, int UnstableReads,
    double RawLapFraction, double? LapDistanceMetres)
{
    public int? EnterExitReset { get; init; }
    public int? DisplayUnits { get; init; }
    public int? SessionTick { get; init; }
    public int? LapCompleted { get; init; }
    public float? TowTime { get; init; }
}

public sealed record SdkPacket(LiveSession Session, LiveFrame Frame, SdkSnapshot Snapshot);

internal sealed class SdkReader(MemoryMappedViewAccessor view)
{
    private const int Version = 2;
    private const int HeaderBytes = 112;
    private const int SlotStart = 48;
    private const int SlotBytes = 16;
    private const int VariableBytes = 144;
    private const int VariableNameOffset = 16;
    private const int VariableNameBytes = 32;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private int? lastTick;
    private (int Offset, int Count, int RowBytes) schema;
    private Dictionary<string, int>? fields;
    private byte[] row = [];
    private byte[] check = [];
    private int? sessionRevision;
    private LiveSession? session;
    private int unstableReads;

    internal bool IsConnected => view.Capacity >= HeaderBytes && (view.ReadInt32(4) & 1) != 0;

    internal SdkPacket? Read()
    {
        if (!IsConnected)
            return null;
        if (view.ReadInt32(0) != Version)
            throw new InvalidDataException("Unsupported iRacing shared-memory header version.");
        int rate = view.ReadInt32(8);
        int revision = view.ReadInt32(12);
        var currentSchema = (Offset: view.ReadInt32(28), Count: view.ReadInt32(24), RowBytes: view.ReadInt32(36));
        int slots = view.ReadInt32(32);
        if (slots is < 1 or > 4 || rate is < 1 or > 1000)
            throw new InvalidDataException("iRacing reported an invalid ring size or tick rate.");

        if (fields is null || currentSchema != schema)
        {
            fields = ReadFields(currentSchema.Offset, currentSchema.Count, currentSchema.RowBytes);
            schema = currentSchema;
            row = new byte[schema.RowBytes];
            check = new byte[schema.RowBytes];
            sessionRevision = null;
        }

        int chosen = -1;
        int newest = -1;
        int newestTick = 0;
        int chosenTick = 0;
        uint nearest = uint.MaxValue;
        bool lastStillPresent = false;
        for (int i = 0; i < slots; i++)
        {
            int header = SlotStart + i * SlotBytes;
            int offset = view.ReadInt32(header + 4);
            if (offset == 0)
                continue;
            int tick = view.ReadInt32(header);
            if (newest < 0 || unchecked(tick - newestTick) > 0)
            {
                newest = header;
                newestTick = tick;
            }

            if (lastTick is int prior)
            {
                int distance = unchecked(tick - prior);
                lastStillPresent |= distance == 0;
                if (distance > 0 && (uint)distance < nearest)
                {
                    chosen = header;
                    chosenTick = tick;
                    nearest = (uint)distance;
                }
            }
        }
        if (chosen < 0 && (lastTick is null || !lastStillPresent))
        {
            // A tick restart becomes observable after the prior tick leaves the ring.
            chosen = newest;
            chosenTick = newestTick;
        }
        if (chosen < 0)
            return null;

        int rowOffset = view.ReadInt32(chosen + 4);
        RequireRange(rowOffset, row.Length);
        view.ReadArray(rowOffset, row, 0, row.Length);
        view.ReadArray(rowOffset, check, 0, check.Length);
        if (view.ReadInt32(chosen) != chosenTick || view.ReadInt32(chosen + 4) != rowOffset ||
            !row.AsSpan().SequenceEqual(check) || !IsConnected)
            return UnstableRead();

        if (session is null || sessionRevision != revision)
        {
            int length = view.ReadInt32(16);
            int offset = view.ReadInt32(20);
            if (length is <= 0 or > 4_194_304)
                throw new InvalidDataException("iRacing session metadata is unavailable or too large.");
            RequireRange(offset, length);
            var bytes = new byte[length];
            view.ReadArray(offset, bytes, 0, length);
            if (view.ReadInt32(12) != revision)
                return UnstableRead();
            int end = Array.IndexOf(bytes, (byte)0);
            if (end < 0)
                end = bytes.Length;
            string yaml;
            try { yaml = StrictUtf8.GetString(bytes, 0, end); }
            catch (DecoderFallbackException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                yaml = Encoding.GetEncoding(1252).GetString(bytes, 0, end);
            }
            session = SessionMetadata.Parse(yaml);
            sessionRevision = revision;
        }

        if (view.ReadInt32(12) != revision || view.ReadInt32(8) != rate || !IsConnected)
            return UnstableRead();

        lastTick = chosenTick;
        int Int(string name) => BinaryPrimitives.ReadInt32LittleEndian(row.AsSpan(fields[name]));
        float Float(string name) => BinaryPrimitives.ReadSingleLittleEndian(row.AsSpan(fields[name]));
        bool Flag(string name) => row[fields[name]] != 0;
        double time = BinaryPrimitives.ReadDoubleLittleEndian(row.AsSpan(fields["SessionTime"]));
        double brake = Float("Brake");
        if (brake is >= -1e-6 and <= 1 + 1e-6)
            brake = Math.Clamp(brake, 0, 1);
        double rawFraction = Float("LapDistPct");
        double fraction = rawFraction;
        if (fraction is >= -1e-6 and <= 1 + 1e-6)
            fraction = Math.Clamp(fraction, 0, 1);
        double? lapDistance = fields.ContainsKey("LapDist") ? Float("LapDist") : null;
        var snapshot = new SdkSnapshot((chosen - SlotStart) / SlotBytes, revision, unstableReads, rawFraction, lapDistance)
        {
            EnterExitReset = fields.ContainsKey("EnterExitReset") ? Int("EnterExitReset") : null,
            DisplayUnits = fields.ContainsKey("DisplayUnits") ? Int("DisplayUnits") : null,
            SessionTick = fields.ContainsKey("SessionTick") ? Int("SessionTick") : null,
            LapCompleted = fields.ContainsKey("LapCompleted") ? Int("LapCompleted") : null,
            TowTime = fields.ContainsKey("PlayerCarTowTime") ? Float("PlayerCarTowTime") : null
        };
        unstableReads = 0;
        return new SdkPacket(session, new LiveFrame(chosenTick, rate, time, Int("SessionNum"), Int("Lap"),
            new Sample(fraction, brake)
            {
                SteeringRadians = fields.ContainsKey("SteeringWheelAngle") && float.IsFinite(Float("SteeringWheelAngle"))
                    ? Float("SteeringWheelAngle") : null,
                Throttle = fields.ContainsKey("Throttle") && Float("Throttle") is >= -1e-6f and <= 1.000001f
                    ? Math.Clamp(Float("Throttle"), 0, 1) : null
            }, Float("Speed"), Flag("IsOnTrack") && Flag("IsOnTrackCar"),
            Flag("OnPitRoad"), Flag("IsInGarage"), Int("SessionState"), Flag("IsReplayPlaying")), snapshot);
    }

    private SdkPacket? UnstableRead()
    {
        unstableReads++;
        return null;
    }

    private Dictionary<string, int> ReadFields(int offset, int count, int rowBytes)
    {
        if (count is <= 0 or > 4096 || rowBytes is <= 0 or > 1_048_576)
            throw new InvalidDataException("iRacing reported an invalid telemetry schema size.");
        RequireRange(offset, count * VariableBytes);
        var required = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["Brake"] = 4, ["LapDistPct"] = 4, ["SessionTime"] = 5, ["Speed"] = 4,
            ["Lap"] = 2, ["SessionNum"] = 2, ["SessionState"] = 2,
            ["IsOnTrack"] = 1, ["IsOnTrackCar"] = 1, ["OnPitRoad"] = 1,
            ["IsInGarage"] = 1, ["IsReplayPlaying"] = 1
        };
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        var nameBuffer = new byte[VariableNameBytes];
        for (int i = 0; i < count; i++)
        {
            int entry = offset + i * VariableBytes;
            view.ReadArray(entry + VariableNameOffset, nameBuffer, 0, nameBuffer.Length);
            int end = Array.IndexOf(nameBuffer, (byte)0);
            string name = Encoding.ASCII.GetString(nameBuffer, 0, end < 0 ? nameBuffer.Length : end);
            if (name is "SteeringWheelAngle" or "Throttle" or "LapDist" or "EnterExitReset" or "DisplayUnits" or "SessionTick" or "LapCompleted" or "PlayerCarTowTime")
            {
                int diagnosticOffset = view.ReadInt32(entry + 4);
                int expectedType = name is "SteeringWheelAngle" or "Throttle" or "LapDist" or "PlayerCarTowTime" ? 4 : 2;
                if (view.ReadInt32(entry) == expectedType && view.ReadInt32(entry + 8) == 1 &&
                    diagnosticOffset >= 0 && diagnosticOffset <= rowBytes - 4)
                    result.TryAdd(name, diagnosticOffset);
                continue;
            }
            if (!required.TryGetValue(name, out int type))
                continue;
            int field = view.ReadInt32(entry + 4);
            int scalarBytes = type switch { 1 => 1, 5 => 8, _ => 4 };
            if (view.ReadInt32(entry) != type || view.ReadInt32(entry + 8) != 1 ||
                field < 0 || field > rowBytes - scalarBytes || !result.TryAdd(name, field))
                throw new InvalidDataException($"Unsupported iRacing channel descriptor for {name}.");
        }
        if (required.Keys.Any(key => !result.ContainsKey(key)))
            throw new InvalidDataException("Required iRacing channels are missing: " +
                string.Join(", ", required.Keys.Except(result.Keys)));
        return result;
    }

    private void RequireRange(int offset, int bytes)
    {
        if (offset < HeaderBytes || bytes > view.Capacity - offset)
            throw new InvalidDataException("iRacing shared-memory offset is out of bounds.");
    }
}
