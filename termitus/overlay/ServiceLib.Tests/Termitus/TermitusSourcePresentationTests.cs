using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

public class TermitusSourcePresentationTests
{
    [Test]
    public async Task SourceScopeIsPresentationOnlyAndUnknownInputsStayUnknown()
    {
        var root = "https://termitus.online/subscription/synthetic";
        await Assert.That(TermitusSourcePresentation.Classify(root)).IsEqualTo(TermitusFeedPresentation.Ordinary);
        await Assert.That(TermitusSourcePresentation.Classify(root + "?advanced=0")).IsEqualTo(TermitusFeedPresentation.Compact);
        await Assert.That(TermitusSourcePresentation.Classify(root + "?test=1&advanced=0")).IsEqualTo(TermitusFeedPresentation.Test);
        foreach (var url in new[] { root + "?test=1&test=0", root + "?advanced=invalid", root + "?TEST=1", "http://termitus.online/subscription/x", "https://termitus.online.evil.test/subscription/x", "https://user@termitus.online/subscription/x", "https://other.example/subscription/x", "not a URL" })
            await Assert.That(TermitusSourcePresentation.Classify(url)).IsEqualTo(TermitusFeedPresentation.Other);
    }

    [Test]
    public async Task SummaryUsesAllContributingSourcesIncludingDisabledAndManualProfiles()
    {
        var feeds = new List<SubItem>
        {
            new() { Id = "test", Url = "https://termitus.online/subscription/synthetic?test=1", Enabled = true },
            new() { Id = "ordinary", Url = "https://termitus.online/subscription/synthetic", Enabled = false }
        };
        var profiles = new List<ProfileItem>
        {
            new() { IndexId = "a", Subid = "test" },
            new() { IndexId = "b", Subid = "ordinary" },
            new() { IndexId = "c", Subid = "" }
        };
        var scopes = TermitusSourcePresentation.ContributingScopes(profiles, feeds);
        await Assert.That(scopes.Count).IsEqualTo(3);
        await Assert.That(scopes.Contains(TermitusFeedPresentation.Ordinary)).IsTrue();
        await Assert.That(scopes.Contains(TermitusFeedPresentation.Test)).IsTrue();
        await Assert.That(scopes.Contains(TermitusFeedPresentation.Manual)).IsTrue();
        await Assert.That(TermitusSourcePresentation.ProfileScope(new() { Subid = "missing" }, feeds)).IsEqualTo(TermitusFeedPresentation.Other);
    }

    [Test]
    public async Task RunningOwnerWinsOverQueuedSelectionAndMissingOwnerIsUnknown()
    {
        var selected = new ProfileItem { IndexId = "queued-new" };
        var old = new ProfileItem { IndexId = "actual-old" };
        ProfileItem[] profiles = [selected, old];
        var shown = TermitusSourcePresentation.ResolveProfile(selected, profiles, true, id => id == old.IndexId);
        await Assert.That(shown.Profile).IsEqualTo(old);
        await Assert.That(shown.Running).IsTrue();
        await Assert.That(TermitusSourcePresentation.ResolveProfile(selected, profiles, true, _ => false).Unknown).IsTrue();
        await Assert.That(TermitusSourcePresentation.ResolveProfile(selected, profiles, true, _ => true).Unknown).IsTrue();
        var idle = TermitusSourcePresentation.ResolveProfile(selected, profiles, false, _ => false);
        await Assert.That(idle.Profile).IsEqualTo(selected);
        await Assert.That(idle.Running).IsFalse();
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 14, 18, 40, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Test]
    public async Task TimestampRequiresCurrentAnsweredProfileAndResetsBetweenRuns()
    {
        var clock = new Clock();
        var outcomes = new TermitusProbeOutcomes(clock);
        outcomes.Begin(["old", "sibling", "pending"]);
        outcomes.Record("old", TermitusProbeOutcome.Answered);
        await Assert.That(outcomes.AnsweredAt("old")).IsEqualTo(clock.Now);
        await Assert.That(outcomes.AnsweredAt("pending")).IsNull();
        var first = outcomes.Progress(["old", "sibling", "pending"]);
        await Assert.That(first.Completed).IsEqualTo(1);
        await Assert.That(first.Total).IsEqualTo(3);
        clock.Now = clock.Now.AddMinutes(2);
        outcomes.Begin(["old", "sibling"]);
        outcomes.Record("sibling", TermitusProbeOutcome.Answered);
        var location = new TermitusLocations.Location("LV", "LV", false, ["old", "sibling"]);
        var winner = TermitusLocations.BestIn(location, new Dictionary<string, int> { ["old"] = 85, ["sibling"] = 100 });
        await Assert.That(winner).IsEqualTo("old");
        await Assert.That(outcomes.AnsweredAt(winner)).IsNull(); // Fresh sibling cannot stamp a cached winner.
        await Assert.That(outcomes.AnsweredAt("sibling")).IsEqualTo(clock.Now);
        outcomes.Record("sibling", TermitusProbeOutcome.NoResponse);
        await Assert.That(outcomes.AnsweredAt("sibling")).IsNull();
        outcomes.Record("old", TermitusProbeOutcome.EngineError);
        await Assert.That(outcomes.AnsweredAt("old")).IsNull();
        await Assert.That(outcomes.Progress(["old", "sibling"]).Completed).IsEqualTo(1);
    }
}
