using System.Net;
using System.Net.Http;
using System.Text.Json;
using ServiceLib.Services;
using ServiceLib.Models.Entities;
using SQLite;
using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

[NotInParallel("termitus-secret-store")]
public class TermitusEnrollmentTests
{
    private const string Feed = "https://termitus.online/subscription/synthetic-base?variant=mobile&advanced=1#family";
    private const string Device = "https://termitus.online/subscription/synthetic-device";
    private const string Pending = """{"code":"enrollment_pending","request_id":123,"expires_at":"2026-12-28T12:10:00+00:00"}""";
    private static HttpResponseMessage Reply(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };

    [Test]
    public async Task Pending202_IsTypedNotSubscriptionSuccess_UsesUTC()
    {
        var parsed = TermitusEnrollment.Parse(Feed, 202, Pending)!;
        await Assert.That(parsed.Kind).IsEqualTo(TermitusEnrollmentKind.Pending);
        await Assert.That(parsed.RequestId).IsEqualTo(123);
        await Assert.That(parsed.ExpiresAt).IsEqualTo(new DateTimeOffset(2026, 12, 28, 12, 10, 0, TimeSpan.Zero));
        var result = new TermitusAccountRefresh(false, true, Enrollment: parsed);
        await Assert.That(result.Updated).IsFalse();
        await Assert.That(result.Reached).IsTrue();
        await Assert.That(parsed.Terminal).IsFalse();
    }

    [Test]
    public async Task Invalid202_CannotFallThroughToProfileParser()
    {
        foreach (var body in new[] { "<html>", "{}", "[]", Pending.Replace("123", "\"123\""), Pending.Replace("123", "-1"), Pending.Replace("enrollment_pending", "other"), new string('x', 4097) })
            await Assert.That(TermitusEnrollment.Parse(Feed, 202, body)!.Kind).IsEqualTo(TermitusEnrollmentKind.Invalid);
        await Assert.That(TermitusEnrollment.Parse("https://other.invalid/subscription/test", 202, Pending)).IsNull();
        await Assert.That(TermitusEnrollment.Parse("https://termitus.online/subscription/test?test=1", 202, Pending)).IsNull();
        await Assert.That(TermitusEnrollment.Parse("https://termitus.online/subscription/test/info", 202, Pending)).IsNull();
    }

    [Test]
    public async Task TerminalAndCapacity_AreNotAuthenticationOrLogout()
    {
        await Assert.That(TermitusEnrollment.Parse(Feed, 410, """{"code":"enrollment_denied"}""")!.Terminal).IsTrue();
        await Assert.That(TermitusEnrollment.Parse(Feed, 410, """{"code":"enrollment_expired"}""")!.Terminal).IsTrue();
        await Assert.That(TermitusEnrollment.Parse(Feed, 429, """{"code":"enrollment_limit"}""")!.Kind).IsEqualTo(TermitusEnrollmentKind.Limit);
        await Assert.That(TermitusEnrollment.Parse(Feed, 403, """{"code":"enrollment_required"}""")!.Kind).IsEqualTo(TermitusEnrollmentKind.Required);
        await Assert.That(TermitusEnrollment.Parse(Feed, 403, """{"detail":"other"}""")).IsNull();
        await Assert.That(TermitusEnrollment.Parse(Feed, 401, Pending)).IsNull();
        await Assert.That(TermitusEnrollment.Parse(Feed, 503, null)!.Kind).IsEqualTo(TermitusEnrollmentKind.Preparing);
    }

    [Test]
    public async Task OperationCapture_IsNestedBoundedAndDoesNotLeakAcrossOperations()
    {
        using (var outer = TermitusEnrollment.BeginCapture(Feed))
        {
            using (var inner = TermitusEnrollment.BeginCapture(Feed))
            {
                using var response = Reply(HttpStatusCode.Accepted, Pending);
                try { await TermitusEnrollment.ThrowIfBlockedAsync(Feed, response); }
                catch (TermitusEnrollmentException ex)
                {
                    await Assert.That(ex.ToString().Contains("synthetic-base")).IsFalse();
                    await Assert.That(ex.ToString().Contains("expires_at")).IsFalse();
                }
                await Assert.That(inner.State!.RequestId).IsEqualTo(123);
            }
            await Assert.That(outer.State!.RequestId).IsEqualTo(123);
        }
        using var fresh = TermitusEnrollment.BeginCapture(Device);
        await Assert.That(fresh.State).IsNull();
        using var other = Reply(HttpStatusCode.Accepted, Pending);
        try { await TermitusEnrollment.ThrowIfBlockedAsync(Feed, other); } catch (TermitusEnrollmentException) { }
        await Assert.That(fresh.State).IsNull();
    }

