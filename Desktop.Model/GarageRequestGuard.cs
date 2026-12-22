using System.Net;

namespace AlmostCoach.Desktop.Model;

// Shared by the Garage 61 data and OAuth clients for the life of the app.
public sealed class GarageRequestGuard(HttpMessageHandler inner, TimeProvider? time = null)
    : DelegatingHandler(inner)
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly object gate = new();
    private DateTimeOffset blockedUntil;
    private DateTimeOffset nextSearch;
    private bool searching;

    private GarageError Limited(DateTimeOffset now) =>
        new($"Garage 61 rate limit reached. Try again in {Math.Ceiling((blockedUntil - now).TotalSeconds):0} s.");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        bool search = request.RequestUri?.AbsolutePath == "/api/v1/laps";
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (now < blockedUntil) throw Limited(now);
            if (search)
            {
                if (searching || now < nextSearch)
                    throw new GarageError("Please wait a second before searching again.");
                searching = true;
                nextSearch = now.AddSeconds(1);
            }
        }

        try
        {
            var response = await base.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.TooManyRequests)
                return response;

            using (response)
            {
                var retry = response.Headers.RetryAfter;
                lock (gate)
                {
                    var now = clock.GetUtcNow();
                    var delay = retry?.Delta ?? (retry?.Date - (response.Headers.Date ?? now));
                    if (delay is null || delay <= TimeSpan.Zero) delay = TimeSpan.FromMinutes(1);
                    var until = delay >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay.Value;
                    if (until > blockedUntil) blockedUntil = until;
                    throw Limited(now);
                }
            }
        }
        finally
        {
            if (search) lock (gate) searching = false;
        }
    }
}
