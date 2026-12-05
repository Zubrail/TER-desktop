using TUnit.Core;
namespace ServiceLib.Tests.Termitus;
public class TermitusHandoverResumeTests
{
    [Test]
    public async Task LostOrDelayedAckCannotApplyToReplacedAccount()
    {
        var reply = new TaskCompletionSource<TermitusHandoverAck>();
        var current = true;
        var operation = TermitusHandoverResume.AcknowledgeCurrentAsync(() => reply.Task,
            () => Task.FromResult(current));
        current = false; // logout/replacement while network request is in flight
        reply.SetResult(TermitusHandoverAck.Completed);
        await Assert.That(await operation).IsNull();
        await Assert.That(await TermitusHandoverResume.AcknowledgeCurrentAsync(
            () => Task.FromResult(TermitusHandoverAck.Completed), () => Task.FromResult(true)))
            .IsEqualTo(TermitusHandoverAck.Completed);
    }
    private static TermitusPendingHandover Pending() => new("session", "https://t.me/ter", DateTimeOffset.UtcNow,
        TimeSpan.FromSeconds(3), "proof", "original", "old-profile", "https://termitus.online/subscription/target",
        TrialIdentity: TermitusHandoverStore.Identity("trial"));
    [Test]
    public async Task ApprovedTargetCanResumeButOtherAccountOrChangedTrialCannot()
    {
        var p = Pending();
        await Assert.That(TermitusHandoverResume.Eligible(p, "trial", true, "target", p.SubscriptionUrl, "target")).IsTrue();
        await Assert.That(TermitusHandoverResume.Eligible(p, "trial", true, "target", p.SubscriptionUrl, "original")).IsFalse();
        await Assert.That(TermitusHandoverResume.Eligible(p, "new-trial", true, "target", p.SubscriptionUrl, "target")).IsFalse();
        await Assert.That(TermitusHandoverResume.Eligible(p, "trial", false, "target", p.SubscriptionUrl, "target")).IsFalse();
        await Assert.That(TermitusHandoverResume.Eligible(p, "trial", true, "target", "https://termitus.online/subscription/other", "target")).IsFalse();
    }
    [Test]
    public async Task UnapprovedOrMalformedAttachedProofCannotResume()
    {
        var p = Pending();
        await Assert.That(TermitusHandoverResume.Eligible(p with { SubscriptionUrl = null }, "trial", true, "target", null, "target")).IsFalse();
        await Assert.That(TermitusHandoverResume.Eligible(p with { TrialAttached = true }, "trial", true, "target", p.SubscriptionUrl, "target")).IsFalse();
        await Assert.That(TermitusHandoverResume.Eligible(null, "trial", true, "target", p.SubscriptionUrl, "target")).IsFalse();
    }
}
