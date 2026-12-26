namespace ServiceLib.Services.SelfUpdate;

// SaeidN S33: full in-app self-update against Saeid's own repo
// (not-appear/saeidn, /releases/latest). One click: check, download
// with progress, verify size+sha256, validate the zip layout — and
// only then stop the core, hand a manifest to a copy of AmazTool
// (so AmazTool.exe itself can be replaced), exit, and let AmazTool
// apply with a previous-version backup + rollback and relaunch.
// Settings (guiConfigs/guiNDB.db/guiNConfig.json) are never touched,
// so TUN/routing/active config come back exactly as they were; if
// SaeidN was running as administrator (TUN/SNI), AmazTool relaunches
// it elevated. The running core is not stopped until the verified
// update is ready to apply, and any failure before that point
// aborts cleanly with the app and connection untouched.
//
// Chicken-and-egg: S33 itself arrives via the old updater/manual
// download; this flow works from S33 onward.
public sealed class SelfUpdateService(Config config)
{
    private static readonly string _tag = "SelfUpdateService";
    private readonly Config _config = config;

    public sealed record CheckResult(
        bool HasUpdate, string Message,
        SelfUpdateLogic.LatestRelease? Release = null,
        SelfUpdateLogic.ReleaseAsset? Asset = null);

    public async Task<CheckResult> CheckAsync(CancellationToken ct = default)
    {
        var current = Utils.GetVersionInfo();
        using var downloadService = await DownloadService.CreateDownloadServiceWithCheck(
            _config.CheckUpdateItem.UpdateViaProxy);
        var json = await downloadService.TryDownloadString(
            SelfUpdateLogic.LatestReleaseApiUrl, ct);
        var release = SelfUpdateLogic.ParseLatestRelease(json);
        if (release == null)
        {
            return new CheckResult(false,
                "Could not read the latest SaeidN release from GitHub.");
        }
        if (!SelfUpdateLogic.IsNewer(current, release.Tag))
        {
            return new CheckResult(false,
                $"SaeidN {current} is the latest version.", release);
        }
        var arm64 = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        var asset = release.PickAsset(arm64);
        if (asset == null)
        {
            return new CheckResult(false,
                $"SaeidN {release.Tag} is available, but it has no " +
                $"{(arm64 ? "arm64" : "x64")} Windows package.", release);
        }
        return new CheckResult(true,
            $"SaeidN {release.Tag} is available (you have {current}).",
            release, asset);
    }

    public sealed record StageResult(string? Error, string? ManifestPath);

