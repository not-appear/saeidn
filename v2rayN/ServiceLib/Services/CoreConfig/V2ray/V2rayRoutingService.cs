namespace ServiceLib.Services.CoreConfig;

public partial class CoreConfigV2rayService
{
    private void GenRouting()
    {
        try
        {
            // SaeidN S21: «استثناهای مستقیم» first of all user-facing rules —
            // ahead of the Per-App balancer, the Iran-preset routing set and
            // any manual routing set, in TUN and proxy mode alike. (GenDns
            // still inserts the DNS module's own inbound rules above these;
            // those are internal queries, not user traffic.)
            var directExceptions = DirectExceptionsLogic.EntriesOf(_config);
            if (directExceptions.Count > 0)
            {
                var domains = directExceptions.Select(t => t.XrayDomain)
                    .Where(t => t != null).Cast<string>().ToList();
                var ips = directExceptions.Select(t => t.XrayIp)
                    .Where(t => t != null).Cast<string>().ToList();
                if (domains.Count > 0)
                {
                    _coreConfig.routing.rules.Add(new()
                    {
                        domain = domains,
                        outboundTag = Global.DirectTag,
                    });
                }
                if (ips.Count > 0)
                {
                    _coreConfig.routing.rules.Add(new()
                    {
                        ip = ips,
                        outboundTag = Global.DirectTag,
                    });
                }
            }
            if (context.IsTunEnabled)
            {
                var tunRules = JsonUtils.Deserialize<List<RulesItem4Ray>>(EmbedUtils.GetEmbedText(Global.V2raySampleTunRules));
                if (tunRules != null)
                {
                    _coreConfig.routing.rules.AddRange(tunRules);
                }
                var lstDirectExe = BuildRoutingDirectExe();
                if (lstDirectExe.Count > 0)
                {
                    _coreConfig.routing.rules.Add(new()
                    {
                        port = "53",
                        process = lstDirectExe,
                        outboundTag = Global.DnsOutboundTag,
                    });
                    _coreConfig.routing.rules.Add(new()
                    {
                        process = lstDirectExe,
                        outboundTag = Global.DirectTag,
                    });
                }
                // SaeidN: per-app bypass - listed apps go direct (their DNS still goes to the
                // DNS outbound, like the manual Process rule Saeid tested on PattN).
                // S17: on Xray the rule is always emitted when the list is
                // non-empty, pointing at the perapp-balancer; the toggle
                // flips its override (direct / removed) through the API
                // instead of restarting the core. The balancer only ever
                // picks proxy-side outbounds by itself (selector "proxy",
                // mirroring the group balancer's strategy), so before the
                // initial override lands the listed apps use the tunnel.
                var perAppApps = _config.PerAppItem?.Apps?.Where(t => t.IsNotEmpty()).ToList() ?? [];
                if (perAppApps.Count > 0 && context.RunCoreType == ECoreType.Xray
                    && GenPerAppBalancer() is { } perAppBalancerTag)
                {
                    _coreConfig.routing.rules.Add(new()
                    {
                        port = "53",
                        process = perAppApps,
                        outboundTag = Global.DnsOutboundTag,
                    });
                    _coreConfig.routing.rules.Add(new()
                    {
                        process = perAppApps,
                        balancerTag = perAppBalancerTag,
                    });
                }
                else if (perAppApps.Count > 0 && _config.PerAppItem is { Enabled: true })
                {
                    // v2fly (no balancer override API): old direct rule,
                    // only while enabled; toggling reloads.
                    _coreConfig.routing.rules.Add(new()
                    {
                        port = "53",
                        process = perAppApps,
                        outboundTag = Global.DnsOutboundTag,
                    });
                    _coreConfig.routing.rules.Add(new()
                    {
                        process = perAppApps,
                        outboundTag = Global.DirectTag,
                    });
                }
                // "socks" is included for setups that feed TUN traffic in via tun2socks
                _coreConfig.routing.rules.Add(new()
                {
                    inboundTag = ["tun", "socks"],
                    port = "53",
                    outboundTag = Global.DnsOutboundTag,
                });
            }
            if (_coreConfig.routing?.rules != null)
            {
                _coreConfig.routing.domainStrategy = _config.RoutingBasicItem.DomainStrategy;

                var routing = context.RoutingItem;
                if (routing != null)
                {
                    if (routing.DomainStrategy.IsNotEmpty())
                    {
                        _coreConfig.routing.domainStrategy = routing.DomainStrategy;
                    }
                    var rules = JsonUtils.Deserialize<List<RulesItem>>(routing.RuleSet);
                    foreach (var item in rules)
                    {
                        if (!item.Enabled)
                        {
                            continue;
                        }

                        if (item.RuleType == ERuleType.DNS)
                        {
                            continue;
                        }

                        var item2 = JsonUtils.Deserialize<RulesItem4Ray>(JsonUtils.Serialize(item));
                        GenRoutingUserRule(item2);
                    }
                }
                // S21: an IP exception must also catch a domain that
                // resolves into it; AsIs never resolves for routing.
                if (directExceptions.Any(t => t.XrayIp != null)
                    && (_coreConfig.routing.domainStrategy.IsNullOrEmpty()
                        || _coreConfig.routing.domainStrategy == Global.AsIs))
                {
                    _coreConfig.routing.domainStrategy = Global.IPIfNonMatch;
                }
                var balancerTagList = _coreConfig.routing.balancers
                    ?.Select(p => p.tag)
                    .ToList() ?? [];
                if (balancerTagList.Count > 0)
                {
                    // S17: never rewrite a user rule onto the Per-App balancer
                    foreach (var rulesItem in _coreConfig.routing.rules.Where(r =>
                                 r.outboundTag + Global.BalancerTagSuffix != Global.PerAppBalancerTag
                                 && balancerTagList.Contains(r.outboundTag + Global.BalancerTagSuffix)))
                    {
                        rulesItem.balancerTag = rulesItem.outboundTag + Global.BalancerTagSuffix;
                        rulesItem.outboundTag = null;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    // SaeidN S17: the Per-App balancer + RoutingService API. Returns the
    // balancer tag, or null when there is no proxy/direct outbound to
    // flip between (the caller then keeps the old direct rule).
    private string? GenPerAppBalancer()
    {
        var outboundTags = _coreConfig.outbounds.Select(t => t.tag).ToList();
        var proxyTag = outboundTags.FirstOrDefault(t => t == Global.ProxyTag)
            ?? outboundTags.FirstOrDefault(t => t.StartsWith(Global.ProxyTag, StringComparison.Ordinal));
        if (proxyTag == null || !outboundTags.Contains(Global.DirectTag))
        {
            return null;
        }
        _coreConfig.routing.balancers ??= [];
        if (_coreConfig.routing.balancers.All(t => t.tag != Global.PerAppBalancerTag))
        {
            // Mirror the group balancer's strategy when there is one, so
            // the listed apps follow the same node choice as everything
            // else while Per-App is off; a single proxy needs no strategy
            // beyond picking it.
            var groupStrategy = _coreConfig.routing.balancers
                .FirstOrDefault(t => t.tag == Global.ProxyTag + Global.BalancerTagSuffix)?.strategy;
            _coreConfig.routing.balancers.Add(new BalancersItem4Ray
            {
                tag = Global.PerAppBalancerTag,
                selector = [Global.ProxyTag],
                strategy = groupStrategy != null
                    ? JsonUtils.Deserialize<BalancersStrategy4Ray>(JsonUtils.Serialize(groupStrategy))
                    : new BalancersStrategy4Ray { type = "random" },
                fallbackTag = proxyTag,
            });
        }
        // S18: a random/roundRobin balancer with a fallbackTag
        // requires a burstObservatory in Xray 26.x, or the core
        // refuses to start. Pair it, covering the proxy selector.
        if (_coreConfig.burstObservatory == null)
        {
            _coreConfig.burstObservatory = new BurstObservatory4Ray
            {
                subjectSelector = [Global.ProxyTag],
                pingConfig = new()
                {
                    destination = ConfigTextHandler.Config.SpeedTestItem.SpeedPingTestUrl,
                    interval = "5m",
                    timeout = "30s",
                    sampling = 2,
                }
            };
        }
        else
        {
            _coreConfig.burstObservatory.subjectSelector ??= [];
            if (!_coreConfig.burstObservatory.subjectSelector.Contains(Global.ProxyTag))
            {
                _coreConfig.burstObservatory.subjectSelector.Add(Global.ProxyTag);
            }
        }
        var localPort = _config.Inbound?.FirstOrDefault(t => t.Protocol == nameof(EInboundProtocol.socks))?.LocalPort
            ?? 10808;
        var apiPort = AetherPorts.Unreserved(
            Utils.GetFreePort(localPort + (int)EInboundProtocol.perAppApi),
            AetherPorts.ListenPortOf(_config.CoreBasicItem.AetherListenPort));
        _coreConfig.api = new Api4Ray
        {
            tag = Global.PerAppApiTag,
            listen = $"{Global.Loopback}:{apiPort}",
            services = ["RoutingService"],
        };
        return Global.PerAppBalancerTag;
    }

    private void GenRoutingUserRule(RulesItem4Ray? userRule)
    {
        try
        {
            if (userRule == null)
            {
                return;
            }
            userRule.outboundTag = GenRoutingUserRuleOutbound(userRule.outboundTag ?? Global.ProxyTag);

            userRule.port = userRule.port.NullIfEmpty();
            userRule.network = userRule.network.NullIfEmpty();
            userRule.domain = userRule.domain.NullIfEmpty();
            userRule.ip = userRule.ip.NullIfEmpty();
            userRule.protocol = userRule.protocol.NullIfEmpty();
            userRule.inboundTag = userRule.inboundTag.NullIfEmpty();
            userRule.process = userRule.process.NullIfEmpty();

            var hasDomainIpOrProcess = userRule.domain?.Count > 0
                || userRule.ip?.Count > 0
                || userRule.process?.Count > 0;
            if (hasDomainIpOrProcess)
            {
                var it = JsonUtils.DeepCopy(userRule);
                if (it.domain?.Count > 0)
                {
                    for (var k = it.domain.Count - 1; k >= 0; k--)
                    {
                        if (it.domain[k].StartsWith('#'))
                        {
                            it.domain.RemoveAt(k);
                            continue;
                        }
                        it.domain[k] = it.domain[k].Replace(Global.RoutingRuleComma, ",");
                    }
                    if (it.domain.Count == 0)
                    {
                        it.domain = null;
                    }
                }
                _coreConfig.routing.rules.Add(it);
            }
            else if (userRule.port.IsNotEmpty()
                || userRule.protocol?.Count > 0
                || userRule.inboundTag?.Count > 0
                || userRule.network != null
                )
            {
                var it = JsonUtils.DeepCopy(userRule);

                _coreConfig.routing.rules.Add(it);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private string GenRoutingUserRuleOutbound(string outboundTag)
    {
        if (Global.OutboundTags.Contains(outboundTag))
        {
            return outboundTag;
        }

        var node = context.AllProxiesMap.GetValueOrDefault($"remark:{outboundTag}");

        if (node == null
            || (!Global.XraySupportConfigType.Contains(node.ConfigType)
            && !node.ConfigType.IsGroupType()
            && node.ConfigType is not EConfigType.Outbound))
        {
            return Global.ProxyTag;
        }

        var tag = $"{node.IndexId}-{Global.ProxyTag}-{node.Remarks}";
        if (_coreConfig.outbounds.Any(p => p.tag.StartsWith(tag)))
        {
            return tag;
        }

        var service = new CoreConfigV2rayService(context with { Node = node, });
        var proxyOutbounds = service.BuildAllProxyOutbounds(tag);
        _coreConfig.outbounds.AddRange(proxyOutbounds);
        if (proxyOutbounds.Count(n => n.tag.StartsWith(tag)) > 1)
        {
            var multipleLoad = service.FindFirstPolicyGroupMultipleLoad() ?? EMultipleLoad.LeastPing;
            GenObservatory(multipleLoad, tag);
            GenBalancer(multipleLoad, tag);
        }

        return tag;
    }

    private RulesItem4Ray BuildFinalRule(bool useRoutingFinal = true)
    {
        var finalOutboundTag = useRoutingFinal
            ? RoutingRuleUtils.GetFinalOutboundTag(context.RoutingItem)
            : Global.ProxyTag;
        var outboundTag = finalOutboundTag == Global.BlockTag
            ? Global.BlockTag
            : GenRoutingUserRuleOutbound(finalOutboundTag);

        var finalRule = new RulesItem4Ray()
        {
            network = "tcp,udp",
            outboundTag = outboundTag,
        };
        var balancer =
            _coreConfig?.routing?.balancers?.FirstOrDefault(b => b.tag == outboundTag + Global.BalancerTagSuffix, null);
        var domainStrategy = _coreConfig.routing?.domainStrategy ?? Global.AsIs;
        if (balancer is not null)
        {
            finalRule.outboundTag = null;
            finalRule.balancerTag = balancer.tag;
        }
        if (domainStrategy == Global.IPIfNonMatch)
        {
            finalRule.network = null;
            finalRule.ip = ["0.0.0.0/0", "::/0"];
        }
        return finalRule;
    }

    private List<string> BuildRoutingDirectExe()
    {
        var directExeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var allCoreInfo = CoreInfoManager.Instance.GetCoreInfo();

        foreach (var coreConfig in allCoreInfo)
        {
            if (!context.ProtectCoreTypeList.Contains(coreConfig.CoreType))
            {
                continue;
            }
            if (coreConfig.CoreType == ECoreType.v2rayN)
            {
                continue;
            }
            if (coreConfig.CoreExes == null)
            {
                continue;
            }
            if (coreConfig.CoreType == ECoreType.Xray)
            {
                directExeSet.Add("xray/");
                continue;
            }
            // PattN: the Aether core and the helpers beside it, those that are there
            if (coreConfig.CoreType == ECoreType.aether)
            {
                directExeSet.UnionWith(AetherBinaries.ExistingFiles(AetherBinaries.Folder));
                continue;
            }
            foreach (var baseExeName in coreConfig.CoreExes)
            {
                //directExeSet.Add(Utils.GetExeName(baseExeName));
                // PattN: the path alone; a start checks and makes what it runs
                var exePath = CoreInfoManager.Instance.GetCoreRunPath(coreConfig, out _);
                if (!exePath.IsNullOrEmpty())
                {
                    directExeSet.Add(exePath);
                }
            }
        }
        //directExeSet.Add("xray/");
        directExeSet.Add("self/");

        return directExeSet.ToList();
    }
}
