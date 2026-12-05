using TUnit.Core;
namespace ServiceLib.Tests.Termitus;
public class TermitusWinInstallGateTests
{
    [Test]
    public async Task PresenceRejectsAnotherNormalCopyButPermitsExplicitUacRestart()
    {
        var name = "ter-presence-fixture-" + Guid.NewGuid().ToString("N");
        using var first = TermitusWinInstallGate.TryCreatePresenceNamed(name, false);
        using var duplicate = TermitusWinInstallGate.TryCreatePresenceNamed(name, false);
        using var restart = TermitusWinInstallGate.TryCreatePresenceNamed(name, true);
        await Assert.That(first).IsNotNull();
        await Assert.That(duplicate).IsNull();
        await Assert.That(restart).IsNotNull();
    }

    [Test]
    public async Task ASecondExecutionThreadCannotEnterTheHeldInstallationGate()
    {
        var name = "ter-install-fixture-" + Guid.NewGuid().ToString("N");
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Exception? error = null;
        var worker = new Thread(() =>
        {
            try
            {
                using var owner = TermitusWinInstallGate.TryEnterNamed(name)
                    ?? throw new Exception("fixture could not acquire mutex");
                acquired.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            }
            catch (Exception ex) { error = ex; acquired.Set(); }
        });
        worker.Start();
        acquired.Wait(TimeSpan.FromSeconds(10));
        bool denied;
        try { using var other = TermitusWinInstallGate.TryEnterNamed(name); denied = other == null; }
        finally { release.Set(); worker.Join(); }
        await Assert.That(error).IsNull();
        await Assert.That(denied).IsTrue();
        bool availableAfterExit;
        using (var afterExit = TermitusWinInstallGate.TryEnterNamed(name)) availableAfterExit = afterExit != null;
        await Assert.That(availableAfterExit).IsTrue();
    }
}
