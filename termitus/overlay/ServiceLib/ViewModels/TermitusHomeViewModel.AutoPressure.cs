using ServiceLib.Services;

namespace ServiceLib.ViewModels;

public partial class TermitusHomeViewModel
{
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
        var penalties = await TermitusAutoPressure.FetchAsync(identities, feeds, Current, async (url, ct) =>
        {
            var response = await TermitusHttp.GetOriginBoundAsync(url, TermitusAutoPressure.Budget, ct);
            return response.IsSuccess ? response.Body : null;
        });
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
        if (penalties.Count == 0) return Result(selected);
        var best = TermitusLocations.Pick(_choice, _locations, _delays, PreferredTransport(), penalties);
        if (best == null || !after.Any(p => p.IndexId == best)) return Result(selected);
        var accepted = await TermitusAutoPressure.SelectAsync(selected, best, CurrentIndex,
            id => ConfigHandler.SetDefaultServerIndex(_config, id));
        return accepted ? Result(best) : Stopped();
    }
}
