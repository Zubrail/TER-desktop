using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

public class TermitusAutoProbeFreshnessTests
{
    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan span) => _ticks += span.Ticks;
    }

    [Test]
    public async Task StalePositiveAuto_RechecksAndSelectsNewAnswer()
    {
        var clock = new Clock();
        var policy = new TermitusAutoProbeFreshness(clock);
        var delays = new Dictionary<string, int>();
        var locations = TermitusLocations.Group(new[] { ("old", (string?)"🇫🇷 Франция 1"), ("new", "🇳🇱 Нидерланды 1") });
        var calls = 0;
        async Task Probe(int old, int next)
        {
            await policy.RefreshAsync(() =>
            {
                calls++;
                delays.Clear();
                delays["old"] = old;
                delays["new"] = next;
                return Task.FromResult(true);
            });
        }
        await Probe(40, 100);
        await Assert.That(TermitusLocations.Pick("", locations, delays)).IsEqualTo("old");
        clock.Advance(TermitusAutoProbeFreshness.MaxAge);
        if (policy.NeedsRefresh(auto: true, approvedHandoverTarget: false, selectedAnswered: true))
            await Probe(-1, 150);
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(TermitusLocations.Pick("", locations, delays)).IsEqualTo("new");
    }

    [Test]
    public async Task FreshAuto_ReusesCompletedSweep_UntilExactBoundary()
    {
        var clock = new Clock();
        var policy = new TermitusAutoProbeFreshness(clock);
        await policy.RefreshAsync(() => Task.FromResult(true));
        clock.Advance(TermitusAutoProbeFreshness.MaxAge - TimeSpan.FromTicks(1));
        await Assert.That(policy.NeedsRefresh(true, false, true)).IsFalse();
        clock.Advance(TimeSpan.FromTicks(1));
        await Assert.That(policy.NeedsRefresh(true, false, true)).IsTrue();
    }

    [Test]
    public async Task ManualAndApprovedHandover_KeepTheirExistingPositiveSelection()
    {
        var policy = new TermitusAutoProbeFreshness(new Clock()); // No completed sweep at all.
        await Assert.That(policy.NeedsRefresh(false, false, true)).IsFalse();
        await Assert.That(policy.NeedsRefresh(true, true, true)).IsFalse();
        // Existing no-answer behavior still probes for manual/approved target.
        await Assert.That(policy.NeedsRefresh(false, false, false)).IsTrue();
        await Assert.That(policy.NeedsRefresh(true, true, false)).IsTrue();
    }

    [Test]
    public async Task FailedRefresh_DoesNotKeepOldFreshnessOrOldWinningAnswer()
    {
        var clock = new Clock();
        var policy = new TermitusAutoProbeFreshness(clock);
        var delays = new Dictionary<string, int> { ["old"] = 25 };
        var locations = TermitusLocations.Group(new[] { ("old", (string?)"🇫🇷 Франция 1") });
        await policy.RefreshAsync(() => Task.FromResult(true));
        await policy.RefreshAsync(() => Task.FromResult(false), delays.Clear);
        await Assert.That(policy.NeedsRefresh(true, false, true)).IsTrue();
        await Assert.That(TermitusLocations.Pick("", locations, delays)).IsNull();
        delays["old"] = 25;
        try { await policy.RefreshAsync(() => throw new InvalidOperationException("synthetic probe"), delays.Clear); }
        catch (InvalidOperationException) { }
        await Assert.That(policy.NeedsRefresh(true, false, true)).IsTrue();
        await Assert.That(TermitusLocations.Pick("", locations, delays)).IsNull();
    }

    [Test]
    public async Task RefreshedAuto_PreservesExistingProtocolPreferenceAndManualLocation()
    {
        var policy = new TermitusAutoProbeFreshness(new Clock());
        var delays = new Dictionary<string, int>();
        var locations = TermitusLocations.Group(new[] { ("tcp", (string?)"🇫🇷 Франция 1"), ("udp", "🇫🇷 Франция 1 · H2"), ("other", "🇳🇱 Нидерланды 1") });
        await policy.RefreshAsync(() =>
        {
            delays["tcp"] = 90; delays["udp"] = 120; delays["other"] = 50;
            return Task.FromResult(true);
        });
        await Assert.That(TermitusLocations.Pick("", locations, delays, id => id == "udp")).IsEqualTo("udp");
        await Assert.That(TermitusLocations.Pick("🇫🇷 Франция 1", locations, delays)).IsEqualTo("tcp");
    }

    [Test]
    public async Task DelayedOldResult_FinishesBeforeNewSweepClearsAndSelects()
    {
        var policy = new TermitusAutoProbeFreshness(new Clock());
        var finishOld = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delays = new Dictionary<string, int>();
        var locations = TermitusLocations.Group(new[] { ("old", (string?)"🇫🇷 Франция 1"), ("new", "🇳🇱 Нидерланды 1") });
        var newerStarted = false;
        var old = policy.RefreshAsync(async () =>
        {
            await finishOld.Task;
            delays["old"] = 1; // Delayed Speedtest callback which would otherwise overwrite the new table.
            return true;
        }, delays.Clear);
        var newer = policy.RefreshAsync(() =>
        {
            newerStarted = true;
            delays["new"] = 150;
            return Task.FromResult(true);
        }, delays.Clear);
        await Assert.That(newerStarted).IsFalse();
        finishOld.SetResult(true);
        await Task.WhenAll(old, newer);
        await Assert.That(newerStarted).IsTrue();
        await Assert.That(delays.ContainsKey("old")).IsFalse();
        await Assert.That(TermitusLocations.Pick("", locations, delays)).IsEqualTo("new");
        await policy.RefreshAsync(() => Task.FromResult(false), delays.Clear);
        await Assert.That(policy.NeedsRefresh(true, false, true)).IsTrue();
    }
}
