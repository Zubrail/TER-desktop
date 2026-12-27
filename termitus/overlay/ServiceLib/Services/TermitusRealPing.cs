using System.Net;

namespace ServiceLib.Services;

/// <summary>Two best-effort samples within the existing total budget. Cancellation is never a success.</summary>
public sealed record TermitusPingPair(int FirstMs = -1, int RepeatMs = -1, int Attempts = 0)
{
    public int Successful => (FirstMs > 0 ? 1 : 0) + (RepeatMs > 0 ? 1 : 0);
    public int BestMs => FirstMs > 0 && RepeatMs > 0 ? Math.Min(FirstMs, RepeatMs) : FirstMs > 0 ? FirstMs : RepeatMs;
    // Never paint a cold/slow or incomplete pair green from its warm minimum.
    public int ClassificationMs => Successful == 2 ? Math.Max(FirstMs, RepeatMs) : 0;
}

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
        => (await MeasurePairAsync(url, proxy, cancellationToken).ConfigureAwait(false)).BestMs;

    public static async Task<TermitusPingPair> MeasurePairAsync(string url, IWebProxy? proxy,
        CancellationToken cancellationToken = default, TimeSpan? budget = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target) || target.Scheme is not ("http" or "https"))
            throw new ArgumentException("Invalid real-ping target");
        using var handler = new SocketsHttpHandler { Proxy = proxy, UseProxy = proxy != null, ConnectTimeout = Global.LocalFetch, AllowAutoRedirect = !RequiresNoContent(target) };
        using var client = new HttpClient(handler);
        return await SamplePairAsync(target, (target, ct) => client.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, ct), cancellationToken, budget).ConfigureAwait(false);
    }

    public static async Task<int> SampleAsync(Uri target, Func<Uri, CancellationToken, Task<HttpResponseMessage>> send,
        CancellationToken cancellationToken = default)
        => (await SamplePairAsync(target, send, cancellationToken).ConfigureAwait(false)).BestMs;

    public static async Task<TermitusPingPair> SamplePairAsync(Uri target,
        Func<Uri, CancellationToken, Task<HttpResponseMessage>> send,
        CancellationToken cancellationToken = default, TimeSpan? budget = null)
    {
        var totalBudget = budget ?? Global.LocalFetch;
        using var timeout = new CancellationTokenSource(totalBudget);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var budgetWatch = Stopwatch.StartNew();
        var samples = new[] { -1, -1 };
        var attempts = 0;
        try
        {
            for (var i = 0; i < 2; i++)
            {
                attempts++;
                var timer = Stopwatch.StartNew();
                using var response = await send(target, linked.Token).ConfigureAwait(false);
                timer.Stop();
                linked.Token.ThrowIfCancellationRequested(); // Never accept a response completed after the total deadline.
                if (budgetWatch.Elapsed >= totalBudget) break; // Timer callbacks can themselves be delayed.
                if (ExpectedResponse(target, response))
                {
                    var ms = (int)Math.Clamp(timer.ElapsedMilliseconds, 1, int.MaxValue);
                    samples[i] = ms;
                }
                if (i == 0) await Task.Delay(100, linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) { } // Internal deadline keeps an already confirmed response.
        cancellationToken.ThrowIfCancellationRequested();
        return new(samples[0], samples[1], attempts);
    }
}
