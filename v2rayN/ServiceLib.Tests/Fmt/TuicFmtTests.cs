namespace ServiceLib.Tests.Fmt;

/// <summary>
/// SaeidN S10 (item 8): TUIC/AnyTLS/Naive links as a Hiddify panel emits
/// them. Synthetic hosts/credentials only.
/// </summary>
public class TuicFmtTests
{
    [Test]
    public async Task Resolve_HiddifyStyleTuicLink()
    {
        const string uri = "tuic://11111111-2222-3333-4444-555555555555:synthetic-pass@tuic.example.com:8443"
            + "?congestion_control=bbr&udp_relay_mode=native&alpn=h3&sni=tuic.example.com&allow_insecure=0#TUIC-1";

        var item = FmtHandler.ResolveConfig(uri, out var msg);

        await item.Should().NotBeNull().Because(msg);
        await item!.ConfigType.Should().BeEqualTo(EConfigType.TUIC);
        await item.Address.Should().BeEqualTo("tuic.example.com");
        await item.Port.Should().BeEqualTo(8443);
        await item.Username.Should().BeEqualTo("11111111-2222-3333-4444-555555555555");
        await item.Password.Should().BeEqualTo("synthetic-pass");
        await item.Sni.Should().BeEqualTo("tuic.example.com");
        await item.StreamSecurity.Should().BeEqualTo(Global.StreamSecurity);
        await item.GetAllowInsecure().Should().BeFalse();
        await item.GetProtocolExtra().CongestionControl.Should().BeEqualTo("bbr");
        await item.GetProtocolExtra().TuicUdpRelayMode.Should().BeEqualTo("native");
        await item.IsValid().Should().BeTrue();
        // Auto routing: TUIC can only run on sing-box.
        await CoreRouting.Resolve(item.CoreType, ECoreType.Xray, item.ConfigType).Core
            .Should().BeEqualTo(ECoreType.sing_box);
    }

    [Test]
    public async Task Resolve_TuicWithoutPortDefaults443_AndInsecureSpellings()
    {
        var item = FmtHandler.ResolveConfig(
            "tuic://11111111-2222-3333-4444-555555555555:synthetic-pass@tuic.example.com?allow_insecure=1&zero_rtt_handshake=1",
            out _);

        await item.Should().NotBeNull();
        await item!.Port.Should().BeEqualTo(443);
        await item.Alpn.Should().BeEqualTo("h3");
        await item.GetAllowInsecure().Should().BeTrue();
        await item.GetProtocolExtra().TuicZeroRtt.Should().BeEqualTo(true);
    }

    [Test]
    public async Task Resolve_AnytlsHiddifyStyle_AndNaivePadding()
    {
        var anytls = FmtHandler.ResolveConfig(
            "anytls://synthetic-pass@anytls.example.com:8443?sni=anytls.example.com&insecure=0#AnyTLS-1", out _);
        await anytls.Should().NotBeNull();
        await anytls!.ConfigType.Should().BeEqualTo(EConfigType.Anytls);
        await anytls.Port.Should().BeEqualTo(8443);
        await anytls.StreamSecurity.Should().BeEqualTo(Global.StreamSecurity);
        await CoreRouting.Resolve(anytls.CoreType, null, anytls.ConfigType).Core
            .Should().BeEqualTo(ECoreType.sing_box);

        var naive = FmtHandler.ResolveConfig(
            "naive+https://synthetic-user:synthetic-pass@naive.example.com:8443?padding=true#Naive-1", out _);
        await naive.Should().NotBeNull();
        await naive!.ConfigType.Should().BeEqualTo(EConfigType.Naive);
        await naive.Username.Should().BeEqualTo("synthetic-user");
        await naive.StreamSecurity.Should().BeEqualTo(Global.StreamSecurity);
        await CoreRouting.Resolve(naive.CoreType, null, naive.ConfigType).Core
            .Should().BeEqualTo(ECoreType.sing_box);

        var naivePlain = FmtHandler.ResolveConfig(
            "naive://synthetic-user:synthetic-pass@naive.example.com", out _);
        await naivePlain.Should().NotBeNull();
        await naivePlain!.Port.Should().BeEqualTo(443);
    }

    [Test]
    public async Task TuicUri_RoundTripsExtras()
    {
        var item = FmtHandler.ResolveConfig(
            "tuic://11111111-2222-3333-4444-555555555555:synthetic-pass@tuic.example.com:8443"
            + "?congestion_control=cubic&udp_relay_mode=quic&sni=tuic.example.com#TUIC-1", out _);
        await item.Should().NotBeNull();

        var uri = FmtHandler.GetShareUri(item!);
        await uri.Should().Contain("congestion_control=cubic");
        await uri.Should().Contain("udp_relay_mode=quic");

        var again = FmtHandler.ResolveConfig(uri!, out _);
        await again.Should().NotBeNull();
        await again!.GetProtocolExtra().TuicUdpRelayMode.Should().BeEqualTo("quic");
    }
}
