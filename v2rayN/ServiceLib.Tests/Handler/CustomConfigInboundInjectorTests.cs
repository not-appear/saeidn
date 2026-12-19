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
    public async Task TunMode_AddsTunInboundAndPerAppDirectRule()
    {
        var result = CustomConfigInboundInjector.Inject(CustomConfig, 10808, true, 1500, ["firefox.exe"]);
        var root = Parse(result);
        var inbounds = (JsonArray)root["inbounds"]!;

        await inbounds.OfType<JsonObject>().Any(t => t["protocol"]!.GetValue<string>() == "tun")
            .Should().BeTrue();
        var rules = (JsonArray)((JsonObject)root["routing"]!)["rules"]!;
        await rules.OfType<JsonObject>().Any(t =>
            t["outboundTag"]!.GetValue<string>() == "direct"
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
}
