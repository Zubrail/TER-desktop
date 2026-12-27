using ServiceLib.Common;
using TUnit.Core;
using YamlDotNet.RepresentationModel;

namespace ServiceLib.Tests.Termitus;

public class TermitusYamlCompatibilityTests
{
    [Test]
    public async Task ConfigYamlRetainsUnicodeListsAndScalarTypes()
    {
        const string yaml = "Name: Франция\nPort: 443\nEnabled: true\nTags:\n  - repair\n  - vpn\n";
        var parsed = YamlUtils.FromYaml<ConfigFixture>(yaml);
        await Assert.That(parsed.Name).IsEqualTo("Франция");
        await Assert.That(parsed.Port).IsEqualTo(443);
        await Assert.That(parsed.Enabled).IsTrue();
        await Assert.That(parsed.Tags.Count).IsEqualTo(2);
        var roundTrip = YamlUtils.FromYaml<Dictionary<string, object>>(YamlUtils.ToYaml(parsed));
        await Assert.That(roundTrip.ContainsKey("name")).IsTrue();
    }

    [Test]
    public async Task OrdinarySharedAliasesRemainReadable()
    {
        var stream = new YamlStream();
        stream.Load(new StringReader("first: &shared [alpha, beta]\nsecond: *shared\n"));
        var root = (YamlMappingNode)stream.Documents[0].RootNode;
        var first = (YamlSequenceNode)root.Children[new YamlScalarNode("first")];
        var second = (YamlSequenceNode)root.Children[new YamlScalarNode("second")];
        await Assert.That(first.Children.Count).IsEqualTo(2);
        await Assert.That(ReferenceEquals(first, second)).IsTrue();
    }

    [Test]
    public async Task ClashPreprocessingRetainsMergeOverridesAndRejectsMalformedYaml()
    {
        const string yaml = "Defaults: &defaults\n  Name: Базовый\n  Port: 443\n  Enabled: true\n  Tags: [alpha, beta]\nConfig:\n  <<: *defaults\n  Name: Франция\n";
        var preprocessed = YamlUtils.PreprocessYaml(yaml);
        await Assert.That(preprocessed is not null).IsTrue();
        var parsed = YamlUtils.FromYaml<Envelope>(preprocessed!);
        await Assert.That(parsed.Config.Name).IsEqualTo("Франция");
        await Assert.That(parsed.Config.Port).IsEqualTo(443);
        await Assert.That(parsed.Config.Tags.Count).IsEqualTo(2);
        await Assert.That(YamlUtils.PreprocessYaml("invalid: [unterminated")).IsNull();
    }

    public class Envelope
    {
        public ConfigFixture Config { get; set; } = new();
        public ConfigFixture Defaults { get; set; } = new();
    }

    public class ConfigFixture
    {
        public string Name { get; set; } = "";
        public int Port { get; set; }
        public bool Enabled { get; set; }
        public List<string> Tags { get; set; } = [];
    }
}
