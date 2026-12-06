namespace ServiceLib.Services;

/// <summary>Bounded reuse of a completed real-ping sweep for explicit Auto Connect only.</summary>
public sealed class TermitusAutoProbeFreshness(TimeProvider? clock = null)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _sweep = new(1, 1);
    private long? _completedAt;

    public bool NeedsRefresh(bool auto, bool approvedHandoverTarget, bool selectedAnswered)
    {
        if (!selectedAnswered) return true; // Existing manual/target first-connect behavior.
        if (!auto || approvedHandoverTarget) return false;
        lock (_gate)
        {
            if (_completedAt is not { } completed) return true;
            var age = _clock.GetElapsedTime(completed);
            return age < TimeSpan.Zero || age >= MaxAge;
        }
    }

    public async Task RefreshAsync(Func<Task<bool>> probe, Action? clearResults = null)
    {
        // Retest does not set Connect's busy flag. Keep result callbacks from an
        // older sweep from writing into a newer sweep's cleared result table.
        await _sweep.WaitAsync();
        try
        {
            lock (_gate)
            {
                _completedAt = null; // Failure must not keep an earlier successful sweep fresh.
                clearResults?.Invoke();
            }
            if (await probe())
            {
                lock (_gate) _completedAt = _clock.GetTimestamp();
            }
        }
        finally
        {
            _sweep.Release();
        }
    }
}
