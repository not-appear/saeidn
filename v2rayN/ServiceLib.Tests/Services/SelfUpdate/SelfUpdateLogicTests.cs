using System.IO.Compression;

namespace ServiceLib.Tests.Services.SelfUpdate;

// SaeidN S33: in-app self-update logic — version compare, release
// parsing, digest/size verification, protected user data, apply
// with previous-version backup and rollback. The same
// SelfUpdateLogic file is link-compiled into AmazTool, so these
// tests cover the code that actually applies the update.
public class SelfUpdateLogicTests
{
    [Test]
    public async Task IsNewer_SRevisionScheme()
    {
        await SelfUpdateLogic.IsNewer("8.0.6-S32", "8.0.6-S33").Should().BeTrue();
        await SelfUpdateLogic.IsNewer("8.0.6-S33", "8.0.6-S33").Should().BeFalse();
        await SelfUpdateLogic.IsNewer("8.0.6-S33", "8.0.6-S32").Should().BeFalse();
        await SelfUpdateLogic.IsNewer("8.0.6-S33", "8.0.7-S1").Should().BeTrue();
        await SelfUpdateLogic.IsNewer("8.0.6", "8.0.6-S1").Should().BeTrue();
        await SelfUpdateLogic.IsNewer("8.0.6-S1", "8.0.6").Should().BeFalse();
        await SelfUpdateLogic.IsNewer("8.0.6-S9", "8.0.6-S10").Should().BeTrue();
        await SelfUpdateLogic.IsNewer("garbage", "8.0.6-S33").Should().BeFalse();
        await SelfUpdateLogic.IsNewer("8.0.6-S33", "0.0.0").Should().BeFalse();
        await SelfUpdateLogic.IsNewer(null, null).Should().BeFalse();
    }

    [Test]
    public async Task ParseLatestRelease_TagAssetsDigest()
    {
        var json = """
        {"tag_name":"8.0.6-S33","assets":[
          {"name":"SaeidN-windows-64.zip","browser_download_url":"https://example.test/x.zip","size":12345,"digest":"sha256:ABCDEF"},
          {"name":"SaeidN-windows-arm64.zip","browser_download_url":"https://example.test/a.zip","size":999,"digest":null}
        ]}
        """;
        var release = SelfUpdateLogic.ParseLatestRelease(json);
        await release!.Tag.Should().BeEqualTo("8.0.6-S33");
        var x64 = release.PickAsset(arm64: false);
        await x64!.Size.Should().BeEqualTo(12345L);
        await x64.Sha256.Should().BeEqualTo("abcdef");
        await release.PickAsset(arm64: true)!.Name
            .Should().BeEqualTo("SaeidN-windows-arm64.zip");
        await (SelfUpdateLogic.ParseLatestRelease("junk") == null).Should().BeTrue();
        await (SelfUpdateLogic.ParseLatestRelease("{}") == null).Should().BeTrue();
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(),
            "saeidn-selfupdate-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string MakeZip(string dir, params (string Entry, string Content)[] files)
    {
        var zipPath = Path.Combine(dir, "update.zip");
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var (entry, content) in files)
        {
            var zipEntry = archive.CreateEntry(entry);
            using var writer = new StreamWriter(zipEntry.Open());
            writer.Write(content);
        }
        return zipPath;
    }

