namespace ServiceLib.Tests.Models;

public class SemanticVersionTests
{
    [Test]
    [Arguments("7.24.9-P1", "7.24.9")] // a PattN revision ranks above the bare upstream version
    [Arguments("7.24.9-P2", "7.24.9-P1")] // revisions compare numerically...
    [Arguments("7.24.9-P10", "7.24.9-P9")] // ...not lexically
    [Arguments("7.24.10", "7.24.9-P3")] // the upstream part still dominates
    [Arguments("7.24.9-P1", "7.24.9-beta.1")] // a PattN revision beats a real pre-release
    [Arguments("1.14.0", "1.14.0-beta.1")] // plain semver pre-release ordering is untouched
    public async Task CompareTo_ShouldOrderPattNRevisions(string greater, string lesser)
    {
        var greaterVersion = new SemanticVersion(greater);
        var lesserVersion = new SemanticVersion(lesser);

        await (greaterVersion > lesserVersion).Should().BeTrue();
        await (lesserVersion >= greaterVersion).Should().BeFalse();
    }

    [Test]
    [Arguments("8.0.5-S1", "8.0.5")] // a SaeidN revision ranks above the bare upstream version
    [Arguments("8.0.5-S2", "8.0.5-S1")] // revisions compare numerically...
    [Arguments("8.0.5-S10", "8.0.5-S9")] // ...not lexically
    [Arguments("8.0.6", "8.0.5-S2")] // the upstream part still dominates
    [Arguments("8.0.5-S1", "8.0.5.1")] // the 8.0.5.1 test build (four parts, read as the bare base) sees -S1 as an update
    public async Task CompareTo_ShouldOrderSaeidNRevisions(string greater, string lesser)
    {
        var greaterVersion = new SemanticVersion(greater);
        var lesserVersion = new SemanticVersion(lesser);

        await (greaterVersion > lesserVersion).Should().BeTrue();
        await (lesserVersion >= greaterVersion).Should().BeFalse();
        await greaterVersion.Equals(lesserVersion).Should().BeFalse();
    }

    [Test]
    public async Task ToStandardVersionString_ShouldKeepPattNRevision()
    {
        var version = new SemanticVersion("v7.24.9-P2");

        await version.ToStandardVersionString("v").Should().BeEqualTo("v7.24.9-P2");
        await version.Equals(new SemanticVersion("7.24.9-P2")).Should().BeTrue();
    }
}
