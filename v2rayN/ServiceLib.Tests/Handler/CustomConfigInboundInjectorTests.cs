namespace ServiceLib.Tests.Handler;

// SaeidN: a custom config from a phone subscription has no mixed inbound
// on the app's local port and no TUN inbound, so the core started but no
// traffic could enter in proxy or TUN mode.
public class CustomConfigInboundInjectorTests
{
    private const string CustomConfig = """
        {
          "inbounds": [{ "tag": "socks-in", "port": 1080, "protocol": "socks" }],
          "outbounds": [
            { "tag": "proxy", "protocol": "vless",
              "settings": { "address": "example.com", "port": 443, "id": "00000000-0000-0000-0000-000000000001" },
              "streamSettings": { "security": "reality" } },
            { "tag": "direct", "protocol": "freedom" }
          ],
          "routing": { "rules": [{ "type": "field", "network": "tcp,udp", "outboundTag": "proxy" }] }
        }
        """;

    private static JsonObject Parse(string json) => (JsonObject)JsonUtils.ParseJson(json)!;

    [Test]
    public async Task ProxyMode_AddsMixedInboundOnLocalPort()
    {
        var result = CustomConfigInboundInjector.Inject(CustomConfig, 10808, false, 9000, null);
        var inbounds = (JsonArray)Parse(result)["inbounds"]!;

        await inbounds.Count.Should().BeEqualTo(2);
        var mixed = inbounds.OfType<JsonObject>().First(t => t["protocol"]!.GetValue<string>() == "mixed");
        await mixed["port"]!.GetValue<int>().Should().BeEqualTo(10808);
    }

    [Test]
    public async Task TunMode_AddsTunInboundAndPerAppBalancerRule()
    {
        var result = CustomConfigInboundInjector.Inject(CustomConfig, 10808, true, 1500, ["firefox.exe"]);
        var root = Parse(result);
        var inbounds = (JsonArray)root["inbounds"]!;

        await inbounds.OfType<JsonObject>().Any(t => t["protocol"]!.GetValue<string>() == "tun")
            .Should().BeTrue();
        var rules = (JsonArray)((JsonObject)root["routing"]!)["rules"]!;
        // S17: balancer rule, not a direct rule (hot toggle).
        await rules.OfType<JsonObject>().Any(t =>
            t["balancerTag"]?.GetValue<string>() == Global.PerAppBalancerTag
            && t["process"] is JsonArray process
            && process.Any(p => p!.GetValue<string>() == "firefox.exe")).Should().BeTrue();
    }

    [Test]
    public async Task SocksOnlyOnLocalPort_UpgradedToMixedInPlace()
    {
        // The typical phone template: socks-only on 10808. Browsers speak
        // HTTP proxy to the system-proxy port, so this must become mixed
        // without adding a second inbound on the same port.
        const string config = """
            { "inbounds": [{ "tag": "socks", "port": 10808, "protocol": "socks",
                             "settings": { "auth": "noauth", "udp": true } }],
              "outbounds": [{ "tag": "proxy", "protocol": "freedom" }] }
            """;

        var result = CustomConfigInboundInjector.Inject(config, 10808, false, 9000, null);
        var inbounds = (JsonArray)Parse(result)["inbounds"]!;

        await inbounds.Count.Should().BeEqualTo(1);
        await ((JsonObject)inbounds[0]!)["protocol"]!.GetValue<string>().Should().BeEqualTo("mixed");
    }