    [Test]
    public async Task VerifyZip_SizeAndDigestMustMatch()
    {
        var dir = TempDir();
        try
        {
            var zip = MakeZip(dir, ("SaeidN-windows-64/SaeidN.exe", "new"));
            var size = new FileInfo(zip).Length;
            string sha;
            using (var stream = File.OpenRead(zip))
            {
                sha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            }
            await (SelfUpdateLogic.VerifyZip(zip, size, sha) == null).Should().BeTrue();
            await (SelfUpdateLogic.VerifyZip(zip, size + 1, sha) != null).Should().BeTrue();
            await (SelfUpdateLogic.VerifyZip(zip, size, new string('0', 64)) != null)
                .Should().BeTrue();
            // Unverifiable (no digest/size) is refused, never applied.
            await (SelfUpdateLogic.VerifyZip(zip, size, null) != null).Should().BeTrue();
            await (SelfUpdateLogic.VerifyZip(zip, 0, sha) != null).Should().BeTrue();
            await (SelfUpdateLogic.VerifyZip(
                Path.Combine(dir, "missing.zip"), size, sha) != null).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ProtectedPaths_UserDataNeverOverwritten()
    {
        await SelfUpdateLogic.IsProtectedPath("guiConfigs/guiNDB.db").Should().BeTrue();
        await SelfUpdateLogic.IsProtectedPath("guiConfigs/guiNConfig.json").Should().BeTrue();
        await SelfUpdateLogic.IsProtectedPath("guiBackups/backup.zip").Should().BeTrue();
        await SelfUpdateLogic.IsProtectedPath("guiNDB.db").Should().BeTrue();
        await SelfUpdateLogic.IsProtectedPath("SaeidN.exe").Should().BeFalse();
        await SelfUpdateLogic.IsProtectedPath("bin/xray/xray.exe").Should().BeFalse();
    }

    [Test]
    public async Task PlanApply_StripsTopFolderSkipsProtectedRejectsTraversal()
    {
        var error = SelfUpdateLogic.PlanApply(
            ["SaeidN-windows-64/SaeidN.exe", "SaeidN-windows-64/AmazTool.exe",
             "SaeidN-windows-64/guiConfigs/guiNDB.db",
             "SaeidN-windows-64/bin/xray/xray.exe"],
            out var plan);
        await (error == null).Should().BeTrue();
        await plan.Count.Should().BeEqualTo(3);
        await plan.Any(t => t.RelativePath.Contains("guiNDB")).Should().BeFalse();

        var traversal = SelfUpdateLogic.PlanApply(
            ["SaeidN-windows-64/SaeidN.exe", "SaeidN-windows-64/AmazTool.exe",
             "SaeidN-windows-64/../evil.exe"],
            out _);
        await (traversal != null).Should().BeTrue();

        var missingApp = SelfUpdateLogic.PlanApply(
            ["SaeidN-windows-64/readme.txt"], out _);
        await (missingApp != null).Should().BeTrue();
    }

    [Test]
    public async Task ApplyUpdate_BacksUpPreviousAndPreservesSettings()
    {
        var dir = TempDir();
        try
        {
            var install = Path.Combine(dir, "install");
            Directory.CreateDirectory(Path.Combine(install, "guiConfigs"));
            Directory.CreateDirectory(Path.Combine(install, "bin", "xray"));
            await File.WriteAllTextAsync(Path.Combine(install, "SaeidN.exe"), "old-app");
            await File.WriteAllTextAsync(
                Path.Combine(install, "guiConfigs", "guiNDB.db"), "my-configs");
            await File.WriteAllTextAsync(
                Path.Combine(install, "bin", "xray", "xray.exe"), "old-core");

            var zip = MakeZip(dir,
                ("SaeidN-windows-64/SaeidN.exe", "new-app"),
                ("SaeidN-windows-64/AmazTool.exe", "new-updater"),
                ("SaeidN-windows-64/bin/xray/xray.exe", "new-core"),
                ("SaeidN-windows-64/guiConfigs/guiNDB.db", "EVIL-OVERWRITE"));
            var backup = Path.Combine(dir, "backup");
            var result = SelfUpdateLogic.ApplyUpdate(zip, install, backup);

            await result.Success.Should().BeTrue();
            await (await File.ReadAllTextAsync(Path.Combine(install, "SaeidN.exe")))
                .Should().BeEqualTo("new-app");
            await (await File.ReadAllTextAsync(
                    Path.Combine(install, "bin", "xray", "xray.exe")))
                .Should().BeEqualTo("new-core");
            // Settings untouched even though the zip tried.
            await (await File.ReadAllTextAsync(
                    Path.Combine(install, "guiConfigs", "guiNDB.db")))
                .Should().BeEqualTo("my-configs");
            // Previous version kept for rollback.
            await (await File.ReadAllTextAsync(Path.Combine(backup, "SaeidN.exe")))
                .Should().BeEqualTo("old-app");

            // Manual rollback restores the old app/core and removes
            // files the update added.
            var rollbackError = SelfUpdateLogic.RollbackFromBackup(install, backup);
            await (rollbackError == null).Should().BeTrue();
            await (await File.ReadAllTextAsync(Path.Combine(install, "SaeidN.exe")))
                .Should().BeEqualTo("old-app");
            await File.Exists(Path.Combine(install, "AmazTool.exe")).Should().BeFalse();
            await (await File.ReadAllTextAsync(
                    Path.Combine(install, "guiConfigs", "guiNDB.db")))
                .Should().BeEqualTo("my-configs");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task Manifest_RoundTrips()
    {
        var manifest = new SelfUpdateLogic.UpdateManifest
        {
            ZipPath = @"C:\temp\update.zip",
            Size = 42,
            Sha256 = "abc",
            Tag = "8.0.6-S33",
            InstallDir = @"C:\SaeidN",
            BackupDir = @"C:\SaeidN\guiBackups\before",
            WasAdministrator = true,
            TunWasOn = true,
        };
        var parsed = SelfUpdateLogic.UpdateManifest.FromJson(manifest.ToJson());
        await parsed!.Tag.Should().BeEqualTo("8.0.6-S33");
        await parsed.WasAdministrator.Should().BeTrue();
        await parsed.TunWasOn.Should().BeTrue();
        await (SelfUpdateLogic.UpdateManifest.FromJson("junk") == null).Should().BeTrue();
    }

    // S35 regression (S33->S34 silent failure): the updater launch
    // must carry two separate arguments, and AmazTool must also
    // understand the single-argument form the broken launcher made.
    [Test]
    public async Task UpdaterLaunch_ArgumentListAndLegacySingleArg()
    {
        var info = SelfUpdateLogic.CreateUpdaterStartInfo(
            @"C:\Saeid N\guiTemps\AmazTool-update.exe",
            @"C:\Saeid N\guiTemps\SaeidN-update-8.0.6-S35.json",
            @"C:\Saeid N");
        await info.ArgumentList.Count.Should().BeEqualTo(2);
        await info.ArgumentList[0].Should().BeEqualTo("selfupdate");
        await info.ArgumentList[1]
            .Should().BeEqualTo(@"C:\Saeid N\guiTemps\SaeidN-update-8.0.6-S35.json");
        await info.UseShellExecute.Should().BeFalse();

        var legacy = SelfUpdateLogic.NormalizeUpdaterArgs(
            [@"selfupdate C:\Saeid N\guiTemps\SaeidN-update-8.0.6-S34.json"]);
        await legacy.Length.Should().BeEqualTo(2);
        await legacy[0].Should().BeEqualTo("selfupdate");
        await legacy[1]
            .Should().BeEqualTo(@"C:\Saeid N\guiTemps\SaeidN-update-8.0.6-S34.json");

        var normal = SelfUpdateLogic.NormalizeUpdaterArgs(["selfupdate", "m.json"]);
        await normal.Length.Should().BeEqualTo(2);
        var other = SelfUpdateLogic.NormalizeUpdaterArgs(["rebootas"]);
        await other.Length.Should().BeEqualTo(1);
    }

    [Test]
    public async Task ApplyUpdate_LockedFileRenamedAside()
    {
        var dir = TempDir();
        try
        {
            var install = Path.Combine(dir, "install");
            Directory.CreateDirectory(Path.Combine(install, "bin", "xray"));
            await File.WriteAllTextAsync(Path.Combine(install, "SaeidN.exe"), "old-app");
            var corePath = Path.Combine(install, "bin", "xray", "xray.exe");
            await File.WriteAllTextAsync(corePath, "old-core");

            var zip = MakeZip(dir,
                ("SaeidN-windows-64/SaeidN.exe", "new-app"),
                ("SaeidN-windows-64/AmazTool.exe", "new-updater"),
                ("SaeidN-windows-64/bin/xray/xray.exe", "new-core"));

            // Hold the core like a running orphan core: readable and
            // copyable, but not overwritable in place.
            using var locked = new FileStream(
                corePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var result = SelfUpdateLogic.ApplyUpdate(
                zip, install, Path.Combine(dir, "backup"));
            await result.Success.Should().BeTrue();
            await (await File.ReadAllTextAsync(corePath)).Should().BeEqualTo("new-core");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
