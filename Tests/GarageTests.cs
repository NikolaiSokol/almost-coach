using AlmostCoach.Desktop.Model;
using System.Net;
using System.Net.Http.Json;

internal static class GarageTests
{
    private const string Id = "01AAAAAAAAAAAAAAAAAAAAAAAA";

    internal static (string Name, Action Run)[] Cases =>
    [
        ("Garage 61 persists only valid catalogs for seven days", () => DiskCache().GetAwaiter().GetResult()),
        ("Garage 61 isolates and expires cached searches", () => PageCache().GetAwaiter().GetResult()),
        ("Garage 61 limits rapid searches and allows cached repeats", () => Throttle().GetAwaiter().GetResult()),
        ("Garage 61 honors rate limit dates, seconds and fallback across routes", () => Cooldown().GetAwaiter().GetResult()),
        ("Garage 61 remembers each Windows profile's setup choice", Preferences),
        ("Garage 61 caches iRacing layouts and cars until disconnect", () => Catalog().GetAwaiter().GetResult()),
        ("Garage 61 completes paged catalogs and stops on repeated pages", () => PagedCatalog().GetAwaiter().GetResult()),
        ("Garage 61 searches all visible attempts by layout, car and session setup", () => Search().GetAwaiter().GetResult()),
        ("Garage 61 imports a linked lap with matching track metadata", () => Import().GetAwaiter().GetResult()),
        ("Garage 61 preserves structured metadata across restart even with separators", () => StructuredMetadata().GetAwaiter().GetResult()),
        ("Garage 61 cannot infer an unknown variant from a parenthesized track name", () => UnknownVariant().GetAwaiter().GetResult()),
        ("Garage 61 rejects malformed search data before displaying or caching it", () => InvalidSearch().GetAwaiter().GetResult()),
        ("Garage 61 prevents unavailable telemetry downloads and retries", () => Denied().GetAwaiter().GetResult()),
        ("Garage 61 rejects ambiguous links and unrelated hosts", InvalidLink)
    ];

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddYears(55);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static async Task DiskCache()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var clock = new Clock();
            var mock = new BrowserMock();
            using var http = new HttpClient(mock);
            GarageClient NewClient() => new(http, dir.FullName, clock);
            await NewClient().Catalog("secret", default);
            var file = Directory.GetFiles(dir.FullName).Single();
            if (File.ReadAllText(file).Contains("secret")) throw new Exception("Token in catalog");
            clock.Now = clock.Now.AddDays(7).AddSeconds(-1);
            var client = NewClient();
            var cached = await client.Catalog("test", default);
            if (mock.Routes.Count != 2 || cached.Tracks.Single().Id != 8) throw new Exception("Disk cache miss");
            clock.Now = clock.Now.AddSeconds(1);
            await client.Catalog("test", default);
            if (mock.Routes.Count != 4) throw new Exception("Stale catalog");
            File.WriteAllText(file, "{");
            await NewClient().Catalog("test", default);
            if (mock.Routes.Count != 6) throw new Exception("Corrupt cache not replaced");
        }
        finally { dir.Delete(true); }
    }

    private static async Task PageCache()
    {
        var clock = new Clock();
        var mock = new BrowserMock();
        using var http = new HttpClient(mock);
        var client = new GarageClient(http, time: clock);
        Task Query(string user = "A", int start = 0) =>
            client.Search(8, 4, GarageClient.Setup.Fixed, start, user, default);
        await Query();
        await Query(start: 50);
        clock.Now = clock.Now.AddSeconds(299);
        await Query();
        if (mock.Routes.Count != 2) throw new Exception("Wrong cache key");
        clock.Now = clock.Now.AddSeconds(1);
        await Query();
        await Query("B");
        client.ClearCatalog();
        await Query("B");
        if (mock.Routes.Count != 5) throw new Exception("Stale or shared search results");
    }

    private static async Task ExpectBlock(Func<Task> operation)
    {
        try { await operation(); }
        catch (GarageError) { return; }
        throw new Exception("Request was not blocked");
    }

    private static async Task Throttle()
    {
        var clock = new Clock();
        var mock = new BrowserMock();
        using var http = new HttpClient(new GarageRequestGuard(mock, clock));
        var client = new GarageClient(http, time: clock);
        Task Query(int track) => client.Search(track, null, GarageClient.Setup.All, 0, "test", default);
        await Query(8);
        await Query(8);
        await ExpectBlock(() => Query(9));
        if (mock.Routes.Count != 1) throw new Exception("Repeated search reached server");
        clock.Now = clock.Now.AddSeconds(1);
        await Query(9);
        if (mock.Routes.Count != 2) throw new Exception("Search did not recover");
    }

    private sealed class Limited(string? header) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = new HttpResponseMessage(++Calls == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK);
            if (header != null) response.Headers.TryAddWithoutValidation("Retry-After", header);
            return Task.FromResult(response);
        }
    }

    private static async Task Cooldown()
    {
        var clock = new Clock();
        foreach (var seconds in new[] { 12, 90, 60 })
        {
            var mock = new Limited(seconds switch
            {
                12 => "12", 90 => clock.Now.AddSeconds(90).ToString("R"), _ => null
            });
            using var http = new HttpClient(new GarageRequestGuard(mock, clock)) { BaseAddress = new Uri("https://garage61.net/") };
            await ExpectBlock(() => http.GetAsync("api/v1/laps"));
            clock.Now = clock.Now.AddSeconds(seconds - 1);
            await ExpectBlock(() => http.PostAsync("api/oauth/token", null));
            await ExpectBlock(() => http.GetAsync("api/v1/tracks"));
            if (mock.Calls != 1) throw new Exception("Cooldown bypassed");
            clock.Now = clock.Now.AddSeconds(1);
            using var result = await http.GetAsync("api/v1/tracks");
            if (!result.IsSuccessStatusCode || mock.Calls != 2) throw new Exception("Cooldown failed to expire");
        }
    }

    private static void Preferences()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var profile = new GarageSetupPreference(dir.FullName);
            var other = new GarageSetupPreference(Path.Combine(dir.FullName, "other"));
            if (profile.Load() != GarageClient.Setup.All) throw new Exception("Unexpected default");
            foreach (var choice in new[] { GarageClient.Setup.Fixed, GarageClient.Setup.Open, GarageClient.Setup.All })
                if (!profile.Save(choice) || new GarageSetupPreference(dir.FullName).Load() != choice ||
                    other.Load() != GarageClient.Setup.All) throw new Exception("Wrong saved preference");
        }
        finally { dir.Delete(true); }
    }

    private static async Task PagedCatalog()
    {
        var mock = new BrowserMock { Paged = true, Repeat = true };
        using var http = new HttpClient(mock);
        var client = new GarageClient(http);
        try
        {
            await client.Catalog("test", default);
            throw new Exception("Repeated catalog was accepted");
        }
        catch (GarageError) when (mock.Routes.Count == 2) { }
        mock.Repeat = false;
        var result = await client.Catalog("test", default);
        if (result.Tracks.Length != 2 || result.Cars.Length != 2 || mock.Routes.Count != 6)
            throw new Exception("Incomplete catalog");
    }

    private sealed class BrowserMock : HttpMessageHandler
    {
        public bool Paged, Repeat;
        public object? SearchResponse;
        public readonly List<string> Routes = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri!;
            Routes.Add(url.PathAndQuery);
            var car = new { id = 4, name = "GT", platform = "iracing" };
            var track = new { id = 8, name = "Circuit", variant = "GP", platform = "iracing" };
            object Lap(string id, string name) => new { id, driver = new { firstName = name, lastName = "Test" }, car, track, lapTime = 119.358 };
            object data = url.AbsolutePath switch
            {
                "/api/v1/tracks" when Paged => new { items = new[] { track with { id = !Repeat && url.Query.Contains("offset=1") ? 9 : 8 } }, total = 2 },
                "/api/v1/cars" when Paged && url.Query.Contains("offset=2") => new { items = new[] { car with { id = 5 } }, total = 3 },
                "/api/v1/cars" when Paged => new { items = new[] { car, car with { id = 7, platform = "other" } }, total = 3 },
                "/api/v1/cars" => new { items = new[] { car, car with { platform = "other" } }, total = 2 },
                "/api/v1/tracks" => new { items = new[] { track }, total = 1 },
                "/api/v1/laps" => SearchResponse ?? new { items = new[] { Lap("A", "One"), Lap("B", "One"), Lap("C", "Two") }, total = 53 },
                _ => throw new Exception("Unexpected API route")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(data) });
        }
    }

    private static async Task Catalog()
    {
        var mock = new BrowserMock();
        using var http = new HttpClient(mock);
        var client = new GarageClient(http);
        var catalog = await client.Catalog("test", default);
        await client.Catalog("test", default);
        if (catalog.Tracks.Single().Label != "Circuit · GP" || catalog.Cars.Single().Id != 4 || mock.Routes.Count != 2)
            throw new Exception("Invalid catalog or cache miss");
        client.ClearCatalog();
        await client.Catalog("test", default);
        if (mock.Routes.Count != 4) throw new Exception("Stale catalog");
    }

    private static async Task Search()
    {
        var mock = new BrowserMock();
        using var http = new HttpClient(mock);
        var client = new GarageClient(http);
        var page = await client.Search(8, 4, GarageClient.Setup.Fixed, 50, "test", default);
        await client.Search(8, null, GarageClient.Setup.Open, 0, "test", default);
        await client.Search(8, null, GarageClient.Setup.All, 0, "test", default);
        const string prefix = "/api/v1/laps?tracks=8&group=none&limit=50&offset=";
        if (!mock.Routes.SequenceEqual([prefix + "50&cars=4&sessionSetupTypes=2", prefix + "0&sessionSetupTypes=1", prefix + "0"]) ||
            page.Total != 53 || page.Items.Length != 3 || page.Items[2].DriverName != "Two Test" ||
            page.Items[1].TimeLabel != "01:59.358")
            throw new Exception("Wrong search filters or results");
    }

    private static async Task Import()
    {
        var handler = new Mock();
        using var http = new HttpClient(handler);
        var reference = await new GarageClient(http).Download($"https://garage61.net/app/laps/{Id}", "test", default);
        var state = new DesktopState();
        if (!state.SetReference(reference) || state.Snapshot().ReferenceTime != "01:46.138" ||
            reference.Imported.Telemetry.Samples.Count != 1000 || handler.Calls != 2 ||
            reference.Imported.Claim?.Configuration != "Grand Prix")
            throw new Exception("Wrong imported lap.");
    }

    private static async Task InvalidSearch()
    {
        var mock = new BrowserMock();
        using var http = new HttpClient(mock);
        var client = new GarageClient(http);
        Task<GarageClient.Page<GarageClient.LapDetails>> Query() =>
            client.Search(8, null, GarageClient.Setup.All, 0, "test", default);
        var car = new { name = "Car", platform = "iracing" };
        var track = new { name = "Circuit", platform = "iracing" };
        foreach (object? item in new object?[] { null, new { id = Id, track, lapTime = 100.0 },
                     new { id = Id, car, lapTime = 100.0 }, new { id = Id, car, track, lapTime = 1e99 } })
        {
            mock.SearchResponse = new { items = new[] { item }, total = 1 };
            await ExpectBlock(() => Query());
        }
        mock.SearchResponse = null;
        if ((await Query()).Items.Length != 3 || mock.Routes.Count != 5)
            throw new Exception("Invalid search result cached");
    }

    private static async Task StructuredMetadata()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var mock = new Mock { Car = "Model - GT4", Track = "Circuit (East)", Variant = "GP / Full" };
            using var http = new HttpClient(mock);
            var reference = await new GarageClient(http).Download(Id, "test", default);
            var store = new ReferenceStore(dir.FullName);
            store.Save(reference, null);
            var restored = store.Load()!.Value.Reference;
            if (reference.Imported.Claim != restored.Imported.Claim ||
                restored.Imported.Claim is not { Car: "Model - GT4", Track: "Circuit (East)", Configuration: "GP / Full" })
                throw new Exception("Structured API metadata lost");
            string path = Path.Combine(dir.FullName, "last-reference.json");
            var corrupt = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            corrupt["ApiClaim"]!["Track"] = "Somewhere else";
            File.WriteAllText(path, corrupt.ToJsonString());
            try { store.Load(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Corrupt reference metadata accepted");
        }
        finally { dir.Delete(true); }
    }

    private static async Task UnknownVariant()
    {
        using var http = new HttpClient(new Mock { Track = "Circuit (East)", Variant = "" });
        var reference = await new GarageClient(http).Download(Id, "test", default);
        var state = new DesktopState();
        if (state.SetReference(reference) || !state.SetReference(reference, new("Circuit (East)", "GP")))
            throw new Exception("Missing variant should require explicit confirmation on the original track");
    }

    private static async Task Denied()
    {
        foreach (var status in new[] { HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests })
        {
            var handler = new Mock { Status = status, CsvStatus = HttpStatusCode.Forbidden };
            using var http = new HttpClient(handler);
            try { await new GarageClient(http).Download(Id, "test", default); }
            catch (GarageError error) when (handler.Calls == (status == HttpStatusCode.OK ? 2 : 1))
            {
                if (error.Message.Contains("Import CSV") != (status != HttpStatusCode.TooManyRequests))
                    throw new Exception("Only denied lap access should suggest CSV import.");
                continue;
            }
            throw new Exception("Unexpected API access.");
        }
    }

    private static void InvalidLink()
    {
        foreach (var input in new[] { "https://example.com/" + Id, $"{Id}/{Id}", "abc" })
        {
            try { GarageClient.ParseId(input); }
            catch (GarageError) { continue; }
            throw new Exception("Invalid link accepted.");
        }
    }

    private sealed class Mock : HttpMessageHandler
    {
        public int Calls;
        public string Car = "Car", Track = "Circuit", Variant = "Grand Prix";
        public HttpStatusCode CsvStatus = HttpStatusCode.OK;
        public HttpStatusCode Status = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            string url = "https://garage61.net/api/v1/laps/" + Id + (Calls == 1 ? "" : "/csv");
            if (request.RequestUri?.AbsoluteUri != url || request.Headers.Authorization?.ToString() != "Bearer test")
                throw new Exception("Incorrect request.");
            var response = new HttpResponseMessage(Calls == 1 ? Status : CsvStatus);
            if (Calls == 1)
                response.Content = JsonContent.Create(new
                {
                    id = Id, driver = new { firstName = "Test", lastName = "Driver" },
                    car = new { name = Car, platform = "iracing" },
                    track = new { name = Track, variant = Variant, platform = "iracing" },
                    lapTime = 106.138, canViewTelemetry = false
                });
            else
                response.Content = new StringContent("LapDistPct,Brake\n" + string.Join('\n',
                    Enumerable.Range(0, 1000).Select(i => FormattableString.Invariant($"{i / 1000d},0"))));
            return Task.FromResult(response);
        }
    }
}
