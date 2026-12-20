using System.Net.Http;
using System.Net.Security;
using System.Security.Authentication;

namespace ServiceLib.Services.Diagnostics;

// SaeidN S7: the I/O half of diagnostics. Every probe has its own timeout,
// the whole run is cancellable, and nothing here touches the UI thread —
// results are reported through IProgress as they land. Direct probes use
// raw sockets / a no-proxy HttpClient, so the *system proxy* setting does
// not affect them; TUN, when on, still captures them (reported honestly).
public sealed class DiagnosticsService
{
    private static readonly string[] ProbeHosts = ["www.google.com", "en.wikipedia.org", "www.cloudflare.com"];

    private static readonly TimeSpan DnsTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan DohTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan TcpTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TlsTimeout = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan UdpTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Run all checks. <paramref name="sampleProfiles"/> supplies a capped
    /// profile sample for the protocol-family probes (never all 10k+).
    /// Throws only on cancellation by <paramref name="ct"/>.
    /// </summary>
    public async Task<List<DiagCheckResult>> RunAsync(
        Func<Task<List<ProfileItem>>> sampleProfiles,
        IProgress<DiagCheckResult> progress,
        CancellationToken ct)
    {
        var results = new List<DiagCheckResult>();
        var gate = new object();
        void Report(DiagCheckResult result)
        {
            lock (gate)
            {
                results.Add(result);
            }
            progress.Report(result);
        }

        Report(CoreStateResult());
        if (ConfigTextHandler.Config.TunModeItem.EnableTun)
        {
            Report(new DiagCheckResult(
                "tun-note", DiagGroups.Core, "TUN is ON", DiagStatus.Info,
                "TUN captures direct probes too, so DNS/TLS/protocol results below describe the tunnel path, not the raw network.",
                "Turn TUN off and re-run to measure the raw network (what the filter does to you directly)."));
        }

        await RunDnsChecksAsync(Report, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        await RunTlsChecksAsync(Report, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        await RunEarlyDropChecksAsync(Report, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        await RunFamilyChecksAsync(sampleProfiles, Report, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        await RunProxyChecksAsync(Report, ct).ConfigureAwait(false);

        // SaeidN S8: feed the UDP verdict to smart select (deprioritize
        // Hysteria2/TUIC/WireGuard when UDP is rejected but TCP works).
        try
        {
            var udpFamilies = new[] { DiagFamily.Hysteria2, DiagFamily.Tuic, DiagFamily.WireGuard };
            var udpResults = results.Where(r => udpFamilies.Any(f => r.Group == DiagGroups.Family(f))).ToList();
            var tcpResults = results.Where(r => r.Group == DiagGroups.Family(DiagFamily.VlessReality)).ToList();
            if (udpResults.Count > 0)
            {
                var smart = ConfigTextHandler.Config.SmartItem ??= new SmartItem();
                smart.UdpBlocked = udpResults.All(r => r.Status == DiagStatus.Fail)
                                   && tcpResults.Any(r => r.Status == DiagStatus.Ok);
                smart.UdpVerdictUtc = DateTime.UtcNow;
                await ConfigTextHandler.SaveConfig().ConfigureAwait(false);
            }
            // SaeidN S12: early-packet-drop verdict feeds smart select
            // (deprioritize plain ws/tls families on such networks).
            var earlyDropResults = results.Where(r => r.Group == DiagGroups.EarlyDrop).ToList();
            if (earlyDropResults.Count > 0)
            {
                var smart2 = ConfigTextHandler.Config.SmartItem ??= new SmartItem();
                smart2.EarlyDropSuspected = earlyDropResults.Count(r => r.Status == DiagStatus.Fail) * 2
                                            > earlyDropResults.Count;
                smart2.EarlyDropVerdictUtc = DateTime.UtcNow;
                await ConfigTextHandler.SaveConfig().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("Diagnostics UDP verdict", ex);
        }

        return results;
    }

    // ---------- Core / TUN state ----------

    private static DiagCheckResult CoreStateResult()
    {
        var config = ConfigTextHandler.Config;
        var running = CoreManager.Instance.IsCoreRunning;
        var port = AppManager.Instance.GetLocalPort(EInboundProtocol.socks);
        var detail = $"core process: {(running ? $"running ({AppManager.Instance.RunningCoreType})" : "not running")}; "
            + $"power intent: {(config.GuiItem.CoreEnabled ? "enabled" : "disabled")}; "
            + $"TUN: {(config.TunModeItem.EnableTun ? "on" : "off")}; "
            + $"Per-App bypass: {(config.PerAppItem?.Enabled == true ? $"on ({config.PerAppItem.Apps?.Count ?? 0} apps)" : "off")}; "
            + $"system proxy: {config.SystemProxyItem.SysProxyType}; local mixed port: {port}";
        return new DiagCheckResult(
            "core-state", DiagGroups.Core, "Core / TUN / Per-App state",
            running ? DiagStatus.Ok : DiagStatus.Warn,
            detail,
            running
                ? "The core process is alive. The proxy-exit check below proves whether traffic actually passes."
                : "The core is stopped — DNS/TLS/protocol probes still test the raw network, but the proxy cannot be tested.");
    }

    // ---------- DNS ----------

    private async Task RunDnsChecksAsync(Action<DiagCheckResult> report, CancellationToken ct)
    {
        var tasks = ProbeHosts.Select(async host =>
        {
            var systemTask = ResolveSystemAsync(host, ct);
            var dohTask = ResolveDohAsync(host, ct);
            var system = await systemTask.ConfigureAwait(false);
            var doh = await dohTask.ConfigureAwait(false);
            var verdict = DiagnosticsLogic.ClassifyDns(system, doh);
            var (status, text) = DiagnosticsLogic.DescribeDns(verdict, host);
            var id = verdict == DnsVerdict.Poisoned ? $"dns-poisoned-{host}" : $"dns-{host}";
            report(new DiagCheckResult(
                id, DiagGroups.Dns, $"DNS {host}", status,
                $"system: {FormatIps(system)} | DoH: {FormatIps(doh)}",
                text));
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static string FormatIps(IReadOnlyCollection<IPAddress> ips)
        => ips.Count == 0 ? "(no answer)" : string.Join(", ", ips.Select(i => i.ToString()));

    private static async Task<List<IPAddress>> ResolveSystemAsync(string host, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(DnsTimeout);
            var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, timeout.Token)
                .ConfigureAwait(false);
            return addresses.Distinct().ToList();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    /// <summary>DoH JSON query to 1.1.1.1, falling back to 8.8.8.8. Direct (no proxy).</summary>
    private static async Task<List<IPAddress>> ResolveDohAsync(string host, CancellationToken ct)
    {
        string[] endpoints =
        [
            $"https://1.1.1.1/dns-query?name={Uri.EscapeDataString(host)}&type=A",
            $"https://8.8.8.8/resolve?name={Uri.EscapeDataString(host)}&type=A",
        ];
        foreach (var url in endpoints)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(DohTimeout);
                using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
                {
                    Timeout = Timeout.InfiniteTimeSpan,
                };
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Accept.ParseAdd("application/dns-json");
                using var response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }
                var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                var ips = ParseDohAnswers(json);
                if (ips.Count > 0)
                {
                    return ips;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // try the next DoH endpoint
            }
        }
        return [];
    }

    /// <summary>Parse a dns-json response; pure, unit-tested.</summary>
    public static List<IPAddress> ParseDohAnswers(string json)
    {
        var result = new List<IPAddress>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("Answer", out var answers)
                || answers.ValueKind != JsonValueKind.Array)
            {
                return result;
            }
            foreach (var answer in answers.EnumerateArray())
            {
                if (answer.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.Number
                    && type.GetInt32() == 1
                    && answer.TryGetProperty("data", out var data)
                    && IPAddress.TryParse(data.GetString(), out var ip)
                    && !result.Contains(ip))
                {
                    result.Add(ip);
                }
            }
        }
        catch
        {
            // malformed DoH answer = no answer
        }
        return result;
    }

    // ---------- TLS / DPI ----------

    private async Task RunTlsChecksAsync(Action<DiagCheckResult> report, CancellationToken ct)
    {
        var tasks = ProbeHosts.Select(async host =>
        {
            var (outcome, detail) = await ProbeTlsAsync(host, ct).ConfigureAwait(false);
            var (status, text) = DiagnosticsLogic.DescribeTls(outcome, host);
            var id = outcome == TlsOutcome.ResetDuringHandshake ? $"tls-reset-{host}" : $"tls-{host}";
            report(new DiagCheckResult(id, DiagGroups.Tls, $"TLS {host}:443", status, detail, text));
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static async Task<(TlsOutcome Outcome, string Detail)> ProbeTlsAsync(string host, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TlsTimeout);
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, 443, timeout.Token).ConfigureAwait(false);
            var tcpMs = timer.ElapsedMilliseconds;

            using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            try
            {
                await ssl.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions
                    {
                        TargetHost = host,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    },
                    timeout.Token).ConfigureAwait(false);
            }
            catch (AuthenticationException ex)
            {
                return (TlsOutcome.CertificateError, $"TCP ok ({tcpMs} ms), certificate error: {ex.Message}");
            }
            catch (Exception ex) when (IsReset(ex))
            {
                return (TlsOutcome.ResetDuringHandshake,
                    $"TCP connected ({tcpMs} ms), then the connection was reset during the TLS handshake (SNI {host}).");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return (TlsOutcome.Timeout, $"TCP connected ({tcpMs} ms), TLS handshake did not finish within {TlsTimeout.TotalSeconds:0}s.");
            }
            catch (IOException ex)
            {
                return (TlsOutcome.ResetDuringHandshake,
                    $"TCP connected ({tcpMs} ms), TLS handshake broke: {ex.Message}");
            }
            return (TlsOutcome.Ok, $"TCP {tcpMs} ms, TLS {ssl.SslProtocol} handshake ok in {timer.ElapsedMilliseconds} ms.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (TlsOutcome.Timeout, $"No TCP/TLS answer within {TlsTimeout.TotalSeconds:0}s.");
        }
        catch (SocketException ex)
        {
            return (TlsOutcome.TcpFailed, $"TCP connect failed: {ex.SocketErrorCode}.");
        }
        catch (Exception ex)
        {
            return (TlsOutcome.OtherError, ex.Message);
        }
    }

    private static bool IsReset(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted })
            {
                return true;
            }
        }
        return false;
    }

    // ---------- Early packet drop (S12) ----------

    private async Task RunEarlyDropChecksAsync(Action<DiagCheckResult> report, CancellationToken ct)
    {
        var tasks = ProbeHosts.Select(async host =>
        {
            var (outcome, detail) = await ProbeEarlyDropAsync(host, ct).ConfigureAwait(false);
            var (status, text) = DiagnosticsLogic.DescribeEarlyDrop(outcome, host);
            var id = outcome == EarlyDropOutcome.ResetEarly ? $"early-drop-{host}" : $"early-{host}";
            report(new DiagCheckResult(id, DiagGroups.EarlyDrop, $"Early drop {host}:443", status, detail, text));
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    /// <summary>Handshake, then send a small HTTP request in several
    /// pieces and read the reply. Packet-limit DPI lets the handshake
    /// through, then resets after a handful of packets.</summary>
    private static async Task<(EarlyDropOutcome Outcome, string Detail)> ProbeEarlyDropAsync(string host, CancellationToken ct)
    {
        var received = 0;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TlsTimeout);
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, 443, timeout.Token).ConfigureAwait(false);
            using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            try
            {
                await ssl.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions
                    {
                        TargetHost = host,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    },
                    timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                return (EarlyDropOutcome.HandshakeFailed, $"Handshake failed: {ex.GetType().Name}.");
            }

            var request = Encoding.ASCII.GetBytes(
                $"GET / HTTP/1.1\r\nHost: {host}\r\nUser-Agent: SaeidN-diagnostics\r\nConnection: close\r\n\r\n");
            // Six small writes, like a real client trickling packets.
            var chunk = Math.Max(1, request.Length / 6);
            for (var offset = 0; offset < request.Length; offset += chunk)
            {
                var count = Math.Min(chunk, request.Length - offset);
                await ssl.WriteAsync(request.AsMemory(offset, count), timeout.Token).ConfigureAwait(false);
                await ssl.FlushAsync(timeout.Token).ConfigureAwait(false);
                await Task.Delay(60, timeout.Token).ConfigureAwait(false);
            }

            var buffer = new byte[4096];
            while (received < 8192)
            {
                var read = await ssl.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }
                received += read;
            }
            var completed = received >= 512;
            return (DiagnosticsLogic.ClassifyEarlyDrop(true, false, received, completed),
                $"Handshake ok, received {received} bytes after a piecemeal request.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (DiagnosticsLogic.ClassifyEarlyDrop(true, false, received, false),
                $"Stalled after handshake, received {received} bytes.");
        }
        catch (Exception ex) when (IsReset(ex) || ex is IOException)
        {
            return (DiagnosticsLogic.ClassifyEarlyDrop(true, true, received, false),
                $"Reset after handshake, received {received} bytes before the reset.");
        }
        catch (Exception ex)
        {
            return (EarlyDropOutcome.OtherError, ex.Message);
        }
    }

