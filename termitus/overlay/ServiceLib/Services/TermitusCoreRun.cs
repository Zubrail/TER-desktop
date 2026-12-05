namespace ServiceLib.Services;

/// <summary>Proof of one successfully started main-core owner; requested selection is never evidence.</summary>
public sealed class TermitusCoreRun
{
    private readonly object _gate = new();
    private string? _indexId;
    private long _generation;

    public void Stopped()
    {
        lock (_gate) { _indexId = null; _generation++; }
    }

    public void Started(string? indexId, bool allRequiredCoresAlive)
    {
        lock (_gate)
        {
            _generation++;
            _indexId = allRequiredCoresAlive && !string.IsNullOrEmpty(indexId) ? indexId : null;
        }
    }

    public long? Capture(string? expectedIndexId, bool? alive)
    {
        lock (_gate)
            return alive == true && !string.IsNullOrEmpty(expectedIndexId)
                && string.Equals(expectedIndexId, _indexId, StringComparison.Ordinal) ? _generation : null;
    }

    public bool Matches(string? expectedIndexId, long generation, bool? alive)
        => Capture(expectedIndexId, alive) is { } current && current == generation;
}
