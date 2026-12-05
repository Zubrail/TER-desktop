namespace ServiceLib.Services;

/// <summary>Account ownership gate for resuming an already approved login.</summary>
public static class TermitusHandoverResume
{
    // ACK can finish after logout/account replacement. Only its original owner
    // may apply the response to durable local trial/account state.
    public static async Task<TermitusHandoverAck?> AcknowledgeCurrentAsync(
        Func<Task<TermitusHandoverAck>> acknowledge, Func<Task<bool>> stillCurrent)
    {
        var result = await acknowledge();
        return await stillCurrent() ? result : null;
    }

    public static bool Eligible(TermitusPendingHandover? pending, string trialCode,
        bool originalExists, string? targetId, string? targetUrl, string? selectedSubId)
        => pending?.SubscriptionUrl != null && !string.IsNullOrEmpty(trialCode)
            && pending.TrialIdentity == TermitusHandoverStore.Identity(trialCode)
            && (!pending.TrialAttached || pending.Handover?.State is "pending" or "completed")
            && originalExists && !string.IsNullOrEmpty(targetId)
            && targetUrl == pending.SubscriptionUrl && selectedSubId == targetId;
}
