using System.Diagnostics;
using SaeidN.SelfUpdate;

namespace AmazTool;

// SaeidN S33: apply a verified self-update handed over by SaeidN
// itself (manifest JSON). Waits for SaeidN to exit on its own (the
// core/TUN were already stopped cleanly by the app; nothing is
// killed until a long timeout), re-verifies size+sha256, applies
// with a previous-version backup and rollback on failure
// (SelfUpdateLogic, shared + unit-tested), then relaunches SaeidN —
// elevated when it was running as administrator, so TUN/SNI keep
// working. Settings in guiConfigs are never touched.
internal static class SelfUpdate
{
    public static void Run(string manifestPath)
    {
        var logLines = new List<string>();
        void Log(string text)
        {
            Console.WriteLine(text);
            logLines.Add($"{DateTime.Now:yyyy/MM/dd HH:mm:ss} {text}");
        }

        SelfUpdateLogic.UpdateManifest? manifest = null;
        try
        {
            manifest = SelfUpdateLogic.UpdateManifest.FromJson(
                File.ReadAllText(manifestPath));
            if (manifest == null
                || string.IsNullOrWhiteSpace(manifest.ZipPath)
                || string.IsNullOrWhiteSpace(manifest.InstallDir))
            {
                Log("Self-update manifest is invalid; nothing was changed.");
                return;
            }

            Log($"Updating SaeidN to {manifest.Tag}…");
            if (manifest.TunWasOn)
            {
                Log("TUN was on; it was stopped cleanly and will come " +
                    "back with the relaunched app (settings untouched).");
            }

            WaitForAppExit(manifest.AppProcessId, Log);

            var verifyError = SelfUpdateLogic.VerifyZip(
                manifest.ZipPath, manifest.Size, manifest.Sha256);
            if (verifyError != null)
            {
                Log(verifyError);
                Relaunch(manifest, Log);
                return;
            }

            var result = SelfUpdateLogic.ApplyUpdate(
                manifest.ZipPath, manifest.InstallDir, manifest.BackupDir, Log);
            Log(result.Message);
            if (!result.Success)
            {
                Log("Relaunching the previous version.");
                Relaunch(manifest, Log);
                return;
            }

            if (!Relaunch(manifest, Log))
            {
                Log("The updated app did not start; rolling back…");
                var rollbackError = SelfUpdateLogic.RollbackFromBackup(
                    manifest.InstallDir, manifest.BackupDir);
                Log(rollbackError == null
                    ? "Rolled back to the previous version."
                    : $"Rollback incomplete: {rollbackError}");
                Relaunch(manifest, Log);
            }
        }
        catch (Exception ex)
        {
            Log($"Self-update failed: {ex.Message}");
            if (manifest != null)
            {
                Relaunch(manifest, Log);
            }
        }
        finally
        {
            try
            {
                var logDir = manifest != null
                    ? Path.Combine(manifest.InstallDir, "guiLogs")
                    : Utils.StartupPath();
                Directory.CreateDirectory(logDir);
                File.AppendAllLines(
                    Path.Combine(logDir, "self-update.log"), logLines);
            }
            catch
            {
                // Logging must never break the update.
            }
        }
    }

    private static void WaitForAppExit(int processId, Action<string> log)
    {
        if (processId <= 0)
        {
            Thread.Sleep(2000);
            return;
        }
        Process? process = null;
        try
        {
            process = Process.GetProcessById(processId);
        }
        catch
        {
            return; // Already exited.
        }
        using (process)
        {
            if (process.WaitForExit(30_000))
            {
                return;
            }
            log("SaeidN did not exit in time; closing it to apply the update.");
            try
            {
                process.Kill(entireProcessTree: false);
                process.WaitForExit(10_000);
            }
            catch (Exception ex)
            {
                log($"Could not close SaeidN: {ex.Message}");
            }
        }
    }

    private static bool Relaunch(
        SelfUpdateLogic.UpdateManifest manifest, Action<string> log)
    {
        var exePath = Path.Combine(manifest.InstallDir, manifest.ExeName);
        if (!File.Exists(exePath))
        {
            log($"Cannot relaunch: {exePath} is missing.");
            return false;
        }
        try
        {
            var startInfo = new ProcessStartInfo
            {
                UseShellExecute = true,
                FileName = exePath,
                WorkingDirectory = manifest.InstallDir,
            };
            if (manifest.WasAdministrator && OperatingSystem.IsWindows())
            {
                // Keep the elevation TUN/SNI need; Windows shows its
                // normal UAC prompt.
                startInfo.Verb = "runas";
            }
            using var process = Process.Start(startInfo);
            if (process == null)
            {
                return false;
            }
            // Give it a moment; an instant exit means a broken build.
            Thread.Sleep(2500);
            if (process.HasExited && process.ExitCode != 0)
            {
                log($"Relaunched app exited immediately ({process.ExitCode}).");
                return false;
            }
            log("SaeidN relaunched.");
            return true;
        }
        catch (Exception ex)
        {
            log($"Relaunch failed: {ex.Message}");
            return false;
        }
    }
}
