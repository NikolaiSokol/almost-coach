using System.Reflection;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using AlmostCoach.Desktop.Model;

namespace AlmostCoach.Desktop;

internal sealed class GarageLogin(string folder)
{
    private static readonly string ClientId = typeof(GarageLogin).Assembly
        .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>()
        .SingleOrDefault(a => a.Key == "Garage61ClientId")?.Value ?? "";
    internal static bool Configured => !string.IsNullOrWhiteSpace(ClientId);
    private const string Callback = "http://127.0.0.1:53621/oauth/garage61/callback";
    private readonly string path = Path.Combine(folder, "garage61.bin");
    internal static readonly HttpClient Http = new(new GarageRequestGuard(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All
    })) { Timeout = TimeSpan.FromSeconds(45), MaxResponseContentBufferSize = 32 * 1024 * 1024 };

    private sealed record Credentials(string Access, string? Refresh, DateTimeOffset Expires);

    internal bool Connected => Configured && File.Exists(path);
    internal void Disconnect() => File.Delete(path);

    private static string Encode(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal async Task Connect(CancellationToken ct)
    {
        string state = Encode(RandomNumberGenerator.GetBytes(32));
        string verifier = Encode(RandomNumberGenerator.GetBytes(32));
        string challenge = Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string url = $"https://garage61.net/app/account/oauth?response_type=code&client_id={ClientId}" +
            $"&redirect_uri={Uri.EscapeDataString(Callback)}&scope=driving_data&state={state}" +
            $"&code_challenge={challenge}&code_challenge_method=S256";
        using var listener = new TcpListener(IPAddress.Loopback, new Uri(Callback).Port);
        listener.ExclusiveAddressUse = true;
        listener.Start();
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        string code = await Receive(listener, state, ct);
        listener.Stop();
        await Exchange(new()
        {
            ["grant_type"] = "authorization_code", ["code"] = code,
            ["redirect_uri"] = Callback, ["code_verifier"] = verifier
        }, null, ct);
    }

    private static async Task<string> Receive(TcpListener listener, string state, CancellationToken ct)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            using var stream = client.GetStream();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                var buffer = new byte[16384];
                int size = 0;
                while (size < buffer.Length)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(size), timeout.Token);
                    if (read == 0) break;
                    size += read;
                    if (buffer.AsSpan(0, size).IndexOf("\r\n\r\n"u8) >= 0) break;
                }
                var lines = Encoding.ASCII.GetString(buffer, 0, size).Split("\r\n");
                var request = lines[0].Split(' ');
                var callback = new Uri(Callback);
                if (request.Length != 3 || request[0] != "GET" ||
                    !request[1].StartsWith(callback.AbsolutePath + "?", StringComparison.Ordinal) ||
                    !lines.Contains("Host: " + callback.Authority, StringComparer.OrdinalIgnoreCase))
                    continue;
                var query = HttpUtility.ParseQueryString(request[1].Substring(callback.AbsolutePath.Length));
                if (query["state"] != state)
                    continue;
                const string reply = "HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\n" +
                    "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n" +
                    "Return to ALMOST COACH to check your connection. You can close this tab.";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(reply), timeout.Token);
                if (query["error"] != null || string.IsNullOrEmpty(query["code"]))
                    throw new GarageError("Authorization cancelled or denied by Garage 61.");
                return query["code"]!;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (IOException) { }
        }
    }

    internal async Task<string> Token(CancellationToken ct)
    {
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        var saved = JsonSerializer.Deserialize<Credentials>(bytes) ?? throw new GarageError("Reconnect Garage 61.");
        if (saved.Expires > DateTimeOffset.UtcNow.AddMinutes(1))
            return saved.Access;
        if (string.IsNullOrEmpty(saved.Refresh))
            throw new GarageError("Session expired. Disconnect and connect again.");
        return await Exchange(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = saved.Refresh },
            saved.Refresh, ct);
    }

    private async Task<string> Exchange(Dictionary<string, string> fields, string? previousRefresh, CancellationToken ct)
    {
        fields["client_id"] = ClientId;
        using var body = new FormUrlEncodedContent(fields);
        using var response = await Http.PostAsync("https://garage61.net/api/oauth/token", body, ct);
        if (!response.IsSuccessStatusCode)
            throw new GarageError($"Garage 61 sign-in failed (HTTP {(int)response.StatusCode}). Reconnect and try again.");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var json = doc.RootElement;
        if (!json.TryGetProperty("access_token", out var access) || string.IsNullOrEmpty(access.GetString()))
            throw new GarageError("Garage 61 returned an invalid sign-in response.");
        var credentials = new Credentials(access.GetString()!,
            json.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString() ?? previousRefresh : previousRefresh,
            DateTimeOffset.UtcNow.AddSeconds(json.TryGetProperty("expires_in", out var expiry) ? expiry.GetInt32() : 3600));
        var encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(credentials), null, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(folder);
        string temp = path + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
        return credentials.Access;
    }
}
