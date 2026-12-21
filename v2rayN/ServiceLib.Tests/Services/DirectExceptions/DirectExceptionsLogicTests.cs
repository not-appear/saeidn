using TUnit.Assertions.Enums;

namespace ServiceLib.Tests.Services.DirectExceptions;

// SaeidN S21: «استثناهای مستقیم» parsing/normalizing + injection precedence.
public class DirectExceptionsLogicTests
{
    [Test]
    public async Task Parse_PlainDomainIpAndCidr_Normalized()
    {
        var result = DirectExceptionsLogic.ParseText(
            "Example.COM\n192.168.1.9\n10.1.2.3/8\n2001:db8::1\n");
        await result.IsValid.Should().BeTrue();
        await result.Texts.Should().BeEquivalentTo(
            ["example.com", "192.168.1.9/32", "10.0.0.0/8", "2001:db8::1/128"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Parse_PrefixesUrlWildcardAndComments()
    {
        var result = DirectExceptionsLogic.ParseText(
            "# comment\n// another\n\ndomain:Example.IR # bank\nhttps://www.Example.com/path?q=1\n*.example.net\nfull:only.example.org\nkeyword:bank\ngeosite:category-ir\ngeoip:ir\n");
        await result.IsValid.Should().BeTrue();
        await result.Texts.Should().BeEquivalentTo(
            ["example.ir", "www.example.com", "example.net",
             "full:only.example.org", "keyword:bank", "geosite:category-ir", "geoip:ir"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Parse_InvalidReportedAndDuplicatesDropped()
    {
        var result = DirectExceptionsLogic.ParseText(
            "example.com\nEXAMPLE.com\n999.1.1.1\nnot_a_domain!\n10.0.0.0/99\n");
        await result.Texts.Should().BeEquivalentTo(["example.com"], CollectionOrdering.Matching);
        await result.Invalid.Count.Should().BeEqualTo(3);
    }

    [Test]
    public async Task Parse_WildcardIpsBecomeCidrs()
    {
        var result = DirectExceptionsLogic.ParseText(
            "192.168.14.*\n192.168.*.*\n10.*.*.*\n172.16.*\n*.example.com\n");
        await result.IsValid.Should().BeTrue();
        await result.Texts.Should().BeEquivalentTo(
            ["192.168.14.0/24", "192.168.0.0/16", "10.0.0.0/8",
             "172.16.0.0/16", "example.com"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Parse_IpRangesBecomeMinimalCidrSet()
    {
        var result = DirectExceptionsLogic.ParseText(
            "192.168.14.1-192.168.14.254\n");
        await result.IsValid.Should().BeTrue();
        await result.Texts.Should().BeEquivalentTo(
            ["192.168.14.1/32", "192.168.14.2/31", "192.168.14.4/30",
             "192.168.14.8/29", "192.168.14.16/28", "192.168.14.32/27",
             "192.168.14.64/26", "192.168.14.128/26", "192.168.14.192/27",
             "192.168.14.224/28", "192.168.14.240/29", "192.168.14.248/30",
             "192.168.14.252/31", "192.168.14.254/32"],
            CollectionOrdering.Matching);
        // Short end form and spaced form mean the same range.
        var shortForm = DirectExceptionsLogic.ParseText("192.168.14.0-255\n");
        await shortForm.Texts.Should().BeEquivalentTo(
            ["192.168.14.0/24"], CollectionOrdering.Matching);
        var spaced = DirectExceptionsLogic.ParseText(
            "192.168.14.10 - 192.168.14.20\n");
        await spaced.IsValid.Should().BeTrue();
        await spaced.Texts.Should().BeEquivalentTo(
            ["192.168.14.10/31", "192.168.14.12/30", "192.168.14.16/30",
             "192.168.14.20/32"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Parse_BadWildcardAndRangeReported()
    {
        var result = DirectExceptionsLogic.ParseText(
            "192.*.14.*\n192.168.14.1*\n999.168.14.*\n192.168.14.254-192.168.14.1\n");
        await result.Texts.Count.Should().BeEqualTo(0);
        await result.Invalid.Count.Should().BeEqualTo(4);
    }

    [Test]
    public async Task Entries_XrayAndClashMatchers()
    {
        var entries = DirectExceptionsLogic.ParseText(
            "example.com\nfull:www.example.com\n192.168.1.9\n2001:db8::/32\n").Entries;
        await entries.Select(t => t.XrayDomain).Where(t => t != null)
            .Should().BeEquivalentTo(["domain:example.com", "full:www.example.com"], CollectionOrdering.Matching);
        await entries.Select(t => t.XrayIp).Where(t => t != null)
            .Should().BeEquivalentTo(["192.168.1.9/32", "2001:db8::/32"], CollectionOrdering.Matching);
        await entries.Select(t => t.ClashRule).Should().BeEquivalentTo(
            ["DOMAIN-SUFFIX,example.com,DIRECT", "DOMAIN,www.example.com,DIRECT",
             "IP-CIDR,192.168.1.9/32,DIRECT", "IP-CIDR6,2001:db8::/32,DIRECT"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task Config_RoundTripsThroughJson()
    {
        // guiNConfig.json is what backup/restore zips, so the list must
        // survive a serialize/deserialize cycle unchanged.
        var config = new Config
        {
            DirectExceptionsItem = new DirectExceptionsItem
            {
                Entries = ["example.com", "192.168.1.9/32"],
            },
        };
        var restored = JsonUtils.Deserialize<Config>(JsonUtils.Serialize(config));
        await restored!.DirectExceptionsItem.Entries
            .Should().BeEquivalentTo(["example.com", "192.168.1.9/32"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CustomConfig_ExceptionsPrependedAheadOfIranPresetAndOwnRules()
    {
        const string custom = """
            { "inbounds": [{ "tag": "socks", "port": 10808, "protocol": "mixed" }],
              "outbounds": [{ "tag": "proxy", "protocol": "freedom" }],
              "routing": { "rules": [{ "type": "field", "network": "tcp,udp", "outboundTag": "proxy" }] } }
            """;
        var result = CustomConfigInboundInjector.Inject(custom, 10808, false, 9000, null,
            iranPreset: true, directExceptions: new[] { "example.com", "192.168.1.9" });
        var root = (JsonObject)JsonUtils.ParseJson(result)!;
        var rules = ((JsonObject)root["routing"]!)["rules"] as JsonArray;
        var first = (JsonObject)rules![0]!;
        await first["outboundTag"]!.GetValue<string>().Should().BeEqualTo(Global.DirectTag);
        await ((JsonArray)first["domain"]!)[0]!.GetValue<string>()
            .Should().BeEqualTo("domain:example.com");
        var second = (JsonObject)rules[1]!;
        await ((JsonArray)second["ip"]!)[0]!.GetValue<string>()
            .Should().BeEqualTo("192.168.1.9/32");
        // IP exception forces IPIfNonMatch so domains resolving into it match.
        await ((JsonObject)root["routing"]!)["domainStrategy"]!.GetValue<string>()
            .Should().BeEqualTo("IPIfNonMatch");
        // Direct outbound was ensured even though the config had none.
        await ((JsonArray)root["outbounds"]!).OfType<JsonObject>()
            .Any(t => t["tag"]?.GetValue<string>() == Global.DirectTag).Should().BeTrue();
    }

    [Test]
    public async Task CustomConfig_NoExceptions_UnchangedRouting()
    {
        const string custom = """
            { "inbounds": [{ "tag": "socks", "port": 10808, "protocol": "mixed" }],
              "outbounds": [{ "tag": "proxy", "protocol": "freedom" },
                            { "tag": "direct", "protocol": "freedom" }],
              "routing": { "rules": [{ "type": "field", "network": "tcp,udp", "outboundTag": "proxy" }] } }
            """;
        var result = CustomConfigInboundInjector.Inject(custom, 10808, false, 9000, null,
            directExceptions: Array.Empty<string>());
        var root = (JsonObject)JsonUtils.ParseJson(result)!;
        var rules = ((JsonObject)root["routing"]!)["rules"] as JsonArray;
        await rules!.Count.Should().BeEqualTo(1);
    }

    [Test]
    public async Task ActiveConfigText_PersianWithSubscription()
    {
        await StatusBarViewModel.FormatActiveConfigText("DE-1", "CNTCafé")
            .Should().BeEqualTo("کانفیگ فعال: DE-1 — اشتراک: CNTCafé");
        await StatusBarViewModel.FormatActiveConfigText("DE-1", null)
            .Should().BeEqualTo("کانفیگ فعال: DE-1");
        await StatusBarViewModel.FormatActiveConfigText(null, null)
            .Should().BeEqualTo("کانفیگ فعال: —");
    }

    [Test]
    public async Task OwnList_ToggleOff_KeepsEntriesButInjectsNothing()
    {
        var config = new Config
        {
            DirectExceptionsItem = new DirectExceptionsItem
            {
                Enabled = false,
                Entries = ["example.com", "192.168.14.0/24"],
            },
        };
        // Off: nothing effective anywhere EntriesOf feeds (Xray/sing-box/
        // Clash/Custom), but the list and its count survive for the label.
        await DirectExceptionsLogic.EntriesOf(config).Count.Should().BeEqualTo(0);
        await DirectExceptionsLogic.StoredCountOf(config).Should().BeEqualTo(2);
        config.DirectExceptionsItem.Enabled = true;
        await DirectExceptionsLogic.EntriesOf(config).Count.Should().BeEqualTo(2);
    }

    [Test]
    public async Task OwnList_OldConfigWithoutFlag_DefaultsOn()
    {
        // S21/S22 guiNConfig.json has no Enabled flag; the list must stay
        // active after upgrading, not silently switch itself off.
        var restored = JsonUtils.Deserialize<Config>(
            """{"DirectExceptionsItem":{"Entries":["example.com"]}}""");
        await restored!.DirectExceptionsItem.Enabled.Should().BeTrue();
        await DirectExceptionsLogic.EntriesOf(restored).Count.Should().BeEqualTo(1);
    }

    [Test]
    public async Task OwnList_SurvivesBackupZipRoundTrip()
    {
        // Mirror BackupAndRestoreViewModel: the whole config dir is zipped
        // under guiConfigs/, guiNConfig.json inside it. The Own List
        // entries AND the on/off state must come back from that zip, so a
        // restore never means retyping the list.
        var config = new Config
        {
            DirectExceptionsItem = new DirectExceptionsItem
            {
                Enabled = false,
                Entries = ["example.com", "192.168.14.0/24"],
            },
        };
        var root = Path.Combine(Path.GetTempPath(),
            "saeidn-ownlist-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var guiConfigs = Path.Combine(root, "src", "guiConfigs");
            Directory.CreateDirectory(guiConfigs);
            await File.WriteAllTextAsync(
                Path.Combine(guiConfigs, Global.ConfigFileName),
                JsonUtils.Serialize(config));
            var zip = Path.Combine(root, "backup.zip");
            await FileUtils.CreateFromDirectory(
                Path.Combine(root, "src"), zip).Should().BeTrue();
            await FileUtils.GetFilesFromZip(zip)!
                .Any(t => t.Contains("guiConfigs")).Should().BeTrue();

            var restoredDir = Path.Combine(root, "restored");
            Directory.CreateDirectory(restoredDir);
            await FileUtils.ZipExtractToFile(zip, restoredDir, "")
                .Should().BeTrue();
            // Restore extracts flat into the config dir (entry.Name only),
            // so guiConfigs/guiNConfig.json lands as guiNConfig.json there.
            var restored = JsonUtils.Deserialize<Config>(await File.ReadAllTextAsync(
                Path.Combine(restoredDir, Global.ConfigFileName)));
            await restored!.DirectExceptionsItem.Enabled.Should().BeFalse();
            await restored.DirectExceptionsItem.Entries.Should().BeEquivalentTo(
                ["example.com", "192.168.14.0/24"], CollectionOrdering.Matching);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }
}
