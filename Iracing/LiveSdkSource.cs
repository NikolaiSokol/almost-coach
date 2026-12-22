using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

namespace AlmostCoach.Iracing;

public enum SdkUpdateKind { Waiting, Connected, Disconnected, Stalled, ReadError, Resumed, Data }
public sealed record SdkUpdate(SdkPacket? Packet, string? Status, SdkUpdateKind Kind);

[SupportedOSPlatform("windows")]
public sealed class LiveSdkSource
{
    private readonly string mappingName;
    private readonly TimeSpan stallTimeout;

    public LiveSdkSource() : this(@"Local\IRSDKMemMapFileName") { }

    internal LiveSdkSource(string mappingName, TimeSpan? stallTimeout = null)
    {
        this.mappingName = mappingName;
        this.stallTimeout = stallTimeout ?? TimeSpan.FromSeconds(1);
    }

    public async IAsyncEnumerable<SdkUpdate> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return new(null, "Waiting for iRacing…", SdkUpdateKind.Waiting);

        while (!cancellationToken.IsCancellationRequested)
        {
            using var mapping = Open(out string? openError);
            if (mapping is null)
            {
                if (openError is not null)
                    yield return new(null, openError, SdkUpdateKind.ReadError);
                await Task.Delay(500, cancellationToken);
                continue;
            }

            using var view = OpenView(mapping, out string? viewError);
            if (view is null)
            {
                yield return new(null, viewError, SdkUpdateKind.ReadError);
                await Task.Delay(500, cancellationToken);
                continue;
            }

            var reader = new SdkReader(view);
            bool announced = false;
            bool stalled = false;
            string? lastError = null;
            long lastData = Stopwatch.GetTimestamp();

            while (!cancellationToken.IsCancellationRequested && reader.IsConnected)
            {
                var packet = Read(reader, out string? error);
                if (packet is not null)
                {
                    lastData = Stopwatch.GetTimestamp();
                    bool resumed = stalled || lastError is not null;
                    var kind = !announced ? SdkUpdateKind.Connected :
                        resumed ? SdkUpdateKind.Resumed : SdkUpdateKind.Data;
                    announced = true;
                    stalled = false;
                    lastError = null;
                    yield return new(packet, kind switch
                    {
                        SdkUpdateKind.Connected => "Connected",
                        SdkUpdateKind.Resumed => "SDK telemetry resumed.",
                        _ => null
                    }, kind);
                    // Drain any newer unread rows before sleeping.
                    continue;
                }

                if (!reader.IsConnected)
                    break;
                if (error is not null)
                {
                    if (error != lastError)
                        yield return new(null, error, SdkUpdateKind.ReadError);
                    lastError = error;
                }
                else if (!stalled && Stopwatch.GetElapsedTime(lastData) >= stallTimeout)
                {
                    stalled = true;
                    yield return new(null, "SDK connected, but telemetry is idle. Coaching is waiting for fresh samples.",
                        SdkUpdateKind.Stalled);
                }

                // Keep the reader's tick watermark while the connected bit remains set.
                await Task.Delay(error is null ? 2 : 100, cancellationToken);
            }

            if (announced && !cancellationToken.IsCancellationRequested)
                yield return new(null, "iRacing SDK disconnected. Waiting for reconnection…", SdkUpdateKind.Disconnected);
            await Task.Delay(500, cancellationToken);
        }
    }

    private MemoryMappedFile? Open(out string? error)
    {
        error = null;
        try { return MemoryMappedFile.OpenExisting(mappingName, MemoryMappedFileRights.Read); }
        catch (FileNotFoundException) { return null; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error = $"Cannot open iRacing telemetry: {exception.Message}";
            return null;
        }
    }

    private static MemoryMappedViewAccessor? OpenView(MemoryMappedFile mapping, out string? error)
    {
        error = null;
        try { return mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error = $"Cannot read iRacing telemetry: {exception.Message}";
            return null;
        }
    }

    private static SdkPacket? Read(SdkReader reader, out string? error)
    {
        error = null;
        try { return reader.Read(); }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            error = $"iRacing telemetry unavailable: {exception.Message}";
            return null;
        }
    }
}
