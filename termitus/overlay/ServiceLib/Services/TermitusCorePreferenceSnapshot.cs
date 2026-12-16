namespace ServiceLib.Services;

/// <summary>Ephemeral policy bound to the exact feed URLs and profile wire identities. Never persists or switches a live core.</summary>
public sealed class TermitusCorePreferenceSnapshot(
    IReadOnlyList<TermitusAutoPressure.Profile> profiles,
    IReadOnlyList<TermitusAutoPressure.Feed> feeds,
    IReadOnlySet<string> preferred, DateTimeOffset expires, DateTimeOffset? received = null)
{
    private readonly TermitusAutoPressure.Profile[] _profiles = profiles.OrderBy(p => p.IndexId).ToArray();
    private readonly TermitusAutoPressure.Feed[] _feeds = feeds.OrderBy(f => f.Group).ToArray();
    private readonly DateTimeOffset _received = received ?? DateTimeOffset.UtcNow;
    private readonly long _created = System.Diagnostics.Stopwatch.GetTimestamp();
    private readonly HashSet<string> _preferred = preferred.ToHashSet();
    public IReadOnlySet<string> Current(IReadOnlyList<TermitusAutoPressure.Profile> currentProfiles,
        IReadOnlyList<TermitusAutoPressure.Feed> currentFeeds, DateTimeOffset now)
        => now >= _received && now < expires && System.Diagnostics.Stopwatch.GetElapsedTime(_created) < TimeSpan.FromMinutes(6) && _profiles.SequenceEqual(currentProfiles.OrderBy(p => p.IndexId))
            && _feeds.SequenceEqual(currentFeeds.OrderBy(f => f.Group)) ? _preferred.ToHashSet() : new HashSet<string>();
}
