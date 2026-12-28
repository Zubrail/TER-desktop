using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace ServiceLib.Services;

public enum TermitusEnrollmentKind { Pending, Preparing, Denied, Expired, Limit, Required, Invalid }

public sealed record TermitusEnrollmentState(TermitusEnrollmentKind Kind, int? RequestId = null, DateTimeOffset? ExpiresAt = null, TimeSpan? RetryAfter = null)
{
    public bool Terminal => Kind is TermitusEnrollmentKind.Denied or TermitusEnrollmentKind.Expired;
    public string Message(bool en) => Kind switch
    {
        TermitusEnrollmentKind.Pending => en ? $"Waiting for the main device's approval. Request #{RequestId}."
            : $"Ожидаем разрешения главного устройства. Заявка №{RequestId}. ",
        TermitusEnrollmentKind.Preparing => en ? "The subscription is being prepared. Existing profiles are unchanged; press Retry later." : "Подписка готовится. Рабочие профили сохранены; повторите позже.",
        TermitusEnrollmentKind.Denied => en ? "The main device declined this request. Existing connections are unchanged." : "Главное устройство отклонило заявку. Текущие подключения сохранены.",
        TermitusEnrollmentKind.Expired => en ? "This request expired. Existing connections are unchanged." : "Срок заявки истёк. Текущие подключения сохранены.",
        TermitusEnrollmentKind.Limit => en ? "Too many requests are waiting for approval. Try again later." : "Слишком много заявок ожидают разрешения. Повторите позже.",
        TermitusEnrollmentKind.Required => en ? "This account requires approval of this TER installation." : "Для этого аккаунта нужно разрешение на эту установку TER.",
        _ => en ? "Could not read the access request. Existing profiles are unchanged." : "Не удалось прочитать заявку на доступ. Рабочие профили сохранены."
    };
}

/// <summary>Fixed, non-secret failure; never include feed URL, body or installation identity.</summary>
public sealed class TermitusEnrollmentException(TermitusEnrollmentState state) : Exception("TER enrollment response")
{
    public TermitusEnrollmentState State { get; } = state;
}

/// <summary>Typed normal-feed responses, before any 2xx body can become profiles.</summary>
public static class TermitusEnrollment
{
    // A single operation-local capture bridges upstream's existing caught download
    // error to the importing UI. No registry, timer, service or persistent raw ID.
    private static readonly AsyncLocal<Capture?> Current = new();
    public static bool StopAutomaticRetry => Current.Value?.State is { Kind: not TermitusEnrollmentKind.Preparing };
    public sealed class Capture : IDisposable
    {
        private readonly Capture? _previous;
        private readonly string? _expectedUrl;
        private readonly Func<bool>? _isCurrentOwner;
        internal string? ExpectedSubId { get; }
        private readonly bool _requireDeviceHandoff;
        internal bool RequireDeviceHandoff => _requireDeviceHandoff || (_previous?.RequireDeviceHandoff ?? false);
        public TermitusEnrollmentState? State { get; internal set; }
        public TermitusDeviceFeedHandoff? Handoff { get; private set; }
        internal Capture(Capture? previous, string? expectedUrl, string? expectedSubId, Func<bool>? isCurrentOwner, bool requireDeviceHandoff)
        { _previous = previous; _expectedUrl = expectedUrl; ExpectedSubId = expectedSubId; _isCurrentOwner = isCurrentOwner; _requireDeviceHandoff = requireDeviceHandoff; }
        internal bool OwnerIsCurrent() => (_isCurrentOwner?.Invoke() ?? true) && (_previous?.OwnerIsCurrent() ?? true);
        private bool Matches(string url) => _expectedUrl == null || TermitusDeviceFeedHandoff.SameSource(_expectedUrl, url);
        internal void Record(string url, TermitusEnrollmentState state)
        {
            if (!Matches(url)) return;
            State = state;
            _previous?.Record(url, state);
        }
        internal void RecordHandoff(TermitusDeviceFeedHandoff handoff)
        {
            if (!Matches(handoff.SourceUrl)) return;
            Handoff = new(handoff.SourceUrl, handoff.TargetUrl, OwnerIsCurrent);
            _previous?.RecordHandoff(handoff);
        }
        public void Dispose() => Current.Value = _previous;
    }
    public static Capture BeginCapture(string? expectedUrl = null, string? expectedSubId = null, Func<bool>? isCurrentOwner = null, bool requireDeviceHandoff = false)
    {
        var capture = new Capture(Current.Value, expectedUrl, expectedSubId, isCurrentOwner, requireDeviceHandoff);
        Current.Value = capture;
        return capture;
    }

