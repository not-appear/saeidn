namespace ServiceLib.ViewModels;

public partial class StatusBarViewModel : MyReactiveObject
{
    public Interaction<string, RxVoid> SetClipboardDataInteraction { get; } = new();
    public Interaction<RxVoid, string?> PasswordInputInteraction { get; } = new();
    public Interaction<RxVoid, RxVoid> DispatcherRefreshIconInteraction { get; } = new();
    public EventChannel<bool> SubscriptionsUpdateRequested { get; } = new();
    public EventChannel<bool?> ShowHideWindowRequested { get; } = new();

    private static readonly Lazy<StatusBarViewModel> _instance = new(() => new());
    public static StatusBarViewModel Instance => _instance.Value;

    public EventChannel<RxVoid> ReloadRequested { get; } = new();
    // SaeidN S21: «برو به کانفیگ فعال» — MainWindow routes this to the grid
    public EventChannel<RxVoid> GoToActiveRequested { get; } = new();
    public EventChannel<RxVoid> AddServerViaScanRequested { get; } = new();
    public EventChannel<RxVoid> AddServerViaClipboardRequested { get; } = new();

    #region ObservableCollection

    public BulkObservableCollection<RoutingItem> RoutingItems { get; } = [];

    [Reactive]
    public partial RoutingItem SelectedRouting { get; set; }

    #endregion ObservableCollection

    public ReactiveCommand<RxVoid, RxVoid> AddServerViaClipboardCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddServerViaScanCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SubUpdateCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SubUpdateViaProxyCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> CopyProxyCmdToClipboardCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> NotifyLeftClickCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ShowWindowCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> HideWindowCmd { get; }

    #region System Proxy

    [Reactive]
    public partial bool BlSystemProxyClear { get; set; }

    [Reactive]
    public partial bool BlSystemProxySet { get; set; }

    [Reactive]
    public partial bool BlSystemProxyNothing { get; set; }

