namespace ServiceLib.Tests.CoreConfig.V2ray;

// SaeidN: S3 connected but no traffic passed in TUN or proxy mode with a
// converted routing set and Per-App on. Pin the generated config shape:
// mixed + TUN inbounds, flat VLESS Reality outbound, Per-App direct rule
// for the listed app only, and a final rule to the proxy outbound.
public class SaeidNTrafficPathTests : CoreConfigV2rayServiceTestsBase
{
    private static ProfileItem CreateVlessRealityNode()
    {
        var node = new ProfileItem
        {
            IndexId = "n-reality",
            ConfigType = EConfigType.VLESS,
            CoreType = ECoreType.Xray,
            Remarks = "reality",
            Address = "example.com",
            Port = 443,
            Password = "00000000-0000-0000-0000-000000000001",
            Network = nameof(ETransport.raw),
            StreamSecurity = Global.StreamSecurityReality,
            Sni = "www.example.com",
            Fingerprint = "chrome",
            PublicKey = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
            ShortId = "abcd",
            Subid = string.Empty,
        };
        node.SetProtocolExtra(node.GetProtocolExtra() with { Flow = "xtls-rprx-vision" });
        return node;
    }

    [Test]
    public async Task TunPerAppIranRouting_GeneratesWorkingTrafficPath()
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        config.TunModeItem.EnableTun = true;
        config.PerAppItem = new PerAppItem { Enabled = true, Apps = ["firefox.exe"] };
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var node = CreateVlessRealityNode();
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray) with
        {
            RoutingItem = new RoutingItem
            {
                Id = "r-saeidng",
                Remarks = "SaeidNG",
                DomainStrategy = Global.IPIfNonMatch,
                DomainStrategy4Singbox = string.Empty,
                FinalOutboundTag = Global.ProxyTag,
                RuleSet = JsonUtils.Serialize(new List<RulesItem>
                {
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Domain = ["geosite:category-ir"],
                    },
                    new()
                    {
                        Enabled = true,
                        RuleType = ERuleType.Routing,
                        OutboundTag = Global.DirectTag,
                        Ip = ["geoip:ir", "geoip:private"],
                    },
                }),
            }
        };

        var generated = GenerateConfig(context);
        var root = (JsonObject)JsonUtils.ParseJson(JsonUtils.Serialize(generated))!;

        var inbounds = (JsonArray)root["inbounds"]!;
        await inbounds.OfType<JsonObject>().Any(t =>
            t["protocol"]!.GetValue<string>() == "mixed" && t["port"]!.GetValue<int>() == 10808)
            .Should().BeTrue();
        await inbounds.OfType<JsonObject>().Any(t => t["protocol"]!.GetValue<string>() == "tun")
            .Should().BeTrue();

        var outbounds = (JsonArray)root["outbounds"]!;
        var proxy = outbounds.OfType<JsonObject>()
            .First(t => t["tag"]!.GetValue<string>() == Global.ProxyTag);
        await proxy["protocol"]!.GetValue<string>().Should().BeEqualTo("vless");
        var settings = (JsonObject)proxy["settings"]!;
        await settings.ContainsKey("vnext").Should().BeFalse();
        await settings["address"]!.GetValue<string>().Should().BeEqualTo("example.com");
        var stream = (JsonObject)proxy["streamSettings"]!;
        await stream["security"]!.GetValue<string>().Should().BeEqualTo("reality");

        var rules = (JsonArray)((JsonObject)root["routing"]!)["rules"]!;
        var perApp = rules.OfType<JsonObject>()
            .Where(t => t["process"] is JsonArray)
            .ToList();
        // S17: the Per-App rule points at the balancer (override flips
        // direct/proxy without a restart), DNS still to the dns outbound.
        await perApp.Any(t => t["balancerTag"]?.GetValue<string>() == Global.PerAppBalancerTag
            && ((JsonArray)t["process"]!).Select(p => p!.GetValue<string>()).Contains("firefox.exe"))
            .Should().BeTrue();
        await perApp.Any(t => t["outboundTag"]?.GetValue<string>() == Global.DnsOutboundTag
            && t["port"]?.GetValue<string>() == "53"
            && ((JsonArray)t["process"]!).Select(p => p!.GetValue<string>()).Contains("firefox.exe"))
            .Should().BeTrue();

        // Final outbound is proxy: generation omits the catch-all rule and
        // Xray falls through to the first outbound, which must be proxy.
        await ((JsonObject)outbounds[0]!)["tag"]!.GetValue<string>().Should().BeEqualTo(Global.ProxyTag);
        await rules.OfType<JsonObject>().Any(t =>
            t["domain"] is JsonArray domain
            && domain.Any(d => d!.GetValue<string>() == "geosite:category-ir")
            && t["outboundTag"]!.GetValue<string>() == Global.DirectTag).Should().BeTrue();
    }
}