    [Test]
    public async Task AndroidTunInbound_NormalizedWithGatewayAndDnsRules()
    {
        const string config = """
            { "inbounds": [
                { "tag": "socks", "port": 10808, "protocol": "mixed" },
                { "tag": "tun", "protocol": "tun", "settings": { "name": "xray0", "MTU": 1500 } } ],
              "outbounds": [
                { "tag": "proxy", "protocol": "freedom" },
                { "tag": "direct", "protocol": "freedom" } ],
              "routing": { "rules": [{ "type": "field", "network": "tcp,udp", "outboundTag": "proxy" }] } }
            """;

        var result = CustomConfigInboundInjector.Inject(config, 10808, true, 1500, ["firefox.exe"]);
        var root = Parse(result);
        var tun = ((JsonArray)root["inbounds"]!).OfType<JsonObject>()
            .First(t => t["protocol"]!.GetValue<string>() == "tun");
        var settings = (JsonObject)tun["settings"]!;
        await settings.ContainsKey("gateway").Should().BeTrue();
        await settings.ContainsKey("autoSystemRoutingTable").Should().BeTrue();

        var outbounds = (JsonArray)root["outbounds"]!;
        await outbounds.OfType<JsonObject>().Any(t => t["tag"]!.GetValue<string>() == "dns")
            .Should().BeTrue();
        var rules = (JsonArray)((JsonObject)root["routing"]!)["rules"]!;
        await rules.OfType<JsonObject>().Any(t =>
            t["outboundTag"]!.GetValue<string>() == "dns" && t["port"]!.GetValue<string>() == "53")
            .Should().BeTrue();
    }

    [Test]
    public async Task ExistingInbounds_Unchanged()
    {
        const string config = """
            { "inbounds": [
                { "tag": "socks", "port": 10808, "protocol": "mixed" } ],
              "outbounds": [{ "tag": "proxy", "protocol": "freedom" }] }
            """;

        var result = CustomConfigInboundInjector.Inject(config, 10808, false, 9000, null);

        await result.Should().BeEqualTo(config);
    }

    [Test]
    public async Task StringPortOnLocalPort_NotDuplicatedInTunMode()
    {
        // Xray accepts "10808" as a string; missing it added a second
        // inbound on the same port and the core died on bind in TUN mode.
        const string config = """
            { "inbounds": [{ "tag": "socks", "port": "10808", "protocol": "socks" }],
              "outbounds": [
                { "tag": "proxy", "protocol": "hysteria2" },
                { "tag": "direct", "protocol": "freedom" } ] }
            """;

        var result = CustomConfigInboundInjector.Inject(config, 10808, true, 1500, null);
        var inbounds = (JsonArray)Parse(result)["inbounds"]!;

        await inbounds.OfType<JsonObject>()
            .Count(t => t["port"]?.GetValue<int>() == 10808).Should().BeEqualTo(1);
        await inbounds.OfType<JsonObject>().Any(t => t["protocol"]!.GetValue<string>() == "tun")
            .Should().BeTrue();
    }

    [Test]
    public async Task DuplicateLocalPortAndTunInbounds_Removed()
    {
        const string config = """
            { "inbounds": [
                { "tag": "socks", "port": 10808, "protocol": "socks" },
                { "tag": "http", "port": 10808, "protocol": "http" },
                { "tag": "tun", "protocol": "tun", "settings": { "name": "xray0" } },
                { "tag": "tun2", "protocol": "tun", "settings": { "name": "xray0" } } ],
              "outbounds": [
                { "tag": "proxy", "protocol": "freedom" },
                { "tag": "direct", "protocol": "freedom" } ] }
            """;

        var result = CustomConfigInboundInjector.Inject(config, 10808, true, 1500, null);
        var inbounds = (JsonArray)Parse(result)["inbounds"]!;

        await inbounds.Count.Should().BeEqualTo(2);
        await inbounds.OfType<JsonObject>()
            .Count(t => t["protocol"]!.GetValue<string>() == "tun").Should().BeEqualTo(1);
    }

    [Test]
    public async Task OnlyLocalInbound_SpeedtestBindsOnlyTestPort()
    {
        // The delay-test core must not re-bind the config's own 10808,
        // which the running main core already holds.
        const string config = """
            { "inbounds": [
                { "tag": "socks", "port": 10808, "protocol": "socks" },
                { "tag": "tun", "protocol": "tun" } ],
              "outbounds": [{ "tag": "proxy", "protocol": "freedom" }] }
            """;

        var result = CustomConfigInboundInjector.Inject(config, 21080, false, 0, null,
            onlyLocalInbound: true);
        var inbounds = (JsonArray)Parse(result)["inbounds"]!;

        await inbounds.Count.Should().BeEqualTo(1);
        var only = (JsonObject)inbounds[0]!;
        await only["protocol"]!.GetValue<string>().Should().BeEqualTo("mixed");
        await only["port"]!.GetValue<int>().Should().BeEqualTo(21080);
    }

