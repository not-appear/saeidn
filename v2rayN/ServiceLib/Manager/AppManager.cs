namespace ServiceLib.Manager;

public sealed class AppManager
{
    #region Property

    private static readonly Lazy<AppManager> _instance = new(() => new());
    private static Config CurrentConfig => ConfigState.Instance.Current;
    private int? _statePort;
    private int? _statePort2;
    public static AppManager Instance => _instance.Value;
    public IWindowDialog WindowDialog { get; set; } = null!;

    public int StatePort
    {
        get
        {
            _statePort ??= Utils.GetFreePort(GetLocalPort(EInboundProtocol.api));
            return _statePort.Value;
        }
    }

    public int StatePort2
    {
        get
        {
            _statePort2 ??= Utils.GetFreePort(GetLocalPort(EInboundProtocol.api2));
            return _statePort2.Value + (CurrentConfig.TunModeItem.EnableTun ? 1 : 0);
        }
    }

    public string LinuxSudoPwd { get; set; }

    public bool ShowInTaskbar { get; set; }

    public ECoreType RunningCoreType { get; set; }

    public bool IsRunningCore(ECoreType type)
    {
        switch (type)
        {
            case ECoreType.Xray when RunningCoreType is ECoreType.Xray or ECoreType.v2fly or ECoreType.v2fly_v5:
            case ECoreType.sing_box when RunningCoreType is ECoreType.sing_box or ECoreType.mihomo or ECoreType.concord:
                return true;

            default:
                return false;
        }
    }

    public Dictionary<ECoreType, string> LastCheckUpdateResults { get; set; } = new();

    public void SetLastCheckUpdateResult(ECoreType coreType, string result)
    {
        LastCheckUpdateResults[coreType] = result;
    }

    #endregion Property

    #region App

    public bool InitApp()
    {
        if (Utils.HasWritePermission() == false)
        {
            Environment.SetEnvironmentVariable(Global.LocalAppData, "1", EnvironmentVariableTarget.Process);
        }

        Logging.Setup();
        if (ConfigTextHandler.Init() != true)
        {
            return false;
        }
        Thread.CurrentThread.CurrentUICulture = new(CurrentConfig.UiItem.CurrentLanguage);

        //Under Win10
        if (Utils.IsWindows() && Environment.OSVersion.Version.Major < 10)
        {
            Environment.SetEnvironmentVariable("DOTNET_EnableWriteXorExecute", "0", EnvironmentVariableTarget.User);
        }

        SQLiteHelper.Instance.CreateTable<SubItem>();
        // SaeidN S25: subscription categories (CreateTable also adds the
        // SubItem.CategoryId column to a pre-S25 guiNDB.db).
        SQLiteHelper.Instance.CreateTable<SubCategoryItem>();
        SQLiteHelper.Instance.CreateTable<SubCategoryMetaItem>();
        SQLiteHelper.Instance.CreateTable<ProfileItem>();
        // SaeidN: group filtering/counts over 10k+ profiles need this index.
        SQLiteHelper.Instance.Execute("CREATE INDEX IF NOT EXISTS IX_ProfileItem_Subid ON ProfileItem(Subid)");
        SQLiteHelper.Instance.CreateTable<ServerStatItem>();
        SQLiteHelper.Instance.CreateTable<RoutingItem>();
        SQLiteHelper.Instance.CreateTable<ProfileExItem>();
        // SaeidN S32: download+upload speed-test history.
        SQLiteHelper.Instance.CreateTable<SpeedTestHistoryItem>();
        SQLiteHelper.Instance.CreateTable<DNSItem>();
        SQLiteHelper.Instance.CreateTable<FullConfigTemplateItem>();
#pragma warning disable CS0618
        SQLiteHelper.Instance.CreateTable<ProfileGroupItem>();
#pragma warning restore CS0618
        return true;
    }

