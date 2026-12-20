using ServiceLib.Services.PerApp;
using ServiceLib.Tests.CoreConfig;

namespace ServiceLib.Tests.Services;

// SaeidN S17: Per-App toggle without a core restart. The generated Xray
// config always carries the balancer+API while TUN is on and the list is
// non-empty (on or off); the toggle flips the balancer override, with a
// reload fallback everywhere the hot path cannot apply.
public class PerAppHotToggleTests
{
    private static readonly PerAppHotToggle.Endpoint Endpoint =
        new("127.0.0.1:10815", Global.ProxyTag, ["firefox.exe"]);

    [Test]
    public async Task Decide_RunningXrayTunAppsEndpoint_Hot()
    {
        await PerAppHotToggle.Decide(true, true, ECoreType.Xray, ["firefox.exe"], Endpoint)
            .Should().BeEqualTo(PerAppHotToggle.ToggleAction.Hot);
    }

    [Test]
    [Arguments(ECoreType.sing_box)]
    [Arguments(ECoreType.mihomo)]
    [Arguments(ECoreType.concord)]
    [Arguments(ECoreType.v2fly)]
    public async Task Decide_NonXrayCore_Reload(ECoreType coreType)
    {
        await PerAppHotToggle.Decide(true, true, coreType, ["firefox.exe"], Endpoint)
            .Should().BeEqualTo(PerAppHotToggle.ToggleAction.Reload);
    }

    [Test]
    public async Task Decide_NoEndpointOrStaleList_Reload()
    {
        await PerAppHotToggle.Decide(true, true, ECoreType.Xray, ["firefox.exe"], null)
            .Should().BeEqualTo(PerAppHotToggle.ToggleAction.Reload);
        // The running config carries a different list (picker/restore):
        // the process rule itself must be regenerated.
        await PerAppHotToggle.Decide(true, true, ECoreType.Xray, ["chrome.exe"], Endpoint)
            .Should().BeEqualTo(PerAppHotToggle.ToggleAction.Reload);
    }

    [Test]
    public async Task Decide_TunOffOrEmptyList_None()
    {
        await PerAppHotToggle.Decide(true, false, ECoreType.Xray, ["firefox.exe"], Endpoint)
            .Should().BeEqualTo(PerAppHotToggle.ToggleAction.None);
        await PerAppHotToggle.Decide(true, true, ECoreType.Xray, [], Endpoint)
            .Should().BeEqualTo(PerAppHotToggle.ToggleAction.None);
        await PerAppHotToggle.Decide(false, false, ECoreType.Xray, ["firefox.exe"], null)
            .Should().BeEqualTo(PerAppHotToggle.ToggleAction.None);
    }

    [Test]
    public async Task Decide_CoreStoppedTunOn_Reload()
    {
        await PerAppHotToggle.Decide(false, true, ECoreType.Xray, ["firefox.exe"], Endpoint)
            .Should().BeEqualTo(PerAppHotToggle.ToggleAction.Reload);
    }

    [Test]
    public async Task BuildArguments_EnabledDirect_DisabledRemove()
    {
        await PerAppHotToggle.BuildArguments("127.0.0.1:10815", true).SequenceEqual(
            ["api", "bo", "--server=127.0.0.1:10815", "-timeout=1", "-b", "perapp-balancer", "direct"])
            .Should().BeTrue();
        await PerAppHotToggle.BuildArguments("127.0.0.1:10815", false).SequenceEqual(
            ["api", "bo", "--server=127.0.0.1:10815", "-timeout=1", "-b", "perapp-balancer", "-r"])
            .Should().BeTrue();
    }

    [Test]
    public async Task ApplyAsync_RunnerExitCodeDecides()
    {
        await (await PerAppHotToggle.ApplyAsync(true, Endpoint,
                _ => Task.FromResult((0, string.Empty)))).Should().BeTrue();
        await (await PerAppHotToggle.ApplyAsync(true, Endpoint,
                _ => Task.FromResult((1, "cannot find tag")))).Should().BeFalse();
    }

