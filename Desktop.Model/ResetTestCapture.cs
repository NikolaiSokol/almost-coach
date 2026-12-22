using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using AlmostCoach.Iracing;

namespace AlmostCoach.Desktop.Model;

// Enabled explicitly for a practice run. Only enqueue while holding the desktop
// state lock. Compression and disk I/O happen after the listener has stopped.
public sealed class ResetTestCapture
{
    private const int Limit = 60_000;
    private readonly Queue<Entry> entries = new();
    private sealed record Entry(DateTimeOffset Time, SdkUpdate? Update, string? Diagnostic);

    public void Observe(SdkUpdate update) => Append(new(DateTimeOffset.UtcNow, update, null));
    public void Note(string message) => Append(new(DateTimeOffset.UtcNow, null, message));

    private void Append(Entry entry)
    {
        if (entries.Count == Limit)
            entries.Dequeue();
        entries.Enqueue(entry);
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        string name = $"active-reset-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.json.gz";
        using var file = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write);
        using var zip = new GZipStream(file, CompressionLevel.Fastest);
        JsonSerializer.Serialize(zip, entries, new JsonSerializerOptions
        {
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
        });
    }
}
