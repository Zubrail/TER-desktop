using ServiceLib.Services;

namespace ServiceLib.ViewModels;

public partial class TermitusHomeViewModel
{
    private TermitusCorePreferenceSnapshot? _corePreference;

    // Observational only: successful Connect never waits for the local receipt reads.
    private int _preferredProofRunning;
    private void StartPreferredConnectProof(TermitusCorePreferenceSnapshot? accepted, string selected,
        Func<bool> ownsStartup)
    {
        if (Interlocked.CompareExchange(ref _preferredProofRunning, 1, 0) != 0) return;
        _ = RecordPreferredConnectAsync(accepted, selected, ownsStartup);
    }

    /// <summary>Fixed, local diagnostic only; never exposes a feed, profile identity or wire key.</summary>
    private async Task RecordPreferredConnectAsync(TermitusCorePreferenceSnapshot? accepted, string selected,
        Func<bool> ownsStartup)
    {
        bool Current() => accepted != null && ReferenceEquals(accepted, _corePreference)
            && _choice == TermitusLocations.AutoKey && ownsStartup();
        try
        {
            if (!Current()) return;
            var profiles = (await AppManager.Instance.ProfileItems("") ?? [])
                .Select(p => new TermitusAutoPressure.Profile(p.IndexId, p.Subid, TermitusAutoPressure.ProfileKey(p))).ToList();
            if (!Current()) return;
            var feeds = (await AppManager.Instance.SubItems() ?? []).Where(s => s.Enabled)
                .Select(s => new TermitusAutoPressure.Feed(s.Id, s.Url)).ToList();
            if (!Current() || !accepted!.Current(profiles, feeds, DateTimeOffset.UtcNow).Contains(selected)) return;
            Logging.SaveLog("TER Auto proof v1: selected_preferred=true; hint_fresh=true; binding_current=true; startup_confirmed=true");
        }
        catch (Exception)
        {
            // Diagnostics must not change the outcome of an otherwise valid Connect.
            try { Logging.SaveLog("TER Auto proof v1: unavailable"); }
            catch (Exception) { /* Logging failure must not escape this best-effort diagnostic. */ }
        }
        finally { Volatile.Write(ref _preferredProofRunning, 0); }
    }

    private async Task<IReadOnlySet<string>> CurrentCorePreferenceAsync()
    {
        var captured = _corePreference;
        if (_choice != TermitusLocations.AutoKey) return new HashSet<string>();
        var profiles = (await AppManager.Instance.ProfileItems("") ?? [])
            .Select(p => new TermitusAutoPressure.Profile(p.IndexId, p.Subid, TermitusAutoPressure.ProfileKey(p))).ToList();
        var feeds = (await AppManager.Instance.SubItems() ?? []).Where(s => s.Enabled)
            .Select(s => new TermitusAutoPressure.Feed(s.Id, s.Url)).ToList();
        var valid = captured != null && ReferenceEquals(captured, _corePreference) ? captured.Current(profiles, feeds, DateTimeOffset.UtcNow) : new HashSet<string>();
        if (valid.Count > 0 || !_recovering) return valid;
        // Long-running healthy sessions do not fetch or switch. A later recovery may refresh expired policy once,
        // under the same bounded origin-only request and exact profile/feed ownership checks as idle Connect.
        var epoch = Interlocked.Read(ref _autoHealthEpoch);
        var group = _config.SubIndexId;
        bool Current() => _recovering && !_loggingOut && !IsServerRefreshing && !IsLoginImporting && !TrialBindBusy
            && _choice == TermitusLocations.AutoKey && _config.SubIndexId == group
            && Interlocked.Read(ref _autoHealthEpoch) == epoch;
        IReadOnlySet<string> refreshed = new HashSet<string>();
        var expires = DateTimeOffset.MinValue;
        await TermitusAutoPressure.FetchAsync(profiles, feeds, Current, async (url, ct) =>
        {
            var response = await TermitusHttp.GetOriginBoundAsync(url, TermitusAutoPressure.Budget, ct);
            return response.IsSuccess ? response.Body : null;
        }, receivePreferred: (keys, until) => { refreshed = keys; expires = until; });
        if (!Current()) return new HashSet<string>();
        var after = (await AppManager.Instance.ProfileItems("") ?? [])
            .Select(p => new TermitusAutoPressure.Profile(p.IndexId, p.Subid, TermitusAutoPressure.ProfileKey(p))).ToList();
        var afterFeeds = (await AppManager.Instance.SubItems() ?? []).Where(s => s.Enabled)
            .Select(s => new TermitusAutoPressure.Feed(s.Id, s.Url)).ToList();
        if (!Current()) return new HashSet<string>();
        var replacement = new TermitusCorePreferenceSnapshot(profiles, feeds, refreshed, expires);
        var owned = replacement.Current(after, afterFeeds, DateTimeOffset.UtcNow);
        if (owned.Count > 0) _corePreference = replacement;
        return owned;
    }

