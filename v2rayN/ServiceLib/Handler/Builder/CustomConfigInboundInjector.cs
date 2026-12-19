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
public static class CustomConfigInboundInjector
{
    /// <summary>Returns the config with the app's inbounds ensured, or the
    /// input unchanged when it does not parse or nothing was missing.</summary>
    public static string Inject(string? configContent, int localPort, bool tunEnabled, int tunMtu,
        IReadOnlyList<string>? perAppApps, bool onlyLocalInbound = false)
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

            var inbounds = root["inbounds"] as JsonArray;
            if (inbounds == null)
            {
                inbounds = [];
                root["inbounds"] = inbounds;
            }
            var useFakeDns = UsesFakeDns(root);
            var changed = false;

            // Local proxy inbound: browsers need HTTP proxy on this port,
            // so a socks/http-only inbound there is upgraded to mixed in
            // place (a second inbound would bind-conflict). Any other
            // inbound already binding the local port — a duplicate proxy
            // inbound, or one whose port is written as a string/range the
            // old check missed — is removed, or the core dies on bind
            // ("Only one usage of each socket address...") in TUN mode.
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
            else if ((local["port"] as JsonValue)?.TryGetValue<int>(out var keptPort) != true || keptPort != localPort)
            {
                // String/range port: pin it to the local port as a number.
                local["port"] = localPort;
                if (!string.Equals(Str(local, "protocol"), "mixed", StringComparison.OrdinalIgnoreCase))
                {
                    local["protocol"] = "mixed";
                }
                changed = true;
            }
            else if (!string.Equals(Str(local, "protocol"), "mixed", StringComparison.OrdinalIgnoreCase))
            {
                local["protocol"] = "mixed";
                var settings = local["settings"] as JsonObject;
                if (settings == null)
                {
                    settings = new JsonObject();
                    local["settings"] = settings;
                }
                settings["udp"] = true;
                changed = true;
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

            if (tunEnabled)
            {
                var tun = inbounds.OfType<JsonObject>().FirstOrDefault(t =>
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
                // Normalize an Android TUN inbound (name/MTU only, no
                // gateway or routes) into one Windows can route into.
                var settings = tun["settings"] as JsonObject;
                if (settings == null)
                {
                    settings = new JsonObject();
                    tun["settings"] = settings;
                }
                changed |= SetIfMissing(settings, "name", "xray_tun");
                if (settings["gateway"] is not JsonArray { Count: > 0 })
                {
                    settings["gateway"] = new JsonArray("172.18.0.1/30");
                    changed = true;
                }
                if (settings["autoSystemRoutingTable"] is not JsonArray { Count: > 0 })
                {
                    settings["autoSystemRoutingTable"] = new JsonArray("0.0.0.0/0");
                    changed = true;
                }
                changed |= SetIfMissing(settings, "autoOutboundsInterface", "auto");
                if (tunMtu > 0 && settings["MTU"] == null)
                {
                    settings["MTU"] = tunMtu;
                    changed = true;
                }
                if (tun["sniffing"] == null)
                {
                    tun["sniffing"] = Sniffing(useFakeDns);
                    changed = true;
                }
                changed |= EnsureFakeDnsSniffing(tun, useFakeDns);

                try
                {
                    changed |= EnsureTunRules(root, perAppApps);
                }
                catch
                {
                    // Inbounds alone still restore traffic; rules are a bonus.
                }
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
        catch
        {
            // Never break config generation: verbatim is the old behaviour.
            return configContent;
        }
    }

    // DNS hijack + self-protection + Per-App rules at the top of routing,
    // mirroring the normal TUN generation. Only added when the config has
    // the outbounds they point at; the dns outbound is ensured.
    private static bool EnsureTunRules(JsonObject root, IReadOnlyList<string>? perAppApps)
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
        if (rules.OfType<JsonObject>().Any(t =>
                Str(t, "outboundTag") == Global.DnsOutboundTag && Str(t, "port") == "53"))
        {
            return changed;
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
        if (apps.Count > 0 && HasOutbound(root, Global.DirectTag))
        {
            prepend.Add(Rule(("port", "53"), ("process", Strings(apps)), ("outboundTag", Global.DnsOutboundTag)));
            prepend.Add(Rule(("process", Strings(apps)), ("outboundTag", Global.DirectTag)));
        }
        prepend.Add(Rule(("inboundTag", Strings("tun", "socks")), ("port", "53"),
            ("outboundTag", Global.DnsOutboundTag)));

        for (var i = prepend.Count - 1; i >= 0; i--)
        {
            rules.Insert(0, prepend[i]);
        }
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
            destOverride.Add("fakedns");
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
        if (destOverride.Any(t => t?.GetValue<string>() == "fakedns"))
        {
            return false;
        }
        destOverride.Add("fakedns");
        return true;
    }

    private static bool UsesFakeDns(JsonObject root) =>
        root["dns"] is JsonObject dns
        && dns["servers"] is JsonArray servers
        && servers.Any(t => t?.GetValue<string>() == "fakedns"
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
        if (inbound["port"] is not JsonValue value)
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
        if (value.TryGetValue<string>(out var text) && text.IsNotEmpty())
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

    private static string? Str(JsonObject obj, string key) =>
        (obj[key] as JsonValue)?.TryGetValue<string>(out var value) == true ? value : null;
}
