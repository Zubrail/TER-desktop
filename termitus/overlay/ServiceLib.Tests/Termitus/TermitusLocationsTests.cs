using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

/// <summary>TER server picker: locations from subscription names, Auto never prefers Russia.</summary>
public class TermitusLocationsTests
{
    private static readonly (string, string?)[] Sub =
    [
        ("ru", "🇷🇺 Россия"),
        ("fr1", "🇫🇷 Франция 1"),
        ("lv", "🇱🇻 Латвия"),
        ("us3h", "🇺🇸 США 3 · H2"),
        ("fr1h", "🇫🇷 Франция 1 · H2"),
    ];

    [Test]
    public async Task Group_MergesTransportsOfOneNode()
    {
        var locs = TermitusLocations.Group(Sub);
        await Assert.That(locs.Select(l => l.Key).ToArray())
            .IsEquivalentTo(new[] { "🇷🇺 Россия", "🇫🇷 Франция", "🇱🇻 Латвия", "🇺🇸 США" });
        await Assert.That(locs.Single(l => l.Key == "🇫🇷 Франция").IndexIds.Count).IsEqualTo(2);
        await Assert.That(locs.Single(l => l.Key == "🇷🇺 Россия").IsRussia).IsTrue();
    }

    [Test]
    public async Task Auto_SkipsRussia_EvenWhenFastest()
    {
        var locs = TermitusLocations.Group(Sub);
        var delays = new Dictionary<string, int> { ["ru"] = 86, ["fr1"] = -1, ["fr1h"] = 104, ["us3h"] = 408 };
        await Assert.That(TermitusLocations.Pick(TermitusLocations.AutoKey, locs, delays)).IsEqualTo("fr1h");
    }

    [Test]
    public async Task Auto_NeverPicksRussia_EvenWhenNothingElseAnswers()
    {
        var locs = TermitusLocations.Group(Sub);
        var delays = new Dictionary<string, int> { ["ru"] = 86, ["fr1"] = -1, ["fr1h"] = -1 };
        await Assert.That(TermitusLocations.Pick(TermitusLocations.AutoKey, locs, delays)).IsNull();
        // ...but the user can still choose Russia by hand (whitelist mode).
        await Assert.That(TermitusLocations.Pick("🇷🇺 Россия", locs, delays)).IsEqualTo("ru");
    }

    [Test]
    public async Task ChosenLocation_UsesItsFastestWorkingTransport()
    {
        var locs = TermitusLocations.Group(Sub);
        var delays = new Dictionary<string, int> { ["fr1"] = -1, ["fr1h"] = 104 };
        await Assert.That(TermitusLocations.Pick("🇫🇷 Франция 1", locs, delays)).IsEqualTo("fr1h");
        await Assert.That(TermitusLocations.Pick("🇱🇻 Латвия", locs, delays)).IsNull();
    }

    [Test]
    public async Task ProtocolPreference_UsedWhenItAnswers_ElseIgnored()
    {
        var locs = TermitusLocations.Group(Sub);
        var delays = new Dictionary<string, int> { ["fr1"] = 90, ["fr1h"] = 104, ["us3h"] = 408 };
        // prefer the "h" (Hysteria2) transports even though TCP is faster
        await Assert.That(TermitusLocations.Pick("🇫🇷 Франция 1", locs, delays, id => id.EndsWith('h'))).IsEqualTo("fr1h");
        await Assert.That(TermitusLocations.Pick(TermitusLocations.AutoKey, locs, delays, id => id.EndsWith('h'))).IsEqualTo("fr1h");
        // preferred kind did not answer anywhere in that location -> normal pick
        var tcpOnly = new Dictionary<string, int> { ["fr1"] = 90 };
        await Assert.That(TermitusLocations.Pick("🇫🇷 Франция 1", locs, tcpOnly, id => id.EndsWith('h'))).IsEqualTo("fr1");
        await Assert.That(TermitusLocations.Pick("🇫🇷 Франция 1", locs, delays, null)).IsEqualTo("fr1");
    }
    [Test]
    public async Task FullThirtyOneProfiles_GroupByFourCountries_KeepAllVariantsAndFallback()
    {
        var countries = new[] { "🇱🇻 Латвия", "🇫🇷 Франция", "🇺🇸 США", "🇳🇱 Нидерланды" };
        var profiles = Enumerable.Range(0, 31).Select(i =>
            ($"profile{i}", (string?)$"{countries[i % 4]} {i / 12 + 1} · {(i % 3 == 0 ? "H2" : i % 3 == 1 ? "XHTTP-TLS" : "gRPC-TLS")}")).ToArray();
        var locations = TermitusLocations.Group(profiles);
        await Assert.That(locations.Count).IsEqualTo(4);
        await Assert.That(locations.SelectMany(l => l.IndexIds).ToArray()).IsEquivalentTo(profiles.Select(p => p.Item1).ToArray());
        var delays = new Dictionary<string, int> { ["profile0"] = -1, ["profile4"] = 80, ["profile8"] = 100 };
        await Assert.That(TermitusLocations.Pick("🇱🇻 Латвия 2", locations, delays, id => id == "profile0")).IsEqualTo("profile4");
        await Assert.That(TermitusLocations.Pick("🇱🇻 Латвия", locations, delays, id => id == "profile8")).IsEqualTo("profile8");
    }

