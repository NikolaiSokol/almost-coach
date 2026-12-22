using System.Text.Json;

namespace AlmostCoach.Desktop.Model;

internal sealed record GarageCatalog(DateTimeOffset Saved, GarageClient.Track[] Tracks, GarageClient.Car[] Cars)
{
    public bool Fresh(DateTimeOffset now) => Saved <= now && now - Saved < TimeSpan.FromDays(7);

    public bool Valid() =>
        Tracks is { Length: > 0 } && Cars is { Length: > 0 } &&
        Tracks.All(t => t is { Id: > 0, Platform: "iracing" } && !string.IsNullOrWhiteSpace(t.Name)) &&
        Cars.All(c => c is { Id: > 0, Platform: "iracing" } && !string.IsNullOrWhiteSpace(c.Name));

    private const string FileName = "garage61-catalog-v1.json";

    public static async Task<GarageCatalog?> Read(string folder, CancellationToken ct)
    {
        try
        {
            using var file = File.OpenRead(Path.Combine(folder, FileName));
            var catalog = await JsonSerializer.DeserializeAsync<GarageCatalog>(file, cancellationToken: ct);
            return catalog?.Valid() == true ? catalog : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public async Task Save(string folder, CancellationToken ct)
    {
        string path = Path.Combine(folder, FileName);
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(folder);
            try
            {
                using (var file = File.Create(temp))
                    await JsonSerializer.SerializeAsync(file, this, cancellationToken: ct);
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The in-memory catalog remains usable when the cache directory is read-only.
        }
    }
}
