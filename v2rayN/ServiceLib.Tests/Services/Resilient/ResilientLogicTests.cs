namespace ServiceLib.Tests.Services.Resilient;

// SaeidN S9: resilient subscription update + large-list pack,
// synthetic data only.
public class ResilientLogicTests
{
    private static string Links(int count)
        => string.Join("\n", Enumerable.Range(0, count)
            .Select(i => $"vless://00000000-0000-0000-0000-{i:D12}@example.invalid:443#s{i}"));

    // ---------- Item 4: never wipe on failed/empty/garbage ----------

    [Test]
    public async Task Validate_EmptyAndWhitespace_Rejected()
    {
        await SubscriptionUpdateLogic.ValidateContent("", 2460).Verdict
            .Should().BeEqualTo(SubContentVerdict.Empty);
        await SubscriptionUpdateLogic.ValidateContent("  \n ", 2460).Verdict
            .Should().BeEqualTo(SubContentVerdict.Empty);
        await SubscriptionUpdateLogic.ValidateContent(null, 0).IsOk.Should().BeFalse();
    }

    [Test]
    public async Task Validate_HtmlCaptivePortal_Rejected()
    {
        var html = "<!DOCTYPE html><html><head><title>Login</title></head><body>sign in</body></html>";
        await SubscriptionUpdateLogic.ValidateContent(html, 2460).Verdict
            .Should().BeEqualTo(SubContentVerdict.HtmlPage);
    }

    [Test]
    public async Task Validate_Garbage_Rejected()
    {
        await SubscriptionUpdateLogic.ValidateContent("{\"error\":\"rate limited\"}", 100).Verdict
            .Should().BeEqualTo(SubContentVerdict.NoProfiles);
        await SubscriptionUpdateLogic.ValidateContent("hello world\nnot a subscription", 100).Verdict
            .Should().BeEqualTo(SubContentVerdict.NoProfiles);
    }

    [Test]
    public async Task Validate_GoodLinks_AcceptedPlainAndBase64()
    {
        var plain = Links(300);
        var check = SubscriptionUpdateLogic.ValidateContent(plain, 2460);
        await check.IsOk.Should().BeTrue();
        await check.EstimatedProfiles.Should().BeEqualTo(300);

        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
        await SubscriptionUpdateLogic.ValidateContent(encoded, 2460).IsOk.Should().BeTrue();
        await SubscriptionUpdateLogic.EstimateProfileCount(encoded).Should().BeEqualTo(300);
    }

    [Test]
    public async Task Validate_SuspiciousShrink_RejectedForLargeGroupOnly()
    {
        // 2,460 -> 12 is a truncated/garbage mirror, not a real update.
        await SubscriptionUpdateLogic.ValidateContent(Links(12), 2460).Verdict
            .Should().BeEqualTo(SubContentVerdict.SuspiciousShrink);
        // The same response is fine for a small group.
        await SubscriptionUpdateLogic.ValidateContent(Links(12), 20).IsOk.Should().BeTrue();
        // And a plausible shrink of a large group still passes.
        await SubscriptionUpdateLogic.ValidateContent(Links(1500), 2460).IsOk.Should().BeTrue();
    }

    [Test]
    public async Task Estimate_CustomJsonAndClashAndWireguard()
    {
        var json = "{\"outbounds\":[{\"protocol\":\"vless\",\"tag\":\"a\"},{\"protocol\":\"trojan\",\"tag\":\"b\"}]}";
        await SubscriptionUpdateLogic.EstimateProfileCount(json).Should().BeEqualTo(2);
        var clash = "proxies:\n  - name: a\n    type: ss\n  - name: b\n    type: vmess\n";
        await SubscriptionUpdateLogic.EstimateProfileCount(clash).Should().BeEqualTo(2);
        var wg = "[Interface]\nPrivateKey = x\n[Peer]\nPublicKey = y\n";
        await SubscriptionUpdateLogic.EstimateProfileCount(wg).Should().BeEqualTo(1);
    }

    // ---------- Item 4: mirrors, retry, backoff ----------

    [Test]
    public async Task CandidateUrls_PrimaryFirstMirrorsDedupedHttpOnly()
    {
        var urls = SubscriptionUpdateLogic.CandidateUrls(
            "https://a.example/sub",
            "https://b.example/sub, https://a.example/sub\nftp://nope.example/x;https://c.example/sub");
        await urls.Count.Should().BeEqualTo(3);
        await urls[0].Should().BeEqualTo("https://a.example/sub");
        await urls[1].Should().BeEqualTo("https://b.example/sub");
        await urls[2].Should().BeEqualTo("https://c.example/sub");
    }

    [Test]
    public async Task Backoff_GrowsAndCaps()
    {
        await SubscriptionUpdateLogic.BackoffForAttempt(1).Should().BeEqualTo(TimeSpan.FromSeconds(2));
        await SubscriptionUpdateLogic.BackoffForAttempt(2).Should().BeEqualTo(TimeSpan.FromSeconds(5));
        await SubscriptionUpdateLogic.BackoffForAttempt(9).Should().BeEqualTo(TimeSpan.FromSeconds(10));
    }

