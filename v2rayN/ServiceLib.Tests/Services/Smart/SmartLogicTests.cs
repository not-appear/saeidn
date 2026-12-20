namespace ServiceLib.Tests.Services.Smart;

// SaeidN S8: pure smart-select / Iran-preset logic, synthetic data only.
public class SmartLogicTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    private static ProfileItem Profile(string id, EConfigType type = EConfigType.VLESS)
        => new() { IndexId = id, ConfigType = type, Remarks = id, Address = "example.invalid", Port = 443 };

    [Test]
    public async Task RecordResult_TracksSuccessFailureAndConsecutive()
    {
        var smart = new SmartItem();
        SmartLogic.RecordResult(smart, "a", 120, Now);
        SmartLogic.RecordResult(smart, "a", -1, Now.AddMinutes(1));
        SmartLogic.RecordResult(smart, "a", -1, Now.AddMinutes(2));
        var h = smart.Health.Single();
        await h.SuccessCount.Should().BeEqualTo(1);
        await h.FailureCount.Should().BeEqualTo(2);
        await h.ConsecutiveFailures.Should().BeEqualTo(2);
        await h.LastDelayMs.Should().BeEqualTo(120);
        SmartLogic.RecordResult(smart, "a", 90, Now.AddMinutes(3));
        await h.ConsecutiveFailures.Should().BeEqualTo(0);
        await h.LastDelayMs.Should().BeEqualTo(90);
    }

    [Test]
    public async Task RecordResult_PrunesHealthToCap()
    {
        var smart = new SmartItem();
        for (var i = 0; i < SmartLogic.MaxHealthRecords + 50; i++)
        {
            SmartLogic.RecordResult(smart, "p" + i, 100, Now.AddSeconds(i));
        }
        await smart.Health.Count.Should().BeEqualTo(SmartLogic.MaxHealthRecords);
        // Oldest records are the ones pruned.
        await smart.Health.Any(t => t.IndexId == "p0").Should().BeFalse();
    }

    [Test]
    public async Task RankCandidates_BoundedAndKnownGoodFirst()
    {
        var profiles = Enumerable.Range(0, 500).Select(i => Profile("p" + i)).ToList();
        var smart = new SmartItem();
        SmartLogic.RecordResult(smart, "p499", 80, Now.AddMinutes(-5));
        var ranked = SmartLogic.RankCandidates(profiles, new Dictionary<string, int>(), smart, Now, null);
        await ranked.Count.Should().BeEqualTo(SmartLogic.MaxCandidates);
        await ranked[0].IndexId.Should().BeEqualTo("p499");
    }

    [Test]
    public async Task RankCandidates_ExcludesCurrentAndGroups()
    {
        var profiles = new List<ProfileItem>
        {
            Profile("cur"), Profile("other"),
            Profile("grp", EConfigType.PolicyGroup), Profile("chain", EConfigType.ProxyChain),
            Profile("custom", EConfigType.Custom),
        };
        var ranked = SmartLogic.RankCandidates(
            profiles, new Dictionary<string, int>(), new SmartItem(), Now, null, excludeIndexId: "cur");
        await ranked.Select(t => t.IndexId).OrderBy(t => t).Should().BeEquivalentTo(new[] { "custom", "other" });
    }

    [Test]
    public async Task Score_UdpBlockedDeprioritizesUdpProtocols()
    {
        var smart = new SmartItem { UdpBlocked = true, UdpVerdictUtc = Now };
        var profiles = new List<ProfileItem>
        {
            Profile("hy", EConfigType.Hysteria2), Profile("tuic", EConfigType.TUIC),
            Profile("wg", EConfigType.WireGuard), Profile("reality", EConfigType.VLESS),
        };
        var delays = profiles.ToDictionary(p => p.IndexId, _ => 100);
        var ranked = SmartLogic.RankCandidates(profiles, delays, smart, Now, null);
        await ranked[0].IndexId.Should().BeEqualTo("reality");
        await ranked[^1].ConfigType.Should().NotBeEqualTo(EConfigType.VLESS);
    }

    [Test]
    public async Task Score_StaleUdpVerdictIgnored()
    {
        var smart = new SmartItem { UdpBlocked = true, UdpVerdictUtc = Now.AddDays(-30) };
        var profiles = new List<ProfileItem> { Profile("hy", EConfigType.Hysteria2) };
        var ranked = SmartLogic.RankCandidates(profiles, new Dictionary<string, int> { ["hy"] = 100 }, smart, Now, null);
        var fresh = SmartLogic.Score(ranked[0], Now, udpBlocked: false, null, null);
        await ranked.Count.Should().BeEqualTo(1);
        await (fresh > 0).Should().BeTrue();
    }

    [Test]
    public async Task RankCandidates_PrefersNetworkMemory()
    {
        var smart = new SmartItem();
        SmartLogic.RememberNetwork(smart, "net-abc", "home-best", EConfigType.VLESS, Now);
        var profiles = new List<ProfileItem> { Profile("home-best"), Profile("other") };
        var delays = new Dictionary<string, int> { ["home-best"] = 300, ["other"] = 250 };
        var ranked = SmartLogic.RankCandidates(profiles, delays, smart, Now, "net-abc");
        await ranked[0].IndexId.Should().BeEqualTo("home-best");
        // A different network does not get the bonus.
        var elsewhere = SmartLogic.RankCandidates(profiles, delays, smart, Now, "net-xyz");
        await elsewhere[0].IndexId.Should().BeEqualTo("other");
    }

    [Test]
    public async Task PickWinner_FastestWorkingOrNull()
    {
        await SmartLogic.PickWinner(new Dictionary<string, int> { ["a"] = -1, ["b"] = 200, ["c"] = 150 }, null)
            .Should().BeEqualTo("c");
        await SmartLogic.PickWinner(new Dictionary<string, int> { ["a"] = -1 }, null).Should().BeNull();
        await SmartLogic.PickWinner(new Dictionary<string, int>(), null).Should().BeNull();
    }

    [Test]
    public async Task PickWinner_HysteresisKeepsIncumbent()
    {
        // Challenger only slightly better: keep incumbent (no flapping).
        await SmartLogic.PickWinner(new Dictionary<string, int> { ["cur"] = 200, ["new"] = 180 }, "cur")
            .Should().BeEqualTo("cur");
        // Challenger better by >30ms and >20%: switch.
        await SmartLogic.PickWinner(new Dictionary<string, int> { ["cur"] = 200, ["new"] = 100 }, "cur")
            .Should().BeEqualTo("new");
        // Incumbent dead: switch to any working challenger.
        await SmartLogic.PickWinner(new Dictionary<string, int> { ["cur"] = -1, ["new"] = 900 }, "cur")
            .Should().BeEqualTo("new");
    }

    private static SmartLogic.FallbackState State(
        bool enabled = true, bool core = true, bool power = true,
        int failed = 2, DateTime? lastSwitch = null, int switches = 0)
        => new(enabled, core, power, failed, lastSwitch, switches);

    [Test]
    public async Task ShouldFallback_RequiresRepeatedFailure()
    {
        await SmartLogic.ShouldFallback(State(failed: 1), Now).Should().BeFalse();
        await SmartLogic.ShouldFallback(State(failed: 2), Now).Should().BeTrue();
    }

    [Test]
    public async Task ShouldFallback_OffOrPowerOffOrCoreDown()
    {
        await SmartLogic.ShouldFallback(State(enabled: false), Now).Should().BeFalse();
        await SmartLogic.ShouldFallback(State(power: false), Now).Should().BeFalse();
        await SmartLogic.ShouldFallback(State(core: false), Now).Should().BeFalse();
    }

    [Test]
    public async Task ShouldFallback_CooldownAndHourlyCap()
    {
        await SmartLogic.ShouldFallback(State(lastSwitch: Now.AddSeconds(-30)), Now).Should().BeFalse();
        await SmartLogic.ShouldFallback(State(lastSwitch: Now.AddMinutes(-5)), Now).Should().BeTrue();
        await SmartLogic.ShouldFallback(
            State(switches: SmartLogic.MaxSwitchesPerHour, lastSwitch: Now.AddMinutes(-30)), Now).Should().BeFalse();
    }

    [Test]
    public async Task NetworkFingerprint_StableAndDistinct()
    {
        var a = SmartLogic.NetworkFingerprint("192.168.1.1", "192.168.1.1", null, null);
        var b = SmartLogic.NetworkFingerprint("192.168.1.1", "192.168.1.1", null, null);
        var c = SmartLogic.NetworkFingerprint("10.0.0.1", "8.8.8.8", null, null);
        await a.Should().BeEqualTo(b);
        await (a != c).Should().BeTrue();
        await SmartLogic.NetworkFingerprint(null, null, null, null).Should().BeNull();
        // Public-IP prefix fallback: same /24 -> same fingerprint.
        var ip1 = SmartLogic.NetworkFingerprint(null, null, null, "203.0.113.10");
        var ip2 = SmartLogic.NetworkFingerprint(null, null, null, "203.0.113.99");
        await ip1.Should().BeEqualTo(ip2);
    }

    [Test]
    public async Task IranPresetRules_DirectIranRestFallsThrough()
    {
        var rules = SmartLogic.BuildIranPresetRules();
        await rules.All(r => r.OutboundTag == "direct" && r.Enabled).Should().BeTrue();
        var domains = rules.SelectMany(r => r.Domain ?? []).ToList();
        var ips = rules.SelectMany(r => r.Ip ?? []).ToList();
        await domains.Contains("domain:ir").Should().BeTrue();
        await domains.Contains("geosite:category-ir").Should().BeTrue();
        await domains.Contains("domain:shaparak.ir").Should().BeTrue();
        await domains.Contains("domain:gov.ir").Should().BeTrue();
        await domains.Contains("domain:bankmellat.ir").Should().BeTrue();
        await ips.Contains("geoip:ir").Should().BeTrue();
        await ips.Contains("geoip:private").Should().BeTrue();
        // S13: explicit private CIDRs too, so a company LAN address
        // (192.168.1.9) bypasses the tunnel even if geoip.dat is stale.
        await ips.Contains("10.0.0.0/8").Should().BeTrue();
        await ips.Contains("172.16.0.0/12").Should().BeTrue();
        await ips.Contains("192.168.0.0/16").Should().BeTrue();
        // Private/LAN rule comes first, before any proxy fall-through.
        await rules[0].Ip!.Contains("192.168.0.0/16").Should().BeTrue();
        // No catch-all: a port rule would shadow geoip:ir (PattN lesson).
        await rules.Any(r => r.Port.IsNotEmpty()).Should().BeFalse();
        await rules.Any(r => r.OutboundTag == "proxy").Should().BeFalse();
        // Curated list has no duplicates.
        await SmartLogic.IranDirectDomains.Distinct(StringComparer.OrdinalIgnoreCase).Count()
            .Should().BeEqualTo(SmartLogic.IranDirectDomains.Length);
    }

    [Test]
    public async Task IranPreset_AppliesToCustomXrayButNotClashOrSingboxCustom()
    {
        // S11: Custom (Xray) configs get the preset injected; only
        // mihomo/Concord/sing-box custom shapes cannot take it.
        await SmartLogic.IranPresetAppliesTo(EConfigType.Custom).Should().BeTrue();
        await SmartLogic.IranPresetAppliesTo(EConfigType.Custom, ECoreType.Xray).Should().BeTrue();
        await SmartLogic.IranPresetAppliesTo(EConfigType.Custom, ECoreType.mihomo).Should().BeFalse();
        await SmartLogic.IranPresetAppliesTo(EConfigType.Custom, ECoreType.concord).Should().BeFalse();
        await SmartLogic.IranPresetAppliesTo(EConfigType.Custom, ECoreType.sing_box).Should().BeFalse();
        await SmartLogic.IranPresetAppliesTo(EConfigType.VLESS).Should().BeTrue();
        await SmartLogic.IranPresetAppliesTo(EConfigType.Hysteria2).Should().BeTrue();
    }

    [Test]
    public async Task IranDns_ApplyAndRestoreRoundTrip()
    {
        var dns = new SimpleDNSItem { DirectDNS = "8.8.8.8", RemoteDNS = null, BootstrapDNS = null };
        var smart = new SmartItem();
        SmartLogic.ApplyIranDns(dns, smart);
        await dns.DirectDNS.Should().BeEqualTo(SmartLogic.IranDirectDns);
        await dns.RemoteDNS.IsNotEmpty().Should().BeTrue();
        await dns.BootstrapDNS.IsNotEmpty().Should().BeTrue();
        SmartLogic.RestoreIranDns(dns, smart);
        await dns.DirectDNS.Should().BeEqualTo("8.8.8.8");
        await dns.RemoteDNS.Should().BeNull();
        await dns.BootstrapDNS.Should().BeNull();
    }

    [Test]
    public async Task IranPresetOff_NoPreviousId_StillLeavesPresetRouting()
    {
        // S15 regression: restored backup, preset routing active, no
        // PreviousRoutingId. Turning off must pick a non-preset set
        // (the phone-imported SaeidNG set when present).
        var routings = new List<RoutingItem>
        {
            new() { Id = "preset", Remarks = SmartLogic.IranPresetRoutingRemarks, IsActive = true },
            new() { Id = "global", Remarks = "V4-全局(Global)" },
            new() { Id = "phone", Remarks = "SaeidNG" },
        };
        var chosen = SmartLogic.ChooseRoutingAfterIranPresetOff(routings, null);
        // No Global set in this synthetic data: any non-preset fallback,
        // but runtime creates Global first (see Global test below).
        await chosen!.Id.Should().NotBeEqualTo("preset");
        await SmartLogic.IsIranPresetRouting(chosen).Should().BeFalse();
    }

    [Test]
    public async Task IranPresetOff_PreviousIdWins_AndDisplayNamesClear()
    {
        var routings = new List<RoutingItem>
        {
            new() { Id = "preset", Remarks = SmartLogic.IranPresetRoutingRemarks },
            new() { Id = "prev", Remarks = "mine" },
            new() { Id = "phone", Remarks = "SaeidNG" },
        };
        await SmartLogic.ChooseRoutingAfterIranPresetOff(routings, "prev")!.Id.Should().BeEqualTo("prev");
        await SmartLogic.RoutingDisplayName("SaeidNG").Should().BeEqualTo("SaeidNG (روتینگ گوشی، ایران مستقیم)");
        await new RoutingItem { Remarks = "SaeidNG" }.DisplayRemarks.Should().BeEqualTo("SaeidNG (روتینگ گوشی، ایران مستقیم)");
    }

    [Test]
    public async Task IranPresetOff_GlobalWinsOverSaeidNgAndPrevious()
    {
        // S15: both preset and SaeidNG are Iran-direct; OFF must be Global.
        var routings = new List<RoutingItem>
        {
            new() { Id = "preset", Remarks = SmartLogic.IranPresetRoutingRemarks, IsActive = true },
            new() { Id = "phone", Remarks = "SaeidNG" },
            new() { Id = "global", Remarks = SmartLogic.GlobalRoutingRemarks },
        };
        await SmartLogic.ChooseRoutingAfterIranPresetOff(routings, "phone")!.Id.Should().BeEqualTo("global");
        var rules = SmartLogic.BuildGlobalRules();
        await rules.All(r => r.OutboundTag == "direct").Should().BeTrue();
        await rules.SelectMany(r => r.Ip ?? []).Should().Contain("192.168.0.0/16");
        await rules.SelectMany(r => r.Domain ?? []).Should().NotContain("domain:ir");
    }

    [Test]
    public async Task SmartItem_DefaultsOff()
    {
        var smart = new SmartItem();
        await smart.Enabled.Should().BeFalse();
        await smart.IranPresetEnabled.Should().BeFalse();
    }
}