    public bool InitComponents()
    {
        Logging.SaveLog($"{Global.AppName} start up | {Utils.GetRuntimeInfo()}");
        Logging.LoggingEnabled(CurrentConfig.GuiItem.EnableLog);

        //First determine the port value
        _ = StatePort;
        _ = StatePort2;

        Task.Run(async () => await ConfigDbHandler.MigrateSubItemTypes()).Wait();

        // SaeidN S25: preset subscription categories, seeded once.
        Task.Run(async () => await ConfigDbHandler.EnsureSubCategoriesSeeded()).Wait();

        Task.Run(async () => await ConfigDbHandler.MigrateProfileExtra()).Wait();

        Task.Run(async () => await ConfigDbHandler.MigrateRoutingRuleFinal()).Wait();

        Task.Run(async () => await ConfigDbHandler.MigrateRoutingRuleConditions()).Wait();

        Task.Run(async () => await ConfigTextHandler.MigrateConfigText()).Wait();

        // PattN: once the sources are in the routing settings, the Chocolate4U ones an earlier PattN saved move to FDeghy's fork
        ConfigTextHandler.MigrateIranSources(CurrentConfig.RoutingBasicItem);

        return true;
    }

    public bool Reset()
    {
        _statePort = null;
        _statePort2 = null;
        return true;
    }

    public async Task AppExitAsync(bool needShutdown)
    {
        try
        {
            Logging.SaveLog("AppExitAsync Begin");

            await SysProxyHandler.UpdateSysProxy(CurrentConfig, true);
            AppEvents.AppExitRequested.Publish();
            await Task.Delay(50); //Wait for AppExitRequested to be processed

            await ConfigTextHandler.SaveConfig();
            await ProfileExManager.Instance.SaveTo();
            await StatisticsManager.Instance.SaveTo();
            await CoreManager.Instance.CoreStop();
            // PattN: a scan, latency test or WARP key run of the Aether core still going
            await AetherCoreManager.Instance.StopAllAsync();
            StatisticsManager.Instance.Close();

            Logging.SaveLog("AppExitAsync End");
        }
        catch { }
        finally
        {
            if (needShutdown)
            {
                Shutdown(false);
            }
        }
    }

    public void Shutdown(bool byUser)
    {
        AppEvents.ShutdownRequested.Publish(byUser);
    }

    public async Task RebootAsAdmin()
    {
        ProcUtils.RebootAsAdmin();
        await AppManager.Instance.AppExitAsync(true);
    }

    #endregion App

    #region Config

    public int GetLocalPort(EInboundProtocol protocol)
    {
        var localPort = CurrentConfig.Inbound.FirstOrDefault(t => t.Protocol == nameof(EInboundProtocol.socks))?.LocalPort ?? 10808;
        return localPort + (int)protocol;
    }

    #endregion Config

    #region Core Type

    public List<string> GetShadowsocksSecurities(ProfileItem profileItem)
    {
        var coreType = GetCoreType(profileItem, EConfigType.Shadowsocks);
        switch (coreType)
        {
            case ECoreType.v2fly:
                return Global.SsSecurities;

            case ECoreType.Xray:
                return Global.SsSecuritiesInXray;

            case ECoreType.sing_box:
                return Global.SsSecuritiesInSingbox;
        }
        return Global.SsSecuritiesInSingbox;
    }

    public ECoreType GetCoreType(ProfileItem? profileItem, EConfigType eConfigType)
    {
        return GetCoreChoice(profileItem, eConfigType).Core;
    }

    /// <summary>
    /// SaeidN S10: the core for a profile and why — user pick first, then the
    /// Settings per-protocol pick, then the auto protocol -&gt; core table
    /// (<see cref="CoreRouting" />). An impossible pick (TUIC on Xray, XHTTP
    /// on sing-box) is rerouted instead of failing validation.
    /// </summary>
    public CoreRouting.CoreChoice GetCoreChoice(ProfileItem? profileItem, EConfigType eConfigType)
    {
        // SaeidN S31: a translatable Decoy222 profile cannot run on Xray
        // on Windows at all; sing-box runs it with tls.spoof. This wins
        // over user/Settings picks, which could only fail.
        if (Decoy222Logic.IsSpoofableHere(profileItem))
        {
            return new CoreRouting.CoreChoice(ECoreType.sing_box,
                "Decoy222 SNI spoofing runs on sing-box (tls.spoof) on Windows");
        }
        var item = CurrentConfig.CoreTypeItem?.FirstOrDefault(it => it.ConfigType == eConfigType);
        return CoreRouting.Resolve(profileItem?.CoreType, item?.CoreType, eConfigType,
            profileItem?.GetNetwork());
    }

    #endregion Core Type
}
