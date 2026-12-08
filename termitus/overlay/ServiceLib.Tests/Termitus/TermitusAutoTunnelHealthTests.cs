using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

public class TermitusAutoTunnelHealthTests
{
    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(int seconds) => _ticks += TimeSpan.FromSeconds(seconds).Ticks;
    }

    [Test]
    public async Task IntervalAndConfirmation_RequireTwoFailedRounds_WithHoldoff()
    {
        var clock = new Clock(); var p = new TermitusAutoTunnelHealth(clock); var calls = 0;
        Task<bool> Fail(CancellationToken _) { calls++; return Task.FromResult(false); }
        await Assert.That(await p.CheckAsync("auto-core1", Fail, () => true)).IsFalse();
        clock.Advance(29);
        await Assert.That(await p.CheckAsync("auto-core1", Fail, () => true)).IsFalse();
        await Assert.That(calls).IsEqualTo(0);
        clock.Advance(1);
        await Assert.That(await p.CheckAsync("auto-core1", Fail, () => true)).IsFalse();
        clock.Advance(4);
        await Assert.That(await p.CheckAsync("auto-core1", Fail, () => true)).IsFalse();
        clock.Advance(1);
        await Assert.That(await p.CheckAsync("auto-core1", Fail, () => true)).IsTrue();
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(await p.CheckAsync("auto-core1", Fail, () => true)).IsFalse();
        await Assert.That(calls).IsEqualTo(2);
    }

    [Test]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task IndependentEndpoints_OnlyBothFailuresAreUnhealthy(bool first, bool second)
    {
        var seen = new List<string>();
        var healthy = await TermitusNetwork.ProbeIndependentAsync((url, _) =>
        { seen.Add(url); return Task.FromResult(url == TermitusNetwork.AutoHealthEndpoints[0] ? first : second); }, CancellationToken.None);
        await Assert.That(healthy).IsEqualTo(first || second);
        await Assert.That(seen.Count).IsEqualTo(first ? 1 : 2);
        await Assert.That(new Uri(TermitusNetwork.AutoHealthEndpoints[0]).Host == new Uri(TermitusNetwork.AutoHealthEndpoints[1]).Host).IsFalse();
        await Assert.That(TermitusNetwork.AutoHealthEndpoints.All(x => new Uri(x).Scheme == "https")).IsTrue();
    }

    [Test]
    public async Task HealthyIdleJitterAndOneFailedEndpoint_NeverRequestRecovery()
    {
        var clock = new Clock(); var p = new TermitusAutoTunnelHealth(clock);
        for (var i = 0; i < 80; i++)
        {
            clock.Advance(i % 3 == 0 ? 31 : 9);
            var failed = await p.CheckAsync("same-auto-core", ct => TermitusNetwork.ProbeIndependentAsync(
                (url, _) => Task.FromResult(url == TermitusNetwork.AutoHealthEndpoints[1]), ct), () => true);
            await Assert.That(failed).IsFalse();
        }
    }

    [Test]
    [Arguments("disconnect")]
    [Arguments("manual")]
    [Arguments("network")]
    [Arguments("refresh")]
    [Arguments("core-replaced")]
    public async Task LateUncancellableFailure_CannotActAfterIdentityChanges(string change)
    {
        var clock = new Clock(); var p = new TermitusAutoTunnelHealth(clock);
        var run = new TermitusCoreRun(); run.Started("old", true);
        var generation = run.Capture("old", true)!.Value;
        var current = true;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool IsCurrent() => current && run.Matches("old", generation, true);
        await p.CheckAsync("old", _ => Task.FromResult(false), IsCurrent);
        clock.Advance(30);
        await p.CheckAsync("old", _ => Task.FromResult(false), IsCurrent); // first failure
        clock.Advance(5);
        var pending = p.CheckAsync("old", _ => done.Task, IsCurrent);
        if (change == "core-replaced") { run.Stopped(); run.Started("old", true); }
        else { current = false; p.Invalidate(); }
        done.SetResult(false);
        await Assert.That(await pending).IsFalse();
    }

    [Test]
    public async Task NullManualIdentity_NoProbe_ChangedIdentityRequiresNewInterval()
    {
        var clock = new Clock(); var p = new TermitusAutoTunnelHealth(clock); var calls = 0;
        Task<bool> Probe(CancellationToken _) { calls++; return Task.FromResult(false); }
        await p.CheckAsync("auto", Probe, () => true); clock.Advance(30);
        await p.CheckAsync("auto", Probe, () => true);
        await p.CheckAsync(null, Probe, () => true); clock.Advance(100);
        await Assert.That(await p.CheckAsync(null, Probe, () => true)).IsFalse();
        await Assert.That(await p.CheckAsync("new-generation", Probe, () => true)).IsFalse();
        await Assert.That(calls).IsEqualTo(1);
        clock.Advance(30);
        await Assert.That(await p.CheckAsync("new-generation", Probe, () => true)).IsFalse();
    }

    [Test]
    public async Task ConcurrentTicks_UseOneLease_AndInvalidateCancelsProbe()
    {
        var clock = new Clock(); var p = new TermitusAutoTunnelHealth(clock); var calls = 0;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        Task<bool> Probe(CancellationToken ct) { calls++; token = ct; return done.Task; }
        await p.CheckAsync("a", Probe, () => true); clock.Advance(30);
        var one = p.CheckAsync("a", Probe, () => true);
        await Assert.That(await p.CheckAsync("a", Probe, () => true)).IsFalse();
        await Assert.That(calls).IsEqualTo(1);
        p.Invalidate();
        await Assert.That(token.IsCancellationRequested).IsTrue();
        done.SetResult(false);
        await Assert.That(await one).IsFalse();
    }

    [Test]
    public async Task ConfirmedFailure_ReusesExistingBoundedGuard_NoRecoveryLoop()
    {
        var clock = new Clock(); var health = new TermitusAutoTunnelHealth(clock);
        var guard = new TermitusReconnectPolicy(); var epoch = DateTime.UtcNow;
        var fixes = 0; var notices = 0;
        for (var sec = 0; sec < 240; sec++)
        {
            if (!guard.NoConnection && await health.CheckAsync("auto", _ => Task.FromResult(false), () => true)) guard.ReportProbe(false);
            var next = guard.Next(true, true, epoch.AddSeconds(sec));
            if (next.Action == TermitusGuardAction.Recover) fixes++; // Auto's next failure needs a fresh confirmed pair.
            if (next.Action == TermitusGuardAction.NoConnection) notices++;
            clock.Advance(1);
        }
        await Assert.That(fixes).IsEqualTo(TermitusReconnectPolicy.MaxAliveAttempts);
        await Assert.That(notices).IsEqualTo(1);
    }
    [Test]
    [Arguments(0)]
    [Arguments(3500)]
    public async Task ActualProxyPath_RejectsUntrustedTlsForBothIndependentHosts(int socksDelayMs)
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=synthetic.invalid", key, System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(10));
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var hosts = new List<string>();
        var clientHellos = 0;
        var server = Task.Run(async () =>
        {
            for (var n = 0; n < 2; n++)
            {
                using var peer = await listener.AcceptTcpClientAsync(stop.Token);
                using var stream = peer.GetStream();
                var greeting = new byte[2]; await stream.ReadExactlyAsync(greeting, stop.Token);
                await stream.ReadExactlyAsync(new byte[greeting[1]], stop.Token);
                await stream.WriteAsync(new byte[] { 5, 0 }, stop.Token);
                var connect = new byte[4]; await stream.ReadExactlyAsync(connect, stop.Token);
                if (connect[3] != 3) throw new InvalidOperationException("expected remote hostname SOCKS request");
                var name = new byte[stream.ReadByte()]; await stream.ReadExactlyAsync(name, stop.Token);
                await stream.ReadExactlyAsync(new byte[2], stop.Token);
                hosts.Add(Encoding.ASCII.GetString(name));
                await Task.Delay(socksDelayMs, stop.Token);
                await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, stop.Token);
                using var tls = new System.Net.Security.SslStream(stream, leaveInnerStreamOpen: true);
                try
                {
                    await tls.AuthenticateAsServerAsync(new System.Net.Security.SslServerAuthenticationOptions
                    { ServerCertificateSelectionCallback = (_, _) => { clientHellos++; return cert; } }, stop.Token);
                }
                catch (System.Security.Authentication.AuthenticationException) { }
                catch (IOException) { }
            }
        });
        try
        {
            var healthy = await TermitusNetwork.ProbeIndependentThroughCoreAsync(((IPEndPoint)listener.LocalEndpoint).Port, stop.Token);
            await server;
            await Assert.That(healthy).IsFalse();
            await Assert.That(clientHellos).IsEqualTo(2); // Old3sconnectcap never reached TLS after3.5s SOCKS negotiation.
            await Assert.That(hosts.SequenceEqual(TermitusNetwork.AutoHealthEndpoints.Select(x => new Uri(x).Host))).IsTrue();
        }
        finally { stop.Cancel(); listener.Stop(); }
    }

    [Test]
    public async Task HealthyConfirmation_ClearsFirstFailure_ThenNeedsTwoNewFailures()
    {
        var clock = new Clock(); var p = new TermitusAutoTunnelHealth(clock);
        var healthy = false;
        Task<bool> Probe(CancellationToken _) => Task.FromResult(healthy);
        await p.CheckAsync("a", Probe, () => true); clock.Advance(30);
        await p.CheckAsync("a", Probe, () => true); clock.Advance(5);
        healthy = true;
        await Assert.That(await p.CheckAsync("a", Probe, () => true)).IsFalse();
        healthy = false; clock.Advance(30);
        await Assert.That(await p.CheckAsync("a", Probe, () => true)).IsFalse();
        clock.Advance(5);
        await Assert.That(await p.CheckAsync("a", Probe, () => true)).IsTrue();
    }

    [Test]
    public async Task LiveProbeGate_AutoWaitsWithoutOverlap_AndManualCancellationWins()
    {
        var clock = new Clock(); var p = new TermitusAutoTunnelHealth(clock);
        using var shared = new SemaphoreSlim(1, 1);
        var calls = 0;
        async Task<bool> Probe(CancellationToken ct)
        {
            await shared.WaitAsync(ct);
            try { ct.ThrowIfCancellationRequested(); calls++; return false; }
            finally { shared.Release(); }
        }
        await p.CheckAsync("a", Probe, () => true); clock.Advance(30);
        await shared.WaitAsync(); // Existing UI ping owns the same gate.
        var auto = p.CheckAsync("a", Probe, () => true);
        await Assert.That(calls).IsEqualTo(0);
        await p.CheckAsync(null, Probe, () => false); // Manual/off invalidates pending gate acquisition.
        shared.Release();
        await Assert.That(await auto).IsFalse();
        await Assert.That(calls).IsEqualTo(0);
        await p.CheckAsync("a", Probe, () => true); clock.Advance(30);
        await Assert.That(await p.CheckAsync("a", Probe, () => true)).IsFalse();
        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    public async Task ActualViewModel_ManualAndDisconnectedNeverReachCoreOrNetworkProbe()
    {
        // No constructor/network/UI/global config: only actual guard entry's early boundaries.
        var type = typeof(ServiceLib.ViewModels.TermitusHomeViewModel);
        var vm = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        type.GetField("_autoHealth", flags)!.SetValue(vm, new TermitusAutoTunnelHealth());
        type.GetField("_choice", flags)!.SetValue(vm, "manual-location");
        type.GetField("_connected", flags)!.SetValue(vm, true);
        var method = type.GetMethod("CheckAutoHealthAsync", flags)!;
        await (Task)method.Invoke(vm, ["en0=192.0.2.2"])!; // _main intentionally absent: must never be reached.
        type.GetField("_choice", flags)!.SetValue(vm, TermitusLocations.AutoKey);
        type.GetField("_connected", flags)!.SetValue(vm, false);
        await (Task)method.Invoke(vm, ["en0=192.0.2.2"])!;
    }

    [Test]
    public async Task ActualViewModel_DiscardedRecoveryNeverSelectsOrReloads()
    {
        var type = typeof(ServiceLib.ViewModels.TermitusHomeViewModel);
        var vm = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var recovery = new TermitusGuardDecision(TermitusGuardAction.Recover, TermitusTrigger.TunnelDead, 2, true);
        await (Task)type.GetMethod("RecoverAsync", flags)!.Invoke(vm, [recovery, (Func<bool>)(() => false)])!;
        type.GetField("_locations", flags)!.SetValue(vm, TermitusLocations.Group(new[] { ("id", (string?)"Synthetic") }));
        var selected = await (Task<ProfileItem?>)type.GetMethod("ApplyChoiceAsync", flags)!.Invoke(vm, [(Func<bool>)(() => false)])!;
        await Assert.That(selected).IsNull(); // _config/_main absent: real method must return before selected-profile writes/reload.
    }

    [Test]
    public async Task DelayedHealthyPairDoesNotRecoverAndInvalidationCancelsWait()
    {
        var clock = new Clock(); var health = new TermitusAutoTunnelHealth(clock);
        await health.CheckAsync("owned", _ => Task.FromResult(true), () => true); clock.Advance(30);
        var watch = Stopwatch.StartNew();
        await Assert.That(await health.CheckAsync("owned", async ct => {
            await Task.Delay(4200, ct); return true; // Synthetic successful204 outcome after4s; not a TLS validation substitute.
        }, () => true)).IsFalse();
        await Assert.That(watch.Elapsed >= TimeSpan.FromSeconds(4)).IsTrue();
        clock.Advance(30);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = health.CheckAsync("owned", async ct => { entered.SetResult(); await Task.Delay(20000, ct); return false; }, () => true);
        await entered.Task; watch.Restart(); health.Invalidate();
        await Assert.That(await pending).IsFalse();
        await Assert.That(watch.Elapsed < TimeSpan.FromSeconds(2)).IsTrue();
    }

    [Test]
    public async Task ActualPrivateProbeCancellationInterruptsSlowSocksWithoutTlsRelaxation()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var cancel = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = Task.Run(async () => {
            try {
                using var peer = await listener.AcceptTcpClientAsync(stop.Token);
                using var stream = peer.GetStream(); var greeting = new byte[2];
                await stream.ReadExactlyAsync(greeting, stop.Token);
                await stream.ReadExactlyAsync(new byte[greeting[1]], stop.Token);
                entered.SetResult(); await Task.Delay(20000, stop.Token);
            } catch (OperationCanceledException) { }
        });
        try {
            var method = typeof(TermitusNetwork).GetMethod("ProbeStrictHeadAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            var pending = (Task<bool>)method.Invoke(null, new object[] { ((IPEndPoint)listener.LocalEndpoint).Port, TermitusNetwork.AutoHealthEndpoints[0], cancel.Token })!;
            await entered.Task; var watch = Stopwatch.StartNew(); cancel.Cancel();
            var cancelled = false;
            try { await pending; } catch (OperationCanceledException) { cancelled = true; }
            await Assert.That(cancelled).IsTrue();
            await Assert.That(watch.Elapsed < TimeSpan.FromSeconds(2)).IsTrue();
        } finally { stop.Cancel(); listener.Stop(); await server; }
    }

}
