using System.Net;
using System.Net.Http;
using SQLite;

namespace ServiceLib.Services;

/// <summary>Credential-bearing URLs stay in this operation's memory/normal subscription storage, never diagnostics.</summary>
public sealed class TermitusDeviceFeedHandoff(string sourceUrl, string targetUrl, Func<bool>? canCommit = null)
{
    public string SourceUrl { get; } = sourceUrl;
    public string TargetUrl { get; } = targetUrl;
    public Func<bool>? CanCommit { get; } = canCommit;
    public const string HeaderName = "X-TER-Device-Subscription-Url";
    private static string SourceKey(string url) => new Uri(url).GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped);
    public static bool SameSource(string a, string b)
        => TermitusClientIdentity.IsFeed(a) && TermitusClientIdentity.IsFeed(b) && SourceKey(a) == SourceKey(b);

    public static TermitusDeviceFeedHandoff? FromResponse(string source, HttpResponseMessage response)
    {
        if (!TermitusClientIdentity.IsFeed(source) || response.StatusCode != HttpStatusCode.OK
            || !response.Headers.TryGetValues(HeaderName, out var values)) return null;
        var headers = values.Take(2).ToArray();
        if (headers.Length != 1 || !TermitusClientIdentity.IsFeed(headers[0])
            || !Uri.TryCreate(headers[0], UriKind.Absolute, out var target) || target.Query.Length != 0 || target.Fragment.Length != 0)
            throw new TermitusEnrollmentException(new(TermitusEnrollmentKind.Invalid));
        // Keep existing variant/country options and the local display fragment.
        var original = new Uri(source);
        var url = new UriBuilder(target) { Query = original.Query.TrimStart('?'), Fragment = original.Fragment.TrimStart('#') }.Uri.AbsoluteUri;
        return SameSource(source, url) ? null : new(source, url);
    }
}

/// <summary>Only a validated handoff stages rows; the ordinary/no-header import path is unchanged.</summary>
public static class TermitusSubscriptionHandoff
{
    /// <summary>Parser policy only, kept in memory; no URL/secret reference or request metadata is copied.</summary>
    public static SubItem CreateImportPolicy(SubItem source, string stagedSubId)
    {
        if (string.IsNullOrEmpty(stagedSubId) || stagedSubId == source.Id)
            throw new InvalidOperationException("Invalid subscription staging policy");
        return new SubItem
        {
            Id = stagedSubId, UrlStored = string.Empty, MoreUrl = string.Empty, Enabled = false, AutoUpdateInterval = 0,
            Filter = source.Filter, Remarks = source.Remarks, CustomCoreType = source.CustomCoreType, PreSocksPort = source.PreSocksPort
        };
    }

    public static async Task CommitAsync(SQLiteAsyncConnection db, string targetSubId, string expectedUrl, string targetUrl, string stagedSubId, Func<bool>? canCommit = null)
    {
        if (!TermitusClientIdentity.IsFeed(expectedUrl) || !TermitusClientIdentity.IsFeed(targetUrl)
            || string.IsNullOrEmpty(targetSubId) || string.IsNullOrEmpty(stagedSubId) || stagedSubId == targetSubId)
            throw new InvalidOperationException("Invalid subscription handoff");
        // Updating an existing Keychain reference mutates a second store outside
        // SQLite's rollback. Prepare a NEW reference; never alter the old one.
        var storedTarget = TermitusSecretStore.Conceal(null, targetUrl);
        if (string.IsNullOrEmpty(storedTarget) || TermitusSecretStore.Reveal(storedTarget) != targetUrl)
            throw new InvalidOperationException("Subscription handoff storage unavailable");
        var committed = false;
        try
        {
        await db.RunInTransactionAsync(conn =>
        {
            if (canCommit?.Invoke() == false) throw new InvalidOperationException("Subscription handoff owner changed");
            var sub = conn.Find<SubItem>(targetSubId);
            if (sub == null || sub.Url != expectedUrl) throw new InvalidOperationException("Subscription handoff owner changed");
            var staged = conn.Table<ProfileItem>().Where(p => p.Subid == stagedSubId).ToList();
            if (staged.Count == 0) throw new InvalidOperationException("Subscription handoff has no profiles");
            // Existing manual rows remain; only subscription-owned rows are replaced.
            foreach (var old in conn.Table<ProfileItem>().Where(p => p.Subid == targetSubId && p.IsSub).ToList()) conn.Delete(old);
            foreach (var row in staged) { row.Subid = targetSubId; if (conn.Update(row) != 1) throw new InvalidOperationException("Subscription handoff row changed"); }
            if (canCommit?.Invoke() == false) throw new InvalidOperationException("Subscription handoff owner changed");
            sub.UrlStored = storedTarget;
            if (conn.Update(sub) != 1) throw new InvalidOperationException("Subscription handoff metadata changed");
            if (canCommit?.Invoke() == false) throw new InvalidOperationException("Subscription handoff owner changed");
        });
        committed = true;
        }
        finally
        {
            // Only our freshly-created reference is eligible for failure cleanup.
            // Retain the old reference: another legacy row may still use it.
            if (!committed) TermitusSecretStore.Forget(storedTarget);
        }
    }
}
