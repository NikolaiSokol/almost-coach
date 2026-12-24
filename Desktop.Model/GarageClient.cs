using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace AlmostCoach.Desktop.Model;

public sealed class GarageError(string message) : Exception(message);

public sealed class GarageClient(HttpClient http, string? folder = null, TimeProvider? time = null)
{
    public sealed record Driver(string FirstName, string LastName);
    public sealed record Car(string Name, string Platform, int Id);
    public sealed record Track(string Name, string Variant, string Platform, int Id)
    {
        public string Label => string.IsNullOrWhiteSpace(Variant) ? Name : $"{Name} · {Variant}";
    }
    public sealed record LapDetails(string Id, Driver? Driver, Car Car, Track Track, double LapTime,
        bool Missing, bool Incomplete, bool Discontinuity, DateTimeOffset? StartTime)
    {
        public string DriverName => Driver == null ? "Unknown driver" : $"{Driver.FirstName} {Driver.LastName}".Trim();
        public string TimeLabel => TimeSpan.FromMilliseconds(Math.Round(LapTime * 1000)).ToString(@"mm\:ss\.fff");
        public string DateLabel => StartTime?.ToLocalTime().ToString("dd MMM yyyy") ?? "—";
    }

    public sealed record Page<T>(T[] Items, int Total);
    public const int PageSize = 50;
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private GarageCatalog? catalog;
    private readonly Dictionary<string, (DateTimeOffset Saved, Page<LapDetails> Page)> pages = new();
    private string? sessionToken;

    public void ClearCatalog()
    {
        catalog = null;
        pages.Clear();
        sessionToken = null;
    }

    private async Task<Page<T>> ReadPage<T>(string route, string token, CancellationToken ct)
    {
        using var response = await Get(route, token, ct);
        var page = await response.Content.ReadFromJsonAsync<Page<T>>(ct);
        if (page?.Items == null || page.Total < 0 || page.Items.Any(item => item == null))
            throw new GarageError("Garage 61 returned an invalid list.");
        return page;
    }

    private async Task<List<T>> ReadCatalog<T>(string route, string token, Func<T, int> id, CancellationToken ct)
    {
        var items = new List<T>();
        var seen = new HashSet<int>();
        for (int pageIndex = 0; pageIndex < 32; pageIndex++)
        {
            string path = pageIndex == 0 ? route : $"{route}?offset={items.Count}&limit={PageSize}";
            var page = await ReadPage<T>(path, token, ct);
            if (pageIndex > 0 && page.Items.Any(item => seen.Contains(id(item))))
                throw new GarageError("Garage 61 returned overlapping catalog pages.");
            items.AddRange(page.Items);
            if (items.Count >= page.Total) return items;
            if (page.Items.Length == 0) break;
            foreach (var item in page.Items) seen.Add(id(item));
        }
        throw new GarageError("Garage 61 returned an incomplete catalog.");
    }

    public async Task<(Track[] Tracks, Car[] Cars)> Catalog(string token, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (catalog == null && folder != null)
            catalog = await GarageCatalog.Read(folder, ct);
        if (catalog == null || !catalog.Fresh(clock.GetUtcNow()))
        {
            var tracks = (await ReadCatalog<Track>("tracks", token, t => t.Id, ct))
                .Where(t => t.Platform == "iracing" && t.Id > 0).OrderBy(t => t.Label).ToArray();
            var cars = (await ReadCatalog<Car>("cars", token, c => c.Id, ct))
                .Where(c => c.Platform == "iracing" && c.Id > 0).OrderBy(c => c.Name).ToArray();
            var fresh = new GarageCatalog(clock.GetUtcNow(), tracks, cars);
            if (!fresh.Valid()) throw new GarageError("Garage 61 returned an invalid catalog.");
            if (folder != null) await fresh.Save(folder, ct);
            catalog = fresh;
        }
        return (catalog.Tracks, catalog.Cars);
    }

    public enum Setup { All, Open, Fixed }

