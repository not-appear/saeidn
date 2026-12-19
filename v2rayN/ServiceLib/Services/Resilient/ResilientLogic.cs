namespace ServiceLib.Services.Resilient;

// SaeidN S9: resilient subscription update (item 4) + large-list pack
// (item 5), pure logic half. No I/O here except through injected
// delegates, so everything is unit-tested with synthetic data only.
//
// Item 4 rules enforced by this file:
//  - an empty / HTML / unparseable ("garbage") response is rejected and
//    the caller keeps the last-good profiles untouched;
//  - a response that would shrink a large group to under a tenth of its
//    size is treated as garbage too (a captive portal or a truncated
//    mirror must not wipe a 2,460-profile group down to a handful);
//  - fetching retries with backoff and walks the mirror URLs each round;
//  - update-all runs bounded-parallel with progress and cancellation.
//
// Item 5 rules:
//  - keep-top-N ranking (protected rows always survive);
//  - streaming delay-test progress accounting + adaptive batch delay so a
//    multi-thousand group does not spend minutes just waiting between
//    batches.

/// <summary>Why a subscription response was accepted or rejected.</summary>
public enum SubContentVerdict
{
    Ok,
    Empty,
    HtmlPage,
    NoProfiles,
    SuspiciousShrink,
}

public sealed record SubContentCheck(SubContentVerdict Verdict, int EstimatedProfiles)
{
    public bool IsOk => Verdict == SubContentVerdict.Ok;
}

public sealed record SubFetchResult(
    bool Success,
    string Content,
    string UrlUsed,
    int Attempts,
    string Error);

public static class SubscriptionUpdateLogic
{
    /// <summary>Fetch rounds per subscription (each round walks every candidate URL).</summary>
    public const int MaxAttempts = 3;

    /// <summary>Update-all parallelism: enough for 157 subs, gentle on the network and the DB.</summary>
    public const int UpdateAllConcurrency = 4;

    /// <summary>Groups at least this large get the suspicious-shrink guard.</summary>
    public const int ShrinkGuardMinExisting = 100;

    private static readonly string[] ProfileSchemes =
    [
        "vmess://", "vless://", "trojan://", "ss://", "ssr://",
        "hysteria2://", "hy2://", "hysteria2+realm://", "tuic://",
        "wireguard://", "anytls://", "naive://", "naive+https://",
        "naive+quic://", "socks://", "socks4://", "socks5://",
        "aether://", "v2rayn://",
    ];

    // ---------- Content validation (never wipe on garbage) ----------

    public static SubContentCheck ValidateContent(string? content, int existingProfiles)
    {
        if (content.IsNullOrEmpty() || content.Trim().Length == 0)
        {
            return new(SubContentVerdict.Empty, 0);
        }

        var estimated = EstimateProfileCount(content);
        if (estimated <= 0)
        {
            var trimmed = content.TrimStart();
            var isHtml = trimmed.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
                         || trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
                         || content.Contains("<html", StringComparison.OrdinalIgnoreCase);
            return new(isHtml ? SubContentVerdict.HtmlPage : SubContentVerdict.NoProfiles, 0);
        }

        if (existingProfiles >= ShrinkGuardMinExisting && estimated * 10 < existingProfiles)
        {
            return new(SubContentVerdict.SuspiciousShrink, estimated);
        }

        return new(SubContentVerdict.Ok, estimated);
    }

    /// <summary>
    /// Rough count of profiles a response carries, without importing it:
    /// share-link lines (also inside a base64 blob), custom JSON outbounds,
    /// Clash proxy entries, WireGuard interfaces, SIP008 servers.
    /// </summary>
    public static int EstimateProfileCount(string? content)
    {
        if (content.IsNullOrEmpty())
        {
            return 0;
        }

        var count = CountShareLinks(content);
        if (count > 0)
        {
            return count;
        }

        var trimmed = content.Trim();

        // WireGuard / Clash shapes first: their text can look base64-ish
        // to a lenient check and must not be decoded into garbage.
        if (trimmed.Contains("[Interface]", StringComparison.OrdinalIgnoreCase)
            && trimmed.Contains("[Peer]", StringComparison.OrdinalIgnoreCase))
        {
            return Math.Max(1, CountOccurrences(trimmed, "[Interface]"));
        }
        if (trimmed.Contains("proxies:", StringComparison.OrdinalIgnoreCase))
        {
            var clash = trimmed.Split('\n').Count(line =>
                line.TrimStart().StartsWith("- name:", StringComparison.OrdinalIgnoreCase)
                || line.TrimStart().StartsWith("- {name:", StringComparison.OrdinalIgnoreCase));
            return Math.Max(clash, 1);
        }

        if (Utils.IsBase64String(trimmed))
        {
            var decoded = Utils.Base64Decode(trimmed);
            count = CountShareLinks(decoded);
            if (count > 0)
            {
                return count;
            }
            trimmed = decoded.Trim();
        }

        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            // Custom core JSON / SIP008: count outbound-ish entries, at
            // least one when the document has the expected shape at all.
            var entries = CountOccurrences(trimmed, "\"protocol\"")
                          + CountOccurrences(trimmed, "\"server\"")
                          + CountOccurrences(trimmed, "\"outbounds\"");
            if (entries > 0)
            {
                return Math.Max(1, CountOccurrences(trimmed, "\"protocol\""));
            }
            return 0;
        }

