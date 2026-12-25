namespace ServiceLib.Services.SpeedTest;

// SaeidN S32: runs the download+upload speed test, one config at a
// time, through a short-lived test core on its own port — the same
// core-launch paths as the delay test (standard / Custom / spoofable
// Decoy222 via sing-box), so the running connection, TUN and system
// proxy are never touched. User-initiated only; Stop cancels the
// in-flight transfer and kills the test core, finished rows are kept.
//
// Per config: ping (configured ping URL), exit IP/ISP/country
// (configured IP-API URL, api.ip.sb fallback), 4.5 s download and
// 6 s upload against Cloudflare __down/__up with 4 parallel streams
// and hard byte caps (SpeedTestLogic), LibreSpeed fallback when a
// phase moves no bytes. The first ~0.7 s of each transfer (connect
// + ramp) is excluded from the Mbps maths when the transfer ran
// long enough, like Ookla's ramp-up discard.
//
// S33 upload fix (the phone's high-ping "Upload failed"): bytes are
// counted in small slices as each slice is written (smaller first
// slice), a stream whose request ends early retries on the same
// keep-alive client instead of ending the measurement, and a grace
// period after the window lets an in-flight slice finish and count
// instead of the deadline killing it uncounted.
public sealed class OoklaSpeedTester(Config config)
{
    private static readonly string _tag = "OoklaSpeedTester";
    private readonly Config _config = config;
    private string _connectedNetwork = "Unknown";

    public sealed record Progress(int Done, int Total, string Text, double LiveMbps = 0, string Phase = "");

