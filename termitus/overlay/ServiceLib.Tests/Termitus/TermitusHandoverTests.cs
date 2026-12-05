using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

// AppManager.Config is a process-wide singleton also mutated by upstream
// core-config suites with another parallel group; serialize against all suites.
[NotInParallel]
public class TermitusHandoverTests
{
    [Test]
    public async Task StagedEmptyFeedCannotOverwriteSelectedTrialAccountCache()
    {
        var config = ServiceLib.Tests.CoreConfig.CoreConfigTestFactory.CreateConfig();
        ServiceLib.Tests.CoreConfig.CoreConfigTestFactory.BindAppManagerConfig(config);
        SQLiteHelper.Instance.CreateTable<ProfileItem>();
        SQLiteHelper.Instance.CreateTable<SubItem>();
        var suffix = Guid.NewGuid().ToString("N");
        var guest = new SubItem { Id = "guest-" + suffix, Url = "https://termitus.online/subscription/guest-fixture", Enabled = true, Sort = 1 };
        var target = new SubItem { Id = "target-" + suffix, Url = "https://termitus.online/subscription/target-fixture", Enabled = true, Sort = 2 };
        var selected = new ProfileItem { IndexId = "profile-" + suffix, Subid = guest.Id,
            ConfigType = EConfigType.VLESS, Address = "203.0.113.5", Port = 443, Password = "synthetic" };
        await SQLiteHelper.Instance.InsertAsync(guest);
        await SQLiteHelper.Instance.InsertAsync(target);
        await SQLiteHelper.Instance.InsertAsync(selected);
        config.IndexId = selected.IndexId;
        await TermitusAccount.ClearCacheAsync();
        try
        {
            using var originalResponse = new HttpResponseMessage(HttpStatusCode.OK);
            originalResponse.Headers.TryAddWithoutValidation(TermitusAccount.HeaderUserInfo, "expire=1893456000");
            originalResponse.Headers.TryAddWithoutValidation(TermitusAccount.HeaderProfileTitle, "web_trial");
            await TermitusAccount.OnDownloadedAsync(guest.Url, originalResponse);
            var before = TermitusAccount.LoadCache();
            await Assert.That(before?.SubId).IsEqualTo(guest.Id);
            using var emptyTargetResponse = new HttpResponseMessage(HttpStatusCode.OK);
            await TermitusAccount.OnDownloadedAsync(target.Url, emptyTargetResponse);
            var after = TermitusAccount.LoadCache();
            await Assert.That(after?.SubId).IsEqualTo(guest.Id);
            await Assert.That(after?.UserInfo?.Expire).IsEqualTo(1893456000L);
            await Assert.That(after?.ProfileTitle).IsEqualTo("web_trial");
            await Assert.That(config.IndexId).IsEqualTo(selected.IndexId);
            await Assert.That((await TermitusAccount.CurrentSubscriptionAsync(config))?.Id).IsEqualTo(guest.Id);
            // After actual selection changes, ordinary headers can populate the new account.
            selected.Subid = target.Id;
            await SQLiteHelper.Instance.UpdateAsync(selected);
            await TermitusAccount.OnDownloadedAsync(target.Url, emptyTargetResponse);
            await Assert.That(TermitusAccount.LoadCache()?.SubId).IsEqualTo(target.Id);
        }
        finally
        {
            await TermitusAccount.ClearCacheAsync();
            await SQLiteHelper.Instance.DeleteAsync(selected);
            await SQLiteHelper.Instance.DeleteAsync(guest);
            await SQLiteHelper.Instance.DeleteAsync(target);
        }
    }

