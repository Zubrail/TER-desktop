using System.Net;
using System.Net.Sockets;
using System.Text;
using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

public class TermitusHttpSafetyTests
{
    [Test]
    public async Task OversizedChunkedBody_StopsBeforeWaitingForEndOfStream()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var server = Task.Run(async () =>
        {
            try
            {
                using var peer = await listener.AcceptTcpClientAsync(stop.Token);
                await using var stream = peer.GetStream();
                var request = new byte[1]; await stream.ReadExactlyAsync(request, stop.Token);
                var bytes = new byte[256 * 1024 + 1]; Array.Fill(bytes, (byte)'x');
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n{bytes.Length:X}\r\n"), stop.Token);
                await stream.WriteAsync(bytes, stop.Token);
                await stream.WriteAsync("\r\n"u8.ToArray(), stop.Token);
                // No terminating chunk: a reader that buffers everything waits until its timeout.
                await Task.Delay(Timeout.Infinite, stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or System.IO.IOException) { }
        });
        try
        {
            var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/oversized";
            var result = await TermitusHttp.GetAsync(url, null, TimeSpan.FromSeconds(2), stop.Token);
            await Assert.That(result.Status).IsNull();
            await Assert.That(result.Body).IsNull();
        }
        finally { stop.Cancel(); listener.Stop(); await server; }
    }