    // ---------- Protocol families ----------

    private async Task RunFamilyChecksAsync(
        Func<Task<List<ProfileItem>>> sampleProfiles,
        Action<DiagCheckResult> report,
        CancellationToken ct)
    {
        List<ProfileItem> sample;
        try
        {
            sample = await sampleProfiles().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            report(new DiagCheckResult(
                "family-sample", DiagGroups.Core, "Protocol sample", DiagStatus.Warn,
                ex.Message, "Could not read profiles to sample protocol endpoints."));
            return;
        }

        var endpoints = DiagnosticsLogic.SampleEndpoints(sample, perFamily: 3);
        if (endpoints.Count == 0)
        {
            report(new DiagCheckResult(
                "family-none", DiagGroups.Core, "Protocol families", DiagStatus.Skipped,
                "No VLESS Reality / Hysteria2 / TUIC / WireGuard profiles with an address were found in the sample.",
                "Import such a config to test which family reaches its servers on this network."));
            return;
        }

        using var throttle = new SemaphoreSlim(4);
        var tasks = endpoints.Select(async endpoint =>
        {
            await throttle.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                report(endpoint.IsUdp
                    ? await ProbeUdpEndpointAsync(endpoint, ct).ConfigureAwait(false)
                    : await ProbeTcpEndpointAsync(endpoint, ct).ConfigureAwait(false));
            }
            finally
            {
                throttle.Release();
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static async Task<DiagCheckResult> ProbeTcpEndpointAsync(DiagEndpoint endpoint, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        TcpOutcome outcome;
        string detail;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TcpTimeout);
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(endpoint.Address, endpoint.Port, timeout.Token).ConfigureAwait(false);
            outcome = TcpOutcome.Connected;
            detail = $"TCP connected in {timer.ElapsedMilliseconds} ms.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            outcome = TcpOutcome.Timeout;
            detail = $"No answer within {TcpTimeout.TotalSeconds:0}s.";
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
        {
            outcome = TcpOutcome.Refused;
            detail = "Connection refused.";
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain)
        {
            outcome = TcpOutcome.DnsFailed;
            detail = $"Name resolution failed ({ex.SocketErrorCode}).";
        }
        catch (SocketException ex)
        {
            outcome = TcpOutcome.OtherError;
            detail = $"Socket error: {ex.SocketErrorCode}.";
        }
        catch (Exception ex)
        {
            outcome = TcpOutcome.OtherError;
            detail = ex.Message;
        }
        var (status, text) = DiagnosticsLogic.DescribeTcp(outcome, endpoint);
        return new DiagCheckResult(
            $"family-{endpoint.Family}-{endpoint.Label}-{endpoint.Port}",
            DiagGroups.Family(endpoint.Family),
            $"{DiagnosticsLogic.FamilyName(endpoint.Family)} {endpoint.Label}:{endpoint.Port}",
            status, detail, text);
    }

    private static async Task<DiagCheckResult> ProbeUdpEndpointAsync(DiagEndpoint endpoint, CancellationToken ct)
    {
        UdpOutcome outcome;
        string detail;
        try
        {
            var addresses = IPAddress.TryParse(endpoint.Address, out var literal)
                ? [literal]
                : await ResolveSystemAsync(endpoint.Address, ct).ConfigureAwait(false);
            if (addresses.Count == 0)
            {
                var (dnsStatus, dnsText) = DiagnosticsLogic.DescribeTcp(TcpOutcome.DnsFailed, endpoint);
                return new DiagCheckResult(
                    $"family-{endpoint.Family}-{endpoint.Label}-{endpoint.Port}",
                    DiagGroups.Family(endpoint.Family),
                    $"{DiagnosticsLogic.FamilyName(endpoint.Family)} {endpoint.Label}:{endpoint.Port}",
                    dnsStatus, "Name resolution failed.", dnsText);
            }

            using var udp = new UdpClient(addresses[0].AddressFamily);
            udp.Connect(addresses[0], endpoint.Port);
            var payload = endpoint.Family == DiagFamily.WireGuard
                ? BuildWireGuardProbe()
                : BuildQuicProbe();
            await udp.SendAsync(payload, ct).ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(UdpTimeout);
            try
            {
                var reply = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                outcome = UdpOutcome.Replied;
                detail = $"Server answered UDP ({reply.Buffer.Length} bytes).";
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                outcome = UdpOutcome.Silent;
                detail = $"No UDP answer and no rejection within {UdpTimeout.TotalSeconds:0}s.";
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
            {
                // Windows surfaces the ICMP port-unreachable as a reset on a
                // connected UDP socket.
                outcome = UdpOutcome.Rejected;
                detail = "ICMP port-unreachable (connection reset on UDP).";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
        {
            outcome = UdpOutcome.Rejected;
            detail = "ICMP port-unreachable (connection reset on UDP).";
        }
        catch (Exception ex)
        {
            outcome = UdpOutcome.Silent;
            detail = $"Probe error: {ex.Message}";
        }
        var (status, text) = DiagnosticsLogic.DescribeUdp(outcome, endpoint);
        return new DiagCheckResult(
            $"family-{endpoint.Family}-{endpoint.Label}-{endpoint.Port}",
            DiagGroups.Family(endpoint.Family),
            $"{DiagnosticsLogic.FamilyName(endpoint.Family)} {endpoint.Label}:{endpoint.Port}",
            status, detail, text);
    }

    /// <summary>
    /// A QUIC long-header packet with a reserved "grease" version
    /// (0x?a?a?a?a). A real QUIC server (Hysteria2/TUIC) answers with a
    /// Version Negotiation packet, proving UDP reachability without any
    /// credentials. Padded to 1200 bytes, the minimum QUIC Initial size.
    /// </summary>
    public static byte[] BuildQuicProbe()
    {
        var packet = new byte[1200];
        packet[0] = 0xc0;                 // long header, fixed bit
        packet[1] = 0x1a;                 // grease version 0x1a2a3a4a (?a?a?a?a)
        packet[2] = 0x2a;
        packet[3] = 0x3a;
        packet[4] = 0x4a;
        packet[5] = 8;                    // destination connection id length
        RandomNumberGenerator.Fill(packet.AsSpan(6, 8));
        packet[14] = 0;                   // source connection id length
        return packet;
    }

    /// <summary>
    /// A 148-byte WireGuard handshake-initiation-shaped datagram. Without a
    /// valid MAC the server silently drops it, so this only detects active
    /// UDP rejection (ICMP unreachable), never a positive answer.
    /// </summary>
    public static byte[] BuildWireGuardProbe()
    {
        var packet = new byte[148];
        packet[0] = 1;                    // message type: handshake initiation
        RandomNumberGenerator.Fill(packet.AsSpan(4));
        return packet;
    }

    // ---------- Proxy exit ----------

    private async Task RunProxyChecksAsync(Action<DiagCheckResult> report, CancellationToken ct)
    {
        var config = ConfigTextHandler.Config;
        var port = AppManager.Instance.GetLocalPort(EInboundProtocol.socks);
        var running = CoreManager.Instance.IsCoreRunning;

        // Local mixed port accepting?
        var portOpen = false;
        string portDetail;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var tcp = new TcpClient();
            var timer = Stopwatch.StartNew();
            await tcp.ConnectAsync(IPAddress.Loopback, port, timeout.Token).ConfigureAwait(false);
            portOpen = true;
            portDetail = $"127.0.0.1:{port} accepted TCP in {timer.ElapsedMilliseconds} ms.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            portDetail = $"127.0.0.1:{port} did not accept TCP ({ex.GetType().Name}).";
        }
        report(new DiagCheckResult(
            "proxy-port", DiagGroups.Proxy, $"Local mixed port {port}",
            portOpen ? DiagStatus.Ok : running ? DiagStatus.Fail : DiagStatus.Skipped,
            portDetail,
            portOpen
                ? "Something (the core) is listening on the local proxy port."
                : running
                    ? "The core claims to run but its local port is dead — restart the core / check its log."
                    : "Core is stopped, so the local port is expected to be closed."));

        if (!portOpen)
        {
            report(new DiagCheckResult(
                "proxy-fetch", DiagGroups.Proxy, "Real fetch through the proxy", DiagStatus.Skipped,
                "Local port closed.", "Start the core (power button) and re-run to test the tunnel."));
            return;
        }

        var ipUrl = config.SpeedTestItem.IPAPIUrl.IsNotEmpty()
            ? config.SpeedTestItem.IPAPIUrl
            : "https://api.ipify.org?format=json";
        var pingUrl = config.SpeedTestItem.SpeedPingTestUrl;

        var proxyIpTask = FetchExitIpAsync(ipUrl, new WebProxy($"http://127.0.0.1:{port}"), ct);
        var directIpTask = FetchExitIpAsync(ipUrl, null, ct);
        var pingTask = pingUrl.IsNotEmpty()
            ? FetchStatusAsync(pingUrl, new WebProxy($"http://127.0.0.1:{port}"), ct)
            : Task.FromResult<(bool Ok, long Ms, string Detail)>((false, 0, "no ping URL configured"));

        var (proxyIp, proxyIpDetail) = await proxyIpTask.ConfigureAwait(false);
        var (directIp, _) = await directIpTask.ConfigureAwait(false);
        var (pingOk, pingMs, pingDetail) = await pingTask.ConfigureAwait(false);

        var ok = proxyIp != null || pingOk;
        var detail = $"exit IP via proxy: {proxyIp ?? "(failed)"}; direct exit IP: {directIp ?? "(failed)"}; "
            + $"fetch {pingDetail}" + (pingOk ? $" in {pingMs} ms" : string.Empty)
            + (proxyIpDetail.IsNotEmpty() ? $"; {proxyIpDetail}" : string.Empty);
        string verdict;
        if (proxyIp != null && directIp != null && proxyIp == directIp
            && !config.TunModeItem.EnableTun)
        {
            verdict = "Traffic through the proxy exits from the same IP as direct traffic — "
                + "the selected config may be routing everything direct, or the 'server' is not tunnelling.";
        }
        else if (ok)
        {
            verdict = "Real HTTP traffic passes through the local proxy"
                + (proxyIp != null ? $" and exits at {proxyIp}." : ".");
        }
        else
        {
            verdict = "The local port accepts connections but no real traffic passes — "
                + "the selected server/core config is failing (dead server, blocked protocol, or bad routing).";
        }
        report(new DiagCheckResult(
            "proxy-fetch", DiagGroups.Proxy, "Real fetch through the proxy + exit IP",
            ok ? DiagStatus.Ok : DiagStatus.Fail, detail, verdict));
    }

    private static async Task<(string? Ip, string Detail)> FetchExitIpAsync(string url, IWebProxy? proxy, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(FetchTimeout);
            using var client = new HttpClient(new SocketsHttpHandler
            {
                Proxy = proxy,
                UseProxy = proxy != null,
            })
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            var body = await client.GetStringAsync(url, timeout.Token).ConfigureAwait(false);
            return (ParseExitIp(body), string.Empty);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, $"exit-IP fetch {(proxy == null ? "direct" : "via proxy")} failed: {ex.GetType().Name}");
        }
    }

    /// <summary>Extract an IP from an IP-API JSON body or plain text; pure.</summary>
    public static string? ParseExitIp(string body)
    {
        var trimmed = body.Trim();
        if (IPAddress.TryParse(trimmed, out var plain))
        {
            return plain.ToString();
        }
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            foreach (var field in new[] { "ip", "clientIp", "ip_addr", "query" })
            {
                if (doc.RootElement.TryGetProperty(field, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && IPAddress.TryParse(value.GetString(), out var ip))
                {
                    return ip.ToString();
                }
            }
        }
        catch
        {
            // not JSON
        }
        return null;
    }

    private static async Task<(bool Ok, long Ms, string Detail)> FetchStatusAsync(string url, IWebProxy proxy, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(FetchTimeout);
            using var client = new HttpClient(new SocketsHttpHandler { Proxy = proxy, UseProxy = true })
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            var timer = Stopwatch.StartNew();
            using var response = await client.GetAsync(url, timeout.Token).ConfigureAwait(false);
            return (true, timer.ElapsedMilliseconds, $"{url} -> HTTP {(int)response.StatusCode}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, 0, $"{url} failed ({ex.GetType().Name})");
        }
    }
}
