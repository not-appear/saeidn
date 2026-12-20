namespace ServiceLib.Tests.Services.Diagnostics;

// SaeidN S7: pure diagnostics logic, synthetic data only.
public class DiagnosticsLogicTests
{
    private static IPAddress Ip(string s) => IPAddress.Parse(s);

    [Test]
    [Arguments("10.10.34.35", true)]       // classic filtered-DNS bogus answer
    [Arguments("192.168.1.1", true)]
    [Arguments("172.16.0.5", true)]
    [Arguments("172.32.0.5", false)]       // just outside 172.16/12
    [Arguments("127.0.0.1", true)]
    [Arguments("0.0.0.0", true)]
    [Arguments("169.254.1.1", true)]
    [Arguments("100.64.1.1", true)]        // CGNAT
    [Arguments("100.128.1.1", false)]
    [Arguments("198.18.0.1", true)]        // benchmarking / fake-ip range
    [Arguments("192.0.2.1", true)]         // TEST-NET-1
    [Arguments("8.8.8.8", false)]
    [Arguments("1.1.1.1", false)]
    [Arguments("142.250.72.14", false)]
    [Arguments("::1", true)]
    [Arguments("fe80::1", true)]
    [Arguments("fd00::1", true)]
    [Arguments("2606:4700:4700::1111", false)]
    public async Task IsBogusPublicAnswer_Classifies(string ip, bool expected)
    {
        await DiagnosticsLogic.IsBogusPublicAnswer(Ip(ip)).Should().BeEqualTo(expected);
    }

    [Test]
    public async Task ClassifyDns_PoisonedWhenSystemReturnsPrivate()
    {
        var verdict = DiagnosticsLogic.ClassifyDns([Ip("10.10.34.35")], [Ip("142.250.72.14")]);
        await verdict.Should().BeEqualTo(DnsVerdict.Poisoned);
    }

    [Test]
    public async Task ClassifyDns_PoisonedEvenWithoutDoh()
    {
        var verdict = DiagnosticsLogic.ClassifyDns([Ip("192.168.0.1")], []);
        await verdict.Should().BeEqualTo(DnsVerdict.Poisoned);
    }

    [Test]
    public async Task ClassifyDns_OkOnOverlap()
    {
        var verdict = DiagnosticsLogic.ClassifyDns(
            [Ip("142.250.72.14"), Ip("142.250.72.15")], [Ip("142.250.72.15")]);
        await verdict.Should().BeEqualTo(DnsVerdict.Ok);
    }

    [Test]
    public async Task ClassifyDns_DifferentPublicAnswersIsWarnNotPoisoned()
    {
        var verdict = DiagnosticsLogic.ClassifyDns([Ip("142.250.72.14")], [Ip("142.251.40.4")]);
        await verdict.Should().BeEqualTo(DnsVerdict.DifferentAnswers);
        var (status, _) = DiagnosticsLogic.DescribeDns(verdict, "example.test");
        await status.Should().BeEqualTo(DiagStatus.Warn);
    }

    [Test]
    public async Task ClassifyDns_FailureModes()
    {
        await DiagnosticsLogic.ClassifyDns([], [Ip("1.2.3.4")]).Should().BeEqualTo(DnsVerdict.SystemFailed);
        await DiagnosticsLogic.ClassifyDns([Ip("1.2.3.4")], []).Should().BeEqualTo(DnsVerdict.DohFailed);
        await DiagnosticsLogic.ClassifyDns([], []).Should().BeEqualTo(DnsVerdict.BothFailed);
    }

    [Test]
    public async Task SummarizeTls_SelectiveReset()
    {
        var text = DiagnosticsLogic.SummarizeTls(
            [TlsOutcome.Ok, TlsOutcome.ResetDuringHandshake, TlsOutcome.Ok]);
        await text.Contains("selective SNI filtering").Should().BeTrue();
    }

    [Test]
    public async Task SummarizeTls_AllOkAndAllReset()
    {
        await DiagnosticsLogic.SummarizeTls([TlsOutcome.Ok, TlsOutcome.Ok])
            .Contains("no SNI resetting").Should().BeTrue();
        await DiagnosticsLogic.SummarizeTls(
                [TlsOutcome.ResetDuringHandshake, TlsOutcome.ResetDuringHandshake])
            .Contains("aggressive TLS DPI").Should().BeTrue();
    }

    private static ProfileItem Profile(EConfigType type, string address, int port, string security = "")
        => new() { ConfigType = type, Address = address, Port = port, StreamSecurity = security };