    [Test]
    public async Task Fetch_RetriesWithBackoffThenSucceeds()
    {
        var calls = 0;
        var delays = new List<TimeSpan>();
        var result = await SubscriptionUpdateLogic.FetchWithRetryAsync(
            ["https://a.example/sub"],
            0,
            (_, _, _) =>
            {
                calls++;
                return Task.FromResult<string?>(calls < 3 ? "" : Links(5));
            },
            (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            });
        await result.Success.Should().BeTrue();
        await result.Attempts.Should().BeEqualTo(3);
        await delays.Count.Should().BeEqualTo(2);
        await delays[0].Should().BeEqualTo(TimeSpan.FromSeconds(2));
        await delays[1].Should().BeEqualTo(TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task Fetch_GarbageFromPrimary_FallsThroughToMirror()
    {
        var result = await SubscriptionUpdateLogic.FetchWithRetryAsync(
            ["https://a.example/sub", "https://mirror.example/sub"],
            2460,
            (url, _, _) => Task.FromResult<string?>(
                url.Contains("mirror") ? Links(2000) : "<html>captive portal</html>"),
            (_, _) => Task.CompletedTask);
        await result.Success.Should().BeTrue();
        await result.UrlUsed.Should().BeEqualTo("https://mirror.example/sub");
        await result.Attempts.Should().BeEqualTo(2);
    }

    [Test]
    public async Task Fetch_AllFail_ReportsFailureAndKeepsNothing()
    {
        var result = await SubscriptionUpdateLogic.FetchWithRetryAsync(
            ["https://a.example/sub", "https://b.example/sub"],
            2460,
            (_, _, _) => throw new HttpRequestException("boom"),
            (_, _) => Task.CompletedTask);
        await result.Success.Should().BeFalse();
        await result.Content.Should().BeEqualTo(string.Empty);
        await result.Attempts.Should().BeEqualTo(2 * SubscriptionUpdateLogic.MaxAttempts);
        await result.Error.Should().BeEqualTo("boom");
    }

    [Test]
    public async Task Fetch_Cancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var threw = false;
        try
        {
            await SubscriptionUpdateLogic.FetchWithRetryAsync(
                ["https://a.example/sub"], 0,
                (_, _, _) => Task.FromResult<string?>(Links(3)),
                (_, _) => Task.CompletedTask, cts.Token);
        }
        catch (OperationCanceledException)
        {
            threw = true;
        }
        await threw.Should().BeTrue();
    }

    // ---------- Item 4: last-good hash + bounded update-all ----------

    [Test]
    public async Task ContentHash_StableAndSettingsSensitive()
    {
        var hash = SubscriptionUpdateLogic.ContentHash(Links(3), null, null);
        await hash.Should().BeEqualTo(SubscriptionUpdateLogic.ContentHash(Links(3), null, null));
        await (hash != SubscriptionUpdateLogic.ContentHash(Links(3), "filter", null)).Should().BeTrue();
        await SubscriptionUpdateLogic.IsUnchanged(hash, hash, 100).Should().BeTrue();
        // No stored profiles -> never skip, even with a matching hash.
        await SubscriptionUpdateLogic.IsUnchanged(hash, hash, 0).Should().BeFalse();
        await SubscriptionUpdateLogic.IsUnchanged(null, hash, 100).Should().BeFalse();
    }

    [Test]
    public async Task RunBounded_RespectsConcurrencyProgressAndOrder()
    {
        var running = 0;
        var peak = 0;
        var progress = new List<(int Done, int Total)>();
        var items = Enumerable.Range(0, 157).ToList();
        var results = await SubscriptionUpdateLogic.RunBoundedAsync(
            items,
            SubscriptionUpdateLogic.UpdateAllConcurrency,
            async (item, _) =>
            {
                var now = Interlocked.Increment(ref running);
                int seen;
                do
                {
                    seen = Volatile.Read(ref peak);
                } while (now > seen && Interlocked.CompareExchange(ref peak, now, seen) != seen);
                await Task.Delay(2);
                Interlocked.Decrement(ref running);
                return item * 2;
            },
            (done, total) =>
            {
                lock (progress)
                {
                    progress.Add((done, total));
                }
            });
        await (peak <= SubscriptionUpdateLogic.UpdateAllConcurrency).Should().BeTrue();
        await results.Count.Should().BeEqualTo(157);
        await results[156].Should().BeEqualTo(312);
        await progress.Count.Should().BeEqualTo(157);
        await progress[^1].Should().BeEqualTo((157, 157));
    }

    [Test]
    public async Task RunBounded_CancellationStopsWork()
    {
        using var cts = new CancellationTokenSource();
        var started = 0;
        var threw = false;
        try
        {
            await SubscriptionUpdateLogic.RunBoundedAsync(
                Enumerable.Range(0, 100).ToList(),
                2,
                async (_, token) =>
                {
                    if (Interlocked.Increment(ref started) == 3)
                    {
                        cts.Cancel();
                    }
                    await Task.Delay(50, token);
                    return true;
                },
                ct: cts.Token);
        }
        catch (OperationCanceledException)
        {
            threw = true;
        }
        await threw.Should().BeTrue();
        await (started < 100).Should().BeTrue();
    }

    // ---------- Item 5: keep-top-N ----------

    private static KeepTopCandidate Candidate(string id, int delay, double health = 0, bool prot = false)
        => new(id, delay, health, prot);

    [Test]
    public async Task KeepTop_KeepsBestByDelayProtectedAlwaysSurvive()
    {
        var candidates = new List<KeepTopCandidate>
        {
            Candidate("slow", 900),
            Candidate("fast", 80),
            Candidate("mid", 200),
            Candidate("dead", -1),
            Candidate("untested", 0),
            Candidate("active", -1, prot: true),
            Candidate("selected", 5000, prot: true),
        };
        var result = LargeListLogic.KeepTop(candidates, 2);
        // Best 2 unprotected (fast, mid) + both protected, in input order.
        await result.KeepIds.Should().BeEquivalentTo(["fast", "mid", "active", "selected"]);
        await result.RemoveIds.Should().BeEquivalentTo(["slow", "dead", "untested"]);
    }

    [Test]
    public async Task KeepTop_HealthBreaksDelayTies()
    {
        var candidates = new List<KeepTopCandidate>
        {
            Candidate("a", 100, health: -50),
            Candidate("b", 100, health: 80),
            Candidate("c", 100, health: 10),
        };
        var result = LargeListLogic.KeepTop(candidates, 2);
        await result.KeepIds.Should().BeEquivalentTo(["b", "c"]);
        await result.RemoveIds.Should().BeEquivalentTo(["a"]);
    }

    [Test]
    public async Task KeepTop_NothingToPrune()
    {
        var candidates = new List<KeepTopCandidate> { Candidate("a", 10), Candidate("b", -1) };
        await LargeListLogic.KeepTop(candidates, 100).RemoveIds.Count.Should().BeEqualTo(0);
        await LargeListLogic.KeepTop(candidates, 0).RemoveIds.Count.Should().BeEqualTo(0);
        await LargeListLogic.KeepTop([], 100).KeepIds.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task KeepTop_LargeGroupShape()
    {
        var candidates = Enumerable.Range(0, 2460)
            .Select(i => Candidate("p" + i, i % 7 == 0 ? -1 : 50 + i % 900))
            .ToList();
        var result = LargeListLogic.KeepTop(candidates, 100);
        await result.KeepIds.Count.Should().BeEqualTo(100);
        await result.RemoveIds.Count.Should().BeEqualTo(2360);
        // No failed profile is kept while working ones exist.
        var keptDelays = candidates.Where(c => result.KeepIds.Contains(c.IndexId)).Select(c => c.DelayMs);
        await keptDelays.All(d => d > 0).Should().BeTrue();
    }

    // ---------- Item 5: streaming delay test ----------

    [Test]
    public async Task StreamingProgress_CountsOnceAndThrottles()
    {
        var progress = new StreamingProgress(2460);
        var now = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        var reports = 0;
        for (var i = 0; i < 2460; i++)
        {
            if (progress.Record("p" + i, now))
            {
                reports++;
            }
        }
        await progress.Completed.Should().BeEqualTo(2460);
        // Every 25 rows at the same instant: ~99 lines, not 2,460.
        await (reports is >= 90 and <= 110).Should().BeTrue();
        // Duplicates never double-count.
        await progress.Record("p0", now).Should().BeFalse();
        await progress.Completed.Should().BeEqualTo(2460);
    }

    [Test]
    public async Task StreamingProgress_TimeBasedReport()
    {
        var progress = new StreamingProgress(100);
        var now = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        await progress.Record("a", now).Should().BeTrue();
        await progress.Record("b", now.AddMilliseconds(100)).Should().BeFalse();
        await progress.Record("c", now.AddSeconds(2)).Should().BeTrue();
    }

    [Test]
    public async Task BatchDelay_LargeGroupsDoNotWaitMinutes()
    {
        var configured = TimeSpan.FromSeconds(1);
        // TCP ping needs no core: no pause at any size.
        await LargeListLogic.BatchDelay(2460, configured, needsCore: false)
            .Should().BeEqualTo(TimeSpan.Zero);
        // Real ping on 2,460 rows: 100ms between batches, not 1s.
        await LargeListLogic.BatchDelay(2460, configured, needsCore: true)
            .Should().BeEqualTo(TimeSpan.FromMilliseconds(100));
        await LargeListLogic.BatchDelay(500, configured, needsCore: true)
            .Should().BeEqualTo(TimeSpan.FromMilliseconds(250));
        // Small groups keep the configured pause.
        await LargeListLogic.BatchDelay(50, configured, needsCore: true)
            .Should().BeEqualTo(configured);
    }
}