    [Test]
    public async Task AcknowledgementRequiresExactTerminalContract()
    {
        // Captured from backend TestClient responses by the server agent (260601e), not an invented wire shape.
        using var wire = JsonDocument.Parse("""
{
  "ack_completed": {
    "status": "ok",
    "trial_handover": {
      "state": "completed",
      "deadline": "2026-12-05T02:48:33.187259Z",
      "guest_expires_at": "2026-12-07T01:43:33.177216Z"
    }
  },
  "ack_aborted": {
    "status": "expired",
    "trial_handover": {
      "state": "aborted",
      "deadline": "2026-12-05T02:43:32.221798Z",
      "guest_expires_at": "2026-12-07T01:43:33.177216Z"
    }
  },
  "ack_pending": {
    "status": "pending",
    "reason": "replacement_not_ready"
  },
  "ack_unknown": {
    "status": "unknown"
  }
}
""");
        await Assert.That(TermitusLogin.InterpretAcknowledgement(200, wire.RootElement.GetProperty("ack_completed").GetRawText()))
            .IsEqualTo(TermitusHandoverAck.Completed);
        await Assert.That(TermitusLogin.InterpretAcknowledgement(410, wire.RootElement.GetProperty("ack_aborted").GetRawText()))
            .IsEqualTo(TermitusHandoverAck.Aborted);
        await Assert.That(TermitusLogin.InterpretAcknowledgement(409, wire.RootElement.GetProperty("ack_pending").GetRawText()))
            .IsEqualTo(TermitusHandoverAck.Retry);
        await Assert.That(TermitusLogin.InterpretAcknowledgement(404, wire.RootElement.GetProperty("ack_unknown").GetRawText()))
            .IsEqualTo(TermitusHandoverAck.Retry);
        foreach (var status in new int?[] { null, 404, 409, 500 })
            await Assert.That(TermitusLogin.InterpretAcknowledgement(status, "{\"status\":\"ok\",\"trial_handover\":{\"state\":\"completed\",\"deadline\":\"2030-01-02T03:04:05Z\",\"guest_expires_at\":\"2030-01-04T03:04:05Z\"}}"))
                .IsEqualTo(TermitusHandoverAck.Retry);
        foreach (var body in new[] { "{}", "null", "<html>", "{\"status\":3,\"state\":\"completed\"}" })
            await Assert.That(TermitusLogin.InterpretAcknowledgement(200, body)).IsEqualTo(TermitusHandoverAck.Retry);
    }

    [Test]
    public async Task FailedShortFeedNeverEchoesCredentialsThroughCallback()
    {
        var config = ServiceLib.Tests.CoreConfig.CoreConfigTestFactory.CreateConfig();
        ServiceLib.Tests.CoreConfig.CoreConfigTestFactory.BindAppManagerConfig(config);
        SQLiteHelper.Instance.CreateTable<ProfileItem>();
        SQLiteHelper.Instance.CreateTable<SubItem>();
        var messages = new List<string>();
        Func<bool, string, Task> callback = (_, text) => { messages.Add(text); return Task.CompletedTask; };
        var method = typeof(SubscriptionHandler).GetMethod("ProcessDownloadResult", BindingFlags.NonPublic | BindingFlags.Static)!;
        var secret = "https://termitus.online/subscription/synthetic-secret-fixture";
        var success = await (Task<bool>)method.Invoke(null, [config, "redaction-fixture", secret, "subscription->", callback])!;
        await Assert.That(success).IsFalse();
        await Assert.That(messages.Any(text => text.Contains(secret) || text.Contains("synthetic-secret-fixture"))).IsFalse();
        await Assert.That(messages.Count > 0).IsTrue();
    }

    [Test]
    public async Task OldProfilesCannotMakeFailedTargetImportSucceed()
    {
        var config = ServiceLib.Tests.CoreConfig.CoreConfigTestFactory.CreateConfig();
        ServiceLib.Tests.CoreConfig.CoreConfigTestFactory.BindAppManagerConfig(config);
        SQLiteHelper.Instance.CreateTable<ProfileItem>();
        var old = new ProfileItem { IndexId = Guid.NewGuid().ToString("N"), Subid = "old-fixture",
            ConfigType = EConfigType.VLESS, Address = "203.0.113.5", Port = 443, Password = "synthetic" };
        await SQLiteHelper.Instance.InsertAsync(old);
        config.IndexId = old.IndexId;
        try
        {
            var attempts = 0;
            var result = await TermitusTargetImport.RefreshTargetAsync("empty-target", [TimeSpan.Zero],
                _ => Task.CompletedTask, () => { attempts++; return Task.FromResult(true); });
            await Assert.That(result.Count).IsEqualTo(0);
            await Assert.That(attempts).IsEqualTo(2);
            await Assert.That(config.IndexId).IsEqualTo(old.IndexId);
            await Assert.That(await AppManager.Instance.GetProfileItem(old.IndexId)).IsNotNull();
        }
        finally { await SQLiteHelper.Instance.DeleteAsync(old); }
    }