    [Test]
    public async Task FamilyOf_OnlyRealityVlessCountsAsReality()
    {
        await DiagnosticsLogic.FamilyOf(Profile(EConfigType.VLESS, "1.2.3.4", 443, "reality"))
            .Should().BeEqualTo(DiagFamily.VlessReality);
        await (DiagnosticsLogic.FamilyOf(Profile(EConfigType.VLESS, "1.2.3.4", 443, "tls")) == null)
            .Should().BeTrue();
        await DiagnosticsLogic.FamilyOf(Profile(EConfigType.Hysteria2, "1.2.3.4", 443))
            .Should().BeEqualTo(DiagFamily.Hysteria2);
        await DiagnosticsLogic.FamilyOf(Profile(EConfigType.TUIC, "1.2.3.4", 443))
            .Should().BeEqualTo(DiagFamily.Tuic);
        await DiagnosticsLogic.FamilyOf(Profile(EConfigType.WireGuard, "1.2.3.4", 51820))
            .Should().BeEqualTo(DiagFamily.WireGuard);
        await (DiagnosticsLogic.FamilyOf(Profile(EConfigType.Custom, "", 0)) == null).Should().BeTrue();
    }

    [Test]
    public async Task SampleEndpoints_CapsPerFamilyAndDedupes()
    {
        var profiles = new List<ProfileItem>();
        for (var i = 0; i < 50; i++)
        {
            profiles.Add(Profile(EConfigType.Hysteria2, $"203.0.113.{i}", 443));
            profiles.Add(Profile(EConfigType.Hysteria2, "203.0.113.0", 443)); // duplicate
            profiles.Add(Profile(EConfigType.VLESS, $"198.51.100.{i}", 443, "reality"));
            profiles.Add(Profile(EConfigType.Custom, "", 0));
            profiles.Add(Profile(EConfigType.TUIC, "", 443));                  // no address
            profiles.Add(Profile(EConfigType.WireGuard, "192.0.2.1", 0));      // bad port
        }

        var sample = DiagnosticsLogic.SampleEndpoints(profiles, perFamily: 3);

        await sample.Count(s => s.Family == DiagFamily.Hysteria2).Should().BeEqualTo(3);
        await sample.Count(s => s.Family == DiagFamily.VlessReality).Should().BeEqualTo(3);
        await sample.Count.Should().BeEqualTo(6);
        await sample.All(s => s.Label.Contains("***")).Should().BeTrue(); // masked for display/copy
    }

    [Test]
    public async Task MaskAddress_HidesMiddle()
    {
        await DiagnosticsLogic.MaskAddress("203.0.113.7").Should().BeEqualTo("203***7");
        await DiagnosticsLogic.MaskAddress("server.example.com").Should().BeEqualTo("server***com");
    }

