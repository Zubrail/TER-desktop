namespace ServiceLib.Services;

/// <summary>Starting a process is not a successful connection; keep ownership across the bounded probe.</summary>
public static class TermitusConnectionStartup
{
    public static async Task<bool> ConfirmAsync(Func<long?> captureRun, Func<Task<bool>> probe, Func<long, bool> sameRun)
    {
        var generation = captureRun();
        return generation is { } run && await probe() && sameRun(run);
    }
}
