namespace ServiceLib.Handler.Builder;

// SaeidN: a Custom profile's Address is a config file, not a server, so
// TCP ping has nothing to dial. Pull the first real outbound's endpoint
// out of the full config (flat settings, or legacy vnext/servers).
public static class CustomConfigEndpoint
{
    public static bool TryGet(string? configContent, out string address, out int port)
    {
        address = string.Empty;
        port = 0;
        try
        {
            if (configContent.IsNullOrEmpty()
                || JsonUtils.ParseJson(configContent) is not JsonObject root
                || root["outbounds"] is not JsonArray outbounds)
            {
                return false;
            }
            foreach (var outbound in outbounds.OfType<JsonObject>())
            {
                var protocol = Str(outbound, "protocol");
                if (protocol is null
                    || protocol.Equals("freedom", StringComparison.OrdinalIgnoreCase)
                    || protocol.Equals("blackhole", StringComparison.OrdinalIgnoreCase)
                    || protocol.Equals("dns", StringComparison.OrdinalIgnoreCase)
                    || protocol.Equals("loopback", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (outbound["settings"] is not JsonObject settings)
                {
                    continue;
                }
                if (TryEndpoint(settings, out address, out port))
                {
                    return true;
                }
                foreach (var key in new[] { "vnext", "servers" })
                {
                    if (settings[key] is JsonArray { Count: > 0 } list
                        && list[0] is JsonObject first
                        && TryEndpoint(first, out address, out port))
                    {
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Unparseable config: no endpoint, caller falls back.
        }
        return false;
    }

    private static bool TryEndpoint(JsonObject obj, out string address, out int port)
    {
        address = Str(obj, "address") ?? string.Empty;
        port = 0;
        if (address.IsNullOrEmpty())
        {
            return false;
        }
        if (obj["port"] is JsonValue value)
        {
            if (value.TryGetValue<int>(out var number))
            {
                port = number;
            }
            else if (value.TryGetValue<string>(out var text))
            {
                int.TryParse(text, out port);
            }
        }
        return port > 0;
    }

    private static string? Str(JsonObject obj, string key) =>
        (obj[key] as JsonValue)?.TryGetValue<string>(out var value) == true ? value : null;
}
