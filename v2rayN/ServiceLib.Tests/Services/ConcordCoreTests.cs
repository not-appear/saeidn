using TUnit.Assertions.Enums;

namespace ServiceLib.Tests.Services;

// SaeidN: Concord is an opt-in experimental core beside mihomo; Per-App
// bypass becomes PROCESS-NAME rules in Clash YAML.
public class ConcordCoreTests
{
    [Test]
    public async Task PerAppRules_BareAndPathNamesBecomeProcessRules()
    {
        var rules = CoreConfigClashService.PerAppRules(
            ["firefox.exe", @"C:\Program Files\Google\Chrome\chrome.exe", "FIREFOX.EXE", ""]);

        await rules.Should().BeEquivalentTo(
            ["PROCESS-NAME,firefox.exe,DIRECT", "PROCESS-NAME,chrome.exe,DIRECT"],
            CollectionOrdering.Matching);
    }

    [Test]
    public async Task ConcordCoreInfo_ExistsButNeverSelfUpdates()
    {
        var info = CoreInfoManager.Instance.GetCoreInfo(ECoreType.concord);
        await (info != null).Should().BeTrue();
        await info!.CoreExes!.Should().BeEquivalentTo(["concord"], CollectionOrdering.Matching);
        await CoreInfoManager.Instance.GetCheckUpdateCoreTypes().Contains(ECoreType.concord).Should().BeFalse();
        await CoreInfoManager.Instance.IsCheckUpdateSupported(ECoreType.concord).Should().BeFalse();
    }
}