    private static JsonObject Generate(bool tun, bool enabled, List<string> apps)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.Xray);
        config.TunModeItem.EnableTun = tun;
        config.PerAppItem = new PerAppItem { Enabled = enabled, Apps = apps };
        CoreConfigTestFactory.BindAppManagerConfig(config);
        var node = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray);
        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.Xray);
        var result = new CoreConfigV2rayService(context).GenerateClientConfigContent();
        if (result.Success != true)
        {
            throw new InvalidOperationException(result.Msg ?? "config generation failed");
        }
        return (JsonObject)JsonUtils.ParseJson(result.Data!.ToString())!;
    }

    private static List<JsonObject> Rules(JsonObject root)
        => ((JsonArray)((JsonObject)root["routing"]!)["rules"]!).OfType<JsonObject>().ToList();

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Generated_TunApps_BalancerAndApiRegardlessEnabled(bool enabled)
    {
        var root = Generate(tun: true, enabled, ["firefox.exe"]);

        var api = (JsonObject)root["api"]!;
        await api["tag"]!.GetValue<string>().Should().BeEqualTo(Global.PerAppApiTag);
        await api["listen"]!.GetValue<string>().StartsWith("127.0.0.1:").Should().BeTrue();
        await ((JsonArray)api["services"]!).Select(t => t!.GetValue<string>())
            .Contains("RoutingService").Should().BeTrue();

        var balancers = (JsonArray)((JsonObject)root["routing"]!)["balancers"]!;
        var balancer = balancers.OfType<JsonObject>()
            .Single(t => t["tag"]!.GetValue<string>() == Global.PerAppBalancerTag);
        await ((JsonArray)balancer["selector"]!).Select(t => t!.GetValue<string>())
            .SequenceEqual([Global.ProxyTag]).Should().BeTrue();
        await balancer["fallbackTag"]!.GetValue<string>().Should().BeEqualTo(Global.ProxyTag);
        // S18 regression: random + fallbackTag requires a
        // burstObservatory in Xray 26.x or the core will not start.
        var burst = (JsonObject)root["burstObservatory"]!;
        await ((JsonArray)burst["subjectSelector"]!).Select(t => t!.GetValue<string>())
            .Contains(Global.ProxyTag).Should().BeTrue();

        var rules = Rules(root);
        var perApp = rules.Single(t =>
            t["balancerTag"]?.GetValue<string>() == Global.PerAppBalancerTag);
        await ((JsonArray)perApp["process"]!).Select(t => t!.GetValue<string>())
            .SequenceEqual(["firefox.exe"]).Should().BeTrue();
        // DNS rule unchanged, ahead of the balancer rule; no direct rule.
        var dnsIndex = rules.FindIndex(t =>
            t["outboundTag"]?.GetValue<string>() == Global.DnsOutboundTag
            && t["port"]?.GetValue<string>() == "53"
            && t["process"] is JsonArray process
            && process.Any(p => p!.GetValue<string>() == "firefox.exe"));
        await (dnsIndex >= 0 && dnsIndex < rules.IndexOf(perApp)).Should().BeTrue();
        await rules.Any(t => t["outboundTag"]?.GetValue<string>() == Global.DirectTag
            && t["process"] is JsonArray process
            && process.Any(p => p!.GetValue<string>() == "firefox.exe")).Should().BeFalse();

        // The endpoint reads back out of the generated config.
        var endpoint = PerAppHotToggle.TryParseConfig(root.ToJsonString());
        await endpoint.Should().NotBeNull();
        await endpoint!.Server.Should().BeEqualTo(api["listen"]!.GetValue<string>());
        await endpoint.Apps.SequenceEqual(["firefox.exe"]).Should().BeTrue();
    }

    [Test]
    public async Task Generated_TunOffOrEmptyApps_NoBalancerNoApi()
    {
        foreach (var root in new[]
                 {
                     Generate(tun: false, enabled: true, ["firefox.exe"]),
                     Generate(tun: true, enabled: true, []),
                 })
        {
            await root.ContainsKey("api").Should().BeFalse();
            await Rules(root).Any(t =>
                t["balancerTag"]?.GetValue<string>() == Global.PerAppBalancerTag).Should().BeFalse();
            await PerAppHotToggle.TryParseConfig(root.ToJsonString()).Should().BeNull();
        }
    }

    [Test]
    public async Task Custom_TunApps_BalancerApiAndFallback()
    {
        const string custom = """
            { "inbounds": [{ "tag": "socks", "port": 10808, "protocol": "mixed" }],
              "outbounds": [
                { "tag": "my-proxy", "protocol": "vless",
                  "settings": { "address": "example.com", "port": 443, "id": "00000000-0000-0000-0000-000000000001" } },
                { "tag": "direct", "protocol": "freedom" } ],
              "routing": { "rules": [{ "type": "field", "network": "tcp,udp", "outboundTag": "my-proxy" }] } }
            """;
        // Disabled still emits the balancer rule; the override decides.
        var root = (JsonObject)JsonUtils.ParseJson(CustomConfigInboundInjector.Inject(
            custom, 10808, true, 1500, ["firefox.exe"], perAppEnabled: false))!;

        var balancer = ((JsonArray)((JsonObject)root["routing"]!)["balancers"]!)
            .OfType<JsonObject>()
            .Single(t => t["tag"]!.GetValue<string>() == Global.PerAppBalancerTag);
        await balancer["fallbackTag"]!.GetValue<string>().Should().BeEqualTo("my-proxy");
        await ((JsonArray)balancer["selector"]!).Select(t => t!.GetValue<string>())
            .SequenceEqual(["saeidn-perapp-none"]).Should().BeTrue();
        await ((JsonObject)root["api"]!)["listen"]!.GetValue<string>()
            .StartsWith("127.0.0.1:").Should().BeTrue();
        await Rules(root).Any(t =>
            t["balancerTag"]?.GetValue<string>() == Global.PerAppBalancerTag).Should().BeTrue();

        // S18 regression: the Custom balancer must be paired with a
        // burstObservatory covering the fallback outbound.
        var burst = (JsonObject)root["burstObservatory"]!;
        await ((JsonArray)burst["subjectSelector"]!).Select(t => t!.GetValue<string>())
            .Contains("my-proxy").Should().BeTrue();
        await ((JsonObject)burst["pingConfig"]!)["destination"]!.GetValue<string>()
            .Should().NotBeNull();

        var endpoint = PerAppHotToggle.TryParseConfig(root.ToJsonString());
        await endpoint.Should().NotBeNull();
        await endpoint!.ProxyFallbackTag.Should().BeEqualTo("my-proxy");
    }

    [Test]
    public async Task Custom_ForeignApi_KeepsOldBehaviour()
    {
        const string custom = """
            { "api": { "tag": "api", "services": ["StatsService"] },
              "inbounds": [{ "tag": "socks", "port": 10808, "protocol": "mixed" }],
              "outbounds": [
                { "tag": "proxy", "protocol": "vless",
                  "settings": { "address": "example.com", "port": 443, "id": "00000000-0000-0000-0000-000000000001" } },
                { "tag": "direct", "protocol": "freedom" } ],
              "routing": { "rules": [{ "type": "field", "network": "tcp,udp", "outboundTag": "proxy" }] } }
            """;
        var enabled = (JsonObject)JsonUtils.ParseJson(CustomConfigInboundInjector.Inject(
            custom, 10808, true, 1500, ["firefox.exe"], perAppEnabled: true))!;
        await Rules(enabled).Any(t =>
            t["outboundTag"]?.GetValue<string>() == Global.DirectTag
            && t["process"] is JsonArray process
            && process.Any(p => p!.GetValue<string>() == "firefox.exe")).Should().BeTrue();
        await PerAppHotToggle.TryParseConfig(enabled.ToJsonString()).Should().BeNull();

        // Disabled: no bypass rule at all (never bypass while off).
        var disabled = (JsonObject)JsonUtils.ParseJson(CustomConfigInboundInjector.Inject(
            custom, 10808, true, 1500, ["firefox.exe"], perAppEnabled: false))!;
        await Rules(disabled).Any(t => t["process"] is JsonArray process
            && process.Any(p => p!.GetValue<string>() == "firefox.exe")).Should().BeFalse();
    }

    [Test]
    public async Task Custom_NoDirectOutbound_EnsuredForBalancer()
    {
        const string custom = """
            { "inbounds": [{ "tag": "socks", "port": 10808, "protocol": "mixed" }],
              "outbounds": [
                { "tag": "proxy", "protocol": "vless",
                  "settings": { "address": "example.com", "port": 443, "id": "00000000-0000-0000-0000-000000000001" } } ],
              "routing": { "rules": [{ "type": "field", "network": "tcp,udp", "outboundTag": "proxy" }] } }
            """;
        var root = (JsonObject)JsonUtils.ParseJson(CustomConfigInboundInjector.Inject(
            custom, 10808, true, 1500, ["firefox.exe"], perAppEnabled: true))!;
        await ((JsonArray)root["outbounds"]!).OfType<JsonObject>()
            .Any(t => t["tag"]!.GetValue<string>() == Global.DirectTag).Should().BeTrue();
        await PerAppHotToggle.TryParseConfig(root.ToJsonString()).Should().NotBeNull();
    }
}
