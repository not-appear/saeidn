namespace ServiceLib.Services;

// SaeidN S28: Decoy222 guard. dialMode "Decoy222.*" (SNI spoofing with a
// decoy ClientHello) works in Xray only on Linux and Android; on
// Windows/macOS Xray refuses the whole configuration and the core fails
// to start (Saeid hit this in S27 selecting such a config: the running
// core died with it).
//
// SaeidN S31: standard Decoy222 configs (VLESS/Trojan, TLS, ws/httpupgrade/
// raw/grpc, decoy SNI in the dialMode) now CONNECT on Windows through
// sing-box instead: the bundled sing-box 1.14.10 has native
// tls.spoof/spoof_method (WinDivert packet injection, like BPB VPN), so
// such a profile is routed to sing-box and its outbound carries
// tls.spoof = the decoy SNI, spoof_method = wrong-ack. Proxy mode only
// for now: WinDivert injection alongside a TUN tunnel can crash Windows
// (BPB ships proxy-only for the same reason), and it needs administrator.
// Custom/raw configs cannot be translated automatically, so the S28
// guard remains for them (and on macOS): badged, connect refused before
// any core is stopped, smart select / auto-fallback skip, delay tests
// report unsupported. Config data is never touched either way.
public static class Decoy222Logic
{
    public const string BadgeText = "Decoy222 ⚠";

    public const string BadgeToolTip =
        "Decoy222 (SNI spoofing) works only on Linux/Android — Xray refuses it on Windows, so this config cannot connect here. It is kept unchanged for your phone.";

    public const string SpoofBadgeText = "SNI spoof";

    public const string SpoofBadgeToolTip =
        "Decoy222 (SNI spoofing): on Windows this config connects through sing-box with a decoy SNI (proxy mode, run SaeidN as administrator; not with TUN).";

    public const string UnsupportedTestText = "⚠ Decoy222";

    public const string AdminTestText = "⚠ SNI: run as administrator";

    /// <summary>sing-box tls.spoof_method default (BPB recommends wrong-ack / wrong-md5 for Iran).</summary>
    public const string SpoofMethod = "wrong-ack";

    public static string TunMessage(string? remarks)
        => $"⚠ \"{remarks}\" uses SNI spoofing, which on Windows works in proxy mode only — "
           + "with TUN on it can crash Windows, so it was not connected and the running core was left untouched. "
           + "Turn TUN off, then connect (SaeidN must run as administrator).";

    public static string AdminMessage(string? remarks)
        => $"⚠ \"{remarks}\" uses SNI spoofing, which needs administrator rights on Windows (WinDivert). "
           + "It was not connected and the running core was left untouched. "
           + "Restart SaeidN as administrator, keep TUN off, then connect.";

    public static string UnsupportedMessage(string? remarks)
        => $"⚠ \"{remarks}\" uses Decoy222 (SNI spoofing), which works only on Linux/Android. "
           + "Xray refuses it on Windows, so it was not connected and the running core was left untouched. "
           + "The config is kept unchanged for your phone.";

