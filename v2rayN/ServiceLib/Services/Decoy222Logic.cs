namespace ServiceLib.Services;

// SaeidN S28: Decoy222 guard. dialMode "Decoy222.*" (SNI spoofing with a
// decoy ClientHello) works in Xray only on Linux and Android; on
// Windows/macOS Xray refuses the whole configuration and the core fails
// to start (Saeid hit this in S27 selecting such a config: the running
// core died with it). The config data is never touched — it stays valid
// for the phone (SaeidNG) — but on this platform it is badged in the
// list, connecting to it is refused with a clear message before any
// core is stopped or started, smart select / auto-fallback skip it, and
// delay tests report it as unsupported instead of launching a core that
// cannot start.
public static class Decoy222Logic
{
    public const string BadgeText = "Decoy222 ⚠";

    public const string BadgeToolTip =
        "Decoy222 (SNI spoofing) works only on Linux/Android — Xray refuses it on Windows, so this config cannot connect here. It is kept unchanged for your phone.";

    public const string UnsupportedTestText = "⚠ Decoy222";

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

    public static bool IsUnsupportedHere(ProfileItem? profile)
        => IsUnsupportedPlatform() && ProfileUsesDecoy222(profile);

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
            if (ProfileUsesDecoy222(profile))
            {
                return profile;
            }
        }
        if (ProfileUsesDecoy222(context.Node))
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
