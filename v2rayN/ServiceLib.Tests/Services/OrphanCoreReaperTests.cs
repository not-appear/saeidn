namespace ServiceLib.Tests.Services;

// SaeidN S6: a leftover p-xray-p from an end-tasked GUI held 10808 and
// the TUN toggle died on bind. The reaper must recognise our cores (and
// only ours), parse the Windows owner-PID tables, and refuse — never
// silently proceed — when the port stays held.
public class OrphanCoreReaperTests
{
    [Test]
    [Arguments(@"D:\DL\SaeidN-windows-64_S5\bin\xray\p-xray-p.exe", true)]
    [Arguments(@"D:\DL\SaeidN-windows-64_S3\bin\xray\p-xray-p.exe", true)]
    [Arguments(@"C:\Apps\PattN\bin\sing_box\sing-box.exe", true)]
    [Arguments(@"C:\Apps\v2rayN\bin\xray\xray.exe", true)]
    [Arguments(@"D:\DL\S5\bin\xray\p-xray-p.exe", true)] // renamed folder, bin layout
    [Arguments(@"D:\DL\S5\bin\mihomo\mihomo-windows-amd64-v1.exe", true)]
    [Arguments(@"D:\DL\S5\bin\concord\concord.exe", true)]
    [Arguments(@"D:\DL\SaeidN/p-xray-p.exe", true)] // app folder, no bin
    // Foreign apps bundling a core must never be terminated.
    [Arguments(@"C:\Program Files\ZedSecure\sing-box.exe", false)]
    [Arguments(@"C:\Program Files\ZedSecure\bin\sing-box.exe", false)]
    [Arguments(@"C:\tools\bin\xray.exe", false)]
    [Arguments(@"C:\Windows\System32\svchost.exe", false)]
    [Arguments(@"D:\DL\SaeidN-windows-64_S5\firefox.exe", false)]
    [Arguments(@"D:\DL\SaeidN-windows-64_S5\bin\xray\geoip.dat", false)]
    [Arguments(null, false)]
    [Arguments("", false)]
    public async Task IsOurCoreProcess_OnlyOurCores(string? exePath, bool expected)
    {
        await OrphanCoreReaper.IsOurCoreProcess(exePath).Should().BeEqualTo(expected);
    }

    private static byte[] Table(int rowSize, params (int Row, int Offset, uint Value)[][] rows)
    {
        var table = new byte[4 + rowSize * rows.Length];
        BitConverter.GetBytes((uint)rows.Length).CopyTo(table, 0);
        for (var i = 0; i < rows.Length; i++)
        {
            foreach (var (_, offset, value) in rows[i])
            {
                BitConverter.GetBytes(value).CopyTo(table, 4 + i * rowSize + offset);
            }
        }
        return table;
    }

    private static uint NetworkPort(int port) => (uint)(((port & 0xFF) << 8) | (port >> 8));

    [Test]
    public async Task OwnerPidsForPort_TcpV4_ListenerOnly()
    {
        // Rows: {state, localAddr, localPort, remoteAddr, remotePort, pid}
        var table = Table(24,
            [(0, 0, 2u), (0, 8, NetworkPort(10808)), (0, 20, 4242u)], // LISTEN 10808
            [(0, 0, 5u), (0, 8, NetworkPort(10808)), (0, 20, 777u)], // ESTABLISHED, not a holder
            [(0, 0, 2u), (0, 8, NetworkPort(10809)), (0, 20, 888u)]); // other port

        var pids = OrphanCoreReaper.OwnerPidsForPort(table, ipv6: false, udp: false, 10808);

        await pids.Count.Should().BeEqualTo(1);
        await pids[0].Should().BeEqualTo(4242);
    }

    [Test]
    public async Task OwnerPidsForPort_TcpV6AndUdp()
    {
        // TCP v6 row: port at 20, state at 48, pid at 52.
        var tcp6 = Table(56, [(0, 20, NetworkPort(10808)), (0, 48, 2u), (0, 52, 5151u)]);
        await OrphanCoreReaper.OwnerPidsForPort(tcp6, ipv6: true, udp: false, 10808)[0]
            .Should().BeEqualTo(5151);

        // UDP v4 row: {localAddr, localPort, pid}; UDP v6: port 20, pid 24.
        var udp4 = Table(12, [(0, 4, NetworkPort(10808)), (0, 8, 6161u)]);
        await OrphanCoreReaper.OwnerPidsForPort(udp4, ipv6: false, udp: true, 10808)[0]
            .Should().BeEqualTo(6161);
        var udp6 = Table(28, [(0, 20, NetworkPort(10808)), (0, 24, 7171u)]);
        await OrphanCoreReaper.OwnerPidsForPort(udp6, ipv6: true, udp: true, 10808)[0]
            .Should().BeEqualTo(7171);
    }

    [Test]
    public async Task EnsurePortFree_FreePort_IsFree()
    {
        var port = FreePort();
        var result = await OrphanCoreReaper.EnsurePortFreeAsync(
            port, null, null, TimeSpan.FromMilliseconds(300));

        await result.IsFree.Should().BeTrue();
    }

    [Test]
    public async Task EnsurePortFree_HeldPort_RefusesAndDoesNotKillHolder()
    {
        // The holder is this test process: it must be reported, never
        // terminated, and the result must not claim the port is free.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var messages = new List<string>();
            var result = await OrphanCoreReaper.EnsurePortFreeAsync(
                port, null, message =>
                {
                    messages.Add(message);
                    return Task.CompletedTask;
                }, TimeSpan.FromMilliseconds(300));

            await result.IsFree.Should().BeFalse();
            await result.Message.Contains(port.ToString()).Should().BeTrue();
            await messages.Count.Should().BeGreaterThan(0);
            // Still listening: the holder was not killed.
            await listener.Server.IsBound.Should().BeTrue();
        }
        finally
        {
            listener.Stop();
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
