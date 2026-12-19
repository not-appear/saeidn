namespace ServiceLib.Services;

// SaeidN: a core can outlive the GUI — the user end-tasks SaeidN while it
// hangs, the job-object assignment silently failed, or the core came from
// another SaeidN folder — and keep holding the local port (10808). The
// next start, typically the TUN toggle, then dies on bind ("Only one
// usage of each socket address...") while proxy mode seemed fine. Before
// a core starts, leftover cores of ours are terminated and the port is
// verified free; a foreign holder is never killed, the start is refused
// with a message naming it instead of a bind crash.
public static class OrphanCoreReaper
{
    public sealed record PortHolder(int Pid, string? ExePath);

    public enum PortClearOutcome
    {
        Free,
        ReapedOwnCore,
        HeldByForeign,
        StillHeld,
    }

    public sealed record PortClearResult(
        PortClearOutcome Outcome,
        int Port,
        IReadOnlyList<PortHolder> Holders,
        string Message)
    {
        public bool IsFree => Outcome is PortClearOutcome.Free or PortClearOutcome.ReapedOwnCore;
    }

    // Core executables this app ships/runs. On Windows Xray runs from its
    // copy p-xray-p.exe (CoreInfoManager.XrayAliasExeName), which is the
    // name the user sees surviving in Task Manager.
    private static readonly string[] CoreExePrefixes =
        ["p-xray-p", "xray", "v2ray", "sing-box", "mihomo", "concord"];

    private static readonly string[] CoreExeNames =
    [
        "p-xray-p", "xray", "v2ray", "sing-box", "sing-box-client",
        "mihomo", "mihomo-windows-amd64", "mihomo-windows-amd64-v1",
        "mihomo-windows-amd64-compatible", "concord",
    ];

    // bin\<folder>\ layout of the shipped cores (Utils.GetBinPath).
    private static readonly string[] CoreBinFolders =
        ["xray", "v2ray", "sing_box", "sing-box", "mihomo", "concord"];

    private static readonly string[] AppFolderMarkers = ["saeidn", "pattn", "v2rayn"];

