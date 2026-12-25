namespace ServiceLib.Models.Dto;

public partial class ProfileItemModel : ReactiveObject
{
    // SaeidN S11: reactive, so smart select / auto-fallback moving the
    // active marker updates the grid row without a full list refresh.
    [Reactive]
    public partial bool IsActive { get; set; }

    // SaeidN S28: starred (Favorites). Reactive so the star button
    // flips in place without a list refresh.
    [Reactive]
    public partial bool IsFavorite { get; set; }

    // SaeidN S33: this config has speed-test history ("Speed" mark
    // in the list; its context menu opens that history).
    [Reactive]
    public partial bool HasSpeedTest { get; set; }
    public string IndexId { get; set; }
    public EConfigType ConfigType { get; set; }
    public string Remarks { get; set; }
    public string Address { get; set; }
    public int Port { get; set; }
    public string Network { get; set; }
    public string StreamSecurity { get; set; }
    public string Subid { get; set; }
    public string SubRemarks { get; set; }
    public string DialMode { get; set; }

    // SaeidN S28/S31: Decoy222 (SNI spoofing) badge in the list.
    // IsDecoy222 = cannot connect on Windows (Custom/raw, guard);
    // IsSpoofable = standard config that connects via sing-box tls.spoof.
    public bool IsDecoy222 { get; set; }
    public bool IsSpoofable { get; set; }

    public string ConfigTypeDisplay => IsSpoofable ? $"{ConfigType} · SNI"
        : IsDecoy222 ? $"{ConfigType} ⚠" : ConfigType.ToString();

    public string? DecoyToolTip => IsSpoofable ? Decoy222Logic.SpoofBadgeToolTip
        : IsDecoy222 ? Decoy222Logic.BadgeToolTip : null;

    public string DecoyBadgeText => IsSpoofable
        ? Decoy222Logic.SpoofBadgeText : Decoy222Logic.BadgeText;
    public int Sort { get; set; }

    [Reactive]
    public partial int Delay { get; set; }

    public decimal Speed { get; set; }

    [Reactive]
    public partial string DelayVal { get; set; }

    [Reactive]
    public partial string SpeedVal { get; set; }

    [Reactive]
    public partial string IpInfo { get; set; }

    [Reactive]
    public partial string TodayUp { get; set; }

    [Reactive]
    public partial string TodayDown { get; set; }

    [Reactive]
    public partial string TotalUp { get; set; }

    [Reactive]
    public partial string TotalDown { get; set; }

    public string GetSummary()
    {
        var summary = $"[{ConfigType}] {Remarks}";
        if (!ConfigType.IsComplexType())
        {
            summary += $"({Address}:{Port})";
        }

        return summary;
    }
}
