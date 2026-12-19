namespace ServiceLib.Handler.Builder;

// SaeidN: a verbatim custom config (e.g. a full config that came from a
// phone subscription through the backup converter) carries whatever
// inbounds its author wrote — often no mixed inbound on the app's local
// port and never a TUN inbound. The core then starts and even answers a
// delay test, but system-proxy and TUN traffic has nowhere to enter, so
// nothing opens. PattNG injects the TUN inbound into custom configs on
// the phone; do the same here for the mixed and TUN inbounds, plus the
// Per-App direct rule, without touching the config's own outbounds,
// routing or DNS.
public static class CustomConfigInboundInjector
{
    /// <summary>Returns the config with the app's inbounds ensured, or the
    /// input unchanged when it does not parse or nothing was missing.</summary>
    public static string Inject(string? configContent, int localPort, bool tunEnabled, int tunMtu,
        IReadOnlyList<string>? perAppApps)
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

            var changed = false;
            if (!inbounds.OfType<JsonObject>().Any(IsLocalProxyInbound(localPort)))
            {
                inbounds.Add(new JsonObject
                {
                    ["tag"] = "socks",
                    ["port"] = localPort,
                    ["listen"] = "127.0.0.1",
                    ["protocol"] = "mixed",
                    ["settings"] = new JsonObject { ["udp"] = true },
                    ["sniffing"] = new JsonObject
                    {
                        ["enabled"] = true,
                        ["destOverride"] = new JsonArray("http", "tls", "quic"),
                    },
                });
                changed = true;
            }

            if (tunEnabled && !inbounds.OfType<JsonObject>().Any(t =>
                    string.Equals(Str(t, "protocol"), "tun", StringComparison.OrdinalIgnoreCase)))
            {
                inbounds.Add(new JsonObject
                {
                    ["tag"] = "tun",
                    ["protocol"] = "tun",
                    ["settings"] = new JsonObject
                    {
                        ["name"] = "xray_tun",
                        ["MTU"] = tunMtu > 0 ? tunMtu : 9000,
                        ["gateway"] = new JsonArray("172.18.0.1/30"),
                        ["autoSystemRoutingTable"] = new JsonArray("0.0.0.0/0"),
                        ["autoOutboundsInterface"] = "auto",
                    },
                    ["sniffing"] = new JsonObject
                    {
                        ["enabled"] = true,
                        ["destOverride"] = new JsonArray("http", "tls", "quic"),
                    },
                });
                changed = true;

                // Per-App bypass for the injected TUN: listed apps go direct,
                // when the config has a direct outbound to send them to.
                if (perAppApps is { Count: > 0 } && HasOutbound(root, Global.DirectTag))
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
                    var apps = new JsonArray();
                    foreach (var app in perAppApps.Where(t => t.IsNotEmpty()))
                    {
                        apps.Add(app);
                    }
                    if (apps.Count > 0)
                    {
                        rules.Insert(0, new JsonObject
                        {
                            ["type"] = "field",
                            ["process"] = apps,
                            ["outboundTag"] = Global.DirectTag,
                        });
                        changed = true;
                    }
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

    private static Func<JsonObject, bool> IsLocalProxyInbound(int localPort) => inbound =>
        (inbound["port"] as JsonValue)?.TryGetValue<int>(out var port) == true
        && port == localPort
        && Str(inbound, "protocol") is { } protocol
        && (protocol.Equals("mixed", StringComparison.OrdinalIgnoreCase)
            || protocol.Equals("socks", StringComparison.OrdinalIgnoreCase)
            || protocol.Equals("http", StringComparison.OrdinalIgnoreCase));

    private static bool HasOutbound(JsonObject root, string tag) =>
        root["outbounds"] is JsonArray outbounds
        && outbounds.OfType<JsonObject>().Any(t => Str(t, "tag") == tag);

    private static string? Str(JsonObject obj, string key) =>
        (obj[key] as JsonValue)?.TryGetValue<string>(out var value) == true ? value : null;
}