    /// <summary>Xray takes Decoy222 on Linux/Android only.</summary>
    public static bool IsUnsupportedPlatform()
        => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    public static bool IsDecoy222DialMode(string? dialMode)
        => dialMode.IsNotEmpty()
           && dialMode.TrimEx().StartsWith("Decoy222", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Does this profile carry a Decoy222 dialMode — in its DialMode
    /// field, or inside a Custom/Outbound config file? File content is
    /// cached by path + length + write time, so badging a whole Custom
    /// group does not re-read every file on each refresh.
    /// </summary>
    public static bool ProfileUsesDecoy222(ProfileItem? profile)
    {
        if (profile == null)
        {
            return false;
        }
        if (IsDecoy222DialMode(profile.DialMode))
        {
            return true;
        }
        return profile.ConfigType is EConfigType.Custom or EConfigType.Outbound
               && CustomConfigUsesDecoy222(profile.Address);
    }

    /// <summary>The decoy SNI inside a dialMode "Decoy222.&lt;decoy&gt;", or null.</summary>
    public static string? TryGetDecoySni(string? dialMode)
    {
        if (!IsDecoy222DialMode(dialMode))
        {
            return null;
        }
        var value = dialMode!.TrimEx();
        var decoy = value.Length > "Decoy222".Length && value["Decoy222".Length] == '.'
            ? value[("Decoy222".Length + 1)..].Trim()
            : string.Empty;
        return IsHostname(decoy) ? decoy : null;
    }

    private static bool IsHostname(string value)
        => value.Length is > 0 and <= 253
           && value.Contains('.')
           && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.')
           && !value.StartsWith('.') && !value.EndsWith('.')
           && !value.Contains("..");

    /// <summary>
    /// A standard profile sing-box can run with tls.spoof instead of
    /// Xray's dialMode: VLESS/Trojan over TLS on a transport sing-box
    /// carries, with the decoy SNI named in the dialMode. Custom/raw
    /// configs, Reality, and decoy-less dialModes are not translatable.
    /// </summary>
    public static bool IsTranslatable(EConfigType configType, string? network,
        string? streamSecurity, string? dialMode)
        => configType is EConfigType.VLESS or EConfigType.Trojan
           && streamSecurity == Global.StreamSecurity
           && (network.IsNullOrEmpty()
               || network is nameof(ETransport.ws) or nameof(ETransport.httpupgrade)
                   or nameof(ETransport.raw) or nameof(ETransport.grpc))
           && TryGetDecoySni(dialMode) != null;

    public static bool IsTranslatable(ProfileItem? profile)
        => profile != null
           && IsTranslatable(profile.ConfigType, profile.GetNetwork(),
               profile.StreamSecurity, profile.DialMode);

    /// <summary>Translatable and on Windows, where sing-box spoof (WinDivert) runs it.</summary>
    public static bool IsSpoofableHere(ProfileItem? profile)
        => OperatingSystem.IsWindows() && IsTranslatable(profile);

    public static bool IsUnsupportedHere(ProfileItem? profile)
        => IsUnsupportedPlatform() && ProfileUsesDecoy222(profile)
           && !IsSpoofableHere(profile);

    /// <summary>
    /// First profile in a generated core config that would make Xray
    /// refuse it on this platform, or null. Covers the selected config,
    /// policy-group/chain children and prev/next hops (AllProxiesMap),
    /// custom outbound contents and ECH outbounds — any one Decoy222
    /// outbound poisons the whole generated config.
    /// </summary>
    public static ProfileItem? FindUnsupportedInContext(CoreConfigContext? context)
    {
        if (context == null || !IsUnsupportedPlatform())
        {
            return null;
        }
        foreach (var profile in context.AllProxiesMap.Values)
        {
            if (IsUnsupportedInContext(profile, context))
            {
                return profile;
            }
        }
        if (IsUnsupportedInContext(context.Node, context))
        {
            return context.Node;
        }
        foreach (var content in context.CustomOutboundContent.Values)
        {
            if (content.Contains("Decoy222", StringComparison.OrdinalIgnoreCase))
            {
                return context.Node;
            }
        }
        foreach (var ech in context.EchOutbounds)
        {
            if (ech.Outbound.ToJsonString().Contains("Decoy222", StringComparison.OrdinalIgnoreCase))
            {
                return context.Node;
            }
        }
        return null;
    }

    // A translatable Decoy222 profile is fine in a sing-box context (its
    // outbound carries tls.spoof); in an Xray context it still poisons
    // the generated config, so the guard keeps refusing it there.
    private static bool IsUnsupportedInContext(ProfileItem? profile, CoreConfigContext context)
        => ProfileUsesDecoy222(profile)
           && !(context.RunCoreType == ECoreType.sing_box && IsSpoofableHere(profile));

    /// <summary>First translatable Decoy222 profile in a context (for TUN/admin checks), or null.</summary>
    public static ProfileItem? FindSpoofableInContext(CoreConfigContext? context)
    {
        if (context == null || !OperatingSystem.IsWindows())
        {
            return null;
        }
        foreach (var profile in context.AllProxiesMap.Values)
        {
            if (IsSpoofableHere(profile))
            {
                return profile;
            }
        }
        return IsSpoofableHere(context.Node) ? context.Node : null;
    }

    private static readonly ConcurrentDictionary<string, (long Length, long WriteTicks, bool Result)>
        CustomContentCache = new();

    public static bool CustomConfigUsesDecoy222(string? address)
    {
        if (address.IsNullOrEmpty())
        {
            return false;
        }
        try
        {
            var path = Path.IsPathRooted(address) ? address : Utils.GetConfigPath(address);
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return false;
            }
            if (CustomContentCache.TryGetValue(path, out var cached)
                && cached.Length == info.Length
                && cached.WriteTicks == info.LastWriteTimeUtc.Ticks)
            {
                return cached.Result;
            }
            var result = File.ReadAllText(path)
                .Contains("Decoy222", StringComparison.OrdinalIgnoreCase);
            CustomContentCache[path] = (info.Length, info.LastWriteTimeUtc.Ticks, result);
            return result;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(CustomConfigUsesDecoy222), ex);
            return false;
        }
    }
}
