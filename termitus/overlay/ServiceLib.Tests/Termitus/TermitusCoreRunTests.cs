using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

public class TermitusCoreRunTests
{
    [Test]
    public async Task QueuedOrFailedReloadCannotProveRequestedReplacementWithOldLiveCore()
    {
        var run = new TermitusCoreRun();
        run.Started("old-trial", allRequiredCoresAlive: true);
        var old = run.Capture("old-trial", alive: true);
        // Requesting a target / generation failure leaves the old process intact;
        // only the successful start owner calls Started, never the requested selection.
        await Assert.That(old).IsNotNull();
        await Assert.That(run.Capture("new-account", alive: true)).IsNull();
        await Assert.That(run.Matches("new-account", old!.Value, alive: true)).IsFalse();
        await Assert.That(run.Matches("old-trial", old.Value, alive: true)).IsTrue();
    }

    [Test]
    public async Task StoppedDeadOrIncompleteCoreCannotAcknowledge()
    {
        var run = new TermitusCoreRun();
        run.Started("target", allRequiredCoresAlive: true);
        var proof = run.Capture("target", alive: true)!.Value;
        await Assert.That(run.Matches("target", proof, alive: false)).IsFalse();
        await Assert.That(run.Matches("target", proof, alive: null)).IsFalse();
        run.Stopped();
        await Assert.That(run.Matches("target", proof, alive: true)).IsFalse();
        run.Started("target", allRequiredCoresAlive: false); // required TUN pre-core failed
        await Assert.That(run.Capture("target", alive: true)).IsNull();
    }

    [Test]
    public async Task ChangingCoreDuringTunnelProbeInvalidatesEvenSameProfileProof()
    {
        var run = new TermitusCoreRun();
        run.Started("target", allRequiredCoresAlive: true);
        var beforeProbe = run.Capture("target", alive: true)!.Value;
        run.Stopped();
        run.Started("different-core", allRequiredCoresAlive: true);
        await Assert.That(run.Matches("target", beforeProbe, alive: true)).IsFalse();
        run.Stopped();
        run.Started("target", allRequiredCoresAlive: true); // same ID, different process generation
        await Assert.That(run.Matches("target", beforeProbe, alive: true)).IsFalse();
        await Assert.That(run.Matches("target", run.Capture("target", true)!.Value, true)).IsTrue();
    }
}
