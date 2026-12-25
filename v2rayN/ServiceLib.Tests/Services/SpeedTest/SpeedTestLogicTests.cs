namespace ServiceLib.Tests.Services.SpeedTest;

// SaeidN S32: download+upload speed test logic — estimate shown
// before anything runs, Mbps maths with ramp-up discard, exit-IP
// parsing for the configured IP-API shapes, full-spec snapshot, and
// which configs are refused without launching a core.
public class SpeedTestLogicTests
{
    [Test]
    public async Task Estimate_CountsWorstCaseDataAndTime()
    {
        var one = SpeedTestLogic.EstimateFor(1);
        await one.WorstCaseBytes.Should().BeEqualTo(SpeedTestLogic.WorstCaseBytesPerConfig);
        await one.WorstCaseTime.Should().BeEqualTo(
            TimeSpan.FromSeconds(SpeedTestLogic.EstimatedSecondsPerConfig));

        var many = SpeedTestLogic.EstimateFor(100);
        await many.WorstCaseBytes.Should().BeEqualTo(SpeedTestLogic.WorstCaseBytesPerConfig * 100);
        await many.Describe().Contains("100 config(s)").Should().BeTrue();
        await many.Describe().Contains("stop at any time").Should().BeTrue();

        // Caps keep one config bounded however fast it is.
        await (SpeedTestLogic.WorstCaseBytesPerConfig <= 120L * 1024 * 1024).Should().BeTrue();
    }

    [Test]
    public async Task Mbps_AndFormatting()
    {
        // 12.5 MB in 1 s = 100 Mbps.
        await SpeedTestLogic.Mbps(12_500_000, TimeSpan.FromSeconds(1)).Should().BeEqualTo(100.0);
        await SpeedTestLogic.Mbps(0, TimeSpan.FromSeconds(1)).Should().BeEqualTo(0.0);
        await SpeedTestLogic.FormatMbps(0).Should().BeEqualTo("—");
        await SpeedTestLogic.FormatMbps(42.26).Should().BeEqualTo("42.3");
        await SpeedTestLogic.FormatBytes(90L * 1024 * 1024).Should().BeEqualTo("90 MB");
        await SpeedTestLogic.FormatDuration(TimeSpan.FromSeconds(90)).Should().BeEqualTo("2 min");
    }

    [Test]
    public async Task WindowMbps_ExcludesRampUp()
    {
        // Slow first 0.7 s (connect/ramp: 0.1 MB), then steady
        // 12.5 MB/s for 3 s. The steady window must read ~100 Mbps,
        // not the diluted whole-transfer average.
        var samples = new List<(double, long)>
        {
            (0.0, 0),
            (0.2, 10_000),
            (0.9, 100_000),
            (1.9, 12_600_000),
            (2.9, 25_100_000),
            (3.9, 37_600_000),
        };
        var mbps = OoklaSpeedTester.WindowMbps(samples, 37_600_000);
        await (mbps > 95 && mbps < 105).Should().BeTrue();
    }

    [Test]
    public async Task WindowMbps_ShortTransferUsesWholeWindow()
    {
        var samples = new List<(double, long)> { (0.0, 0), (0.1, 1000), (0.6, 625_000) };
        var mbps = OoklaSpeedTester.WindowMbps(samples, 625_000);
        await (mbps > 9 && mbps < 11).Should().BeTrue();
        await OoklaSpeedTester.WindowMbps([], 0).Should().BeEqualTo(0.0);
    }

    [Test]
    public async Task ParseExitInfo_IpSbShape()
    {
        var info = SpeedTestLogic.ParseExitInfo(
            """{"ip":"203.0.113.7","country":"Germany","country_code":"DE","isp":"Example ISP GmbH","organization":"Example Org"}""");
        await info!.Ip.Should().BeEqualTo("203.0.113.7");
        await info.Isp.Should().BeEqualTo("Example ISP GmbH");
        await info.Country.Should().BeEqualTo("Germany");
    }

    [Test]
    public async Task ParseExitInfo_IpapiIsShape()
    {
        var info = SpeedTestLogic.ParseExitInfo(
            """{"ip":"198.51.100.9","location":{"country":"Netherlands","country_code":"NL"},"company":{"name":"Example Hosting BV"},"asn":{"org":"EXAMPLE-AS"}}""");
        await info!.Ip.Should().BeEqualTo("198.51.100.9");
        await info.Isp.Should().BeEqualTo("Example Hosting BV");
        await info.Country.Should().BeEqualTo("Netherlands");
    }

