using System.Net;

namespace ServiceLib.Services;

/// <summary>Two best-effort samples within the existing total budget. Cancellation is never a success.</summary>
public static class TermitusRealPing
{
    // Built-in generate_204 endpoints have an exact status contract. Other configured URLs retain normal 2xx semantics.
    public static bool RequiresNoContent(Uri target) =>
        Global.SpeedPingTestUrls.Where(url => url.EndsWith("/generate_204", StringComparison.Ordinal))
            .Any(url => Uri.Compare(new Uri(url), target, UriComponents.SchemeAndServer | UriComponents.PathAndQuery,
                UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) == 0);

    public static bool ExpectedResponse(Uri target, HttpResponseMessage response) =>
        RequiresNoContent(target) ? response.StatusCode == HttpStatusCode.NoContent : response.IsSuccessStatusCode;

    public static async Task<int> MeasureAsync(string url, IWebProxy? proxy, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target) || target.Scheme is not ("http" or "https"))
            throw new ArgumentException("Invalid real-ping target");
        using var handler = new SocketsHttpHandler { Proxy = proxy, UseProxy = proxy != null, ConnectTimeout = Global.LocalFetch, AllowAutoRedirect = !RequiresNoContent(target) };
        using var client = new HttpClient(handler);
        return await SampleAsync(target, (target, ct) => client.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, ct), cancellationToken);
    }

    public static async Task<int> SampleAsync(Uri target, Func<Uri, CancellationToken, Task<HttpResponseMessage>> send,
        CancellationToken cancellationToken = default)
    {
        using var timeout = new CancellationTokenSource(Global.LocalFetch);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var budget = Stopwatch.StartNew();
        var best = -1;
        try
        {
            for (var i = 0; i < 2; i++)
            {
                var timer = Stopwatch.StartNew();
                using var response = await send(target, linked.Token).ConfigureAwait(false);
                timer.Stop();
                linked.Token.ThrowIfCancellationRequested(); // Never accept a response completed after the total deadline.
                if (budget.Elapsed >= Global.LocalFetch) break; // Timer callbacks can themselves be delayed.
                if (ExpectedResponse(target, response))
                {
                    var ms = (int)Math.Clamp(timer.ElapsedMilliseconds, 1, int.MaxValue);
                    best = best > 0 ? Math.Min(best, ms) : ms;
                }
                if (i == 0) await Task.Delay(100, linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) { } // Internal deadline keeps an already confirmed response.
        cancellationToken.ThrowIfCancellationRequested();
        return best;
    }
}
