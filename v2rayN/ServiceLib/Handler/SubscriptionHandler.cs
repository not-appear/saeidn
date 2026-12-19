namespace ServiceLib.Handler;

// SaeidN S9 (item 4): resilient subscription update.
//  - A failed / empty / garbage response never wipes profiles: content is
//    validated before import (SubscriptionUpdateLogic.ValidateContent)
//    and AddBatchServers only replaces the old set after a successful
//    parse, so last-good profiles survive every failure path here.
//  - Fetching retries with backoff, walks mirror URLs, and alternates
//    the preferred route (proxy <-> direct) between rounds; each attempt
//    already falls back to the other route on network errors.
//  - Update-all downloads bounded-parallel (4 at a time for 157 subs),
//    applies imports one at a time (SQLite), reports progress, and is
//    cancellable; unfinished subs keep their existing profiles.
//  - Last-good time/hash/count and the failure reason are stored on the
//    SubItem; an unchanged response skips the re-import entirely.
public class SubscriptionHandler(
    Config config,
    bool blProxy,
    Func<bool, string, Task> updateFunc)
{
    private readonly Config _config = config;
    private readonly bool _blProxy = blProxy;
    private readonly SemaphoreSlim _applyLock = new(1, 1);
    private readonly SemaphoreSlim _messageLock = new(1, 1);
    private int _successCount;
    private int _failedCount;

    public async Task<bool> UpdateProcess(string subId, CancellationToken ct = default)
    {
        return await UpdateProcess(subId.IsNullOrEmpty() ? [] : [subId], ct);
    }

    public async Task<bool> UpdateProcess(List<string> subIds, CancellationToken ct = default)
    {
        await Report(false, ResUI.MsgUpdateSubscriptionStart);
        var subItem = await ConfigDbQuery.SubscriptionSubItems();
        subIds = subIds?.Where(id => id.IsNotEmpty()).Distinct().ToList() ?? [];
        if (subIds is { Count: > 0 })
        {
            subItem = subItem?.Where(t => subIds.Contains(t.Id)).ToList();
        }

        if (subItem is not { Count: > 0 })
        {
            await Report(false, ResUI.MsgNoValidSubscription);
            return false;
        }

        var todo = new List<SubItem>();
        foreach (var item in subItem)
        {
            if (!IsValidSubscription(item))
            {
                continue;
            }
            if (!item.Enabled)
            {
                await Report(false, $"{item.Remarks}->{ResUI.MsgSkipSubscriptionUpdate}");
                continue;
            }
            todo.Add(item);
        }
        if (todo.Count == 0)
        {
            await Report(false, ResUI.MsgNoValidSubscription);
            return false;
        }

        await ConfigTextHandler.ResetDefaultServer();
        _successCount = 0;
        _failedCount = 0;
        var cancelled = false;
        try
        {
            await SubscriptionUpdateLogic.RunBoundedAsync(
                todo,
                SubscriptionUpdateLogic.UpdateAllConcurrency,
                async (item, token) =>
                {
                    var ok = await UpdateOne(item, token);
                    if (ok)
                    {
                        Interlocked.Increment(ref _successCount);
                    }
                    else
                    {
                        Interlocked.Increment(ref _failedCount);
                    }
                    return ok;
                },
                (done, total) => _ = Report(false, string.Format(
                    ResUI.MsgSubUpdateProgress, done, total,
                    Volatile.Read(ref _successCount), Volatile.Read(ref _failedCount))),
                ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            cancelled = true;
            await Report(false, ResUI.MsgSubUpdateCancelled);
        }

        var success = _successCount > 0;
        await Report(success, ResUI.MsgUpdateSubscriptionEnd);
        Logging.SaveLog(
            $"UpdateSubscription done total={todo.Count} ok={_successCount} failed={_failedCount} cancelled={cancelled}");
        return success;
    }

    private async Task<bool> UpdateOne(SubItem item, CancellationToken ct)
    {
        var prefix = $"{item.Remarks}->";
        try
        {
            await Report(false, $"{prefix}{ResUI.MsgStartGettingSubscriptions}");

            var existing = await ExistingProfileCount(item.Id);
            var candidates = SubscriptionUpdateLogic
                .CandidateUrls(item.Url, item.MirrorUrl)
                .Select(url => ConvertUrl(item, Utils.GetPunycode(url.TrimEx())))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var fetched = await SubscriptionUpdateLogic.FetchWithRetryAsync(
                candidates,
                existing,
                (url, round, token) => DownloadOnce(item, url, round, token),
                ct: ct);
            if (!fetched.Success)
            {
                await Fail(item, prefix, existing, fetched.Error);
                return false;
            }

            var content = fetched.Content;
            if (item.ConvertTarget.IsNullOrEmpty() && item.MoreUrl.TrimEx().IsNotEmpty())
            {
                content = await AppendAdditional(item, prefix, content, ct);
            }

            // Last-good cache: identical content + import settings means
            // the stored profiles are already exactly this set.
            var hash = SubscriptionUpdateLogic.ContentHash(content, item.Filter, item.ConvertTarget);
            if (SubscriptionUpdateLogic.IsUnchanged(item.LastContentHash, hash, existing))
            {
                await ConfigDbHandler.SetSubUpdateHealth(item.Id, true, hash, existing, null);
                await Report(false, $"{prefix}{string.Format(ResUI.MsgSubUpdateUnchanged, existing)}");
                return true;
            }

            await Report(false, $"{prefix}{ResUI.MsgGetSubscriptionSuccessfully}");
            await Report(false, $"{prefix}{ResUI.MsgStartParsingSubscription}");

            // Imports write the DB and replace the old set: one at a time,
            // and never start one after cancellation (last-good stays).
            int ret;
            await _applyLock.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                ret = await ConfigDbHandler.AddBatchServers(content, item.Id, true);
            }
            finally
            {
                _applyLock.Release();
            }

            if (ret <= 0)
            {
                Logging.SaveLog($"FailedImportSubscription {item.Remarks}");
                await Fail(item, prefix, existing, "parse failed");
                return false;
            }

            await ConfigDbHandler.SetSubUpdateHealth(item.Id, true, hash, ret, null);
            await Report(false, $"{prefix}{ResUI.MsgUpdateSubscriptionEnd} ({ret})");
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logging.SaveLog("UpdateSubscription", ex);
            var existing = await ExistingProfileCount(item.Id);
            await Fail(item, prefix, existing, ex.Message);
            return false;
        }
    }

    private async Task Fail(SubItem item, string prefix, int existing, string reason)
    {
        await ConfigDbHandler.SetSubUpdateHealth(item.Id, false, null, 0, reason);
        var lastSuccess = item.LastSuccessTime > 0
            ? DateTimeOffset.FromUnixTimeSeconds(item.LastSuccessTime).LocalDateTime.ToString("yyyy-MM-dd HH:mm")
            : ResUI.MsgSubNever;
        await Report(false, $"{prefix}{string.Format(ResUI.MsgSubUpdateFailedKeep, reason, existing, lastSuccess)}");
        Logging.SaveLog(
            $"UpdateSubscription failed sub={item.Remarks} reason={reason} kept={existing} lastSuccess={lastSuccess}");
    }

    private static async Task<int> ExistingProfileCount(string subId)
    {
        var profiles = await ConfigDbQuery.ProfileItems(subId);
        if (profiles is not { Count: > 0 })
        {
            return 0;
        }
        var subProfiles = profiles.Count(t => t.IsSub);
        return subProfiles > 0 ? subProfiles : profiles.Count;
    }

    private string ConvertUrl(SubItem item, string url)
    {
        if (item.ConvertTarget.IsNullOrEmpty())
        {
            return url;
        }
        var subConvertUrl = _config.GuiItem.SubConvertUrl.IsNullOrEmpty()
            ? Global.SubConvertUrls.FirstOrDefault()
            : _config.GuiItem.SubConvertUrl;
        var converted = string.Format(subConvertUrl!, Utils.UrlEncode(url));
        if (!converted.Contains("target="))
        {
            converted += $"&target={item.ConvertTarget}";
        }
        if (!converted.Contains("config="))
        {
            converted += $"&config={Global.SubConvertConfig.FirstOrDefault()}";
        }
        return converted;
    }

    /// <summary>
    /// One download attempt. Round 1 prefers the route the user picked,
    /// round 2 prefers the other one, round 3 back; every attempt's
    /// handler still falls back to the other route on network errors.
    /// </summary>
    private async Task<string?> DownloadOnce(SubItem item, string url, int round, CancellationToken ct)
    {
        if (!HttpRequestHeadersHelper.TryParse(item.RequestHeaders, out var requestHeaders))
        {
            throw new FormatException(ResUI.SubRequestHeadersInvalid);
        }
        var userAgent = item.UserAgent.IsNullOrEmpty() ? Utils.GetVersion(false) : item.UserAgent;
        var preferProxy = round % 2 == 1 ? _blProxy : !_blProxy;
        var handler = HttpClientHelper.Instance.CreateFallbackHandler(preferProxy, new());
        var headersHandler = HttpRequestHeadersHelper.CreateHandler(handler, userAgent, "*/*", requestHeaders);
        using var downloadService = new DownloadService
        {
            Handler = headersHandler,
            DisposeHandler = true,
        };
        return await downloadService.TryDownloadString(url, ct);
    }

    /// <summary>
    /// MoreUrl extras are appended to a good main result. An extra that
    /// fails is reported and skipped; it never sinks the update, and a
    /// failed main download never gets replaced by extras alone.
    /// </summary>
    private async Task<string> AppendAdditional(SubItem item, string prefix, string mainResult, CancellationToken ct)
    {
        var result = mainResult;
        if (result.IsNotEmpty() && Utils.IsBase64String(result))
        {
            result = Utils.Base64Decode(result);
        }

        foreach (var extra in item.MoreUrl.TrimEx().Split(","))
        {
            var url = Utils.GetPunycode(extra.TrimEx());
            if (url.IsNullOrEmpty())
            {
                continue;
            }
            var fetched = await SubscriptionUpdateLogic.FetchWithRetryAsync(
                [url],
                0,
                (u, round, token) => DownloadOnce(item, u, round, token),
                ct: ct);
            if (!fetched.Success)
            {
                await Report(false, $"{prefix}{ResUI.MsgFailedImportSubscription}: {fetched.Error}");
                continue;
            }
            result += Environment.NewLine
                      + (Utils.IsBase64String(fetched.Content)
                          ? Utils.Base64Decode(fetched.Content)
                          : fetched.Content);
        }
        return result;
    }

    private bool IsValidSubscription(SubItem item)
    {
        var id = item.Id.TrimEx();
        var url = item.Url.TrimEx();
        if (!item.IsSubscription() || id.IsNullOrEmpty())
        {
            return false;
        }
        return url.StartsWith(Global.HttpsProtocol) || url.StartsWith(Global.HttpProtocol);
    }

    private async Task Report(bool success, string message)
    {
        // Parallel workers report through one funnel so log lines and
        // progress messages cannot interleave mid-write.
        await _messageLock.WaitAsync();
        try
        {
            await updateFunc?.Invoke(success, message);
        }
        finally
        {
            _messageLock.Release();
        }
    }
}
