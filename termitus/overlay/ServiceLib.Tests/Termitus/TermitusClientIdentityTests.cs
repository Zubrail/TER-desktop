using System.Net;
using System.Net.Http;
using System.Text.Json;
using ServiceLib.Services;
using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

public class TermitusClientIdentityTests
{
    private const string Feed = "https://termitus.online/subscription/synthetic-token?variant=mobile&advanced=0";
    private static readonly string Id = new('a', 64);

    [Test]
    public async Task Identity_IsSeparate64LowerHex_AndDurableAcrossRepeatedReads()
    {
        string? stored = null;
        var writes = 0;
        var first = TermitusClientIdentity.GetOrCreate(() => stored, s => { stored = s; writes++; }, TermitusClientIdentity.NewId);
        var second = TermitusClientIdentity.GetOrCreate(() => stored, _ => throw new Exception(), () => throw new Exception());
        await Assert.That(TermitusClientIdentity.IsValid(first)).IsTrue();
        await Assert.That(first).IsEqualTo(second);
        await Assert.That(writes).IsEqualTo(1);
        await Assert.That(TermitusClientIdentity.IsValid(new string('A', 64))).IsFalse();
        await Assert.That(TermitusClientIdentity.IsValid(new string('a', 32))).IsFalse();
        await Assert.That(TermitusClientIdentity.NewId() == first).IsFalse();
    }