    [Test]
    public async Task ParseExitInfo_GarbageIsNull()
    {
        await (SpeedTestLogic.ParseExitInfo(null) == null).Should().BeTrue();
        await (SpeedTestLogic.ParseExitInfo("not json") == null).Should().BeTrue();
        await (SpeedTestLogic.ParseExitInfo("""{"country":"DE"}""") == null).Should().BeTrue();
    }

    [Test]
    public async Task FullSpec_ShareUriForStandardProfile()
    {
        var profile = new ProfileItem
        {
            IndexId = "x1",
            ConfigType = EConfigType.VLESS,
            Remarks = "test-node",
            Address = "example.test",
            Port = 443,
            Password = "11111111-2222-3333-4444-555555555555",
            Network = "ws",
            StreamSecurity = "tls",
            Sni = "example.test",
        };
        var spec = SpeedTestLogic.FullSpec(profile);
        await spec.StartsWith("vless://").Should().BeTrue();
        await spec.Contains("example.test").Should().BeTrue();
    }

    [Test]
    public async Task FullSpec_CustomFileContentSnapshotted()
    {
        var profile = new ProfileItem
        {
            IndexId = "c1",
            ConfigType = EConfigType.Custom,
            Remarks = "phone-config",
            Address = "custom.json",
        };
        var spec = SpeedTestLogic.FullSpec(profile, """{"outbounds":[]}""");
        await spec.Should().BeEqualTo("""{"outbounds":[]}""");
    }

    [Test]
    public async Task UnsupportedReason_GuardedDecoyAndAetherRefused()
    {
        var decoyCustom = new ProfileItem
        {
            ConfigType = EConfigType.Custom,
            Remarks = "decoy",
            DialMode = "Decoy222.auto.example.com",
        };
        // On this (Linux) test host Decoy222 is supported by Xray, so
        // the guard only bites on Windows/macOS; assert the platform
        // rule instead of a fixed answer.
        var reason = SpeedTestLogic.UnsupportedReason(decoyCustom, isAdministrator: true);
        await (reason != null == Decoy222Logic.IsUnsupportedPlatform()).Should().BeTrue();

        var aether = new ProfileItem { ConfigType = EConfigType.Aether, Remarks = "aether" };
        await SpeedTestLogic.UnsupportedReason(aether, isAdministrator: true)!
            .Contains("Aether").Should().BeTrue();

        var plain = new ProfileItem
        {
            ConfigType = EConfigType.VLESS,
            Remarks = "plain",
            Address = "example.test",
            Port = 443,
        };
        await (SpeedTestLogic.UnsupportedReason(plain, isAdministrator: false) == null)
            .Should().BeTrue();
    }

    [Test]
    public async Task HistoryRow_CarriesFullSpecAndIdentity()
    {
        var profile = new ProfileItem
        {
            IndexId = "x9",
            Subid = "sub1",
            ConfigType = EConfigType.Trojan,
            Remarks = "node-9",
            Address = "example.test",
            Port = 8443,
            Password = "secret",
            Network = "tcp",
            StreamSecurity = "tls",
        };
        var row = SpeedTestLogic.NewHistoryRow(profile, "My Host");
        await row.IndexId.Should().BeEqualTo("x9");
        await row.SubRemarks.Should().BeEqualTo("My Host");
        await row.ConfigType.Should().BeEqualTo("Trojan");
        await row.FullSpec.StartsWith("trojan://").Should().BeTrue();
        await (row.TestedAt > 0).Should().BeTrue();
        await row.Id.IsNotEmpty().Should().BeTrue();
    }

    // ---- SaeidN S33 parity with SaeidNG 2.4.7.12 ----

    [Test]
    public async Task Durations_LengthenedLikePhone()
    {
        await SpeedTestLogic.DownloadDuration.Should().BeEqualTo(TimeSpan.FromSeconds(4.5));
        await SpeedTestLogic.UploadDuration.Should().BeEqualTo(TimeSpan.FromSeconds(6));
        await (SpeedTestLogic.GracePeriod > TimeSpan.Zero).Should().BeTrue();
    }

