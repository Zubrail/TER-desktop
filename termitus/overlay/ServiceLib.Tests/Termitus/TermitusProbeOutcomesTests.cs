using ServiceLib.Services;
using ServiceLib.Models.Configs;
using ServiceLib.Models.Dto;
using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

public class TermitusProbeOutcomesTests
{
    [Test]
    public async Task OneNumericResultDoesNotTurnQueuedSkippedOrEngineErrorIntoDown()
    {
        var outcomes = new TermitusProbeOutcomes();
        outcomes.Begin(["answer", "pending", "skip", "error", "down"]);
        outcomes.Record("answer", TermitusProbeOutcome.Answered);
        outcomes.Record("skip", TermitusProbeOutcome.Skipped);
        outcomes.Record("error", TermitusProbeOutcome.EngineError);
        outcomes.Record("down", TermitusProbeOutcome.NoResponse);
        await Assert.That(outcomes.Complete).IsFalse();
        await Assert.That(outcomes.Location(["pending"])).IsEqualTo(TermitusProbeOutcome.Queued);
        await Assert.That(outcomes.Location(["down", "skip"])).IsEqualTo(TermitusProbeOutcome.Skipped);
        await Assert.That(outcomes.Location(["down", "error"])).IsEqualTo(TermitusProbeOutcome.EngineError);
        await Assert.That(outcomes.Location(["down"])).IsEqualTo(TermitusProbeOutcome.NoResponse);
        await Assert.That(outcomes.Location(["answer", "down"])).IsEqualTo(TermitusProbeOutcome.Answered);
    }

