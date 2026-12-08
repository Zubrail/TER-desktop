using System.Buffers.Binary;
using System.Globalization;

namespace ServiceLib.Services;

/// <summary>Optional public-path hints. No credentials, persistent cache, or live-session action.</summary>
public static class TermitusAutoPressure
{
    public sealed record Profile(string IndexId, string Group, string? Key);
    public sealed record Feed(string Group, string Url);
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(2);

    public sealed record Selection(string ExpectedIndexId, Func<bool> Current, Func<bool>? StartedCurrent = null)
    {
        public bool OwnsStartup() => (StartedCurrent ?? Current)();

        /// <summary>Resolve the selected startup owner, rejecting replacement during the actual profile lookup await.</summary>
        public async Task<ProfileItem?> ResolveAsync(Func<string, Task<ProfileItem?>> read)
        {
            if (!Current()) return null;
            var profile = await read(ExpectedIndexId);
            return Current() && profile?.IndexId == ExpectedIndexId ? profile : null;
        }
    }

    public static string? ProfileKey(ProfileItem profile)
    {
        if (profile.ConfigType != EConfigType.VLESS || profile.Network != "xhttp" || profile.StreamSecurity != "tls"
            || profile.Port is < 1 or > 65535) return null;
        try
        {
            static string Host(string value) => new IdnMapping().GetAscii(value).ToLowerInvariant();
            var extra = profile.GetTransportExtra();
            string[] values = ["ter-auto-xhttp-tls-v1", Host(profile.Address), profile.Port.ToString(CultureInfo.InvariantCulture),
                Host(string.IsNullOrEmpty(profile.Sni) ? profile.Address : profile.Sni), extra.Host ?? "",
                string.IsNullOrEmpty(extra.Path) ? "/" : extra.Path, string.IsNullOrEmpty(extra.XhttpMode) ? "auto" : extra.XhttpMode.ToLowerInvariant()];
            using var data = new MemoryStream();
            Span<byte> size = stackalloc byte[4];
            foreach (var value in values)
            {
                var bytes = Encoding.UTF8.GetBytes(value);
                if (bytes.Length > 4096) return null;
                BinaryPrimitives.WriteUInt32BigEndian(size, checked((uint)bytes.Length));
                data.Write(size); data.Write(bytes);
            }
            return Convert.ToHexString(SHA256.HashData(data.ToArray())).ToLowerInvariant();
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>A completed selection write can change only its intended index, never the owning operation.</summary>
    public static async Task<bool> SelectAsync(string selected, string intended, Func<string, bool> current,
        Func<string, Task> write)
    {
        if (!current(selected)) return false;
        if (selected == intended) return true;
        await write(intended);
        return current(intended);
    }

    public static string? HintUrl(string? feed)
    {
        if (!Uri.TryCreate(feed, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length != 0 || !uri.AbsolutePath.StartsWith("/subscription/", StringComparison.Ordinal)) return null;
        return new UriBuilder(uri) { Path = uri.AbsolutePath.TrimEnd('/') + "/auto-hints", Fragment = "" }.Uri.AbsoluteUri;
    }

    public static IReadOnlyDictionary<string, int> Parse(string? json, DateTimeOffset now)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(json ?? "");
            var root = doc.RootElement;
            if (root.GetProperty("schema").GetInt32() != 1) return result;
            var generated = root.GetProperty("generated_at").GetDateTimeOffset();
            var expires = root.GetProperty("expires_at").GetDateTimeOffset();
            if (generated > now || expires <= now || expires <= generated || expires - generated > TimeSpan.FromMinutes(6)) return result;
            var duplicates = new HashSet<string>(StringComparer.Ordinal);
            foreach (var hint in root.GetProperty("hints").EnumerateArray())
            {
                var key = hint.GetProperty("profile_key").GetString();
                if (key == null || key.Length != 64 || key.Any(c => c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))) continue;
                if (!duplicates.Add(key)) { result.Remove(key); continue; }
                var observed = hint.GetProperty("observed_at").GetDateTimeOffset();
                var pressure = hint.GetProperty("pressure").GetString();
                var penalty = hint.GetProperty("penalty_ms").GetInt32();
                if (observed > generated || now - observed > TimeSpan.FromMinutes(6)) continue;
                if ((pressure == "normal" && penalty == 0) || (pressure == "elevated" && penalty == 50)) result[key] = penalty;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        { result.Clear(); }
        return result;
    }

    /// <summary>One bounded best-effort batch; a late result has no authority over a replaced selection.</summary>
    public static async Task<IReadOnlyDictionary<string, int>> FetchAsync(IReadOnlyList<Profile> profiles, IReadOnlyList<Feed> feeds,
        Func<bool> current, Func<string, CancellationToken, Task<string?>> fetch, DateTimeOffset? now = null)
    {
        using var budget = new CancellationTokenSource(Budget);
        var result = new ConcurrentDictionary<string, int>();
        if (!current()) return result;
        var work = feeds.GroupBy(f => f.Group).Where(g => g.Count() == 1).Take(8).Select(async group =>
        {
            var feed = group.Single();
            var url = HintUrl(feed.Url);
            var candidates = profiles.Where(p => p.Group == feed.Group && p.Key != null)
                .GroupBy(p => p.Key!).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().IndexId);
            if (url == null || candidates.Count == 0) return;
            try
            {
                var json = await fetch(url, budget.Token).WaitAsync(budget.Token);
                var hints = Parse(json, now ?? DateTimeOffset.UtcNow);
                if (!current() || budget.IsCancellationRequested) return;
                foreach (var (key, penalty) in hints)
                    if (candidates.TryGetValue(key, out var id)) result[id] = penalty;
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException) { }
        });
        await Task.WhenAll(work);
        return current() && !budget.IsCancellationRequested ? result : new Dictionary<string, int>();
    }
}
