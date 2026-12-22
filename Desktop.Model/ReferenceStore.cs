using System.Text.Json;

namespace AlmostCoach.Desktop.Model;

public sealed class ReferenceStore(string folder)
{
    private readonly string path = Path.Combine(folder, "last-reference.json");
    private sealed record Saved(string FileName, Layout? Identification, Lap Telemetry);

    public (ReferenceLap Reference, Layout? Identification)? Load()
    {
        if (!File.Exists(path))
            return null;
        using var file = File.OpenRead(path);
        var saved = JsonSerializer.Deserialize<Saved>(file);
        if (saved?.Telemetry?.Samples is null || string.IsNullOrWhiteSpace(saved.FileName) ||
            saved.Identification is { IsComplete: false })
            throw new InvalidDataException("Incomplete reference.");
        BrakingDetector.Detect(saved.Telemetry);
        var imported = new ImportedLap(saved.Telemetry, Garage61.ParseClaim(saved.FileName));
        return (new ReferenceLap(imported, saved.FileName), saved.Identification);
    }

    public void Save(ReferenceLap reference, Layout? identification)
    {
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = File.Create(temp))
                JsonSerializer.Serialize(file, new Saved(reference.FileName, identification, reference.Imported.Telemetry));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
