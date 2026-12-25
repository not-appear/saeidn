namespace ServiceLib.Services.SpeedTest;

// SaeidN S32: the in-app download+upload speed test (Ookla-like, short).
// Pure logic only — endpoints, caps, the data/time estimate shown
// before anything runs, Mbps maths, exit-IP parsing and the full-spec
// snapshot — so the rules are unit-tested without a core or network.
// The runner is OoklaSpeedTester; history is SpeedTestHistoryItem.
//
// Measurement shape (per config, sequential, user-initiated only):
// a short-lived test core on its own port (the running connection is
// never touched), ping, exit IP/ISP/country, then ~4 s download and
// ~3 s upload against Cloudflare's speed endpoints (the same
// __down/__up the existing download test already uses), 4 parallel
// streams each way, hard byte caps so a very fast config cannot eat
// unbounded data.
public static class SpeedTestLogic
{
    public const string DownloadUrl = "https://speed.cloudflare.com/__down?bytes=99999999";
    public const string UploadUrl = "https://speed.cloudflare.com/__up";

    public const int ParallelStreams = 4;
    public static readonly TimeSpan DownloadDuration = TimeSpan.FromSeconds(4);
    public static readonly TimeSpan UploadDuration = TimeSpan.FromSeconds(3);

    // Hard caps per config, whichever comes first (time or bytes).
    public const long DownloadCapBytes = 60L * 1024 * 1024;
    public const long UploadCapBytes = 30L * 1024 * 1024;

    // Core start + ping + IP lookup + down + up, for the estimate.
    public const int EstimatedSecondsPerConfig = 10;

    public static long WorstCaseBytesPerConfig => DownloadCapBytes + UploadCapBytes;

    public sealed record Estimate(int Count, long WorstCaseBytes, TimeSpan WorstCaseTime)
    {
        public string Describe() =>
            $"{Count} config(s), one by one. About {EstimatedSecondsPerConfig} s each " +
            $"(up to ~{FormatDuration(WorstCaseTime)} total). " +
            $"Data: up to ~{FormatBytes(WorstCaseBytes)} in the worst case " +
            $"({FormatBytes(WorstCaseBytesPerConfig)} per config at most; " +
            "a slow config uses far less). You can stop at any time; " +
            "finished results are kept.";
    }

    public static Estimate EstimateFor(int count)
    {
        count = Math.Max(count, 0);
        return new Estimate(
            count,
            WorstCaseBytesPerConfig * count,
            TimeSpan.FromSeconds((long)EstimatedSecondsPerConfig * count));
    }

    public static double Mbps(long bytes, TimeSpan elapsed)
        => bytes <= 0 || elapsed <= TimeSpan.Zero
            ? 0
            : bytes * 8.0 / elapsed.TotalSeconds / 1_000_000.0;