    [Test]
    public async Task CompositeScore_FormulaAndFailuresLast()
    {
        // 500/500 Mbps, ping 0-ish: near 100.
        var top = SpeedTestLogic.CompositeScore(500, 500, 1);
        await (top > 99 && top <= 100).Should().BeTrue();
        // Exact formula spot-check.
        var expected = 100 * (0.55 * Math.Log(101) / Math.Log(501)
                              + 0.30 * Math.Log(51) / Math.Log(501)
                              + 0.15 / (1 + 100 / 100.0));
        await (Math.Abs(SpeedTestLogic.CompositeScore(100, 50, 100) - expected) < 0.001)
            .Should().BeTrue();
        // Faster download beats slower at equal upload/ping; lower
        // ping beats higher at equal speeds.
        await (SpeedTestLogic.CompositeScore(50, 10, 100)
               > SpeedTestLogic.CompositeScore(20, 10, 100)).Should().BeTrue();
        await (SpeedTestLogic.CompositeScore(50, 10, 50)
               > SpeedTestLogic.CompositeScore(50, 10, 300)).Should().BeTrue();
        // Failures score 0 (sort last).
        await SpeedTestLogic.CompositeScore(0, 0, -1).Should().BeEqualTo(0.0);
        await SpeedTestLogic.FormatScore(0).Should().BeEqualTo("—");
    }

    [Test]
    public async Task FormatDate_YearMonthDaySlashes()
    {
        var text = SpeedTestLogic.FormatDate(
            new DateTimeOffset(2026, 12, 25, 10, 30, 5, TimeSpan.Zero)
                .ToUnixTimeSeconds());
        await (text.Contains("2026/12/25") || text.Contains("2026/12/24")
               || text.Contains("2026/12/26")).Should().BeTrue();
        await text.Contains("-").Should().BeFalse();
    }

    [Test]
    public async Task UploadSlices_SmallFirstThenCountedAsWritten()
    {
        await SpeedTestLogic.UploadSliceSize(0)
            .Should().BeEqualTo(SpeedTestLogic.UploadFirstSliceBytes);
        await (SpeedTestLogic.UploadFirstSliceBytes
               < SpeedTestLogic.UploadSliceBytes).Should().BeTrue();
        await SpeedTestLogic.UploadSliceSize(SpeedTestLogic.UploadFirstSliceBytes)
            .Should().BeEqualTo(SpeedTestLogic.UploadSliceBytes);
    }

    [Test]
    public async Task NetworkLabel_WifiEthernetMobileUnknown()
    {
        await SpeedTestLogic.NetworkLabel("Wireless80211", "Wi-Fi", "HomeNet")
            .Should().BeEqualTo("Wi-Fi (HomeNet)");
        await SpeedTestLogic.NetworkLabel("Wireless80211", "Wi-Fi", null)
            .Should().BeEqualTo("Wi-Fi");
        await SpeedTestLogic.NetworkLabel("Ethernet", "Ethernet", null)
            .Should().BeEqualTo("Ethernet");
        await SpeedTestLogic.NetworkLabel("GigabitEthernet", "LAN", null)
            .Should().BeEqualTo("Ethernet");
        await SpeedTestLogic.NetworkLabel("Wwanpp", "Mobile", null)
            .Should().BeEqualTo("Mobile broadband");
        await SpeedTestLogic.NetworkLabel("Unknown", null, null)
            .Should().BeEqualTo("Unknown");
        await SpeedTestLogic.NetworkLabel(null, null, null)
            .Should().BeEqualTo("Unknown");
    }

    [Test]
    public async Task ParseNetshSsid_IgnoresBssid()
    {
        var output = "    SSID                   : HomeNet\n" +
                     "    BSSID                  : aa:bb:cc:dd:ee:ff\n";
        await SpeedTestLogic.ParseNetshSsid(output)!.Should().BeEqualTo("HomeNet");
        await (SpeedTestLogic.ParseNetshSsid("no wifi here") == null).Should().BeTrue();
        await (SpeedTestLogic.ParseNetshSsid(null) == null).Should().BeTrue();
    }

    [Test]
    public async Task ParseLibreSpeedServers_FirstHttpsServer()
    {
        var json = """[{"name":"x","server":"http://insecure.example","dlURL":"backend/garbage.php","ulURL":"backend/empty.php"},{"name":"y","server":"https://speed.example/","dlURL":"backend/garbage.php","ulURL":"backend/empty.php"}]""";
        var endpoints = SpeedTestLogic.ParseLibreSpeedServers(json);
        await endpoints!.DownloadUrl.Should()
            .BeEqualTo("https://speed.example/backend/garbage.php?ckSize=100");
        await endpoints.UploadUrl.Should()
            .BeEqualTo("https://speed.example/backend/empty.php");
        await (SpeedTestLogic.ParseLibreSpeedServers("[]") == null).Should().BeTrue();
        await (SpeedTestLogic.ParseLibreSpeedServers("junk") == null).Should().BeTrue();
    }
}
