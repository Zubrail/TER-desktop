using ServiceLib.Models.Entities;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ServiceLib.Services;

/// <summary>Immutable in-memory identity of measured configurations. Never log/export these fingerprints.</summary>
public sealed class TermitusProbeSnapshot
{
    private readonly Dictionary<string, string> _profiles;
    private readonly Dictionary<string, string> _feeds;
    private readonly string _policy;
    public TermitusProbeSnapshot(IEnumerable<ProfileItem> profiles, IEnumerable<SubItem> feeds, string policy = "")
    {
        _policy = Hash(policy);
        _profiles = profiles.ToDictionary(p => p.IndexId, Fingerprint);
        _feeds = feeds.ToDictionary(s => s.Id, s => FeedFingerprint(s));
    }
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string FeedFingerprint(SubItem feed) => Hash(JsonSerializer.Serialize(new { feed.Url, Configuration = JsonSerializer.Serialize(feed) }));
    public bool MatchesFeed(string group, SubItem? feed) => feed == null
        ? !_feeds.ContainsKey(group)
        : feed.Id == group && _feeds.TryGetValue(group, out var value) && value == FeedFingerprint(feed);
    public bool MatchesFeeds(IEnumerable<SubItem> feeds) => Same(_feeds, feeds.ToDictionary(s => s.Id, FeedFingerprint));
    private static string Fingerprint(ProfileItem profile) => Hash(JsonSerializer.Serialize(profile));
    public bool MatchesPolicy(string policy) => _policy == Hash(policy);
    public bool Contains(ProfileItem profile) => _profiles.TryGetValue(profile.IndexId, out var value) && value == Fingerprint(profile);
    public bool Matches(TermitusProbeSnapshot other) => _policy == other._policy && Same(_profiles, other._profiles) && Same(_feeds, other._feeds);
    private static bool Same(Dictionary<string, string> left, Dictionary<string, string> right) =>
        left.Count == right.Count && left.All(kv => right.TryGetValue(kv.Key, out var value) && kv.Value == value);
}
