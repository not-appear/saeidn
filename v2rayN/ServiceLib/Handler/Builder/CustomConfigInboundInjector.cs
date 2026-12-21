namespace ServiceLib.Handler.Builder;

// SaeidN: a verbatim custom config (e.g. a full config that came from a
// phone subscription through the backup converter) carries whatever
// inbounds its author wrote. The typical phone template has one socks-only
// inbound on 10808 and no usable TUN inbound: the core starts and the
// SOCKS availability check answers, but browsers speak HTTP proxy to the
// system-proxy port and TUN traffic has nowhere to enter, so nothing
// opens in either mode. PattNG injects the TUN inbound into custom
// configs on the phone; do the equivalent here — upgrade/add the mixed
// inbound, normalize/add the TUN inbound, ensure the DNS outbound and the
// TUN self-protection/Per-App rules — without touching the config's own
// outbounds or its routing beyond prepending those rules.
//
// Hardening (S6): phone templates also write the legacy singular
// "inbound"/"outbound" objects (Xray builds those in addition to the
// arrays, so a legacy socks on 10808 beside the ensured mixed inbound
// bind-fails), capitalized keys (Go's JSON matching is case-insensitive,
// so "Port": 10808 binds too), dokodemo-door or other non-proxy inbounds
// on the local port, duplicate tags (Xray refuses to start), and a local
// inbound listening on a LAN address browsers never dial. All are folded
// or removed so exactly one inbound binds the local port.
public static class CustomConfigInboundInjector
{
    /// <summary>Returns the config with the app's inbounds ensured, or the
    /// input unchanged when it does not parse or nothing was missing.</summary>
    public static string Inject(string? configContent, int localPort, bool tunEnabled, int tunMtu,
        IReadOnlyList<string>? perAppApps, bool onlyLocalInbound = false, bool iranPreset = false,
        bool perAppEnabled = true, IReadOnlyList<string>? directExceptions = null)
    {
        if (configContent.IsNullOrEmpty())
        {
            return configContent ?? string.Empty;
        }
        try
        {
            if (JsonUtils.ParseJson(configContent) is not JsonObject root)
            {
                return configContent;
            }

            var changed = false;
            var inbounds = EnsureInboundArray(root, ref changed);
            changed |= FoldLegacyOutbound(root);
            var useFakeDns = UsesFakeDns(root);

            // Local proxy inbound: browsers need HTTP proxy on this port,
            // so a socks/http-only inbound there is upgraded to mixed in
            // place (a second inbound would bind-conflict). Any other
            // inbound already binding the local port — a duplicate proxy
            // inbound, a dokodemo-door, or one whose port is written as a
            // string/range/capitalized key the old check missed — is
            // removed, or the core dies on bind ("Only one usage of each
            // socket address...") in TUN mode.
            var local = inbounds.OfType<JsonObject>().FirstOrDefault(IsLocalProxyInbound(localPort));
            foreach (var duplicate in inbounds.OfType<JsonObject>()
                         .Where(t => !ReferenceEquals(t, local) && BindsPort(t, localPort)).ToList())
            {
                inbounds.Remove(duplicate);
                changed = true;
            }
            if (local == null)
            {
                local = new JsonObject
                {
                    ["tag"] = "socks",
                    ["port"] = localPort,
                    ["listen"] = "127.0.0.1",
                    ["protocol"] = "mixed",
                    ["settings"] = new JsonObject { ["udp"] = true },
                    ["sniffing"] = Sniffing(useFakeDns),
                };
                inbounds.Add(local);
                changed = true;
            }
            else
            {
                changed |= NormalizeLocalInbound(local, localPort);
            }
            changed |= EnsureFakeDnsSniffing(local, useFakeDns);

            if (onlyLocalInbound)
            {
                // Speedtest: the test core must bind only its test port;
                // the config's own inbounds (e.g. 10808) would fight the
                // running main core.
                foreach (var other in inbounds.OfType<JsonObject>()
                             .Where(t => !ReferenceEquals(t, local)).ToList())
                {
                    inbounds.Remove(other);
                    changed = true;
                }
            }

            JsonObject? tun = null;
            if (tunEnabled)
            {
                tun = inbounds.OfType<JsonObject>().FirstOrDefault(t =>
                    string.Equals(Str(t, "protocol"), "tun", StringComparison.OrdinalIgnoreCase));
                // Duplicate TUN inbounds fight over the same device name.
                foreach (var duplicate in inbounds.OfType<JsonObject>()
                             .Where(t => !ReferenceEquals(t, tun)
                                 && string.Equals(Str(t, "protocol"), "tun", StringComparison.OrdinalIgnoreCase))
                             .ToList())
                {
                    inbounds.Remove(duplicate);
                    changed = true;
                }
                if (tun == null)
                {
                    tun = new JsonObject { ["tag"] = "tun", ["protocol"] = "tun" };
                    inbounds.Add(tun);
                    changed = true;
                }
                if (Str(tun, "tag").IsNullOrEmpty())
                {
                    SetCanonical(tun, "tag", "tun");
                    changed = true;
                }
                // Normalize an Android TUN inbound (name/MTU only, no
                // gateway or routes) into one Windows can route into.
                var settings = tun["settings"] as JsonObject;
                if (settings == null)
                {
                    settings = new JsonObject();
                    tun["settings"] = settings;
                }
                changed |= SetIfMissing(settings, "name", "xray_tun");
                // SaeidN S12: mirror the normal-profile TUN (V2rayInboundService).
                // The injected TUN used to route only 0.0.0.0/0 with an IPv4
                // gateway, so IPv6 bypassed the tunnel entirely: filtered
                // sites with AAAA records half-opened direct (YouTube fine
                // over IPv4, other sites broken) while the tunnel looked up.
                // Route ::/0 into the TUN with an IPv6 gateway, and ask Xray
                // to WFP-block DNS/misconfigured-TUN leaks on Windows.
                if (settings["gateway"] is not JsonArray { Count: > 0 } gateway)
                {
                    settings["gateway"] = new JsonArray("172.18.0.1/30", "fc00::172:18:0:1/126");
                    changed = true;
                }
                else if (!gateway.Any(t => (SafeString(t) ?? string.Empty).Contains(':')))
                {
                    gateway.Add(JsonValue.Create("fc00::172:18:0:1/126"));
                    changed = true;
                }
                if (settings["autoSystemRoutingTable"] is not JsonArray { Count: > 0 } routes)
                {
                    settings["autoSystemRoutingTable"] = new JsonArray("0.0.0.0/0", "::/0");
                    changed = true;
                }
                else if (!routes.Any(t => SafeString(t) == "::/0"))
                {
                    routes.Add(JsonValue.Create("::/0"));
                    changed = true;
                }
                if (settings["autoSystemWfpBlockLeak"] == null)
                {
                    settings["autoSystemWfpBlockLeak"] = new JsonArray("dns", "misconfigtun");
                    changed = true;
                }
                // SaeidN S13: Xray refuses to build the TUN inbound when
                // autoSystemWfpBlockLeak is set but the TUN settings carry
                // no "dns" list ("... needs dns to be set") — S12 added the
                // WFP block without it and TUN stopped starting on Custom
                // profiles. Mirror the sample TUN inbound's DNS servers.
                if (settings["dns"] is not JsonArray { Count: > 0 })
                {
                    settings["dns"] = new JsonArray("8.8.8.8", "8.8.4.4");
                    changed = true;
                }
                changed |= SetIfMissing(settings, "autoOutboundsInterface", "auto");
                // SaeidN S12: cap an oversized phone MTU (9000 jumbo from the
                // Android template fragments/black-holes on Iranian links,
                // another half-open cause); 1280 is the safe TUN default.
                var effectiveMtu = tunMtu is > 0 and <= 1500 ? tunMtu : 1280;
                var currentMtu = settings["MTU"] is JsonValue mtuValue && mtuValue.TryGetValue<int>(out var mtuInt)
                    ? mtuInt
                    : 0;
                if (currentMtu != effectiveMtu && (currentMtu <= 0 || currentMtu > 1500))
                {
                    settings["MTU"] = effectiveMtu;
                    changed = true;
                }
                if (tun["sniffing"] == null)
                {
                    tun["sniffing"] = Sniffing(useFakeDns);
                    changed = true;
                }
                changed |= EnsureFakeDnsSniffing(tun, useFakeDns);
            }

            // Duplicate tags make Xray refuse to start; rename later
            // duplicates (routing references keep matching the first).
            changed |= DedupeTags(inbounds);
            if (root["outbounds"] is JsonArray outbounds)
            {
                changed |= DedupeTags(outbounds);
            }

            // SaeidN S11: rule order is TUN self-protection/Per-App first,
            // then the Iran-preset direct rules, then the config's own
            // rules. The preset used to skip Custom profiles entirely, so
            // with an all-Custom group the toggle was on and banking/gov
            // sites still went through the tunnel and did not open.
            var prepend = new List<JsonObject>();
            // SaeidN S21: «استثناهای مستقیم» ahead of TUN/Per-App, the Iran
            // preset and the config's own rules, preset on or off.
            if (!onlyLocalInbound && directExceptions is { Count: > 0 })
            {
                try
                {
                    var (exChanged, exRules) = EnsureDirectExceptions(root, directExceptions);
                    changed |= exChanged;
                    prepend.AddRange(exRules);
                }
                catch (Exception ex)
                {
                    Logging.SaveLog($"CustomConfigInboundInjector: direct exceptions injection failed: {ex}");
                }
            }
            if (tunEnabled && tun != null)
            {
                try
                {
                    var (tunChanged, tunRules) = EnsureTunRules(root, perAppApps, Str(local, "tag"), Str(tun, "tag"), localPort, perAppEnabled);
                    changed |= tunChanged;
                    prepend.AddRange(tunRules);
                }
                catch
                {
                    // Inbounds alone still restore traffic; rules are a bonus.
                }
            }
            if (iranPreset && !onlyLocalInbound)
            {
                try
                {
                    var (iranChanged, iranRules) = EnsureIranPreset(root);
                    changed |= iranChanged;
                    prepend.AddRange(iranRules);
                }
                catch (Exception ex)
                {
                    Logging.SaveLog($"CustomConfigInboundInjector: Iran preset injection failed: {ex}");
                }
            }
            if (prepend.Count > 0)
            {
                var routing = root["routing"] as JsonObject;
                if (routing == null)
                {
                    routing = new JsonObject();
                    root["routing"] = routing;
                }
                var rules = routing["rules"] as JsonArray;
                if (rules == null)
                {
                    rules = [];
                    routing["rules"] = rules;
                }
                for (var i = prepend.Count - 1; i >= 0; i--)
                {
                    rules.Insert(0, prepend[i]);
                }
                changed = true;
            }

            if (!changed)
            {
                return configContent;
            }
            return root.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
        }
        catch (Exception ex)
        {
            // Never break config generation: verbatim is the old behaviour.
            Logging.SaveLog($"CustomConfigInboundInjector: injection failed, using verbatim config: {ex}");
            return configContent;
        }
    }