    public static TermitusEnrollmentState? Parse(string url, int status, string? body)
    {
        if (!TermitusClientIdentity.IsFeed(url)) return null;
        if (status == 503) return new(TermitusEnrollmentKind.Preparing);
        if (status is not (202 or 410 or 429 or 403)) return null;
        try
        {
            if (body is null || body.Length > 4096) return status == 202 ? new(TermitusEnrollmentKind.Invalid) : null;
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("code", out var c) || c.ValueKind != JsonValueKind.String)
                return status == 202 ? new(TermitusEnrollmentKind.Invalid) : null;
            var code = c.GetString();
            if (status == 202)
            {
                if (code != "enrollment_pending" || !root.TryGetProperty("request_id", out var id)
                    || id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var n) || n <= 0
                    || !root.TryGetProperty("expires_at", out var expiry) || expiry.ValueKind != JsonValueKind.String
                    || TermitusAccountApi.ParseTime(expiry.GetString()) is not { } at)
                    return new(TermitusEnrollmentKind.Invalid);
                return new(TermitusEnrollmentKind.Pending, n, at);
            }
            return (status, code) switch
            {
                (410, "enrollment_denied") => new(TermitusEnrollmentKind.Denied),
                (410, "enrollment_expired") => new(TermitusEnrollmentKind.Expired),
                (429, "enrollment_limit") => new(TermitusEnrollmentKind.Limit),
                (403, "enrollment_required") => new(TermitusEnrollmentKind.Required),
                _ => null
            };
        }
        catch (JsonException) { return status == 202 ? new(TermitusEnrollmentKind.Invalid) : null; }
    }

    public static async Task<TermitusEnrollmentState?> ReadAsync(string url, HttpResponseMessage response, CancellationToken ct = default)
    {
        if (!TermitusClientIdentity.IsFeed(url)) return null;
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable) return new(TermitusEnrollmentKind.Preparing);
        if ((int)response.StatusCode is not (202 or 410 or 429 or 403)) return null;
        try
        {
            await response.Content.LoadIntoBufferAsync(4096, ct);
            var state = Parse(url, (int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
            if (state?.Kind == TermitusEnrollmentKind.Pending)
            {
                var retry = response.Headers.RetryAfter;
                var interval = retry?.Delta ?? (retry?.Date is { } at ? at - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(5));
                state = state with { RetryAfter = interval < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : interval };
            }
            return state;
        }
        catch (HttpRequestException) { return response.StatusCode == HttpStatusCode.Accepted ? new(TermitusEnrollmentKind.Invalid) : null; }
    }

    public static async Task ThrowIfBlockedAsync(string url, HttpResponseMessage response, CancellationToken ct = default)
    {
        if (await ReadAsync(url, response, ct) is { } state)
        {
            Current.Value?.Record(url, state);
            throw new TermitusEnrollmentException(state);
        }
        try
        {
            var handoff = TermitusDeviceFeedHandoff.FromResponse(url, response);
            // After a pending request, generic 2xx is not a successful device feed.
            if (Current.Value?.RequireDeviceHandoff == true && TermitusClientIdentity.IsFeed(url) && response.IsSuccessStatusCode
                && (response.StatusCode != HttpStatusCode.OK || handoff == null))
                throw new TermitusEnrollmentException(new(TermitusEnrollmentKind.Invalid));
            if (handoff != null) Current.Value?.RecordHandoff(handoff);
        }
        catch (TermitusEnrollmentException ex) { Current.Value?.Record(url, ex.State); throw; }
    }

    public static async Task<TermitusDeviceFeedHandoff?> HandoffForAsync(string subId)
    {
        var handoff = Current.Value?.Handoff;
        if (handoff == null) return null;
        var sub = await AppManager.Instance.GetSubItem(subId);
        return ValidateHandoffTarget(subId, sub?.Url);
    }

    public static TermitusDeviceFeedHandoff? ValidateHandoffTarget(string subId, string? currentUrl)
    {
        var handoff = Current.Value?.Handoff;
        if (handoff == null) return null;
        var capture = Current.Value!;
        if (capture.ExpectedSubId != null && capture.ExpectedSubId != subId || !capture.OwnerIsCurrent())
            throw new InvalidOperationException("Subscription handoff owner changed");
        if (currentUrl == null || !TermitusDeviceFeedHandoff.SameSource(currentUrl, handoff.SourceUrl) || !capture.OwnerIsCurrent())
            throw new InvalidOperationException("Subscription handoff owner changed");
        return new(currentUrl, handoff.TargetUrl, capture.OwnerIsCurrent);
    }
}