    [Test]
    public async Task RetryReturnsOnlyParsedTargetAndCancellationPreservesOriginalSelection()
    {
        var config = ServiceLib.Tests.CoreConfig.CoreConfigTestFactory.CreateConfig();
        ServiceLib.Tests.CoreConfig.CoreConfigTestFactory.BindAppManagerConfig(config);
        SQLiteHelper.Instance.CreateTable<ProfileItem>();
        var sub = "target-" + Guid.NewGuid().ToString("N");
        var original = "retained-selection";
        config.IndexId = original;
        var attempts = 0;
        try
        {
            var result = await TermitusTargetImport.RefreshTargetAsync(sub, [TimeSpan.Zero], _ => Task.CompletedTask, async () =>
            {
                if (++attempts == 1) return false;
                return await ConfigHandler.AddBatchServers(config,
                    "vless://11111111-1111-4111-8111-111111111111@203.0.113.8:443?security=tls&type=ws#Fixture", sub, true) > 0;
            });
            await Assert.That(result.Count).IsEqualTo(1);
            await Assert.That(result[0].Subid).IsEqualTo(sub);
            config.IndexId = original;
            try
            {
                await TermitusTargetImport.RefreshTargetAsync(sub, [TimeSpan.Zero],
                    _ => Task.FromCanceled(new CancellationToken(true)), () => Task.FromResult(false));
                throw new Exception("Expected cancellation");
            }
            catch (OperationCanceledException) { }
            await Assert.That(config.IndexId).IsEqualTo(original);
        }
        finally
        {
            foreach (var item in await AppManager.Instance.ProfileItems(sub)) await SQLiteHelper.Instance.DeleteAsync(item);
        }
    }

    [Test]
    public async Task CapabilityAndHandoverPollFieldsSurviveParsingWithoutSecretDiagnostics()
    {
        var response = JsonSerializer.Deserialize<TermitusLoginStartResponse>(
            "{\"code\":\"fixture-code\",\"bot_url\":\"https://t.me/termitus_bot?start=fixture\",\"poll_recovery\":true,\"trial_handover\":true}");
        var session = TermitusLogin.ToProtectedSession(response, DateTimeOffset.UtcNow, new string('a', 64));
        await Assert.That(session?.TrialHandover == true).IsTrue();
        await Assert.That(session!.ToString().Contains(new string('a', 64))).IsFalse();
        var result = TermitusLogin.InterpretPoll(200,
            "{\"status\":\"ok\",\"subscription_url\":\"https://termitus.online/subscription/synthetic\",\"trial_handover\":{\"state\":\"pending\",\"deadline\":\"2026-12-05T12:00:00Z\",\"guest_expires_at\":\"2026-12-05T12:00:00Z\"}}");
        await Assert.That(result.TrialHandover?.State).IsEqualTo("pending");
    }

    [Test]
    public async Task PendingProofAndApprovedUrlSurviveRestartStorageWithPrivatePermissions()
    {
        // Test runner uses its isolated config directory; never touch a native user's pending login.
        var previous = TermitusHandoverStore.Load();
        if (previous != null) throw new InvalidOperationException("Fixture directory contains pending login");
        var pending = new TermitusPendingHandover("fixture-code", "https://t.me/termitus_bot?start=fixture",
            DateTimeOffset.UtcNow.AddMinutes(5), TimeSpan.FromSeconds(3), new string('b', 64), "old-fixture", "old-profile",
            "https://termitus.online/subscription/synthetic");
        try
        {
            TermitusHandoverStore.Save(pending);
            var restored = TermitusHandoverStore.Load();
            await Assert.That(restored?.Verifier).IsEqualTo(pending.Verifier);
            await Assert.That(restored?.SubscriptionUrl).IsEqualTo(pending.SubscriptionUrl);
            await Assert.That(restored!.ToString().Contains(pending.Verifier)).IsFalse();
            if (!OperatingSystem.IsWindows())
                await Assert.That(File.GetUnixFileMode(Utils.GetConfigPath("ter-pending-handover.txt")))
                    .IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally { TermitusHandoverStore.Clear(); }
    }
}
