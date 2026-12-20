namespace ServiceLib.Models.Entities;

public class SubItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    // SaeidN S12: true while this pinned group is the selected one, so
    // the chip can highlight. Display only, never stored or serialized.
    private bool _isPinnedActive;

    [Ignore]
    [JsonIgnore]
    public bool IsPinnedActive
    {
        get => _isPinnedActive;
        set
        {
            if (_isPinnedActive == value)
            {
                return;
            }
            _isPinnedActive = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPinnedActive)));
        }
    }

    [PrimaryKey]
    public string Id { get; set; }

    public string Remarks { get; set; }

    public ESubItemType SubItemType { get; set; }

    public string Url { get; set; }

    public string MoreUrl { get; set; }

    public bool Enabled { get; set; } = true;

    public string UserAgent { get; set; } = string.Empty;

    public string? RequestHeaders { get; set; }

    public int Sort { get; set; }

    public string? Filter { get; set; }

    public int AutoUpdateInterval { get; set; }

    public long UpdateTime { get; set; }

    public string? ConvertTarget { get; set; }

    public string? PrevProfile { get; set; }

    public string? NextProfile { get; set; }

    public int? PreSocksPort { get; set; }

    public string? Memo { get; set; }

    public ECoreType? CustomCoreType { get; set; }

    public string? OverrideAddress { get; set; }

    public int? OverridePort { get; set; }

    public string? PreResolver { get; set; }

    // SaeidN: pinned groups stay visible as chips beside the group selector.
    public bool Pinned { get; set; }

    // SaeidN S9: mirror/fallback URLs for this subscription (comma or
    // newline separated), tried when the primary URL fails or returns
    // garbage. Unlike MoreUrl (extra profiles appended), a mirror is an
    // alternate source of the same subscription.
    public string? MirrorUrl { get; set; }

    // SaeidN S9: last-good update cache. LastSuccessTime is unix seconds
    // of the last update that imported profiles (or confirmed the content
    // unchanged); LastContentHash lets an unchanged response skip the
    // re-import; LastFailureReason is the most recent failure, cleared on
    // success; LastProfileCount is how many profiles the last good
    // update brought.
    public long LastSuccessTime { get; set; }

    public string? LastContentHash { get; set; }

    public string? LastFailureReason { get; set; }

    public int LastProfileCount { get; set; }

    // SaeidN: number of servers in this group, filled by the group selector; not stored.
    // S19: notifies, so a count refreshed in place after a subscription
    // add/update reaches the dropdown and the top box without a restart
    // (new subs showed 0 until the app was reopened).
    private int _serverCount;

    [Ignore]
    [JsonIgnore]
    public int ServerCount
    {
        get => _serverCount;
        set
        {
            if (_serverCount == value)
            {
                return;
            }
            _serverCount = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ServerCount)));
        }
    }
}
