namespace ServiceLib.Services.PerApp;

// SaeidN S17: Per-App toggle without a core restart.
//
// With TUN on and a non-empty app list, the generated Xray config always
// carries the Per-App process rule, pointing at the "perapp-balancer"
// balancer instead of straight at "direct", plus a loopback RoutingService
// API (simplified ApiObject). The balancer's own pick is always proxy-side
// (selector "proxy" on generated configs; a no-match selector with the
// proxy outbound as fallbackTag on Custom configs), so the state before
// any override is applied — every core start, until the initial override
// lands — routes the listed apps through the tunnel, never direct. The
// toggle then only flips the balancer override through the bundled core:
//
//   p-xray-p api bo --server=127.0.0.1:<port> -timeout=1 -b perapp-balancer direct
//   p-xray-p api bo --server=127.0.0.1:<port> -timeout=1 -b perapp-balancer -r
//
// (Xray main/commands/all/api/balancer_override.go; the override is
// in-memory only, so it is re-applied after every core start.)
public static class PerAppHotToggle
{
    public enum ToggleAction
    {
        /// <summary>Flip the balancer override; no disconnect.</summary>
        Hot,

        /// <summary>Regenerate + restart the core (old behaviour).</summary>
        Reload,

        /// <summary>Nothing to apply now; the saved state applies later.</summary>
        None,
    }

    /// <summary>What the running config offers for a hot toggle.</summary>
    public sealed record Endpoint(string Server, string ProxyFallbackTag, List<string> Apps);

