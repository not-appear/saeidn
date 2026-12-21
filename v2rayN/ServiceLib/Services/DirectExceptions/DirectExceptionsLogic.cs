using System.Globalization;

namespace ServiceLib.Services.DirectExceptions;

// SaeidN S21: «استثناهای مستقیم» — the user's own editable list of domains
// and IPs that always go direct, ahead of every routing set and of the
// Iran preset. Pure parsing/normalizing/rule-building, no I/O, so it is
// unit-tested with synthetic data. The list itself lives in guiNConfig.json
// (DirectExceptionsItem), so backup/restore carries it like Per-App.
//
// Accepted entries, one per line (commas/semicolons also separate):
//   example.com            domain and its subdomains
//   domain:example.com     same, explicit
//   full:www.example.com   exactly that host
//   keyword:example        any host containing the text
//   geosite:category-ir    geo lists, passed through
//   geoip:ir
//   192.168.1.9            single IP (v4 or v6)
//   10.0.0.0/8             CIDR range
// Blank lines and comments (# or //) are ignored. A pasted URL is reduced
// to its host. Invalid entries are reported, never silently stored.
public enum DirectExceptionKind
{
    DomainSuffix,
    DomainFull,
    DomainKeyword,
    Geosite,
    Geoip,
    IpCidr,
}

public sealed record DirectExceptionEntry(DirectExceptionKind Kind, string Value)
{
    /// <summary>The normalized text as stored in the config / shown in the editor.</summary>
    public string Text => Kind switch
    {
        DirectExceptionKind.DomainFull => "full:" + Value,
        DirectExceptionKind.DomainKeyword => "keyword:" + Value,
        DirectExceptionKind.Geosite => "geosite:" + Value,
        DirectExceptionKind.Geoip => "geoip:" + Value,
        _ => Value,
    };

    /// <summary>Xray routing "domain" matcher, or null for IP entries.</summary>
    public string? XrayDomain => Kind switch
    {
        DirectExceptionKind.DomainSuffix => "domain:" + Value,
        DirectExceptionKind.DomainFull => "full:" + Value,
        DirectExceptionKind.DomainKeyword => "keyword:" + Value,
        DirectExceptionKind.Geosite => "geosite:" + Value,
        _ => null,
    };

    /// <summary>Xray routing "ip" matcher, or null for domain entries.</summary>
    public string? XrayIp => Kind switch
    {
        DirectExceptionKind.Geoip => "geoip:" + Value,
        DirectExceptionKind.IpCidr => Value,
        _ => null,
    };

    /// <summary>mihomo/Clash rule line, always DIRECT.</summary>
    public string ClashRule => Kind switch
    {
        DirectExceptionKind.DomainSuffix => $"DOMAIN-SUFFIX,{Value},DIRECT",
        DirectExceptionKind.DomainFull => $"DOMAIN,{Value},DIRECT",
        DirectExceptionKind.DomainKeyword => $"DOMAIN-KEYWORD,{Value},DIRECT",
        DirectExceptionKind.Geosite => $"GEOSITE,{Value},DIRECT",
        DirectExceptionKind.Geoip => $"GEOIP,{Value},DIRECT",
        _ => Value.Contains(':')
            ? $"IP-CIDR6,{Value},DIRECT"
            : $"IP-CIDR,{Value},DIRECT",
    };
}

public sealed record DirectExceptionsParseResult(
    List<DirectExceptionEntry> Entries,
    List<string> Invalid)
{
    public bool IsValid => Invalid.Count == 0;
    public List<string> Texts => Entries.Select(t => t.Text).ToList();
}

public static class DirectExceptionsLogic
{
    private static readonly IdnMapping Idn = new();

    /// <summary>Parse the editor text (or any line/comma separated list).</summary>
    public static DirectExceptionsParseResult ParseText(string? text)
        => Parse((text ?? string.Empty).Split('\n'));

    /// <summary>Parse stored entries; invalid ones are dropped by callers
    /// that only need the effective list, reported by the editor.</summary>
    public static DirectExceptionsParseResult Parse(IEnumerable<string>? lines)
    {
        var entries = new List<DirectExceptionEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var invalid = new List<string>();
        foreach (var rawLine in lines ?? [])
        {
            var line = StripComment(rawLine ?? string.Empty).Trim();
            if (line.Length == 0)
            {
                continue;
            }
            foreach (var token in line.Split([',', ';', ' ', '\t'],
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (TryNormalize(token, out var entry) && entry != null)
                {
                    if (seen.Add(entry.Text))
                    {
                        entries.Add(entry);
                    }
                }
                else
                {
                    invalid.Add(token);
                }
            }
        }
        return new DirectExceptionsParseResult(entries, invalid);
    }

    /// <summary>The effective entries of a config (invalid stored values ignored).</summary>
    public static List<DirectExceptionEntry> EntriesOf(Config? config)
        => Parse(config?.DirectExceptionsItem?.Entries).Entries;

    private static string StripComment(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith('#') || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return string.Empty;
        }
        var hash = line.IndexOf(" #", StringComparison.Ordinal);
        return hash >= 0 ? line[..hash] : line;
    }

