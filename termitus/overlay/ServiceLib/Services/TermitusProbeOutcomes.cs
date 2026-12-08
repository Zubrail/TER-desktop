namespace ServiceLib.Services;

public enum TermitusProbeOutcome { Queued, Answered, NoResponse, Skipped, EngineError }

/// <summary>In-memory outcomes of one owning VM's serialized sweep, separate from persisted RTT.</summary>
public sealed class TermitusProbeOutcomes
{
    private readonly ConcurrentDictionary<string, TermitusProbeOutcome> _items = new();
    public void Begin(IEnumerable<string> ids)
    {
        _items.Clear();
        foreach (var id in ids) _items[id] = TermitusProbeOutcome.Queued;
    }
    public void Record(string id, TermitusProbeOutcome outcome) => _items[id] = outcome;
    public bool Started => !_items.IsEmpty;
    public bool Complete => !_items.IsEmpty && _items.Values.All(v => v is TermitusProbeOutcome.Answered or TermitusProbeOutcome.NoResponse);
    public TermitusProbeOutcome Location(IEnumerable<string> ids)
    {
        var values = ids.Select(id => _items.GetValueOrDefault(id, TermitusProbeOutcome.Queued)).ToArray();
        if (values.Contains(TermitusProbeOutcome.Answered)) return TermitusProbeOutcome.Answered;
        if (values.Length > 0 && values.All(v => v == TermitusProbeOutcome.NoResponse)) return TermitusProbeOutcome.NoResponse;
        return values.Contains(TermitusProbeOutcome.EngineError) ? TermitusProbeOutcome.EngineError
            : values.Contains(TermitusProbeOutcome.Skipped) ? TermitusProbeOutcome.Skipped : TermitusProbeOutcome.Queued;
    }
    public static Task PostIfCurrentAsync(Func<bool> current, Func<Task> apply, Action<Action> post)
    {
        if (!current()) return Task.CompletedTask;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        post(async () => {
            try { if (current()) await apply(); completed.TrySetResult(); }
            catch (Exception ex) { completed.TrySetException(ex); }
        });
        return completed.Task;
    }
}