    public async Task RunAsync(
        IReadOnlyList<(ProfileItem Profile, string SubRemarks)> items,
        Func<SpeedTestHistoryItem, Task> onResult,
        Action<Progress>? onProgress = null,
        CancellationToken ct = default)
    {
        // S33: the underlying connected network, recorded on every
        // row of this run (detected once; it cannot change mid-run
        // in any way the history filter would care about).
        _connectedNetwork = ConnectedNetwork.Detect();
        var done = 0;
        foreach (var (profile, subRemarks) in items)
        {
            if (ct.IsCancellationRequested)
            {
                break;
            }
            onProgress?.Invoke(new Progress(done, items.Count,
                $"{done + 1}/{items.Count}  {profile.Remarks} — starting…"));
            var row = await TestOneAsync(profile, subRemarks,
                (text, mbps, phase) => onProgress?.Invoke(new Progress(done, items.Count,
                    $"{done + 1}/{items.Count}  {profile.Remarks} — {text}", mbps, phase)), ct);
            done++;
            if (row != null)
            {
                row.TestedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                await onResult(row);
                if (row.PingMs > 0)
                {
                    ProfileExManager.Instance.SetTestDelay(row.IndexId, row.PingMs);
                }
            }
            onProgress?.Invoke(new Progress(done, items.Count,
                $"{done}/{items.Count} done"));
        }
        try
        {
            await ProfileExManager.Instance.SaveTo();
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private async Task<SpeedTestHistoryItem?> TestOneAsync(
        ProfileItem profile, string subRemarks, Action<string, double, string> progress, CancellationToken ct)
    {
        var row = SpeedTestLogic.NewHistoryRow(profile, subRemarks,
            await ReadCustomContentAsync(profile, ct));
        row.ConnectedNetwork = _connectedNetwork;

        var unsupported = SpeedTestLogic.UnsupportedReason(profile, Utils.IsAdministrator());
        if (unsupported != null)
        {
            row.Status = unsupported;
            return row;
        }

        var testItem = new ServerTestItem
        {
            IndexId = profile.IndexId,
            Address = profile.Address,
            Port = profile.Port,
            ConfigType = profile.ConfigType,
            QueueNum = 0,
            Profile = profile,
            CoreType = AppManager.Instance.GetCoreType(profile, profile.ConfigType),
        };

        ProcessService? core = null;
        try
        {
            core = profile.ConfigType == EConfigType.Custom
                ? await CoreManager.Instance.LoadCoreConfigSpeedtestCustom(testItem)
                : await CoreManager.Instance.LoadCoreConfigSpeedtest(testItem);
            if (core == null || testItem.Port <= 0)
            {
                row.Status = "Failed: could not start test core";
                return row;
            }
            await Task.Delay(1000, ct);

            using var handler = HttpClientHelper.CreateProxySocketsHttpHandler(testItem.Port);
            handler.ConnectTimeout = TimeSpan.FromSeconds(8);
            using var client = new HttpClient(handler, disposeHandler: false)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SaeidN speed test");

            progress("ping…", 0, "Ping");
            row.PingMs = await ConnectionHandler.GetRealPingTime(client, ct);

            progress("exit IP…", 0, "Ping");
            var exit = await GetExitInfoAsync(client, ct);
            if (exit != null)
            {
                row.ExitIp = exit.Ip;
                row.Isp = exit.Isp;
                row.Country = exit.Country;
            }

            progress("download…", 0, "Download");
            var (downBytes, downMbps) = await MeasureDownloadAsync(client,
                mbps => progress($"download… {SpeedTestLogic.FormatMbps(mbps)} Mbps", mbps, "Download"), ct);
            row.DownloadBytes = downBytes;
            row.DownloadMbps = downMbps;

            if (ct.IsCancellationRequested)
            {
                row.Status = "Stopped";
                return row;
            }
            if (downBytes <= 0)
            {
                row.Status = row.PingMs > 0
                    ? "Failed: download got no data"
                    : "Failed: no response";
                return row;
            }

            progress("upload…", 0, "Upload");
            var (upBytes, upMbps) = await MeasureUploadAsync(client,
                mbps => progress($"upload… {SpeedTestLogic.FormatMbps(mbps)} Mbps", mbps, "Upload"), ct);
            row.UploadBytes = upBytes;
            row.UploadMbps = upMbps;
            row.Status = ct.IsCancellationRequested
                ? "Stopped"
                : upBytes > 0 ? "OK" : "Download OK, upload failed";
            return row;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Stopped by the user: keep whatever was measured so far.
            row.Status = "Stopped";
            return row;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            row.Status = $"Failed: {ex.Message}";
            return row;
        }
        finally
        {
            if (core != null)
            {
                try
                {
                    await core.StopAsync();
                }
                catch (Exception ex)
                {
                    Logging.SaveLog(_tag, ex);
                }
            }
        }
    }

    private async Task<SpeedTestLogic.ExitInfo?> GetExitInfoAsync(HttpClient client, CancellationToken ct)
    {
        var url = _config.SpeedTestItem.IPAPIUrl.IsNotEmpty()
            ? _config.SpeedTestItem.IPAPIUrl
            : "https://api.ip.sb/geoip";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var json = await client.GetStringAsync(url, timeout.Token);
            return SpeedTestLogic.ParseExitInfo(json);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> ReadCustomContentAsync(ProfileItem profile, CancellationToken ct)
    {
        if (profile.ConfigType is not (EConfigType.Custom or EConfigType.Outbound))
        {
            return null;
        }
        try
        {
            var path = File.Exists(profile.Address)
                ? profile.Address
                : Utils.GetConfigPath(profile.Address);
            return File.Exists(path) ? await File.ReadAllTextAsync(path, ct) : null;
        }
        catch
        {
            return null;
        }
    }

    #region Transfer measurement

    private sealed class Counter
    {
        public long Bytes;
        public long FirstByteTick;
        public void Add(long count)
        {
            if (Interlocked.Read(ref FirstByteTick) == 0)
            {
                Interlocked.CompareExchange(ref FirstByteTick, Stopwatch.GetTimestamp(), 0);
            }
            Interlocked.Add(ref Bytes, count);
        }
    }

    private async Task<(long Bytes, double Mbps)> MeasureDownloadAsync(
        HttpClient client, Action<double> liveMbps, CancellationToken ct)
    {
        var result = await MeasureAsync(SpeedTestLogic.DownloadDuration,
            SpeedTestLogic.DownloadCapBytes, liveMbps, ct,
            (counter, softStop, hardToken) => DownloadStreamAsync(
                client, SpeedTestLogic.DownloadUrl, counter, softStop, hardToken));
        if (result.Bytes > 0 || ct.IsCancellationRequested)
        {
            return result;
        }
        // S33 provider fallback: Cloudflare moved nothing — try a
        // LibreSpeed server through the same tunnel before failing.
        var fallback = await GetLibreSpeedAsync(client, ct);
        if (fallback == null)
        {
            return result;
        }
        return await MeasureAsync(SpeedTestLogic.DownloadDuration,
            SpeedTestLogic.DownloadCapBytes, liveMbps, ct,
            (counter, softStop, hardToken) => DownloadStreamAsync(
                client, fallback.DownloadUrl, counter, softStop, hardToken));
    }

    private static async Task DownloadStreamAsync(
        HttpClient client, string url, Counter counter,
        CancellationToken softStop, CancellationToken hardToken)
    {
        // Keep-alive reuse: if the server ends the body early, start
        // the next request on the same pooled connection instead of
        // ending the measurement (S33).
        while (!softStop.IsCancellationRequested && !hardToken.IsCancellationRequested)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, hardToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(hardToken);
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, hardToken)) > 0)
            {
                counter.Add(read);
                if (softStop.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }

    private async Task<(long Bytes, double Mbps)> MeasureUploadAsync(
        HttpClient client, Action<double> liveMbps, CancellationToken ct)
    {
        var result = await MeasureAsync(SpeedTestLogic.UploadDuration,
            SpeedTestLogic.UploadCapBytes, liveMbps, ct,
            (counter, softStop, hardToken) => UploadStreamAsync(
                client, SpeedTestLogic.UploadUrl, counter, softStop, hardToken));
        if (result.Bytes > 0 || ct.IsCancellationRequested)
        {
            return result;
        }
        var fallback = await GetLibreSpeedAsync(client, ct);
        if (fallback == null)
        {
            return result;
        }
        return await MeasureAsync(SpeedTestLogic.UploadDuration,
            SpeedTestLogic.UploadCapBytes, liveMbps, ct,
            (counter, softStop, hardToken) => UploadStreamAsync(
                client, fallback.UploadUrl, counter, softStop, hardToken));
    }

    private static async Task UploadStreamAsync(
        HttpClient client, string url, Counter counter,
        CancellationToken softStop, CancellationToken hardToken)
    {
        // Retry on the same keep-alive client when a request ends
        // early (server closed the chunked body): the measurement
        // runs to its window, not to the first request's end. A
        // retry after bytes moved uses the small first slice again,
        // so a flaky high-ping path keeps countable bytes flowing.
        while (!softStop.IsCancellationRequested && !hardToken.IsCancellationRequested)
        {
            using var content = new CountingUploadContent(counter, softStop, hardToken);
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = content,
            };
            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, hardToken);
            // Reaching a response means the server ended the upload
            // early; loop and send the next request if time remains.
        }
    }

