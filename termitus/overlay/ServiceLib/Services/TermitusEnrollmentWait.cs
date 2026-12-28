namespace ServiceLib.Services;

public sealed record TermitusEnrollmentAttempt(bool Imported, TermitusEnrollmentState? State = null);
public enum TermitusEnrollmentWaitOutcome { Imported, Cancelled, Expired, Terminal }

/// <summary>One user-started, bounded wait, like the existing payment/login waits. No timer or persistent work.</summary>
public static class TermitusEnrollmentWait
{
    public static async Task<TermitusEnrollmentWaitOutcome> WaitAsync(TermitusEnrollmentState first,
        Func<CancellationToken, Task<TermitusEnrollmentAttempt>> retry, Func<bool> owns,
        Func<TimeSpan, CancellationToken, Task> delay, Func<DateTimeOffset> now, CancellationToken token)
    {
        if (first.Kind != TermitusEnrollmentKind.Pending || first.ExpiresAt is not { } expires)
            return TermitusEnrollmentWaitOutcome.Terminal;
        var deadline = expires < now().AddMinutes(10) ? expires : now().AddMinutes(10);
        var state = first;
        try
        {
            for (var attempts = 0; attempts < 120; attempts++)
            {
                if (token.IsCancellationRequested || !owns()) return TermitusEnrollmentWaitOutcome.Cancelled;
                var left = deadline - now();
                if (left <= TimeSpan.Zero) return TermitusEnrollmentWaitOutcome.Expired;
                var wait = state.RetryAfter is { } after && after >= TimeSpan.FromSeconds(5) ? after : TimeSpan.FromSeconds(5);
                await delay(wait < left ? wait : left, token);
                if (token.IsCancellationRequested || !owns()) return TermitusEnrollmentWaitOutcome.Cancelled;
                if (now() >= deadline) return TermitusEnrollmentWaitOutcome.Expired;
                var attempt = await retry(token);
                if (token.IsCancellationRequested || !owns()) return TermitusEnrollmentWaitOutcome.Cancelled;
                if (now() >= deadline) return TermitusEnrollmentWaitOutcome.Expired;
                if (attempt.Imported) return TermitusEnrollmentWaitOutcome.Imported;
                if (attempt.State is { Kind: TermitusEnrollmentKind.Pending } pending)
                {
                    if (pending.RequestId != first.RequestId) return TermitusEnrollmentWaitOutcome.Terminal;
                    if (pending.ExpiresAt is { } earlier && earlier < deadline) deadline = earlier;
                    state = pending;
                }
                else if (attempt.State is { Kind: not TermitusEnrollmentKind.Preparing }) return TermitusEnrollmentWaitOutcome.Terminal;
                // No answer / preparing: retry only within the SAME initial deadline.
            }
            return TermitusEnrollmentWaitOutcome.Expired;
        }
        catch (OperationCanceledException) { return TermitusEnrollmentWaitOutcome.Cancelled; }
    }
}
