namespace ServiceLib.Handler.Builder;

// SaeidN: current Xray (patterniha v26.12.15+) removed the legacy nested
// outbound settings (settings.vnext[].users[] for VLESS/VMess and
// settings.servers[] for Trojan/Shadowsocks/SOCKS/HTTP; XTLS #7505 —
// SOCKS/HTTP are flat address/port/user/pass now too, confirmed
// 2026-12-23 against the same removal that broke SaeidNG 2.4.6.9).
// Normal profiles
// already emit flat settings, but verbatim custom configs/outbounds can
// still carry the nested form and then the core refuses to start. Flatten
// the first nested entry into settings, preserving unknown fields and never
// overwriting a flat field that is already there.
public static class LegacyOutboundMigrator
{
    private static readonly HashSet<string> VnextProtocols = new(StringComparer.OrdinalIgnoreCase)
    {
        "vless", "vmess",
    };

    private static readonly HashSet<string> ServersProtocols = new(StringComparer.OrdinalIgnoreCase)
    {
        "trojan", "shadowsocks", "ss", "socks", "http",
    };

    /// <summary>Returns the migrated config, or the input unchanged when
    /// there is nothing to migrate or it does not parse.</summary>
    public static string Migrate(string? configContent)
    {
        if (configContent.IsNullOrEmpty())
        {
            return configContent ?? string.Empty;
        }
        try
        {
            if (JsonUtils.ParseJson(configContent) is not JsonObject root
                || root["outbounds"] is not JsonArray outbounds)
            {
                return configContent;
            }

            var changed = false;
            foreach (var outbound in outbounds.OfType<JsonObject>())
            {
                changed |= MigrateOutbound(outbound);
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
            // Never break config generation (e.g. a template outbound with a
            // repeated key, which Xray reads last-wins but JsonNode cannot
            // reserialize): the unmigrated config is the old behaviour.
            return configContent;
        }
    }

    private static bool MigrateOutbound(JsonObject outbound)
    {
        var protocol = (outbound["protocol"] as JsonValue)?.TryGetValue<string>(out var p) == true ? p : null;
        if (protocol == null || outbound["settings"] is not JsonObject settings)
        {
            return false;
        }
        if (VnextProtocols.Contains(protocol))
        {
            var changed = FlattenVnext(settings);
            // SaeidN S12: new Xray requires an explicit encryption on
            // VLESS users ("VLESS users: please add/set encryption:none")
            // and refuses to start without it — a whole ws/tls sub failed
            // its delay test this way. Default it in flat and users[]
            // shapes; never overwrite a real encryption value.
            if (string.Equals(protocol, "vless", StringComparison.OrdinalIgnoreCase))
            {
                changed |= EnsureVlessEncryption(settings);
            }
            return changed;
        }
        if (ServersProtocols.Contains(protocol))
        {
            return FlattenServers(settings);
        }
        return false;
    }

    private static bool FlattenVnext(JsonObject settings)
    {
        if (settings["vnext"] is not JsonArray { Count: > 0 } vnext
            || vnext[0] is not JsonObject server)
        {
            return false;
        }
        foreach (var (key, value) in server)
        {
            if (key == "users")
            {
                continue;
            }
            CopyIfAbsent(settings, key, value);
        }
        if (server["users"] is JsonArray { Count: > 0 } users
            && users[0] is JsonObject user)
        {
            foreach (var (key, value) in user)
            {
                CopyIfAbsent(settings, key, value);
            }
        }
        settings.Remove("vnext");
        return true;
    }

    private static bool EnsureVlessEncryption(JsonObject settings)
    {
        var changed = false;
        if (settings["encryption"] is not JsonValue value
            || !value.TryGetValue<string>(out var encryption)
            || string.IsNullOrEmpty(encryption))
        {
            settings["encryption"] = "none";
            changed = true;
        }
        if (settings["users"] is JsonArray users)
        {
            foreach (var user in users.OfType<JsonObject>())
            {
                if (user["encryption"] is not JsonValue userValue
                    || !userValue.TryGetValue<string>(out var userEncryption)
                    || string.IsNullOrEmpty(userEncryption))
                {
                    user["encryption"] = "none";
                    changed = true;
                }
            }
        }
        return changed;
    }

    private static bool FlattenServers(JsonObject settings)
    {
        if (settings["servers"] is not JsonArray { Count: > 0 } servers
            || servers[0] is not JsonObject server)
        {
            return false;
        }
        foreach (var (key, value) in server)
        {
            if (key == "users")
            {
                continue;
            }
            CopyIfAbsent(settings, key, value);
        }
        // SOCKS/HTTP: servers[].users[] ({user, pass}) flattens to
        // settings.user / settings.pass in current Xray.
        if (server["users"] is JsonArray { Count: > 0 } users
            && users[0] is JsonObject user)
        {
            foreach (var (key, value) in user)
            {
                CopyIfAbsent(settings, key, value);
            }
        }
        settings.Remove("servers");
        return true;
    }

    private static void CopyIfAbsent(JsonObject settings, string key, JsonNode? value)
    {
        if (!settings.ContainsKey(key))
        {
            settings[key] = value?.DeepClone();
        }
    }
}