    [Test]
    public async Task Unparseable_Unchanged()
    {
        var result = CustomConfigInboundInjector.Inject("not json", 10808, true, 9000, ["firefox.exe"]);

        await result.Should().BeEqualTo("not json");
    }

    // SaeidN S6: every phone-template shape must end with exactly one
    // inbound binding the local port and, in TUN mode, a TUN inbound —
    // a second bind is the "Only one usage of each socket address"
    // failure, duplicate tags make Xray refuse to start at all.
    private static int CountBindingLocalPort(JsonObject root)
    {
        var count = 0;
        var inbounds = root["inbounds"] as JsonArray ?? [];
        foreach (var inbound in inbounds.OfType<JsonObject>())
        {
            var port = inbound.FirstOrDefault(t =>
                t.Key.Equals("port", StringComparison.OrdinalIgnoreCase)).Value;
            var binds = port switch
            {
                JsonValue value when value.TryGetValue<int>(out var number) => number == 10808,
                JsonValue value when value.TryGetValue<double>(out var number) => (int)number == 10808,
                JsonValue value when value.TryGetValue<string>(out var text)
                    => text.Split('-') is [var from, ..]
                       && int.TryParse(from.Trim(), out var start)
                       && start <= 10808
                       && 10808 <= (text.Split('-') is [_, var to] && int.TryParse(to.Trim(), out var end)
                           ? end
                           : start),
                _ => false,
            };
            if (binds)
            {
                count++;
            }
        }
        // A surviving legacy singular inbound would bind in addition.
        if (root["inbound"] is JsonObject)
        {
            count++;
        }
        return count;
    }

    private static async Task AssertShape(string config, bool tunEnabled = true)
    {
        var result = CustomConfigInboundInjector.Inject(config, 10808, tunEnabled, 1500, ["firefox.exe"]);
        var root = Parse(result);
        var inbounds = (JsonArray)root["inbounds"]!;

        await CountBindingLocalPort(root).Should().BeEqualTo(1);
        await root.ContainsKey("inbound").Should().BeFalse();
        var tags = inbounds.OfType<JsonObject>()
            .Select(t => t["tag"]?.GetValue<string>())
            .Where(t => t != null)
            .ToList();
        await tags.Count.Should().BeEqualTo(tags.Distinct().Count());
        if (tunEnabled)
        {
            await inbounds.OfType<JsonObject>().Count(t =>
                string.Equals(t["protocol"]?.GetValue<string>(), "tun",
                    StringComparison.OrdinalIgnoreCase)).Should().BeEqualTo(1);
        }
    }

    [Test]
    public async Task LegacySingularInboundOnly_FoldedAndUpgraded()
    {
        await AssertShape("""
            { "inbound": { "tag": "socks", "port": 10808, "protocol": "socks" },
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """);
    }

    [Test]
    public async Task LegacySingularInboundBesideArray_NotDoubleBound()
    {
        // Xray builds the singular inbound in addition to the array:
        // both on 10808 was a guaranteed bind failure.
        await AssertShape("""
            { "inbound": { "tag": "socks", "port": 10808, "protocol": "socks" },
              "inbounds": [{ "tag": "socks", "port": 10808, "protocol": "mixed" }],
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """);
    }

    [Test]
    public async Task LegacySingularTunInbound_FoldedAndNormalized()
    {
        await AssertShape("""
            { "inbound": { "tag": "tun", "protocol": "tun", "settings": { "name": "xray0" } },
              "inbounds": [{ "tag": "socks", "port": 10808, "protocol": "socks" }],
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """);
    }

    [Test]
    public async Task LegacySingularOutboundOnly_Folded()
    {
        const string config = """
            { "inbounds": [{ "tag": "socks", "port": 10808, "protocol": "socks" }],
              "outbound": { "tag": "proxy", "protocol": "hysteria2" } }
            """;

        var root = Parse(CustomConfigInboundInjector.Inject(config, 10808, true, 1500, null));

        await root.ContainsKey("outbound").Should().BeFalse();
        await ((JsonArray)root["outbounds"]!).OfType<JsonObject>()
            .Any(t => t["tag"]!.GetValue<string>() == "proxy").Should().BeTrue();
        await AssertShape(config);
    }

