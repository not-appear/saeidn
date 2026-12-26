using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace SaeidN.SelfUpdate;

// SaeidN S33: full in-app self-update. This file is deliberately
// BCL-only and is link-compiled into AmazTool (the standalone
// updater that runs while SaeidN itself is closed), so the exact
// same verification / apply / rollback code is unit-tested here and
// executed there. Nothing in this file may reference ServiceLib.
//
// Safety contract:
//  - the zip's size AND sha256 (from the GitHub release asset
//    digest) are verified before anything is touched, and again by
//    AmazTool before applying;
//  - user data is never overwritten: guiConfigs (guiNDB.db,
//    guiNConfig.json), guiBackups, guiLogs, guiTemps and binConfigs
//    entries are skipped even if a zip somehow contains them;
//  - every overwritten file is first copied to a previous-version
//    backup folder; any failure mid-apply rolls back (new files
//    removed, backups restored) and the old version is relaunched;
//  - path traversal entries abort the whole update.
public static class SelfUpdateLogic
{
    public const string RepoOwner = "not-appear";
    public const string RepoName = "saeidn";
    public const string LatestReleaseApiUrl =
        "https://api.github.com/repos/not-appear/saeidn/releases/latest";

    // S35 fix (S33->S34 failure): the updater must be launched with
    // a real argument LIST. S33 passed one pre-quoted string
    // (selfupdate "<manifest>") through a helper that quoted the
    // whole string again, so Windows delivered ONE argument
    // (selfupdate <manifest>), AmazTool fell into its legacy
    // upgrade path, waited 5 s, found no such file and closed —
    // the app stayed on the old version. ArgumentList quoting is
    // handled by .NET per argument, spaces included.
    public static ProcessStartInfo CreateUpdaterStartInfo(
        string updaterPath, string manifestPath, string workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = updaterPath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = false,
        };
        startInfo.ArgumentList.Add("selfupdate");
        startInfo.ArgumentList.Add(manifestPath);
        return startInfo;
    }

    // Defensive parse in AmazTool: also accept the single-argument
    // form the broken S33/S34 launcher produced
    // ("selfupdate <manifest path>"), so a new AmazTool launched
    // the old way still applies the update instead of silently
    // doing nothing.
    public static string[] NormalizeUpdaterArgs(string[] args)
    {
        if (args.Length == 1)
        {
            var single = args[0].Trim();
            const string command = "selfupdate";
            if (single.Length > command.Length
                && single.StartsWith(command, StringComparison.OrdinalIgnoreCase)
                && char.IsWhiteSpace(single[command.Length]))
            {
                var manifest = single[command.Length..].Trim().Trim('"');
                if (manifest.Length > 0)
                {
                    return [command, manifest];
                }
            }
        }
        return args;
    }

    public sealed record ReleaseAsset(
        string Name, string DownloadUrl, long Size, string? Sha256);

    public sealed record LatestRelease(string Tag, IReadOnlyList<ReleaseAsset> Assets)
    {
        public ReleaseAsset? PickAsset(bool arm64)
        {
            var wanted = arm64 ? "SaeidN-windows-arm64.zip" : "SaeidN-windows-64.zip";
            return Assets.FirstOrDefault(t =>
                t.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        }
    }

    // Parse the GitHub "latest release" API JSON. Asset digest is
    // "sha256:<hex>" when GitHub provides it.
    public static LatestRelease? ParseLatestRelease(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("tag_name", out var tagEl)
                || tagEl.GetString() is not { Length: > 0 } tag)
            {
                return null;
            }
            var assets = new List<ReleaseAsset>();
            if (root.TryGetProperty("assets", out var assetsEl)
                && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    var name = GetString(asset, "name");
                    var url = GetString(asset, "browser_download_url");
                    if (name == null || url == null)
                    {
                        continue;
                    }
                    var size = asset.TryGetProperty("size", out var sizeEl)
                               && sizeEl.TryGetInt64(out var sizeValue)
                        ? sizeValue
                        : 0;
                    var digest = GetString(asset, "digest");
                    var sha = digest != null
                              && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                        ? digest["sha256:".Length..].Trim().ToLowerInvariant()
                        : null;
                    assets.Add(new ReleaseAsset(name, url, size, sha));
                }
            }
            return new LatestRelease(tag, assets);
        }
        catch
        {
            return null;
        }
    }

    private static string? GetString(JsonElement obj, string key)
        => obj.ValueKind == JsonValueKind.Object
           && obj.TryGetProperty(key, out var value)
           && value.ValueKind == JsonValueKind.String
           && value.GetString() is { Length: > 0 } text
            ? text
            : null;

    // Version compare for x.y.z-S<n> (and plain x.y.z): numeric base
    // first, then the S/P revision (a bare base ranks below any
    // revision of itself, matching SemanticVersion in ServiceLib).
    public static bool IsNewer(string? current, string? candidate)
    {
        if (!TryParseVersion(current, out var cur)
            || !TryParseVersion(candidate, out var next))
        {
            return false;
        }
        return Compare(cur, next) < 0;
    }

    public static int CompareVersions(string? left, string? right)
    {
        var okLeft = TryParseVersion(left, out var l);
        var okRight = TryParseVersion(right, out var r);
        if (!okLeft && !okRight)
        {
            return 0;
        }
        if (!okLeft)
        {
            return -1;
        }
        if (!okRight)
        {
            return 1;
        }
        return Compare(l, r);
    }

    private readonly record struct ParsedVersion(int Major, int Minor, int Patch, int Revision);

    private static int Compare(ParsedVersion left, ParsedVersion right)
    {
        var cmp = left.Major.CompareTo(right.Major);
        if (cmp != 0) return cmp;
        cmp = left.Minor.CompareTo(right.Minor);
        if (cmp != 0) return cmp;
        cmp = left.Patch.CompareTo(right.Patch);
        if (cmp != 0) return cmp;
        return left.Revision.CompareTo(right.Revision);
    }

    private static bool TryParseVersion(string? text, out ParsedVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var span = text.Trim().TrimStart('v', 'V');
        var revision = -1;
        var dash = span.IndexOf('-');
        if (dash >= 0)
        {
            var suffix = span[(dash + 1)..];
            span = span[..dash];
            if (suffix.Length > 1
                && (suffix[0] is 'S' or 's' or 'P' or 'p')
                && int.TryParse(suffix[1..], out var rev))
            {
                revision = rev;
            }
            else
            {
                // Unknown prerelease suffix: rank below the bare base.
                revision = -2;
            }
        }
        var parts = span.Split('.');
        if (parts.Length is < 2 or > 4)
        {
            return false;
        }
        var numbers = new int[3];
        for (var i = 0; i < Math.Min(parts.Length, 3); i++)
        {
            if (!int.TryParse(parts[i], out numbers[i]))
            {
                return false;
            }
        }
        if (numbers.All(t => t == 0))
        {
            return false;
        }
        version = new ParsedVersion(numbers[0], numbers[1], numbers[2], revision);
        return true;
    }

    // Verify a downloaded zip against the release asset's size and
    // sha256 digest. Both must be present and match — an unverifiable
    // download is never applied.
    public static string? VerifyZip(string path, long expectedSize, string? expectedSha256)
    {
        if (!File.Exists(path))
        {
            return "Update file is missing.";
        }
        if (expectedSize <= 0)
        {
            return "Release asset has no size; refusing to apply an unverified update.";
        }
        var actualSize = new FileInfo(path).Length;
        if (actualSize != expectedSize)
        {
            return $"Update size mismatch ({actualSize} != {expectedSize}); nothing was changed.";
        }
        if (string.IsNullOrWhiteSpace(expectedSha256))
        {
            return "Release asset has no sha256 digest; refusing to apply an unverified update.";
        }
        using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        return hash.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase)
            ? null
            : "Update sha256 mismatch; nothing was changed.";
    }

    // User-data paths (relative to the install folder, '/'-separated)
    // that an update must never overwrite or delete.
    private static readonly string[] ProtectedPrefixes =
        ["guiConfigs/", "guiBackups/", "guiLogs/", "guiTemps/", "binConfigs/"];

    private static readonly string[] ProtectedFiles =
        ["guiNDB.db", "guiNConfig.json"];

    public static bool IsProtectedPath(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        if (ProtectedPrefixes.Any(prefix =>
                normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        var fileName = normalized.Split('/').LastOrDefault() ?? string.Empty;
        return ProtectedFiles.Any(name =>
            fileName.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    // One file the update would write, relative to the install folder.
    public sealed record PlannedFile(string EntryName, string RelativePath);

    // Validate zip entries and plan the apply: strip the single top
    // folder (SaeidN-windows-64/…), reject traversal, skip protected
    // user data and directory entries, require the app + updater
    // executables to be present. Returns an error string, or null
    // with the plan filled.
    public static string? PlanApply(
        IReadOnlyList<string> entryNames, out List<PlannedFile> plan)
    {
        plan = [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entryNames)
        {
            var normalized = entry.Replace('\\', '/');
            if (normalized.EndsWith('/') || normalized.Length == 0)
            {
                continue;
            }
            var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                // Files at the zip root are not part of the package
                // layout; ignore rather than guess.
                continue;
            }
            var relative = string.Join("/", parts[1..]);
            if (parts.Any(t => t is ".." or ".")
                || Path.IsPathRooted(relative))
            {
                return $"Update zip contains an unsafe path ({entry}); nothing was changed.";
            }
            if (IsProtectedPath(relative))
            {
                continue;
            }
            if (seen.Add(relative))
            {
                plan.Add(new PlannedFile(entry, relative));
            }
        }
        var hasApp = plan.Any(t =>
            t.RelativePath.Equals("SaeidN.exe", StringComparison.OrdinalIgnoreCase));
        var hasUpdater = plan.Any(t =>
            t.RelativePath.Equals("AmazTool.exe", StringComparison.OrdinalIgnoreCase));
        if (!hasApp || !hasUpdater)
        {
            return "Update zip does not contain SaeidN.exe/AmazTool.exe; nothing was changed.";
        }
        return null;
    }

    public sealed record ApplyResult(bool Success, string Message, string BackupDir);

    // Apply a verified zip over installDir with a previous-version
    // backup and full rollback on any failure. The caller (AmazTool)
    // has already waited for SaeidN to exit; cores are stopped by the
    // app before it exits, so bin/ files are not locked.
    public static ApplyResult ApplyUpdate(
        string zipPath, string installDir, string backupDir,
        Action<string>? log = null)
    {
        void Log(string text) => log?.Invoke(text);
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var entryNames = archive.Entries.Select(t => t.FullName).ToList();
            var planError = PlanApply(entryNames, out var plan);
            if (planError != null)
            {
                return new ApplyResult(false, planError, backupDir);
            }
            var entriesByName = archive.Entries
                .GroupBy(t => t.FullName)
                .ToDictionary(g => g.Key, g => g.First());

            Directory.CreateDirectory(backupDir);
            var overwritten = new List<string>();
            var added = new List<string>();
            try
            {
                // 1) Back up everything that will be overwritten.
                foreach (var file in plan)
                {
                    var target = Path.Combine(installDir,
                        file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(target))
                    {
                        var backupPath = Path.Combine(backupDir,
                            file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                        CopyWithSharing(target, backupPath);
                        overwritten.Add(file.RelativePath);
                    }
                    else
                    {
                        added.Add(file.RelativePath);
                    }
                }
                // Manifest of the backup, for a manual rollback too.
                File.WriteAllLines(Path.Combine(backupDir, "rollback-manifest.txt"),
                    overwritten.Select(t => $"restore {t}")
                        .Concat(added.Select(t => $"delete {t}")));

                // 2) Extract (including bin/: cores update with the app).
                foreach (var file in plan)
                {
                    var target = Path.Combine(installDir,
                        file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    ExtractWithRetry(entriesByName[file.EntryName], target);
                    Log(file.RelativePath);
                }
            }
            catch (Exception ex)
            {
                Log($"Apply failed ({ex.Message}); rolling back…");
                var rollbackError = Rollback(installDir, backupDir, overwritten, added);
                return new ApplyResult(false,
                    rollbackError == null
                        ? $"Update failed and was rolled back: {ex.Message}"
                        : $"Update failed ({ex.Message}); rollback incomplete: {rollbackError}",
                    backupDir);
            }
            return new ApplyResult(true,
                $"Updated {plan.Count} files; previous version kept in {backupDir}.",
                backupDir);
        }
        catch (Exception ex)
        {
            return new ApplyResult(false,
                $"Update failed before applying anything: {ex.Message}", backupDir);
        }
    }

    // Restore a previous-version backup created by ApplyUpdate.
    public static string? RollbackFromBackup(string installDir, string backupDir)
    {
        var manifestPath = Path.Combine(backupDir, "rollback-manifest.txt");
        if (!File.Exists(manifestPath))
        {
            return "No rollback manifest in the backup folder.";
        }
        var overwritten = new List<string>();
        var added = new List<string>();
        foreach (var line in File.ReadAllLines(manifestPath))
        {
            if (line.StartsWith("restore ", StringComparison.Ordinal))
            {
                overwritten.Add(line["restore ".Length..]);
            }
            else if (line.StartsWith("delete ", StringComparison.Ordinal))
            {
                added.Add(line["delete ".Length..]);
            }
        }
        return Rollback(installDir, backupDir, overwritten, added);
    }

    private static string? Rollback(
        string installDir, string backupDir,
        List<string> overwritten, List<string> added)
    {
        var errors = new List<string>();
        foreach (var relative in added)
        {
            try
            {
                var target = Path.Combine(installDir,
                    relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(target))
                {
                    File.Delete(target);
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{relative}: {ex.Message}");
            }
        }
        foreach (var relative in overwritten)
        {
            try
            {
                var backupPath = Path.Combine(backupDir,
                    relative.Replace('/', Path.DirectorySeparatorChar));
                var target = Path.Combine(installDir,
                    relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(backupPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    CopyWithSharing(backupPath, target);
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{relative}: {ex.Message}");
            }
        }
        return errors.Count == 0 ? null : string.Join("; ", errors);
    }

    // Copy even when the source is a running executable/core:
    // open it sharing read/write/delete instead of File.Copy's
    // stricter defaults, so backing up a locked bin/ file works.
    private static void CopyWithSharing(string source, string destination)
    {
        using var input = new FileStream(source, FileMode.Open,
            FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(destination, FileMode.Create,
            FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    private static void ExtractWithRetry(ZipArchiveEntry entry, string target)
    {
        // A just-exited core (or an orphan core still in the tray)
        // may hold a bin/ file. Retry briefly, then rename the
        // locked file aside — Windows allows renaming a running
        // executable — and extract fresh; the renamed copy is
        // deleted best-effort (a leftover *.saeidn-old-* file is
        // harmless and swept on the next update).
        Exception? last = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                entry.ExtractToFile(target, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                Thread.Sleep(500 * (attempt + 1));
            }
        }
        if (File.Exists(target))
        {
            var aside = target + ".saeidn-old-" + Guid.NewGuid().ToString("N")[..8];
            File.Move(target, aside);
            try
            {
                entry.ExtractToFile(target, overwrite: false);
            }
            catch
            {
                // Put the original back so rollback sees a whole file.
                try { File.Move(aside, target); } catch { }
                throw;
            }
            try { File.Delete(aside); } catch { }
            return;
        }
        throw last ?? new IOException($"Could not write {target}");
    }

    // The manifest SaeidN hands to AmazTool for one self-update.
    public sealed class UpdateManifest
    {
        public string ZipPath { get; set; } = string.Empty;
        public long Size { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public string InstallDir { get; set; } = string.Empty;
        public string BackupDir { get; set; } = string.Empty;
        public string ExeName { get; set; } = "SaeidN.exe";
        public int AppProcessId { get; set; }
        public bool WasAdministrator { get; set; }
        public bool TunWasOn { get; set; }

        // Hand-written JSON: reflection-based serialization is
        // disabled in the trimmed publish.
        public string ToJson()
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString(nameof(ZipPath), ZipPath);
                writer.WriteNumber(nameof(Size), Size);
                writer.WriteString(nameof(Sha256), Sha256);
                writer.WriteString(nameof(Tag), Tag);
                writer.WriteString(nameof(InstallDir), InstallDir);
                writer.WriteString(nameof(BackupDir), BackupDir);
                writer.WriteString(nameof(ExeName), ExeName);
                writer.WriteNumber(nameof(AppProcessId), AppProcessId);
                writer.WriteBoolean(nameof(WasAdministrator), WasAdministrator);
                writer.WriteBoolean(nameof(TunWasOn), TunWasOn);
                writer.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }

        public static UpdateManifest? FromJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }
                return new UpdateManifest
                {
                    ZipPath = GetString(root, nameof(ZipPath)) ?? string.Empty,
                    Size = root.TryGetProperty(nameof(Size), out var size)
                           && size.TryGetInt64(out var sizeValue) ? sizeValue : 0,
                    Sha256 = GetString(root, nameof(Sha256)) ?? string.Empty,
                    Tag = GetString(root, nameof(Tag)) ?? string.Empty,
                    InstallDir = GetString(root, nameof(InstallDir)) ?? string.Empty,
                    BackupDir = GetString(root, nameof(BackupDir)) ?? string.Empty,
                    ExeName = GetString(root, nameof(ExeName)) ?? "SaeidN.exe",
                    AppProcessId = root.TryGetProperty(nameof(AppProcessId), out var pid)
                                   && pid.TryGetInt32(out var pidValue) ? pidValue : 0,
                    WasAdministrator = root.TryGetProperty(nameof(WasAdministrator), out var admin)
                                       && admin.ValueKind == JsonValueKind.True,
                    TunWasOn = root.TryGetProperty(nameof(TunWasOn), out var tun)
                               && tun.ValueKind == JsonValueKind.True,
                };
            }
            catch
            {
                return null;
            }
        }
    }
}
