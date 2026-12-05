using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

public class TermitusConnectionPresentationTests
{
    [Test]
    public async Task GreenRequiresBothUserIntentAndObservedEngine()
    {
        await Assert.That(TermitusConnectionPresentation.Resolve(true, false, false, false, false, false, false)).IsEqualTo(TermitusConnectionState.Connecting);
        await Assert.That(TermitusConnectionPresentation.Resolve(false, true, false, false, false, false, false)).IsEqualTo(TermitusConnectionState.Off);
        await Assert.That(TermitusConnectionPresentation.Resolve(true, true, false, false, false, false, false)).IsEqualTo(TermitusConnectionState.On);
    }

    [Test]
    public async Task ExistingOwnersProduceTheSevenHonestStates()
    {
        await Assert.That(TermitusConnectionPresentation.Resolve(false, false, true, false, false, false, false)).IsEqualTo(TermitusConnectionState.Connecting);
        await Assert.That(TermitusConnectionPresentation.Resolve(true, true, false, true, false, false, false)).IsEqualTo(TermitusConnectionState.Disconnecting);
        await Assert.That(TermitusConnectionPresentation.Resolve(true, true, false, false, true, false, false)).IsEqualTo(TermitusConnectionState.NoConnection);
        await Assert.That(TermitusConnectionPresentation.Resolve(false, false, false, false, false, true, false)).IsEqualTo(TermitusConnectionState.NoAccess);
        await Assert.That(TermitusConnectionPresentation.Resolve(true, true, false, false, false, false, true)).IsEqualTo(TermitusConnectionState.Error);
    }

    [Test]
    public async Task AnAliveProcessDoesNotHideNoAccessOrConnectionFailure()
    {
        await Assert.That(TermitusConnectionPresentation.Resolve(true, true, true, false, true, true, true)).IsEqualTo(TermitusConnectionState.NoAccess);
        await Assert.That(TermitusConnectionPresentation.Resolve(true, true, true, true, true, true, true)).IsEqualTo(TermitusConnectionState.Disconnecting);
        await Assert.That(TermitusConnectionPresentation.Resolve(true, true, false, false, true, false, true)).IsEqualTo(TermitusConnectionState.NoConnection);
    }
}
