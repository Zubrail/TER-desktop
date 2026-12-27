using System.Net.Http;

namespace ServiceLib.Services;

/// <summary>First-party declared installation, not hardware identity or authentication.
/// Separate from trial install_id. Never log the identifier or send it to other origins.</summary>
public static class TermitusClientIdentity
{
    public const string HeaderName = "X-TER-Install-Id";
    private static readonly object Gate = new();
    public static bool IsValid(string? value) => value is { Length: 64 }
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    // Read back a durable write before sending; persistence failure must not silently
    // become a legacy/shared request or generate a new device on each retry.
    public static string? GetOrCreate(Func<string?> read, Action<string> write, Func<string> generate)
    {
        lock (Gate)
        {
            try
            {
                var existing = read();
                if (IsValid(existing)) return existing;
                // A corrupted existing identity is not permission to register a replacement.
                if (!string.IsNullOrEmpty(existing)) return null;
                var id = generate();
                if (!IsValid(id)) return null;
                write(id);
                return read() == id ? id : null;
            }
            catch { return null; } // Best-effort identity; no secret-bearing exception text.
        }
    }

    public static string? Id() => TermitusSettings.ClientInstallId();

    private static bool IsOrigin(Uri uri) => uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("termitus.online", StringComparison.OrdinalIgnoreCase)
        && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    public static bool IsLogin(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u)
        && IsOrigin(u) && u.AbsolutePath == "/app/login/start" && u.Query.Length == 0 && u.Fragment.Length == 0;

    private static bool IsFeedPath(Uri u) => u.Host.Equals("termitus.online", StringComparison.OrdinalIgnoreCase)
        && Regex.IsMatch(u.AbsolutePath, "^/subscription/[A-Za-z0-9_-]{1,128}$");

    private static bool IsTest(Uri u)
    {
        string? test = null;
        foreach (var part in u.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            var key = Uri.UnescapeDataString(pair[0].Replace('+', ' '));
            if (key == "test") test = pair.Length == 2 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : string.Empty;
        }
        return test == "1";
    }

    // A noncanonical first-party normal feed must fail closed, not become a legacy fetch.
    public static bool MustUseIdentity(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u)
        && IsFeedPath(u) && !IsTest(u);

    // Fragments are not transmitted by HTTP; a local #title remains the same normal feed.
    public static bool IsFeed(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u)
        && IsOrigin(u) && IsFeedPath(u) && !IsTest(u);

    public static bool IsConflict(string url, HttpStatusCode? status, string? reason)
        => IsFeed(url) && status == HttpStatusCode.Conflict && reason == "client_identity_conflict";

    public static bool IsDeviceLimit(string url, HttpStatusCode? status, string? reason)
        => IsFeed(url) && status == HttpStatusCode.Forbidden && reason == "device_limit_reached";

    public static void ReportDeviceLimit(string url, HttpResponseMessage response, Action? notice = null)
    {
        var reasons = response.Headers.TryGetValues("X-TER-Device-Reason", out var values) ? values.Take(2).ToArray() : [];
        var reason = reasons.Length == 1 ? reasons[0] : null;
        if (IsDeviceLimit(url, response.StatusCode, reason))
            (notice ?? (() => NoticeManager.Instance.Enqueue(TermitusLocale.Current.DeviceLimitReached)))();
    }

    public static bool IsPreparing(string url, HttpStatusCode? status)
        => IsFeed(url) && status == HttpStatusCode.ServiceUnavailable;

    public static HttpMessageHandler Wrap(SocketsHttpHandler handler, string url)
    {
        if (!MustUseIdentity(url)) return handler;
        if (!IsFeed(url)) throw new InvalidOperationException("Installation identity requires canonical HTTPS origin");
        handler.AllowAutoRedirect = false;
        return WrapFeed(handler, Id);
    }

    // Injected provider makes actual HTTP message behavior testable without networking/settings.
    public static HttpMessageHandler WrapFeed(HttpMessageHandler handler, Func<string?> identity)
        => new FeedHandler(handler, identity);

    private sealed class FeedHandler(HttpMessageHandler inner, Func<string?> identity) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get && IsFeed(request.RequestUri?.AbsoluteUri))
            {
                if (request.Headers.Host is { Length: > 0 } host
                    && !host.Equals("termitus.online", StringComparison.OrdinalIgnoreCase)
                    && !host.Equals("termitus.online:443", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Installation identity origin mismatch");
                var id = identity();
                if (!IsValid(id)) throw new InvalidOperationException("Installation identity unavailable");
                request.Headers.Remove(HeaderName);
                request.Headers.TryAddWithoutValidation(HeaderName, id);
            }
            return base.SendAsync(request, ct);
        }
    }
}
