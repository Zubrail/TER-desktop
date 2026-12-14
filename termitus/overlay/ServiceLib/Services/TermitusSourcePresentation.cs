namespace ServiceLib.Services;

public enum TermitusFeedPresentation { Ordinary, Compact, Test, Other, Manual }

/// <summary>Presentation only. Does not rewrite URLs, change source authority or select a profile.</summary>
public static class TermitusSourcePresentation
{
    public static TermitusFeedPresentation Classify(string? url)
    {
        if (TermitusSubscriptionRefresh.DefaultInterval(url) == 0
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return TermitusFeedPresentation.Other;
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = part.Split('=', 2);
                var key = Uri.UnescapeDataString(pair[0].Replace('+', ' '));
                if (!key.Equals("test", StringComparison.OrdinalIgnoreCase) && !key.Equals("advanced", StringComparison.OrdinalIgnoreCase)) continue;
                if (key is not ("test" or "advanced") || query.ContainsKey(key)) return TermitusFeedPresentation.Other;
                query[key] = pair.Length > 1 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : string.Empty;
            }
        }
        catch (UriFormatException) { return TermitusFeedPresentation.Other; }
        var test = query.GetValueOrDefault("test");
        var advanced = query.GetValueOrDefault("advanced");
        if (test is not (null or "" or "0" or "1") || advanced is not (null or "" or "0" or "1"))
            return TermitusFeedPresentation.Other;
        if (test == "1") return TermitusFeedPresentation.Test;
        return advanced == "0" ? TermitusFeedPresentation.Compact : TermitusFeedPresentation.Ordinary;
    }

    public static TermitusFeedPresentation ProfileScope(ProfileItem profile, IReadOnlyList<SubItem> feeds)
    {
        if (profile.Subid.IsNullOrEmpty()) return TermitusFeedPresentation.Manual;
        return Classify(feeds.FirstOrDefault(feed => feed.Id == profile.Subid)?.Url);
    }

    public static IReadOnlySet<TermitusFeedPresentation> ContributingScopes(IEnumerable<ProfileItem> profiles, IReadOnlyList<SubItem> feeds)
        // Disabled subscriptions still have imported profiles in the existing picker/probe catalog.
        => profiles.Select(profile => ProfileScope(profile, feeds)).ToHashSet();

    public sealed record ProfileDisplay(ProfileItem? Profile, bool Running, bool Unknown);
    public static ProfileDisplay ResolveProfile(ProfileItem? selected, IReadOnlyList<ProfileItem> profiles,
        bool coreOrConnectionActive, Func<string, bool> isRunningOwner)
    {
        if (!coreOrConnectionActive) return new(selected, false, selected == null);
        var running = profiles.Where(profile => isRunningOwner(profile.IndexId)).Take(2).ToList();
        return running.Count == 1 ? new(running[0], true, false) : new(null, false, true);
    }

    public static string Transport(ProfileItem profile)
        => profile.ConfigType == EConfigType.Hysteria2 ? "Hysteria2"
            : profile.ConfigType == EConfigType.VLESS
                ? profile.Network?.ToLowerInvariant() switch { "xhttp" => "XHTTP", "grpc" => "gRPC", _ => "VLESS" }
                : profile.ConfigType.ToString();
}