    [Test]
    public async Task LegacyOutboundDuplicateTag_Removed()
    {
        await AssertShape("""
            { "inbounds": [{ "tag": "socks", "port": 10808, "protocol": "socks" }],
              "outbound": { "tag": "proxy", "protocol": "freedom" },
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """);
    }

    [Test]
    public async Task DokodemoDoorOnLocalPort_Removed()
    {
        await AssertShape("""
            { "inbounds": [
                { "tag": "dns-in", "port": 10808, "protocol": "dokodemo-door",
                  "settings": { "address": "1.1.1.1", "port": 53, "network": "udp" } },
                { "tag": "socks", "port": 10808, "protocol": "socks" } ],
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """);
    }

    [Test]
    public async Task NonProxyInboundsOnLocalPort_Removed()
    {
        await AssertShape("""
            { "inbounds": [
                { "tag": "ss-in", "port": 10808, "protocol": "shadowsocks" },
                { "tag": "wg-in", "port": 10808, "protocol": "wireguard" },
                { "tag": "http", "port": "10800-10820", "protocol": "http" } ],
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """);
    }

    [Test]
    public async Task ListenVariants_OnlyOneBindsLocalPort()
    {
        await AssertShape("""
            { "inbounds": [
                { "tag": "socks", "listen": "0.0.0.0", "port": 10808, "protocol": "socks" },
                { "tag": "socks6", "listen": "::", "port": 10808, "protocol": "socks" },
                { "tag": "socks-lo", "listen": "127.0.0.1", "port": 10808, "protocol": "http" } ],
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """);
    }

    [Test]
    public async Task LocalInboundOnLanListen_MovedToLoopback()
    {
        const string config = """
            { "inbounds": [{ "tag": "socks", "listen": "192.168.1.5", "port": 10808,
                             "protocol": "socks" }],
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """;

        var root = Parse(CustomConfigInboundInjector.Inject(config, 10808, true, 1500, null));
        var local = ((JsonArray)root["inbounds"]!).OfType<JsonObject>()
            .First(t => t["protocol"]!.GetValue<string>() == "mixed");

        await local["listen"]!.GetValue<string>().Should().BeEqualTo("127.0.0.1");
        await AssertShape(config);
    }

    [Test]
    public async Task CapitalizedKeys_Recognised()
    {
        // Go's JSON matching is case-insensitive: "Port" binds too.
        await AssertShape("""
            { "inbounds": [{ "Tag": "socks", "Port": 10808, "Protocol": "socks" }],
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """);
    }

    [Test]
    public async Task DuplicateInboundTags_Renamed()
    {
        await AssertShape("""
            { "inbounds": [
                { "tag": "socks", "port": 10808, "protocol": "mixed" },
                { "tag": "socks", "port": 10809, "protocol": "http" },
                { "tag": "socks", "protocol": "tun", "settings": { "name": "xray0" } } ],
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """);
    }

    [Test]
    public async Task InboundsAsSingleObject_Folded()
    {
        await AssertShape("""
            { "inbounds": { "tag": "socks", "port": 10808, "protocol": "socks" },
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """);
    }

    [Test]
    public async Task TunInboundWithLocalPort_Replaced()
    {
        await AssertShape("""
            { "inbounds": [
                { "tag": "tun", "port": 10808, "protocol": "tun" },
                { "tag": "socks", "port": 10808, "protocol": "socks" } ],
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """);
    }

    [Test]
    public async Task DnsServersNonString_DoNotAbortInjection()
    {
        // A numeric/object dns server used to throw inside the fakedns
        // check and abort the whole injection, leaving no TUN inbound.
        await AssertShape("""
            { "inbounds": [{ "tag": "socks", "port": 10808, "protocol": "socks",
                             "sniffing": { "enabled": true, "destOverride": [1, "http"] } }],
              "dns": { "servers": [123, { "address": "fakedns" }] },
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """);
    }