    // "inbounds" as an array, folding in a legacy singular "inbound"
    // object (and an "inbounds" mistakenly written as one object): Xray
    // builds the singular form in addition to the array, so leaving it
    // beside the ensured inbounds can bind the local port twice.
    private static JsonArray EnsureInboundArray(JsonObject root, ref bool changed)
    {
        JsonArray inbounds;
        switch (root["inbounds"])
        {
            case JsonArray array:
                inbounds = array;
                break;
            case JsonObject single:
                inbounds = [single.DeepClone()];
                root["inbounds"] = inbounds;
                changed = true;
                break;
            default:
                inbounds = [];
                root["inbounds"] = inbounds;
                changed = true;
                break;
        }
        if (root["inbound"] is JsonObject legacy)
        {
            inbounds.Add(legacy.DeepClone());
            root.Remove("inbound");
            changed = true;
        }
        else if (root.ContainsKey("inbound"))
        {
            root.Remove("inbound");
            changed = true;
        }
        return inbounds;
    }

    // Legacy singular "outbound": fold it into "outbounds" when that is
    // missing/empty (it is then the config's only/default outbound), and
    // drop it when its tag duplicates an array outbound (Xray refuses
    // duplicate outbound tags). A distinct legacy outbound beside the
    // array is left alone: its position in Xray's outbound order is not
    // something to guess at.
    private static bool FoldLegacyOutbound(JsonObject root)
    {
        if (root["outbound"] is not JsonObject legacy)
        {
            return root.Remove("outbound");
        }
        var outbounds = root["outbounds"] as JsonArray;
        if (outbounds is not { Count: > 0 })
        {
            root["outbounds"] = new JsonArray(legacy.DeepClone());
            root.Remove("outbound");
            return true;
        }
        var tag = Str(legacy, "tag");
        if (tag.IsNotEmpty() && outbounds.OfType<JsonObject>().Any(t => Str(t, "tag") == tag))
        {
            root.Remove("outbound");
            return true;
        }
        return false;
    }

