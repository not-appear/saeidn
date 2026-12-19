namespace ServiceLib.Tests.Manager;

public class CoreInfoManagerTests
{
    [Test]
    public async Task DesktopUpdateMetadataDoesNotOfferManualOnlyLinuxArchitectures()
    {
        var app = new CoreInfoManager().GetCoreInfo(ECoreType.v2rayN)!;

        await app.GetLinuxDownloadUrl(Architecture.RiscV64).Should().BeNull();
        await app.GetLinuxDownloadUrl(Architecture.LoongArch64).Should().BeNull();
    }

    [Test]
    [Arguments(Architecture.X64, "SaeidN-linux-64.zip")]
    [Arguments(Architecture.Arm64, "SaeidN-linux-arm64.zip")]
    public async Task DesktopUpdateMetadataOffersTheExactLinuxArchive(Architecture architecture, string asset)
    {
        var app = new CoreInfoManager().GetCoreInfo(ECoreType.v2rayN)!;

        // SaeidN: app updates come from Saeid's own repo
        await app.GetLinuxDownloadUrl(architecture).Should().BeEqualTo($"https://github.com/not-appear/saeidn/releases/download/{{0}}/{asset}");
    }

    // SaeidN S7 (item 7a): the updater must ask for exactly the asset name
    // package-zip.yml produces (SaeidN-<target>-<arch>.zip), or the in-app
    // update finds the release and then 404s on the download.
    [Test]
    public async Task AppUpdateAssetsAreSaeidNNamedOnEveryPlatform()
    {
        var app = new CoreInfoManager().GetCoreInfo(ECoreType.v2rayN)!;

        await app.DownloadUrlWin64.Should().BeEqualTo("https://github.com/not-appear/saeidn/releases/download/{0}/SaeidN-windows-64.zip");
        await app.DownloadUrlWinArm64.Should().BeEqualTo("https://github.com/not-appear/saeidn/releases/download/{0}/SaeidN-windows-arm64.zip");
        await app.DownloadUrlLinux64!.EndsWith("/SaeidN-linux-64.zip").Should().BeTrue();
        await app.DownloadUrlLinuxArm64!.EndsWith("/SaeidN-linux-arm64.zip").Should().BeTrue();
        await app.DownloadUrlOSX64!.EndsWith("/SaeidN-macos-64.zip").Should().BeTrue();
        await app.DownloadUrlOSXArm64!.EndsWith("/SaeidN-macos-arm64.zip").Should().BeTrue();
    }

    [Test]
    [Arguments(ECoreType.Xray, "Xray-linux-riscv64.zip", "Xray-linux-loong64.zip")]
    [Arguments(ECoreType.mihomo, "mihomo-linux-riscv64-{0}.gz", "mihomo-linux-loong64-abi2-{0}.gz")]
    [Arguments(ECoreType.sing_box, "sing-box-{1}-linux-riscv64.tar.gz", "sing-box-{1}-linux-loong64.tar.gz")]
    public async Task CoreUpdateMetadataStillOffersLinuxArchitecturePackages(
        ECoreType type, string riscv64Asset, string loong64Asset)
    {
        var core = new CoreInfoManager().GetCoreInfo(type)!;

        await core.GetLinuxDownloadUrl(Architecture.RiscV64)!.Split('/')[^1].Should().BeEqualTo(riscv64Asset);
        await core.GetLinuxDownloadUrl(Architecture.LoongArch64)!.Split('/')[^1].Should().BeEqualTo(loong64Asset);
    }
}
