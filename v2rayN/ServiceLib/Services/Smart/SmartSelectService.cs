namespace ServiceLib.Services.Smart;

// SaeidN S8: runtime half of smart auto-select + Iran preset.
// Candidate testing reuses SpeedtestService's real-ping batch (a real
// HTTP fetch through each candidate via a throwaway core), bounded to
// SmartLogic.MaxCandidates, so 10k+ profiles never all get tested.
public sealed class SmartSelectService
{
    private static readonly Lazy<SmartSelectService> _instance = new(() => new());
    public static SmartSelectService Instance => _instance.Value;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _monitorCts;
    private int _consecutiveFailedChecks;
    private readonly List<DateTime> _switchTimesUtc = [];

    /// <summary>Set by StatusBarViewModel: reload core + refresh menus.</summary>
    public Func<Task>? ReloadAsync { get; set; }

    /// <summary>Set by StatusBarViewModel: show a status line.</summary>
    public Action<string>? StatusChanged { get; set; }

    /// <summary>
    /// SaeidN S11: set by MainWindowViewModel; moves the profiles-grid
    /// highlight/active marker to the winner (smart select and the
    /// auto-fallback switch both come through RunSmartSelectAsync).
    /// </summary>
    public Func<string, Task>? DefaultServerChangedAsync { get; set; }

    private static Config Config => ConfigTextHandler.Config;
    private static SmartItem Smart => Config.SmartItem ??= new SmartItem();

    private void Report(string message)
    {
        Logging.SaveLog($"SmartSelect: {message}");
        NoticeManager.Instance.SendMessageEx(message);
        StatusChanged?.Invoke(message);
    }

    // ---------- Network fingerprint (runtime gathering) ----------

