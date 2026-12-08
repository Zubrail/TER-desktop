using ServiceLib.Services;

namespace ServiceLib.ViewModels;

public partial class TermitusHomeViewModel
{
    private readonly TermitusAutoTunnelHealth _autoHealth = new();
    private readonly SemaphoreSlim _tunnelProbeGate = new(1, 1);
    private long _autoHealthEpoch;
    private int _testAllRunning;

    private void InvalidateAutoHealth()
    {
        Interlocked.Increment(ref _autoHealthEpoch);
        _autoHealth.Invalidate();
    }

    private bool AutoHealthEligible() => _choice == TermitusLocations.AutoKey && _connected && !_busy && !_recovering && !_loggingOut
        && !IsTesting && !IsServerRefreshing && !IsLoginImporting && !TrialBindBusy
        && Volatile.Read(ref _testAllRunning) == 0 && _main.BlReloadEnabled
        && !_noConn && !_interrupted;

    /// <summary>Same active generation only; no UI visibility condition, and no server sweep unless recovery is confirmed.</summary>
    private async Task CheckAutoHealthAsync(string network)
    {
        if (!AutoHealthEligible() || (!TermitusNetwork.IsUp(network) || network == "?"))
        {
            _autoHealth.Invalidate();
            return;
        }
        var core = CoreManager.Instance;
        var id = _config.IndexId;
        var generation = core.TermitusCoreRunFor(id);
        if (generation == null) { _autoHealth.Invalidate(); return; }
        var epoch = Interlocked.Read(ref _autoHealthEpoch);
        var group = _config.SubIndexId;
        bool SessionCurrent() => _connected && !_busy && !_loggingOut && !IsServerRefreshing
            && !IsLoginImporting && !TrialBindBusy && !IsTesting
            && Volatile.Read(ref _testAllRunning) == 0
            && _choice == TermitusLocations.AutoKey && _config.SubIndexId == group
            && Interlocked.Read(ref _autoHealthEpoch) == epoch && TermitusNetwork.Current() == network;
        bool Current() => SessionCurrent() && _config.IndexId == id
            && core.TermitusCoreRunMatches(id, generation.Value);
        // Identity is in-memory only, never persisted/logged.
        var identity = $"{epoch}:{generation}:{id}:{group}:{network}";
        var failed = await _autoHealth.CheckAsync(identity, async ct =>
        {
            if (!await _tunnelProbeGate.WaitAsync(TimeSpan.FromSeconds(7), ct)) { _autoHealth.Invalidate(); return true; }
            try
            {
                ct.ThrowIfCancellationRequested();
                if (!Current()) { _autoHealth.Invalidate(); return true; }
                return await TermitusNetwork.ProbeIndependentThroughCoreAsync(
                    AppManager.Instance.GetLocalPort(EInboundProtocol.socks), ct);
            }
            finally { _tunnelProbeGate.Release(); }
        }, Current);
        if (!failed || !Current()) return;
        _policy.ReportProbe(false);
        var decision = _policy.Next(true, true, DateTime.UtcNow);
        if (!Current()) { _policy.CancelPendingProbe(); return; }
        if (decision.Action == TermitusGuardAction.Recover)
            await RecoverAsync(decision, SessionCurrent);
        else if (decision.Action == TermitusGuardAction.NoConnection)
            await NoConnectionAsync();
        else _policy.CancelPendingProbe(); // Do not leak a queued Auto failure into unguarded/manual recovery ticks.
    }

    private async Task<bool> ProbeAutoRecoveryAsync()
    {
        await _tunnelProbeGate.WaitAsync();
        try
        {
            var core = CoreManager.Instance;
            var id = _config.IndexId;
            var generation = core.TermitusCoreRunFor(id);
            if (generation == null) return false;
            var healthy = await TermitusNetwork.ProbeIndependentThroughCoreAsync(
                AppManager.Instance.GetLocalPort(EInboundProtocol.socks), CancellationToken.None);
            return healthy && _connected && _config.IndexId == id
                && core.TermitusCoreRunMatches(id, generation.Value);
        }
        finally { _tunnelProbeGate.Release(); }
    }
}
