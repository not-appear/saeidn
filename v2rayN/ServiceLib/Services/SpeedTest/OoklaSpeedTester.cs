namespace ServiceLib.Services.SpeedTest;

// SaeidN S32: runs the download+upload speed test, one config at a
// time, through a short-lived test core on its own port — the same
// core-launch paths as the delay test (standard / Custom / spoofable
// Decoy222 via sing-box), so the running connection, TUN and system
// proxy are never touched. User-initiated only; Stop cancels the
// in-flight transfer and kills the test core, finished rows are kept.
//
// Per config: ping (configured ping URL), exit IP/ISP/country
// (configured IP-API URL, api.ip.sb fallback), ~4 s download and
// ~3 s upload against Cloudflare __down/__up with 4 parallel streams
// and hard byte caps (SpeedTestLogic). The first ~0.7 s of each
// transfer (connect + ramp) is excluded from the Mbps maths when the
// transfer ran long enough, like Ookla's ramp-up discard.
public sealed class OoklaSpeedTester(Config config)
{
    private static readonly string _tag = "OoklaSpeedTester";
    private readonly Config _config = config;

    public sealed record Progress(int Done, int Total, string Text);

    public async Task RunAsync(
        IReadOnlyList<(ProfileItem Profile, string SubRemarks)> items,
        Func<SpeedTestHistoryItem, Task> onResult,
        Action<Progress>? onProgress = null,
        CancellationToken ct = default)
    {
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
                text => onProgress?.Invoke(new Progress(done, items.Count,
                    $"{done + 1}/{items.Count}  {profile.Remarks} — {text}")), ct);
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
        ProfileItem profile, string subRemarks, Action<string> progress, CancellationToken ct)
    {
        var row = SpeedTestLogic.NewHistoryRow(profile, subRemarks,
            await ReadCustomContentAsync(profile, ct));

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

            progress("ping…");
            row.PingMs = await ConnectionHandler.GetRealPingTime(client, ct);

            progress("exit IP…");
            var exit = await GetExitInfoAsync(client, ct);
            if (exit != null)
            {
                row.ExitIp = exit.Ip;
                row.Isp = exit.Isp;
                row.Country = exit.Country;
            }

            progress("download…");
            var (downBytes, downMbps) = await MeasureDownloadAsync(client,
                mbps => progress($"download… {SpeedTestLogic.FormatMbps(mbps)} Mbps"), ct);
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

            progress("upload…");
            var (upBytes, upMbps) = await MeasureUploadAsync(client,
                mbps => progress($"upload… {SpeedTestLogic.FormatMbps(mbps)} Mbps"), ct);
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
        => await MeasureAsync(SpeedTestLogic.DownloadDuration, SpeedTestLogic.DownloadCapBytes,
            liveMbps, ct, async (counter, token) =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, SpeedTestLogic.DownloadUrl);
                request.Headers.AcceptEncoding.ParseAdd("identity");
                using var response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(token);
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await stream.ReadAsync(buffer, token)) > 0)
                {
                    counter.Add(read);
                }
            });

    private async Task<(long Bytes, double Mbps)> MeasureUploadAsync(
        HttpClient client, Action<double> liveMbps, CancellationToken ct)
        => await MeasureAsync(SpeedTestLogic.UploadDuration, SpeedTestLogic.UploadCapBytes,
            liveMbps, ct, async (counter, token) =>
            {
                using var content = new CountingUploadContent(counter, token);
                using var request = new HttpRequestMessage(HttpMethod.Post, SpeedTestLogic.UploadUrl)
                {
                    Content = content,
                };
                using var response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, token);
                // The body is aborted on purpose at the time/byte cap;
                // reaching a response at all means the upload finished
                // early, which only happens if the server closed it.
            });

    // Runs ParallelStreams transfers until the duration (counted from
    // the first byte, so connect time through a slow proxy does not
    // eat the measurement) or the byte cap, whichever comes first.
    // A sampler records (time, bytes) so the ramp-up can be excluded.
    private static async Task<(long Bytes, double Mbps)> MeasureAsync(
        TimeSpan duration, long capBytes, Action<double> liveMbps, CancellationToken ct,
        Func<Counter, CancellationToken, Task> stream)
    {
        var counter = new Counter();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Connect allowance on top of the measurement window.
        stop.CancelAfter(duration + TimeSpan.FromSeconds(10));

        var samples = new List<(double Seconds, long Bytes)>();
        var clock = Stopwatch.StartNew();
        var sampler = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var bytes = Interlocked.Read(ref counter.Bytes);
                lock (samples)
                {
                    samples.Add((clock.Elapsed.TotalSeconds, bytes));
                }
                var firstTick = Interlocked.Read(ref counter.FirstByteTick);
                if (firstTick != 0 && bytes > 0)
                {
                    var sinceFirst = Stopwatch.GetElapsedTime(firstTick);
                    if (sinceFirst >= duration || bytes >= capBytes)
                    {
                        stop.Cancel();
                        break;
                    }
                    if (sinceFirst.TotalSeconds > 0.3)
                    {
                        liveMbps(SpeedTestLogic.Mbps(bytes, sinceFirst));
                    }
                }
                try
                {
                    await Task.Delay(150, stop.Token);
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
                    await stream(counter, stop.Token);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    // Time/byte cap or user Stop: the normal ending.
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
        stop.Cancel();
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

    // Endless upload body of incompressible bytes, counted as it is
    // handed to the socket; the measurement cancels it at the cap.
    private sealed class CountingUploadContent(Counter counter, CancellationToken token) : HttpContent
    {
        private static readonly byte[] Block = CreateBlock();

        private static byte[] CreateBlock()
        {
            var block = new byte[64 * 1024];
            RandomNumberGenerator.Fill(block);
            return block;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            while (!token.IsCancellationRequested)
            {
                await stream.WriteAsync(Block, token);
                counter.Add(Block.Length);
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
