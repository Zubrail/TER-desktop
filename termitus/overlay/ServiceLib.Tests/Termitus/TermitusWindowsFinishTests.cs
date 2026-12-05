using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

// Secret-store injection is process-wide; do not overlap an account/profile DB test.
[NotInParallel]
public class TermitusWindowsFinishTests
{
    private static TermitusPendingHandover Pending() => new("synthetic-code", "https://t.me/TErpiUsis_bot?start=synthetic",
        DateTimeOffset.UtcNow.AddMinutes(5), TimeSpan.FromSeconds(3), new string('b', 64), "old-sub", "old-profile");

    private sealed class FailingBackend : ITermitusSecretBackend
    {
        public string Prefix => TermitusDpapiBackend.RefPrefix;
        public string? Protect(string plain, string? currentRef) => throw new InvalidOperationException("synthetic protection failure");
        public string? Unprotect(string reference) => null;
        public void Remove(string reference) { }
    }

    [Test]
    public async Task PendingWindowsProofRefusesSecretStorePlaintextFallback()
    {
        try
        {
            foreach (var backend in new ITermitusSecretBackend?[] { null, new FailingBackend() })
            {
                TermitusSecretStore.Backend = backend;
                IOException? failure = null;
                try { TermitusHandoverStore.EncodePending(Pending(), null, requireProtection: true); }
                catch (IOException ex) { failure = ex; }
                await Assert.That(failure).IsNotNull();
                // The established Mac/Linux file-permissions policy is unchanged.
                var local = TermitusHandoverStore.EncodePending(Pending(), null, requireProtection: false);
                await Assert.That(TermitusSecretStore.IsProtected(local)).IsFalse();
            }
        }
        finally { TermitusSecretStore.Backend = new FakeSecretBackend(); }
    }

    [Test]
    public async Task PendingProtectedPayloadKeepsOriginalProofThroughStore()
    {
        var fake = new FakeSecretBackend();
        TermitusSecretStore.Backend = fake;
        try
        {
            var value = Pending();
            var stored = TermitusHandoverStore.EncodePending(value, null, requireProtection: true);
            await Assert.That(TermitusSecretStore.IsProtected(stored)).IsTrue();
            await Assert.That(stored.Contains(value.Verifier)).IsFalse();
            var restored = JsonSerializer.Deserialize<TermitusPendingHandover>(TermitusSecretStore.Reveal(stored)!);
            await Assert.That(restored?.Verifier).IsEqualTo(value.Verifier);
            await Assert.That(restored?.OriginalIndexId).IsEqualTo(value.OriginalIndexId);
        }
        finally { TermitusSecretStore.Backend = new FakeSecretBackend(); }
    }

    [Test]
    public async Task OrdinaryLargeWindowsKeepsOwnerAcceptedLimits()
    {
        var limits = TermitusWindowBounds.ForWorkingArea(1920, 1040, 1, 16, 39);
        await Assert.That(limits).IsEqualTo(new TermitusWindowLimits(780, 600, 1100, 800));
    }

    [Test]
    public async Task SmallScaledScreensKeepAllWindowChromeInsideWorkingArea()
    {
        foreach (var scale in new[] { 1.0, 1.25, 1.5, 2.0 })
        {
            var limits = TermitusWindowBounds.ForWorkingArea(1366, 728, scale, 16, 39);
            await Assert.That((limits.MinWidth + 16) * scale <= 1366).IsTrue();
            await Assert.That((limits.MinHeight + 39) * scale <= 728).IsTrue();
            await Assert.That((limits.MaxWidth + 16) * scale <= 1366).IsTrue();
            await Assert.That((limits.MaxHeight + 39) * scale <= 728).IsTrue();
            await Assert.That(limits.MinWidth <= limits.MaxWidth && limits.MinHeight <= limits.MaxHeight).IsTrue();
        }
    }

    [Test]
    public async Task MissingScreenMetadataRetainsSafeKnownLimits()
    {
        await Assert.That(TermitusWindowBounds.ForWorkingArea(0, double.NaN, 0))
            .IsEqualTo(new TermitusWindowLimits(780, 600, 1100, 800));
        await Assert.That(TermitusWindowBounds.ForWorkingArea(1920, 1080, double.NaN, -1, double.NaN))
            .IsEqualTo(new TermitusWindowLimits(780, 600, 1100, 800));
    }
}