    [Test]
    public async Task CountryOrdinalNormalization_PreservesUnknownManualCitiesAndTestSuffixes()
    {
        foreach (var name in new[] { "Paris 2", "Франция 2", "🇫🇷 Paris 2", "🇫🇷 Франция Paris 2", "🇫🇷 Франция Test2", "🇫🇷 Франция 02", "🇫🇷 Франция 0", "🇩🇪 Франция 2", "🇫🇷 Франция 2a" })
            await Assert.That(TermitusLocations.KeyOf(name)).IsEqualTo(name);
        await Assert.That(TermitusLocations.KeyOf("🇫🇷 Франция 12 · H2")).IsEqualTo("🇫🇷 Франция");
        var testProfiles = new[] { ("t1", (string?)"🇱🇻 Латвия · Test1"), ("t2", (string?)"🇱🇻 Латвия · Test2"), ("t3", (string?)"🇱🇻 Латвия · Test3"), ("us", (string?)"🇺🇸 США · Test1"), ("fr", (string?)"🇫🇷 Франция · Test1") };
        var locations = TermitusLocations.Group(testProfiles);
        await Assert.That(locations.Count).IsEqualTo(3);
        await Assert.That(locations.Single(l => l.Key == "🇱🇻 Латвия").IndexIds.Count).IsEqualTo(3);
        await Assert.That(TermitusLocations.KeyOf(TermitusLocations.KeyOf("🇫🇷 Франция 2"))).IsEqualTo("🇫🇷 Франция");
    }
    [Test]
    public async Task CurrentFullFeedLabels_ThirtyOneProfiles_SixCountries_CoreSubsetFour()
    {
        // Sanitized public label shapes observed 15 December; no URLs or credentials.
        string[] labels =
        [
            "🇷🇺 Россия",
            "🇺🇸 США 2 · H2",
            "🇳🇱 Нидерланды 4 · H2",
            "🇳🇱 Нидерланды 1 · H2",
            "🇳🇱 Нидерланды 2 · H2",
            "🇱🇻 Латвия 1 · H2",
            "🇹🇷 Турция · H2",
            "🇱🇻 Латвия 5 · XHTTP-TLS",
            "🇱🇻 Латвия 3 · XHTTP-TLS",
            "🇳🇱 Нидерланды 4 · XHTTP-TLS",
            "🇺🇸 США 3 · XHTTP-TLS",
            "🇱🇻 Латвия 2 · XHTTP-TLS",
            "🇱🇻 Латвия 1 · XHTTP-TLS",
            "🇱🇻 Латвия 4 · XHTTP-TLS",
            "🇱🇻 Латвия 5 · gRPC-TLS",
            "🇺🇸 США 2 · gRPC-TLS",
            "🇳🇱 Нидерланды 4 · gRPC-TLS",
            "🇱🇻 Латвия 2 · gRPC-TLS",
            "🇱🇻 Латвия 1 · gRPC-TLS",
            "🇱🇻 Латвия 4 · gRPC-TLS",
            "🇫🇷 Франция 1",
            "🇺🇸 США 1 · H2",
            "🇫🇷 Франция 2 · H2",
            "🇫🇷 Франция 1 · H2",
            "🇺🇸 США 1 · XHTTP-TLS",
            "🇫🇷 Франция 2 · XHTTP-TLS",
            "🇳🇱 Нидерланды 3 · XHTTP-TLS",
            "🇫🇷 Франция 1 · XHTTP-TLS",
            "🇫🇷 Франция 3 · XHTTP-TLS",
            "🇳🇱 Нидерланды 3 · gRPC-TLS",
            "🇫🇷 Франция 1 · gRPC-TLS"
        ];
        var profiles = labels.Select((label, i) => ($"observed{i}", (string?)label)).ToArray();
        var locations = TermitusLocations.Group(profiles);
        await Assert.That(locations.Count).IsEqualTo(6);
        await Assert.That(locations.SelectMany(l => l.IndexIds).Count()).IsEqualTo(31);
        var core = profiles.Where(p => !p.Item2!.Contains("Россия") && !p.Item2.Contains("Турция")).ToArray();
        await Assert.That(TermitusLocations.Group(core).Count).IsEqualTo(4);
        await Assert.That(core.Length).IsEqualTo(29);
        var delays = new Dictionary<string, int> { ["observed0"] = 1, ["observed20"] = 90, ["observed22"] = 70 };
        await Assert.That(TermitusLocations.Pick("🇫🇷 Франция 2", locations, delays)).IsEqualTo("observed22");
        await Assert.That(TermitusLocations.Pick(TermitusLocations.AutoKey, locations, delays)).IsEqualTo("observed22");
    }
}