    [Reactive]
    public partial bool BlSystemProxyPac { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> SystemProxyClearCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SystemProxySetCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SystemProxyNothingCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SystemProxyPacCmd { get; }

    [Reactive]
    public partial int SystemProxySelected { get; set; }

    [Reactive]
    public partial bool BlSystemProxyPacVisible { get; set; }

    #endregion System Proxy

    #region UI

    [Reactive]
    public partial string InboundDisplay { get; set; }

    [Reactive]
    public partial string InboundLanDisplay { get; set; }

    [Reactive]
    public partial string RunningServerDisplay { get; set; }

    // SaeidN S21: always-visible active config + its subscription, e.g.
    // «کانفیگ فعال: X — اشتراک: Y». He pressed start and could not tell
    // which config was active or which sub it belonged to.
    [Reactive]
    public partial string ActiveConfigText { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> GoToActiveCmd { get; }

    [Reactive]
    public partial string RunningServerToolTipText { get; set; }

    [Reactive]
    public partial string RunningInfoDisplay { get; set; }

    /// <summary>S15: full active-config text for hover (box truncates).</summary>
    [Reactive]
    public partial string RunningInfoToolTipText { get; set; }

    [Reactive]
    public partial string SpeedProxyDisplay { get; set; }

    [Reactive]
    public partial string SpeedDirectDisplay { get; set; }

    [Reactive]
    public partial bool EnableTun { get; set; }

    // SaeidN: per-app bypass toggle on the main page, next to the TUN switch
    [Reactive]
    public partial bool EnablePerApp { get; set; }

    // SaeidN: "Apps (n)" button beside the toggle, opens the app picker
    [Reactive]
    public partial string PerAppAppsText { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> PerAppAppsCmd { get; }

    // SaeidN S23: "Own List (n)" pill toggle (green when on, like the
    // other bottom-bar toggles) + a small edit button beside it. Clicking
    // the pill only switches the list on/off; editing is the pencil.
    [Reactive]
    public partial bool EnableOwnList { get; set; }

    [Reactive]
    public partial string OwnListText { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> OwnListEditCmd { get; }

    // SaeidN S7: network diagnostics window
    public ReactiveCommand<RxVoid, RxVoid> DiagnosticsCmd { get; }

    // SaeidN S8: smart auto-select + Iran preset
    [Reactive]
    public partial bool EnableSmartAuto { get; set; }

    [Reactive]
    public partial bool EnableIranPreset { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> SmartSelectCmd { get; }

    // SaeidN: the circular Enable/Disable power button, like SaeidNG's.
    // IsCoreRunning mirrors the actual core process (polled), never just
    // the last click, so a failed start stays grey.
    [Reactive]
    public partial bool IsCoreRunning { get; set; }

    [Reactive]
    public partial bool IsPowerBusy { get; set; }

    // SaeidN: !IsPowerBusy, as the power command's can-execute source
    [Reactive]
    public partial bool IsPowerIdle { get; set; } = true;

    [Reactive]
    public partial string PowerButtonText { get; set; }

    [Reactive]
    public partial string PowerToolTipText { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> PowerToggleCmd { get; }

    /// <summary>SaeidN: the user's power intent, persisted in the config.</summary>
    public bool IsPowerEnabled => _config.GuiItem.CoreEnabled;

    public enum PowerAction
    {
        None,
        Start,
        Stop,
    }

    public static PowerAction DecidePowerAction(bool coreRunning, bool busy)
        => busy ? PowerAction.None : coreRunning ? PowerAction.Stop : PowerAction.Start;

    [Reactive]
    public partial bool BlIsNonWindows { get; set; }

    #endregion UI

    public StatusBarViewModel()
    {
        _config = ConfigTextHandler.Config;
        SelectedRouting = new();
        RunningServerToolTipText = GetRunningServerToolTipText("-");
        BlSystemProxyPacVisible = Utils.IsWindows();
        BlIsNonWindows = Utils.IsNonWindows();

        if (_config.TunModeItem.EnableTun && AllowEnableTun())
        {
            EnableTun = true;
        }
        else
        {
            _config.TunModeItem.EnableTun = EnableTun = false;
        }

        #region WhenAnyValue && ReactiveCommand

        this.WhenAnyValue(x => x.SelectedRouting)
            .Where(y => y != null && !y.Remarks.IsNullOrEmpty())
            .SubscribeAsync(async _ => await RoutingSelectedChangedAsync());

        SystemProxySelected = (int)_config.SystemProxyItem.SysProxyType;
        this.WhenAnyValue(x => x.SystemProxySelected)
            .Where(y => y >= 0)
            .SubscribeAsync(async _ => await DoSystemProxySelected());

        this.WhenAnyValue(x => x.EnableTun)
            .SubscribeAsync(async _ => await DoEnableTun());

        // SaeidN: per-app bypass toggle
        EnablePerApp = _config.PerAppItem?.Enabled ?? false;
        this.WhenAnyValue(x => x.EnablePerApp)
            .SubscribeAsync(async _ => await DoEnablePerApp());
        RefreshPerAppAppsText();
        PerAppAppsCmd = ReactiveCommand.CreateFromTask(OpenPerAppPickerAsync);
        _config.DirectExceptionsItem ??= new DirectExceptionsItem();
        EnableOwnList = _config.DirectExceptionsItem.Enabled;
        this.WhenAnyValue(x => x.EnableOwnList)
            .SubscribeAsync(async _ => await DoEnableOwnList());
        RefreshOwnListText();
        OwnListEditCmd = ReactiveCommand.CreateFromTask(OpenDirectExceptionsAsync);
        ActiveConfigText = FormatActiveConfigText(null, null);
        GoToActiveCmd = ReactiveCommand.Create(() => GoToActiveRequested.Publish());
        DiagnosticsCmd = ReactiveCommand.CreateFromTask(OpenDiagnosticsAsync);

        // SaeidN S8: smart select button, auto-fallback toggle, Iran preset toggle
        _config.SmartItem ??= new SmartItem();
        SmartSelectService.Instance.ReloadAsync = async () =>
        {
            await RefreshRoutingsMenu();
            await RefreshServersBiz();
            ReloadRequested.Publish();
        };
        SmartSelectService.Instance.StatusChanged = msg => RunningInfoDisplay = msg;
        SmartSelectCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SmartSelectService.Instance.RunSmartSelectAsync();
        });
        EnableSmartAuto = _config.SmartItem.Enabled;
        this.WhenAnyValue(x => x.EnableSmartAuto)
            .SubscribeAsync(async _ => await DoEnableSmartAuto());
        EnableIranPreset = _config.SmartItem.IranPresetEnabled;
        this.WhenAnyValue(x => x.EnableIranPreset)
            .SubscribeAsync(async _ => await DoEnableIranPreset());
        // S15: reconciliation runs inside Init(), before the routing menu
        // is refreshed, so the dropdown can never show the preset routing
        // while the toggle is off (the old fire-and-forget raced Init).
        if (_config.SmartItem.Enabled)
        {
            SmartSelectService.Instance.SetMonitorEnabled(true);
        }

        this.WhenAnyValue(x => x.RunningServerDisplay, x => x.RunningInfoDisplay)
            .Subscribe(_ => RunningInfoToolTipText =
                string.Join("\n", new[] { RunningServerDisplay, RunningInfoDisplay }
                    .Where(t => !string.IsNullOrWhiteSpace(t))));

        // SaeidN: power button. Disabled while a start/stop is in flight;
        // the colour follows the real core process, refreshed every second
        // so a core that dies on its own turns the button grey by itself.
        PowerToggleCmd = ReactiveCommand.CreateFromTask(
            TogglePowerAsync,
            this.WhenAnyValue(x => x.IsPowerIdle));
        this.WhenAnyValue(x => x.IsCoreRunning, x => x.IsPowerBusy)
            .Subscribe(_ => UpdatePowerTexts());
        RefreshPowerState();
        _ = PollCoreRunningAsync();

        CopyProxyCmdToClipboardCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await CopyProxyCmdToClipboard();
        });

        NotifyLeftClickCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            ShowHideWindowRequested.Publish(null);
            await Task.CompletedTask;
        });
        ShowWindowCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            ShowHideWindowRequested.Publish(true);
            await Task.CompletedTask;
        });
        HideWindowCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            ShowHideWindowRequested.Publish(false);
            await Task.CompletedTask;
        });

        AddServerViaClipboardCmd = ReactiveCommand.CreateFromTask(async () =>
            {
                await AddServerViaClipboard();
            });
        AddServerViaScanCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerViaScan();
        });
        SubUpdateCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await UpdateSubscriptionProcess(false);
        });
        SubUpdateViaProxyCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await UpdateSubscriptionProcess(true);
        });

        //System proxy
        SystemProxyClearCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SetListenerType(ESysProxyType.ForcedClear);
        });
        SystemProxySetCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SetListenerType(ESysProxyType.ForcedChange);
        });
        SystemProxyNothingCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SetListenerType(ESysProxyType.Unchanged);
        });
        SystemProxyPacCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SetListenerType(ESysProxyType.Pac);
        });

        #endregion WhenAnyValue && ReactiveCommand

        #region AppEvents

        AppEvents.DispatcherStatisticsRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SubscribeAsync(async result => await UpdateStatistics(result));

        AppEvents.SysProxyChangeRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SubscribeAsync(async result => await SetListenerType(result));

        #endregion AppEvents

        _ = Init();
    }

    private async Task Init()
    {
        await ConfigDbHandler.InitBuiltinRouting();
        await ReconcileIranPresetStateAsync();
        await RefreshRoutingsMenu();
        await InboundDisplayStatus();
        // The view refreshes its icon on initialization; interaction handlers are not registered yet.
        await ChangeSystemProxyAsync(_config.SystemProxyItem.SysProxyType, false);
    }

    private async Task CopyProxyCmdToClipboard()
    {
        var cmd = Utils.IsWindows() ? "set" : "export";
        var address = $"{Global.Loopback}:{AppManager.Instance.GetLocalPort(EInboundProtocol.socks)}";

        var sb = new StringBuilder();
        sb.AppendLine($"{cmd} http_proxy={Global.HttpProtocol}{address}");
        sb.AppendLine($"{cmd} https_proxy={Global.HttpProtocol}{address}");
        sb.AppendLine($"{cmd} all_proxy={Global.Socks5Protocol}{address}");
        sb.AppendLine("");
        sb.AppendLine($"{cmd} HTTP_PROXY={Global.HttpProtocol}{address}");
        sb.AppendLine($"{cmd} HTTPS_PROXY={Global.HttpProtocol}{address}");
        sb.AppendLine($"{cmd} ALL_PROXY={Global.Socks5Protocol}{address}");

        if (Utils.IsWindows())
        {
            // The CMD "set" lines above are harmless in PowerShell, so both shells can use the same clipboard text.
            // Environment variable names are case-insensitive on Windows, so the lowercase names are enough.
            sb.AppendLine("");
            sb.AppendLine($"$env:http_proxy=\"{Global.HttpProtocol}{address}\"");
            sb.AppendLine($"$env:https_proxy=\"{Global.HttpProtocol}{address}\"");
            sb.AppendLine($"$env:all_proxy=\"{Global.Socks5Protocol}{address}\"");
        }

        await SetClipboardDataInteraction.HandleSafe(sb.ToString());
    }

    private async Task AddServerViaClipboard()
    {
        AddServerViaClipboardRequested.Publish();
        await Task.Delay(1000);
    }

    private async Task AddServerViaScan()
    {
        AddServerViaScanRequested.Publish();
        await Task.Delay(1000);
    }

    private async Task UpdateSubscriptionProcess(bool blProxy)
    {
        SubscriptionsUpdateRequested.Publish(blProxy);
        await Task.Delay(1000);
    }

    // SaeidN S21: «کانفیگ فعال: نام — اشتراک: نام اشتراک», always visible.
    public static string FormatActiveConfigText(string? remarks, string? subRemarks)
    {
        if (remarks.IsNullOrEmpty())
        {
            return "کانفیگ فعال: —";
        }
        return subRemarks.IsNullOrEmpty()
            ? $"کانفیگ فعال: {remarks}"
            : $"کانفیگ فعال: {remarks} — اشتراک: {subRemarks}";
    }

    public async Task RefreshServersBiz()
    {
        //display running server
        var running = await ConfigTextHandler.GetDefaultServer();
        if (running != null)
        {
            RunningServerDisplay = running.GetSummary();
            RunningServerToolTipText = GetRunningServerToolTipText(RunningServerDisplay);
            var sub = running.Subid.IsNotEmpty()
                ? await ConfigDbQuery.GetSubItem(running.Subid)
                : null;
            ActiveConfigText = FormatActiveConfigText(running.Remarks, sub?.Remarks);
        }
        else
        {
            RunningServerDisplay = ResUI.CheckServerSettings;
            RunningServerToolTipText = GetRunningServerToolTipText(RunningServerDisplay);
            ActiveConfigText = FormatActiveConfigText(null, null);
        }
    }

    private string GetRunningServerToolTipText(string serverInfo)
    {
        return Utils.IsLinux() ? Global.AppName : serverInfo;
    }

    public async Task<AvailabilityCheckResult?> TestServerAvailability()
    {
        var item = await ConfigTextHandler.GetDefaultServer();
        if (item == null)
        {
            return null;
        }

        await TestServerAvailabilitySub(ResUI.Speedtesting);

        // PattN: an Aether core still connecting is waited for within a test's budget, and reported rather than failed
        // when it still connects or is gone by then (critique 20, PattNG measureV2rayDelay)
        if (await AetherCoreManager.Instance.AwaitTestableAsync() is { } aetherNotReady)
        {
            NoticeManager.Instance.SendMessageEx(aetherNotReady);
            await TestServerAvailabilitySub(aetherNotReady);
            return new AvailabilityCheckResult(-1, Global.None);
        }

        var result = await Task.Run(ConnectionHandler.RunAvailabilityCheck);
        var msg = string.Format(ResUI.TestMeOutput, result.Time, result.Ip);

        var ip = result.GetValidIp();
        if (ip.IsNotEmpty())
        {
            ProfileExManager.Instance.SetTestIpInfo(item.IndexId, ip);
        }
        if (result.Time > 0)
        {
            ProfileExManager.Instance.SetTestDelay(item.IndexId, result.Time);
        }

        NoticeManager.Instance.SendMessageEx(msg);
        await TestServerAvailabilitySub(msg);
        return result;
    }

    private async Task TestServerAvailabilitySub(string msg)
    {
        RxSchedulers.MainThreadScheduler.Schedule(() =>
        {
            _ = TestServerAvailabilityResult(msg);
        });
        await Task.CompletedTask;
    }

    public async Task TestServerAvailabilityResult(string msg)
    {
        RunningInfoDisplay = msg;
        await Task.CompletedTask;
    }

    #region System proxy and Routings

    private async Task SetListenerType(ESysProxyType type)
    {
        if (_config.SystemProxyItem.SysProxyType == type)
        {
            return;
        }
        _config.SystemProxyItem.SysProxyType = type;
        await ChangeSystemProxyAsync(type, true);
        NoticeManager.Instance.SendMessageEx($"{ResUI.TipChangeSystemProxy} - {_config.SystemProxyItem.SysProxyType}");

        SystemProxySelected = (int)_config.SystemProxyItem.SysProxyType;
        await ConfigTextHandler.SaveConfig();
    }

    public async Task ChangeSystemProxyAsync(ESysProxyType type, bool blChange)
    {
        // SaeidN: while powered off, keep the system proxy cleared; the
        // chosen type applies when the power button starts the core again.
        await SysProxyHandler.UpdateSysProxy(_config, !_config.GuiItem.CoreEnabled);

        BlSystemProxyClear = type == ESysProxyType.ForcedClear;
        BlSystemProxySet = type == ESysProxyType.ForcedChange;
        BlSystemProxyNothing = type == ESysProxyType.Unchanged;
        BlSystemProxyPac = type == ESysProxyType.Pac;

        if (blChange)
        {
            await DispatcherRefreshIconInteraction.HandleSafe(RxVoid.Default);
        }
    }

    private bool _refreshingRoutings;

    public async Task RefreshRoutingsMenu()
    {
        var routings = await ConfigDbQuery.RoutingItems() ?? [];

        RoutingItems.ReplaceRange(routings);

        // S15: programmatic selection must not re-enter
        // RoutingSelectedChangedAsync (it flipped the preset flag back on
        // during startup). The toggle is synced from the active routing
        // here instead, so toggle, dropdown and config always agree.
        _refreshingRoutings = true;
        try
        {
            SelectedRouting = routings.FirstOrDefault(t => t.IsActive == true);
            var presetActive = SmartLogic.IsIranPresetRouting(SelectedRouting);
            if (_config.SmartItem != null && _config.SmartItem.IranPresetEnabled != presetActive)
            {
                _config.SmartItem.IranPresetEnabled = presetActive;
            }
            if (EnableIranPreset != presetActive)
            {
                EnableIranPreset = presetActive;
            }
        }
        finally
        {
            _refreshingRoutings = false;
        }
    }

    private async Task RoutingSelectedChangedAsync()
    {
        if (_refreshingRoutings || SelectedRouting == null)
        {
            return;
        }

        var item = await ConfigDbQuery.GetRoutingItem(SelectedRouting?.Id);
        if (item is null)
        {
            return;
        }

        if (await ConfigDbHandler.SetDefaultRouting(item) == 0)
        {
            // S14: keep Iran preset toggle/label in sync with routing choice
            var presetChosen = item.Remarks == SmartLogic.IranPresetRoutingRemarks;
            if (_config.SmartItem.IranPresetEnabled != presetChosen)
            {
                _config.SmartItem.IranPresetEnabled = presetChosen;
                EnableIranPreset = presetChosen;
                await ConfigTextHandler.SaveConfig();
            }
            NoticeManager.Instance.SendMessageEx(ResUI.TipChangeRouting);
            ReloadRequested.Publish();
            await DispatcherRefreshIconInteraction.HandleSafe(RxVoid.Default);
        }
    }

    private async Task DoSystemProxySelected()
    {
        if (_config.SystemProxyItem.SysProxyType == (ESysProxyType)SystemProxySelected)
        {
            return;
        }
        await SetListenerType((ESysProxyType)SystemProxySelected);
    }

    private async Task DoEnableTun()
    {
        if (_config.TunModeItem.EnableTun == EnableTun)
        {
            return;
        }

        _config.TunModeItem.EnableTun = EnableTun;

        if (EnableTun && AllowEnableTun() == false)
        {
            // When running as a non-administrator, reboot to administrator mode
            if (Utils.IsWindows())
            {
                _config.TunModeItem.EnableTun = false;
                await AppManager.Instance.RebootAsAdmin();
                return;
            }
            else
            {
                var password = await PasswordInputInteraction.HandleSafe(RxVoid.Default);
                if (password.IsNullOrEmpty())
                {
                    _config.TunModeItem.EnableTun = false;
                    return;
                }
            }
        }

        await ConfigTextHandler.SaveConfig();
        ReloadRequested.Publish();
    }

    private void RefreshPerAppAppsText()
    {
        PerAppAppsText = $"Apps ({_config.PerAppItem?.Apps?.Count ?? 0})";
    }

    // SaeidN: pick the bypassed apps. S17: the process list lives in the
    // generated rules, so a list change reloads whenever TUN is on (the
    // hot toggle only flips the balancer override); with TUN off the
    // saved list applies at the next TUN-on reload.
    private async Task OpenPerAppPickerAsync()
    {
        var picker = new PerAppPickerViewModel();
        if (await AppManager.Instance.WindowDialog.ShowDialogAsync(picker) == true)
        {
            RefreshPerAppAppsText();
            if (_config.TunModeItem.EnableTun)
            {
                ReloadRequested.Publish();
            }
        }
    }

    private void RefreshOwnListText()
    {
        OwnListText = $"Own List ({DirectExceptionsLogic.StoredCountOf(_config)})";
    }

    // SaeidN S23: Own List on/off. The entries stay saved either way;
    // off only stops the direct-rule injection. Reloads a running core
    // so the change applies at once.
    private async Task DoEnableOwnList()
    {
        _config.DirectExceptionsItem ??= new DirectExceptionsItem();
        if (_config.DirectExceptionsItem.Enabled == EnableOwnList)
        {
            return;
        }
        _config.DirectExceptionsItem.Enabled = EnableOwnList;
        await ConfigTextHandler.SaveConfig();
        if (CoreManager.Instance.IsCoreRunning)
        {
            ReloadRequested.Publish();
        }
    }

    // SaeidN S21: edit the direct-exceptions list; a save reloads the
    // running core so new entries apply immediately in every mode.
    private async Task OpenDirectExceptionsAsync()
    {
        var editor = new DirectExceptionsViewModel();
        if (await AppManager.Instance.WindowDialog.ShowDialogAsync(editor) == true)
        {
            RefreshOwnListText();
            if (CoreManager.Instance.IsCoreRunning)
            {
                ReloadRequested.Publish();
            }
        }
    }

    // SaeidN S8: auto-fallback toggle (default off)
    private async Task DoEnableSmartAuto()
    {
        _config.SmartItem ??= new SmartItem();
        if (_config.SmartItem.Enabled == EnableSmartAuto)
        {
            return;
        }
        _config.SmartItem.Enabled = EnableSmartAuto;
        await ConfigTextHandler.SaveConfig();
        SmartSelectService.Instance.SetMonitorEnabled(EnableSmartAuto);
    }

    // SaeidN S8: one-click Iran preset, reversible
    // SaeidN S14: Iran preset must never look active by default. A restored
    // backup can carry the preset routing set as active (or a stale flag)
    // without the user pressing the toggle in this install. Reconcile once
    // at startup: flag and active routing must agree, and a preset routing
    // that arrived via restore with the flag off is switched back.
    private async Task ReconcileIranPresetStateAsync()
    {
        try
        {
            // S15 exact behaviour, no new controls: preset ON switches
            // routing to the SaeidN Iran-direct set; preset OFF switches
            // to «مستقیم» (default/global, everything via tunnel except
            // private/LAN). The routing menu stays manually selectable
            // (e.g. SaeidNG set); a manual choice wins at startup and
            // only the toggle flag is synced to it. The one inconsistency
            // repaired here: preset routing active while flag is off
            // (restored backup) -> switch to «مستقیم».
            var global = await SmartSelectService.Instance.EnsureGlobalRoutingAsync();
            var routings = await ConfigDbQuery.RoutingItems() ?? [];
            var active = routings.FirstOrDefault(t => t.IsActive);
            if (!_config.SmartItem.IranPresetEnabled && SmartLogic.IsIranPresetRouting(active))
            {
                await ConfigDbHandler.SetDefaultRouting(global);
            }
            else if (_config.SmartItem.IranPresetEnabled && !SmartLogic.IsIranPresetRouting(active))
            {
                _config.SmartItem.IranPresetEnabled = false;
                EnableIranPreset = false;
                await ConfigTextHandler.SaveConfig();
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("ReconcileIranPresetState", ex);
        }
    }

    private async Task DoEnableIranPreset()
    {
        _config.SmartItem ??= new SmartItem();
        if (_config.SmartItem.IranPresetEnabled == EnableIranPreset)
        {
            return;
        }
        if (EnableIranPreset)
        {
            await SmartSelectService.Instance.ApplyIranPresetAsync();
        }
        else
        {
            await SmartSelectService.Instance.RemoveIranPresetAsync();
        }
        await RefreshRoutingsMenu();
    }

    // SaeidN S7: open the diagnostics window (it starts checking on open)
    private async Task OpenDiagnosticsAsync()
    {
        await AppManager.Instance.WindowDialog.ShowDialogAsync(new DiagnosticsViewModel());
    }

    // SaeidN S17: save the per-app bypass switch and apply it without a
    // disconnect when the running Xray config carries the Per-App
    // balancer+API (flip the override); sing-box/mihomo/Concord/v2fly
    // and stale configs reload as before, and with TUN off or an empty
    // list nothing needs applying until TUN comes on.
    private async Task DoEnablePerApp()
    {
        _config.PerAppItem ??= new();
        if (_config.PerAppItem.Enabled == EnablePerApp)
        {
            return;
        }

        _config.PerAppItem.Enabled = EnablePerApp;
        await ConfigTextHandler.SaveConfig();

        var endpoint = PerAppHotToggle.TryReadRunningConfig();
        var action = PerAppHotToggle.Decide(
            CoreManager.Instance.IsCoreRunning,
            _config.TunModeItem.EnableTun,
            AppManager.Instance.RunningCoreType,
            _config.PerAppItem.Apps,
            endpoint);
        switch (action)
        {
            case PerAppHotToggle.ToggleAction.Hot when endpoint != null:
                if (!await PerAppHotToggle.ApplyAsync(EnablePerApp, endpoint))
                {
                    Logging.SaveLog("PerAppHotToggle: hot toggle failed, falling back to reload");
                    ReloadRequested.Publish();
                }
                break;
            case PerAppHotToggle.ToggleAction.Reload:
                ReloadRequested.Publish();
                break;
            case PerAppHotToggle.ToggleAction.None:
                break;
        }
    }

    #region Power (SaeidN)

    private bool _powerBusyStopping;
    private DateTime _powerBusySince;

    /// <summary>
    /// SaeidN: mark a start/stop in flight. MainWindowViewModel.Reload owns
    /// the busy state of a start (it also covers TUN/Per-App/routing
    /// reloads); the stop path below owns its own.
    /// </summary>
    public void SetPowerBusy(bool busy, bool stopping = false)
    {
        RxSchedulers.MainThreadScheduler.Schedule(() =>
        {
            _powerBusyStopping = busy && stopping;
            if (busy && !IsPowerBusy)
            {
                _powerBusySince = DateTime.UtcNow;
            }
            IsPowerBusy = busy;
            IsPowerIdle = !busy;
            UpdatePowerTexts();
        });
    }

    /// <summary>SaeidN: re-read the actual core process state into the button.</summary>
    public void RefreshPowerState()
    {
        var running = CoreManager.Instance.IsCoreRunning;
        RxSchedulers.MainThreadScheduler.Schedule(() =>
        {
            IsCoreRunning = running;
            UpdatePowerTexts();
        });
    }

    private async Task PollCoreRunningAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync())
        {
            if (CoreManager.Instance.IsCoreRunning != IsCoreRunning)
            {
                RefreshPowerState();
            }
        }
    }

    private void UpdatePowerTexts()
    {
        // SaeidN S11: while a reload is in flight but the core is up, the
        // button must still read as ON (green + Disable), not "Starting...".
        PowerButtonText = IsPowerBusy && _powerBusyStopping
            ? ResUI.TbPowerStopping
            : IsCoreRunning
                ? ResUI.TbPowerDisable
                : IsPowerBusy ? ResUI.TbPowerStarting : ResUI.TbPowerEnable;
        PowerToolTipText = IsCoreRunning ? ResUI.TbPowerToolTipOn : ResUI.TbPowerToolTipOff;
    }

    private async Task TogglePowerAsync()
    {
        var action = DecidePowerAction(CoreManager.Instance.IsCoreRunning, IsPowerBusy);
        if (action == PowerAction.None)
        {
            return;
        }

        if (action == PowerAction.Stop)
        {
            // Persist the intent first: from here on, reloads must not
            // restart the core (MainWindowViewModel.Reload checks it).
            _config.GuiItem.CoreEnabled = false;
            await ConfigTextHandler.SaveConfig();
            SetPowerBusy(true, stopping: true);
            try
            {
                await CoreManager.Instance.CoreStop();
                // The system proxy would point at a dead local port and
                // take the whole machine offline; clear it like app exit.
                await SysProxyHandler.UpdateSysProxy(_config, true);
                NoticeManager.Instance.SendMessageEx(ResUI.MsgCoreStopped);
                RunningInfoDisplay = ResUI.MsgCoreStopped;
            }
            finally
            {
                RefreshPowerState();
                SetPowerBusy(false);
            }
            return;
        }

        // Start through the ordinary reload, so TUN, Per-App, routing and
        // the system-proxy setting all apply exactly as on any reload.
        // Reload clears the busy state when it finishes, success or not,
        // and the button colour then shows the real process state.
        _config.GuiItem.CoreEnabled = true;
        await ConfigTextHandler.SaveConfig();
        SetPowerBusy(true);
        ReloadRequested.Publish();
        _ = PowerBusyWatchdogAsync();
    }

    // SaeidN: a start whose reload never runs (or never ends) must not
    // leave the button disabled forever.
    private async Task PowerBusyWatchdogAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(90));
        if (IsPowerBusy && DateTime.UtcNow - _powerBusySince > TimeSpan.FromSeconds(85))
        {
            RefreshPowerState();
            SetPowerBusy(false);
        }
    }

    #endregion Power (SaeidN)

    private bool AllowEnableTun()
    {
        if (Utils.IsWindows())
        {
            return Utils.IsAdministrator();
        }
        else if (Utils.IsLinux())
        {
            return AppManager.Instance.LinuxSudoPwd.IsNotEmpty();
        }
        else if (Utils.IsMacOS())
        {
            return AppManager.Instance.LinuxSudoPwd.IsNotEmpty();
        }
        return false;
    }

    #endregion System proxy and Routings

    #region UI

    public async Task InboundDisplayStatus()
    {
        StringBuilder sb = new();
        sb.Append($"[{EInboundProtocol.mixed}:{AppManager.Instance.GetLocalPort(EInboundProtocol.socks)}");
        if (_config.Inbound.First().SecondLocalPortEnabled)
        {
            sb.Append($",{AppManager.Instance.GetLocalPort(EInboundProtocol.socks2)}");
        }
        sb.Append(']');
        InboundDisplay = $"{ResUI.LabLocal}:{sb}";

        if (_config.Inbound.First().AllowLANConn)
        {
            var lan = _config.Inbound.First().NewPort4LAN
                ? $"[{EInboundProtocol.mixed}:{AppManager.Instance.GetLocalPort(EInboundProtocol.socks3)}]"
                : $"[{EInboundProtocol.mixed}:{AppManager.Instance.GetLocalPort(EInboundProtocol.socks)}]";
            InboundLanDisplay = $"{ResUI.LabLAN}:{lan}";
        }
        else
        {
            InboundLanDisplay = $"{ResUI.LabLAN}:{Global.None}";
        }
        await Task.CompletedTask;
    }

    public async Task UpdateStatistics(ServerSpeedItem update)
    {
        if (!_config.GuiItem.DisplayRealTimeSpeed)
        {
            return;
        }

        try
        {
            if (AppManager.Instance.IsRunningCore(ECoreType.sing_box))
            {
                SpeedProxyDisplay = string.Format(ResUI.SpeedDisplayText, EInboundProtocol.mixed, Utils.HumanFy(update.ProxyUp), Utils.HumanFy(update.ProxyDown));
                SpeedDirectDisplay = string.Empty;
            }
            else
            {
                SpeedProxyDisplay = string.Format(ResUI.SpeedDisplayText, Global.ProxyTag, Utils.HumanFy(update.ProxyUp), Utils.HumanFy(update.ProxyDown));
                SpeedDirectDisplay = string.Format(ResUI.SpeedDisplayText, Global.DirectTag, Utils.HumanFy(update.DirectUp), Utils.HumanFy(update.DirectDown));
            }
        }
        catch
        {
        }
        await Task.CompletedTask;
    }

    #endregion UI
}
