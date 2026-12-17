using ServiceLib.Services;
using TUnit.Core;

namespace ServiceLib.Tests.Termitus;
public class TermitusCorePreferenceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-16T00:00:00Z");
    private static string Document(object keys, int minutes = 6) => System.Text.Json.JsonSerializer.Serialize(new {
        schema = 1, generated_at = Now, expires_at = Now.AddMinutes(minutes), preferred_profile_keys = keys, hints = new object[0] });
    [Test]
    public async Task OptionalMalformedAndStalePreferenceFailOpen()
    {
        await Assert.That(TermitusAutoPressure.ParsePreferred(Document(new[] { new string('a',64) }), Now).Count).IsEqualTo(1);
        await Assert.That(TermitusAutoPressure.ParsePreferred(Document(new[] { "bad" }), Now).Count).IsEqualTo(0);
        await Assert.That(TermitusAutoPressure.ParsePreferred(Document(new[] { new string('a',64) }, 7), Now).Count).IsEqualTo(0);
        await Assert.That(TermitusAutoPressure.ParsePreferred(Document(new[] { new string('a',64) }), Now.AddMinutes(6)).Count).IsEqualTo(0);
    }
    [Test]
    public async Task AnsweringCoreWinsThenLegacyFallbackButManualUnchanged()
    {
        var locations = TermitusLocations.Group(new[] { ("old", (string?)"Латвия 1"), ("core1", (string?)"Франция 1"), ("core2", (string?)"США 1") });
        var delays = new Dictionary<string,int> { ["old"]=10,["core1"]=500,["core2"]=600 };
        var preferred = new HashSet<string>{ "core1","core2" };
        var penalties = new Dictionary<string,int>();
        await Assert.That(TermitusAutoPressure.Pick("",locations,delays,null,penalties,preferred)).IsEqualTo("core1");
        // A live core can fail while its last probe stays positive: forced recovery excludes it first.
        await Assert.That(TermitusAutoPressure.PickOther("core1", "", locations, delays, null, preferred)).IsEqualTo("core2");
        await Assert.That(TermitusAutoPressure.PickOther("core1", "Франция 1", locations, delays, null, preferred)).IsEqualTo("old");
        delays["core1"]=-1;
        await Assert.That(TermitusAutoPressure.Pick("",locations,delays,null,penalties,preferred)).IsEqualTo("core2");
        delays["core2"]=-1;
        await Assert.That(TermitusAutoPressure.Pick("",locations,delays,null,penalties,preferred)).IsEqualTo("old");
        await Assert.That(TermitusAutoPressure.Pick("Латвия 1",locations,delays,null,penalties,preferred)).IsEqualTo("old");
    }
    [Test]
    public async Task CachedPreferenceRejectsExpiredFeedReplacementAndWireReplacement()
    {
        var profiles = new[] { new TermitusAutoPressure.Profile("core", "group", new string('a',64)) };
        var feeds = new[] { new TermitusAutoPressure.Feed("group", "https://example.test/subscription/opaque") };
        var cached = new TermitusCorePreferenceSnapshot(profiles, feeds, new HashSet<string>{"core"}, Now.AddMinutes(6), Now);
        await Assert.That(cached.Current(profiles, feeds, Now).Count).IsEqualTo(1);
        await Assert.That(cached.Current(profiles, feeds, Now.AddMinutes(6)).Count).IsEqualTo(0);
        await Assert.That(cached.Current(profiles, feeds, Now.AddSeconds(-1)).Count).IsEqualTo(0);
        await Assert.That(cached.Current(profiles, new[] { feeds[0] with { Url = "https://example.test/subscription/replacement" } }, Now).Count).IsEqualTo(0);
        await Assert.That(cached.Current(new[] { profiles[0] with { Key = new string('b',64) } }, feeds, Now).Count).IsEqualTo(0);
    }
    [Test]
    public async Task FetchMapsOnlyOwnedUniqueProfilesAndDiscardsReplacedOperation()
    {
        var a = new string('a',64); var b = new string('b',64);
        var profiles = new[] { new TermitusAutoPressure.Profile("owned", "g", a), new TermitusAutoPressure.Profile("foreign", "h", b) };
        var feeds = new[] { new TermitusAutoPressure.Feed("g", "https://example.test/subscription/opaque") };
        IReadOnlySet<string> mapped = new HashSet<string>();
        await TermitusAutoPressure.FetchAsync(profiles, feeds, () => true,
            (_, _) => Task.FromResult<string?>(Document(new[] { a,b })), Now, (keys, _) => mapped = keys);
        await Assert.That(mapped.SetEquals(new[] { "owned" })).IsTrue();
        var current = true;
        await TermitusAutoPressure.FetchAsync(profiles, feeds, () => current,
            (_, _) => { current = false; return Task.FromResult<string?>(Document(new[] { a })); }, Now, (keys, _) => mapped = keys);
        await Assert.That(mapped.Count).IsEqualTo(0);
    }
    [Test]
    public async Task AdvisoryClockSkewIsBoundedWithoutChangingExpiry()
    {
        var key = new string('a',64);
        foreach (var skew in new[] {877,5000,5001})
        {
            var generated = Now.AddMilliseconds(skew);
            var doc = System.Text.Json.JsonSerializer.Serialize(new {
                schema=1, generated_at=generated, expires_at=generated.AddMinutes(6),
                preferred_profile_keys=new[]{key}, hints=new[]{new {profile_key=key,pressure="normal",penalty_ms=0,observed_at=generated}} });
            await Assert.That(TermitusAutoPressure.ParsePreferred(doc,Now).Count).IsEqualTo(skew<=5000?1:0);
            await Assert.That(TermitusAutoPressure.Parse(doc,Now).Count).IsEqualTo(skew<=5000?1:0);
            await Assert.That(TermitusAutoPressure.ParsePreferred(doc,generated.AddMinutes(6)).Count).IsEqualTo(0);
        }
    }
}