    [Test]
    public async Task CustomInboundTags_UsedInTunDnsRule()
    {
        const string config = """
            { "inbounds": [
                { "tag": "socks-in", "port": 10808, "protocol": "mixed" },
                { "tag": "tun-in", "protocol": "tun", "settings": { "name": "xray0" } } ],
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" },
                            { "tag": "direct", "protocol": "freedom" }] }
            """;

        var root = Parse(CustomConfigInboundInjector.Inject(config, 10808, true, 1500, null));
        var rules = (JsonArray)((JsonObject)root["routing"]!)["rules"]!;
        var dnsRule = rules.OfType<JsonObject>().First(t =>
            t["outboundTag"]!.GetValue<string>() == "dns"
            && t["inboundTag"] is JsonArray);
        var inboundTags = ((JsonArray)dnsRule["inboundTag"]!)
            .Select(t => t!.GetValue<string>()).ToList();

        await inboundTags.Contains("tun-in").Should().BeTrue();
        await inboundTags.Contains("socks-in").Should().BeTrue();
    }

    [Test]
    public async Task OnlyLocalInbound_LegacyInboundAlsoRemoved()
    {
        const string config = """
            { "inbound": { "tag": "socks", "port": 10808, "protocol": "socks" },
              "inbounds": [{ "tag": "tun", "protocol": "tun" }],
              "outbounds": [{ "tag": "proxy", "protocol": "hysteria2" }] }
            """;

        var root = Parse(CustomConfigInboundInjector.Inject(config, 21080, false, 0, null,
            onlyLocalInbound: true));
        var inbounds = (JsonArray)root["inbounds"]!;

        await root.ContainsKey("inbound").Should().BeFalse();
        await inbounds.Count.Should().BeEqualTo(1);
        await ((JsonObject)inbounds[0]!)["port"]!.GetValue<int>().Should().BeEqualTo(21080);
    }

    // SaeidN S11: Iran preset inside a Custom config. His main group is
    // all Custom; the preset used to skip Custom, so banking/gov sites
    // went through the tunnel and did not open with the toggle on.
    private static List<JsonObject> RulesOf(JsonObject root)
        => ((JsonArray)((JsonObject)root["routing"]!)["rules"]!).OfType<JsonObject>().ToList();

    private static bool RuleHasDomain(JsonObject rule, string domain)
        => rule["domain"] is JsonArray domains
           && domains.Any(d => d!.GetValue<string>() == domain);

    [Test]
    public async Task IranPreset_CustomConfig_DirectRulesBeforeOwnRules()
    {
        var root = Parse(CustomConfigInboundInjector.Inject(
            CustomConfig, 10808, true, 1500, ["firefox.exe"], iranPreset: true));
        var rules = RulesOf(root);

        // TUN self-protection/Per-App first, then Iran direct, then the
        // config's own catch-all proxy rule last.
        var perAppIndex = rules.FindIndex(t =>
            t["process"] is JsonArray process
            && process.Any(p => p!.GetValue<string>() == "firefox.exe")
            && t["port"] == null);
        var bankIndex = rules.FindIndex(t => RuleHasDomain(t, "domain:bankmellat.ir"));
        var irIndex = rules.FindIndex(t => RuleHasDomain(t, "domain:ir"));
        var geoipIndex = rules.FindIndex(t =>
            t["ip"] is JsonArray ips && ips.Any(i => i!.GetValue<string>() == "geoip:ir"));
        var ownIndex = rules.FindIndex(t => t["network"]?.GetValue<string>() == "tcp,udp");

        await (perAppIndex >= 0).Should().BeTrue();
        await (bankIndex > perAppIndex).Should().BeTrue();
        await (irIndex > bankIndex).Should().BeTrue();
        await (geoipIndex > irIndex).Should().BeTrue();
        await (ownIndex > geoipIndex).Should().BeTrue();
        await rules[bankIndex]["outboundTag"]!.GetValue<string>().Should().BeEqualTo("direct");
        await RuleHasDomain(rules[bankIndex], "domain:gov.ir").Should().BeTrue();
        await RuleHasDomain(rules[bankIndex], "domain:shaparak.ir").Should().BeTrue();
        // geoip:ir needs resolution: IPIfNonMatch, not AsIs.
        await ((JsonObject)root["routing"]!)["domainStrategy"]!.GetValue<string>()
            .Should().BeEqualTo("IPIfNonMatch");
    }

