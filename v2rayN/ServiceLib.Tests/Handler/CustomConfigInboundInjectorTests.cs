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
        var first = (JsonObject)rules[0]!;
        await first["outboundTag"]!.GetValue<string>().Should().BeEqualTo("direct");
        await ((JsonArray)first["process"]!)[0]!.GetValue<string>().Should().BeEqualTo("firefox.exe");
    }

    [Test]
    public async Task ExistingInbounds_Unchanged()
    {
        const string config = """
            { "inbounds": [
                { "tag": "socks", "port": 10808, "protocol": "mixed" },
                { "tag": "tun", "protocol": "tun" } ],
              "outbounds": [{ "tag": "proxy", "protocol": "freedom" }] }
            """;

        var result = CustomConfigInboundInjector.Inject(config, 10808, true, 9000, null);

        await result.Should().BeEqualTo(config);
    }

    [Test]
    public async Task Unparseable_Unchanged()
    {
        var result = CustomConfigInboundInjector.Inject("not json", 10808, true, 9000, ["firefox.exe"]);

        await result.Should().BeEqualTo("not json");
    }
}
