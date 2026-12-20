namespace ServiceLib.Services.Diagnostics;

// SaeidN S7: in-app network diagnostics. Clean-room implementation; the
// *ideas* (compare system DNS with DoH, probe TLS handshakes for SNI
// resets, ask which protocol family still reaches its servers) are the
// general ones any filtered-network tool uses — no third-party code.
//
// This file is the pure logic: classification and verdict aggregation.
// It does no I/O, so it is unit-tested with synthetic data only.

public enum DiagStatus
{
    Ok,
    Warn,
    Fail,
    Info,
    Skipped,
}

/// <summary>One line of the diagnostics report.</summary>
public sealed record DiagCheckResult(
    string Id,
    string Group,
    string Title,
    DiagStatus Status,
    string Detail,
    string Verdict)
{
    public string Symbol => Status switch
    {
        DiagStatus.Ok => "✓",
        DiagStatus.Warn => "⚠",
        DiagStatus.Fail => "✕",
        DiagStatus.Skipped => "–",
        _ => "ℹ",
    };
}

public enum DnsVerdict
{
    Ok,
    Poisoned,
    DifferentAnswers,
    SystemFailed,
    DohFailed,
    BothFailed,
}

public enum TlsOutcome
{
    Ok,
    ResetDuringHandshake,
    Timeout,
    TcpFailed,
    CertificateError,
    OtherError,
}

public enum TcpOutcome
{
    Connected,
    Refused,
    Timeout,
    DnsFailed,
    OtherError,
}

public enum UdpOutcome
{
    /// <summary>The server answered (e.g. QUIC version negotiation).</summary>
    Replied,

    /// <summary>ICMP port-unreachable came back: something actively rejected it.</summary>
    Rejected,

    /// <summary>
    /// No answer and no rejection. WireGuard/Hysteria2/TUIC servers stay
    /// silent for unauthenticated probes, so this is inconclusive — it only
    /// proves UDP is not being actively rejected on the way.
    /// </summary>
    Silent,
}

/// <summary>S12: what happened after a successful TLS handshake when a
/// small request was sent in pieces — the packet-limit DPI signature is
/// a reset after only a few packets/bytes, repeatedly.</summary>
public enum EarlyDropOutcome
{
    Completed,
    ResetEarly,
    Timeout,
    HandshakeFailed,
    OtherError,
}

public enum DiagFamily
{
    VlessReality,
    Hysteria2,
    Tuic,
    WireGuard,
}

/// <summary>A representative server endpoint sampled from the user's profiles.</summary>
public sealed record DiagEndpoint(DiagFamily Family, string Address, int Port, string Label)
{
    public bool IsUdp => Family != DiagFamily.VlessReality;
}

public static class DiagnosticsLogic
{
    // ---------- Early packet drop (S12) ----------

    /// <summary>Pure classification: handshake ok, then reset with only a
    /// trickle received = early drop. A completed read, or a reset after
    /// substantial data, is not.</summary>
    public static EarlyDropOutcome ClassifyEarlyDrop(bool handshakeOk, bool reset, int bytesReceived, bool completed)
    {
        if (!handshakeOk)
        {
            return EarlyDropOutcome.HandshakeFailed;
        }
        if (completed)
        {
            return EarlyDropOutcome.Completed;
        }
        if (reset && bytesReceived < 2048)
        {
            return EarlyDropOutcome.ResetEarly;
        }
        return reset ? EarlyDropOutcome.OtherError : EarlyDropOutcome.Timeout;
    }

    /// <summary>Suspected only when most probes reset early — one reset
    /// can be a flaky server.</summary>
    public static bool IsEarlyDropSuspected(IReadOnlyCollection<EarlyDropOutcome> outcomes)
        => outcomes.Count >= 2
           && outcomes.Count(t => t == EarlyDropOutcome.ResetEarly) * 2 > outcomes.Count;