    /// <summary>Called only by explicit idle Connect/retest. Hints never switch a live core.</summary>
    private async Task<TermitusAutoPressure.Selection?> ApplyIdleAutoPressureAsync()
    {
        if (_choice != TermitusLocations.AutoKey || _connected || _recovering || _loggingOut
            || IsServerRefreshing || IsLoginImporting || TrialBindBusy || CoreManager.Instance.TermitusCoreAlive() == true) return null;
        var epoch = Interlocked.Read(ref _autoHealthEpoch);
        var selected = _config.IndexId;
        var group = _config.SubIndexId;
        var busy = _busy;
        var testing = IsTesting;
        var network = TermitusNetwork.Current();
        bool OwnsIndex(string expected) => !_connected && !_recovering && !_loggingOut && !IsServerRefreshing && !IsLoginImporting && !TrialBindBusy
            && _choice == TermitusLocations.AutoKey && _config.IndexId == expected && _config.SubIndexId == group
            && _busy == busy && IsTesting == testing && Interlocked.Read(ref _autoHealthEpoch) == epoch
            && TermitusNetwork.Current() == network;
        bool CurrentIndex(string expected) => OwnsIndex(expected) && CoreManager.Instance.TermitusCoreAlive() != true;
        bool Current() => CurrentIndex(selected);
        TermitusAutoPressure.Selection Result(string index) => new(index, () => CurrentIndex(index), () => OwnsIndex(index));
        TermitusAutoPressure.Selection Stopped() => new(selected, () => false);
        var profiles = await AppManager.Instance.ProfileItems("") ?? [];
        if (!Current()) return Stopped();
        var feeds = (await AppManager.Instance.SubItems() ?? []).Where(s => s.Enabled)
            .Select(s => new TermitusAutoPressure.Feed(s.Id, s.Url)).ToList();
        if (!Current()) return Stopped();
        var identities = profiles.Select(p => new TermitusAutoPressure.Profile(p.IndexId, p.Subid, TermitusAutoPressure.ProfileKey(p))).ToList();
        IReadOnlySet<string> preferred = new HashSet<string>();
        var preferredExpires = DateTimeOffset.MinValue;
        var penalties = await TermitusAutoPressure.FetchAsync(identities, feeds, Current, async (url, ct) =>
        {
            var response = await TermitusHttp.GetOriginBoundAsync(url, TermitusAutoPressure.Budget, ct);
            return response.IsSuccess ? response.Body : null;
        }, receivePreferred: (values, expires) => { preferred = values; preferredExpires = expires; });
        if (!Current()) return Stopped();
        // Refresh can replace profile IDs/paths or the feed token during the HTTP await.
        var after = (await AppManager.Instance.ProfileItems("") ?? [])
            .Select(p => new TermitusAutoPressure.Profile(p.IndexId, p.Subid, TermitusAutoPressure.ProfileKey(p))).ToList();
        if (!Current()) return Stopped();
        var afterFeeds = (await AppManager.Instance.SubItems() ?? []).Where(s => s.Enabled)
            .Select(s => new TermitusAutoPressure.Feed(s.Id, s.Url)).ToList();
        if (!Current()) return Stopped();
        if (!identities.OrderBy(p => p.IndexId).SequenceEqual(after.OrderBy(p => p.IndexId))
            || !feeds.OrderBy(f => f.Group).SequenceEqual(afterFeeds.OrderBy(f => f.Group))) return Stopped();
        _corePreference = new TermitusCorePreferenceSnapshot(identities, feeds, preferred, preferredExpires);
        if (penalties.Count == 0 && preferred.Count == 0) return Result(selected);
        var best = TermitusAutoPressure.Pick(_choice, _locations, _delays, PreferredTransport(), penalties, preferred);
        if (best == null || !after.Any(p => p.IndexId == best)) return Result(selected);
        var accepted = await TermitusAutoPressure.SelectAsync(selected, best, CurrentIndex,
            id => ConfigHandler.SetDefaultServerIndex(_config, id));
        return accepted ? Result(best) : Stopped();
    }
}
