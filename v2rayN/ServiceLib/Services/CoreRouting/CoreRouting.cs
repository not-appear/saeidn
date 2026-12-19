namespace ServiceLib.Services.CoreRouting;

/// <summary>
/// SaeidN S10 (item 6): automatic protocol -&gt; core routing.
///
/// Every protocol runs on a core that can actually run it, without the user
/// having to know which core supports what:
///
///   protocol                              auto core   why
///   ------------------------------------  ---------   -----------------------------------------------
///   VLESS / VMess / Trojan / Shadowsocks  Xray        full transport set (Reality, XHTTP, ...)
///   Hysteria2 / WireGuard / MASQUE        Xray        Xray supports them; sing-box stays an override
///   SOCKS / HTTP                          Xray        plain outbounds both cores have
///   TUIC / AnyTLS / Naive                 sing-box    Xray has no such outbound at all
///   Aether                                Xray        Xray alone builds its SOCKS hop (PattN)
///   Custom / Outbound / groups            Xray        unless the user picked mihomo/Concord/sing-box
///
/// Precedence: a per-profile (or per-group) core the user picked wins, then
/// the per-protocol core from Settings, then this table. The one exception
/// is an impossible pick — TUIC on Xray, Aether on sing-box, a VLESS/XHTTP
/// profile on sing-box — which can only fail validation, so it is rerouted
/// to a core that can run it and the reason says so. mihomo/Concord are
/// never chosen automatically; they run only when the user selected them
/// (a custom Clash/YAML config).
/// </summary>
public static class CoreRouting
{
    /// <summary>The core a choice resolved to, and the human-readable reason (logged at connect).</summary>
    public sealed record CoreChoice(ECoreType Core, string Reason);

    /// <summary>Transports sing-box cannot carry; a profile on one of them belongs on Xray.</summary>
    private static readonly HashSet<string> SingboxUnsupportedTransports =
        [nameof(ETransport.kcp), nameof(ETransport.xhttp), nameof(ETransport.xdrive)];

    /// <summary>The explicit auto-routing table: preferred core per protocol, with the reason.</summary>
    public static readonly IReadOnlyDictionary<EConfigType, CoreChoice> AutoTable =
        new Dictionary<EConfigType, CoreChoice>
        {
            [EConfigType.VLESS] = new(ECoreType.Xray, "VLESS (Reality/XHTTP) runs best on Xray"),
            [EConfigType.VMess] = new(ECoreType.Xray, "VMess runs on Xray"),
            [EConfigType.Trojan] = new(ECoreType.Xray, "Trojan runs on Xray"),
            [EConfigType.Shadowsocks] = new(ECoreType.Xray, "Shadowsocks runs on Xray"),
            [EConfigType.Hysteria2] = new(ECoreType.Xray, "Xray supports Hysteria2 (sing-box via override)"),
            [EConfigType.WireGuard] = new(ECoreType.Xray, "Xray supports WireGuard (sing-box via override)"),
            [EConfigType.MASQUE] = new(ECoreType.Xray, "Xray supports MASQUE (sing-box via override)"),
            [EConfigType.SOCKS] = new(ECoreType.Xray, "SOCKS runs on Xray"),
            [EConfigType.HTTP] = new(ECoreType.Xray, "HTTP runs on Xray"),
            [EConfigType.TUIC] = new(ECoreType.sing_box, "Xray has no TUIC outbound; sing-box does"),
            [EConfigType.Anytls] = new(ECoreType.sing_box, "Xray has no AnyTLS outbound; sing-box does"),
            [EConfigType.Naive] = new(ECoreType.sing_box, "Xray has no Naive outbound; sing-box does"),
            [EConfigType.Aether] = new(ECoreType.Xray, "Aether runs through Xray alone"),
            [EConfigType.Custom] = new(ECoreType.Xray, "custom config defaults to Xray (mihomo/Concord only when selected)"),
            [EConfigType.Outbound] = new(ECoreType.Xray, "custom outbound defaults to Xray"),
            [EConfigType.PolicyGroup] = new(ECoreType.Xray, "group defaults to Xray unless a member needs sing-box"),
            [EConfigType.ProxyChain] = new(ECoreType.Xray, "chain defaults to Xray unless a hop needs sing-box"),
        };

