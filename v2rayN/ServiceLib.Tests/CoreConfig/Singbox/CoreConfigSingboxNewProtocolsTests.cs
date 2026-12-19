namespace ServiceLib.Tests.CoreConfig.Singbox;

/// <summary>
/// SaeidN S10 (items 6+8): TUIC/AnyTLS/Naive run on sing-box with the same
/// TUN inbound, Per-App process rules and Iran-preset routing the Xray path
/// has. Synthetic profiles only.
/// </summary>
public class CoreConfigSingboxNewProtocolsTests : CoreConfigSingboxServiceTestsBase
{
    private static ProfileItem Node(EConfigType type, string uri)
    {
        var item = FmtHandler.ResolveConfig(uri, out var msg)
            ?? throw new InvalidOperationException(msg);
        item.IndexId = $"node-{type}";
        item.Subid = string.Empty;
        // No explicit core stamp: auto routing must land on sing-box.
        item.CoreType = null;
        return item;
    }

    private static SingboxConfig Generate(ProfileItem node, bool tun = false, bool perApp = false,
        bool iranPreset = false)
    {
        var config = CoreConfigTestFactory.CreateConfig(ECoreType.sing_box);
        config.TunModeItem.EnableTun = tun;
        config.PerAppItem = new PerAppItem { Enabled = perApp, Apps = ["firefox.exe"] };
        CoreConfigTestFactory.BindAppManagerConfig(config);

        var choice = AppManager.Instance.GetCoreChoice(node, node.ConfigType);
        if (choice.Core != ECoreType.sing_box)
        {
            throw new InvalidOperationException($"{node.ConfigType} auto-routed to {choice.Core}: {choice.Reason}");
        }

        var context = CoreConfigTestFactory.CreateContext(config, node, ECoreType.sing_box) with
        {
            IsTunEnabled = tun,
        };
        if (iranPreset)
        {
            context = context with
            {
                RoutingItem = new RoutingItem
                {
                    Id = "iran-preset",
                    Remarks = SmartLogic.IranPresetRoutingRemarks,
                    RuleSet = JsonUtils.Serialize(SmartLogic.BuildIranPresetRules()),
                    DomainStrategy = Global.AsIs,
                    DomainStrategy4Singbox = string.Empty,
                },
            };
        }
        return GenerateConfig(context);
    }

    [Test]
    public async Task TuicOutboundShape_WithTlsH3AndRelayMode()
    {
        var node = Node(EConfigType.TUIC,
            "tuic://11111111-2222-3333-4444-555555555555:synthetic-pass@tuic.example.com:8443"
            + "?congestion_control=bbr&udp_relay_mode=native&sni=tuic.example.com#TUIC-1");

        var cfg = Generate(node);
        var proxy = cfg.outbounds.First(o => o.tag == Global.ProxyTag);

        await proxy.type.Should().BeEqualTo("tuic");
        await proxy.server.Should().BeEqualTo("tuic.example.com");
        await proxy.server_port.Should().BeEqualTo(8443);
        await proxy.uuid.Should().BeEqualTo("11111111-2222-3333-4444-555555555555");
        await proxy.congestion_control.Should().BeEqualTo("bbr");
        await proxy.udp_relay_mode.Should().BeEqualTo("native");
        await proxy.tls.Should().NotBeNull();
        await proxy.tls!.enabled.Should().BeTrue();
        await proxy.tls.server_name.Should().BeEqualTo("tuic.example.com");
        await proxy.tls.alpn.Should().Contain("h3");
        await cfg.inbounds.Should().Contain(i => i.type == nameof(EInboundProtocol.mixed));
    }

    [Test]
    [Arguments(EConfigType.Anytls, "anytls://synthetic-pass@anytls.example.com:8443?sni=anytls.example.com#AnyTLS-1", "anytls")]
    [Arguments(EConfigType.Naive, "naive+https://synthetic-user:synthetic-pass@naive.example.com:8443?padding=true#Naive-1", "naive")]
    public async Task AnytlsNaiveOutboundShape(EConfigType type, string uri, string outboundType)
    {
        var cfg = Generate(Node(type, uri));
        var proxy = cfg.outbounds.First(o => o.tag == Global.ProxyTag);

        await proxy.type.Should().BeEqualTo(outboundType);
        await proxy.password.Should().BeEqualTo("synthetic-pass");
        await proxy.tls.Should().NotBeNull();
        await proxy.tls!.enabled.Should().BeTrue();
    }

    [Test]
    public async Task TuicWithTunPerAppAndIranPreset_KeepsAllThree()
    {
        var node = Node(EConfigType.TUIC,
            "tuic://11111111-2222-3333-4444-555555555555:synthetic-pass@tuic.example.com:8443"
            + "?congestion_control=bbr&sni=tuic.example.com#TUIC-1");

        var cfg = Generate(node, tun: true, perApp: true, iranPreset: true);

        // TUN + mixed inbounds injected on the sing-box path.
        await cfg.inbounds.Should().Contain(i => i.type == "tun");
        await cfg.inbounds.Should().Contain(i => i.type == nameof(EInboundProtocol.mixed));
        // Per-App: firefox.exe goes direct by process rule.
        await cfg.route.rules.Should().Contain(r =>
            r.outbound == Global.DirectTag
            && r.process_name != null
            && r.process_name.Contains(Utils.GetExeName("firefox.exe")));
        // Iran preset survived translation: a direct rule for .ir exists.
        await cfg.route.rules.Should().Contain(r =>
            r.outbound == Global.DirectTag
            && ((r.domain_suffix != null && r.domain_suffix.Contains("ir"))
                || (r.rule_set != null && r.rule_set.Any(s => s.Contains("ir")))));
    }
}