    public static (DiagStatus Status, string Verdict) DescribeEarlyDrop(EarlyDropOutcome outcome, string host) => outcome switch
    {
        EarlyDropOutcome.Completed => (DiagStatus.Ok,
            $"TLS to {host} carried a full small request/response — no early packet drop seen."),
        EarlyDropOutcome.ResetEarly => (DiagStatus.Fail,
            $"Connection to {host} was reset shortly after the TLS handshake, after only a few packets — "
            + "the signature of packet-limit DPI. Plain ws/tls configs die this way; Reality/XHTTP or UDP families fare better."),
        EarlyDropOutcome.HandshakeFailed => (DiagStatus.Warn,
            $"TLS handshake to {host} did not complete, so early drop could not be measured (see TLS checks)."),
        EarlyDropOutcome.Timeout => (DiagStatus.Warn,
            $"Connection to {host} stalled after the handshake without completing — possible silent drop."),
        _ => (DiagStatus.Warn, $"Early-drop probe to {host} was inconclusive."),
    };

    // ---------- DNS ----------

    /// <summary>
    /// True when an address can never be a legitimate public answer for a
    /// public hostname: private, loopback, link-local, CGNAT, documentation,
    /// benchmarking, multicast or reserved space. Filtered networks commonly
    /// answer blocked names with 10.x / 192.168.x style bogus addresses.
    /// </summary>
    public static bool IsBogusPublicAnswer(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6SiteLocal)
            {
                return true;
            }
            var b6 = ip.GetAddressBytes();
            // fc00::/7 unique-local, 2001:db8::/32 documentation, :: unspecified
            return (b6[0] & 0xfe) == 0xfc
                || (b6[0] == 0x20 && b6[1] == 0x01 && b6[2] == 0x0d && b6[3] == 0xb8)
                || ip.Equals(IPAddress.IPv6Any);
        }

        if (ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return true;
        }

        var b = ip.GetAddressBytes();
        return b[0] switch
        {
            0 => true,                                   // 0.0.0.0/8 "this host"
            10 => true,                                  // private
            127 => true,                                 // loopback
            100 => b[1] is >= 64 and <= 127,             // 100.64.0.0/10 CGNAT
            169 => b[1] == 254,                          // link-local
            172 => b[1] is >= 16 and <= 31,              // private
            192 => b[1] == 168                          // private
                   || (b[1] == 0 && b[2] == 2)           // 192.0.2.0/24 TEST-NET-1
                   || (b[1] == 0 && b[2] == 0),          // 192.0.0.0/24
            198 => b[1] is 18 or 19                     // 198.18.0.0/15 benchmarking
                   || (b[1] == 51 && b[2] == 100),       // 198.51.100.0/24 TEST-NET-2
            203 => b[1] == 0 && b[2] == 113,             // 203.0.113.0/24 TEST-NET-3
            >= 224 => true,                              // multicast + reserved
            _ => false,
        };
    }

    /// <summary>
    /// Compare the system resolver's answer with a trusted DoH answer for
    /// the same public hostname.
    /// </summary>
    public static DnsVerdict ClassifyDns(IReadOnlyCollection<IPAddress> system, IReadOnlyCollection<IPAddress> doh)
    {
        var systemBogus = system.Any(IsBogusPublicAnswer);
        if (system.Count == 0 && doh.Count == 0)
        {
            return DnsVerdict.BothFailed;
        }
        if (system.Count == 0)
        {
            return DnsVerdict.SystemFailed;
        }
        if (systemBogus)
        {
            return DnsVerdict.Poisoned;
        }
        if (doh.Count == 0)
        {
            return DnsVerdict.DohFailed;
        }
        return system.Any(doh.Contains) ? DnsVerdict.Ok : DnsVerdict.DifferentAnswers;
    }

    public static (DiagStatus Status, string Verdict) DescribeDns(DnsVerdict verdict, string host) => verdict switch
    {
        DnsVerdict.Ok => (DiagStatus.Ok, $"System DNS agrees with encrypted DNS (DoH) for {host}."),
        DnsVerdict.Poisoned => (DiagStatus.Fail,
            $"System DNS returned a bogus/private address for {host} — classic DNS poisoning/filtering. "
            + "Do not trust the system resolver; let the core resolve names (or use DoH)."),
        DnsVerdict.DifferentAnswers => (DiagStatus.Warn,
            $"System DNS and DoH give different public addresses for {host}. CDNs do this legitimately, "
            + "but on a filtered network it can also mean the system answer was rewritten."),
        DnsVerdict.SystemFailed => (DiagStatus.Fail,
            $"System DNS could not resolve {host} at all, while DoH could — the system resolver is broken or blocked."),
        DnsVerdict.DohFailed => (DiagStatus.Warn,
            $"DoH (1.1.1.1/8.8.8.8) did not answer for {host}, so the system answer could not be verified. "
            + "DoH itself may be blocked on this network."),
        _ => (DiagStatus.Fail, $"Neither system DNS nor DoH could resolve {host} — DNS looks blocked or the network is down."),
    };

    // ---------- TLS / DPI ----------

    public static (DiagStatus Status, string Verdict) DescribeTls(TlsOutcome outcome, string host) => outcome switch
    {
        TlsOutcome.Ok => (DiagStatus.Ok, $"TLS handshake with {host} completed — this SNI is not being reset."),
        TlsOutcome.ResetDuringHandshake => (DiagStatus.Fail,
            $"Connection to {host} was reset during the TLS handshake — the usual sign of SNI-based DPI filtering of this name."),
        TlsOutcome.Timeout => (DiagStatus.Warn,
            $"TLS handshake with {host} timed out — packets may be dropped (filtering) or the route is very lossy."),
        TlsOutcome.TcpFailed => (DiagStatus.Fail,
            $"Could not even open TCP to {host}:443 — the address/port is blocked or unreachable."),
        TlsOutcome.CertificateError => (DiagStatus.Warn,
            $"TLS to {host} answered but the certificate did not validate — possible interception (MITM) or a broken middlebox."),
        _ => (DiagStatus.Warn, $"TLS probe to {host} failed in an unexpected way."),
    };

    /// <summary>Aggregate verdict over several TLS probes.</summary>
    public static string SummarizeTls(IReadOnlyCollection<TlsOutcome> outcomes)
    {
        if (outcomes.Count == 0)
        {
            return "No TLS probes ran.";
        }
        var ok = outcomes.Count(o => o == TlsOutcome.Ok);
        var reset = outcomes.Count(o => o == TlsOutcome.ResetDuringHandshake);
        if (ok == outcomes.Count)
        {
            return "TLS/SNI: all probed names handshook fine — no SNI resetting seen.";
        }
        if (ok > 0 && reset > 0)
        {
            return "TLS/SNI: some names handshake, others are reset mid-handshake — selective SNI filtering is active on this network.";
        }
        if (reset == outcomes.Count)
        {
            return "TLS/SNI: every handshake was reset — aggressive TLS DPI, or TLS egress is blocked entirely.";
        }
        if (ok == 0)
        {
            return "TLS/SNI: no handshake succeeded — foreign TLS egress looks blocked or the network is down.";
        }
        return "TLS/SNI: mixed results; see the per-host lines.";
    }

    // ---------- Protocol families ----------

    /// <summary>Which diagnostics family a profile belongs to, if any.</summary>
    public static DiagFamily? FamilyOf(ProfileItem profile) => profile.ConfigType switch
    {
        EConfigType.VLESS when string.Equals(profile.StreamSecurity, Global.StreamSecurityReality, StringComparison.OrdinalIgnoreCase)
            => DiagFamily.VlessReality,
        EConfigType.Hysteria2 => DiagFamily.Hysteria2,
        EConfigType.TUIC => DiagFamily.Tuic,
        EConfigType.WireGuard => DiagFamily.WireGuard,
        _ => null,
    };

    public static string FamilyName(DiagFamily family) => family switch
    {
        DiagFamily.VlessReality => "VLESS Reality (TCP)",
        DiagFamily.Hysteria2 => "Hysteria2 (UDP/QUIC)",
        DiagFamily.Tuic => "TUIC (UDP/QUIC)",
        _ => "WireGuard (UDP)",
    };

    /// <summary>
    /// Pick at most <paramref name="perFamily"/> distinct endpoints per
    /// family from a (possibly huge) profile list, in one pass. The caller
    /// is expected to pass a capped sample, not all 10k+ profiles.
    /// </summary>
    public static List<DiagEndpoint> SampleEndpoints(IEnumerable<ProfileItem> profiles, int perFamily = 3)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<DiagFamily, int>();
        var result = new List<DiagEndpoint>();
        foreach (var profile in profiles)
        {
            if (FamilyOf(profile) is not { } family
                || string.IsNullOrWhiteSpace(profile.Address)
                || profile.Port is <= 0 or >= 65536)
            {
                continue;
            }
            counts.TryGetValue(family, out var count);
            if (count >= perFamily)
            {
                continue;
            }
            if (!seen.Add($"{family}|{profile.Address.Trim()}|{profile.Port}"))
            {
                continue;
            }
            counts[family] = count + 1;
            result.Add(new DiagEndpoint(family, profile.Address.Trim(), profile.Port, MaskAddress(profile.Address.Trim())));
        }
        return result;
    }

    /// <summary>Mask a server address for display/copying, like the profile list does.</summary>
    public static string MaskAddress(string address)
    {
        var parts = address.Contains(':') ? address.Split(':') : address.Split('.');
        return parts.Length switch
        {
            > 2 => $"{parts.First()}***{parts.Last()}",
            > 1 => $"***{parts.Last()}",
            _ => address.Length <= 4 ? "***" : $"{address[..2]}***{address[^2..]}",
        };
    }

    public static (DiagStatus Status, string Verdict) DescribeTcp(TcpOutcome outcome, DiagEndpoint endpoint) => outcome switch
    {
        TcpOutcome.Connected => (DiagStatus.Ok,
            $"{FamilyName(endpoint.Family)} server {endpoint.Label}:{endpoint.Port} accepts TCP — this family can reach its servers."),
        TcpOutcome.Refused => (DiagStatus.Fail,
            $"{endpoint.Label}:{endpoint.Port} refused TCP — server down, wrong port, or actively blocked."),
        TcpOutcome.Timeout => (DiagStatus.Warn,
            $"TCP to {endpoint.Label}:{endpoint.Port} timed out — packets dropped (filtering) or server unreachable."),
        TcpOutcome.DnsFailed => (DiagStatus.Warn,
            $"Could not resolve {endpoint.Label} to probe it — DNS is part of the problem."),
        _ => (DiagStatus.Warn, $"TCP probe to {endpoint.Label}:{endpoint.Port} failed unexpectedly."),
    };

    public static (DiagStatus Status, string Verdict) DescribeUdp(UdpOutcome outcome, DiagEndpoint endpoint) => outcome switch
    {
        UdpOutcome.Replied => (DiagStatus.Ok,
            $"{FamilyName(endpoint.Family)} server {endpoint.Label}:{endpoint.Port} answered a UDP probe — UDP to this family works."),
        UdpOutcome.Rejected => (DiagStatus.Fail,
            $"UDP to {endpoint.Label}:{endpoint.Port} was actively rejected (ICMP unreachable) — port closed or UDP blocked on the way."),
        _ => (DiagStatus.Warn,
            $"No answer and no rejection from {endpoint.Label}:{endpoint.Port}. "
            + $"{FamilyName(endpoint.Family)} servers ignore unauthenticated probes, so this is inconclusive: "
            + "UDP is not obviously blocked, but only a real connection proves it works."),
    };

    /// <summary>One plain-language line per family, from its probe statuses.</summary>
    public static string SummarizeFamily(DiagFamily family, IReadOnlyCollection<DiagStatus> statuses)
    {
        if (statuses.Count == 0)
        {
            return $"{FamilyName(family)}: no profiles of this family to probe.";
        }
        var ok = statuses.Count(s => s == DiagStatus.Ok);
        var fail = statuses.Count(s => s == DiagStatus.Fail);
        if (ok > 0)
        {
            return $"{FamilyName(family)}: reachable ({ok}/{statuses.Count} probes answered) — this family works on this network.";
        }
        if (fail == statuses.Count)
        {
            return $"{FamilyName(family)}: every probe was rejected/refused — this family looks blocked or its servers are down.";
        }
        return family == DiagFamily.VlessReality
            ? $"{FamilyName(family)}: no probe connected (timeouts) — TCP to these servers is being dropped or they are unreachable."
            : $"{FamilyName(family)}: inconclusive (silent UDP) — not actively blocked, but unproven; try a real connection.";
    }

    // ---------- Whole-report summary ----------

    /// <summary>
    /// Aggregate the per-check results into an overall status plus
    /// plain-language summary lines. Pure: driven only by result ids,
    /// groups and statuses.
    /// </summary>
    public static (DiagStatus Overall, List<string> Lines) BuildSummary(IReadOnlyCollection<DiagCheckResult> results)
    {
        var lines = new List<string>();
        if (results.Count == 0)
        {
            return (DiagStatus.Info, ["No diagnostics ran."]);
        }

        var dns = results.Where(r => r.Group == DiagGroups.Dns).ToList();
        if (dns.Any(r => r.Id.StartsWith("dns-poisoned", StringComparison.Ordinal)))
        {
            lines.Add("DNS is being poisoned/filtered by the system resolver — rely on the core's DNS or DoH, not the system one.");
        }
        else if (dns.Count > 0 && dns.All(r => r.Status == DiagStatus.Ok))
        {
            lines.Add("DNS looks clean: system answers match encrypted DNS (DoH).");
        }
        else if (dns.Any(r => r.Status == DiagStatus.Fail))
        {
            lines.Add("DNS is unreliable on this network (see DNS lines) — name resolution alone can break connections.");
        }

        var tls = results.Where(r => r.Group == DiagGroups.Tls).ToList();
        if (tls.Any(r => r.Id.StartsWith("tls-reset", StringComparison.Ordinal)))
        {
            lines.Add(tls.Any(r => r.Status == DiagStatus.Ok)
                ? "SNI filtering is active: some TLS names are reset, others pass. Reality/XHTTP-style configs are the usual way through."
                : "Every TLS handshake was reset — aggressive DPI. Plain TLS to foreign hosts will not work; use a camouflaged protocol (e.g. Reality).");
        }
        else if (tls.Count > 0 && tls.All(r => r.Status == DiagStatus.Ok))
        {
            lines.Add("No SNI resetting seen: TLS handshakes to well-known hosts complete.");
        }

        foreach (var family in Enum.GetValues<DiagFamily>())
        {
            var fam = results.Where(r => r.Group == DiagGroups.Family(family)).ToList();
            if (fam.Count > 0)
            {
                lines.Add(SummarizeFamily(family, fam.Select(r => r.Status).ToList()));
            }
        }

        var udpFamilies = new[] { DiagFamily.Hysteria2, DiagFamily.Tuic, DiagFamily.WireGuard };
        var udpResults = results.Where(r => udpFamilies.Any(f => r.Group == DiagGroups.Family(f))).ToList();
        var tcpResults = results.Where(r => r.Group == DiagGroups.Family(DiagFamily.VlessReality)).ToList();
        if (udpResults.Count > 0
            && udpResults.All(r => r.Status == DiagStatus.Fail)
            && tcpResults.Any(r => r.Status == DiagStatus.Ok))
        {
            lines.Add("UDP looks blocked while TCP works — prefer TCP-based configs (Reality/XHTTP) on this network.");
        }

        var proxy = results.FirstOrDefault(r => r.Id == "proxy-fetch");
        var core = results.FirstOrDefault(r => r.Id == "core-state");
        if (proxy is { Status: DiagStatus.Ok })
        {
            lines.Add("The local proxy carries real traffic (exit IP shown above) — the tunnel itself works.");
        }
        else if (core is { Status: DiagStatus.Ok } && proxy is { Status: DiagStatus.Fail })
        {
            lines.Add("The core process runs but no traffic passes through the local proxy — the selected config/core is the problem, not the app shell.");
        }
        else if (core is { Status: DiagStatus.Warn or DiagStatus.Fail })
        {
            lines.Add("The core is not running, so the proxy could not be tested — enable the power button and re-run.");
        }

        if (results.Any(r => r.Id == "tun-note"))
        {
            lines.Add("Note: TUN was ON during this run, so 'direct' probes travelled through the tunnel. Turn TUN off and re-run to measure the raw network.");
        }

        var overall = results.Any(r => r.Status == DiagStatus.Fail)
            ? DiagStatus.Fail
            : results.Any(r => r.Status == DiagStatus.Warn)
                ? DiagStatus.Warn
                : DiagStatus.Ok;
        return (overall, lines);
    }
}

public static class DiagGroups
{
    public const string Core = "Core / proxy / TUN";
    public const string Dns = "DNS";
    public const string Tls = "TLS / DPI";
    public const string EarlyDrop = "Early packet drop";
    public const string Proxy = "Proxy exit";

    public static string Family(DiagFamily family) => $"Protocol: {DiagnosticsLogic.FamilyName(family)}";
}