        return 0;
    }

    private static int CountShareLinks(string content)
    {
        var count = 0;
        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }
            foreach (var scheme in ProfileSchemes)
            {
                if (line.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
                {
                    count++;
                    break;
                }
            }
        }
        return count;
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    // ---------- Mirror / fallback URLs ----------

    /// <summary>
    /// Candidate URLs in try order: the primary first, then the mirrors
    /// (comma / semicolon / newline separated). Only http(s), de-duplicated.
    /// </summary>
    public static List<string> CandidateUrls(string? primaryUrl, string? mirrorUrls)
    {
        var result = new List<string>();
        void Add(string? url)
        {
            var trimmed = url?.Trim();
            if (trimmed.IsNullOrEmpty())
            {
                return;
            }
            if (!trimmed.StartsWith(Global.HttpsProtocol, StringComparison.OrdinalIgnoreCase)
                && !trimmed.StartsWith(Global.HttpProtocol, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (!result.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(trimmed);
            }
        }

        Add(primaryUrl);
        if (mirrorUrls.IsNotEmpty())
        {
            foreach (var part in mirrorUrls.Split([',', ';', '\n', '\r'],
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                Add(part);
            }
        }
        return result;
    }

    // ---------- Retry with backoff ----------

    /// <summary>Wait before retry round <paramref name="attempt"/> (1-based failed round).</summary>
    public static TimeSpan BackoffForAttempt(int attempt)
    {
        // 2s, 5s, then capped: a flaky mirror recovers, a dead one does
        // not stall update-all for minutes.
        return attempt switch
        {
            <= 1 => TimeSpan.FromSeconds(2),
            2 => TimeSpan.FromSeconds(5),
            _ => TimeSpan.FromSeconds(10),
        };
    }

    /// <summary>
    /// Fetch subscription content walking candidate URLs, retrying with
    /// backoff. A response only counts when it passes
    /// <see cref="ValidateContent"/>; garbage from one mirror falls
    /// through to the next URL / round instead of replacing last-good.
    /// </summary>
    public static async Task<SubFetchResult> FetchWithRetryAsync(
        IReadOnlyList<string> candidateUrls,
        int existingProfiles,
        Func<string, int, CancellationToken, Task<string?>> fetch,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        CancellationToken ct = default)
    {
        delay ??= Task.Delay;
        var attempts = 0;
        var lastError = "no candidate url";

        for (var round = 1; round <= MaxAttempts; round++)
        {
            foreach (var url in candidateUrls)
            {
                ct.ThrowIfCancellationRequested();
                attempts++;
                string? content;
                try
                {
                    content = await fetch(url, round, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    continue;
                }

                var check = ValidateContent(content, existingProfiles);
                if (check.IsOk)
                {
                    return new(true, content!, url, attempts, string.Empty);
                }
                lastError = check.Verdict.ToString();
            }

            if (round < MaxAttempts)
            {
                await delay(BackoffForAttempt(round), ct);
            }
        }

        return new(false, string.Empty, string.Empty, attempts, lastError);
    }

    // ---------- Last-good cache ----------

    /// <summary>SHA-256 of the raw content plus the import settings that shape the result.</summary>
    public static string ContentHash(string content, string? filter, string? convertTarget)
    {
        var bytes = Encoding.UTF8.GetBytes($"{content}\n--filter:{filter}\n--convert:{convertTarget}");
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    /// <summary>True when re-importing would produce exactly what is already stored.</summary>
    public static bool IsUnchanged(string? lastHash, string newHash, int existingProfiles)
        => existingProfiles > 0
           && lastHash.IsNotEmpty()
           && string.Equals(lastHash, newHash, StringComparison.OrdinalIgnoreCase);

    // ---------- Bounded-parallel update-all ----------

    /// <summary>
    /// Run <paramref name="worker"/> over every item with bounded
    /// parallelism, reporting (completed, total) after each item and
    /// honouring cancellation. Results keep input order.
    /// </summary>
    public static async Task<List<TResult>> RunBoundedAsync<TItem, TResult>(
        IReadOnlyList<TItem> items,
        int maxConcurrency,
        Func<TItem, CancellationToken, Task<TResult>> worker,
        Action<int, int>? progress = null,
        CancellationToken ct = default)
    {
        var results = new TResult[items.Count];
        var completed = 0;
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(maxConcurrency, 1, 16),
            CancellationToken = ct,
        };
        await Parallel.ForEachAsync(Enumerable.Range(0, items.Count), options, async (index, token) =>
        {
            results[index] = await worker(items[index], token);
            var done = Interlocked.Increment(ref completed);
            progress?.Invoke(done, items.Count);
        });
        return results.ToList();
    }
}

// ---------- Item 5: large-list pack ----------

/// <summary>One profile considered by keep-top-N.</summary>
public sealed record KeepTopCandidate(
    string IndexId,
    int DelayMs,
    double HealthScore,
    bool Protected);

public sealed record KeepTopResult(List<string> KeepIds, List<string> RemoveIds);

public static class LargeListLogic
{
    /// <summary>
    /// Keep the best <paramref name="keepCount"/> profiles of a group.
    /// Protected rows (active / selected) always survive on top of the
    /// quota. Ranking: working profiles by delay ascending (health score
    /// breaks ties), then untested, then failed.
    /// </summary>
    public static KeepTopResult KeepTop(IReadOnlyList<KeepTopCandidate> candidates, int keepCount)
    {
        var allIds = candidates.Select(t => t.IndexId).ToList();
        if (keepCount <= 0 || candidates.Count <= keepCount)
        {
            return new(allIds, []);
        }

        var ranked = candidates
            .Where(t => !t.Protected)
            .OrderBy(t => t.DelayMs > 0 ? 0 : t.DelayMs == 0 ? 1 : 2)
            .ThenBy(t => t.DelayMs > 0 ? t.DelayMs : int.MaxValue)
            .ThenByDescending(t => t.HealthScore)
            .ToList();

        var keep = new HashSet<string>(candidates.Where(t => t.Protected).Select(t => t.IndexId));
        foreach (var candidate in ranked.Take(keepCount))
        {
            keep.Add(candidate.IndexId);
        }

        return new(
            allIds.Where(keep.Contains).ToList(),
            allIds.Where(id => !keep.Contains(id)).ToList());
    }

    /// <summary>
    /// Pause between delay-test batches. The configured pause exists so a
    /// fresh core batch can settle; on a multi-thousand group the default
    /// 1s per 16 rows would add minutes of pure waiting, so large runs
    /// shrink it (TCP ping needs no core at all: no pause).
    /// </summary>
    public static TimeSpan BatchDelay(int totalProfiles, TimeSpan configured, bool needsCore)
    {
        if (!needsCore || configured <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }
        if (totalProfiles > 1000)
        {
            return TimeSpan.FromMilliseconds(Math.Min(configured.TotalMilliseconds, 100));
        }
        if (totalProfiles > 200)
        {
            return TimeSpan.FromMilliseconds(Math.Min(configured.TotalMilliseconds, 250));
        }
        return configured;
    }
}

/// <summary>
/// Streaming delay-test progress: counts each finished profile once and
/// decides when a progress line is worth showing (every 25 rows, at the
/// end, or when a second passed since the last line).
/// </summary>
public sealed class StreamingProgress(int total)
{
    private readonly HashSet<string> _seen = [];
    private readonly Lock _lock = new();
    private DateTime _lastReportUtc = DateTime.MinValue;
    private int _lastReportedCount;

    public int Total { get; } = total;

    public int Completed
    {
        get
        {
            lock (_lock)
            {
                return _seen.Count;
            }
        }
    }

    /// <summary>Record one finished profile; true when progress should be shown now.</summary>
    public bool Record(string indexId, DateTime nowUtc)
    {
        lock (_lock)
        {
            if (indexId.IsNullOrEmpty() || !_seen.Add(indexId))
            {
                return false;
            }
            var completed = _seen.Count;
            var due = completed >= Total
                      || completed - _lastReportedCount >= 25
                      || nowUtc - _lastReportUtc >= TimeSpan.FromSeconds(1);
            if (due)
            {
                _lastReportedCount = completed;
                _lastReportUtc = nowUtc;
            }
            return due;
        }
    }
}
