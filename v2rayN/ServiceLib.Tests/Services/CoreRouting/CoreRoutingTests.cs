// Namespace deliberately not ...CoreRouting: it would shadow the CoreRouting class.
namespace ServiceLib.Tests.Services;

/// <summary>
/// SaeidN S10 (items 6+8): auto protocol -&gt; core routing. Synthetic
/// profiles only; no real server, subscription or credential.
/// </summary>
public class CoreRoutingTests
{
    [Test]
    [Arguments(EConfigType.VLESS, ECoreType.Xray)]
    [Arguments(EConfigType.VMess, ECoreType.Xray)]
    [Arguments(EConfigType.Trojan, ECoreType.Xray)]
    [Arguments(EConfigType.Shadowsocks, ECoreType.Xray)]
    [Arguments(EConfigType.Hysteria2, ECoreType.Xray)]
    [Arguments(EConfigType.WireGuard, ECoreType.Xray)]
    [Arguments(EConfigType.SOCKS, ECoreType.Xray)]
    [Arguments(EConfigType.HTTP, ECoreType.Xray)]
    [Arguments(EConfigType.TUIC, ECoreType.sing_box)]
    [Arguments(EConfigType.Anytls, ECoreType.sing_box)]
    [Arguments(EConfigType.Naive, ECoreType.sing_box)]
    [Arguments(EConfigType.Aether, ECoreType.Xray)]
    [Arguments(EConfigType.Custom, ECoreType.Xray)]
    public async Task AutoTable_PicksSuitableCore(EConfigType configType, ECoreType expected)
    {
        var choice = CoreRouting.Resolve(null, null, configType);

        await choice.Core.Should().BeEqualTo(expected);
        await choice.Reason.Should().StartWith("auto:");
    }

    [Test]
    public async Task AutoTable_CoversEveryConfigType()
    {
        foreach (var configType in Enum.GetValues<EConfigType>())
        {
            await CoreRouting.AutoTable.ContainsKey(configType).Should().BeTrue()
                .Because($"{configType} needs an explicit auto core");
            await CoreRouting.CanRun(CoreRouting.AutoFor(configType).Core, configType).Should().BeTrue();
        }
    }

    [Test]
    public async Task ProfilePick_RespectedWhenPossible()
    {
        // Hysteria2/WireGuard on sing-box is a valid user override.
        await CoreRouting.Resolve(ECoreType.sing_box, null, EConfigType.Hysteria2).Core
            .Should().BeEqualTo(ECoreType.sing_box);
        await CoreRouting.Resolve(ECoreType.sing_box, ECoreType.Xray, EConfigType.VLESS).Core
            .Should().BeEqualTo(ECoreType.sing_box);
        // mihomo/Concord run only when the user selected them (custom config).
        await CoreRouting.Resolve(ECoreType.mihomo, null, EConfigType.Custom).Core
            .Should().BeEqualTo(ECoreType.mihomo);
        await CoreRouting.Resolve(ECoreType.concord, null, EConfigType.Custom).Core
            .Should().BeEqualTo(ECoreType.concord);
    }

    [Test]
    [Arguments(EConfigType.TUIC)]
    [Arguments(EConfigType.Anytls)]
    [Arguments(EConfigType.Naive)]
    public async Task ImpossibleProfilePick_ReroutedToSingbox(EConfigType configType)
    {
        // e.g. a restored/converted profile stamped Xray: reroute, don't fail.
        var choice = CoreRouting.Resolve(ECoreType.Xray, null, configType);

        await choice.Core.Should().BeEqualTo(ECoreType.sing_box);
        await choice.Reason.Should().Contain("cannot run");
    }

    [Test]
    public async Task SettingsPick_UsedWhenNoProfilePick_AndReroutedWhenImpossible()
    {
        await CoreRouting.Resolve(null, ECoreType.sing_box, EConfigType.VLESS).Core
            .Should().BeEqualTo(ECoreType.sing_box);
        // The old all-Xray Settings default must not strand TUIC on Xray.
        await CoreRouting.Resolve(null, ECoreType.Xray, EConfigType.TUIC).Core
            .Should().BeEqualTo(ECoreType.sing_box);
        await CoreRouting.Resolve(null, ECoreType.sing_box, EConfigType.Aether).Core
            .Should().BeEqualTo(ECoreType.Xray);
    }

    [Test]
    [Arguments(nameof(ETransport.xhttp))]
    [Arguments(nameof(ETransport.kcp))]
    public async Task SingboxUnsupportedTransport_ReroutedToXray(string network)
    {
        var choice = CoreRouting.Resolve(ECoreType.sing_box, null, EConfigType.VLESS, network);

        await choice.Core.Should().BeEqualTo(ECoreType.Xray);
        await choice.Reason.Should().Contain(network);
    }

    [Test]
    public async Task GroupWithoutPick_FollowsMembers()
    {
        var tuicGroup = CoreRouting.ResolveGroup(null, EConfigType.PolicyGroup,
            [(EConfigType.TUIC, null), (EConfigType.VLESS, nameof(ETransport.ws))]);
        await tuicGroup.Core.Should().BeEqualTo(ECoreType.sing_box);

        var xrayGroup = CoreRouting.ResolveGroup(null, EConfigType.PolicyGroup,
            [(EConfigType.VLESS, nameof(ETransport.xhttp)), (EConfigType.Trojan, null)]);
        await xrayGroup.Core.Should().BeEqualTo(ECoreType.Xray);

        // Mixed needs: Xray kept, reason says validation names the rest.
        var mixed = CoreRouting.ResolveGroup(null, EConfigType.ProxyChain,
            [(EConfigType.TUIC, null), (EConfigType.VLESS, nameof(ETransport.xhttp))]);
        await mixed.Core.Should().BeEqualTo(ECoreType.Xray);
        await mixed.Reason.Should().Contain("mixed");

        // An explicit group pick always wins.
        var picked = CoreRouting.ResolveGroup(ECoreType.sing_box, EConfigType.PolicyGroup,
            [(EConfigType.VLESS, null)]);
        await picked.Core.Should().BeEqualTo(ECoreType.sing_box);
    }

    [Test]
    public async Task Scale_157SubsWorthOfProfiles_ResolveFastAndSingboxOnlyNeverOnXray()
    {
        // 10k+ profiles like Saeid's library, mixed protocols, some stamped
        // with the impossible old default.
        var types = new[]
        {
            EConfigType.VLESS, EConfigType.TUIC, EConfigType.Anytls, EConfigType.Naive,
            EConfigType.Hysteria2, EConfigType.WireGuard, EConfigType.Custom, EConfigType.Trojan,
        };
        var singboxCount = 0;
        for (var i = 0; i < 12000; i++)
        {
            var type = types[i % types.Length];
            var stamped = i % 3 == 0 ? ECoreType.Xray : (ECoreType?)null;
            var choice = CoreRouting.Resolve(stamped, ECoreType.Xray, type);
            await CoreRouting.CanRun(choice.Core, type).Should().BeTrue();
            if (choice.Core == ECoreType.sing_box)
            {
                singboxCount++;
            }
        }
        await singboxCount.Should().BeGreaterThan(0);
    }
}
