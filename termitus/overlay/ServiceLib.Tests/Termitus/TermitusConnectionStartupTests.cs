using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

public class TermitusConnectionStartupTests
{
    [Test]
    [Arguments(204, true)]
    [Arguments(302, false)]
    [Arguments(404, false)]
    [Arguments(407, false)]
    [Arguments(503, false)]
    public async Task ActualSocksProbe_RequiresSuccessfulHttpResponse(int status, bool expected)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var server = Task.Run(async () =>
        {
            using var peer = await listener.AcceptTcpClientAsync(stop.Token);
            using var stream = peer.GetStream();
            var greeting = new byte[2]; await stream.ReadExactlyAsync(greeting, stop.Token);
            await stream.ReadExactlyAsync(new byte[greeting[1]], stop.Token);
            await stream.WriteAsync(new byte[] { 5, 0 }, stop.Token);
            var connect = new byte[4]; await stream.ReadExactlyAsync(connect, stop.Token);
            var length = connect[3] switch { 1 => 4, 4 => 16, 3 => stream.ReadByte(), _ => throw new InvalidOperationException() };
            await stream.ReadExactlyAsync(new byte[length + 2], stop.Token);
            await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, stop.Token);
            using var reader = new StreamReader(stream, leaveOpen: true);
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(stop.Token))) { }
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Synthetic\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), stop.Token);
        });
        try
        {
            var ok = await TermitusNetwork.ProbeThroughCoreAsync(((IPEndPoint)listener.LocalEndpoint).Port,
                "http://192.0.2.1/health", TimeSpan.FromSeconds(4));
            await server;
            await Assert.That(ok).IsEqualTo(expected);
        }
        finally { stop.Cancel(); listener.Stop(); }
    }

    [Test]
    public async Task AliveOldCoreOrFailedRequiredCore_DoesNotProbeOrConfirmNewSelection()
    {
        var run = new TermitusCoreRun();
        run.Started("old", true);
        var probes = 0;
        var ok = await TermitusConnectionStartup.ConfirmAsync(() => run.Capture("new", true),
            () => { probes++; return Task.FromResult(true); }, g => run.Matches("new", g, true));
        await Assert.That(ok).IsFalse();
        await Assert.That(probes).IsEqualTo(0);
        run.Started("new", false);
        await Assert.That(await TermitusConnectionStartup.ConfirmAsync(() => run.Capture("new", true),
            () => Task.FromResult(true), g => run.Matches("new", g, true))).IsFalse();
    }

    [Test]
    public async Task AliveCoreWithFailedProbe_IsNotHealthy_AndExistingGuardCanRecover()
    {
        var run = new TermitusCoreRun();
        run.Started("target", true);
        var ok = await TermitusConnectionStartup.ConfirmAsync(() => run.Capture("target", true),
            () => Task.FromResult(false), g => run.Matches("target", g, true));
        await Assert.That(ok).IsFalse();
        var policy = new TermitusReconnectPolicy();
        policy.ReportProbe(ok);
        var decision = policy.Next(true, true, DateTime.UtcNow);
        await Assert.That(decision.Action).IsEqualTo(TermitusGuardAction.Recover);
        await Assert.That(TermitusConnectionPresentation.Resolve(true, true, false, false, true, false, false))
            .IsEqualTo(TermitusConnectionState.NoConnection);
        var fixes = 1;
        var notices = 0;
        var now = DateTime.UtcNow;
        policy.ReportProbe(false); // The existing recovery's bounded probe also failed.
        for (var seconds = 2; seconds < 180; seconds += 2)
        {
            var next = policy.Next(true, true, now.AddSeconds(seconds));
            if (next.Action == TermitusGuardAction.Recover) { fixes++; policy.ReportProbe(false); }
            if (next.Action == TermitusGuardAction.NoConnection) notices++;
        }
        await Assert.That(fixes).IsEqualTo(TermitusReconnectPolicy.MaxAliveAttempts);
        await Assert.That(notices).IsEqualTo(1);
    }

    [Test]
    public async Task SuccessfulProbeCannotConfirmAReplacedProcess()
    {
        var run = new TermitusCoreRun();
        run.Started("target", true);
        var ok = await TermitusConnectionStartup.ConfirmAsync(() => run.Capture("target", true), () =>
        {
            run.Stopped(); run.Started("target", true); // Same profile, another actual core generation.
            return Task.FromResult(true);
        }, g => run.Matches("target", g, true));
        await Assert.That(ok).IsFalse();
        await Assert.That(await TermitusConnectionStartup.ConfirmAsync(() => run.Capture("target", true),
            () => Task.FromResult(true), g => run.Matches("target", g, true))).IsTrue();
    }
}
