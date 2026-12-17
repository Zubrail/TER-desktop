using ServiceLib.Services;
using TUnit.Core;
namespace ServiceLib.Tests.Termitus;
public class TermitusUpdateV2Tests
{
    private static readonly byte[] Pub=Convert.FromBase64String("A6EHv/POEL4dcN0Y50vAmWfk1jCbpQ1fHdyGZBJVMbg=");
    private static readonly DateTimeOffset Now=DateTimeOffset.FromUnixTimeSeconds(1797465600);
    private const string Valid = """{"version":"0.8.2","notes_ru":"Fixture notes","sha256":{"mac_arm64":"abababababababababababababababababababababababababababababababab","mac_x64":"abababababababababababababababababababababababababababababababab","win_x64":"abababababababababababababababababababababababababababababababab"},"url_mac_arm64":"https://downloads.example/TER-0.8.2-mac_arm64.bin","url_mac_x64":"https://downloads.example/TER-0.8.2-mac_x64.bin","url_win_x64":"https://downloads.example/TER-0.8.2-win_x64.bin","issued_at":1797465600,"expires_at":1797552000,"signature":"60VMVpNMD5Qp2MDnSHDFe0Cg9AwrwmDq7vzR8EpqxPSqX2/GwxHa3JDsJFG4WIGZAiwVROmzhJS2NkeAiJQIAQ==","signature_v2":"6rrnz9MQer5Bswhcp574lMYpepFlERjJK5Kmm6SukcjmD51qiYgw5jpxL/UjZ9y2LvXkBq0CGNLW9cMnoVJBBw=="}""";
    private const string Expired = """{"version":"0.8.2","notes_ru":"Fixture notes","sha256":{"mac_arm64":"abababababababababababababababababababababababababababababababab","mac_x64":"abababababababababababababababababababababababababababababababab","win_x64":"abababababababababababababababababababababababababababababababab"},"url_mac_arm64":"https://downloads.example/TER-0.8.2-mac_arm64.bin","url_mac_x64":"https://downloads.example/TER-0.8.2-mac_x64.bin","url_win_x64":"https://downloads.example/TER-0.8.2-win_x64.bin","issued_at":1797379200,"expires_at":1797465599,"signature":"60VMVpNMD5Qp2MDnSHDFe0Cg9AwrwmDq7vzR8EpqxPSqX2/GwxHa3JDsJFG4WIGZAiwVROmzhJS2NkeAiJQIAQ==","signature_v2":"wXmLTfharQoR45VukMWCPeGoUkCWV6WjMFqveImx/vyoZgtGa48YW6hVcvbLUuHsh+jfHO0oUhcnrvgg3YkQBw=="}""";
    private const string Future = """{"version":"0.8.2","notes_ru":"Fixture notes","sha256":{"mac_arm64":"abababababababababababababababababababababababababababababababab","mac_x64":"abababababababababababababababababababababababababababababababab","win_x64":"abababababababababababababababababababababababababababababababab"},"url_mac_arm64":"https://downloads.example/TER-0.8.2-mac_arm64.bin","url_mac_x64":"https://downloads.example/TER-0.8.2-mac_x64.bin","url_win_x64":"https://downloads.example/TER-0.8.2-win_x64.bin","issued_at":1797465901,"expires_at":1797552301,"signature":"60VMVpNMD5Qp2MDnSHDFe0Cg9AwrwmDq7vzR8EpqxPSqX2/GwxHa3JDsJFG4WIGZAiwVROmzhJS2NkeAiJQIAQ==","signature_v2":"433Jeq/FtZl+Z+tZOGWdFENV5vGx+8ds6A5oTq+Ai/P+iF7lEAtxKCltGO4CVRY55mlHZJ9KnPQs29HKGS/DDw=="}""";
    private const string FutureBoundary = """{"version":"0.8.2","notes_ru":"Fixture notes","sha256":{"mac_arm64":"abababababababababababababababababababababababababababababababab","mac_x64":"abababababababababababababababababababababababababababababababab","win_x64":"abababababababababababababababababababababababababababababababab"},"url_mac_arm64":"https://downloads.example/TER-0.8.2-mac_arm64.bin","url_mac_x64":"https://downloads.example/TER-0.8.2-mac_x64.bin","url_win_x64":"https://downloads.example/TER-0.8.2-win_x64.bin","issued_at":1797465900,"expires_at":1797552300,"signature":"60VMVpNMD5Qp2MDnSHDFe0Cg9AwrwmDq7vzR8EpqxPSqX2/GwxHa3JDsJFG4WIGZAiwVROmzhJS2NkeAiJQIAQ==","signature_v2":"BkDLgGjfExrO41oeuAjuFh9QkhFcDkzPEf0pyTQZzob/MgU5QuMkQSAE2aGjolsd9xSf1NIsu9+woRID9qO0CQ=="}""";
    private const string Long = """{"version":"0.8.2","notes_ru":"Fixture notes","sha256":{"mac_arm64":"abababababababababababababababababababababababababababababababab","mac_x64":"abababababababababababababababababababababababababababababababab","win_x64":"abababababababababababababababababababababababababababababababab"},"url_mac_arm64":"https://downloads.example/TER-0.8.2-mac_arm64.bin","url_mac_x64":"https://downloads.example/TER-0.8.2-mac_x64.bin","url_win_x64":"https://downloads.example/TER-0.8.2-win_x64.bin","issued_at":1797465600,"expires_at":1800057601,"signature":"60VMVpNMD5Qp2MDnSHDFe0Cg9AwrwmDq7vzR8EpqxPSqX2/GwxHa3JDsJFG4WIGZAiwVROmzhJS2NkeAiJQIAQ==","signature_v2":"O4svlaWTWyENNOATTPRNy2Io7aYRzggh/dPo9MUHw5om0EYPLUm436owcoA+avDzoQP8UILjbt7+IEnhxjZfAQ=="}""";
    private const string AndroidMagic = """{"version":"0.8.2","notes_ru":"Fixture notes","sha256":{"mac_arm64":"abababababababababababababababababababababababababababababababab","mac_x64":"abababababababababababababababababababababababababababababababab","win_x64":"abababababababababababababababababababababababababababababababab"},"url_mac_arm64":"https://downloads.example/TER-0.8.2-mac_arm64.bin","url_mac_x64":"https://downloads.example/TER-0.8.2-mac_x64.bin","url_win_x64":"https://downloads.example/TER-0.8.2-win_x64.bin","issued_at":1797465600,"expires_at":1797552000,"signature":"60VMVpNMD5Qp2MDnSHDFe0Cg9AwrwmDq7vzR8EpqxPSqX2/GwxHa3JDsJFG4WIGZAiwVROmzhJS2NkeAiJQIAQ==","signature_v2":"lw+KP2bsVxZk6GjPT3pdyvn4WC7iPPmWd6LmWV+N5meIxdXaHZIJXlEyBD+kZpS526qizSzpDnirOh7GxcVICA=="}""";
    private static TermitusUpdateCheck Check(string json,DateTimeOffset? now=null)=>TermitusUpdateManifest.Evaluate(json,Pub,"0.8.1","win_x64",now??Now);
    [Test]
    public async Task DualSignedManifestPreservesOldClientAndNewRequiresV2()
    {
        await Assert.That(Check(Valid).Status).IsEqualTo(TermitusUpdateStatus.Available);
        await Assert.That(TermitusUpdateManifest.EvaluateLegacy(Valid,Pub,"0.7.5","mac_arm64").Status).IsEqualTo(TermitusUpdateStatus.Available);
        var legacy=System.Text.Json.Nodes.JsonNode.Parse(Valid)!;
        legacy.AsObject().Remove("signature_v2");
        await Assert.That(TermitusUpdateManifest.EvaluateLegacy(legacy.ToJsonString(),Pub,"0.7.4","win_x64").Status).IsEqualTo(TermitusUpdateStatus.Available);
        await Assert.That(Check(legacy.ToJsonString()).Status).IsEqualTo(TermitusUpdateStatus.Invalid);
    }
    [Test]
    public async Task FreshnessLifetimeAndReplayAreRejectedBeforeUpToDate()
    {
        foreach(var json in new[]{Expired,Future,Long})
            await Assert.That(Check(json).Status).IsEqualTo(TermitusUpdateStatus.Invalid);
        await Assert.That(Check(FutureBoundary).Status).IsEqualTo(TermitusUpdateStatus.Available);
        await Assert.That(Check(Valid,Now.AddDays(1)).Status).IsEqualTo(TermitusUpdateStatus.Invalid);
        await Assert.That(TermitusUpdateManifest.Evaluate(Expired,Pub,"9.0.0","win_x64",Now).Status).IsEqualTo(TermitusUpdateStatus.Invalid);
    }
    [Test]
    public async Task EverySignedFieldAndAndroidDomainOrWrongKeyAreRejected()
    {
        foreach(var field in new[]{"version","notes_ru","url_mac_arm64","url_mac_x64","url_win_x64"})
        {
            var d=System.Text.Json.Nodes.JsonNode.Parse(Valid)!;d[field]=d[field]!.GetValue<string>()+"changed";
            await Assert.That(Check(d.ToJsonString()).Status).IsEqualTo(TermitusUpdateStatus.Invalid);
        }
        foreach(var field in new[]{"issued_at","expires_at"})
        {
            var d=System.Text.Json.Nodes.JsonNode.Parse(Valid)!;d[field]=d[field]!.GetValue<long>()+1;
            await Assert.That(Check(d.ToJsonString()).Status).IsEqualTo(TermitusUpdateStatus.Invalid);
        }
        foreach(var platform in new[]{"mac_arm64","mac_x64","win_x64"})
        {
            var h=System.Text.Json.Nodes.JsonNode.Parse(Valid)!;h["sha256"]![platform]=new string('0',64);
            await Assert.That(Check(h.ToJsonString()).Status).IsEqualTo(TermitusUpdateStatus.Invalid);
        }
        foreach(var signature in new[]{"signature","signature_v2"})
        {
            var d=System.Text.Json.Nodes.JsonNode.Parse(Valid)!;d[signature]=Convert.ToBase64String(new byte[64]);
            await Assert.That(Check(d.ToJsonString()).Status).IsEqualTo(TermitusUpdateStatus.Invalid);
        }
        await Assert.That(Check(AndroidMagic).Status).IsEqualTo(TermitusUpdateStatus.Invalid);
        await Assert.That(TermitusUpdateManifest.Evaluate(Valid,Convert.FromBase64String("LKrTZJhmtDgi1TIBixb4d5uPs75mKKlXCxISjHa+SKY="),"0.8.1","win_x64",Now).Status).IsEqualTo(TermitusUpdateStatus.Invalid);
        foreach(var value in new[]{"-1","true","1.5","\"123\""})
        {
            var d=System.Text.Json.Nodes.JsonNode.Parse(Valid)!;d["issued_at"]=System.Text.Json.Nodes.JsonNode.Parse(value);
            await Assert.That(Check(d.ToJsonString()).Status).IsEqualTo(TermitusUpdateStatus.Invalid);
        }
    }
}
