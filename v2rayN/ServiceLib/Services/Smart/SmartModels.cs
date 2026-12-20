namespace ServiceLib.Services.Smart;

// SaeidN S8: smart auto-select + one-click Iran preset.
//
// This file is the pure logic: health scoring, candidate ranking, the
// anti-flap fallback policy, network fingerprinting and Iran-preset rule
// generation. It does no I/O, so it is unit-tested with synthetic data
// only. The runtime half (real tests through candidates, the periodic
// fallback monitor, applying the preset) is SmartSelectService.

/// <summary>Persisted health history of one profile (in the config JSON).</summary>
public class ProfileHealthItem
{
    public string IndexId { get; set; } = string.Empty;
    public int SuccessCount { get; set; }
    public int FailureCount { get; set; }
    public int ConsecutiveFailures { get; set; }
    public int LastDelayMs { get; set; } = -1;
    public DateTime? LastSuccessUtc { get; set; }
    public DateTime? LastFailureUtc { get; set; }
    public DateTime? LastTestUtc { get; set; }
}

/// <summary>The profile/protocol that last worked on one network.</summary>
public class NetworkMemoryItem
{
    public string Fingerprint { get; set; } = string.Empty;
    public string IndexId { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty;
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>SaeidN S8 settings, persisted in the config JSON. All default off.</summary>
public class SmartItem
{
    /// <summary>Automatic fallback monitor on/off (default off).</summary>
    public bool Enabled { get; set; }

    /// <summary>Iran preset currently applied.</summary>
    public bool IranPresetEnabled { get; set; }

    /// <summary>Routing set that was active before the Iran preset, to restore.</summary>
    public string? PreviousRoutingId { get; set; }

    /// <summary>DNS values before the Iran preset, to restore when it is turned off.</summary>
    public string? PreviousDirectDns { get; set; }
    public string? PreviousRemoteDns { get; set; }
    public string? PreviousBootstrapDns { get; set; }

    /// <summary>Last S7 diagnostics verdict: UDP families all rejected while TCP worked.</summary>
    public bool UdpBlocked { get; set; }
    public DateTime? UdpVerdictUtc { get; set; }

    /// <summary>S12 diagnostics verdict: connections reset after a few
    /// packets (packet-limit DPI suspicion).</summary>
    public bool EarlyDropSuspected { get; set; }
    public DateTime? EarlyDropVerdictUtc { get; set; }

    public List<ProfileHealthItem> Health { get; set; } = [];
    public List<NetworkMemoryItem> Networks { get; set; } = [];
}

/// <summary>One profile considered by smart select, with everything scoring needs.</summary>
public sealed record SmartCandidate(
    string IndexId,
    EConfigType ConfigType,
    string Remarks,
    int StoredDelayMs,
    ProfileHealthItem? Health);

public static class SmartLogic
{
    /// <summary>Bounded candidate test: never test more than this many at once.</summary>
    public const int MaxCandidates = 20;

    /// <summary>Health history is capped so the config JSON cannot grow with 10k+ profiles.</summary>
    public const int MaxHealthRecords = 2000;
    public const int MaxNetworkRecords = 32;

    // ---------- Health recording ----------

    public static ProfileHealthItem RecordResult(SmartItem smart, string indexId, int delayMs, DateTime nowUtc)
    {
        smart.Health ??= [];
        var item = smart.Health.FirstOrDefault(t => t.IndexId == indexId);
        if (item == null)
        {
            item = new ProfileHealthItem { IndexId = indexId };
            smart.Health.Add(item);
        }
        item.LastTestUtc = nowUtc;
        if (delayMs > 0)
        {
            item.SuccessCount++;
            item.ConsecutiveFailures = 0;
            item.LastDelayMs = delayMs;
            item.LastSuccessUtc = nowUtc;
        }
        else
        {
            item.FailureCount++;
            item.ConsecutiveFailures++;
            item.LastFailureUtc = nowUtc;
        }
        PruneHealth(smart);
        return item;
    }

    public static void PruneHealth(SmartItem smart)
    {
        smart.Health ??= [];
        if (smart.Health.Count <= MaxHealthRecords)
        {
            return;
        }
        smart.Health = smart.Health
            .OrderByDescending(t => t.LastTestUtc ?? DateTime.MinValue)
            .Take(MaxHealthRecords)
            .ToList();
    }

    public static void RememberNetwork(SmartItem smart, string fingerprint, string indexId, EConfigType type, DateTime nowUtc)
    {
        if (fingerprint.IsNullOrEmpty() || indexId.IsNullOrEmpty())
        {
            return;
        }
        smart.Networks ??= [];
        var item = smart.Networks.FirstOrDefault(t => t.Fingerprint == fingerprint);
        if (item == null)
        {
            item = new NetworkMemoryItem { Fingerprint = fingerprint };
            smart.Networks.Add(item);
        }
        item.IndexId = indexId;
        item.Protocol = type.ToString();
        item.UpdatedUtc = nowUtc;
        if (smart.Networks.Count > MaxNetworkRecords)
        {
            smart.Networks = smart.Networks.OrderByDescending(t => t.UpdatedUtc).Take(MaxNetworkRecords).ToList();
        }
    }

    // ---------- Scoring / ranking ----------

    public static bool IsUdpProtocol(EConfigType type)
        => type is EConfigType.Hysteria2 or EConfigType.TUIC or EConfigType.WireGuard;

    /// <summary>Plain TCP/TLS families an early-packet-drop DPI kills
    /// first. Reality/XHTTP remarks exempt a VLESS candidate (camouflaged).</summary>
    public static bool IsEarlyDropProne(SmartCandidate candidate)
    {
        if (candidate.ConfigType is not (EConfigType.VLESS or EConfigType.VMess or EConfigType.Trojan))
        {
            return false;
        }
        var remarks = candidate.Remarks ?? string.Empty;
        return !remarks.Contains("reality", StringComparison.OrdinalIgnoreCase)
               && !remarks.Contains("xhttp", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Higher is better. Combines the last real delay, success ratio,
    /// recency of the last success, consecutive failures, the S7 UDP
    /// verdict and the per-network memory. An untested profile scores
    /// around 0 so known-good profiles rank first but unknowns are still
    /// reachable inside the bounded candidate list.
    /// </summary>
    public static double Score(SmartCandidate candidate, DateTime nowUtc, bool udpBlocked, string? networkPreferredIndexId, string? networkPreferredProtocol, bool earlyDropSuspected = false)
    {
        double score = 0;
        var health = candidate.Health;
        var delay = health is { LastDelayMs: > 0 } ? health.LastDelayMs : candidate.StoredDelayMs;

        if (delay > 0)
        {
            // 50ms -> ~+95, 200ms -> +80, 1000ms -> 0, slower goes negative.
            score += 100.0 - Math.Min(delay, 2000) / 10.0;
        }
        else if (health != null || candidate.StoredDelayMs < 0)
        {
            // Tested before and failed (stored delay -1), or health says so.
            score -= 40;
        }

        if (health != null)
        {
            var total = health.SuccessCount + health.FailureCount;
            if (total > 0)
            {
                score += 60.0 * health.SuccessCount / total - 30.0;
            }
            score -= Math.Min(health.ConsecutiveFailures, 5) * 25.0;
            if (health.LastSuccessUtc is { } lastSuccess)
            {
                var ageHours = (nowUtc - lastSuccess).TotalHours;
                score += ageHours switch
                {
                    < 1 => 30,
                    < 24 => 20,
                    < 24 * 7 => 10,
                    _ => 0,
                };
            }
            if (health.LastFailureUtc is { } lastFailure
                && (health.LastSuccessUtc == null || lastFailure > health.LastSuccessUtc)
                && (nowUtc - lastFailure).TotalMinutes < 30)
            {
                score -= 30; // just died: do not immediately retry it
            }
        }

        if (udpBlocked && IsUdpProtocol(candidate.ConfigType))
        {
            score -= 80; // S7 verdict: UDP rejected on this network
        }
        if (earlyDropSuspected && IsEarlyDropProne(candidate))
        {
            // S12 verdict: plain TCP/TLS configs die after a few packets
            // on this network; camouflaged/UDP families rank first.
            score -= 60;
        }
        if (networkPreferredIndexId.IsNotEmpty() && candidate.IndexId == networkPreferredIndexId)
        {
            score += 50; // this exact profile worked on this network before
        }
        else if (networkPreferredProtocol.IsNotEmpty()
                 && string.Equals(candidate.ConfigType.ToString(), networkPreferredProtocol, StringComparison.OrdinalIgnoreCase))
        {
            score += 15;
        }
        return score;
    }

    /// <summary>
    /// Rank profiles and take the bounded top list for a real test.
    /// Complex/group pseudo-profiles and the currently active profile
    /// (when <paramref name="excludeIndexId"/> is set, for fallback) are
    /// left out; Custom profiles stay eligible (they are real-testable
    /// one core at a time).
    /// </summary>
    public static List<SmartCandidate> RankCandidates(
        IEnumerable<ProfileItem> profiles,
        IReadOnlyDictionary<string, int> storedDelays,
        SmartItem smart,
        DateTime nowUtc,
        string? networkFingerprint,
        string? excludeIndexId = null,
        int max = MaxCandidates)
    {
        var healthById = (smart.Health ?? [])
            .GroupBy(t => t.IndexId)
            .ToDictionary(g => g.Key, g => g.First());
        var network = (smart.Networks ?? []).FirstOrDefault(t => t.Fingerprint == networkFingerprint);
        var udpBlocked = smart.UdpBlocked
            && smart.UdpVerdictUtc is { } verdictUtc
            && (nowUtc - verdictUtc).TotalDays < 7;
        var earlyDrop = smart.EarlyDropSuspected
            && smart.EarlyDropVerdictUtc is { } earlyDropUtc
            && (nowUtc - earlyDropUtc).TotalDays < 7;

        return profiles
            .Where(p => p.IndexId.IsNotEmpty() && p.IndexId != excludeIndexId)
            .Where(p => p.ConfigType is not (EConfigType.PolicyGroup or EConfigType.ProxyChain))
            .Select(p => new SmartCandidate(
                p.IndexId,
                p.ConfigType,
                p.Remarks ?? string.Empty,
                storedDelays.TryGetValue(p.IndexId, out var d) ? d : 0,
                healthById.TryGetValue(p.IndexId, out var h) ? h : null))
            .OrderByDescending(c => Score(c, nowUtc, udpBlocked, network?.IndexId, network?.Protocol, earlyDrop))
            .ThenBy(c => c.StoredDelayMs > 0 ? c.StoredDelayMs : int.MaxValue)
            .Take(Math.Max(1, max))
            .ToList();
    }

    /// <summary>
    /// Pick the winner from real-test results (delay ms, -1 = failed):
    /// the fastest that actually carried traffic. Hysteresis: a challenger
    /// must beat the incumbent by 30ms and 20% to displace it, so smart
    /// select does not flap between near-equal profiles.
    /// </summary>
    public static string? PickWinner(IReadOnlyDictionary<string, int> realDelays, string? incumbentIndexId)
    {
        var working = realDelays.Where(t => t.Value > 0).OrderBy(t => t.Value).ToList();
        if (working.Count == 0)
        {
            return null;
        }
        var best = working[0];
        if (incumbentIndexId.IsNotEmpty()
            && best.Key != incumbentIndexId
            && realDelays.TryGetValue(incumbentIndexId, out var incumbentDelay)
            && incumbentDelay > 0
            && !(incumbentDelay - best.Value > 30 && best.Value < incumbentDelay * 0.8))
        {
            return incumbentIndexId;
        }
        return best.Key;
    }

    // ---------- Fallback policy (anti-flap) ----------

    public sealed record FallbackState(
        bool Enabled,
        bool CoreRunning,
        bool PowerEnabled,
        int ConsecutiveFailedChecks,
        DateTime? LastSwitchUtc,
        int SwitchesInLastHour);

    public const int FailedChecksBeforeSwitch = 2;
    public const int MaxSwitchesPerHour = 5;
    public static readonly TimeSpan SwitchCooldown = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Switch only when smart fallback is on, the user wants the core up,
    /// the real-traffic check failed repeatedly, and neither the cooldown
    /// nor the hourly switch cap is in the way.
    /// </summary>
    public static bool ShouldFallback(FallbackState state, DateTime nowUtc)
    {
        if (!state.Enabled || !state.PowerEnabled || !state.CoreRunning)
        {
            return false;
        }
        if (state.ConsecutiveFailedChecks < FailedChecksBeforeSwitch)
        {
            return false;
        }
        if (state.SwitchesInLastHour >= MaxSwitchesPerHour)
        {
            return false;
        }
        if (state.LastSwitchUtc is { } last && nowUtc - last < SwitchCooldown)
        {
            return false;
        }
        return true;
    }

    // ---------- Network fingerprint ----------

    /// <summary>
    /// Stable per-network key from gateway + DNS (+ SSID when the caller
    /// can get it), else the public-IP /24 (v4) or /64 (v6) prefix.
    /// Returns null when nothing identifies the network.
    /// </summary>
    public static string? NetworkFingerprint(string? gateway, string? dns, string? ssid, string? publicIp)
    {
        var parts = new[] { gateway, dns, ssid }
            .Where(t => t.IsNotEmpty())
            .Select(t => t!.Trim().ToLowerInvariant())
            .ToList();
        if (parts.Count > 0)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|", parts)));
            return "net-" + Convert.ToHexString(hash)[..16].ToLowerInvariant();
        }
        if (publicIp.IsNotEmpty() && IPAddress.TryParse(publicIp, out var ip))
        {
            var bytes = ip.GetAddressBytes();
            var keep = ip.AddressFamily == AddressFamily.InterNetwork ? 3 : 8;
            if (bytes.Length > keep)
            {
                return "ip-" + Convert.ToHexString(bytes[..keep]).ToLowerInvariant();
            }
        }
        return null;
    }

    // ---------- Iran preset ----------

    public const string IranPresetRoutingRemarks = "SaeidN ایران مستقیم (Iran preset)";

    public static bool IsIranPresetRouting(RoutingItem? item)
        => item?.Remarks == IranPresetRoutingRemarks;

    /// <summary>
    /// S15: the preset-off state. Both pre-existing sets Saeid had (the
    /// Iran preset and the phone-imported SaeidNG routing) are Iran-direct
    /// variants, so there was no "everything via tunnel" state and the
    /// preset looked permanently on. Global = all via tunnel except
    /// private/LAN (core self-protection rules are injected separately).
    /// </summary>
    public const string GlobalRoutingRemarks = "SaeidN مستقیم (پیش‌فرض)";

    public static bool IsGlobalRouting(RoutingItem? item)
        => item?.Remarks == GlobalRoutingRemarks;

    public static List<RulesItem> BuildGlobalRules() =>
    [
        new RulesItem
        {
            OutboundTag = "direct",
            Ip = ["geoip:private", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"],
            Enabled = true,
            Remarks = "SaeidN Global: private/LAN IPs direct, everything else via tunnel",
        },
        new RulesItem
        {
            OutboundTag = "direct",
            Domain = ["geosite:private"],
            Enabled = true,
            Remarks = "SaeidN Global: private domains direct",
        },
    ];

    /// <summary>
    /// S15: turning the preset off must always leave the preset routing
    /// set, even when a restored backup has no PreviousRoutingId (the S14
    /// bug: RemoveIranPreset only switched when a previous id existed, so
    /// the preset routing stayed active while the toggle showed off).
    /// Prefer the recorded previous set, then the phone-imported SaeidNG
    /// set, then any non-preset set.
    /// </summary>
    public static RoutingItem? ChooseRoutingAfterIranPresetOff(
        IReadOnlyList<RoutingItem> routings, string? previousRoutingId)
    {
        // Preset OFF means Global. The recorded previous set is only a
        // fallback for data that predates the Global set; SaeidNG (also
        // Iran-direct) must never become the silent off-state.
        return routings.FirstOrDefault(IsGlobalRouting)
            ?? routings.FirstOrDefault(t => t.Id == previousRoutingId && !IsIranPresetRouting(t))
            ?? routings.FirstOrDefault(t => !IsIranPresetRouting(t));
    }

    /// <summary>Clear dropdown label; stored Remarks (backup data) unchanged.</summary>
    public static string RoutingDisplayName(string? remarks) => remarks switch
    {
        "SaeidNG" => "SaeidNG (روتینگ گوشی، ایران مستقیم)",
        GlobalRoutingRemarks => "SaeidN مستقیم (پیش‌فرض، همه از تونل)",
        IranPresetRoutingRemarks => "SaeidN ایران مستقیم (پریست)",
        _ => remarks ?? string.Empty,
    };

    /// <summary>
    /// Curated Iranian banking / government / payment domains. Most are
    /// .ir (already direct by the TLD rule); they are listed explicitly so
    /// the preset stays correct even if a geo file is missing, and the
    /// few non-.ir ones are covered too.
    /// </summary>
    public static readonly string[] IranDirectDomains =
    [
        // Government / public services
        "gov.ir", "iran.gov.ir", "president.ir", "majlis.ir", "irangov.ir",
        "my.gov.ir", "sso.my.gov.ir", "sabteahval.ir", "ssaa.ir",
        "tax.gov.ir", "intamedia.ir", "mimt.gov.ir", "behdasht.gov.ir",
        "amar.org.ir", "cbi.ir", "bmi.ir",
        // Payment switches / PSPs
        "shaparak.ir", "sadadpsp.ir", "sep.ir", "pec.ir", "asanpardakht.ir",
        "fanavacard.ir", "irankish.ir", "mabnacard.ir", "pardakhtnovin.ir",
        "samanepay.ir", "behpardakht.com", "pay.ir", "zarinpal.com",
        // Major banks
        "bankmelli.ir", "banksepah.ir", "bankmaskan.ir",
        "bankkeshavarzi.ir", "bki.ir", "bankmellat.ir", "bankpasargad.ir",
        "parsian-bank.ir", "samanbank.ir", "sb24.ir", "tejaratbank.ir",
        "bankday.ir", "bankayandeh.ir", "karafarinbank.ir", "enbank.ir",
        "refah-bank.ir", "postbank.ir", "ttbank.ir", "bankresalat.ir",
        "qmb.ir", "bankshahr.ir", "tourismbank.ir", "sbank.ir",
        "ivbb.ir", "mehriran.ir", "sinabank.ir", "middleeastbank.ir",
        "bankkhavarmianeh.ir", "bankiranvenezuela.ir", "bankmelal.ir",
        // Telecom / large domestic services that break via foreign exit
        "mci.ir", "irancell.ir", "rightel.ir", "tci.ir", "aparat.com",
        "digikala.com", "snapp.ir", "tapsi.ir", "divar.ir", "sheypoor.com",
    ];

    /// <summary>
    /// The Iran-preset routing rules, in order: LAN/private direct, Iranian
    /// domains direct (.ir TLD + geosite category + curated bank/gov list),
    /// Iranian IPs direct; everything else falls through to the proxy
    /// (the routing set's final outbound). No catch-all rule is emitted:
    /// a port catch-all would match before IPIfNonMatch resolution and
    /// the geoip:ir rule would never fire (the PattN white_iran lesson).
    /// </summary>
    public static List<RulesItem> BuildIranPresetRules()
    {
        var bankGov = IranDirectDomains
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(d => "domain:" + d)
            .ToList();
        return
        [
            new RulesItem
            {
                OutboundTag = "direct",
                Ip = ["geoip:private", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"],
                Enabled = true,
                Remarks = "SaeidN Iran preset: private/LAN IPs direct",
            },
            new RulesItem
            {
                OutboundTag = "direct",
                Domain = ["geosite:private"],
                Enabled = true,
                Remarks = "SaeidN Iran preset: private domains direct",
            },
            new RulesItem
            {
                OutboundTag = "direct",
                Domain = bankGov,
                Enabled = true,
                Remarks = "SaeidN Iran preset: banking/government domains direct",
            },
            new RulesItem
            {
                OutboundTag = "direct",
                Domain = ["domain:ir", "geosite:category-ir"],
                Enabled = true,
                Remarks = "SaeidN Iran preset: .ir + Iranian sites direct",
            },
            new RulesItem
            {
                OutboundTag = "direct",
                Ip = ["geoip:ir"],
                Enabled = true,
                Remarks = "SaeidN Iran preset: Iranian IPs direct",
            },
        ];
    }

    /// <summary>
    /// SaeidN S11: the preset applies to Custom profiles too — the direct
    /// rules/DNS are injected into the generated copy of an Xray custom
    /// config (CustomConfigInboundInjector). Only a Custom config that
    /// runs on mihomo/Concord/sing-box (Clash YAML / sing-box JSON) cannot
    /// take them; report honestly for that shape instead of pretending.
    /// </summary>
    public static bool IranPresetAppliesTo(EConfigType type, ECoreType? coreType = null)
        => type != EConfigType.Custom
           || coreType is not (ECoreType.mihomo or ECoreType.concord or ECoreType.sing_box);

    /// <summary>Iranian resolver for direct (domestic) names: Shecan.</summary>
    public const string IranDirectDns = "178.22.122.100,185.51.200.2";

    /// <summary>
    /// Sane DNS defaults for the preset, reversibly: domestic names via an
    /// Iranian resolver (foreign resolvers get poisoned/slow answers for
    /// .ir and banks), remote/bootstrap filled only when blank. Previous
    /// values are stored in <paramref name="smart"/> for restore.
    /// </summary>
    public static void ApplyIranDns(SimpleDNSItem dns, SmartItem smart)
    {
        smart.PreviousDirectDns = dns.DirectDNS;
        smart.PreviousRemoteDns = dns.RemoteDNS;
        smart.PreviousBootstrapDns = dns.BootstrapDNS;
        dns.DirectDNS = IranDirectDns;
        if (dns.RemoteDNS.IsNullOrEmpty())
        {
            dns.RemoteDNS = "https://8.8.8.8/dns-query";
        }
        if (dns.BootstrapDNS.IsNullOrEmpty())
        {
            dns.BootstrapDNS = "8.8.8.8";
        }
    }

    public static void RestoreIranDns(SimpleDNSItem dns, SmartItem smart)
    {
        dns.DirectDNS = smart.PreviousDirectDns;
        dns.RemoteDNS = smart.PreviousRemoteDns;
        dns.BootstrapDNS = smart.PreviousBootstrapDns;
        smart.PreviousDirectDns = null;
        smart.PreviousRemoteDns = null;
        smart.PreviousBootstrapDns = null;
    }
}