    // The kept local inbound, pinned to the local port as a number,
    // upgraded to mixed, and listening where browsers dial it.
    private static bool NormalizeLocalInbound(JsonObject local, int localPort)
    {
        var changed = false;
        if (Get(local, "port") is not JsonValue { } portValue
            || portValue.GetValueKind() != JsonValueKind.Number
            || !portValue.TryGetValue<int>(out var keptPort)
            || keptPort != localPort)
        {
            // String/range/capitalized-key port: pin it as a number.
            SetCanonical(local, "port", localPort);
            changed = true;
        }
        if (!string.Equals(Str(local, "protocol"), "mixed", StringComparison.OrdinalIgnoreCase))
        {
            SetCanonical(local, "protocol", "mixed");
            var settings = local["settings"] as JsonObject;
            if (settings == null)
            {
                settings = new JsonObject();
                local["settings"] = settings;
            }
            settings["udp"] = true;
            changed = true;
        }
        var listen = Str(local, "listen");
        if (listen.IsNotEmpty() && !IsLoopbackListen(listen))
        {
            // e.g. a LAN address from the phone template: the system
            // proxy dials 127.0.0.1, so nothing would connect.
            SetCanonical(local, "listen", "127.0.0.1");
            changed = true;
        }
        if (Str(local, "tag").IsNullOrEmpty())
        {
            SetCanonical(local, "tag", "socks");
            changed = true;
        }
        return changed;
    }