    [Test]
    public async Task PendingAnd410_StopExistingAutomaticImportRetries_WithoutAnyProfileDBAccess()
    {
        foreach (var status in new[] { HttpStatusCode.Accepted, HttpStatusCode.Gone })
        {
            using var capture = TermitusEnrollment.BeginCapture(Feed);
            var calls = 0; var waits = 0;
            var rows = await TermitusTargetImport.RefreshTargetAsync("synthetic-target", [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)],
                _ => { waits++; return Task.CompletedTask; }, async () =>
                {
                    calls++;
                    using var response = Reply(status, status == HttpStatusCode.Accepted ? Pending : """{"code":"enrollment_expired"}""");
                    try { await TermitusEnrollment.ThrowIfBlockedAsync(Feed, response); } catch (TermitusEnrollmentException) { }
                    return false;
                });
            await Assert.That(calls).IsEqualTo(1);
            await Assert.That(waits).IsEqualTo(0);
            await Assert.That(rows.Count).IsEqualTo(0);
        }
    }

    [Test]
    public async Task Preparation503_KeepsOnlyExistingBoundedRetryBudget()
    {
        using var capture = TermitusEnrollment.BeginCapture(Feed);
        var calls = 0; var waits = 0;
        await TermitusTargetImport.RefreshTargetAsync("synthetic-target", [TimeSpan.Zero, TimeSpan.Zero],
            _ => { waits++; return Task.CompletedTask; }, async () =>
            {
                calls++;
                using var response = Reply(HttpStatusCode.ServiceUnavailable, "");
                try { await TermitusEnrollment.ThrowIfBlockedAsync(Feed, response); } catch (TermitusEnrollmentException) { }
                return false;
            });
        await Assert.That(calls).IsEqualTo(3);
        await Assert.That(waits).IsEqualTo(2);
    }

    private const string Requests = """{"strict_admission":true,"requests":[{"id":123,"state":"pending","expires_at":"2026-12-28T12:10:00+00:00","device_name":"Семейный ПК","suggested_cost":0,"can_approve":true}]}""";

    [Test]
    public async Task ManagerRequests_RequireStrictBooleansKnownStatesAndBoundedCosts()
    {
        var parsed = TermitusAccountApi.ParseEnrollmentRequests(Requests)!;
        await Assert.That(parsed.StrictAdmission).IsTrue();
        await Assert.That(parsed.Requests[0].CanApprove).IsTrue();
        await Assert.That(parsed.Requests[0].SuggestedCost).IsEqualTo(0);
        await Assert.That(TermitusAccountApi.ParseEnrollmentRequests(Requests.Replace("\"suggested_cost\":0", "\"suggested_cost\":50"))!.Requests[0].SuggestedCost).IsEqualTo(50);
        foreach (var bad in new[] { Requests.Replace("\"strict_admission\":true", "\"strict_admission\":\"true\""), Requests.Replace("\"can_approve\":true", "\"can_approve\":1"), Requests.Replace("\"suggested_cost\":0", "\"suggested_cost\":51"), Requests.Replace("\"suggested_cost\":0", "\"suggested_cost\":\"0\""), Requests.Replace("pending", "unknown"), Requests.Replace("123", "-1") })
            await Assert.That(TermitusAccountApi.ParseEnrollmentRequests(bad)).IsNull();
        await Assert.That(TermitusAccountApi.ParseEnrollmentRequests(Requests.Replace("\"strict_admission\":true", "\"strict_admission\":false"))!.Requests[0].CanApprove).IsFalse();
        await Assert.That(TermitusAccountApi.ParseStrictAdmission("{}")).IsNull();
    }

    [Test]
    public async Task Decisions_NeedMatchingIDsAndTrueAcknowledgement_NotJustHTTP200()
    {
        await Assert.That(TermitusAccountApi.EnrollmentDecisionConfirmed("""{"approved":true,"request_id":123,"device_id":456}""", 123, true)).IsTrue();
        foreach (var json in new[] { "{}", """{"approved":"true","request_id":123,"device_id":456}""", """{"approved":true,"request_id":124,"device_id":456}""", """{"approved":true,"request_id":123}""" })
            await Assert.That(TermitusAccountApi.EnrollmentDecisionConfirmed(json, 123, true)).IsFalse();
        await Assert.That(TermitusAccountApi.EnrollmentDecisionConfirmed("""{"denied":true,"request_id":123}""", 123, false)).IsTrue();
        var sub = new SubItem { Id = "synthetic", Url = Device };
        await Assert.That((await TermitusAccountApi.ApproveEnrollmentAsync(sub, 123, 51, "synthetic", null, default)).Kind).IsEqualTo(TermitusAcctKind.Error);
    }

    [Test]
    public async Task ExplicitPrimaryProof_RequiresThisActiveManager_NotGuestBaseOrForeign()
    {
        const string manager = """{"devices":[{"id":7,"name":"synthetic","platform":"windows","is_this_device":true,"can_manage":true,"is_active":true}]}""";
        await Assert.That(TermitusAccountApi.ExistingManagerProof(Device, manager)).IsEqualTo("synthetic-device");
        await Assert.That(TermitusAccountApi.ExistingManagerProof(Device, manager.Replace("\"can_manage\":true", "\"can_manage\":false"))).IsNull();
        await Assert.That(TermitusAccountApi.ExistingManagerProof(Device, manager.Replace("\"is_active\":true", "\"is_active\":false"))).IsNull();
        await Assert.That(TermitusAccountApi.ExistingManagerProof(Feed, manager.Replace("\"is_this_device\":true", "\"is_this_device\":false"))).IsNull();
        await Assert.That(TermitusAccountApi.ExistingManagerProof("https://other.invalid/subscription/synthetic-device", manager)).IsNull();
        await Assert.That(TermitusAccountApi.ExistingManagerProof(Device + "?test=1", manager)).IsNull();
        var legacy = JsonSerializer.Serialize(new TermitusLoginStartRequest("synthetic", "windows"));
        await Assert.That(legacy.Contains("existing_manager_token")).IsFalse();
        using var explicitBody = JsonDocument.Parse(JsonSerializer.Serialize(new TermitusLoginStartRequest("synthetic", "windows", ClientInstallId: new string('a', 64), ExistingManagerToken: "synthetic-device")));
        await Assert.That(explicitBody.RootElement.GetProperty("existing_manager_token").GetString()).IsEqualTo("synthetic-device");
        await Assert.That(JsonSerializer.Deserialize<TermitusLoginStartResponse>("""{"code":"old-server"}""")!.ExistingManagerProof).IsNull();
    }

    [Test]
    public async Task Handoff_AcceptsOnly200CanonicalDeviceHeader_AndRetainsManualOptions()
    {
        using var ok = Reply(HttpStatusCode.OK, "synthetic-profile");
        ok.Headers.Add(TermitusDeviceFeedHandoff.HeaderName, Device);
        var h = TermitusDeviceFeedHandoff.FromResponse(Feed, ok)!;
        await Assert.That(h.TargetUrl).IsEqualTo(Device + "?variant=mobile&advanced=1#family");
        foreach (var status in new[] { HttpStatusCode.Accepted, HttpStatusCode.ServiceUnavailable, HttpStatusCode.Redirect })
        {
            using var reply = Reply(status, ""); reply.Headers.Add(TermitusDeviceFeedHandoff.HeaderName, Device);
            await Assert.That(TermitusDeviceFeedHandoff.FromResponse(Feed, reply)).IsNull();
        }
        await Assert.That(TermitusDeviceFeedHandoff.FromResponse("https://other.invalid/subscription/base", ok)).IsNull();
        foreach (var bad in new[] { "http://termitus.online/subscription/device", "https://other.invalid/subscription/device", Device + "?test=1", Device + "/info", Device + "#title", "https://termitus.online:444/subscription/device" })
        {
            using var response = Reply(HttpStatusCode.OK, ""); response.Headers.Add(TermitusDeviceFeedHandoff.HeaderName, bad);
            var refused = false;
            try { TermitusDeviceFeedHandoff.FromResponse(Feed, response); } catch (TermitusEnrollmentException) { refused = true; }
            await Assert.That(refused).IsTrue();
        }
    }

    private static async Task<(SQLiteAsyncConnection Db, string Dir)> Database()
    {
        SQLitePCL.Batteries_V2.Init();
        var dir = Path.Combine(Path.GetTempPath(), "ter-handoff-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        var db = new SQLiteAsyncConnection(Path.Combine(dir, "synthetic.db"));
        await db.CreateTableAsync<SubItem>(); await db.CreateTableAsync<ProfileItem>();
        await db.InsertAsync(new SubItem { Id = "target", Url = Feed });
        await db.InsertAsync(new ProfileItem { IndexId = "old", Subid = "target", IsSub = true });
        await db.InsertAsync(new ProfileItem { IndexId = "manual", Subid = "target", IsSub = false });
        await db.InsertAsync(new ProfileItem { IndexId = "foreign", Subid = "other", IsSub = true });
        await db.InsertAsync(new ProfileItem { IndexId = "new", Subid = "staged", IsSub = true });
        return (db, dir);
    }

    [Test]
    public async Task RealSQLite_HandoffCommitsProfilesAndURLTogether_PreservesManualAndForeign()
    {
        var (db, dir) = await Database();
        try
        {
            await TermitusSubscriptionHandoff.CommitAsync(db, "target", Feed, Device, "staged");
            await Assert.That((await db.FindAsync<SubItem>("target")).Url).IsEqualTo(Device);
            await Assert.That(await db.FindAsync<ProfileItem>("old")).IsNull();
            await Assert.That((await db.FindAsync<ProfileItem>("new")).Subid).IsEqualTo("target");
            await Assert.That((await db.FindAsync<ProfileItem>("manual")).Subid).IsEqualTo("target");
            await Assert.That((await db.FindAsync<ProfileItem>("foreign")).Subid).IsEqualTo("other");
        }
        finally { await db.CloseAsync(); Directory.Delete(dir, true); }
    }

    [Test]
    public async Task RealSQLite_MetadataFailureRollsBackBothProfilesAndURL()
    {
        var (db, dir) = await Database();
        try
        {
            await db.ExecuteAsync("CREATE TRIGGER refuse_handoff BEFORE UPDATE OF Url ON SubItem BEGIN SELECT RAISE(FAIL, 'synthetic'); END");
            var failed = false;
            try { await TermitusSubscriptionHandoff.CommitAsync(db, "target", Feed, Device, "staged"); } catch (SQLiteException) { failed = true; }
            await Assert.That(failed).IsTrue();
            await Assert.That((await db.FindAsync<SubItem>("target")).Url).IsEqualTo(Feed);
            await Assert.That((await db.FindAsync<ProfileItem>("old")).Subid).IsEqualTo("target");
            await Assert.That((await db.FindAsync<ProfileItem>("new")).Subid).IsEqualTo("staged");
            await Assert.That((await db.FindAsync<ProfileItem>("manual")).Subid).IsEqualTo("target");
            await Assert.That((await db.FindAsync<ProfileItem>("foreign")).Subid).IsEqualTo("other");
        }
        finally { await db.CloseAsync(); Directory.Delete(dir, true); }
    }

    [Test]
    public async Task RealSQLite_ChangedOwnerURLCannotRebindOrDeleteAnotherSubscription()
    {
        var (db, dir) = await Database();
        try
        {
            var failed = false;
            try { await TermitusSubscriptionHandoff.CommitAsync(db, "target", Device, Device + "2", "staged"); } catch (InvalidOperationException) { failed = true; }
            await Assert.That(failed).IsTrue();
            await Assert.That((await db.FindAsync<SubItem>("target")).Url).IsEqualTo(Feed);
            await Assert.That((await db.FindAsync<ProfileItem>("old")).Subid).IsEqualTo("target");
            await Assert.That((await db.FindAsync<ProfileItem>("new")).Subid).IsEqualTo("staged");
        }
        finally { await db.CloseAsync(); Directory.Delete(dir, true); }
    }

    [Test]
    public async Task Held200Response_UsesOriginalActorEpoch_RejectsRatherThanLegacyFallback()
    {
        var epoch = 1;
        var originalEpoch = epoch;
        using var capture = TermitusEnrollment.BeginCapture(Feed, "target", () => epoch == originalEpoch);
        var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task ReadOriginalRequest()
        {
            using var response = await gate.Task;
            await TermitusEnrollment.ThrowIfBlockedAsync(Feed, response);
        }
        var read = ReadOriginalRequest();
        epoch++;
        var reply = Reply(HttpStatusCode.OK, "synthetic-profile");
        reply.Headers.Add(TermitusDeviceFeedHandoff.HeaderName, Device);
        gate.SetResult(reply);
        await read;
        await Assert.That(capture.Handoff).IsNotNull();
        await Assert.That(capture.Handoff!.CanCommit!()).IsFalse();
        var refused = false;
        try { TermitusEnrollment.ValidateHandoffTarget("target", Feed); } catch (InvalidOperationException) { refused = true; }
        await Assert.That(refused).IsTrue();
        var (db, dir) = await Database();
        try
        {
            refused = false;
            try { await TermitusSubscriptionHandoff.CommitAsync(db, "target", Feed, Device, "staged", capture.Handoff.CanCommit); }
            catch (InvalidOperationException) { refused = true; }
            await Assert.That(refused).IsTrue();
            await Assert.That((await db.FindAsync<SubItem>("target")).Url).IsEqualTo(Feed);
            await Assert.That((await db.FindAsync<ProfileItem>("old")).Subid).IsEqualTo("target");
            await Assert.That((await db.FindAsync<ProfileItem>("new")).Subid).IsEqualTo("staged");
        }
        finally { await db.CloseAsync(); Directory.Delete(dir, true); }
    }

    [Test]
    public async Task SameURLDifferentSubIdAndEditedSource_AreRefusedNotLegacyImports()
    {
        using var capture = TermitusEnrollment.BeginCapture(Feed, "target");
        using var response = Reply(HttpStatusCode.OK, "synthetic-profile");
        response.Headers.Add(TermitusDeviceFeedHandoff.HeaderName, Device);
        await TermitusEnrollment.ThrowIfBlockedAsync(Feed, response);
        foreach (var target in new[] { ("other", Feed), ("target", Device) })
        {
            var refused = false;
            try { TermitusEnrollment.ValidateHandoffTarget(target.Item1, target.Item2); } catch (InvalidOperationException) { refused = true; }
            await Assert.That(refused).IsTrue();
        }
    }

    [Test]
    public async Task RealSQLite_EpochChangedDuringTransactionRollsBackRowsAndSecretReference()
    {
        var (db, dir) = await Database();
        try
        {
            var checks = 0;
            var failed = false;
            try { await TermitusSubscriptionHandoff.CommitAsync(db, "target", Feed, Device, "staged", () => ++checks == 1); }
            catch (InvalidOperationException) { failed = true; }
            await Assert.That(failed).IsTrue();
            await Assert.That(checks).IsEqualTo(2);
            await Assert.That((await db.FindAsync<SubItem>("target")).Url).IsEqualTo(Feed);
            await Assert.That((await db.FindAsync<ProfileItem>("old")).Subid).IsEqualTo("target");
            await Assert.That((await db.FindAsync<ProfileItem>("new")).Subid).IsEqualTo("staged");
        }
        finally { await db.CloseAsync(); Directory.Delete(dir, true); }
    }

    [Test]
    public async Task PrimaryConfirmation_DoesNotAcceptAnotherBearerOrTestOrForeignURL()
    {
        await Assert.That(TermitusAccountApi.SameManagerBearer(Device + "?variant=mobile#title", Device)).IsTrue();
        foreach (var wrong in new[] { Device + "-other", Device + "?test=1", "https://other.invalid/subscription/synthetic-device", "http://termitus.online/subscription/synthetic-device" })
            await Assert.That(TermitusAccountApi.SameManagerBearer(Device, wrong)).IsFalse();
    }
}