    private async Task<SpeedTestLogic.LibreSpeedEndpoints?> GetLibreSpeedAsync(
        HttpClient client, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var json = await client.GetStringAsync(
                SpeedTestLogic.LibreSpeedServersUrl, timeout.Token);
            return SpeedTestLogic.ParseLibreSpeedServers(json);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return null;
        }
    }

    // Runs ParallelStreams transfers until the duration (counted from
    // the first byte, so connect time through a slow proxy does not
    // eat the measurement) or the byte cap, whichever comes first.
    // S33: the window end is a SOFT stop — streams finish the slice
    // in flight and count it; a hard stop GracePeriod later (or the
    // user's Stop) cancels whatever is still stuck. A sampler records
    // (time, bytes) so the ramp-up can be excluded.
    private static async Task<(long Bytes, double Mbps)> MeasureAsync(
        TimeSpan duration, long capBytes, Action<double> liveMbps, CancellationToken ct,
        Func<Counter, CancellationToken, CancellationToken, Task> stream)
    {
        var counter = new Counter();
        using var softStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var hardStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Connect allowance on top of the measurement window + grace.
        hardStop.CancelAfter(duration + SpeedTestLogic.GracePeriod + TimeSpan.FromSeconds(10));

        var samples = new List<(double Seconds, long Bytes)>();
        var clock = Stopwatch.StartNew();
        var sampler = Task.Run(async () =>
        {
            while (!hardStop.IsCancellationRequested)
            {
                var bytes = Interlocked.Read(ref counter.Bytes);
                lock (samples)
                {
                    samples.Add((clock.Elapsed.TotalSeconds, bytes));
                }
                if (bytes <= 0 && clock.Elapsed > TimeSpan.FromSeconds(10))
                {
                    // Nothing moved in the connect allowance: end so
                    // the provider fallback (or failure) is prompt.
                    hardStop.Cancel();
                    break;
                }
                var firstTick = Interlocked.Read(ref counter.FirstByteTick);
                if (firstTick != 0 && bytes > 0)
                {
                    var sinceFirst = Stopwatch.GetElapsedTime(firstTick);
                    if ((sinceFirst >= duration || bytes >= capBytes)
                        && !softStop.IsCancellationRequested)
                    {
                        // Window over: let in-flight slices land
                        // during the grace period, then hard-stop.
                        softStop.Cancel();
                        hardStop.CancelAfter(SpeedTestLogic.GracePeriod);
                    }
                    else if (!softStop.IsCancellationRequested
                             && sinceFirst.TotalSeconds > 0.3)
                    {
                        liveMbps(SpeedTestLogic.Mbps(bytes, sinceFirst));
                    }
                }
                try
                {
                    await Task.Delay(150, hardStop.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, CancellationToken.None);

        var streams = Enumerable.Range(0, SpeedTestLogic.ParallelStreams)
            .Select(async _ =>
            {
                try
                {
                    await stream(counter, softStop.Token, hardStop.Token);
                }
                catch (OperationCanceledException) when (hardStop.IsCancellationRequested)
                {
                    // Grace over or user Stop: the normal ending.
                }
                catch (Exception ex)
                {
                    // One stream dying (reset, TLS) must not kill the
                    // measurement; the others still count.
                    Logging.SaveLog(_tag, ex);
                }
            })
            .ToList();
        await Task.WhenAll(streams);
        hardStop.Cancel();
        try
        {
            await sampler;
        }
        catch
        {
            // Sampler only records; never fail the measurement on it.
        }
        // User Stop also lands here: return the partial measurement
        // instead of throwing it away; the caller marks the row
        // "Stopped" with the numbers it did get.
        var total = Interlocked.Read(ref counter.Bytes);
        if (total <= 0)
        {
            return (0, 0);
        }
        lock (samples)
        {
            samples.Add((clock.Elapsed.TotalSeconds, total));
        }
        return (total, WindowMbps(samples, total));
    }

    // Mbps over the steady part: from the first sample at least 0.7 s
    // after data started flowing to the end, when that window is at
    // least 1.5 s; otherwise over the whole transfer.
    public static double WindowMbps(List<(double Seconds, long Bytes)> samples, long total)
    {
        var flowing = samples.Where(s => s.Bytes > 0).ToList();
        if (flowing.Count == 0 || total <= 0)
        {
            return 0;
        }
        var first = flowing[0];
        var last = flowing[^1];
        var steady = flowing.FirstOrDefault(s => s.Seconds >= first.Seconds + 0.7);
        if (steady.Bytes > 0 && last.Seconds - steady.Seconds >= 1.5 && last.Bytes > steady.Bytes)
        {
            return SpeedTestLogic.Mbps(last.Bytes - steady.Bytes,
                TimeSpan.FromSeconds(last.Seconds - steady.Seconds));
        }
        var elapsed = last.Seconds - first.Seconds;
        return elapsed > 0.05
            ? SpeedTestLogic.Mbps(total, TimeSpan.FromSeconds(elapsed))
            : 0;
    }

    // Endless upload body of incompressible bytes, counted slice by
    // slice AS EACH SLICE IS WRITTEN (S33 — never only on request
    // completion). The first slice of a request is smaller, so
    // countable bytes move early on a high-ping path. The soft stop
    // is honoured between slices, so the slice in flight when the
    // window ends still lands and counts during the grace period;
    // only the hard stop cancels a stuck write.
    private sealed class CountingUploadContent(
        Counter counter, CancellationToken softStop, CancellationToken hardToken) : HttpContent
    {
        private static readonly byte[] Block = CreateBlock();

        private static byte[] CreateBlock()
        {
            var block = new byte[SpeedTestLogic.UploadSliceBytes];
            RandomNumberGenerator.Fill(block);
            return block;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            long writtenThisRequest = 0;
            while (!softStop.IsCancellationRequested && !hardToken.IsCancellationRequested)
            {
                var slice = SpeedTestLogic.UploadSliceSize(writtenThisRequest);
                await stream.WriteAsync(Block.AsMemory(0, slice), hardToken);
                counter.Add(slice);
                writtenThisRequest += slice;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }

    #endregion Transfer measurement
}
