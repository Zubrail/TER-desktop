namespace ServiceLib.Services;

/// <summary>Stage one subscription without reloading the active core or deleting another account.</summary>
public static class TermitusTargetImport
{
    public static async Task<List<ProfileItem>> StageAsync(Config config, string url, bool proxy,
        IEnumerable<TimeSpan> retries, Func<TimeSpan, Task> delay, bool reuseStagedTarget = false)
    {
        if (!TermitusLogin.IsAcceptableSubscriptionUrl(url) || await ConfigHandler.AddSubItem(config, url) != 0)
            return [];
        var target = (await AppManager.Instance.SubItems()).FirstOrDefault(s => s.Url == url);
        if (target == null || string.IsNullOrEmpty(target.Id)) return [];
        // Restart/lost ACK: do not replace the live replacement's cached rows.
        // These are target-specific parsed profiles; the caller must still prove
        // the selected replacement core passes traffic before any acknowledgement.
        if (reuseStagedTarget)
        {
            var staged = await AppManager.Instance.ProfileItems(target.Id);
            if (staged.Count > 0) return staged;
        }
        return await RefreshTargetAsync(target.Id, retries, delay, async () =>
        {
            var imported = false;
            await SubscriptionHandler.UpdateProcess(config, target.Id, proxy,
                (ok, _) => { imported |= ok; return Task.CompletedTask; });
            return imported;
        });
    }

    // Narrow seam exercises the real target DB lookup without making external requests.
    public static async Task<List<ProfileItem>> RefreshTargetAsync(string targetId,
        IEnumerable<TimeSpan> retries, Func<TimeSpan, Task> delay, Func<Task<bool>> refresh)
    {
        if (string.IsNullOrEmpty(targetId)) return [];
        async Task<List<ProfileItem>> Attempt()
            => await refresh() ? await AppManager.Instance.ProfileItems(targetId) : [];
        var profiles = await Attempt();
        foreach (var wait in retries)
        {
            if (profiles.Count != 0 || TermitusEnrollment.StopAutomaticRetry) break;
            await delay(wait);
            profiles = await Attempt();
        }
        return profiles;
    }
}