    /// <summary>The auto core for a protocol with no user pick at all.</summary>
    public static CoreChoice AutoFor(EConfigType configType)
    {
        return AutoTable.TryGetValue(configType, out var choice)
            ? choice
            : new CoreChoice(ECoreType.Xray, $"{configType} defaults to Xray");
    }

    /// <summary>
    /// Whether <paramref name="core" /> can run <paramref name="configType" /> on
    /// <paramref name="network" /> at all. Only Xray/sing-box are judged; a core the
    /// user explicitly selected for a custom config (mihomo/Concord/...) is theirs.
    /// </summary>
    public static bool CanRun(ECoreType core, EConfigType configType, string? network = null)
    {
        switch (core)
        {
            case ECoreType.Xray:
                return configType.IsComplexType() || Global.XraySupportConfigType.Contains(configType);
            case ECoreType.sing_box:
                if (configType.IsComplexType())
                {
                    return true;
                }
                if (!Global.SingboxSupportConfigType.Contains(configType))
                {
                    return false;
                }
                return network.IsNullOrEmpty() || !SingboxUnsupportedTransports.Contains(network);
            default:
                return true;
        }
    }

    /// <summary>
    /// Resolve the core for one profile: per-profile pick, then the Settings
    /// per-protocol pick, then the auto table. An impossible pick is rerouted
    /// (with the reason naming the pick it replaced); a possible pick — even a
    /// non-preferred one like Hysteria2 on sing-box — is respected as-is.
    /// </summary>
    public static CoreChoice Resolve(ECoreType? profileCore, ECoreType? settingsCore,
        EConfigType configType, string? network = null)
    {
        if (profileCore is { } picked)
        {
            return CanRun(picked, configType, network)
                ? new CoreChoice(picked, $"user picked {picked} for this profile")
                : Reroute(picked, configType, network, "profile pick");
        }

        if (settingsCore is { } fromSettings)
        {
            return CanRun(fromSettings, configType, network)
                ? new CoreChoice(fromSettings, $"Settings core for {configType} is {fromSettings}")
                : Reroute(fromSettings, configType, network, "Settings pick");
        }

        var auto = AutoFor(configType);
        return new CoreChoice(auto.Core, $"auto: {auto.Reason}");
    }

    /// <summary>
    /// Resolve the core for a group/chain with no explicit group pick from its
    /// members: sing-box when a member needs it and no member needs Xray,
    /// Xray otherwise (a mixed group keeps Xray and validation names the
    /// member it cannot run, instead of silently dropping it).
    /// </summary>
    public static CoreChoice ResolveGroup(ECoreType? groupCore, EConfigType groupType,
        IReadOnlyCollection<(EConfigType ConfigType, string? Network)> members)
    {
        if (groupCore is { } picked)
        {
            return new CoreChoice(picked, $"user picked {picked} for this group");
        }

        var needsSingbox = members.Any(m => !CanRun(ECoreType.Xray, m.ConfigType, m.Network)
                                            && CanRun(ECoreType.sing_box, m.ConfigType, m.Network));
        var needsXray = members.Any(m => !CanRun(ECoreType.sing_box, m.ConfigType, m.Network)
                                         && CanRun(ECoreType.Xray, m.ConfigType, m.Network));
        if (needsSingbox && !needsXray)
        {
            return new CoreChoice(ECoreType.sing_box,
                "auto: a group member (TUIC/AnyTLS/Naive) needs sing-box");
        }
        if (needsSingbox && needsXray)
        {
            return new CoreChoice(ECoreType.Xray,
                "auto: mixed group (members need both cores); Xray kept, validation names the rest");
        }
        return new CoreChoice(ECoreType.Xray, $"auto: {AutoFor(groupType).Reason}");
    }

    private static CoreChoice Reroute(ECoreType impossible, EConfigType configType, string? network, string source)
    {
        // The other of the Xray/sing-box pair, when it can run the profile;
        // the auto table otherwise (e.g. a legacy core value from a backup).
        var other = impossible == ECoreType.sing_box ? ECoreType.Xray : ECoreType.sing_box;
        var target = CanRun(other, configType, network) ? other : AutoFor(configType).Core;
        var transport = network.IsNotEmpty() && SingboxUnsupportedTransports.Contains(network)
            ? $" on {network}"
            : string.Empty;
        return new CoreChoice(target,
            $"auto: {impossible} cannot run {configType}{transport} ({source} rerouted to {target})");
    }
}
