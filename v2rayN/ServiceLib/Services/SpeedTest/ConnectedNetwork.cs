namespace ServiceLib.Services.SpeedTest;

// SaeidN S33: the connected (underlying, non-tunnel) network label
// recorded with each speed-test result, like the phone: Wi-Fi with
// SSID when readable, Ethernet, Mobile broadband, else Unknown.
// Windows APIs only (NetworkInterface + netsh for the SSID), no new
// permissions; any failure degrades to a plainer label, never throws.
public static class ConnectedNetwork
{
    private static readonly string[] TunnelMarkers =
        ["tun", "wintun", "sing-box", "xray", "wireguard", "tailscale", "tap", "vpn"];

    public static string Detect()
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(t => t.OperationalStatus == OperationalStatus.Up
                            && t.NetworkInterfaceType != NetworkInterfaceType.Loopback
                            && t.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .Select(t => (Interface: t, Props: SafeProps(t)))
                .Where(t => t.Props != null
                            && t.Props.GatewayAddresses.Any(g =>
                                g.Address.AddressFamily == AddressFamily.InterNetwork
                                && !g.Address.Equals(IPAddress.Any)))
                .Where(t => !IsTunnelLike(t.Interface))
                .OrderByDescending(t => t.Interface.Speed)
                .ToList();
            var best = candidates.FirstOrDefault().Interface;
            if (best == null)
            {
                return "Unknown";
            }
            var ssid = best.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                ? ReadWifiSsid()
                : null;
            return SpeedTestLogic.NetworkLabel(
                best.NetworkInterfaceType.ToString(), best.Name, ssid);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(ConnectedNetwork), ex);
            return "Unknown";
        }
    }

    private static IPInterfaceProperties? SafeProps(NetworkInterface nic)
    {
        try
        {
            return nic.GetIPProperties();
        }
        catch
        {
            return null;
        }
    }

    private static bool IsTunnelLike(NetworkInterface nic)
    {
        var text = $"{nic.Name} {nic.Description}".ToLowerInvariant();
        return TunnelMarkers.Any(text.Contains);
    }

    // SSID via netsh (no location permission needed on Windows 10/11
    // for the connected SSID in most configurations; when Windows
    // hides it, the label stays plain "Wi-Fi").
    private static string? ReadWifiSsid()
    {
        if (!Utils.IsWindows())
        {
            return null;
        }
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "netsh",
                    Arguments = "wlan show interfaces",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                },
            };
            process.Start();
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(3000))
            {
                try { process.Kill(); } catch { /* already gone */ }
                return null;
            }
            return SpeedTestLogic.ParseNetshSsid(output.GetAwaiter().GetResult());
        }
        catch
        {
            return null;
        }
    }
}
