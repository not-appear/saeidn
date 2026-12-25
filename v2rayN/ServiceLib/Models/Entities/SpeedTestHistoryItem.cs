namespace ServiceLib.Models.Entities;

// SaeidN S32: one row of the in-app download+upload speed test
// (Speed Test window). Stored in guiNDB.db so backup/restore carries
// the history like delay results, and rows stay comparable after the
// config itself is renamed, moved or deleted: the full config spec
// (share URI, or the Custom config file content) is snapshotted in
// FullSpec at test time. That makes this table as sensitive as the
// profile table itself — it holds credentials, like a backup does.
public class SpeedTestHistoryItem
{
    [PrimaryKey]
    public string Id { get; set; } = string.Empty;

    // Unix seconds (UTC) when the test of this config finished.
    public long TestedAt { get; set; }

    public string IndexId { get; set; } = string.Empty;
    public string Remarks { get; set; } = string.Empty;
    public string SubId { get; set; } = string.Empty;
    public string SubRemarks { get; set; } = string.Empty;
    public string ConfigType { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public int Port { get; set; }
    public string Network { get; set; } = string.Empty;
    public string StreamSecurity { get; set; } = string.Empty;
    public string Sni { get; set; } = string.Empty;

    // Full config snapshot: share URI when the protocol has one, the
    // Custom config file content for Custom profiles, otherwise a
    // key=value spec list. See SpeedTestLogic.FullSpec.
    public string FullSpec { get; set; } = string.Empty;

    // -1 / 0 when not measured (failed or skipped).
    public int PingMs { get; set; } = -1;
    public double DownloadMbps { get; set; }
    public double UploadMbps { get; set; }
    public long DownloadBytes { get; set; }
    public long UploadBytes { get; set; }

    // SaeidN S33: the connected (underlying, non-tunnel) network at
    // test time — "Wi-Fi (SSID)", "Ethernet", "Mobile broadband", …
    // Empty on pre-S33 rows. History can be filtered by it.
    public string ConnectedNetwork { get; set; } = string.Empty;

    public string ExitIp { get; set; } = string.Empty;
    public string Isp { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;

    // "OK", or why there is no measurement ("⚠ Decoy222", "Failed: …",
    // "Stopped", …). Failed rows are kept too: a config that died is
    // part of the comparison.
    public string Status { get; set; } = string.Empty;
}
