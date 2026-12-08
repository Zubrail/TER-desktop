namespace ServiceLib.Services;

/// <summary>Cadence/confirmation only, driven by the existing guard timer. No traffic/idle heuristics.</summary>
public sealed class TermitusAutoTunnelHealth(TimeProvider? clock = null)
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ConfirmationGap = TimeSpan.FromSeconds(5);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private string? _identity;
    private long _since;
    private TimeSpan _gap = Interval;
    private bool _failed;
    private CancellationTokenSource? _running;

    public void Invalidate()
    {
        lock (_gate)
        {
            _identity = null;
            _failed = false;
            _running?.Cancel();
        }
    }

    /// <summary>Null identity means manual/off/busy/unknown. A true result authorizes only existing bounded recovery.</summary>
    public async Task<bool> CheckAsync(string? identity, Func<CancellationToken, Task<bool>> pairHealthy, Func<bool> stillCurrent)
    {
        CancellationTokenSource lease;
        lock (_gate)
        {
            if (identity == null) { _identity = null; _failed = false; _running?.Cancel(); return false; }
            if (_identity != identity)
            {
                _running?.Cancel();
                _identity = identity;
                _since = _clock.GetTimestamp();
                _gap = Interval;
                _failed = false;
                return false;
            }
            if (_running != null || _clock.GetElapsedTime(_since) < _gap) return false;
            lease = _running = new CancellationTokenSource();
        }
        try
        {
            var healthy = await pairHealthy(lease.Token);
            lock (_gate)
            {
                if (lease.IsCancellationRequested || _identity != identity || !stillCurrent()) return false;
                var confirmed = !healthy && _failed;
                _failed = !healthy && !confirmed;
                _gap = _failed ? ConfirmationGap : Interval;
                _since = _clock.GetTimestamp();
                return confirmed;
            }
        }
        catch (OperationCanceledException) { return false; }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_running, lease)) _running = null;
                lease.Dispose();
            }
        }
    }
}