    public static string? CurrentNetworkFingerprint()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                         .Where(t => t.OperationalStatus == OperationalStatus.Up
                                     && t.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            {
                var props = nic.GetIPProperties();
                var gateway = props.GatewayAddresses.FirstOrDefault()?.Address?.ToString();
                var dns = props.DnsAddresses.FirstOrDefault()?.ToString();
                if (gateway.IsNotEmpty() || dns.IsNotEmpty())
                {
                    // SSID is not reliably available cross-platform without
                    // extra APIs; gateway+DNS identify home/office/mobile
                    // hotspot networks well enough.
                    return SmartLogic.NetworkFingerprint(gateway, dns, null, null);
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("SmartSelect fingerprint", ex);
        }
        return null;
    }

    // ---------- Smart select ----------

    /// <summary>
    /// Test the bounded top candidates of the current group (or all
    /// profiles when no group is selected) with a real HTTP fetch through
    /// each, then connect to the best working one.
    /// </summary>
    public async Task<bool> RunSmartSelectAsync(bool excludeCurrent = false)
    {
        if (!await _gate.WaitAsync(0))
        {
            Report(ResUI.MsgSmartBusy);
            return false;
        }
        try
        {
            var profiles = await ConfigDbQuery.ProfileItems(Config.SubIndexId) ?? [];
            // SaeidN S28: Decoy222 configs cannot start on Windows;
            // smart select / auto-fallback never pick or test them.
            profiles = profiles.Where(t => !Decoy222Logic.IsUnsupportedHere(t)).ToList();
            if (profiles.Count == 0)
            {
                Report(ResUI.MsgSmartNoProfiles);
                return false;
            }
            var storedDelays = (await ProfileExManager.Instance.GetProfileExs())
                .GroupBy(t => t.IndexId)
                .ToDictionary(g => g.Key, g => g.First().Delay);
            var fingerprint = CurrentNetworkFingerprint();
            var candidates = SmartLogic.RankCandidates(
                profiles, storedDelays, Smart, DateTime.UtcNow, fingerprint,
                excludeIndexId: excludeCurrent ? Config.IndexId : null);
            if (candidates.Count == 0)
            {
                Report(ResUI.MsgSmartNoProfiles);
                return false;
            }
            var byId = profiles.GroupBy(t => t.IndexId).ToDictionary(g => g.Key, g => g.First());
            var toTest = candidates.Select(c => byId[c.IndexId]).ToList();
            Report(string.Format(ResUI.MsgSmartTesting, toTest.Count));

            var realDelays = new ConcurrentDictionary<string, int>();
            var speedtest = new SpeedtestService(Config, result =>
            {
                if (result.IndexId.IsNotEmpty() && int.TryParse(result.Delay, out var delay))
                {
                    realDelays[result.IndexId] = delay;
                }
                return Task.CompletedTask;
            });
            await speedtest.RunLoop(ESpeedActionType.Realping, toTest);

            var now = DateTime.UtcNow;
            foreach (var candidate in candidates)
            {
                if (realDelays.TryGetValue(candidate.IndexId, out var delay))
                {
                    SmartLogic.RecordResult(Smart, candidate.IndexId, delay, now);
                }
            }

            var winnerId = SmartLogic.PickWinner(
                new Dictionary<string, int>(realDelays),
                excludeCurrent ? null : Config.IndexId);
            if (winnerId == null)
            {
                await ConfigTextHandler.SaveConfig();
                Report(ResUI.MsgSmartNoneWorking);
                return false;
            }

            var winner = byId[winnerId];
            if (fingerprint.IsNotEmpty())
            {
                SmartLogic.RememberNetwork(Smart, fingerprint, winnerId, winner.ConfigType, now);
            }
            await ConfigTextHandler.SetDefaultServerIndex(winnerId);
            await ConfigTextHandler.SaveConfig();
            if (DefaultServerChangedAsync != null)
            {
                await DefaultServerChangedAsync(winnerId);
            }
            if (Config.GuiItem.CoreEnabled)
            {
                if (ReloadAsync != null)
                {
                    await ReloadAsync();
                }
            }
            Report(string.Format(ResUI.MsgSmartConnected, winner.GetSummary(), realDelays[winnerId]));
            return true;
        }
        catch (Exception ex)
        {
            Logging.SaveLog("SmartSelect run", ex);
            Report(ResUI.MsgSmartFailed);
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---------- Automatic fallback monitor ----------

    public void SetMonitorEnabled(bool enabled)
    {
        if (enabled)
        {
            if (_monitorCts != null)
            {
                return;
            }
            _monitorCts = new CancellationTokenSource();
            _ = MonitorLoopAsync(_monitorCts.Token);
        }
        else
        {
            _monitorCts?.Cancel();
            _monitorCts = null;
            _consecutiveFailedChecks = 0;
        }
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        // Light periodic real-traffic check through the local proxy.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                if (!Smart.Enabled || !Config.GuiItem.CoreEnabled || !CoreManager.Instance.IsCoreRunning)
                {
                    _consecutiveFailedChecks = 0;
                    continue;
                }
                var delay = await ConnectionHandler.GetRealPingTime(true, ct);
                if (delay > 0)
                {
                    _consecutiveFailedChecks = 0;
                    continue;
                }
                _consecutiveFailedChecks++;
                var now = DateTime.UtcNow;
                _switchTimesUtc.RemoveAll(t => now - t > TimeSpan.FromHours(1));
                var state = new SmartLogic.FallbackState(
                    Enabled: Smart.Enabled,
                    CoreRunning: CoreManager.Instance.IsCoreRunning,
                    PowerEnabled: Config.GuiItem.CoreEnabled,
                    ConsecutiveFailedChecks: _consecutiveFailedChecks,
                    LastSwitchUtc: _switchTimesUtc.LastOrDefault() is { } last && last != default ? last : null,
                    SwitchesInLastHour: _switchTimesUtc.Count);
                if (!SmartLogic.ShouldFallback(state, now))
                {
                    continue;
                }
                Report(ResUI.MsgSmartFallback);
                if (Config.IndexId.IsNotEmpty())
                {
                    SmartLogic.RecordResult(Smart, Config.IndexId, -1, now);
                }
                _switchTimesUtc.Add(now);
                _consecutiveFailedChecks = 0;
                await RunSmartSelectAsync(excludeCurrent: true);
            }
        }
        catch (OperationCanceledException)
        {
            // monitor turned off
        }
        catch (Exception ex)
        {
            Logging.SaveLog("SmartSelect monitor", ex);
        }
    }

    // ---------- Iran preset ----------

    public async Task ApplyIranPresetAsync()
    {
        var routings = await ConfigDbQuery.RoutingItems() ?? [];
        var preset = routings.FirstOrDefault(t => t.Remarks == SmartLogic.IranPresetRoutingRemarks);
        var active = routings.FirstOrDefault(t => t.IsActive);
        if (active != null && active.Remarks != SmartLogic.IranPresetRoutingRemarks)
        {
            Smart.PreviousRoutingId = active.Id;
        }
        preset ??= new RoutingItem
        {
            Remarks = SmartLogic.IranPresetRoutingRemarks,
            Url = string.Empty,
            Sort = (routings.Count == 0 ? 0 : routings.Max(t => t.Sort)) + 1,
            RuleVersion = RoutingItem.CurrentRuleVersion,
        };
        // (Re)write the rules so an older preset picks up list updates.
        await ConfigDbHandler.AddBatchRoutingRules(
            preset, JsonUtils.Serialize(SmartLogic.BuildIranPresetRules(), false));
        await ConfigDbHandler.SetDefaultRouting(preset);

        Config.SimpleDNSItem ??= ConfigDbHandler.InitBuiltinSimpleDNS();
        SmartLogic.ApplyIranDns(Config.SimpleDNSItem, Smart);
        Smart.IranPresetEnabled = true;
        await ConfigTextHandler.SaveConfig();
        if (ReloadAsync != null)
        {
            await ReloadAsync();
        }

        var current = await ConfigTextHandler.GetDefaultServer();
        if (current != null && !SmartLogic.IranPresetAppliesTo(current.ConfigType, current.CoreType))
        {
            // Honest report: this Custom shape cannot take the preset.
            Report(ResUI.MsgIranPresetCustom);
        }
        else
        {
            Report(ResUI.MsgIranPresetOn);
        }
    }

    /// <summary>S15: create the Global (preset-off) routing set if absent.</summary>
    public async Task<RoutingItem> EnsureGlobalRoutingAsync()
    {
        var routings = await ConfigDbQuery.RoutingItems() ?? [];
        var global = routings.FirstOrDefault(SmartLogic.IsGlobalRouting);
        if (global == null)
        {
            global = new RoutingItem
            {
                Remarks = SmartLogic.GlobalRoutingRemarks,
                Url = string.Empty,
                Sort = (routings.Count == 0 ? 0 : routings.Max(t => t.Sort)) + 1,
                RuleVersion = RoutingItem.CurrentRuleVersion,
            };
            await ConfigDbHandler.AddBatchRoutingRules(
                global, JsonUtils.Serialize(SmartLogic.BuildGlobalRules(), false));
        }
        return global;
    }

    public async Task RemoveIranPresetAsync()
    {
        // S15: preset OFF = Global routing, always. A restored backup may
        // have no PreviousRoutingId (S14 left the preset active), and the
        // phone SaeidNG set is Iran-direct too, so neither is an off-state.
        var previous = await EnsureGlobalRoutingAsync();
        if (previous != null)
        {
            await ConfigDbHandler.SetDefaultRouting(previous);
        }
        if (Config.SimpleDNSItem != null)
        {
            SmartLogic.RestoreIranDns(Config.SimpleDNSItem, Smart);
        }
        Smart.IranPresetEnabled = false;
        Smart.PreviousRoutingId = null;
        await ConfigTextHandler.SaveConfig();
        if (ReloadAsync != null)
        {
            await ReloadAsync();
        }
        Report(previous != null ? ResUI.MsgIranPresetOff : ResUI.MsgIranPresetOffNoPrevious);
    }
}
