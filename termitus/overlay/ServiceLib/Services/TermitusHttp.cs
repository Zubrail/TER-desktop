namespace ServiceLib.Services;

/// <summary>Status + body of one call. Status null = no HTTP answer at all (offline, timeout, TLS).</summary>
public sealed record TermitusHttpResult(int? Status, string? Body, TimeSpan? RetryAfter = null, string? TrialReason = null)
{
    public bool IsSuccess => Status is >= 200 and < 300;
}

/// <summary>
/// Small HTTP transport for the TER endpoints (login, support). Rules:
///  - the URL is a secret (subscription token / login code inside): never logged,
///    exceptions are logged by type only;
///  - through the local SOCKS inbound when a port is given (we are connected),
///    falling back to direct for read-only requests only;
///  - bodies capped at 256 KB; clients are reused (support polls every 10 s
///    while its page is open, a new TLS handshake each time would be wasteful).
/// </summary>
public static class TermitusHttp
{
    private const string _tag = "TermitusHttp";
    private const int MaxBody = 256 * 1024;
    private static readonly object _lock = new();
    private static HttpClient? _direct;
    private static HttpClient? _noRedirectDirect;
    private static (int Port, string? Pass, HttpClient Client)? _noRedirectSocks;
    private static (int Port, string? Pass, HttpClient Client)? _socks;

    public static string UserAgent => Utils.GetVersion(false);

    private static HttpClient NewClient(IWebProxy? proxy, bool allowRedirects = true) => new(new SocketsHttpHandler
    {
        Proxy = proxy,
        AllowAutoRedirect = allowRedirects,
        UseProxy = proxy != null,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan, // per-request timeout via CancellationToken
    };

    /// <summary>The shared client for a route (null = direct); used by the updater's download.</summary>
    public static HttpClient ClientFor(int? socksPort) => Client(socksPort);

    private static HttpClient Client(int? socksPort, bool allowRedirects = true)
    {
        lock (_lock)
        {
            if (socksPort is not > 0)
            {
                return allowRedirects ? _direct ??= NewClient(null) : _noRedirectDirect ??= NewClient(null, false);
            }
            var previous = allowRedirects ? _socks : _noRedirectSocks;
            if (previous is { } s && s.Port == socksPort && s.Pass == TermitusLocalGuard.Pass)
            {
                return s.Client;
            }
            var c = NewClient(TermitusLocalGuard.Proxy(socksPort.Value), allowRedirects);
            if (allowRedirects) _socks = (socksPort.Value, TermitusLocalGuard.Pass, c);
            else _noRedirectSocks = (socksPort.Value, TermitusLocalGuard.Pass, c); // the old one is left for the GC: in-flight requests may still use it
            return c;
        }
    }

    public static Task<TermitusHttpResult> GetAsync(string url, int? socksPort, TimeSpan timeout, CancellationToken ct)
        => SendAsync(HttpMethod.Get, url, null, socksPort, timeout, ct);

    /// <summary>Optional authenticated hints must come from the requested origin, never a redirect target.</summary>
    public static Task<TermitusHttpResult> GetOriginBoundAsync(string url, TimeSpan timeout, CancellationToken ct)
        => SendAsync(HttpMethod.Get, url, null, null, timeout, ct, allowRedirects: false);

    public static Task<TermitusHttpResult> PostJsonAsync<T>(string url, T body, int? socksPort, TimeSpan timeout, CancellationToken ct)
        => SendAsync(HttpMethod.Post, url, JsonSerializer.Serialize(body), socksPort, timeout, ct);

    /// <param name="userAgent">null = TER/version; the updater passes the bare generic "TER" (no version, no identifiers).</param>
    public static async Task<TermitusHttpResult> SendAsync(HttpMethod method, string url, string? json, int? socksPort,
        TimeSpan timeout, CancellationToken ct, string? userAgent = null, string? loginVerifier = null, bool allowRedirects = true)
    {
        int?[] routes = socksPort is > 0 ? [socksPort, null] : [null];
        foreach (var port in routes)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try
            {
                using var req = new HttpRequestMessage(method, url);
                req.Headers.UserAgent.TryParseAdd(userAgent ?? UserAgent);
                req.Headers.Accept.ParseAdd("application/json");
                if (loginVerifier != null)
                    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", loginVerifier);
                if (json != null)
                {
                    req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                }
                using var resp = await Client(port, allowRedirects).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                string? body = null;
                if (resp.Content.Headers.ContentLength is null or <= MaxBody)
                {
                    try
                    {
                        // Bound decompressed bytes while reading, not after allocating the entire response.
                        // LoadIntoBufferAsync also preserves HttpContent's charset/BOM handling below.
                        await resp.Content.LoadIntoBufferAsync(MaxBody, cts.Token);
                        body = await resp.Content.ReadAsStringAsync(cts.Token);
                    }
                    catch (HttpRequestException) when (!cts.IsCancellationRequested)
                    {
                        // Headers arrived but the body is oversized or incomplete. Do not replay a POST.
                        return new TermitusHttpResult(null, null);
                    }
                }
                if (resp.Content.Headers.ContentLength is > MaxBody)
                    return new TermitusHttpResult(null, null);
                string? reason = resp.Headers.TryGetValues("X-Trial-Reason", out var rv) ? rv.FirstOrDefault() : null;
                return new TermitusHttpResult((int)resp.StatusCode, body, RetryAfterOf(resp), reason);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Logging.SaveLog($"{_tag}: request failed via {(port == null ? "direct" : "proxy")} ({ex.GetType().Name})");
                // A failed response does not prove a state-changing request was not committed.
                // Read-only calls may change routes; POST must return uncertainty instead of sending twice.
                if (method != HttpMethod.Get && method != HttpMethod.Head)
                    return new TermitusHttpResult(null, null);
            }
        }
        return new TermitusHttpResult(null, null);
    }

    /// <summary>Retry-After (seconds or HTTP date), capped at 10 min; null when absent.</summary>
    private static TimeSpan? RetryAfterOf(HttpResponseMessage resp)
    {
        var ra = resp.Headers.RetryAfter;
        TimeSpan? t = ra?.Delta ?? (ra?.Date is { } d ? d - DateTimeOffset.UtcNow : null);
        return t is { } v ? TimeSpan.FromSeconds(Math.Clamp(v.TotalSeconds, 0, 600)) : null;
    }

    public static bool IsSafeBrowserUrl(string? url)
        => url != null && !url.Any(char.IsControl)
           && Uri.TryCreate(url, UriKind.Absolute, out var u)
           && u.Scheme == Uri.UriSchemeHttps && u.UserInfo.Length == 0 && u.Host.Length > 0;

    /// <summary>
    /// Opens an https link in the browser / Telegram. Unlike ProcUtils.ProcessStart it
    /// never logs the exception message (it could carry the URL with a login code).
    /// </summary>
    public static bool OpenUrl(string url)
    {
        // Defense in depth: no future caller may pass a file/custom executable URI to the OS shell.
        if (!IsSafeBrowserUrl(url))
        {
            Logging.SaveLog($"{_tag}: rejected non-https browser target");
            return false;
        }
        if (TermitusTestHooks.NoOpen)
        {
            Logging.SaveLog($"{_tag}: open link suppressed (test instance, {(TermitusAccount.IsSafeRenewUrl(url) ? "our https link" : "other link")})");
            return true;
        }
        try
        {
            using var p = Process.Start(new ProcessStartInfo { FileName = new Uri(url).AbsoluteUri, UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: open link failed ({ex.GetType().Name})");
            return false;
        }
    }
}