    // Download + verify + write the manifest. With launchUpdater the
    // core is stopped and AmazTool launched (caller then exits the
    // app); without it, nothing is disturbed yet — update-all uses
    // that to finish the cores first and launch the app update last
    // via LaunchUpdater. Error != null means nothing was applied.
    public async Task<StageResult> DownloadVerifyAndStageAsync(
        SelfUpdateLogic.LatestRelease release,
        SelfUpdateLogic.ReleaseAsset asset,
        Action<double, string> onProgress,
        bool launchUpdater = true,
        CancellationToken ct = default)
    {
        var zipPath = Utils.GetTempPath($"SaeidN-update-{release.Tag}.zip");
        var partPath = zipPath + ".part";
        try
        {
            onProgress(0, $"Downloading SaeidN {release.Tag}…");
            using (var downloadService = await DownloadService.CreateDownloadServiceWithCheck(
                       _config.CheckUpdateItem.UpdateViaProxy))
            using (var client = new HttpClient(downloadService.Handler, disposeHandler: false)
                   {
                       Timeout = Timeout.InfiniteTimeSpan,
                   })
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("SaeidN self-update");
                using var response = await client.GetAsync(asset.DownloadUrl,
                    HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? asset.Size;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = File.Create(partPath);
                var buffer = new byte[128 * 1024];
                long downloaded = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                    downloaded += read;
                    var percent = total > 0 ? downloaded * 100.0 / total : 0;
                    onProgress(percent,
                        $"Downloading SaeidN {release.Tag}… {percent:0}% " +
                        $"({SpeedTestLogic.FormatBytes(downloaded)} / {SpeedTestLogic.FormatBytes(total)})");
                }
            }
            if (File.Exists(zipPath))
            {
                File.Delete(zipPath);
            }
            File.Move(partPath, zipPath);

            onProgress(100, "Verifying download (size + sha256)…");
            var verifyError = SelfUpdateLogic.VerifyZip(zipPath, asset.Size, asset.Sha256);
            if (verifyError != null)
            {
                return new StageResult(verifyError, null);
            }
            var planError = ValidateZipLayout(zipPath);
            if (planError != null)
            {
                return new StageResult(planError, null);
            }

            // Verified and ready: only now disturb anything.
            onProgress(100, launchUpdater
                ? "Verified. Restarting into the update…"
                : "SaeidN update verified; it will install after the cores.");
            await ConfigTextHandler.SaveConfig();
            if (launchUpdater)
            {
                // Stop the core cleanly (TUN device removed by the
                // normal stop path) before handing over to AmazTool.
                await CoreManager.Instance.CoreStop();
            }

            var manifest = new SelfUpdateLogic.UpdateManifest
            {
                ZipPath = zipPath,
                Size = asset.Size,
                Sha256 = asset.Sha256 ?? string.Empty,
                Tag = release.Tag,
                InstallDir = Utils.GetBaseDirectory(),
                BackupDir = Utils.GetBackupPath(
                    $"self-update-before-{release.Tag}-" +
                    $"{DateTime.Now:yyyyMMdd-HHmmss}"),
                ExeName = Path.GetFileName(Utils.GetExePath()),
                AppProcessId = Environment.ProcessId,
                WasAdministrator = Utils.IsAdministrator(),
                TunWasOn = _config.TunModeItem.EnableTun,
            };
            var manifestPath = Utils.GetTempPath($"SaeidN-update-{release.Tag}.json");
            await File.WriteAllTextAsync(manifestPath, manifest.ToJson(), ct);
            if (!launchUpdater)
            {
                return new StageResult(null, manifestPath);
            }
            var launchError = LaunchUpdater(manifestPath);
            return new StageResult(launchError, manifestPath);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDelete(partPath);
            return new StageResult("Update cancelled; nothing was changed.", null);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            TryDelete(partPath);
            return new StageResult(
                $"Update failed before applying anything: {ex.Message}", null);
        }
    }

    // Launch a copy of AmazTool from guiTemps (so the installed
    // AmazTool.exe can be replaced by the update itself) with the
    // staged manifest. Caller exits the app right after.
    public static string? LaunchUpdater(string manifestPath)
    {
        var amazToolSource = Utils.GetBaseDirectory(Utils.GetExeName("AmazTool"));
        if (!File.Exists(amazToolSource))
        {
            return "AmazTool.exe is missing; the verified update cannot " +
                   "be applied automatically.";
        }
        try
        {
            var amazToolCopy = Utils.GetTempPath(Utils.GetExeName("AmazTool-update"));
            File.Copy(amazToolSource, amazToolCopy, overwrite: true);
            // S35: launch with a real argument list. The S33/S34
            // launcher passed one pre-quoted string through a
            // helper that quoted it again, so AmazTool received a
            // single argument, never entered self-update mode, and
            // the app silently stayed on the old version.
            using var process = System.Diagnostics.Process.Start(
                SelfUpdateLogic.CreateUpdaterStartInfo(
                    amazToolCopy, manifestPath, Utils.GetBaseDirectory()));
            return process == null
                ? "Could not start the updater; nothing was changed."
                : null;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return $"Could not start the updater: {ex.Message}";
        }
    }

    private static string? ValidateZipLayout(string zipPath)
    {
        try
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(zipPath);
            return SelfUpdateLogic.PlanApply(
                archive.Entries.Select(t => t.FullName).ToList(), out _);
        }
        catch (Exception ex)
        {
            return $"Update zip could not be opened: {ex.Message}";
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // A leftover .part in guiTemps is harmless.
        }
    }
}