    /// <summary>
    /// Whether <paramref name="exePath" /> is one of our cores: a core exe
    /// name AND a SaeidN/PattN/v2rayN folder or the bin\&lt;core&gt;\ layout
    /// in its path. Both halves are required so another app that bundles
    /// e.g. sing-box (ZedSecure) is never terminated. Unknown path = not
    /// ours.
    /// </summary>
    public static bool IsOurCoreProcess(string? exePath)
    {
        if (exePath.IsNullOrEmpty())
        {
            return false;
        }
        var segments = exePath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || !IsCoreExeName(segments[^1]))
        {
            return false;
        }
        for (var i = 0; i < segments.Length - 1; i++)
        {
            var segment = segments[i].ToLowerInvariant();
            if (AppFolderMarkers.Any(marker => segment.Contains(marker)))
            {
                return true;
            }
            if (segment == "bin" && i + 1 < segments.Length - 1
                && CoreBinFolders.Contains(segments[i + 1].ToLowerInvariant()))
            {
                return true;
            }
        }
        return false;
    }

    public static bool IsCoreExeName(string? exeNameOrPath)
    {
        if (exeNameOrPath.IsNullOrEmpty())
        {
            return false;
        }
        var name = exeNameOrPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }
        return CoreExePrefixes.Any(prefix =>
            name.Equals(prefix, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Terminates every leftover core of ours (Windows), except
    /// <paramref name="excludePids" /> (cores this instance still owns)
    /// and this process. Returns the terminated holders.
    /// </summary>
    public static async Task<IReadOnlyList<PortHolder>> ReapLeftoverCoresAsync(
        IReadOnlyCollection<int>? excludePids, Func<string, Task>? log)
    {
        var reaped = new List<PortHolder>();
        if (!OperatingSystem.IsWindows())
        {
            return reaped;
        }
        var excluded = new HashSet<int>(excludePids ?? []) { Environment.ProcessId };
        foreach (var holder in FindOurCoreProcesses().Where(t => !excluded.Contains(t.Pid)))
        {
            if (await TerminateAsync(holder, log, "leftover core"))
            {
                reaped.Add(holder);
            }
        }
        return reaped;
    }

    /// <summary>
    /// Makes sure nothing listens on <paramref name="port" />: leftover
    /// cores of ours holding it are terminated and the port is awaited
    /// free (up to <paramref name="timeout" />). A foreign holder is
    /// reported, never killed. Never silently proceeds into a bind
    /// failure: callers must refuse to start when the result is not free.
    /// </summary>
    public static async Task<PortClearResult> EnsurePortFreeAsync(
        int port,
        IReadOnlyCollection<int>? excludePids,
        Func<string, Task>? log,
        TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        var excluded = new HashSet<int>(excludePids ?? []) { Environment.ProcessId };
        var reapedAny = false;
        var killFailures = new List<PortHolder>();

        while (true)
        {
            var holders = FindPortHolders(port).Where(t => !excluded.Contains(t.Pid)).ToList();
            var ours = holders.Where(t => IsOurCoreProcess(t.ExePath)).ToList();
            var foreign = holders.Where(t => !IsOurCoreProcess(t.ExePath)).ToList();

            foreach (var holder in ours)
            {
                if (await TerminateAsync(holder, log, $"holding port {port}"))
                {
                    reapedAny = true;
                }
                else if (killFailures.All(t => t.Pid != holder.Pid))
                {
                    killFailures.Add(holder);
                }
            }

            if (holders.Count == 0 && IsPortBindable(port))
            {
                return new PortClearResult(
                    reapedAny ? PortClearOutcome.ReapedOwnCore : PortClearOutcome.Free,
                    port, [], string.Empty);
            }

            if (DateTime.UtcNow >= deadline)
            {
                if (foreign.Count > 0)
                {
                    var names = string.Join(", ", foreign.Select(Describe));
                    var message = $"Port {port} is in use by {names}. SaeidN did not stop it. " +
                                  "Close that program (or end it in Task Manager), then try again.";
                    await Report(log, message);
                    return new PortClearResult(PortClearOutcome.HeldByForeign, port, foreign, message);
                }
                var still = holders.Count > 0 ? holders : killFailures;
                var detail = still.Count > 0
                    ? string.Join(", ", still.Select(Describe))
                    : "an unidentified process";
                var stillMessage = $"Port {port} is still in use by {detail} and could not be freed. " +
                                   "End it in Task Manager (run SaeidN as administrator if it refuses), then try again.";
                await Report(log, stillMessage);
                return new PortClearResult(PortClearOutcome.StillHeld, port, still, stillMessage);
            }

            await Task.Delay(100);
        }
    }

    private static string Describe(PortHolder holder) =>
        holder.ExePath.IsNotEmpty()
            ? $"{Path.GetFileName(holder.ExePath)} (PID {holder.Pid}, {holder.ExePath})"
            : $"PID {holder.Pid}";

    private static async Task Report(Func<string, Task>? log, string message)
    {
        Logging.SaveLog($"OrphanCoreReaper: {message}");
        if (log != null)
        {
            await log(message);
        }
    }

    private static async Task<bool> TerminateAsync(PortHolder holder, Func<string, Task>? log, string reason)
    {
        try
        {
            using var process = Process.GetProcessById(holder.Pid);
            if (process.HasExited)
            {
                return true;
            }
            await Report(log,
                $"Terminating leftover core {Describe(holder)} ({reason}) so the new core can start.");
            process.Kill(entireProcessTree: true);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(cts.Token);
            return process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return true; // Already gone.
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"OrphanCoreReaper: could not terminate {Describe(holder)}: {ex.Message}");
            return false;
        }
    }

    private static bool IsPortBindable(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static List<PortHolder> FindOurCoreProcesses()
    {
        var holders = new List<PortHolder>();
        foreach (var name in CoreExeNames)
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(name);
            }
            catch
            {
                continue;
            }
            foreach (var process in processes)
            {
                using (process)
                {
                    var exePath = TryGetExePath(process.Id);
                    if (IsOurCoreProcess(exePath))
                    {
                        holders.Add(new PortHolder(process.Id, exePath));
                    }
                }
            }
        }
        return holders.DistinctBy(t => t.Pid).ToList();
    }

    private static List<PortHolder> FindPortHolders(int port)
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }
        var pids = new HashSet<int>();
        foreach (var (ipv6, udp) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            try
            {
                var table = GetOwnerPidTable(ipv6, udp);
                if (table != null)
                {
                    pids.UnionWith(OwnerPidsForPort(table, ipv6, udp, port));
                }
            }
            catch (Exception ex)
            {
                Logging.SaveLog($"OrphanCoreReaper: port table lookup failed: {ex.Message}");
            }
        }
        return pids.Select(pid => new PortHolder(pid, TryGetExePath(pid))).ToList();
    }

    /// <summary>
    /// Owning PIDs listening/bound on <paramref name="port" /> in a
    /// GetExtendedTcpTable/GetExtendedUdpTable owner-PID table. Pure, so
    /// the row layouts are unit-testable off Windows.
    /// </summary>
    public static IReadOnlyList<int> OwnerPidsForPort(byte[] table, bool ipv6, bool udp, int port)
    {
        var pids = new List<int>();
        if (table.Length < 4)
        {
            return pids;
        }
        var count = BitConverter.ToUInt32(table, 0);
        // Row layouts (iphlpapi): TCP v4 {state, localAddr, localPort,
        // remoteAddr, remotePort, pid}; TCP v6 {localAddr[16], scope,
        // localPort, remoteAddr[16], scope, remotePort, state, pid};
        // UDP v4 {localAddr, localPort, pid}; UDP v6 {localAddr[16],
        // scope, localPort, pid}. Ports are network byte order.
        var (rowSize, portOffset, pidOffset, stateOffset) = (ipv6, udp) switch
        {
            (false, false) => (24, 8, 20, 0),
            (true, false) => (56, 20, 52, 48),
            (false, true) => (12, 4, 8, -1),
            (true, true) => (28, 20, 24, -1),
        };
        const int mibTcpStateListen = 2;
        for (var i = 0; i < count; i++)
        {
            var row = 4 + i * rowSize;
            if (row + rowSize > table.Length)
            {
                break;
            }
            if (stateOffset >= 0 && BitConverter.ToUInt32(table, row + stateOffset) != mibTcpStateListen)
            {
                continue;
            }
            var rawPort = BitConverter.ToUInt32(table, row + portOffset);
            var localPort = (int)(((rawPort & 0xFF) << 8) | ((rawPort >> 8) & 0xFF));
            if (localPort == port)
            {
                pids.Add((int)BitConverter.ToUInt32(table, row + pidOffset));
            }
        }
        return pids;
    }

    private static string? TryGetExePath(int pid)
    {
        if (OperatingSystem.IsWindows())
        {
            var path = QueryFullProcessImageName(pid);
            if (path.IsNotEmpty())
            {
                return path;
            }
        }
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    #region Windows interop

    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidListener = 3;
    private const int UdpTableOwnerPid = 1;
    private const int ErrorInsufficientBuffer = 122;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [SupportedOSPlatform("windows")]
    private static byte[]? GetOwnerPidTable(bool ipv6, bool udp)
    {
        var size = 0;
        var af = ipv6 ? AfInet6 : AfInet;
        var result = udp
            ? GetExtendedUdpTable(null, ref size, false, af, UdpTableOwnerPid, 0)
            : GetExtendedTcpTable(null, ref size, false, af, TcpTableOwnerPidListener, 0);
        if (result != ErrorInsufficientBuffer || size <= 0)
        {
            return null;
        }
        var buffer = new byte[size];
        result = udp
            ? GetExtendedUdpTable(buffer, ref size, false, af, UdpTableOwnerPid, 0)
            : GetExtendedTcpTable(buffer, ref size, false, af, TcpTableOwnerPidListener, 0);
        return result == 0 ? buffer : null;
    }

    [SupportedOSPlatform("windows")]
    private static string? QueryFullProcessImageName(int pid)
    {
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (handle == nint.Zero)
        {
            return null;
        }
        try
        {
            var capacity = 1024;
            var builder = new StringBuilder(capacity);
            return QueryFullProcessImageName(handle, 0, builder, ref capacity)
                ? builder.ToString()
                : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetExtendedTcpTable(
        byte[]? pTcpTable, ref int dwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern int GetExtendedUdpTable(
        byte[]? pUdpTable, ref int dwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(
        nint hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    #endregion Windows interop
}
