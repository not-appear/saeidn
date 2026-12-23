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
    public async Task SocksAndHttpServers_FlattenWithUserPass()
    {
        // XTLS #7505 removed servers[] for SOCKS/HTTP too; current Xray
        // takes flat address/port/user/pass (same removal that broke
        // SaeidNG 2.4.6.9, confirmed 2026-12-23).
        const string socks = """{"outbounds":[{"protocol":"socks","settings":{"servers":[{"address":"127.0.0.1","port":1080,"users":[{"user":"u","pass":"p"}]}]}}]}""";
        var settings = SettingsOf(LegacyOutboundMigrator.Migrate(socks));
        await settings["address"]!.GetValue<string>().Should().BeEqualTo("127.0.0.1");
        await settings["port"]!.GetValue<int>().Should().BeEqualTo(1080);
        await settings["user"]!.GetValue<string>().Should().BeEqualTo("u");
        await settings["pass"]!.GetValue<string>().Should().BeEqualTo("p");
        await settings.ContainsKey("servers").Should().BeFalse();
        await settings.ContainsKey("users").Should().BeFalse();

        const string http = """{"outbounds":[{"protocol":"http","settings":{"servers":[{"address":"h.test","port":8080}]}}]}""";
        var httpSettings = SettingsOf(LegacyOutboundMigrator.Migrate(http));
        await httpSettings["address"]!.GetValue<string>().Should().BeEqualTo("h.test");
        await httpSettings.ContainsKey("servers").Should().BeFalse();
    }

    [Test]
    public async Task FlatSettings_EncryptionNoneAdded()
    {
        // SaeidN S12: new Xray refuses VLESS without explicit encryption.
        const string config = """{"outbounds":[{"protocol":"vless","settings":{"address":"a.test","port":443,"id":"uuid"}}]}""";
        var settings = SettingsOf(LegacyOutboundMigrator.Migrate(config));
        await settings["encryption"]!.GetValue<string>().Should().BeEqualTo("none");
        await settings["address"]!.GetValue<string>().Should().BeEqualTo("a.test");
    }

    [Test]
    public async Task VlessWsTlsMissingEncryption_GetsNone_RealEncryptionKept()
    {
        const string ws = """{"outbounds":[{"protocol":"vless","settings":{"address":"ws.test","port":443,"id":"uuid"},"streamSettings":{"network":"ws","security":"tls","wsSettings":{"path":"/x"}}}]}""";
        await SettingsOf(LegacyOutboundMigrator.Migrate(ws))["encryption"]!.GetValue<string>()
            .Should().BeEqualTo("none");

        const string legacy = """{"outbounds":[{"protocol":"vless","settings":{"vnext":[{"address":"a.test","port":443,"users":[{"id":"uuid"}]}]}}]}""";
        await SettingsOf(LegacyOutboundMigrator.Migrate(legacy))["encryption"]!.GetValue<string>()
            .Should().BeEqualTo("none");

        const string real = """{"outbounds":[{"protocol":"vless","settings":{"address":"a.test","port":443,"id":"uuid","encryption":"mlkem768x25519plus.native.0rtt.abc"}}]}""";
        await LegacyOutboundMigrator.Migrate(real).Should().BeEqualTo(real);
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