    private static bool IsLoopbackListen(string listen) =>
        listen.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || listen.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || listen.Equals("::1", StringComparison.OrdinalIgnoreCase)
        || listen.Equals("[::1]", StringComparison.OrdinalIgnoreCase)
        || listen.Equals("0.0.0.0", StringComparison.OrdinalIgnoreCase)
        || listen.Equals("::", StringComparison.OrdinalIgnoreCase)
        || listen.Equals("[::]", StringComparison.OrdinalIgnoreCase);

    private static bool DedupeTags(JsonArray items)
    {
        var changed = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items.OfType<JsonObject>())
        {
            var tag = Str(item, "tag");
            if (tag.IsNullOrEmpty())
            {
                continue;
            }
            if (seen.Add(tag))
            {
                continue;
            }
            var renamed = tag;
            var suffix = 2;
            while (!seen.Add(renamed = $"{tag}-{suffix++}"))
            {
            }
            SetCanonical(item, "tag", renamed);
            changed = true;
        }
        return changed;
    }

    // DNS hijack + self-protection + Per-App rules at the top of routing,
    // mirroring the normal TUN generation. Only added when the config has
    // the outbounds they point at; the dns outbound is ensured.
    private static (bool Changed, List<JsonObject> Rules) EnsureTunRules(JsonObject root,
        IReadOnlyList<string>? perAppApps, string? localTag, string? tunTag, int localPort,
        bool perAppEnabled)
    {
        var changed = false;
        if (!HasOutbound(root, Global.DnsOutboundTag))
        {
            var outbounds = root["outbounds"] as JsonArray;
            if (outbounds == null)
            {
                outbounds = [];
                root["outbounds"] = outbounds;
            }
            outbounds.Add(new JsonObject
            {
                ["tag"] = Global.DnsOutboundTag,
                ["protocol"] = "dns",
                ["settings"] = new JsonObject { ["userLevel"] = 12 },
            });
            changed = true;
        }

        var existingRules = (root["routing"] as JsonObject)?["rules"] as JsonArray;
        if (existingRules != null && existingRules.OfType<JsonObject>().Any(t =>
                Str(t, "outboundTag") == Global.DnsOutboundTag && Str(t, "port") == "53"))
        {
            return (changed, []);
        }

        var prepend = new List<JsonObject>
        {
            Rule(("port", "53"), ("process", Strings("xray/", "self/")), ("outboundTag", Global.DnsOutboundTag)),
        };
        if (HasOutbound(root, Global.DirectTag))
        {
            prepend.Add(Rule(("process", Strings("xray/", "self/")), ("outboundTag", Global.DirectTag)));
        }
        var apps = (perAppApps ?? []).Where(t => t.IsNotEmpty()).ToList();
        if (apps.Count > 0)
        {
            // SaeidN S17: same hot-toggle shape as generated configs —
            // the process rule points at the perapp-balancer and the
            // toggle flips its override through the API, so the rule is
            // emitted whether Per-App is on or off. The balancer's
            // selector deliberately matches no outbound, so its own pick
            // is empty and fallbackTag (the config's main proxy outbound)
            // decides: listed apps use the tunnel until the override
            // says direct, and no selector prefix can collide with the
            // config's own tags. When the shape is unsafe (sing-box
            // config, no identifiable proxy outbound, a foreign api
            // object, ...) the old behaviour is kept: a direct rule only
            // while enabled, and toggling reloads.
            var hot = TryEnsurePerAppBalancer(root, localPort);
            if (hot)
            {
                prepend.Add(Rule(("port", "53"), ("process", Strings(apps)), ("outboundTag", Global.DnsOutboundTag)));
                prepend.Add(Rule(("process", Strings(apps)), ("balancerTag", Global.PerAppBalancerTag)));
            }
            else if (perAppEnabled && HasOutbound(root, Global.DirectTag))
            {
                prepend.Add(Rule(("port", "53"), ("process", Strings(apps)), ("outboundTag", Global.DnsOutboundTag)));
                prepend.Add(Rule(("process", Strings(apps)), ("outboundTag", Global.DirectTag)));
            }
        }
        // The config's own inbound tags, not assumed "tun"/"socks": a
        // template naming them "tun-in"/"socks-in" would never match.
        var inboundTags = new[] { tunTag, localTag }
            .Where(t => t.IsNotEmpty()).Distinct().ToList();
        prepend.Add(Rule(("inboundTag", Strings(inboundTags)), ("port", "53"),
            ("outboundTag", Global.DnsOutboundTag)));

        return (true, prepend);
    }

    // SaeidN S17: add the perapp-balancer + RoutingService API to a
    // Custom config when that is unambiguous. False (keep the old direct
    // rule + reload toggle) when: the config is sing-box-shaped, no main
    // proxy outbound can be identified, a perapp-balancer or our API tag
    // already exists, or the config carries its own api object that does
    // not already expose RoutingService on a listen address.
    private static bool TryEnsurePerAppBalancer(JsonObject root, int localPort)
    {
        try
        {
            var outbounds = root["outbounds"] as JsonArray;
            if (outbounds == null)
            {
                return false;
            }
            var outboundList = outbounds.OfType<JsonObject>().ToList();
            if (outboundList.Any(t => Str(t, "type") != null)
                && !outboundList.Any(t => Str(t, "protocol") != null))
            {
                Logging.SaveLog("CustomConfigInboundInjector: Per-App hot toggle skipped (sing-box-shaped config)");
                return false;
            }
            if (outboundList.Any(t => Str(t, "tag") == Global.PerAppApiTag))
            {
                Logging.SaveLog("CustomConfigInboundInjector: Per-App hot toggle skipped (API tag already used)");
                return false;
            }
            var routing = root["routing"] as JsonObject;
            var balancers = routing?["balancers"] as JsonArray;
            if (balancers != null && balancers.OfType<JsonObject>()
                    .Any(t => Str(t, "tag") == Global.PerAppBalancerTag))
            {
                Logging.SaveLog("CustomConfigInboundInjector: Per-App hot toggle skipped (balancer tag already used)");
                return false;
            }
            // The main proxy outbound: first tagged outbound that is not
            // direct/block/dns and not a freedom/blackhole/dns protocol.
            var proxy = outboundList.FirstOrDefault(t =>
            {
                var tag = Str(t, "tag");
                var protocol = Str(t, "protocol");
                return tag.IsNotEmpty()
                    && tag != Global.DirectTag && tag != Global.BlockTag && tag != Global.DnsOutboundTag
                    && protocol.IsNotEmpty()
                    && !protocol.Equals("freedom", StringComparison.OrdinalIgnoreCase)
                    && !protocol.Equals("blackhole", StringComparison.OrdinalIgnoreCase)
                    && !protocol.Equals("dns", StringComparison.OrdinalIgnoreCase);
            });
            var proxyTag = Str(proxy!, "tag");
            if (proxy == null || proxyTag.IsNullOrEmpty())
            {
                Logging.SaveLog("CustomConfigInboundInjector: Per-App hot toggle skipped (no main proxy outbound)");
                return false;
            }
            // API: reuse the config's own when it already serves
            // RoutingService on a listen address; never rewrite a
            // foreign api object.
            var api = root["api"] as JsonObject;
            if (root.ContainsKey("api"))
            {
                var services = api?["services"] as JsonArray;
                if (api == null || Str(api, "listen").IsNullOrEmpty()
                    || services == null
                    || !services.Any(t => SafeString(t) == "RoutingService"))
                {
                    Logging.SaveLog("CustomConfigInboundInjector: Per-App hot toggle skipped (foreign api object)");
                    return false;
                }
            }
            else
            {
                var apiPort = Utils.GetFreePort(localPort + (int)EInboundProtocol.perAppApi);
                var inbounds = root["inbounds"] as JsonArray;
                while (inbounds != null && inbounds.OfType<JsonObject>().Any(t => BindsPort(t, apiPort)))
                {
                    apiPort = Utils.GetFreePort(apiPort + 1);
                }
                root["api"] = new JsonObject
                {
                    ["tag"] = Global.PerAppApiTag,
                    ["listen"] = $"{Global.Loopback}:{apiPort}",
                    ["services"] = Strings("RoutingService"),
                };
            }
            if (!HasOutbound(root, Global.DirectTag))
            {
                outbounds.Add(new JsonObject
                {
                    ["tag"] = Global.DirectTag,
                    ["protocol"] = "freedom",
                    ["settings"] = new JsonObject { ["domainStrategy"] = "UseIP" },
                });
            }
            if (routing == null)
            {
                routing = new JsonObject();
                root["routing"] = routing;
            }
            balancers = routing["balancers"] as JsonArray;
            if (balancers == null)
            {
                balancers = [];
                routing["balancers"] = balancers;
            }
            balancers.Add(new JsonObject
            {
                ["tag"] = Global.PerAppBalancerTag,
                ["selector"] = Strings("saeidn-perapp-none"),
                ["strategy"] = new JsonObject { ["type"] = "random" },
                ["fallbackTag"] = proxyTag,
            });
            // S18: Xray 26.x refuses to start a random/roundRobin
            // balancer that carries a fallbackTag unless a
            // burstObservatory is present ("balancing strategy random
            // requires an observatory" — S17 broke core start on
            // Custom profiles). Pair the balancer with one covering
            // the fallback outbound; merge into the config's own
            // burstObservatory when it already has one.
            if (root["burstObservatory"] is JsonObject burst)
            {
                var selectors = burst["subjectSelector"] as JsonArray;
                if (selectors == null)
                {
                    selectors = [];
                    burst["subjectSelector"] = selectors;
                }
                if (!selectors.Any(t => SafeString(t) == proxyTag))
                {
                    selectors.Add(proxyTag);
                }
            }
            else
            {
                root["burstObservatory"] = new JsonObject
                {
                    ["subjectSelector"] = Strings(proxyTag),
                    ["pingConfig"] = new JsonObject
                    {
                        ["destination"] = "https://www.gstatic.com/generate_204",
                        ["interval"] = "5m",
                        ["timeout"] = "30s",
                        ["sampling"] = 2,
                    },
                };
            }
            return true;
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"CustomConfigInboundInjector: Per-App hot toggle skipped ({ex.Message})");
            return false;
        }
    }

    // SaeidN S21: the user's direct exceptions inside a Custom (Xray)
    // config: direct outbound ensured, one domain rule + one IP rule at
    // the very top of routing. Injected into the generated copy only;
    // editing the list regenerates from the untouched source config.
    private static (bool Changed, List<JsonObject> Rules) EnsureDirectExceptions(
        JsonObject root, IReadOnlyList<string> rawEntries)
    {
        var entries = DirectExceptionsLogic.Parse(rawEntries).Entries;
        if (entries.Count == 0)
        {
            return (false, []);
        }
        var outbounds = root["outbounds"] as JsonArray;
        if (outbounds != null
            && outbounds.OfType<JsonObject>().Any(t => Str(t, "type") != null)
            && !outbounds.OfType<JsonObject>().Any(t => Str(t, "protocol") != null))
        {
            Logging.SaveLog("CustomConfigInboundInjector: direct exceptions not applied to sing-box-shaped custom config");
            return (false, []);
        }

        var changed = false;
        if (outbounds == null)
        {
            outbounds = [];
            root["outbounds"] = outbounds;
        }
        if (!HasOutbound(root, Global.DirectTag))
        {
            outbounds.Add(new JsonObject
            {
                ["tag"] = Global.DirectTag,
                ["protocol"] = "freedom",
                ["settings"] = new JsonObject { ["domainStrategy"] = "UseIP" },
            });
            changed = true;
        }

        var domains = entries.Select(t => t.XrayDomain)
            .Where(t => t != null).Cast<string>().ToList();
        var ips = entries.Select(t => t.XrayIp)
            .Where(t => t != null).Cast<string>().ToList();
        if (ips.Count > 0)
        {
            var routing = root["routing"] as JsonObject;
            if (routing == null)
            {
                routing = new JsonObject();
                root["routing"] = routing;
            }
            var strategy = Str(routing, "domainStrategy");
            if (strategy == null || strategy.Equals("AsIs", StringComparison.OrdinalIgnoreCase))
            {
                SetCanonical(routing, "domainStrategy", "IPIfNonMatch");
                changed = true;
            }
        }

        var rules = new List<JsonObject>();
        if (domains.Count > 0)
        {
            rules.Add(Rule(("domain", Strings(domains)), ("outboundTag", Global.DirectTag)));
        }
        if (ips.Count > 0)
        {
            rules.Add(Rule(("ip", Strings(ips)), ("outboundTag", Global.DirectTag)));
        }
        return (true, rules);
    }

    // SaeidN S11: Iran preset inside a Custom (Xray) config: direct
    // outbound ensured, banking/gov/.ir/geoip:ir direct rules (the same
    // list the routing-set preset uses), IPIfNonMatch so geoip:ir can
    // fire, and an Iranian resolver for domestic names. Everything is
    // injected into the generated copy only; toggling the preset off
    // regenerates from the untouched source config.
    private static (bool Changed, List<JsonObject> Rules) EnsureIranPreset(JsonObject root)
    {
        // A sing-box-shaped custom config (outbounds carry "type", not
        // "protocol") cannot take Xray routing rules; leave it alone.
        var outbounds = root["outbounds"] as JsonArray;
        if (outbounds != null
            && outbounds.OfType<JsonObject>().Any(t => Str(t, "type") != null)
            && !outbounds.OfType<JsonObject>().Any(t => Str(t, "protocol") != null))
        {
            Logging.SaveLog("CustomConfigInboundInjector: Iran preset not applied to sing-box-shaped custom config");
            return (false, []);
        }

        var changed = false;
        if (outbounds == null)
        {
            outbounds = [];
            root["outbounds"] = outbounds;
        }
        var direct = outbounds.OfType<JsonObject>()
            .FirstOrDefault(t => Str(t, "tag") == Global.DirectTag);
        if (direct == null)
        {
            direct = new JsonObject
            {
                ["tag"] = Global.DirectTag,
                ["protocol"] = "freedom",
                ["settings"] = new JsonObject { ["domainStrategy"] = "UseIP" },
            };
            outbounds.Add(direct);
            changed = true;
        }
        else if (string.Equals(Str(direct, "protocol"), "freedom", StringComparison.OrdinalIgnoreCase))
        {
            // Direct names must resolve through the built-in DNS (with
            // the Iranian resolver below), not the system resolver the
            // TUN captures.
            var settings = direct["settings"] as JsonObject;
            if (settings == null)
            {
                settings = new JsonObject();
                direct["settings"] = settings;
            }
            if (Str(settings, "domainStrategy") == null)
            {
                settings["domainStrategy"] = "UseIP";
                changed = true;
            }
        }

        var routing = root["routing"] as JsonObject;
        if (routing == null)
        {
            routing = new JsonObject();
            root["routing"] = routing;
        }
        var strategy = Str(routing, "domainStrategy");
        if (strategy == null || strategy.Equals("AsIs", StringComparison.OrdinalIgnoreCase))
        {
            SetCanonical(routing, "domainStrategy", "IPIfNonMatch");
            changed = true;
        }

        changed |= EnsureIranDns(root);

        var existingRules = routing["rules"] as JsonArray;
        if (existingRules != null && existingRules.OfType<JsonObject>().Any(t =>
                Str(t, "outboundTag") == Global.DirectTag
                && t["domain"] is JsonArray domains
                && domains.Any(d => SafeString(d) == "domain:ir")))
        {
            return (changed, []); // already injected (or the config's own)
        }

        var rules = SmartLogic.BuildIranPresetRules().Select(item =>
        {
            var rule = new JsonObject
            {
                ["type"] = "field",
                ["outboundTag"] = item.OutboundTag ?? Global.DirectTag,
            };
            if (item.Domain is { Count: > 0 })
            {
                rule["domain"] = Strings(item.Domain);
            }
            if (item.Ip is { Count: > 0 })
            {
                rule["ip"] = Strings(item.Ip);
            }
            return rule;
        }).ToList();
        return (true, rules);
    }

    // Iranian resolver for domestic names, ahead of the config's own DNS
    // servers (foreign resolvers answer .ir/bank names poisoned or not
    // at all). Only the .ir/bank/gov names are routed to it.
    private static bool EnsureIranDns(JsonObject root)
    {
        var dns = root["dns"] as JsonObject;
        if (dns == null)
        {
            dns = new JsonObject();
            root["dns"] = dns;
        }
        var servers = dns["servers"] as JsonArray;
        if (servers == null)
        {
            servers = [];
            dns["servers"] = servers;
        }
        var iranResolver = SmartLogic.IranDirectDns.Split(',')[0].Trim();
        if (servers.Any(t => SafeString(t) == iranResolver
                             || (t is JsonObject server && Str(server, "address") == iranResolver)))
        {
            return false;
        }
        var domains = new List<string> { "domain:ir", "geosite:category-ir" };
        domains.AddRange(SmartLogic.IranDirectDomains
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(d => "domain:" + d));
        servers.Insert(0, new JsonObject
        {
            ["address"] = iranResolver,
            ["domains"] = Strings(domains),
            ["tag"] = "saeidn-iran-dns",
        });
        return true;
    }

    private static JsonObject Rule(params (string Key, JsonNode Value)[] fields)
    {
        var rule = new JsonObject { ["type"] = "field" };
        foreach (var (key, value) in fields)
        {
            rule[key] = value;
        }
        return rule;
    }

    private static JsonArray Strings(params string[] values) => Strings(values.AsEnumerable());

    private static JsonArray Strings(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(JsonValue.Create(value));
        }
        return array;
    }

    private static JsonObject Sniffing(bool useFakeDns)
    {
        var destOverride = new JsonArray("http", "tls", "quic");
        if (useFakeDns)
        {
            destOverride.Add(JsonValue.Create("fakedns"));
        }
        return new JsonObject { ["enabled"] = true, ["destOverride"] = destOverride };
    }

    private static bool EnsureFakeDnsSniffing(JsonObject inbound, bool useFakeDns)
    {
        if (!useFakeDns || inbound["sniffing"] is not JsonObject sniffing)
        {
            return false;
        }
        var destOverride = sniffing["destOverride"] as JsonArray;
        if (destOverride == null)
        {
            sniffing["destOverride"] = new JsonArray("fakedns");
            return true;
        }
        if (destOverride.Any(t => SafeString(t) == "fakedns"))
        {
            return false;
        }
        // JsonValue.Create, not Add(string): the parsed node's options
        // have no type metadata in the AOT build and Add<T> throws,
        // aborting the whole injection.
        destOverride.Add(JsonValue.Create("fakedns"));
        return true;
    }

    private static bool UsesFakeDns(JsonObject root) =>
        root["dns"] is JsonObject dns
        && dns["servers"] is JsonArray servers
        && servers.Any(t => SafeString(t) == "fakedns"
                            || (t is JsonObject server && Str(server, "address") == "fakedns"));

    private static bool SetIfMissing(JsonObject obj, string key, string value)
    {
        if (obj[key] != null)
        {
            return false;
        }
        obj[key] = value;
        return true;
    }

    private static Func<JsonObject, bool> IsLocalProxyInbound(int localPort) => inbound =>
        BindsPort(inbound, localPort)
        && Str(inbound, "protocol") is { } protocol
        && (protocol.Equals("mixed", StringComparison.OrdinalIgnoreCase)
            || protocol.Equals("socks", StringComparison.OrdinalIgnoreCase)
            || protocol.Equals("http", StringComparison.OrdinalIgnoreCase));

    // Xray accepts the port as a number, a numeric string, or a range
    // string ("10808-10810"); a phone template may use any of them, and
    // missing one meant adding a second inbound on the same port.
    private static bool BindsPort(JsonObject inbound, int localPort)
    {
        if (Get(inbound, "port") is not JsonValue value)
        {
            return false;
        }
        if (value.TryGetValue<int>(out var port))
        {
            return port == localPort;
        }
        if (value.TryGetValue<double>(out var number))
        {
            return (int)number == localPort;
        }
        if (SafeString(value) is { } text && text.IsNotEmpty())
        {
            var parts = text.Split('-', 2);
            if (int.TryParse(parts[0].Trim(), out var from))
            {
                var to = parts.Length > 1 && int.TryParse(parts[1].Trim(), out var end) ? end : from;
                return localPort >= from && localPort <= to;
            }
        }
        return false;
    }

    private static bool HasOutbound(JsonObject root, string tag) =>
        root["outbounds"] is JsonArray outbounds
        && outbounds.OfType<JsonObject>().Any(t => Str(t, "tag") == tag);

    // Go's encoding/json matches keys case-insensitively, so a template
    // writing "Port"/"Protocol"/"Tag" still binds; read keys that way too.
    private static JsonNode? Get(JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out var exact))
        {
            return exact;
        }
        foreach (var (name, value) in obj)
        {
            if (name.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }
        return null;
    }

    // Set the canonical key, dropping case variants so the output does
    // not carry both "Port" and "port" for Xray to choose between.
    private static void SetCanonical(JsonObject obj, string key, JsonNode value)
    {
        foreach (var name in obj.Select(t => t.Key)
                     .Where(name => !name.Equals(key, StringComparison.Ordinal)
                                    && name.Equals(key, StringComparison.OrdinalIgnoreCase))
                     .ToList())
        {
            obj.Remove(name);
        }
        obj[key] = value;
    }

    private static string? Str(JsonObject obj, string key) => SafeString(Get(obj, key));

    // TryGetValue<string> throws on a number-backed JsonValue instead of
    // returning false; a template writing "tag": 123 or a numeric dns
    // server must not abort the whole injection.
    private static string? SafeString(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>()
            : null;
}