    [Test]
    public async Task ConcurrentReaders_RegisterOnePersistedIdentity()
    {
        string? stored = null;
        var writes = 0;
        var ids = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() =>
            TermitusClientIdentity.GetOrCreate(() => stored, s => { stored = s; writes++; }, TermitusClientIdentity.NewId))));
        await Assert.That(ids.Distinct().Count()).IsEqualTo(1);
        await Assert.That(writes).IsEqualTo(1);
    }

    [Test]
    public async Task FailedPersistenceOrCorruption_DoesNotReturnEphemeralReplacement()
    {
        await Assert.That(TermitusClientIdentity.GetOrCreate(() => null, _ => { }, () => Id)).IsNull();
        await Assert.That(TermitusClientIdentity.GetOrCreate(() => null, _ => throw new IOException("synthetic"), () => Id)).IsNull();
        await Assert.That(TermitusClientIdentity.GetOrCreate(() => "corrupted", _ => throw new Exception(), () => throw new Exception())).IsNull();
    }

    [Test]
    public async Task Scope_ExcludesForeignOriginsTestAndNonFeedOperations()
    {
        await Assert.That(TermitusClientIdentity.IsFeed(Feed)).IsTrue();
        await Assert.That(TermitusClientIdentity.IsFeed(Feed + "#synthetic-title")).IsTrue();
        await Assert.That(TermitusClientIdentity.IsFeed(Feed + "&test=0")).IsTrue();
        await Assert.That(TermitusClientIdentity.IsFeed(Feed + "&test=1&test=0")).IsTrue();
        foreach (var url in new[] { "http://termitus.online/subscription/a", "https://termitus.online.evil/subscription/a",
            "https://other.invalid/subscription/a", "https://termitus.online:444/subscription/a", "https://user@termitus.online/subscription/a",
            "https://termitus.online/subscription/a/info", "https://termitus.online/subscription/a/account/devices", "https://termitus.online/subscription/a/logout",
            "https://termitus.online/subscription/a?test=1", "https://termitus.online/subscription/a?%74est=%31" })
            await Assert.That(TermitusClientIdentity.IsFeed(url)).IsFalse();
        await Assert.That(TermitusClientIdentity.IsLogin("https://termitus.online/app/login/start")).IsTrue();
        await Assert.That(TermitusClientIdentity.IsLogin("https://other.invalid/app/login/start")).IsFalse();
    }

    [Test]
    public async Task RealSettingsFile_RepeatedReadRetainsIdentityAndTrialSeparation()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ter-id-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "settings.txt");
            File.WriteAllText(file, "install_id=synthetic-trial-only\ntheme=dark\n");
            var first = TermitusSettings.ClientInstallIdAtPath(file);
            var second = TermitusSettings.ClientInstallIdAtPath(file);
            var map = TermitusSettings.Parse(File.ReadAllLines(file));
            await Assert.That(TermitusClientIdentity.IsValid(first)).IsTrue();
            await Assert.That(second).IsEqualTo(first);
            await Assert.That(map["install_id"]).IsEqualTo("synthetic-trial-only");
            await Assert.That(map["theme"]).IsEqualTo("dark");
            await Assert.That(map["client_install_id"]).IsEqualTo(first);
            await Assert.That(Directory.GetFiles(dir).Length).IsEqualTo(1);
            if (!OperatingSystem.IsWindows())
                await Assert.That(File.GetUnixFileMode(file)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public async Task RealSettingsCorruptionAndIOFailure_FailClosedPreservingBytes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ter-id-failure-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "settings.txt");
            const string original = "client_install_id=damaged\ntheme=dark\n";
            File.WriteAllText(file, original);
            await Assert.That(TermitusSettings.ClientInstallIdAtPath(file)).IsNull();
            await Assert.That(File.ReadAllText(file)).IsEqualTo(original);
            var occupied = Path.Combine(dir, "occupied");
            Directory.CreateDirectory(occupied);
            await Assert.That(TermitusSettings.ClientInstallIdAtPath(occupied)).IsNull();
            await Assert.That(Directory.Exists(occupied)).IsTrue();
            await Assert.That(Directory.GetFiles(dir).Length).IsEqualTo(1);
            if (!OperatingSystem.IsWindows())
            {
                File.WriteAllText(file, "theme=dark\n");
                File.SetUnixFileMode(file, UnixFileMode.None);
                try { await Assert.That(TermitusSettings.ClientInstallIdAtPath(file)).IsNull(); }
                finally { File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                await Assert.That(File.ReadAllText(file)).IsEqualTo("theme=dark\n");
                File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                try { await Assert.That(TermitusSettings.ClientInstallIdAtPath(file)).IsNull(); }
                finally { File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
                await Assert.That(File.ReadAllText(file)).IsEqualTo("theme=dark\n");
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class Capture : HttpMessageHandler
    {
        public int Calls;
        public string? Header;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls++;
            Header = req.Headers.TryGetValues(TermitusClientIdentity.HeaderName, out var values) ? string.Join(",", values) : null;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://other.invalid/") } });
        }
    }

    [Test]
    public async Task ActualMessage_OneIdentity_ReplacesCustomOverride_NoRedirectRetry()
    {
        var capture = new Capture();
        using var client = new HttpClient(TermitusClientIdentity.WrapFeed(capture, () => Id));
        using var request = new HttpRequestMessage(HttpMethod.Get, Feed);
        request.Headers.Add(TermitusClientIdentity.HeaderName, "custom-override");
        using var response = await client.SendAsync(request);
        await Assert.That(capture.Header).IsEqualTo(Id);
        await Assert.That(capture.Calls).IsEqualTo(1);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        using var sockets = new SocketsHttpHandler { AllowAutoRedirect = true };
        using var wrapped = TermitusClientIdentity.Wrap(sockets, Feed);
        await Assert.That(sockets.AllowAutoRedirect).IsFalse();
    }

    [Test]
    public async Task ActualForeignMessage_DoesNotReadIdentity_AndKeepsRedirectPolicy()
    {
        var capture = new Capture();
        using var client = new HttpClient(TermitusClientIdentity.WrapFeed(capture, () => throw new Exception("must not read")));
        using var response = await client.GetAsync("https://other.invalid/subscription/a");
        await Assert.That(capture.Header).IsNull();
        using var sockets = new SocketsHttpHandler { AllowAutoRedirect = true };
        var wrapped = TermitusClientIdentity.Wrap(sockets, "https://other.invalid/subscription/a");
        await Assert.That(ReferenceEquals(sockets, wrapped)).IsTrue();
        await Assert.That(sockets.AllowAutoRedirect).IsTrue();
    }

    [Test]
    public async Task MissingDurableIdentity_PreventsActualRequest()
    {
        var capture = new Capture();
        using var client = new HttpClient(TermitusClientIdentity.WrapFeed(capture, () => null));
        var failed = false;
        try { using var response = await client.GetAsync(Feed); }
        catch (InvalidOperationException) { failed = true; }
        await Assert.That(failed).IsTrue();
        await Assert.That(capture.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task CustomHostCannotSendIdentityToAnotherVirtualHost()
    {
        var capture = new Capture();
        using var client = new HttpClient(TermitusClientIdentity.WrapFeed(capture, () => Id));
        using var request = new HttpRequestMessage(HttpMethod.Get, Feed);
        request.Headers.Host = "other.invalid";
        var failed = false;
        try { using var response = await client.SendAsync(request); }
        catch (InvalidOperationException) { failed = true; }
        await Assert.That(failed).IsTrue();
        await Assert.That(capture.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task NoncanonicalFirstPartyFeed_CannotBecomeLegacyWithoutIdentity()
    {
        foreach (var url in new[] { "http://termitus.online/subscription/a", "https://user@termitus.online/subscription/a", "https://termitus.online:444/subscription/a" })
        {
            await Assert.That(TermitusClientIdentity.MustUseIdentity(url)).IsTrue();
            using var sockets = new SocketsHttpHandler();
            var failed = false;
            try { TermitusClientIdentity.Wrap(sockets, url); }
            catch (InvalidOperationException) { failed = true; }
            await Assert.That(failed).IsTrue();
        }
        await Assert.That(TermitusClientIdentity.MustUseIdentity(Feed + "&test=1")).IsFalse();
    }

    [Test]
    public async Task LocalTitleFragment_UsesSameIdentityAndNoRedirectPolicy()
    {
        var capture = new Capture();
        using var client = new HttpClient(TermitusClientIdentity.WrapFeed(capture, () => Id));
        using var response = await client.GetAsync(Feed + "#synthetic-local-title");
        await Assert.That(capture.Header).IsEqualTo(Id);
        await Assert.That(capture.Calls).IsEqualTo(1);
        using var sockets = new SocketsHttpHandler { AllowAutoRedirect = true };
        using var wrapped = TermitusClientIdentity.Wrap(sockets, Feed + "#synthetic-local-title");
        await Assert.That(sockets.AllowAutoRedirect).IsFalse();
    }

    [Test]
    public async Task LoginWire_IsOptionalForLegacy_AndUsesSameIdentity()
    {
        var old = JsonSerializer.Serialize(new TermitusLoginStartRequest("synthetic", "macos"));
        await Assert.That(old.Contains("client_install_id")).IsFalse();
        var current = JsonSerializer.Serialize(new TermitusLoginStartRequest("synthetic", "macos", ClientInstallId: Id));
        using var doc = JsonDocument.Parse(current);
        await Assert.That(doc.RootElement.GetProperty("client_install_id").GetString()).IsEqualTo(Id);
        await Assert.That(doc.RootElement.TryGetProperty("install_id", out _)).IsFalse();
    }

    [Test]
    public async Task PendingPreparation_IsReachedNotLogout_AndRetainsNoUpdate()
    {
        await Assert.That(TermitusClientIdentity.IsPreparing(Feed, HttpStatusCode.ServiceUnavailable)).IsTrue();
        await Assert.That(TermitusClientIdentity.IsPreparing(Feed + "/info", HttpStatusCode.NotFound)).IsFalse();
        var outcome = new TermitusAccountRefresh(false, true, true);
        await Assert.That(outcome.Updated).IsFalse();
        await Assert.That(outcome.Reached).IsTrue();
        await Assert.That(outcome.Preparing).IsTrue();
        await Assert.That(TermitusClientIdentity.IsConflict(Feed, HttpStatusCode.Conflict, "client_identity_conflict")).IsTrue();
        await Assert.That(TermitusClientIdentity.IsConflict(Feed, HttpStatusCode.NotFound, "client_identity_conflict")).IsFalse();
        await Assert.That(TermitusClientIdentity.IsConflict(Feed, HttpStatusCode.Conflict, "other")).IsFalse();
    }

    [Test]
    public async Task Capacity403_EmitsNoticeOnlyForExplicitFirstPartyReason()
    {
        var notices = 0;
        using var capacity = new HttpResponseMessage(HttpStatusCode.Forbidden);
        capacity.Headers.Add("X-TER-Device-Reason", "device_limit_reached");
        TermitusClientIdentity.ReportDeviceLimit(Feed, capacity, () => notices++);
        await Assert.That(notices).IsEqualTo(1);
        using var generic403 = new HttpResponseMessage(HttpStatusCode.Forbidden);
        TermitusClientIdentity.ReportDeviceLimit(Feed, generic403, () => notices++);
        TermitusClientIdentity.ReportDeviceLimit("https://other.invalid/subscription/a", capacity, () => notices++);
        TermitusClientIdentity.ReportDeviceLimit(Feed + "&test=1", capacity, () => notices++);
        await Assert.That(notices).IsEqualTo(1);
        await Assert.That(TermitusClientIdentity.IsDeviceLimit(Feed, HttpStatusCode.NotFound, "device_limit_reached")).IsFalse();
    }

    [Test]
    public async Task CapacityOutcome_DoesNotMarkAccountOfflineOrUpdated()
    {
        var result = new TermitusAccountRefresh(false, true, false, false, true);
        await Assert.That(result.DeviceLimit).IsTrue();
        await Assert.That(result.Reached).IsTrue();
        await Assert.That(result.Updated).IsFalse();
        await Assert.That(result.IdentityConflict).IsFalse();
    }
}