    public static bool TryNormalize(string? raw, out DirectExceptionEntry? entry)
    {
        entry = null;
        var token = (raw ?? string.Empty).Trim().Trim('"', '\'');
        if (token.Length == 0)
        {
            return false;
        }

        // A pasted URL reduces to its host; a bare host/path too.
        if (token.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(token, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
            {
                return false;
            }
            token = uri.Host;
        }
        else if (!token.Contains(':') || IsIpOrCidr(token))
        {
            // host/path or host:port typed by hand (but keep IPv6 colons)
            var slash = token.IndexOf('/');
            if (slash > 0 && !IsIpOrCidr(token))
            {
                token = token[..slash];
            }
        }

        var lower = token.ToLowerInvariant();
        foreach (var (prefix, kind) in new[]
                 {
                     ("domain:", DirectExceptionKind.DomainSuffix),
                     ("full:", DirectExceptionKind.DomainFull),
                     ("keyword:", DirectExceptionKind.DomainKeyword),
                     ("geosite:", DirectExceptionKind.Geosite),
                     ("geoip:", DirectExceptionKind.Geoip),
                 })
        {
            if (lower.StartsWith(prefix, StringComparison.Ordinal))
            {
                var value = token[prefix.Length..].Trim();
                return TryNormalizePrefixed(kind, value, out entry);
            }
        }

        if (TryNormalizeIp(token, out var cidr))
        {
            entry = new DirectExceptionEntry(DirectExceptionKind.IpCidr, cidr);
            return true;
        }
        // host:port without a scheme
        var colon = token.LastIndexOf(':');
        if (colon > 0 && token.Count(t => t == ':') == 1
            && int.TryParse(token[(colon + 1)..], out _))
        {
            token = token[..colon];
        }
        if (TryNormalizeDomain(token, out var domain))
        {
            entry = new DirectExceptionEntry(DirectExceptionKind.DomainSuffix, domain);
            return true;
        }
        return false;
    }

    private static bool TryNormalizePrefixed(DirectExceptionKind kind, string value,
        out DirectExceptionEntry? entry)
    {
        entry = null;
        switch (kind)
        {
            case DirectExceptionKind.Geosite:
            case DirectExceptionKind.Geoip:
                // Geo list names: letters, digits, '-' and '_' (e.g. category-ir, ir, private)
                if (value.Length == 0
                    || value.Any(t => !(char.IsAsciiLetterOrDigit(t) || t is '-' or '_')))
                {
                    return false;
                }
                entry = new DirectExceptionEntry(kind, value.ToLowerInvariant());
                return true;
            case DirectExceptionKind.DomainKeyword:
                if (value.Length == 0 || value.Any(char.IsWhiteSpace))
                {
                    return false;
                }
                entry = new DirectExceptionEntry(kind, value.ToLowerInvariant());
                return true;
            default:
                if (!TryNormalizeDomain(value, out var domain))
                {
                    return false;
                }
                entry = new DirectExceptionEntry(kind, domain);
                return true;
        }
    }

    private static bool IsIpOrCidr(string token)
    {
        var addr = token.Split('/')[0];
        return IPAddress.TryParse(addr, out _);
    }

    /// <summary>Plain IP or CIDR, normalized to canonical CIDR text
    /// (host bits masked off, plain IP becomes /32 or /128).</summary>
    public static bool TryNormalizeIp(string token, out string cidr)
    {
        cidr = string.Empty;
        var parts = token.Split('/');
        if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out var ip))
        {
            return false;
        }
        var bytes = ip.GetAddressBytes();
        var maxPrefix = bytes.Length * 8;
        var prefix = maxPrefix;
        if (parts.Length == 2
            && (!int.TryParse(parts[1], out prefix) || prefix < 0 || prefix > maxPrefix))
        {
            return false;
        }
        for (var i = 0; i < bytes.Length; i++)
        {
            var bits = prefix - i * 8;
            bytes[i] = bits >= 8 ? bytes[i]
                : bits <= 0 ? (byte)0
                : (byte)(bytes[i] & (0xFF << (8 - bits)));
        }
        cidr = $"{new IPAddress(bytes)}/{prefix}";
        return true;
    }

    public static bool TryNormalizeDomain(string raw, out string domain)
    {
        domain = string.Empty;
        var value = raw.Trim().TrimEnd('.');
        if (value.StartsWith("*.", StringComparison.Ordinal))
        {
            value = value[2..];
        }
        if (value.Length == 0 || value.Length > 253
            || value.Any(t => char.IsWhiteSpace(t) || t is '/' or ':' or ',' or ';' or '#' or '*'))
        {
            return false;
        }
        // An all-numeric dotted quad that is not a valid IP is a typo, not a domain.
        var labels = value.Split('.');
        if (labels.Length == 4 && labels.All(t => t.Length > 0 && t.All(char.IsAsciiDigit)))
        {
            return false;
        }
        try
        {
            value = Idn.GetAscii(value.ToLowerInvariant());
        }
        catch
        {
            return false;
        }
        labels = value.Split('.');
        if (labels.Any(t => t.Length is 0 or > 63
                            || t.StartsWith('-') || t.EndsWith('-')
                            || t.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-'))))
        {
            return false;
        }
        domain = value;
        return true;
    }
}