    [Test]
    public async Task EngineFailureCallbackCannotGrantFreshnessAndNewSweepClearsOldResults()
    {
        var outcomes = new TermitusProbeOutcomes(); outcomes.Begin(["old"]);
        outcomes.Record("old", TermitusProbeOutcome.Answered);
        await Assert.That(outcomes.Complete).IsTrue();
        outcomes.Begin(["failed"]);
        var service = new SpeedtestService(new Config { SpeedTestItem = new() }, result => {
            if (result.ProbeOutcome is { } state) outcomes.Record(result.IndexId!, state);
            return Task.CompletedTask;
        });
        await (Task)typeof(SpeedtestService).GetMethod("ReportEngineFailure", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(service, [new List<ServerTestItem> { new() { IndexId = "failed" } }, new ConcurrentDictionary<string, byte>()])!;
        await Assert.That(service.RunSucceeded).IsFalse();
        var freshness = new TermitusAutoProbeFreshness();
        await freshness.RefreshAsync(() => Task.FromResult(outcomes.Complete));
        await Assert.That(freshness.NeedsRefresh(true, false, true)).IsTrue();
        await Assert.That(outcomes.Location(["old"])).IsEqualTo(TermitusProbeOutcome.Queued);
    }

    [Test]
    public async Task FirstConfirmedResponseSurvivesActualSecondInternalDeadline()
    {
        var calls = 0;
        var result = await TermitusRealPing.SampleAsync(new Uri("https://www.gstatic.com/generate_204"), async (_, ct) => {
            if (++calls == 1) return new HttpResponseMessage(HttpStatusCode.NoContent);
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(result > 0).IsTrue();
    }

    [Test]
    public async Task SynchronousSendReturningAfterWholeBudgetIsRejected()
    {
        var result = await TermitusRealPing.SampleAsync(new Uri("https://www.gstatic.com/generate_204"), (_, _) => {
            Thread.Sleep(Global.LocalFetch + TimeSpan.FromMilliseconds(100));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        });
        await Assert.That(result).IsEqualTo(-1);
    }

    [Test]
    public async Task FirstResponseIgnoringCancellationAfterInternalDeadlineIsRejected()
    {
        var calls = 0;
        var result = await TermitusRealPing.SampleAsync(new Uri("https://www.gstatic.com/generate_204"), async (_, ct) => {
            calls++;
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = ct.Register(() => cancelled.TrySetResult());
            await cancelled.Task; // Simulates HTTP completion/continuation arriving after cancellation.
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(result).IsEqualTo(-1);
    }

    [Test]
    public async Task LateSecondSuccessfulResponseDoesNotReplaceFirstConfirmedSample()
    {
        var calls = 0;
        var result = await TermitusRealPing.SampleAsync(new Uri("https://www.gstatic.com/generate_204"), async (_, ct) => {
            if (++calls == 1) return new HttpResponseMessage(HttpStatusCode.NoContent);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = ct.Register(() => cancelled.TrySetResult());
            await cancelled.Task;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(result > 0 && result < 5000).IsTrue();
    }

    [Test]
    public async Task ExplicitCancellationAfterFirstResponseDoesNotReturnLateSuccess()
    {
        using var cancel = new CancellationTokenSource(); var calls = 0; var cancelled = false;
        try {
            await TermitusRealPing.SampleAsync(new Uri("https://custom.example/test"), (_, ct) => {
                if (++calls == 2) { cancel.Cancel(); ct.ThrowIfCancellationRequested(); }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }, cancel.Token);
        } catch (OperationCanceledException) { cancelled = true; }
        await Assert.That(cancelled).IsTrue();
    }

    [Test]
    public async Task ExpectedStatusesPreserveCustomAndAppleMicrosoftUrlsWithoutAcceptingHttpErrors()
    {
        foreach (var url in new[] { "https://custom.example/test", "https://www.apple.com/library/test/success.html", "http://www.msftconnecttest.com/connecttest.txt" })
        {
            using var ok = new HttpResponseMessage(HttpStatusCode.OK);
            using var denied = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            using var failed = new HttpResponseMessage(HttpStatusCode.InternalServerError);
            await Assert.That(TermitusRealPing.ExpectedResponse(new Uri(url), ok)).IsTrue();
            await Assert.That(TermitusRealPing.ExpectedResponse(new Uri(url), denied)).IsFalse();
            await Assert.That(TermitusRealPing.ExpectedResponse(new Uri(url), failed)).IsFalse();
        }
        using var wrong = new HttpResponseMessage(HttpStatusCode.OK);
        await Assert.That(TermitusRealPing.ExpectedResponse(new Uri("https://www.gstatic.com/generate_204"), wrong)).IsFalse();
        var content = new DisposedContent();
        await TermitusRealPing.SampleAsync(new Uri("https://custom.example/test"), (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content }));
        await Assert.That(content.Disposed).IsTrue();
    }

    [Test]
    public async Task ActualHttpClientMeasuresHeadersWithoutBufferingCustomBodyAndRejectsBadStatus()
    {
        foreach (var status in new[] { 200, 401, 500 })
        {
            var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); listener.Start();
            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var server = Task.Run(async () => {
                    for (var i = 0; i < 2; i++)
                    {
                        using var socket = await listener.AcceptTcpClientAsync(bound.Token);
                        using var reader = new StreamReader(socket.GetStream(), leaveOpen: true);
                        while (!string.IsNullOrEmpty(await reader.ReadLineAsync(bound.Token))) { }
                        // Deliberately omit the promised body: HeadersRead must still observe the status.
                        var bytes = System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Test\r\nContent-Length: 1000000\r\nConnection: close\r\n\r\n");
                        await socket.GetStream().WriteAsync(bytes, bound.Token);
                    }
                });
                var result = await TermitusRealPing.MeasureAsync($"http://127.0.0.1:{port}/custom", null, bound.Token);
                await server;
                await Assert.That(result > 0).IsEqualTo(status == 200);
            }
            finally { listener.Stop(); }
        }
        using var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
        var builtin = new Uri("https://www.gstatic.com/generate_204");
        await Assert.That(TermitusRealPing.RequiresNoContent(builtin)).IsTrue();
        await Assert.That(TermitusRealPing.ExpectedResponse(builtin, redirect)).IsFalse();
    }

    [Test]
    public async Task ActualMalformedBatchCatchReportsEngineFailureInsteadOfSuccessfulRun()
    {
        var outcome = new TermitusProbeOutcomes(); outcome.Begin(["malformed"]);
        var service = new SpeedtestService(new Config { SpeedTestItem = new() }, result => {
            if (result.ProbeOutcome is { } state) outcome.Record(result.IndexId!, state);
            return Task.CompletedTask;
        });
        // RunLoop sets this before entering the real batch. No core can be generated from a null profile.
        typeof(SpeedtestService).GetProperty(nameof(SpeedtestService.RunSucceeded))!.SetValue(service, true);
        var run = typeof(SpeedtestService).GetMethod("RunRealPingAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        await (Task<bool>)run.Invoke(service, [new List<ServerTestItem> { new() { IndexId = "malformed", Profile = null! } },
            new ConcurrentDictionary<string, byte>(), CancellationToken.None])!;
        await Assert.That(service.RunSucceeded).IsFalse();
        await Assert.That(outcome.Location(["malformed"])).IsEqualTo(TermitusProbeOutcome.EngineError);
        await Assert.That(outcome.Complete).IsFalse();
    }

    [Test]
    public async Task QueuedOldUiCallbackCannotWriteAfterNewSweepAndIsAwaited()
    {
        var epoch = 1; var writes = 0; var queue = new Queue<Action>();
        var old = TermitusProbeOutcomes.PostIfCurrentAsync(() => epoch == 1,
            () => { writes++; return Task.CompletedTask; }, queue.Enqueue);
        await Assert.That(old.IsCompleted).IsFalse();
        epoch = 2;
        queue.Dequeue()(); await old;
        await Assert.That(writes).IsEqualTo(0);
        var newer = TermitusProbeOutcomes.PostIfCurrentAsync(() => epoch == 2,
            () => { writes++; return Task.CompletedTask; }, queue.Enqueue);
        queue.Dequeue()(); await newer;
        await Assert.That(writes).IsEqualTo(1);
    }

    [Test]
    public async Task MeasuredSnapshotDoesNotAliasChangedProfileOrReplacementFeed()
    {
        var profile = new ServiceLib.Models.Entities.ProfileItem { IndexId = "same", Subid = "group", Password = "synthetic", Port = 443, Address = "example.test" };
        var feed = new ServiceLib.Models.Entities.SubItem { Id = "group", Url = "https://example.test/subscription/synthetic" };
        var measured = new TermitusProbeSnapshot([profile], [feed]);
        await Assert.That(measured.Matches(new TermitusProbeSnapshot([profile], [feed], "new test policy"))).IsFalse();
        await Assert.That(measured.Contains(profile)).IsTrue();
        profile.Password = "changed";
        await Assert.That(measured.Contains(profile)).IsFalse();
        await Assert.That(measured.Matches(new TermitusProbeSnapshot([profile], [feed]))).IsFalse();
        profile.Password = "synthetic"; feed.Url = "https://example.test/subscription/replaced";
        await Assert.That(measured.Matches(new TermitusProbeSnapshot([profile], [feed]))).IsFalse();
    }

    [Test]
    public async Task BadConfiguredUrlIsMeasurementErrorNotNegativeEndpointProbe()
    {
        foreach (var url in new[] { "not a URI", "file:///private/synthetic" })
        {
            var invalid = false;
            try { await TermitusRealPing.MeasureAsync(url, null); }
            catch (ArgumentException) { invalid = true; }
            await Assert.That(invalid).IsTrue();
        }
    }

    [Test]
    public async Task OwnedSweepUsesDeepCapturedProfileInsteadOfRefetchingMutableDatabase()
    {
        var profile = new ServiceLib.Models.Entities.ProfileItem { IndexId = "captured-only-not-in-db", Port = 443,
            ConfigType = ServiceLib.Enums.EConfigType.VLESS, CoreType = ServiceLib.Enums.ECoreType.Xray, Password = "captured-synthetic" };
        var service = new SpeedtestService(new Config { SpeedTestItem = new() }, _ => Task.CompletedTask, useCapturedProfiles: true);
        var items = await (Task<List<ServerTestItem>>)typeof(SpeedtestService).GetMethod("GetClearItem", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(service, [ServiceLib.Enums.ESpeedActionType.Realping, new List<ServiceLib.Models.Entities.ProfileItem> { profile }])!;
        profile.Password = "replaced";
        await Assert.That(items.Single().Profile.Password).IsEqualTo("captured-synthetic");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ActualStaleMeasuredProfileCannotWriteProfileExBeforeVmCallback(bool cancelAtPredicate)
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); listener.Start();
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var measuring = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var predicateEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var predicateRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = true; var callbacks = 0;
        var id = "owned-stale-" + Guid.NewGuid().ToString("N");
        try
        {
            var server = Task.Run(async () => {
                for (var i = 0; i < 2; i++)
                {
                    using var socket = await listener.AcceptTcpClientAsync(bound.Token);
                    var stream = socket.GetStream(); var header = new byte[4];
                    await stream.ReadExactlyAsync(header.AsMemory(0, 2), bound.Token);
                    var methods = new byte[header[1]]; await stream.ReadExactlyAsync(methods, bound.Token);
                    await stream.WriteAsync(new byte[] { 5, 0 }, bound.Token);
                    await stream.ReadExactlyAsync(header, bound.Token);
                    var addressSize = header[3] switch { 1 => 4, 4 => 16, 3 => stream.ReadByte(), _ => throw new InvalidOperationException("synthetic SOCKS address") };
                    await stream.ReadExactlyAsync(new byte[addressSize + 2], bound.Token);
                    await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, bound.Token);
                    using var reader = new StreamReader(stream, leaveOpen: true);
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(bound.Token))) { }
                    measuring.TrySetResult(); await release.Task.WaitAsync(bound.Token);
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), bound.Token);
                }
            });
            var service = new SpeedtestService(new Config { SpeedTestItem = new() { SpeedPingTestUrl = "http://synthetic.example/test" } },
                _ => { callbacks++; return Task.CompletedTask; }, useCapturedProfiles: true, ownedProfileCurrent: async _ => {
                    if (cancelAtPredicate) { predicateEntered.TrySetResult(); await predicateRelease.Task; }
                    return current;
                });
            var item = new ServerTestItem { IndexId = id, Port = ((IPEndPoint)listener.LocalEndpoint).Port,
                Profile = new ServiceLib.Models.Entities.ProfileItem { IndexId = id } };
            var method = typeof(SpeedtestService).GetMethod("DoRealPing", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var probe = (Task<int>)method.Invoke(service, [item, new ConcurrentDictionary<string, byte>(), bound.Token])!;
            await measuring.Task.WaitAsync(bound.Token);
            if (cancelAtPredicate)
            {
                release.TrySetResult(); await predicateEntered.Task.WaitAsync(bound.Token);
                bound.Cancel(); predicateRelease.TrySetResult();
                var cancelled = false;
                try { await probe; } catch (OperationCanceledException) { cancelled = true; }
                await Assert.That(cancelled).IsTrue();
            }
            else { current = false; release.TrySetResult(); await probe; }
            await server;
            var records = await ServiceLib.Manager.ProfileExManager.Instance.GetProfileExs();
            await Assert.That(records.Any(p => p.IndexId == id)).IsFalse();
            await Assert.That(callbacks).IsEqualTo(0);
            await Assert.That(service.RunSucceeded).IsFalse();
        }
        finally { listener.Stop(); }
    }

    [Test]
    public async Task ActualRunCleanupReleasesOwnedCancellationEvenIfCompletionCallbackThrows()
    {
        SpeedtestService? service = null; CancellationTokenSource? captured = null;
        var field = typeof(SpeedtestService).GetField("_runCtsList", BindingFlags.NonPublic | BindingFlags.Instance)!;
        service = new SpeedtestService(new Config { SpeedTestItem = new() }, _ => {
            captured = ((List<CancellationTokenSource>)field.GetValue(service!)!).Single();
            throw new InvalidOperationException("synthetic completion failure");
        });
        try { await service.RunLoop(ServiceLib.Enums.ESpeedActionType.Realping, null!); }
        catch (Exception) { }
        await Assert.That(((List<CancellationTokenSource>)field.GetValue(service)!).Count).IsEqualTo(0);
        await Assert.That(captured != null).IsTrue();
        var disposed = false;
        try { captured!.Cancel(); } catch (ObjectDisposedException) { disposed = true; }
        await Assert.That(disposed).IsTrue();
    }

    private sealed class DisposedContent : StringContent
    {
        public bool Disposed { get; private set; }
        public DisposedContent() : base("") { }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }
}