    [Test]
    public async Task ParseDohAnswers_ExtractsARecordsOnly()
    {
        const string json = """
            {"Status":0,"Answer":[
              {"name":"example.test.","type":5,"data":"alias.example.test."},
              {"name":"alias.example.test.","type":1,"data":"93.184.216.34"},
              {"name":"alias.example.test.","type":1,"data":"93.184.216.34"},
              {"name":"alias.example.test.","type":28,"data":"2606:2800:21f:cb07::1"}
            ]}
            """;
        var ips = DiagnosticsService.ParseDohAnswers(json);
        await ips.Count.Should().BeEqualTo(1);
        await ips[0].ToString().Should().BeEqualTo("93.184.216.34");
        await DiagnosticsService.ParseDohAnswers("not json").Count.Should().BeEqualTo(0);
        await DiagnosticsService.ParseDohAnswers("{}").Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task ParseExitIp_JsonAndPlain()
    {
        await DiagnosticsService.ParseExitIp("""{"ip":"203.0.113.9"}""").Should().BeEqualTo("203.0.113.9");
        await DiagnosticsService.ParseExitIp("""{"query":"198.51.100.2"}""").Should().BeEqualTo("198.51.100.2");
        await DiagnosticsService.ParseExitIp("192.0.2.55\n").Should().BeEqualTo("192.0.2.55");
        await (DiagnosticsService.ParseExitIp("<html>nope</html>") == null).Should().BeTrue();
    }

    [Test]
    public async Task Probes_HaveExpectedShape()
    {
        var quic = DiagnosticsService.BuildQuicProbe();
        await quic.Length.Should().BeEqualTo(1200);          // QUIC Initial minimum
        await (quic[0] & 0xc0).Should().BeEqualTo(0xc0);    // long header
        await (quic[1] & 0x0f).Should().BeEqualTo(0x0a);    // grease version ?a?a?a?a
        await (quic[2] & 0x0f).Should().BeEqualTo(0x0a);

        var wg = DiagnosticsService.BuildWireGuardProbe();
        await wg.Length.Should().BeEqualTo(148);             // handshake initiation size
        await ((int)wg[0]).Should().BeEqualTo(1);
    }

    private static DiagCheckResult R(string id, string group, DiagStatus status)
        => new(id, group, id, status, "detail", "verdict");

    [Test]
    public async Task BuildSummary_PoisonedDnsAndSniResetAndUdpBlocked()
    {
        var results = new List<DiagCheckResult>
        {
            R("core-state", DiagGroups.Core, DiagStatus.Ok),
            R("dns-poisoned-www.google.com", DiagGroups.Dns, DiagStatus.Fail),
            R("tls-reset-www.google.com", DiagGroups.Tls, DiagStatus.Fail),
            R("tls-en.wikipedia.org", DiagGroups.Tls, DiagStatus.Ok),
            R("family-a", DiagGroups.Family(DiagFamily.VlessReality), DiagStatus.Ok),
            R("family-b", DiagGroups.Family(DiagFamily.Hysteria2), DiagStatus.Fail),
            R("family-c", DiagGroups.Family(DiagFamily.WireGuard), DiagStatus.Fail),
            R("proxy-fetch", DiagGroups.Proxy, DiagStatus.Ok),
        };

        var (overall, lines) = DiagnosticsLogic.BuildSummary(results);
        var joined = string.Join("\n", lines);

        await overall.Should().BeEqualTo(DiagStatus.Fail);
        await joined.Contains("DNS is being poisoned").Should().BeTrue();
        await joined.Contains("SNI filtering is active").Should().BeTrue();
        await joined.Contains("UDP looks blocked while TCP works").Should().BeTrue();
        await joined.Contains("VLESS Reality (TCP): reachable").Should().BeTrue();
        await joined.Contains("local proxy carries real traffic").Should().BeTrue();
    }

    [Test]
    public async Task BuildSummary_AllClean()
    {
        var results = new List<DiagCheckResult>
        {
            R("core-state", DiagGroups.Core, DiagStatus.Ok),
            R("dns-a", DiagGroups.Dns, DiagStatus.Ok),
            R("tls-a", DiagGroups.Tls, DiagStatus.Ok),
            R("proxy-fetch", DiagGroups.Proxy, DiagStatus.Ok),
        };

        var (overall, lines) = DiagnosticsLogic.BuildSummary(results);

        await overall.Should().BeEqualTo(DiagStatus.Ok);
        await string.Join("\n", lines).Contains("DNS looks clean").Should().BeTrue();
    }

    [Test]
    public async Task BuildSummary_CoreRunningButProxyDead()
    {
        var results = new List<DiagCheckResult>
        {
            R("core-state", DiagGroups.Core, DiagStatus.Ok),
            R("proxy-fetch", DiagGroups.Proxy, DiagStatus.Fail),
        };

        var (_, lines) = DiagnosticsLogic.BuildSummary(results);
        await string.Join("\n", lines).Contains("no traffic passes").Should().BeTrue();
    }

    [Test]
    public async Task BuildSummary_TunNoteAndEmpty()
    {
        var (overall, lines) = DiagnosticsLogic.BuildSummary(
            [R("tun-note", DiagGroups.Core, DiagStatus.Info)]);
        await overall.Should().BeEqualTo(DiagStatus.Ok);
        await string.Join("\n", lines).Contains("TUN was ON").Should().BeTrue();

        var (emptyOverall, _) = DiagnosticsLogic.BuildSummary([]);
        await emptyOverall.Should().BeEqualTo(DiagStatus.Info);
    }

    // SaeidN S12: early packet drop classification.
    [Test]
    public async Task EarlyDrop_ResetAfterHandshakeWithTrickle_IsResetEarly()
    {
        await DiagnosticsLogic.ClassifyEarlyDrop(true, true, 200, false)
            .Should().BeEqualTo(EarlyDropOutcome.ResetEarly);
        await DiagnosticsLogic.ClassifyEarlyDrop(true, false, 4096, true)
            .Should().BeEqualTo(EarlyDropOutcome.Completed);
        await DiagnosticsLogic.ClassifyEarlyDrop(false, true, 0, false)
            .Should().BeEqualTo(EarlyDropOutcome.HandshakeFailed);
        await DiagnosticsLogic.IsEarlyDropSuspected(
                [EarlyDropOutcome.ResetEarly, EarlyDropOutcome.ResetEarly, EarlyDropOutcome.Completed])
            .Should().BeTrue();
        await DiagnosticsLogic.IsEarlyDropSuspected(
                [EarlyDropOutcome.ResetEarly, EarlyDropOutcome.Completed, EarlyDropOutcome.Completed])
            .Should().BeFalse();
    }
}
