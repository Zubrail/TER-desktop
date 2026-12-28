using ServiceLib.Services;
using ServiceLib.Models.Entities;
using ServiceLib.Enums;
using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

public class TermitusHandoffPolicyTests
{
    [Test]
    public async Task TemporaryParserPolicyCopiesOptionsButNoCredentialsOrAccountMetadata()
    {
        var source = new SubItem
        {
            Id = "original", UrlStored = "synthetic-secret-reference", MoreUrl = "synthetic-secondary-secret",
            Filter = "^France", Remarks = "Family route", CustomCoreType = ECoreType.sing_box, PreSocksPort = 31808,
            Enabled = true, AutoUpdateInterval = 60, RequestHeaders = "synthetic-private-header", Memo = "private note"
        };
        var policy = TermitusSubscriptionHandoff.CreateImportPolicy(source, "staged");
        await Assert.That(policy.Id).IsEqualTo("staged");
        await Assert.That(policy.Filter).IsEqualTo(source.Filter);
        await Assert.That(policy.Remarks).IsEqualTo(source.Remarks);
        await Assert.That(policy.CustomCoreType).IsEqualTo(source.CustomCoreType);
        await Assert.That(policy.PreSocksPort).IsEqualTo(source.PreSocksPort);
        await Assert.That(policy.UrlStored).IsEqualTo(string.Empty);
        await Assert.That(policy.MoreUrl).IsEqualTo(string.Empty);
        await Assert.That(policy.RequestHeaders).IsNull();
        await Assert.That(policy.Memo).IsNull();
        await Assert.That(policy.Enabled).IsFalse();
        await Assert.That(policy.AutoUpdateInterval).IsEqualTo(0);
        await Assert.That(source.UrlStored).IsEqualTo("synthetic-secret-reference");
        await Assert.That(source.Id).IsEqualTo("original");
    }

    [Test]
    public async Task PolicyMustHaveItsOwnStagingIdentity()
    {
        foreach (var id in new[] { string.Empty, "original" })
        {
            var refused = false;
            try { TermitusSubscriptionHandoff.CreateImportPolicy(new SubItem { Id = "original" }, id); }
            catch (InvalidOperationException) { refused = true; }
            await Assert.That(refused).IsTrue();
        }
    }
}
