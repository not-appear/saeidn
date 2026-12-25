namespace ServiceLib.Services.SpeedTest;

// SaeidN S32, S33 parity with SaeidNG 2.4.7.12: the in-app
// download+upload speed test (Ookla-like, short). Pure logic only —
// endpoints, caps, Mbps maths, composite score, date/network labels,
// exit-IP parsing and the full-spec snapshot — so the rules are
// unit-tested without a core or network.
// The runner is OoklaSpeedTester; history is SpeedTestHistoryItem.
//
// Measurement shape (per config, sequential, user-initiated only):
// a short-lived test core on its own port (the running connection is
// never touched), ping, exit IP/ISP/country, then 4.5 s download and
// 6 s upload against Cloudflare's speed endpoints (LibreSpeed as a
// no-bytes fallback), 4 parallel streams each way, hard byte caps so
// a very fast config cannot eat unbounded data. No estimate sentence
// is shown (S33, like the phone); a batch still asks first.
public static class SpeedTestLogic
{
    public const string DownloadUrl = "https://speed.cloudflare.com/__down?bytes=99999999";
    public const string UploadUrl = "https://speed.cloudflare.com/__up";

    public const int ParallelStreams = 4;
    // S33: lengthened like the phone (was 4 s / 3 s). Upload gets the
    // longer window: at high ping the first bytes land late, and a
    // short window measured mostly ramp-up (or nothing at all).
    public static readonly TimeSpan DownloadDuration = TimeSpan.FromSeconds(4.5);
    public static readonly TimeSpan UploadDuration = TimeSpan.FromSeconds(6);

    // Hard caps per config, whichever comes first (time or bytes),
    // scaled with the longer windows (was 60 / 30 MB).
    public const long DownloadCapBytes = 75L * 1024 * 1024;
    public const long UploadCapBytes = 45L * 1024 * 1024;

    // Grace after the window ends for an in-flight slice to finish
    // and be counted, instead of the deadline killing it uncounted
    // (the phone's high-ping "Upload failed" bug).
    public static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(2);

    // Core start + ping + IP lookup + down + up (batch pacing only;
    // no estimate text is shown to the user since S33).
    public const int EstimatedSecondsPerConfig = 14;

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

    // S33 "Best overall" composite score (same formula as the
    // phone): 55% download + 30% upload, log-scaled to 500 Mbps,
    // + 15% ping quality. 0..100; a failed/empty measurement scores
    // 0 so failures sort last.
    public const string ScoreFormulaCaption =
        "Best overall score = 100 × (0.55·ln(1+down)/ln(501) + " +
        "0.30·ln(1+up)/ln(501) + 0.15/(1+ping/100)) — down/up in Mbps, ping in ms.";

    public static double CompositeScore(double downloadMbps, double uploadMbps, int pingMs)
    {
        if (downloadMbps <= 0)
        {
            return 0;
        }
        var down = Math.Log(1 + Math.Max(downloadMbps, 0)) / Math.Log(501);
        var up = Math.Log(1 + Math.Max(uploadMbps, 0)) / Math.Log(501);
        var ping = pingMs > 0 ? 1.0 / (1 + pingMs / 100.0) : 0;
        return 100 * (0.55 * down + 0.30 * up + 0.15 * ping);
    }

    public static string FormatScore(double score)
        => score <= 0 ? "—" : $"{score:0}";

    // S33: dates as yyyy/MM/dd (like the phone), local time.
    public static string FormatDate(long unixSeconds)
        => DateTimeOffset.FromUnixTimeSeconds(unixSeconds)
            .LocalDateTime.ToString("yyyy/MM/dd HH:mm:ss");

    // S33 upload counting: bytes are counted in small slices as each
    // slice is written, never only when a whole request completes.
    // The first slice is smaller still, so a high-ping config gets
    // countable bytes moving before the window can end.
    public const int UploadFirstSliceBytes = 16 * 1024;
    public const int UploadSliceBytes = 64 * 1024;

    public static int UploadSliceSize(long alreadyWritten)
        => alreadyWritten <= 0 ? UploadFirstSliceBytes : UploadSliceBytes;

    // Connected-network label (S33). Pure: the caller reads the
    // interface type/name and, for Wi-Fi, the SSID if readable.
    public static string NetworkLabel(string? interfaceType, string? name, string? ssid)
    {
        var type = (interfaceType ?? string.Empty).Trim();
        if (type.Equals("Wireless80211", StringComparison.OrdinalIgnoreCase)
            || type.Equals("WiFi", StringComparison.OrdinalIgnoreCase)
            || type.Equals("Wifi", StringComparison.OrdinalIgnoreCase))
        {
            return ssid.IsNotEmpty() ? $"Wi-Fi ({ssid!.Trim()})" : "Wi-Fi";
        }
        if (type.Contains("Ethernet", StringComparison.OrdinalIgnoreCase))
        {
            return "Ethernet";
        }
        if (type.StartsWith("Wwan", StringComparison.OrdinalIgnoreCase)
            || type.Contains("MobileBroadband", StringComparison.OrdinalIgnoreCase))
        {
            return "Mobile broadband";
        }
        if (type.Equals("Ppp", StringComparison.OrdinalIgnoreCase))
        {
            return name.IsNotEmpty() ? $"PPP ({name!.Trim()})" : "PPP";
        }
        if (type.IsNullOrEmpty() || type.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return "Unknown";
        }
        return name.IsNotEmpty() ? $"{type} ({name!.Trim()})" : type;
    }

    // Parse the SSID out of `netsh wlan show interfaces` output
    // (the "SSID" line; "BSSID" must not match). Null when unreadable
    // (no Wi-Fi, location permission off, localized label changed).
    public static string? ParseNetshSsid(string? output)
    {
        if (output.IsNullOrEmpty())
        {
            return null;
        }
        foreach (var line in output!.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("SSID", StringComparison.OrdinalIgnoreCase)
                && !trimmed.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
            {
                var colon = trimmed.IndexOf(':');
                if (colon >= 0)
                {
                    var ssid = trimmed[(colon + 1)..].Trim();
                    return ssid.IsNotEmpty() ? ssid : null;
                }
            }
        }
        return null;
    }

    // LibreSpeed fallback (S33): used only when a Cloudflare phase
    // moved no bytes at all. The public server list is fetched
    // through the same tunnel; the first usable server wins.
    public const string LibreSpeedServersUrl =
        "https://librespeed.org/backend-servers/servers.json";

    public sealed record LibreSpeedEndpoints(string DownloadUrl, string UploadUrl);

    public static LibreSpeedEndpoints? ParseLibreSpeedServers(string? json)
    {
        if (json.IsNullOrEmpty())
        {
            return null;
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }
            foreach (var server in doc.RootElement.EnumerateArray())
            {
                var baseUrl = FindTopString(server, "server")?.TrimEnd('/');
                var dl = FindTopString(server, "dlURL");
                var ul = FindTopString(server, "ulURL");
                if (baseUrl.IsNotEmpty() && dl.IsNotEmpty() && ul.IsNotEmpty()
                    && baseUrl!.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    return new LibreSpeedEndpoints(
                        $"{baseUrl}/{dl!.TrimStart('/')}?ckSize=100",
                        $"{baseUrl}/{ul!.TrimStart('/')}");
                }
            }
        }
        catch
        {
            // fall through
        }
        return null;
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