    public static string FormatMbps(double mbps)
        => mbps <= 0 ? "—" : mbps >= 100 ? $"{mbps:0}" : $"{mbps:0.0}";

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }
        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:0} KB";
        }
        if (bytes < 1024L * 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024):0} MB";
        }
        return $"{bytes / (1024.0 * 1024 * 1024):0.0} GB";
    }

    public static string FormatDuration(TimeSpan span)
    {
        if (span.TotalMinutes < 1)
        {
            return $"{Math.Max(1, (int)Math.Round(span.TotalSeconds))} s";
        }
        if (span.TotalHours < 1)
        {
            return $"{span.TotalMinutes:0} min";
        }
        return $"{span.TotalHours:0.0} h";
    }

    // Why this config cannot be speed-tested here, or null when it can.
    // Mirrors the delay test: guarded Decoy222 never launches a core,
    // spoofable Decoy222 needs administrator (WinDivert). Aether needs
    // its own session core with a different lifecycle; it is reported
    // plainly instead of being measured wrong.
    public static string? UnsupportedReason(ProfileItem profile, bool isAdministrator)
    {
        if (Decoy222Logic.IsUnsupportedHere(profile))
        {
            return Decoy222Logic.UnsupportedTestText;
        }
        if (!isAdministrator && Decoy222Logic.IsSpoofableHere(profile))
        {
            return Decoy222Logic.AdminTestText;
        }
        if (profile.ConfigType == EConfigType.Aether)
        {
            return "Aether: not speed-tested yet";
        }
        if (profile.ConfigType == EConfigType.Custom
            && AppManager.Instance.GetCoreType(profile, profile.ConfigType)
                is ECoreType.mihomo or ECoreType.concord or ECoreType.sing_box)
        {
            // Same limit as the Custom delay test: the inbound injector
            // only prepares Xray JSON custom configs.
            return "Custom (non-Xray): not speed-testable";
        }
        return null;
    }

    public sealed record ExitInfo(string Ip, string Isp, string Country);

    // Parse whichever IP-API shape the configured endpoint returns
    // (api.ip.sb/geoip, api.ipapi.is, api.internetdata.io, ip-api…):
    // ip / country / ISP-or-organization, searched by key name at any
    // depth so a provider change does not blank the history columns.
    public static ExitInfo? ParseExitInfo(string? json)
    {
        if (json.IsNullOrEmpty())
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
            var ip = FindString(root, "ip", "clientIp", "ip_addr", "query");
            if (ip.IsNullOrEmpty())
            {
                return null;
            }
            var country = FindString(root,
                "country", "country_name", "country_code", "countryCode");
            // Top level first (ip.sb / ip-api), then ipapi.is's nested
            // company.name before asn.org — a generic nested search
            // would find asn.org first and label the ASN as the ISP.
            var isp = FindTopString(root,
                "isp", "organization", "org", "as_name", "asname");
            if (isp.IsNullOrEmpty())
            {
                isp = FindNestedString(root, "company", "name")
                      ?? FindNestedString(root, "asn", "org")
                      ?? FindNestedString(root, "asn", "name")
                      ?? FindString(root, "isp", "organization");
            }
            return new ExitInfo(ip!, isp ?? string.Empty, country ?? string.Empty);
        }
        catch
        {
            return null;
        }
    }

    private static string? FindTopString(JsonElement obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (obj.TryGetProperty(key, out var value)
                && value.ValueKind == JsonValueKind.String
                && value.GetString().IsNotEmpty())
            {
                return value.GetString();
            }
        }
        return null;
    }

    private static string? FindString(JsonElement obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (obj.TryGetProperty(key, out var value)
                && value.ValueKind == JsonValueKind.String
                && value.GetString().IsNotEmpty())
            {
                return value.GetString();
            }
        }
        // One level down (location.country_code and friends).
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            foreach (var key in keys)
            {
                if (prop.Value.TryGetProperty(key, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && value.GetString().IsNotEmpty())
                {
                    return value.GetString();
                }
            }
        }
        return null;
    }

    private static string? FindNestedString(JsonElement obj, string parent, string key)
        => obj.TryGetProperty(parent, out var value)
           && value.ValueKind == JsonValueKind.Object
           && value.TryGetProperty(key, out var inner)
           && inner.ValueKind == JsonValueKind.String
           && inner.GetString().IsNotEmpty()
            ? inner.GetString()
            : null;

    // The full config snapshot stored with a result, so history rows
    // stay comparable (and re-importable) after the config changes:
    // the share URI when the protocol has one, the Custom config file
    // content for Custom profiles, else every spec field as key=value.
    public static string FullSpec(ProfileItem profile, string? customFileContent = null)
    {
        if (profile.ConfigType is EConfigType.Custom or EConfigType.Outbound
            && customFileContent.IsNotEmpty())
        {
            const int cap = 200_000;
            return customFileContent!.Length <= cap
                ? customFileContent
                : customFileContent[..cap] + "\n… (truncated)";
        }
        var uri = FmtHandler.GetShareUri(profile);
        if (uri.IsNotEmpty())
        {
            return uri!;
        }
        var transport = profile.GetTransportExtra();
        var lines = new List<string>
        {
            $"type={profile.ConfigType}",
            $"remarks={profile.Remarks}",
            $"address={profile.Address}",
            $"port={profile.Port}",
            $"network={profile.Network}",
            $"security={profile.StreamSecurity}",
            $"sni={profile.Sni}",
            $"host={transport.Host}",
            $"path={transport.Path}",
            $"username={profile.Username}",
            $"password={profile.Password}",
            $"dialMode={profile.DialMode}",
            $"protoExtra={profile.ProtoExtra}",
            $"transportExtra={profile.TransportExtra}",
        };
        return string.Join("\n", lines);
    }

    public static SpeedTestHistoryItem NewHistoryRow(
        ProfileItem profile, string subRemarks, string? customFileContent = null)
        => new()
        {
            Id = Guid.NewGuid().ToString("N"),
            TestedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            IndexId = profile.IndexId ?? string.Empty,
            Remarks = profile.Remarks ?? string.Empty,
            SubId = profile.Subid ?? string.Empty,
            SubRemarks = subRemarks ?? string.Empty,
            ConfigType = profile.ConfigType.ToString(),
            Address = profile.Address ?? string.Empty,
            Port = profile.Port,
            Network = profile.Network ?? string.Empty,
            StreamSecurity = profile.StreamSecurity ?? string.Empty,
            Sni = profile.Sni ?? string.Empty,
            FullSpec = FullSpec(profile, customFileContent),
            Status = "OK",
        };
}