    [Test]
    public async Task IranPreset_NoDirectOutbound_AddsFreedomAndIranDns()
    {
        const string config = """
            { "inbounds": [{ "tag": "socks", "port": 10808, "protocol": "mixed" }],
              "outbounds": [{ "tag": "proxy", "protocol": "vless",
                              "settings": { "address": "example.com", "port": 443,
                                            "id": "00000000-0000-0000-0000-000000000001" } }],
              "dns": { "servers": ["8.8.8.8"] },
              "routing": { "domainStrategy": "AsIs",
                           "rules": [{ "type": "field", "network": "tcp,udp", "outboundTag": "proxy" }] } }
            """;

        var root = Parse(CustomConfigInboundInjector.Inject(
            config, 10808, false, 0, null, iranPreset: true));

        var direct = ((JsonArray)root["outbounds"]!).OfType<JsonObject>()
            .First(t => t["tag"]!.GetValue<string>() == "direct");
        await direct["protocol"]!.GetValue<string>().Should().BeEqualTo("freedom");
        await ((JsonObject)direct["settings"]!)["domainStrategy"]!.GetValue<string>()
            .Should().BeEqualTo("UseIP");
        var servers = (JsonArray)((JsonObject)root["dns"]!)["servers"]!;
        var first = (JsonObject)servers[0]!;
        await first["address"]!.GetValue<string>().Should().BeEqualTo("178.22.122.100");
        await ((JsonArray)first["domains"]!).Any(d => d!.GetValue<string>() == "domain:ir")
            .Should().BeTrue();
        await ((JsonObject)root["routing"]!)["domainStrategy"]!.GetValue<string>()
            .Should().BeEqualTo("IPIfNonMatch");
        await RulesOf(root).Any(t => RuleHasDomain(t, "domain:ir")).Should().BeTrue();
    }

    [Test]
    public async Task IranPresetOff_CustomConfigUntouchedByPreset()
    {
        // Toggling off regenerates from the source: no Iran rules/DNS.
        var root = Parse(CustomConfigInboundInjector.Inject(
            CustomConfig, 10808, true, 1500, null, iranPreset: false));

        await RulesOf(root).Any(t => RuleHasDomain(t, "domain:ir")).Should().BeFalse();
        await root.ContainsKey("dns").Should().BeFalse();
    }

    [Test]
    public async Task IranPreset_SingboxShapedCustom_NotInjected()
    {
        const string config = """
            { "inbounds": [{ "type": "mixed", "tag": "mixed-in", "listen_port": 10808 }],
              "outbounds": [{ "type": "direct", "tag": "direct" },
                            { "type": "selector", "tag": "proxy" }],
              "route": { "rules": [] } }
            """;

        var root = Parse(CustomConfigInboundInjector.Inject(
            config, 10808, false, 0, null, iranPreset: true));

        await root.ContainsKey("routing").Should().BeFalse();
        await root.ContainsKey("dns").Should().BeFalse();
    }

    [Test]
    public async Task IranPreset_AlreadyInjected_NotDuplicated()
    {
        var once = CustomConfigInboundInjector.Inject(
            CustomConfig, 10808, true, 1500, null, iranPreset: true);
        var twice = Parse(CustomConfigInboundInjector.Inject(
            once, 10808, true, 1500, null, iranPreset: true));

        await RulesOf(twice).Count(t => RuleHasDomain(t, "domain:ir")).Should().BeEqualTo(1);
        var servers = (JsonArray)((JsonObject)twice["dns"]!)["servers"]!;
        await servers.Count(t => t is JsonObject server
            && server["address"]?.GetValue<string>() == "178.22.122.100").Should().BeEqualTo(1);
    }

