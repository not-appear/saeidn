using ServiceLib.Handler.Builder;

namespace ServiceLib.Tests.Handler;

// SaeidN: legacy vnext/servers outbound settings flatten for current Xray.
public class LegacyOutboundMigratorTests
{
    private static JsonObject SettingsOf(string config, int index = 0)
    {
        var root = (JsonObject)JsonUtils.ParseJson(config)!;
        return (JsonObject)((JsonObject)((JsonArray)root["outbounds"]!)[index]!)["settings"]!;
    }

    [Test]
    public async Task VlessVnext_FlattensAddressPortAndUser()
    {
        const string config = """
        {"outbounds":[{"protocol":"vless","tag":"proxy","settings":{"vnext":[{"address":"example.test","port":443,"users":[{"id":"11111111-2222-3333-4444-555555555555","encryption":"none","flow":"xtls-rprx-vision"}]}]}}]}
        """;
        var settings = SettingsOf(LegacyOutboundMigrator.Migrate(config));
        await settings["address"]!.GetValue<string>().Should().BeEqualTo("example.test");
        await settings["port"]!.GetValue<int>().Should().BeEqualTo(443);
        await settings["id"]!.GetValue<string>().Should().BeEqualTo("11111111-2222-3333-4444-555555555555");
        await settings["flow"]!.GetValue<string>().Should().BeEqualTo("xtls-rprx-vision");
        await settings.ContainsKey("vnext").Should().BeFalse();
    }

    [Test]
    public async Task VmessVnext_FlattensAlterIdAndSecurity()
    {
        const string config = """
        {"outbounds":[{"protocol":"vmess","settings":{"vnext":[{"address":"a.test","port":80,"users":[{"id":"uuid","alterId":0,"security":"auto"}]}]}}]}
        """;
        var settings = SettingsOf(LegacyOutboundMigrator.Migrate(config));
        await settings["alterId"]!.GetValue<int>().Should().BeEqualTo(0);
        await settings["security"]!.GetValue<string>().Should().BeEqualTo("auto");
        await settings.ContainsKey("vnext").Should().BeFalse();
    }

    [Test]
    public async Task TrojanServers_Flattens()
    {
        const string config = """
        {"outbounds":[{"protocol":"trojan","settings":{"servers":[{"address":"t.test","port":443,"password":"secret"}]}}]}
        """;
        var settings = SettingsOf(LegacyOutboundMigrator.Migrate(config));
        await settings["address"]!.GetValue<string>().Should().BeEqualTo("t.test");
        await settings["password"]!.GetValue<string>().Should().BeEqualTo("secret");
        await settings.ContainsKey("servers").Should().BeFalse();
    }

    [Test]
    public async Task SocksServers_AreLeftUnchanged()
    {
        // SOCKS/HTTP outbounds still use settings.servers[] in current Xray
        // (the ECH outbound relies on it).
        const string config = """{"outbounds":[{"protocol":"socks","settings":{"servers":[{"address":"127.0.0.1","port":1080}]}}]}""";
        await LegacyOutboundMigrator.Migrate(config).Should().BeEqualTo(config);
    }

    [Test]
    public async Task FlatSettings_AreLeftUnchanged()
    {
        const string config = """{"outbounds":[{"protocol":"vless","settings":{"address":"a.test","port":443,"id":"uuid"}}]}""";
        await LegacyOutboundMigrator.Migrate(config).Should().BeEqualTo(config);
    }

    [Test]
    public async Task ExistingFlatField_WinsAndUnknownFieldsSurvive()
    {
        const string config = """
        {"outbounds":[{"protocol":"vless","settings":{"address":"flat.test","custom":1,"vnext":[{"address":"nested.test","port":8443,"extra":"keep","users":[{"id":"uuid","level":8}]}]}}]}
        """;
        var settings = SettingsOf(LegacyOutboundMigrator.Migrate(config));
        await settings["address"]!.GetValue<string>().Should().BeEqualTo("flat.test");
        await settings["port"]!.GetValue<int>().Should().BeEqualTo(8443);
        await settings["extra"]!.GetValue<string>().Should().BeEqualTo("keep");
        await settings["custom"]!.GetValue<int>().Should().BeEqualTo(1);
        await settings["level"]!.GetValue<int>().Should().BeEqualTo(8);
    }

    [Test]
    public async Task UnparseableOrNoOutbounds_Unchanged()
    {
        await LegacyOutboundMigrator.Migrate("not json").Should().BeEqualTo("not json");
        await LegacyOutboundMigrator.Migrate("""{"inbounds":[]}""").Should().BeEqualTo("""{"inbounds":[]}""");
    }
}
