namespace ServiceLib.Tests.Handler;

// SaeidN: TCP ping for a Custom profile dials its first real outbound.
public class CustomConfigEndpointTests
{
    [Test]
    public async Task FlatSettings_EndpointFound()
    {
        const string config = """
            { "outbounds": [
                { "tag": "proxy", "protocol": "hysteria2",
                  "settings": { "address": "example.com", "port": 443 } },
                { "tag": "direct", "protocol": "freedom" } ] }
            """;

        var ok = CustomConfigEndpoint.TryGet(config, out var address, out var port);

        await ok.Should().BeTrue();
        await address.Should().BeEqualTo("example.com");
        await port.Should().BeEqualTo(443);
    }

    [Test]
    public async Task LegacyVnext_EndpointFound()
    {
        const string config = """
            { "outbounds": [
                { "tag": "direct", "protocol": "freedom" },
                { "tag": "proxy", "protocol": "vless",
                  "settings": { "vnext": [{ "address": "1.2.3.4", "port": 8443 }] } } ] }
            """;

        var ok = CustomConfigEndpoint.TryGet(config, out var address, out var port);

        await ok.Should().BeTrue();
        await address.Should().BeEqualTo("1.2.3.4");
        await port.Should().BeEqualTo(8443);
    }

    [Test]
    public async Task NoRealOutbound_NotFound()
    {
        const string config = """
            { "outbounds": [{ "tag": "direct", "protocol": "freedom" }] }
            """;

        await CustomConfigEndpoint.TryGet(config, out _, out _).Should().BeFalse();
        await CustomConfigEndpoint.TryGet("not json", out _, out _).Should().BeFalse();
    }
}