    [Test]
    public async Task AmbiguousPost_DoesNotReplayThroughDirectRoute()
    {
        var proxy = new TcpListener(IPAddress.Loopback, 0); proxy.Start();
        var origin = new TcpListener(IPAddress.Loopback, 0); origin.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proxyTask = Task.Run(async () =>
        {
            try
            {
                using var peer = await proxy.AcceptTcpClientAsync(stop.Token);
                accepted.SetResult();
                await Task.Delay(Timeout.Infinite, stop.Token);
            }
            catch (OperationCanceledException) { }
        });
        try
        {
            var url = $"http://127.0.0.1:{((IPEndPoint)origin.LocalEndpoint).Port}/support";
            var result = await TermitusHttp.PostJsonAsync(url, new { text = "synthetic" },
                ((IPEndPoint)proxy.LocalEndpoint).Port, TimeSpan.FromMilliseconds(250), stop.Token);
            await Assert.That(accepted.Task.IsCompletedSuccessfully).IsTrue();
            await Assert.That(result.Status).IsNull();
            await Assert.That(origin.Pending()).IsFalse();
        }
        finally { stop.Cancel(); proxy.Stop(); origin.Stop(); await proxyTask; }
    }
    [Test]
    public async Task ReadOnlyGet_StillFallsBackToDirect()
    {
        var proxy = new TcpListener(IPAddress.Loopback, 0); proxy.Start();
        var origin = new TcpListener(IPAddress.Loopback, 0); origin.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var proxyTask = Task.Run(async () =>
        {
            try
            {
                using var peer = await proxy.AcceptTcpClientAsync(stop.Token);
                await Task.Delay(Timeout.Infinite, stop.Token);
            }
            catch (OperationCanceledException) { }
        });
        var originTask = Task.Run(async () =>
        {
            using var peer = await origin.AcceptTcpClientAsync(stop.Token);
            await using var stream = peer.GetStream();
            var request = new byte[1]; await stream.ReadExactlyAsync(request, stop.Token);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}"), stop.Token);
        });
        try
        {
            var result = await TermitusHttp.GetAsync($"http://127.0.0.1:{((IPEndPoint)origin.LocalEndpoint).Port}/read",
                ((IPEndPoint)proxy.LocalEndpoint).Port, TimeSpan.FromSeconds(1), stop.Token);
            await Assert.That(result.Status).IsEqualTo(200);
            await Assert.That(result.Body).IsEqualTo("{}");
            await originTask;
        }
        finally { stop.Cancel(); proxy.Stop(); origin.Stop(); await proxyTask; }
    }

    [Test]
    public async Task SupportIdentity_RetryAfterDraftReloadKeepsIdAndWireContract()
    {
        var identity = new TermitusSupportRequestIdentity();
        var first = identity.For("https://example.test/sub/synthetic", "synthetic message");
        var draft = new TermitusReportDraft { RequestId = first, RequestFingerprint = identity.Fingerprint };
        var restoredDraft = System.Text.Json.JsonSerializer.Deserialize<TermitusReportDraft>(System.Text.Json.JsonSerializer.Serialize(draft))!;
        var retry = new TermitusSupportRequestIdentity();
        retry.Restore(restoredDraft.RequestId, restoredDraft.RequestFingerprint);
        await Assert.That(retry.For("https://example.test/sub/synthetic", "synthetic message")).IsEqualTo(first);
        using var payload = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new TermitusSupportPostRequest("synthetic message", first)));
        await Assert.That(payload.RootElement.GetProperty("request_id").GetString()).IsEqualTo(first);
        await Assert.That(payload.RootElement.GetProperty("text").GetString()).IsEqualTo("synthetic message");
        retry.Clear();
        await Assert.That(retry.For("https://example.test/sub/synthetic", "synthetic message") == first).IsFalse();
    }

    [Test]
    public async Task SupportIdentity_ChangedAccountOrMessageCannotReuseOperation()
    {
        var identity = new TermitusSupportRequestIdentity();
        var first = identity.For("account-a", "text");
        var changed = identity.For("account-a", "changed");
        await Assert.That(changed == first).IsFalse();
        await Assert.That(identity.For("account-b", "changed") == changed).IsFalse();
        identity.Restore("malformed", new string('A', 64));
        await Assert.That(identity.RequestId).IsNull();
    }

    [Test]
    public async Task LateSupportResponse_RequiresSameSubscriptionIdentityAndToken()
    {
        var original = new ServiceLib.Models.Entities.SubItem { Id = "synthetic-a", Url = "https://example.test/one" };
        await Assert.That(TermitusSupport.SameSubscription(original, new() { Id = original.Id, Url = original.Url })).IsTrue();
        await Assert.That(TermitusSupport.SameSubscription(original, null)).IsFalse();
        await Assert.That(TermitusSupport.SameSubscription(original, new() { Id = "synthetic-b", Url = original.Url })).IsFalse();
        await Assert.That(TermitusSupport.SameSubscription(original, new() { Id = original.Id, Url = "https://example.test/two" })).IsFalse();
    }

    [Test]
    public async Task BrowserTargets_RejectExecutableSchemesCredentialsAndControls()
    {
        foreach (var target in new[] { "file:///tmp/synthetic", "javascript:alert(1)", "custom-app://run", "http://example.test/", "https://user:pass@example.test/", "https://example.test/\nargument" })
        {
            await Assert.That(TermitusHttp.IsSafeBrowserUrl(target)).IsFalse();
            await Assert.That(TermitusHttp.OpenUrl(target)).IsFalse();
        }
        await Assert.That(TermitusHttp.IsSafeBrowserUrl("https://t.me/synthetic_bot?start=test")).IsTrue();
        await Assert.That(TermitusHttp.IsSafeBrowserUrl("https://example.test/payment?id=synthetic")).IsTrue();
    }

    [Test]
    public async Task OriginBoundHintsNeverFollowRedirectToJsonFromAnotherOrigin()
    {
        var source = new TcpListener(IPAddress.Loopback, 0); source.Start();
        var target = new TcpListener(IPAddress.Loopback, 0); target.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var redirected = false;
        var sourceServer = Task.Run(async () => {
            using var peer = await source.AcceptTcpClientAsync(stop.Token);
            await using var stream = peer.GetStream();
            var b = new byte[1]; await stream.ReadExactlyAsync(b, stop.Token);
            var location = $"http://127.0.0.1:{((IPEndPoint)target.LocalEndpoint).Port}/synthetic-hints";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 302 Found\r\nLocation: {location}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), stop.Token);
        });
        var targetServer = Task.Run(async () => {
            try {
                using var peer = await target.AcceptTcpClientAsync(stop.Token); redirected = true;
                await using var stream = peer.GetStream();
                var b = new byte[1]; await stream.ReadExactlyAsync(b, stop.Token);
                var body = Encoding.UTF8.GetBytes("{\"schema\":1,\"hints\":[]}");
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), stop.Token);
                await stream.WriteAsync(body, stop.Token);
            } catch (OperationCanceledException) { }
        });
        try {
            // HTTP is only this native loopback fixture; production HintUrl requires HTTPS.
            var result = await TermitusHttp.GetOriginBoundAsync($"http://127.0.0.1:{((IPEndPoint)source.LocalEndpoint).Port}/synthetic",
                TimeSpan.FromSeconds(2), stop.Token);
            await Assert.That(result.Status).IsEqualTo(302);
            await Assert.That(result.IsSuccess).IsFalse();
            await sourceServer;
            await Assert.That(redirected).IsFalse();
        } finally { stop.Cancel(); source.Stop(); target.Stop(); await Task.WhenAll(sourceServer, targetServer); }
    }

}
