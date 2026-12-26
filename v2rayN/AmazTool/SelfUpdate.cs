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
        var (success, logPath) = RunInner(manifestPath);
        if (!success)
        {
            // S35: a failed update must never vanish silently (the
            // S33->S34 failure closed in seconds with no trace the
            // user could see). Keep the window open with the log
            // location until he presses a key.
            Console.WriteLine();
            Console.WriteLine("SaeidN update did NOT complete; the previous version was kept.");
            if (logPath != null)
            {
                Console.WriteLine($"Diagnostic log: {logPath}");
            }
            if (!Console.IsInputRedirected)
            {
                Console.WriteLine("Press any key to close this window…");
                try { Console.ReadKey(intercept: true); } catch { }
            }
        }
    }

    private static (bool Success, string? LogPath) RunInner(string manifestPath)
    {
        var logLines = new List<string>();
        string? logPath = null;
        void Log(string text)
        {
            Console.WriteLine(text);
            var line = $"{DateTime.Now:yyyy/MM/dd HH:mm:ss} {text}";
            logLines.Add(line);
            // Flush incrementally so the log survives even if this
            // window is closed mid-update.
            if (logPath != null)
            {
                try { File.AppendAllLines(logPath, [line]); } catch { }
            }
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
                return (false, logPath);
            }

            try
            {
                var logDir = Path.Combine(manifest.InstallDir, "guiLogs");
                Directory.CreateDirectory(logDir);
                logPath = Path.Combine(logDir, "self-update.log");
                File.AppendAllLines(logPath, logLines);
                logLines.Clear();
            }
            catch
            {
                logPath = null; // Logging must never break the update.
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
                return (false, logPath);
            }

            var result = SelfUpdateLogic.ApplyUpdate(
                manifest.ZipPath, manifest.InstallDir, manifest.BackupDir, Log);
            Log(result.Message);
            if (!result.Success)
            {
                Log("Relaunching the previous version.");
                Relaunch(manifest, Log);
                return (false, logPath);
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
                return (false, logPath);
            }
            return (true, logPath);
        }
        catch (Exception ex)
        {
            Log($"Self-update failed: {ex}");
            if (manifest != null)
            {
                Relaunch(manifest, Log);
            }
            return (false, logPath);
        }
        finally
        {
            if (logPath == null && logLines.Count > 0)
            {
                try
                {
                    var logDir = manifest != null
                        ? Path.Combine(manifest.InstallDir, "guiLogs")
                        : Utils.StartupPath();
                    Directory.CreateDirectory(logDir);
                    logPath = Path.Combine(logDir, "self-update.log");
                    File.AppendAllLines(logPath, logLines);
                }
                catch
                {
                    // Logging must never break the update.
                }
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
