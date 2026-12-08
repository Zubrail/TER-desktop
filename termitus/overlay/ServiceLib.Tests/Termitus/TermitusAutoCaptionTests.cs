using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

public class TermitusAutoCaptionTests
{
    [Test]
    public async Task ActiveFrance_StaysFrance_WhenNetherlandsTestsFaster()
    {
        var locations = TermitusLocations.Group(new[] { ("fr", (string?)"France 1"), ("nl", "Netherlands 1") });
        var delays = new Dictionary<string, int> { ["fr"] = 463, ["nl"] = 80 };
        var candidate = TermitusLocations.Pick("", locations, delays);
        await Assert.That(candidate).IsEqualTo("nl");
        await Assert.That(TermitusLocations.AutoCaptionIndex(true, false, "fr", candidate)).IsEqualTo("fr");
        // Turning off restores the tested candidate; presentation never changes selection.
        await Assert.That(TermitusLocations.AutoCaptionIndex(false, false, null, candidate)).IsEqualTo("nl");
        await Assert.That(delays["fr"]).IsEqualTo(463);
    }

    [Test]
    public async Task RunningOwnerSurvivesRetest_AndFailedSelectionDoesNotBecomeCaption()
    {
        var run = new TermitusCoreRun();
        run.Started("fr", true);
        var selected = "nl"; // A selection/queued reload is not a successful start.
        var ids = new[] { selected, "fr" };
        var actual = ids.FirstOrDefault(id => run.Capture(id, true) != null);
        await Assert.That(TermitusLocations.AutoCaptionIndex(true, false, actual, selected)).IsEqualTo("fr");
        run.Stopped();
        actual = ids.FirstOrDefault(id => run.Capture(id, false) != null);
        await Assert.That(TermitusLocations.AutoCaptionIndex(true, false, actual, selected)).IsNull();
        await Assert.That(selected).IsEqualTo("nl");
    }

    [Test]
    public async Task UnknownOrTransitioning_IsNeutral_AndManualOwnerIsPreserved()
    {
        await Assert.That(TermitusLocations.AutoCaptionIndex(true, false, null, "nl")).IsNull();
        await Assert.That(TermitusLocations.AutoCaptionIndex(true, true, "fr", "nl")).IsNull();
        await Assert.That(TermitusLocations.AutoCaptionIndex(false, true, null, "nl")).IsNull();
        await Assert.That(TermitusLocations.AutoCaptionIndex(true, false, "manual-fr", "nl")).IsEqualTo("manual-fr");
    }
}
