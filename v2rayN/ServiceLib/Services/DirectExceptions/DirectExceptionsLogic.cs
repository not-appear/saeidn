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
//   192.168.14.*           wildcard IP (trailing octets) -> 192.168.14.0/24
//   192.168.*.*            -> 192.168.0.0/16 (10.*.*.* -> 10.0.0.0/8)
//   192.168.14.1-192.168.14.254   IP range -> minimal CIDR set
//   192.168.14.1-254       same, short end form
//   *.example.com          subdomains of example.com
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
            // A range typed with spaces ("192.168.14.1 - 192.168.14.254")
            // must survive the token split below as one token.
            line = System.Text.RegularExpressions.Regex.Replace(line,
                @"(?<=\d)\s*[-\u2013\u2014]\s*(?=\d)", "-");
            foreach (var token in line.Split([',', ';', ' ', '\t'],
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (TryNormalizeMany(token, out var normalized))
                {
                    foreach (var entry in normalized)
                    {
                        if (seen.Add(entry.Text))
                        {
                            entries.Add(entry);
                        }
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

    /// <summary>The effective entries of a config (invalid stored values
    /// ignored). Empty while the Own List toggle is off (S23): the list is
    /// kept, it just stops being injected anywhere.</summary>
    public static List<DirectExceptionEntry> EntriesOf(Config? config)
        => config?.DirectExceptionsItem is { Enabled: true } item
            ? Parse(item.Entries).Entries
            : [];

    /// <summary>How many entries the list holds, on or off — for the
    /// "Own List (n)" button label.</summary>
    public static int StoredCountOf(Config? config)
        => Parse(config?.DirectExceptionsItem?.Entries).Entries.Count;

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

    /// <summary>Normalize one token to one or more entries: a wildcard IP
    /// becomes one CIDR, an IP range becomes its minimal CIDR set,
    /// everything else is the single entry of <see cref="TryNormalize"/>.</summary>
    public static bool TryNormalizeMany(string? raw, out List<DirectExceptionEntry> entries)
    {
        entries = [];
        var token = (raw ?? string.Empty).Trim().Trim('"', '\'');
        if (token.Length == 0)
        {
            return false;
        }
        if (TryNormalizeWildcardIp(token, out var wildcard))
        {
            entries.Add(new DirectExceptionEntry(DirectExceptionKind.IpCidr, wildcard));
            return true;
        }
        if (TryNormalizeIpRange(token, out var cidrs))
        {
            entries.AddRange(cidrs.Select(t =>
                new DirectExceptionEntry(DirectExceptionKind.IpCidr, t)));
            return entries.Count > 0;
        }
        if (token.Length > 0 && char.IsAsciiDigit(token[0])
            && token.Contains('-')
            && token.All(t => char.IsAsciiDigit(t) || t is '.' or '-'))
        {
            // Looked like an IP range but was not a valid one (e.g.
            // reversed); never fall through to domain parsing.
            return false;
        }
        var unprefixed = token;
        var prefixColon = token.IndexOf(':');
        if (prefixColon > 0 && token[..prefixColon].All(char.IsAsciiLetter))
        {
            unprefixed = token[(prefixColon + 1)..];
        }
        if (unprefixed.Contains('*')
            && !unprefixed.StartsWith("*.", StringComparison.Ordinal))
        {
            // A '*' anywhere else (192.*.14.*, 192.168.14.1*) is not a
            // supported pattern; report it instead of guessing.
            return false;
        }
        if (TryNormalize(token, out var entry) && entry != null)
        {
            entries.Add(entry);
            return true;
        }
        return false;
    }

    /// <summary>Wildcard IPv4 with trailing '*' octets: 192.168.14.* ->
    /// 192.168.14.0/24, 192.168.*.* -> /16, 10.*.*.* -> /8. Missing
    /// trailing octets count as wildcards too (192.168.* -> /16).</summary>
    public static bool TryNormalizeWildcardIp(string token, out string cidr)
    {
        cidr = string.Empty;
        if (!token.Contains('*'))
        {
            return false;
        }
        var labels = token.Split('.');
        if (labels.Length is < 1 or > 4)
        {
            return false;
        }
        var bytes = new byte[4];
        var fixedOctets = 0;
        var seenWildcard = false;
        for (var i = 0; i < labels.Length; i++)
        {
            if (labels[i] == "*")
            {
                seenWildcard = true;
                continue;
            }
            if (seenWildcard
                || !int.TryParse(labels[i], out var octet)
                || octet is < 0 or > 255
                || labels[i].Any(t => !char.IsAsciiDigit(t)))
            {
                return false;
            }
            bytes[i] = (byte)octet;
            fixedOctets++;
        }
        if (!seenWildcard)
        {
            return false;
        }
        cidr = $"{new IPAddress(bytes)}/{fixedOctets * 8}";
        return true;
    }

    /// <summary>IP range "192.168.14.1-192.168.14.254" (short end
    /// "192.168.14.1-254" too; IPv6 ranges likewise) decomposed into the
    /// minimal set of CIDRs covering exactly that range.</summary>
    public static bool TryNormalizeIpRange(string token, out List<string> cidrs)
    {
        cidrs = [];
        var dash = token.IndexOf('-');
        if (dash <= 0 || dash != token.LastIndexOf('-'))
        {
            return false;
        }
        var startText = token[..dash].Trim();
        var endText = token[(dash + 1)..].Trim();
        if (!IPAddress.TryParse(startText, out var startIp))
        {
            return false;
        }
        var startBytes = startIp.GetAddressBytes();
        byte[] endBytes;
        // Short end first: IPAddress.TryParse("255") succeeds as 0.0.0.255.
        if (startBytes.Length == 4 && !endText.Contains('.') && !endText.Contains(':')
            && int.TryParse(endText, out var shortOctet)
            && shortOctet is >= 0 and <= 255
            && endText.All(char.IsAsciiDigit))
        {
            endBytes = (byte[])startBytes.Clone();
            endBytes[3] = (byte)shortOctet;
        }
        else if (IPAddress.TryParse(endText, out var endIp)
            && endIp.GetAddressBytes().Length == startBytes.Length)
        {
            endBytes = endIp.GetAddressBytes();
        }
        else
        {
            return false;
        }
        var start = BytesToBigInteger(startBytes);
        var end = BytesToBigInteger(endBytes);
        if (end < start)
        {
            return false;
        }
        var totalBits = startBytes.Length * 8;
        var current = start;
        while (current <= end)
        {
            // Largest block aligned at current that still fits in the range.
            var maxSize = current == 0
                ? totalBits
                : TrailingZeroBits(current, totalBits);
            while (maxSize > 0
                   && current + (System.Numerics.BigInteger.One << maxSize) - 1 > end)
            {
                maxSize--;
            }
            var prefix = totalBits - maxSize;
            cidrs.Add($"{new IPAddress(BigIntegerToBytes(current, startBytes.Length))}/{prefix}");
            current += System.Numerics.BigInteger.One << maxSize;
        }
        return cidrs.Count > 0;
    }

    private static System.Numerics.BigInteger BytesToBigInteger(byte[] bytes)
    {
        var value = System.Numerics.BigInteger.Zero;
        foreach (var b in bytes)
        {
            value = (value << 8) | b;
        }
        return value;
    }

    private static byte[] BigIntegerToBytes(System.Numerics.BigInteger value, int length)
    {
        var bytes = new byte[length];
        for (var i = length - 1; i >= 0; i--)
        {
            bytes[i] = (byte)(value & 0xFF);
            value >>= 8;
        }
        return bytes;
    }

    private static int TrailingZeroBits(System.Numerics.BigInteger value, int cap)
    {
        var count = 0;
        while (count < cap && (value & 1) == 0)
        {
            value >>= 1;
            count++;
        }
        return count;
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