    // SaeidN S12: injected TUN must route IPv6 too and cap jumbo MTU,
    // else AAAA sites bypass/half-open while IPv4 sites work.
    [Test]
    public async Task TunMode_RoutesIPv6CapsMtuAndBlocksLeaks()
    {
        const string config = """
            { "inbounds": [
                { "tag": "socks", "port": 10808, "protocol": "mixed" },
                { "tag": "tun", "protocol": "tun",
                  "settings": { "name": "xray0", "MTU": 9000,
                                "gateway": ["172.18.0.1/30"],
                                "autoSystemRoutingTable": ["0.0.0.0/0"] } } ],
              "outbounds": [{ "tag": "proxy", "protocol": "freedom" }] }
            """;

        var result = CustomConfigInboundInjector.Inject(config, 10808, true, 9000, null);
        var tun = ((JsonArray)Parse(result)["inbounds"]!).OfType<JsonObject>()
            .First(t => t["protocol"]!.GetValue<string>() == "tun");
        var settings = (JsonObject)tun["settings"]!;

        var routes = ((JsonArray)settings["autoSystemRoutingTable"]!)
            .Select(t => t!.GetValue<string>()).ToList();
        await routes.Should().Contain("::/0");
        var gateway = ((JsonArray)settings["gateway"]!)
            .Select(t => t!.GetValue<string>()).ToList();
        await gateway.Any(t => t.Contains(':')).Should().BeTrue();
        await settings["MTU"]!.GetValue<int>().Should().BeEqualTo(1280);
        await settings.ContainsKey("autoSystemWfpBlockLeak").Should().BeTrue();
        // S13: WFP leak block without TUN dns made Xray refuse to start.
        var dns = ((JsonArray)settings["dns"]!).Select(t => t!.GetValue<string>()).ToList();
        await dns.Count.Should().BeGreaterThan(0);
    }

    // SaeidN S13 regression: his exact shape — Custom Hysteria2, TUN on,
    // Per-App off, Iran preset off — failed to start on S12 with
    // "autoSystemWfpBlockLeak ... needs dns to be set".
    [Test]
    public async Task TunMode_CustomHysteria2_WfpBlockHasTunDns()
    {
        const string config = """
            { "inbounds": [{ "tag": "socks", "port": 10808, "protocol": "socks" }],
              "outbounds": [
                { "tag": "proxy", "protocol": "hysteria",
                  "settings": { "address": "example.com", "port": 8443, "version": 2 } },
                { "tag": "direct", "protocol": "freedom" } ],
              "routing": { "rules": [{ "type": "field", "network": "tcp,udp", "outboundTag": "proxy" }] } }
            """;

        var result = CustomConfigInboundInjector.Inject(config, 10808, true, 1500, null);
        var tun = ((JsonArray)Parse(result)["inbounds"]!).OfType<JsonObject>()
            .First(t => t["protocol"]!.GetValue<string>() == "tun");
        var settings = (JsonObject)tun["settings"]!;

        await settings.ContainsKey("autoSystemWfpBlockLeak").Should().BeTrue();
        var dns = ((JsonArray)settings["dns"]!).Select(t => t!.GetValue<string>()).ToList();
        await dns.Count.Should().BeGreaterThan(0);
        var routes = ((JsonArray)settings["autoSystemRoutingTable"]!)
            .Select(t => t!.GetValue<string>()).ToList();
        await routes.Should().Contain("0.0.0.0/0");
        await routes.Should().Contain("::/0");
    }

    // S13: Iran preset inside Custom config carries private CIDRs direct.
    [Test]
    public async Task IranPreset_Custom_PrivateCidrsDirectBeforeCatchAll()
    {
        var result = CustomConfigInboundInjector.Inject(
            CustomConfig, 10808, true, 1500, null, iranPreset: true);
        var rules = RulesOf(Parse(result));
        var privateRule = rules.FirstOrDefault(t => t["ip"] is JsonArray ips
            && ips.Any(i => i!.GetValue<string>() == "192.168.0.0/16"));
        await (privateRule != null).Should().BeTrue();
        await privateRule!["outboundTag"]!.GetValue<string>().Should().BeEqualTo("direct");
        var catchAll = rules.FindIndex(t => t["network"]?.GetValue<string>() == "tcp,udp");
        await (rules.IndexOf(privateRule) < catchAll).Should().BeTrue();
    }
}