    /// <summary>
    /// Decide how a Per-App toggle applies. Pure, so the matrix is unit
    /// tested: hot only for a running Xray core with TUN on, a non-empty
    /// list, and a generated config that already carries the balancer+API
    /// for exactly this app list; sing-box/mihomo/Concord/v2fly and a
    /// stale config reload; TUN off or an empty list needs nothing now.
    /// </summary>
    public static ToggleAction Decide(bool coreRunning, bool tunEnabled, ECoreType runningCoreType,
        IReadOnlyList<string>? apps, Endpoint? endpoint)
    {
        if (!tunEnabled || apps is not { Count: > 0 })
        {
            return ToggleAction.None;
        }
        if (!coreRunning)
        {
            // Preserve the old path: a reload is a no-op while powered
            // off, and restarts a core that died while powered on.
            return ToggleAction.Reload;
        }
        if (runningCoreType != ECoreType.Xray || endpoint == null)
        {
            return ToggleAction.Reload;
        }
        var wanted = apps.Where(t => t.IsNotEmpty()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return wanted.SetEquals(endpoint.Apps) ? ToggleAction.Hot : ToggleAction.Reload;
    }

    public static List<string> BuildArguments(string server, bool enabled) =>
    [
        "api", "bo",
        $"--server={server}",
        "-timeout=1",
        "-b", Global.PerAppBalancerTag,
        enabled ? Global.DirectTag : "-r",
    ];

    /// <summary>
    /// Read the hot-toggle endpoint out of a generated config: the API
    /// listen address, the balancer's proxy fallback, and the process
    /// list its rule carries. Null when the config has no Per-App
    /// balancer/API (TUN off, empty list, sing-box, unsafe Custom, or a
    /// config generated before S17).
    /// </summary>
    public static Endpoint? TryParseConfig(string? configContent)
    {
        try
        {
            if (JsonUtils.ParseJson(configContent) is not JsonObject root)
            {
                return null;
            }
            var api = Get(root, "api") as JsonObject;
            var server = Str(api, "listen");
            var services = Get(api, "services") as JsonArray;
            if (server.IsNullOrEmpty()
                || services == null
                || !services.Any(t => SafeString(t) == "RoutingService"))
            {
                return null;
            }
            var routing = Get(root, "routing") as JsonObject;
            var balancer = (Get(routing, "balancers") as JsonArray)?
                .OfType<JsonObject>()
                .FirstOrDefault(t => Str(t, "tag") == Global.PerAppBalancerTag);
            var fallback = Str(balancer, "fallbackTag");
            if (fallback.IsNullOrEmpty())
            {
                return null;
            }
            var outboundTags = (Get(root, "outbounds") as JsonArray)?
                .OfType<JsonObject>()
                .Select(t => Str(t, "tag"))
                .Where(t => t.IsNotEmpty())
                .ToHashSet(StringComparer.Ordinal) ?? [];
            if (!outboundTags.Contains(Global.DirectTag) || !outboundTags.Contains(fallback))
            {
                return null;
            }
            var rule = (Get(routing, "rules") as JsonArray)?
                .OfType<JsonObject>()
                .FirstOrDefault(t => Str(t, "balancerTag") == Global.PerAppBalancerTag);
            var apps = (Get(rule, "process") as JsonArray)?
                .Select(SafeString)
                .Where(t => t.IsNotEmpty())
                .Select(t => t!)
                .ToList();
            return apps is { Count: > 0 } ? new Endpoint(server, fallback, apps) : null;
        }
        catch (Exception ex)
        {
            Logging.SaveLog("PerAppHotToggle.TryParseConfig", ex);
            return null;
        }
    }

    public static Endpoint? TryReadRunningConfig(string? configPath = null)
    {
        try
        {
            var path = configPath ?? Utils.GetBinConfigPath(Global.CoreConfigFileName);
            return File.Exists(path) ? TryParseConfig(File.ReadAllText(path)) : null;
        }
        catch (Exception ex)
        {
            Logging.SaveLog("PerAppHotToggle.TryReadRunningConfig", ex);
            return null;
        }
    }

    /// <summary>
    /// Flip the override on the running core. False on any failure; the
    /// caller falls back to a reload. The CLI runs from the same copy the
    /// core runs from (p-xray-p.exe on Windows), never xray.exe itself.
    /// </summary>
    public static async Task<bool> ApplyAsync(bool enabled, Endpoint endpoint,
        Func<List<string>, Task<(int ExitCode, string Output)>>? runner = null)
    {
        try
        {
            var arguments = BuildArguments(endpoint.Server, enabled);
            var (exitCode, output) = runner != null
                ? await runner(arguments)
                : await RunCliAsync(arguments);
            var ok = exitCode == 0;
            Logging.SaveLog(
                $"PerAppHotToggle: {(enabled ? "direct" : "proxy (override removed)")} via {endpoint.Server} " +
                $"-> exit {exitCode}{(output.IsNotEmpty() ? $": {output.Trim()}" : string.Empty)}");
            return ok;
        }
        catch (Exception ex)
        {
            Logging.SaveLog("PerAppHotToggle.ApplyAsync", ex);
            return false;
        }
    }

    /// <summary>
    /// Re-apply the saved state right after a core start (the override is
    /// in-memory only). No balancer/API in the config is a silent no-op.
    /// Retries briefly while the API listener comes up; a failure leaves
    /// the listed apps on the proxy side (the safe side) and is only
    /// logged — never a reload loop.
    /// </summary>
    public static async Task ApplyInitialAsync(bool enabled, string? configPath = null)
    {
        var endpoint = TryReadRunningConfig(configPath);
        if (endpoint == null)
        {
            return;
        }
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (await ApplyAsync(enabled, endpoint))
            {
                return;
            }
            await Task.Delay(200);
        }
        Logging.SaveLog(
            $"PerAppHotToggle: initial override ({(enabled ? "direct" : "proxy")}) could not be applied; " +
            "listed apps stay on the proxy side until the next toggle or reload");
    }

    private static async Task<(int ExitCode, string Output)> RunCliAsync(List<string> arguments)
    {
        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(ECoreType.Xray);
        var exe = CoreInfoManager.Instance.GetCoreRunPath(coreInfo, out var missing);
        if (exe.IsNullOrEmpty() || !File.Exists(exe))
        {
            Logging.SaveLog($"PerAppHotToggle: Xray executable not found ({missing})");
            return (-1, missing);
        }
        var startInfo = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = Utils.GetBinConfigPath(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        using var process = Process.Start(startInfo);
        if (process == null)
        {
            return (-1, "could not start the Xray API command");
        }
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Already gone.
            }
            return (-1, "Xray API command timed out");
        }
        var output = string.Join("\n", new[] { await stdout, await stderr }
            .Where(t => t.IsNotEmpty()));
        return (process.ExitCode, output);
    }

    // Go's encoding/json matches keys case-insensitively; read them that
    // way too (a Custom config's own api object may capitalize keys).
    private static JsonNode? Get(JsonObject? obj, string key)
    {
        if (obj == null)
        {
            return null;
        }
        if (obj.TryGetPropertyValue(key, out var exact))
        {
            return exact;
        }
        foreach (var (name, value) in obj)
        {
            if (name.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }
        return null;
    }

    private static string? Str(JsonObject? obj, string key) => SafeString(Get(obj, key));

    private static string? SafeString(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String
            ? value.GetValue<string>()
            : null;
}
