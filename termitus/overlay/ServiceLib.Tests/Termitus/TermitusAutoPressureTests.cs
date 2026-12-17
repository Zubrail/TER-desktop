using ServiceLib.Services;
using ServiceLib.Models.Entities;
using ServiceLib.Enums;
using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

public class TermitusAutoPressureTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-08T00:00:00Z");
    private static readonly string Key = new('a', 64);
    private static string Document(string hints, DateTimeOffset? generated = null, DateTimeOffset? expires = null)
        => System.Text.Json.JsonSerializer.Serialize(new { schema = 1, generated_at = generated ?? Now,
            expires_at = expires ?? Now.AddMinutes(6), hints = System.Text.Json.JsonSerializer.Deserialize<object>(hints) });
    private static string Hint(string key, string pressure = "elevated", int penalty = 50, DateTimeOffset? observed = null)
        => System.Text.Json.JsonSerializer.Serialize(new { profile_key = key, pressure, penalty_ms = penalty, observed_at = observed ?? Now });
    private static ProfileItem Profile(string password = "synthetic-only", string address = "BÜCHER.example")
    {
        var profile = new ProfileItem { ConfigType = EConfigType.VLESS, Address = address, Port = 443, Network = "xhttp",
            StreamSecurity = "tls", Sni = "BÜCHER.example", Password = password, Remarks = "untrusted label" };
        profile.SetTransportExtra(new TransportExtraItem { Host = "cdn.example", Path = "/p?q=1", XhttpMode = "auto" });
        return profile;
    }

    [Test]
    public async Task FingerprintMatchesCrossLanguageVectorAndExcludesCredentialLabel()
    {
        var a = Profile();
        var b = Profile("different-credential", "xn--bcher-kva.example"); b.Remarks = "different label";
        await Assert.That(TermitusAutoPressure.ProfileKey(a)).IsEqualTo("2cb906a391ebee0c1dbaee7364932774d013a9b2f6973d56c9decb2b96d08401");
        await Assert.That(TermitusAutoPressure.ProfileKey(a)).IsEqualTo(TermitusAutoPressure.ProfileKey(b));
        b.SetTransportExtra(b.GetTransportExtra() with { Path = "/changed" });
        await Assert.That(TermitusAutoPressure.ProfileKey(a) == TermitusAutoPressure.ProfileKey(b)).IsFalse();
        a.ConfigType = EConfigType.Hysteria2;
        await Assert.That(TermitusAutoPressure.ProfileKey(a)).IsNull();
    }

    [Test]
    public async Task HintUrlPreservesFeedScopeWithoutFragment()
    {
        await Assert.That(TermitusAutoPressure.HintUrl("https://example.test/subscription/synthetic?test=1&variant=xhttp-tls#label"))
            .IsEqualTo("https://example.test/subscription/synthetic/auto-hints?test=1&variant=xhttp-tls");
        await Assert.That(TermitusAutoPressure.HintUrl("http://example.test/subscription/synthetic")).IsNull();
        await Assert.That(TermitusAutoPressure.HintUrl("https://u:p@example.test/subscription/synthetic")).IsNull();
    }

    [Test]
    public async Task ParserAcceptsExactFreshContractAndRejectsBadStaleAndDuplicateData()
    {
        await Assert.That(TermitusAutoPressure.Parse(Document("[" + Hint(Key) + "]"), Now)[Key]).IsEqualTo(50);
        string[] invalid = ["{}", "bad-json", Document("[" + Hint(Key) + "]", expires: Now),
            Document("[" + Hint(Key) + "]", generated: Now.AddMilliseconds(5001)),
            Document("[" + Hint(Key) + "]", expires: Now.AddMinutes(7)),
            Document("[" + Hint(Key, observed: Now.AddMinutes(-7)) + "]"),
            Document("[" + Hint(Key, penalty: 500) + "]"),
            Document("[" + Hint(Key, pressure: "unknown") + "]"),
            Document("[" + Hint(Key) + "," + Hint(Key, "normal", 0) + "]")];
        foreach (var json in invalid) await Assert.That(TermitusAutoPressure.Parse(json, Now).Count).IsEqualTo(0);
    }

    [Test]
    public async Task PressureChangesOnlyComparableAutoAndPreservesManualProtocolRussia()
    {
        var locations = TermitusLocations.Group(new[] { ("fast", (string?)"France"), ("other", (string?)"Netherlands"),
            ("far", (string?)"Latvia"), ("ru", (string?)"Россия") });
        var delays = new Dictionary<string, int> { ["fast"] = 100, ["other"] = 120, ["far"] = 180, ["ru"] = 1 };
        var penalties = new Dictionary<string, int> { ["fast"] = 50, ["other"] = 0 };
        await Assert.That(TermitusLocations.Pick("", locations, delays, null, penalties)).IsEqualTo("other");
        await Assert.That(TermitusLocations.Pick("France", locations, delays, null, penalties)).IsEqualTo("fast");
        await Assert.That(TermitusLocations.Pick("", locations, delays, id => id == "fast", penalties)).IsEqualTo("fast");
        await Assert.That(TermitusLocations.Pick("", locations, delays, id => id == "absent", penalties)).IsEqualTo("other");
        await Assert.That(TermitusLocations.Pick("", locations, delays, null, null)).IsEqualTo("fast");
        delays["other"] = -1;
        await Assert.That(TermitusLocations.Pick("", locations, delays, null, penalties)).IsEqualTo("fast");
        await Assert.That(TermitusLocations.Pick("Россия", locations, delays, null, penalties)).IsEqualTo("ru");
    }

    [Test]
    public async Task FetchBindsGroupAndIgnoresCollidingProfilesAndLateResponses()
    {
        var profiles = new[] { new TermitusAutoPressure.Profile("a", "one", Key), new TermitusAutoPressure.Profile("b", "two", Key) };
        var feeds = new[] { new TermitusAutoPressure.Feed("one", "https://example.test/subscription/synthetic") };
        var result = await TermitusAutoPressure.FetchAsync(profiles, feeds, () => true,
            (_, _) => Task.FromResult<string?>(Document("[" + Hint(Key) + "]")), Now);
        await Assert.That(result.Count).IsEqualTo(1); await Assert.That(result["a"]).IsEqualTo(50);
        var collision = await TermitusAutoPressure.FetchAsync([profiles[0], profiles[0] with { IndexId = "duplicate" }], feeds,
            () => true, (_, _) => Task.FromResult<string?>(Document("[" + Hint(Key) + "]")), Now);
        await Assert.That(collision.Count).IsEqualTo(0);
        var current = true;
        var late = await TermitusAutoPressure.FetchAsync(profiles, feeds, () => current, (_, _) => {
            current = false; return Task.FromResult<string?>(Document("[" + Hint(Key) + "]")); }, Now);
        await Assert.That(late.Count).IsEqualTo(0);
    }

    [Test]
    public async Task OptionalFailureDoesNotRemoveRttCandidates()
    {
        var profiles = new[] { new TermitusAutoPressure.Profile("a", "one", Key) };
        var feeds = new[] { new TermitusAutoPressure.Feed("one", "https://example.test/subscription/synthetic") };
        var result = await TermitusAutoPressure.FetchAsync(profiles, feeds, () => true,
            (_, _) => throw new HttpRequestException("synthetic offline"), Now);
        await Assert.That(result.Count).IsEqualTo(0);
        var locations = TermitusLocations.Group(new[] { ("a", (string?)"France") });
        await Assert.That(TermitusLocations.Pick("", locations, new Dictionary<string,int> { ["a"] = 10 }, null, result)).IsEqualTo("a");
    }
    [Test]
    public async Task FingerprintAgreesWithBackendSyntheticVector()
    {
        var profile = Profile(address: "Entry.EXAMPLE"); profile.Sni = "site.example";
        profile.SetTransportExtra(new TransportExtraItem { Path = "/a", XhttpMode = "AUTO" });
        await Assert.That(TermitusAutoPressure.ProfileKey(profile))
            .IsEqualTo("6e8e840206d1c700538d6cb24fbef77c4dcf514a134fadd1a901b41922ff0c52");
    }

    [Test]
    public async Task ActualViewModelLiveOrManualNeverReachesOptionalFetch()
    {
        var type = typeof(ServiceLib.ViewModels.TermitusHomeViewModel);
        var vm = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var method = type.GetMethod("ApplyIdleAutoPressureAsync", flags)!;
        type.GetField("_choice", flags)!.SetValue(vm, "manual");
        await Assert.That(await (Task<TermitusAutoPressure.Selection?>)method.Invoke(vm, null)!).IsNull();
        type.GetField("_choice", flags)!.SetValue(vm, TermitusLocations.AutoKey);
        type.GetField("_connected", flags)!.SetValue(vm, true);
        await Assert.That(await (Task<TermitusAutoPressure.Selection?>)method.Invoke(vm, null)!).IsNull();
        // No _config/_main/global account exists: early boundary is the actual production method.
    }

    [Test]
    public async Task WholeOptionalBatchHasOneTwoSecondBudget()
    {
        var profiles = new[] { new TermitusAutoPressure.Profile("a", "one", Key), new TermitusAutoPressure.Profile("b", "two", Key) };
        var feeds = new[] { new TermitusAutoPressure.Feed("one", "https://example.test/subscription/synthetic1"),
            new TermitusAutoPressure.Feed("two", "https://example.test/subscription/synthetic2") };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await TermitusAutoPressure.FetchAsync(profiles, feeds, () => true, async (_, ct) => {
            await Task.Delay(TimeSpan.FromSeconds(30), ct); return null; });
        await Assert.That(result.Count).IsEqualTo(0);
        await Assert.That(watch.Elapsed < TimeSpan.FromSeconds(4)).IsTrue();
    }

    [Test]
    public async Task UnknownNeverBecomesFreeAndElevatedNeedsConfirmedNormalImprovement()
    {
        var locations = TermitusLocations.Group(new[] { ("base", (string?)"France"), ("unknown", (string?)"Netherlands"),
            ("normal", (string?)"Latvia") });
        var delays = new Dictionary<string,int> { ["base"] = 100, ["unknown"] = 101, ["normal"] = 120 };
        string? Pick(Dictionary<string,int> p) => TermitusLocations.Pick("", locations, delays, null, p);
        await Assert.That(Pick(new() { ["base"] = 50 })).IsEqualTo("base");
        await Assert.That(Pick(new() { ["normal"] = 0 })).IsEqualTo("base");
        await Assert.That(Pick(new() { ["base"] = 50, ["normal"] = 50 })).IsEqualTo("base");
        await Assert.That(Pick(new() { ["base"] = 50, ["normal"] = 0 })).IsEqualTo("normal");
        delays["normal"] = 150; // Equal penalized score is no reason to switch.
        await Assert.That(Pick(new() { ["base"] = 50, ["normal"] = 0 })).IsEqualTo("base");
        delays["normal"] = 151;
        await Assert.That(Pick(new() { ["base"] = 50, ["normal"] = 0 })).IsEqualTo("base");
    }

    [Test]
    public async Task SelectionAwaitRejectsDisconnectAndReplacementButAllowsItsOwnTarget()
    {
        foreach (var action in new[] { "own", "disconnect", "manual" })
        {
            var selected = "before"; var epoch = 1; var connected = false;
            var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = TermitusAutoPressure.SelectAsync("before", "intended",
                id => selected == id && epoch == 1 && !connected, async id => {
                    selected = id; written.SetResult(); await release.Task;
                });
            await written.Task; // Actual production helper is suspended in the write await.
            if (action == "disconnect") epoch++;
            if (action == "manual") { selected = "manual"; connected = true; }
            release.SetResult();
            await Assert.That(await pending).IsEqualTo(action == "own");
            await Assert.That(selected).IsEqualTo(action == "manual" ? "manual" : "intended");
        }
        var writes = 0;
        await Assert.That(await TermitusAutoPressure.SelectAsync("old", "target", _ => false,
            _ => { writes++; return Task.CompletedTask; })).IsFalse();
        await Assert.That(writes).IsEqualTo(0);
    }

    [Test]
    public async Task FingerprintRejectsOversizeUtf8Components()
    {
        var profile = Profile();
        profile.SetTransportExtra(profile.GetTransportExtra() with { Path = new string('x', 4097) });
        await Assert.That(TermitusAutoPressure.ProfileKey(profile)).IsNull();
        profile.SetTransportExtra(profile.GetTransportExtra() with { Path = new string('я', 2049) });
        await Assert.That(TermitusAutoPressure.ProfileKey(profile)).IsNull();
    }

    [Test]
    public async Task PressureSelectionStartupPipelineUsesResolvedNewOwnerAndRejectsLateReplacement()
    {
        var old = new ProfileItem { IndexId = "old" };
        var next = new ProfileItem { IndexId = "new" };
        var selected = "old"; var epoch = 1;
        await Assert.That(await TermitusAutoPressure.SelectAsync("old", "new", id => epoch == 1 && selected == id,
            id => { selected = id; return Task.CompletedTask; })).IsTrue();
        var receipt = new TermitusAutoPressure.Selection("new", () => epoch == 1 && selected == "new",
            () => epoch == 1 && selected == "new");
        var resolved = await receipt.ResolveAsync(id => Task.FromResult<ProfileItem?>(id == "new" ? next : old));
        var run = new TermitusCoreRun(); run.Started("new", true);
        // Same resolved ProfileItem drives the production Connect startup-confirmation call.
        var startedId = resolved!.IndexId;
        await Assert.That(await TermitusConnectionStartup.ConfirmAsync(() => run.Capture(startedId, true),
            () => Task.FromResult(true), generation => selected == startedId && run.Matches(startedId, generation, true))).IsTrue();
        await Assert.That(run.Capture(old.IndexId, true)).IsNull();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = receipt.ResolveAsync(async id => { entered.SetResult(); await release.Task; return next; });
        await entered.Task; epoch++; selected = "manual"; release.SetResult();
        await Assert.That(await pending).IsNull();
        await Assert.That(receipt.OwnsStartup()).IsFalse();
        var read = false;
        await Assert.That(await receipt.ResolveAsync(_ => { read = true; return Task.FromResult<ProfileItem?>(next); })).IsNull();
        await Assert.That(read).IsFalse();
    }

}
