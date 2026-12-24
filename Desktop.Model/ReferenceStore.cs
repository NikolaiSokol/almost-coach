using System.Text.Json;

namespace AlmostCoach.Desktop.Model;

public sealed class ReferenceStore(string folder)
{
    private readonly string path = Path.Combine(folder, "last-reference.json");
    private sealed record Saved(string FileName, Layout? Identification, Lap Telemetry, FilenameClaim? ApiClaim = null);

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
        if (saved.ApiClaim is { } api &&
            (string.IsNullOrWhiteSpace(api.Track) || string.IsNullOrWhiteSpace(api.Car) ||
             string.IsNullOrWhiteSpace(api.Driver) || api.ExportId?.Length != 26 ||
             api.LapTime <= TimeSpan.Zero || api.LapTime >= TimeSpan.FromHours(1) ||
             GarageClient.DisplayName(api) != saved.FileName))
            throw new InvalidDataException("Invalid saved reference metadata.");
        var imported = new ImportedLap(saved.Telemetry, saved.ApiClaim ?? Garage61.ParseClaim(saved.FileName));
        return (new ReferenceLap(imported, saved.FileName), saved.Identification);
    }

    public void Save(ReferenceLap reference, Layout? identification)
    {
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
        try
        {
            // Older caches and ordinary CSV filenames already encode their metadata without loss.
            var claim = reference.Imported.Claim;
            using (var file = File.Create(temp))
                JsonSerializer.Serialize(file, new Saved(reference.FileName, identification, reference.Imported.Telemetry,
                    claim == Garage61.ParseClaim(reference.FileName) ? null : claim));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