    public async Task<Page<LapDetails>> Search(int trackId, int? carId, Setup setup, int offset, string token, CancellationToken ct)
    {
        if (trackId <= 0 || carId <= 0 || offset < 0)
            throw new GarageError("Select a track layout and a valid car filter.");
        // Keep the API's visibility rules and include repeated laps by the same driver.
        string route = $"laps?tracks={trackId}&group=none&limit={PageSize}&offset={offset}";
        if (carId.HasValue)
            route += $"&cars={carId}";
        route += setup switch
        {
            Setup.Fixed => "&sessionSetupTypes=2",
            Setup.Open => "&sessionSetupTypes=1",
            Setup.All => "",
            _ => throw new ArgumentOutOfRangeException(nameof(setup))
        };
        ct.ThrowIfCancellationRequested();
        if (sessionToken != token)
        {
            pages.Clear();
            sessionToken = token;
        }
        var now = clock.GetUtcNow();
        foreach (var entry in pages)
            if (entry.Value.Saved > now || now - entry.Value.Saved >= TimeSpan.FromMinutes(5))
                pages.Remove(entry.Key);
        if (pages.TryGetValue(route, out var hit)) return hit.Page;

        var page = await ReadPage<LapDetails>(route, token, ct);
        ct.ThrowIfCancellationRequested();
        // Selection reads Car.Name and Track.Label directly, outside the request error handler.
        if (page.Items.Any(lap => string.IsNullOrWhiteSpace(lap.Id) ||
            string.IsNullOrWhiteSpace(lap.Car?.Name) || string.IsNullOrWhiteSpace(lap.Track?.Name) ||
            !double.IsFinite(lap.LapTime) || lap.LapTime is < 0 or >= 3600))
            throw new GarageError("Garage 61 returned invalid lap details. Try searching again.");
        if (sessionToken == token)
        {
            if (pages.Count >= 32) pages.Remove(pages.MinBy(p => p.Value.Saved).Key);
            pages[route] = (clock.GetUtcNow(), page);
        }
        return page;
    }

    public static string ParseId(string input)
    {
        string value = input.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var url))
        {
            if (url.Scheme != "https" || url.Host != "garage61.net")
                throw new GarageError("Use a garage61.net lap link or a lap ID.");
            value = url.PathAndQuery;
        }
        var ids = Regex.Matches(value, @"(?<![A-Za-z0-9])[0-9A-HJKMNP-TV-Z]{26}(?![A-Za-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (ids.Count != 1)
            throw new GarageError("Enter one Garage 61 lap ID or a link containing it.");
        return ids[0].Value.ToUpperInvariant();
    }

    private async Task<HttpResponseMessage> Get(string path, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://garage61.net/api/v1/" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode)
            return response;
        var status = response.StatusCode;
        response.Dispose();
        throw new GarageError(status switch
        {
            HttpStatusCode.Unauthorized => "Session expired. Disconnect and connect again.",
            HttpStatusCode.Forbidden when path.StartsWith("laps/", StringComparison.Ordinal) =>
                "Garage 61 denied lap access. If a CSV is available on the website, use Import CSV in the main window.",
            HttpStatusCode.Forbidden => "Garage 61 denied access. Check the app and driver permissions.",
            HttpStatusCode.NotFound => "Lap unavailable. Check the ID and sharing permissions.",
            HttpStatusCode.TooManyRequests => "Garage 61 rate limit reached. Try again later.",
            _ => $"Garage 61 request failed (HTTP {(int)status})."
        });
    }

    public async Task<ReferenceLap> Download(string input, string token, CancellationToken ct)
    {
        var id = ParseId(input);
        using var response = await Get("laps/" + id, token, ct);
        var lap = await response.Content.ReadFromJsonAsync<LapDetails>(ct);
        if (lap?.Id != id || lap.Car?.Platform != "iracing" || lap.Track?.Platform != "iracing" ||
            string.IsNullOrWhiteSpace(lap.Track.Name) || string.IsNullOrWhiteSpace(lap.Car.Name) ||
            !double.IsFinite(lap.LapTime) || Math.Round(lap.LapTime * 1000) is <= 0 or >= 3600000 ||
            lap.Missing || lap.Incomplete || lap.Discontinuity)
            throw new GarageError("A complete iRacing lap with continuous telemetry is required.");
        // The metadata flag can be false even for the owner's downloadable lap.
        // The authenticated CSV endpoint enforces export permissions.
        string name = $"{lap.Driver?.FirstName} {lap.Driver?.LastName}".Trim();
        if (name.Length == 0)
            name = "Unknown driver";
        string? configuration = string.IsNullOrWhiteSpace(lap.Track.Variant) ? null : lap.Track.Variant.Trim();
        var time = TimeSpan.FromMilliseconds(Math.Round(lap.LapTime * 1000));
        // API fields can contain filename separators and parentheses. The display name is not a data source.
        var claim = new FilenameClaim(name, lap.Car.Name.Trim(), lap.Track.Name.Trim(), configuration, time, id);
        string filename = DisplayName(claim);
        using var csv = await Get("laps/" + id + "/csv", token, ct);
        using var stream = await csv.Content.ReadAsStreamAsync(ct);
        return await Task.Run(() =>
        {
            var telemetry = Garage61.ReadTelemetry(stream);
            BrakingDetector.Detect(telemetry);
            return new ReferenceLap(new ImportedLap(telemetry, claim), filename);
        }, ct);
    }

    internal static string DisplayName(FilenameClaim claim)
    {
        string variant = claim.Configuration == null ? "" : $" ({claim.Configuration})";
        return FormattableString.Invariant(
            $@"Garage 61 - {claim.Driver} - {claim.Car} - {claim.Track}{variant} - {claim.LapTime:mm\.ss\.fff} - {claim.ExportId}.csv");
    }
}
