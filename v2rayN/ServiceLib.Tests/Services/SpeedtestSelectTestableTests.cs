namespace ServiceLib.Tests.Services;

// SaeidN: delay test on a restored group "completed" instantly with no
// delays because testability was judged from the row snapshot (Port 0)
// instead of the stored profile.
public class SpeedtestSelectTestableTests
{
    private static ProfileItem Item(string id, EConfigType type, int port) => new()
    {
        IndexId = id,
        ConfigType = type,
        Address = "example.com",
        Port = port,
    };

    [Test]
    public async Task SnapshotPortZero_StoredProfilePortUsed()
    {
        var snapshot = Item("a", EConfigType.VLESS, 0);
        var stored = Item("a", EConfigType.VLESS, 443);

        var result = SpeedtestService.SelectTestable(
            [snapshot], new Dictionary<string, ProfileItem> { ["a"] = stored });

        await result.Count.Should().BeEqualTo(1);
        await result[0].Profile.Port.Should().BeEqualTo(443);
    }

    [Test]
    public async Task StoredPortZero_StillSkipped()
    {
        var snapshot = Item("a", EConfigType.VLESS, 443);
        var stored = Item("a", EConfigType.VLESS, 0);

        var result = SpeedtestService.SelectTestable(
            [snapshot], new Dictionary<string, ProfileItem> { ["a"] = stored });

        await result.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task CustomKept_AetherAndComplexKept()
    {
        var items = new List<ProfileItem>
        {
            Item("c", EConfigType.Custom, 443),
            Item("ae", EConfigType.Aether, 0),
            Item("pg", EConfigType.PolicyGroup, 0),
            Item("v", EConfigType.VLESS, 8443),
        };

        var result = SpeedtestService.SelectTestable(items, new Dictionary<string, ProfileItem>());

        // SaeidN: a whole group can be Custom (phone backup); skipping
        // them left it with no delay test at all.
        await result.Select(t => t.Profile.IndexId).Should().BeEquivalentTo(
            ["c", "ae", "pg", "v"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }
}
