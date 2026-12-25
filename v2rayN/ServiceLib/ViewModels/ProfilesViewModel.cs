namespace ServiceLib.ViewModels;

public partial class ProfilesViewModel : MyReactiveObject
{
    public Interaction<string, bool> ShowYesNoInteraction { get; } = new();
    public Interaction<ProfileItem, bool> SaveFileDialogInteraction { get; } = new();
    public Interaction<string, RxVoid> SetClipboardDataInteraction { get; } = new();
    public Interaction<RxVoid, RxVoid> ProfilesFocusInteraction { get; } = new();
    public Interaction<string, RxVoid> ShareServerInteraction { get; } = new();
    public Interaction<RxVoid, RxVoid> DispatcherRefreshServersBizInteraction { get; } = new();
    // SaeidN S11: scroll the (newly) selected row into view after smart
    // select / auto-fallback switches the default server.
    public Interaction<RxVoid, RxVoid> ScrollToSelectedInteraction { get; } = new();
    public Interaction<RxVoid, RxVoid> AdjustMainLvColWidthInteraction { get; } = new();

    public EventChannel<RxVoid> ReloadRequested { get; } = new();
    public EventChannel<RxVoid> RefreshServersRequested { get; } = new();

    #region private prop

    private string _serverFilter = string.Empty;
    private readonly Dictionary<string, bool> _dicHeaderSort = new();
    // SaeidN S19: every grid test run still going. Starting a second
    // test used to overwrite the single service reference, so Stop only
    // cancelled the newest run and the earlier one kept its cores (and
    // the Stop button) alive -- "Stop doesn't stop".
    private readonly ConcurrentDictionary<SpeedtestService, byte> _activeSpeedtestServices = new();
    // SaeidN S13: stop must be authoritative. Each run gets a generation;
    // pressing Stop invalidates it, so queued/in-flight results from the
    // cancelled run are dropped instead of streaming into the grid after
    // the button disappeared (his S12 report). S19: a new run stops the
    // previous one first, Stop cancels every active run and hides the
    // button at once; a run that ends late only clears IsSpeedTesting
    // when its generation is still the current one, so it cannot hide
    // the button of a run started after it.
    private int _speedTestGeneration;
    private string? _pendingSelectIndexId;
    // SaeidN S21: go-to-active switches the group itself and refreshes
    // deterministically; the selection-change subscription must not also
    // fire a coalesced refresh that swaps the list after the scroll.
    private bool _suppressSubChange;
    // SaeidN S29: star button beside the filter box toggles into
    // Favorites and back to the group that was selected before entering
    // it (however Favorites was entered: button or dropdown). The
    // synthetic "All" group has a null/empty id, hence the has-flags.
    private string? _previousSubId;
    private bool _hasPreviousSub;
    private string? _lastSelectedSubId;
    private bool _hasLastSelectedSub;

    // SaeidN: IndexId -> row, rebuilt on each refresh, so speed-test and
    // statistics updates over 10k+ rows are O(1) instead of a linear scan.
    private Dictionary<string, ProfileItemModel> _profileByIndexId = new();

    // SaeidN: generation of the latest profile-list load. Picking groups in
    // quick succession supersedes earlier loads; a superseded load must not
    // swap (and re-render thousands of rows) only to be replaced at once.
    private int _refreshGeneration;

    #endregion private prop

    #region ObservableCollection

    public BulkObservableCollection<ProfileItemModel> ProfileItems { get; } = [];

    public BulkObservableCollection<SubItem> SubItems { get; } = [];

    // SaeidN: pinned groups, shown as chips beside the group selector
    // dropdown so they stay visible however many subs exist.
    public BulkObservableCollection<SubItem> PinnedSubItems { get; } = [];

    // SaeidN S12: true while a delay/real-delay/speed test run is active,
    // so the Stop button shows (upstream only had Esc, undiscoverable).
    [Reactive]
    public partial bool IsSpeedTesting { get; set; }

    [Reactive]
    public partial ProfileItemModel SelectedProfile { get; set; }

    public IList<ProfileItemModel> SelectedProfiles { get; set; }

    [Reactive]
    public partial SubItem SelectedSub { get; set; }

    // SaeidN: the synthetic "All" group cannot be pinned; neither can
    // the synthetic Favorites group (S28) — it is already at the top.
    public bool CanPinSelectedSub => SelectedSub?.Id.IsNotEmpty() == true
                                     && !FavoritesLogic.IsFavoritesGroup(SelectedSub.Id);

    // SaeidN S28: Favorites (and "All") are not subscriptions, so
    // edit/delete subscription do not apply while they are selected.
    public bool CanEditSelectedSub => SelectedSub?.Id.IsNotEmpty() == true
                                      && !FavoritesLogic.IsFavoritesGroup(SelectedSub.Id);

    // SaeidN S28: empty-state hint over the grid, only in Favorites
    // with nothing starred (and no search filter hiding rows).
    [Reactive]
    public partial bool ShowFavoritesEmpty { get; set; }

    // SaeidN S29: star button beside the filter box. Filled star +
    // highlighted button while Favorites is the selected group, hollow
    // star otherwise; the count is the Favorites group count (kept
    // current by RefreshServerCountsAsync / RefreshSubscriptions).
    // Bound from code-behind like SelectedSubCountText: the WPF view's
    // DataContext is never set, so XAML bindings render nothing.
    public bool IsFavoritesSelected => FavoritesLogic.IsFavoritesGroup(SelectedSub?.Id);

    public string FavoritesButtonText
    {
        get
        {
            var count = SubItems
                .FirstOrDefault(t => FavoritesLogic.IsFavoritesGroup(t.Id))
                ?.ServerCount ?? 0;
            return $"{(IsFavoritesSelected ? "★" : "☆")} {count}";
        }
    }

    // SaeidN S20: config count beside the closed subscription box.
    // Bound from code-behind (OneWayBind): the views' DataContext is
    // never set, so the S19 XAML {Binding SelectedSub.ServerCount}
    // silently rendered nothing. Raised on selection change and after
    // every in-place count refresh (sub add/update).
    public string SelectedSubCountText => SelectedSub == null ? string.Empty : $"({SelectedSub.ServerCount})";

    // SaeidN: binding target for the searchable group dropdown. Typing in the
    // dropdown (or filtering its list) can transiently null the control's
    // selection; that must not clear the real selected group.
    public SubItem SelectedSubGroup
    {
        get => SelectedSub;
        set
        {
            if (ShouldAcceptSubSelection(SelectedSub, value))
            {
                SelectedSub = value;
            }
        }
    }

    // SaeidN: what the group dropdown may write back. Typing/filtering can
    // transiently null the combo selection, and the binding/restore paths
    // can re-set the group already selected; accepting either re-notified
    // and re-bound the combo and fed the selection/text/filter loop that
    // hung the app. Only a genuinely different group is accepted.
    public static bool ShouldAcceptSubSelection(SubItem? current, SubItem? value)
        => value != null
            && !ReferenceEquals(value, current)
            && value.Id != current?.Id;

    [Reactive]
    public partial SubItem SelectedMoveToGroup { get; set; }

    [Reactive]
    public partial string ServerFilter { get; set; }

    #endregion ObservableCollection

    #region Menu

    //servers delete
    public ReactiveCommand<RxVoid, RxVoid> EditServerCmd { get; }

    public ReactiveCommand<RxVoid, RxVoid> RemoveServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> RemoveDuplicateServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> RemoveInsecureServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> CopyServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SetDefaultServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ShareServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> GenGroupAllServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> GenGroupRegionServerCmd { get; }

    //servers move
    public ReactiveCommand<RxVoid, RxVoid> MoveTopCmd { get; }

    public ReactiveCommand<RxVoid, RxVoid> MoveUpCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveDownCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveBottomCmd { get; }
    public ReactiveCommand<SubItem, RxVoid> MoveToGroupCmd { get; }

    //servers ping
    public ReactiveCommand<RxVoid, RxVoid> MixedTestServerCmd { get; }

    public ReactiveCommand<RxVoid, RxVoid> TcpingServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> RealPingServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> UdpTestServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SpeedServerCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SortServerResultCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> RemoveInvalidServerResultCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> FastRealPingCmd { get; }

    // SaeidN S9: prune the current group to its best profiles.
    public ReactiveCommand<RxVoid, RxVoid> KeepTop100Cmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> KeepTop200Cmd { get; }

    //servers export
    public ReactiveCommand<RxVoid, RxVoid> Export2ClientConfigCmd { get; }

    public ReactiveCommand<RxVoid, RxVoid> Export2ClientConfigClipboardCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> Export2ShareUrlCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> Export2ShareUrlBase64Cmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> Export2InnerUriCmd { get; }

    public ReactiveCommand<RxVoid, RxVoid> AddSubCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> EditSubCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> DeleteSubCmd { get; }

    // SaeidN: select a group from the pinned chips; pin/unpin a group.
    public ReactiveCommand<SubItem, RxVoid> SelectSubCmd { get; }
    // SaeidN S28: star/unstar the selected config(s).
    public ReactiveCommand<RxVoid, RxVoid> ToggleFavoriteCmd { get; }
    // SaeidN S29: star button beside the filter box: into Favorites,
    // or back to the previous group.
    public ReactiveCommand<RxVoid, RxVoid> ToggleFavoritesGroupCmd { get; }
    public ReactiveCommand<SubItem, RxVoid> TogglePinSubCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> TogglePinSelectedSubCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> StopSpeedtestCmd { get; }

    #endregion Menu

    #region Init

    public ProfilesViewModel()
    {
        _config = ConfigTextHandler.Config;

        #region WhenAnyValue && ReactiveCommand

        var canEditRemove = this.WhenAnyValue(
           x => x.SelectedProfile,
           selectedSource => selectedSource != null && !selectedSource.IndexId.IsNullOrEmpty());

        this.WhenAnyValue(x => x.SelectedSub)
            .DistinctUntilChanged()
            .Subscribe(selected =>
            {
                // SaeidN S29: entering Favorites (button or dropdown)
                // remembers the group left behind, so the star button
                // can return to it. RefreshSubscriptions replacing the
                // selected item with a fresh object of the same id does
                // not overwrite it (Favorites -> Favorites is no entry).
                if (_hasLastSelectedSub
                    && FavoritesLogic.IsFavoritesGroup(selected?.Id)
                    && !FavoritesLogic.IsFavoritesGroup(_lastSelectedSubId))
                {
                    _previousSubId = _lastSelectedSubId;
                    _hasPreviousSub = true;
                }
                if (selected != null)
                {
                    _lastSelectedSubId = selected.Id;
                    _hasLastSelectedSub = true;
                }
                this.RaisePropertyChanged(nameof(SelectedSubGroup));
                this.RaisePropertyChanged(nameof(CanPinSelectedSub));
                this.RaisePropertyChanged(nameof(CanEditSelectedSub));
                this.RaisePropertyChanged(nameof(SelectedSubCountText));
                this.RaisePropertyChanged(nameof(IsFavoritesSelected));
                this.RaisePropertyChanged(nameof(FavoritesButtonText));
                RefreshPinnedActive();
            });
        this.WhenAnyValue(x => x.SelectedSub)
            .DistinctUntilChanged()
            .Where(y => y != null && !y.Remarks.IsNullOrEmpty() && _config.SubIndexId != y.Id
                        && !_suppressSubChange)
            .SubscribeAsync(async _ => await SubSelectedChangedAsync());
        this.WhenAnyValue(x => x.SelectedMoveToGroup)
            .Where(y => y != null && !y.Remarks.IsNullOrEmpty())
            .SubscribeAsync(async _ => await MoveToGroup());

        this.WhenAnyValue(x => x.ServerFilter)
            .Where(y => y != null && _serverFilter != y)
            .SubscribeAsync(async _ => await ServerFilterChanged());

        //servers delete
        EditServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await EditServerAsync();
        }, canEditRemove);
        RemoveServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await RemoveServerAsync();
        }, canEditRemove);
        RemoveDuplicateServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await RemoveDuplicateServer();
        });
        RemoveInsecureServerCmd = ReactiveCommand.CreateFromTask(RemoveInsecureServers);
        CopyServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await CopyServer();
        }, canEditRemove);
        SetDefaultServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SetDefaultServer();
        }, canEditRemove);
        ShareServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ShareServerAsync();
        }, canEditRemove);
        GenGroupAllServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await GenGroupAllServer();
        }, canEditRemove);
        GenGroupRegionServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await GenGroupRegionServer();
        }, canEditRemove);

        //servers move
        MoveTopCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveServer(EMove.Top);
        }, canEditRemove);
        MoveUpCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveServer(EMove.Up);
        }, canEditRemove);
        MoveDownCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveServer(EMove.Down);
        }, canEditRemove);
        MoveBottomCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveServer(EMove.Bottom);
        }, canEditRemove);
        MoveToGroupCmd = ReactiveCommand.CreateFromTask<SubItem>(async sub =>
        {
            SelectedMoveToGroup = sub;
        });

        //servers ping
        FastRealPingCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ServerSpeedtest(ESpeedActionType.FastRealping);
        });
        MixedTestServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ServerSpeedtest(ESpeedActionType.Mixedtest);
        });
        TcpingServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ServerSpeedtest(ESpeedActionType.Tcping);
        }, canEditRemove);
        RealPingServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ServerSpeedtest(ESpeedActionType.Realping);
        }, canEditRemove);
        UdpTestServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ServerSpeedtest(ESpeedActionType.UdpTest);
        }, canEditRemove);
        SpeedServerCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ServerSpeedtest(ESpeedActionType.Speedtest);
        }, canEditRemove);
        SortServerResultCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SortServer(nameof(EServerColName.DelayVal));
        });
        RemoveInvalidServerResultCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await RemoveInvalidServerResult();
        });
        KeepTop100Cmd = ReactiveCommand.CreateFromTask(async () => await KeepTopAsync(100));
        KeepTop200Cmd = ReactiveCommand.CreateFromTask(async () => await KeepTopAsync(200));
        //servers export
        Export2ClientConfigCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await Export2ClientConfigAsync(false);
        }, canEditRemove);
        Export2ClientConfigClipboardCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await Export2ClientConfigAsync(true);
        }, canEditRemove);
        Export2ShareUrlCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await Export2ShareUrlAsync(false);
        }, canEditRemove);
        Export2ShareUrlBase64Cmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await Export2ShareUrlAsync(true);
        }, canEditRemove);
        Export2InnerUriCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await Export2InnerUrlAsync();
        }, canEditRemove);

        //Subscription
        AddSubCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await EditSubAsync(true);
        });
        EditSubCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await EditSubAsync(false);
        });
        DeleteSubCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await DeleteSubAsync();
        });
        SelectSubCmd = ReactiveCommand.Create<SubItem>(sub =>
        {
            if (sub != null)
            {
                SelectedSub = sub;
            }
        });
        TogglePinSubCmd = ReactiveCommand.CreateFromTask<SubItem>(async sub =>
        {
            await TogglePinSubAsync(sub);
        });
        TogglePinSelectedSubCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await TogglePinSubAsync(SelectedSub);
        }, this.WhenAnyValue(x => x.SelectedSub,
            sub => sub?.Id.IsNotEmpty() == true && !FavoritesLogic.IsFavoritesGroup(sub.Id)));
        ToggleFavoriteCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ToggleFavoriteSelectedAsync();
        }, canEditRemove);
        ToggleFavoritesGroupCmd = ReactiveCommand.Create(() => ToggleFavoritesGroup());
        StopSpeedtestCmd = ReactiveCommand.Create(() => ServerSpeedtestStop(),
            this.WhenAnyValue(x => x.IsSpeedTesting));

        #endregion WhenAnyValue && ReactiveCommand

        #region AppEvents

        AppEvents.DispatcherStatisticsRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SubscribeAsync(async result => await UpdateStatistics(result));

        #endregion AppEvents

        _ = Init();
    }

    private async Task Init()
    {
        SelectedProfile = new();
        SelectedSub = new();
        SelectedMoveToGroup = new();

        await RefreshSubscriptions();
        //await RefreshServers();
    }

    #endregion Init

    #region Actions

    private void Reload()
    {
        ReloadRequested.Publish();
    }

    public async Task SetSpeedTestResult(SpeedTestResult result)
    {
        if (result.IndexId.IsNullOrEmpty())
        {
            NoticeManager.Instance.SendMessageEx(result.Delay);
            NoticeManager.Instance.Enqueue(result.Delay);
            return;
        }
        var item = _profileByIndexId.GetValueOrDefault(result.IndexId);
        if (item == null)
        {
            return;
        }

        if (result.Delay.IsNotEmpty())
        {
            item.Delay = result.Delay.ToInt();
            item.DelayVal = result.Delay ?? string.Empty;
        }
        if (result.Speed.IsNotEmpty())
        {
            item.SpeedVal = result.Speed ?? string.Empty;
        }
        if (result.IpInfo.IsNotEmpty())
        {
            item.IpInfo = result.IpInfo ?? string.Empty;
        }
        await Task.CompletedTask;
    }

    public async Task UpdateStatistics(ServerSpeedItem update)
    {
        if (!_config.GuiItem.EnableStatistics
            || (update.ProxyUp + update.ProxyDown) <= 0
            || DateTime.Now.Second % 3 != 0)
        {
            return;
        }

        try
        {
            var item = update.IndexId.IsNotEmpty() ? _profileByIndexId.GetValueOrDefault(update.IndexId) : null;
            if (item != null)
            {
                item.TodayDown = Utils.HumanFy(update.TodayDown);
                item.TodayUp = Utils.HumanFy(update.TodayUp);
                item.TotalDown = Utils.HumanFy(update.TotalDown);
                item.TotalUp = Utils.HumanFy(update.TotalUp);
            }
        }
        catch
        {
        }
        await Task.CompletedTask;
    }

    #endregion Actions

    #region Servers && Groups

    private async Task SubSelectedChangedAsync()
    {
        var selected = SelectedSub;
        var stopwatch = Stopwatch.StartNew();
        Logging.SaveLog($"ProfilesViewModel SubSelectedChanged start id={selected?.Id} remarks={selected?.Remarks}");
        _config.SubIndexId = selected?.Id;

        await RefreshServers();

        // SaeidN: never await the focus interaction here. This runs inside
        // SubscribeAsync, which serializes selection changes; a handler
        // that is slow, throws, or never sets its output would stall every
        // later group pick behind it. Fire it and move on.
        ProfilesFocusInteraction.HandleSafe(RxVoid.Default).Subscribe();
        Logging.SaveLog($"ProfilesViewModel SubSelectedChanged end ms={stopwatch.ElapsedMilliseconds}");
    }

    // SaeidN: pinned groups in subscription order; the synthetic all-groups
    // entry (no id) can never be pinned.
    // SaeidN S26: pinned chips sit in the top bar too, so a hidden
    // category's subs leave the chips as well (still in settings).
    public static List<SubItem> PinnedSubs(IEnumerable<SubItem> subItems)
        => subItems.Where(t => t.Pinned && t.Id.IsNotEmpty()
                               && !FavoritesLogic.IsFavoritesGroup(t.Id)
                               && !t.CategoryHidden).ToList();

    // SaeidN S12: highlight the pinned chip of the selected group.
    private void RefreshPinnedActive()
    {
        foreach (var item in PinnedSubItems)
        {
            item.IsPinnedActive = SelectedSub != null && item.Id == SelectedSub.Id;
        }
    }

    // SaeidN S25: categories for the group selector's context menu.
    public async Task<List<SubCategoryItem>> GetSubCategoriesAsync()
        => await ConfigDbQuery.SubCategories();

    // SaeidN S25: assign a subscription to a category (null = none)
    // from the group selector / pinned chip context menu, then refresh
    // the grouped dropdown in place (selection is preserved by
    // RefreshSubscriptions).
    public async Task AssignSubCategoryAsync(SubItem? sub, string? categoryId)
    {
        if (sub == null || sub.Id.IsNullOrEmpty() || FavoritesLogic.IsFavoritesGroup(sub.Id))
        {
            return;
        }
        if (await ConfigDbHandler.SetSubCategory(sub.Id, categoryId) != 0)
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return;
        }
        await RefreshSubscriptions();
        NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);
    }

    public async Task<string?> CreateAndAssignSubCategoryAsync(SubItem? sub, string? name)
    {
        var result = await ConfigDbHandler.GetOrCreateSubCategory(name);
        if (!result.Ok)
        {
            return result.Error;
        }
        await AssignSubCategoryAsync(sub, result.Category!.Id);
        return null;
    }

    private async Task TogglePinSubAsync(SubItem? sub)
    {
        if (sub == null || sub.Id.IsNullOrEmpty() || FavoritesLogic.IsFavoritesGroup(sub.Id))
        {
            return;
        }
        var pinned = !sub.Pinned;
        if (await ConfigDbHandler.SetSubPinned(sub.Id, pinned) != 0)
        {
            return;
        }
        // SaeidN: update in place. A full RefreshSubscriptions here could
        // reset a just-picked group back to "All".
        sub.Pinned = pinned;
        foreach (var item in SubItems.Where(t => t.Id == sub.Id))
        {
            item.Pinned = pinned;
        }
        PinnedSubItems.ReplaceRange(PinnedSubs(SubItems));
        RefreshPinnedActive();
        this.RaisePropertyChanged(nameof(SelectedSub));
    }

    // SaeidN S29: star button beside the filter box. One click goes to
    // the ★ Favorites group (also still in the dropdown), the next
    // click returns to the group selected before Favorites; when that
    // group is gone (deleted sub) or none is remembered (app started
    // in Favorites), it falls back to "All". Selection goes through
    // SelectedSub, the same path as the dropdown/pinned chips, so
    // connect/delay-test/active-config behaviour is unchanged.
    public void ToggleFavoritesGroup()
    {
        var targetId = FavoritesLogic.ResolveToggleTargetId(
            SelectedSub?.Id, _previousSubId, _hasPreviousSub, SubItems.Select(t => t.Id));
        var target = targetId.IsNotEmpty()
            ? SubItems.FirstOrDefault(t => t.Id == targetId)
            : SubItems.FirstOrDefault(t => t.Id.IsNullOrEmpty());
        if (target == null && FavoritesLogic.IsFavoritesGroup(targetId))
        {
            // Subscriptions not loaded yet: still land in Favorites;
            // RefreshSubscriptions keeps it selected once it runs.
            target = FavoritesLogic.CreateGroupItem();
            SubItems.Insert(Math.Min(1, SubItems.Count), target);
        }
        target ??= SubItems.FirstOrDefault();
        if (target != null && target.Id != SelectedSub?.Id)
        {
            SelectedSub = target;
        }
    }

    // SaeidN S28: star button on a row. The config stays in its own
    // subscription; Favorites is only a view over the flag. Unstarring
    // while looking at Favorites removes the row from this view (the
    // config itself is untouched in its home group).
    public async Task ToggleFavoriteAsync(ProfileItemModel? row)
    {
        if (row == null || row.IndexId.IsNullOrEmpty())
        {
            return;
        }
        await SetFavoriteAsync([row], !row.IsFavorite);
    }

    // S33: star/unstar by id (speed-test Results/History rows);
    // keeps the visible grid row in sync.
    public async Task SetFavoriteByIdAsync(string indexId, bool isFavorite)
    {
        if (indexId.IsNullOrEmpty())
        {
            return;
        }
        if (await ConfigDbHandler.SetProfileFavorite(indexId, isFavorite) != 0)
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return;
        }
        var row = _profileByIndexId.GetValueOrDefault(indexId)
                  ?? ProfileItems.FirstOrDefault(t => t.IndexId == indexId);
        if (row != null)
        {
            row.IsFavorite = isFavorite;
            if (!isFavorite && FavoritesLogic.IsFavoritesGroup(_config.SubIndexId))
            {
                ProfileItems.Remove(row);
                _profileByIndexId.Remove(row.IndexId);
                UpdateFavoritesEmptyState();
            }
        }
        await RefreshServerCountsAsync();
    }

    // Context menu: star every selected config, or unstar them all when
    // every selected config is already starred.
    public async Task ToggleFavoriteSelectedAsync()
    {
        var selected = SelectedProfiles is { Count: > 0 }
            ? SelectedProfiles
            : new List<ProfileItemModel> { SelectedProfile };
        var rows = selected
            .Where(t => t != null && t.IndexId.IsNotEmpty())
            .Distinct()
            .ToList();
        if (rows.Count == 0)
        {
            return;
        }
        await SetFavoriteAsync(rows, rows.Any(t => !t.IsFavorite));
    }

    private async Task SetFavoriteAsync(List<ProfileItemModel> rows, bool isFavorite)
    {
        if (await ConfigDbHandler.SetProfilesFavorite(rows.Select(t => t.IndexId), isFavorite) != 0)
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return;
        }
        foreach (var row in rows)
        {
            row.IsFavorite = isFavorite;
        }
        if (!isFavorite && FavoritesLogic.IsFavoritesGroup(_config.SubIndexId))
        {
            foreach (var row in rows)
            {
                ProfileItems.Remove(row);
                _profileByIndexId.Remove(row.IndexId);
            }
            if (SelectedProfile == null || rows.Contains(SelectedProfile))
            {
                SelectedProfile = ProfileItems.FirstOrDefault() ?? new ProfileItemModel();
            }
        }
        UpdateFavoritesEmptyState();
        // Keep the ★ Favorites count (dropdown + top box) current.
        await RefreshServerCountsAsync();
    }

    private void UpdateFavoritesEmptyState()
    {
        ShowFavoritesEmpty = FavoritesLogic.IsFavoritesGroup(_config.SubIndexId)
                             && ProfileItems.Count == 0
                             && _serverFilter.IsNullOrEmpty();
    }

    private async Task ServerFilterChanged()
    {
        _serverFilter = ServerFilter;
        if (_serverFilter.IsNullOrEmpty())
        {
            await RefreshServers();
        }
    }

    public async Task RefreshServers()
    {
        RefreshServersRequested.Publish();

        // await Task.Delay(200);

        await Task.CompletedTask;
    }

    public async Task RefreshServersBiz()
    {
        // SaeidN: snapshot the inputs, load + join off the UI thread (10k+
        // rows froze the window), then swap the collection on the UI thread.
        // A newer selection supersedes this load: drop its result instead of
        // rendering thousands of rows that are already stale.
        var generation = Interlocked.Increment(ref _refreshGeneration);
        var subId = _config.SubIndexId;
        var filter = _serverFilter;
        var indexId = _config.IndexId;
        var stopwatch = Stopwatch.StartNew();
        Logging.SaveLog($"ProfilesViewModel RefreshServersBiz start gen={generation} subId={subId}");
        var lstModel = await Task.Run(() => GetProfileItemsEx(subId, filter, indexId)).ConfigureAwait(false);
        var loadMs = stopwatch.ElapsedMilliseconds;
        if (generation != Volatile.Read(ref _refreshGeneration))
        {
            Logging.SaveLog($"ProfilesViewModel RefreshServersBiz superseded gen={generation} loadMs={loadMs}");
            return;
        }
        var swapMs = 0L;

        await Signal.FromAsync(async () =>
            {
                if (generation != Volatile.Read(ref _refreshGeneration))
                {
                    return RxVoid.Default;
                }
                ProfileItems.ReplaceRange(lstModel ?? []);
                _profileByIndexId = (lstModel ?? [])
                    .Where(t => t.IndexId.IsNotEmpty())
                    .GroupBy(t => t.IndexId)
                    .ToDictionary(g => g.Key, g => g.First());
                if (lstModel?.Count > 0)
                {
                    ProfileItemModel? selected = null;
                    if (!_pendingSelectIndexId.IsNullOrEmpty())
                    {
                        selected = _profileByIndexId.GetValueOrDefault(_pendingSelectIndexId);
                        _pendingSelectIndexId = null;
                    }
                    selected ??= indexId.IsNotEmpty() ? _profileByIndexId.GetValueOrDefault(indexId) : null;
                    SelectedProfile = selected ?? lstModel.First();
                }
                // SaeidN S28: Favorites empty-state hint follows the swap.
                ShowFavoritesEmpty = FavoritesLogic.IsFavoritesGroup(subId)
                                     && ProfileItems.Count == 0
                                     && filter.IsNullOrEmpty();
                return RxVoid.Default;
            })
            .SubscribeOn(RxSchedulers.MainThreadScheduler)
            .ToTask()
            .ConfigureAwait(false);
        swapMs = stopwatch.ElapsedMilliseconds - loadMs;

        if (generation != Volatile.Read(ref _refreshGeneration))
        {
            Logging.SaveLog($"ProfilesViewModel RefreshServersBiz supersededAfterSwap gen={generation}");
            return;
        }
        // SaeidN S19: keep the group counts current in place. A newly
        // added subscription is created with count 0 and its update only
        // refreshed the profile grid, so the dropdown kept showing 0
        // until restart. Refreshing here covers sub add/update, import,
        // delete and move-to-group, which all end in a server refresh.
        await RefreshServerCountsAsync();

        // SaeidN: one timing line per group switch, so a hang screenshot's
        // log shows exactly which stage (load / UI swap / render) ate the
        // time — or that selection never reached here at all.
        Logging.SaveLog(
            $"ProfilesViewModel RefreshServersBiz done gen={generation} rows={lstModel?.Count ?? 0} loadMs={loadMs} swapWaitMs={swapMs} totalMs={stopwatch.ElapsedMilliseconds}");

        await DispatcherRefreshServersBizInteraction.HandleSafe(RxVoid.Default);
    }

    /// <summary>
    /// SaeidN S11: the default server changed outside the grid (smart
    /// select, auto-fallback). Move the row highlight and the active
    /// marker to it and scroll it into view; when the winner is not in
    /// the group currently shown, refresh the list with it pending.
    /// </summary>
    public async Task SelectDefaultProfileAsync(string? indexId)
    {
        if (indexId.IsNullOrEmpty())
        {
            return;
        }
        var row = _profileByIndexId.GetValueOrDefault(indexId)
                  ?? ProfileItems.FirstOrDefault(t => t.IndexId == indexId);
        if (row == null)
        {
            _pendingSelectIndexId = indexId;
            await RefreshServers();
            return;
        }
        await Signal.FromAsync(async () =>
            {
                foreach (var item in ProfileItems)
                {
                    item.IsActive = item.IndexId == indexId;
                }
                SelectedProfile = row;
                this.RaisePropertyChanged(nameof(SelectedProfile));
                return RxVoid.Default;
            })
            .SubscribeOn(RxSchedulers.MainThreadScheduler)
            .ToTask()
            .ConfigureAwait(false);
        await ScrollToSelectedInteraction.HandleSafe(RxVoid.Default);
    }

    /// <summary>
    /// SaeidN S21: «برو به کانفیگ فعال» — switch to the active config's
    /// subscription (even when another group is on screen), clear any
    /// filter that would hide it, then select + scroll to its row.
    /// </summary>
    public async Task GoToActiveProfileAsync()
    {
        var active = await ConfigTextHandler.GetDefaultServer();
        if (active == null || active.IndexId.IsNullOrEmpty())
        {
            return;
        }
        if (SubItems.Count == 0)
        {
            await RefreshSubscriptions();
        }
        // SaeidN S28: already in Favorites and the active config is
        // starred — stay in Favorites instead of jumping to its home
        // subscription. Otherwise the active config's own group; the
        // synthetic "All" group (first, empty id) when it has no sub or
        // its sub is gone.
        var target = (FavoritesLogic.IsFavoritesGroup(_config.SubIndexId) && active.IsFavorite
                          ? SubItems.FirstOrDefault(t => FavoritesLogic.IsFavoritesGroup(t.Id))
                          : null)
                     ?? (active.Subid.IsNotEmpty()
                          ? SubItems.FirstOrDefault(t => t.Id == active.Subid)
                          : null)
                      ?? SubItems.FirstOrDefault();
        _suppressSubChange = true;
        try
        {
            if (target != null)
            {
                SelectedSub = target;
            }
            _config.SubIndexId = target?.Id;
            // Clear the filter without triggering its refresh subscription.
            _serverFilter = string.Empty;
            if (ServerFilter.IsNotEmpty())
            {
                ServerFilter = string.Empty;
            }
        }
        finally
        {
            _suppressSubChange = false;
        }
        _pendingSelectIndexId = active.IndexId;
        await RefreshServersBiz();
        await SelectDefaultProfileAsync(active.IndexId);
    }

    // SaeidN S19: refill ServerCount on the existing group items (the
    // pinned chips share the same objects) without replacing the
    // collection or touching the selection.
    public async Task RefreshServerCountsAsync()
    {
        var items = SubItems.ToList();
        if (items.Count == 0)
        {
            return;
        }
        await Signal.FromAsync(async () =>
            {
                await ConfigDbQuery.FillServerCounts(items);
                return RxVoid.Default;
            })
            .SubscribeOn(RxSchedulers.MainThreadScheduler)
            .ToTask()
            .ConfigureAwait(false);
        // S20: the selected sub's count beside the box follows the refresh.
        this.RaisePropertyChanged(nameof(SelectedSubCountText));
        // S29: the star button's Favorites count follows it too.
        this.RaisePropertyChanged(nameof(FavoritesButtonText));
    }

    public async Task RefreshSubscriptions()
    {
        var subItems = await ConfigDbQuery.SubItems();
        // SaeidN S28: "All", then the virtual "★ Favorites", then the
        // subscriptions grouped by category.
        subItems.Insert(0, FavoritesLogic.CreateGroupItem());
        // S30: CreateAllGroupItem, not a bare SubItem — the synthetic
        // "All" must carry its headerless top display fields itself
        // (see SubCategoryLogic.CreateAllGroupItem).
        subItems.Insert(0, SubCategoryLogic.CreateAllGroupItem(ResUI.AllGroupServers));

        // SaeidN: per-group server counts for the group selector dropdown.
        await ConfigDbQuery.FillServerCounts(subItems);

        SubItems.ReplaceRange(subItems);

        // SaeidN: pinned chips beside the selector.
        PinnedSubItems.ReplaceRange(PinnedSubs(subItems));
        RefreshPinnedActive();

        // SaeidN: keep the group the user is looking at across a refresh;
        // only fall back to the saved group, then "All", when it is gone.
        SelectedSub = ResolveSelectedSub(subItems, SelectedSub?.Id, _config.SubIndexId);
        this.RaisePropertyChanged(nameof(SelectedSubCountText));
        this.RaisePropertyChanged(nameof(FavoritesButtonText));
    }

    public static SubItem? ResolveSelectedSub(List<SubItem> subItems, string? currentId, string? savedId)
    {
        if (currentId.IsNotEmpty())
        {
            var current = subItems.FirstOrDefault(t => t.Id == currentId);
            if (current != null)
            {
                return current;
            }
        }
        else if (currentId != null)
        {
            // The user is on the synthetic "All" group (empty id): stay there.
            return subItems.FirstOrDefault();
        }
        return (savedId.IsNotEmpty()
                    ? subItems.FirstOrDefault(t => t.Id == savedId)
                    : null) ?? subItems.FirstOrDefault();
    }

    public async Task AdjustMainLvColWidth()
    {
        await AdjustMainLvColWidthInteraction.HandleSafe(RxVoid.Default);
    }

    private async Task<List<ProfileItemModel>?> GetProfileItemsEx(string subid, string filter, string? indexId)
    {
        var lstModel = await ConfigDbQuery.ProfileModels(subid, filter);

        await ConfigTextHandler.SetDefaultServer(lstModel);

        // SaeidN: dictionary lookups instead of joining every ProfileExItem
        // and statistic row against the (possibly 10k+) profile list.
        var dicServerStat = ((_config.GuiItem.EnableStatistics ? StatisticsManager.Instance.ServerStat : null) ?? [])
            .Where(t => t.IndexId.IsNotEmpty())
            .GroupBy(t => t.IndexId).ToDictionary(g => g.Key, g => g.First());
        // S33: "Speed" mark for configs with speed-test history.
        HashSet<string> speedTestedIds;
        try
        {
            speedTestedIds = await SpeedTestHistoryStore.TestedIndexIdsAsync();
        }
        catch
        {
            speedTestedIds = [];
        }
        var dicProfileExs = (await ProfileExManager.Instance.GetProfileExs())
            .Where(t => t.IndexId.IsNotEmpty())
            .GroupBy(t => t.IndexId).ToDictionary(g => g.Key, g => g.First());
        lstModel = lstModel.Select(t =>
        {
            var t22 = t.IndexId.IsNotEmpty() ? dicServerStat.GetValueOrDefault(t.IndexId) : null;
            var t33 = t.IndexId.IsNotEmpty() ? dicProfileExs.GetValueOrDefault(t.IndexId) : null;
            return new ProfileItemModel
            {
                IndexId = t.IndexId,
                ConfigType = t.ConfigType,
                Remarks = t.Remarks,
                Address = t.Address,
                Port = t.Port,
                Network = t.Network,
                StreamSecurity = t.StreamSecurity,
                Subid = t.Subid,
                SubRemarks = t.SubRemarks,
                IsFavorite = t.IsFavorite,
                HasSpeedTest = t.IndexId.IsNotEmpty() && speedTestedIds.Contains(t.IndexId),
                DialMode = t.DialMode,
                // SaeidN S28: Decoy222 badge; Custom configs carry the
                // dialMode inside their file, not the DialMode field.
                IsSpoofable = Decoy222Logic.IsTranslatable(t.ConfigType, t.Network,
                    t.StreamSecurity, t.DialMode),
                IsDecoy222 = !Decoy222Logic.IsTranslatable(t.ConfigType, t.Network,
                                 t.StreamSecurity, t.DialMode)
                             && (Decoy222Logic.IsDecoy222DialMode(t.DialMode)
                                 || (t.ConfigType is EConfigType.Custom or EConfigType.Outbound
                                     && Decoy222Logic.CustomConfigUsesDecoy222(t.Address))),
                IsActive = t.IndexId == indexId,
                Sort = t33?.Sort ?? 0,
                Delay = t33?.Delay ?? 0,
                Speed = t33?.Speed ?? 0,
                DelayVal = t33?.Delay != 0 ? $"{t33?.Delay}" : string.Empty,
                SpeedVal = t33?.Speed > 0 ? $"{t33?.Speed}" : t33?.Message ?? string.Empty,
                IpInfo = t33?.IpInfo ?? string.Empty,
                TodayDown = t22 == null ? "" : Utils.HumanFy(t22.TodayDown),
                TodayUp = t22 == null ? "" : Utils.HumanFy(t22.TodayUp),
                TotalDown = t22 == null ? "" : Utils.HumanFy(t22.TotalDown),
                TotalUp = t22 == null ? "" : Utils.HumanFy(t22.TotalUp)
            };
        }).OrderBy(t => t.Sort).ToList();

        // PattN: an Aether row names its tunnel from the outside in, with the WARP protocol as the editor names it, in
        // the Network column (design 3.8, PattNG serverProtocolDescription); its profiles are read in one batch.
        var aetherRows = lstModel.Where(t => t.ConfigType == EConfigType.Aether).ToList();
        if (aetherRows.Count > 0)
        {
            var aetherProfiles = await ConfigDbQuery.GetProfileItemsByIndexIdsAsMap(aetherRows.Select(t => t.IndexId));
            foreach (var row in aetherRows)
            {
                if (aetherProfiles.TryGetValue(row.IndexId, out var profile))
                {
                    row.Network = AetherCore.Of(profile, AetherPorts.DefaultListenPort).PathLabel(AetherLabels.ProtocolLabel);
                }
            }
        }

        return lstModel;
    }

    #endregion Servers && Groups

    #region Add Servers

    private async Task<List<ProfileItem>?> GetProfileItems(bool latest)
    {
        var lstSelected = new List<ProfileItem>();
        if (SelectedProfiles == null || SelectedProfiles.Count <= 0)
        {
            return null;
        }

        var orderProfiles = SelectedProfiles?.OrderBy(t => t.Sort).ToList();
        if (latest)
        {
            lstSelected.AddRange(await ConfigDbQuery.GetProfileItemsOrderedByIndexIds(orderProfiles.Select(sp => sp?.IndexId)));
        }
        else
        {
            lstSelected = JsonUtils.Deserialize<List<ProfileItem>>(JsonUtils.Serialize(orderProfiles));
        }

        return lstSelected;
    }

    public async Task EditServerAsync()
    {
        if (string.IsNullOrEmpty(SelectedProfile?.IndexId))
        {
            return;
        }
        var item = await ConfigDbQuery.GetProfileItem(SelectedProfile.IndexId);
        if (item is null)
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectServer);
            return;
        }
        var eConfigType = item.ConfigType;

        bool? ret = false;
        if (eConfigType is EConfigType.Custom or EConfigType.Outbound)
        {
            var addServer2ViewModel = new AddServer2ViewModel(item);
            ret = await AppManager.Instance.WindowDialog.ShowDialogAsync(addServer2ViewModel);
        }
        else if (eConfigType.IsGroupType())
        {
            var addGroupServerViewModel = new AddGroupServerViewModel(item);
            ret = await AppManager.Instance.WindowDialog.ShowDialogAsync(addGroupServerViewModel);
        }
        // PattN: an Aether profile opens its own editor (design 3.1)
        else if (eConfigType == EConfigType.Aether)
        {
            var addServerAetherViewModel = new AddServerAetherViewModel(item);
            ret = await AppManager.Instance.WindowDialog.ShowDialogAsync(addServerAetherViewModel);
        }
        else
        {
            var addServerViewModel = new AddServerViewModel(item);
            ret = await AppManager.Instance.WindowDialog.ShowDialogAsync(addServerViewModel);
        }
        if (ret == true)
        {
            await RefreshServers();
            if (item.IndexId == _config.IndexId)
            {
                Reload();
            }
        }
    }

    public async Task RemoveServerAsync()
    {
        var lstSelected = await GetProfileItems(true);
        if (lstSelected == null)
        {
            return;
        }
        if (await ShowYesNoInteraction.HandleSafe(ResUI.RemoveServer) == false)
        {
            return;
        }
        var exists = lstSelected.Exists(t => t.IndexId == _config.IndexId);

        await ConfigDbHandler.RemoveServers(lstSelected);
        NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);
        if (lstSelected.Count == ProfileItems.Count)
        {
            ProfileItems.Clear();
        }
        await RefreshServers();
        if (exists)
        {
            Reload();
        }
    }

    private async Task RemoveDuplicateServer()
    {
        if (await ShowYesNoInteraction.HandleSafe(ResUI.RemoveServer) == false)
        {
            return;
        }

        var tuple = await ConfigDbHandler.DedupServerList(_config.SubIndexId);
        if (tuple.Item1 > 0 || tuple.Item2 > 0)
        {
            await RefreshServers();
            Reload();
        }
        NoticeManager.Instance.Enqueue(string.Format(ResUI.RemoveDuplicateServerResult, tuple.Item1, tuple.Item2));
    }

    private async Task RemoveInsecureServers()
    {
        if (await ShowYesNoInteraction.HandleSafe(ResUI.RemoveServer) == false)
        {
            return;
        }

        var count = await ConfigDbHandler.RemoveInsecureServers(_config.SubIndexId);

        if (count > 0)
        {
            await RefreshServers();
        }
        NoticeManager.Instance.SendMessageAndEnqueue(string.Format(ResUI.MsgRemoveInsecureServerResult, count));
    }

    private async Task CopyServer()
    {
        var lstSelected = await GetProfileItems(false);
        if (lstSelected == null)
        {
            return;
        }
        if (await ConfigDbHandler.CopyServer(lstSelected) == 0)
        {
            await RefreshServers();
            NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);
        }
    }

    public async Task SetDefaultServer()
    {
        if (string.IsNullOrEmpty(SelectedProfile?.IndexId))
        {
            return;
        }
        await SetDefaultServer(SelectedProfile.IndexId);
    }

    public async Task SetDefaultServer(string? indexId)
    {
        if (indexId.IsNullOrEmpty())
        {
            return;
        }
        if (indexId == _config.IndexId)
        {
            return;
        }
        var item = await ConfigDbQuery.GetProfileItem(indexId);
        if (item is null)
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectServer);
            return;
        }

        // SaeidN S28: Decoy222 guard — refuse before changing the
        // default or reloading, so a running core keeps running and no
        // core is started with a config Xray will refuse on Windows.
        // (A group containing a Decoy222 child is caught in Reload,
        // where the generated config is known.)
        if (Decoy222Logic.IsUnsupportedHere(item))
        {
            NoticeManager.Instance.SendMessageAndEnqueue(
                Decoy222Logic.UnsupportedMessage(item.Remarks));
            Logging.SaveLog($"Decoy222 guard: connect refused for {item.Remarks} ({item.IndexId})");
            return;
        }

        // SaeidN S31: translatable Decoy222 connects via sing-box
        // tls.spoof — proxy mode + administrator only; refuse before
        // switching the default so nothing is disturbed.
        if (Decoy222Logic.IsSpoofableHere(item) && _config.TunModeItem.EnableTun)
        {
            NoticeManager.Instance.SendMessageAndEnqueue(Decoy222Logic.TunMessage(item.Remarks));
            Logging.SaveLog($"SNI spoof guard: connect refused with TUN on for {item.Remarks} ({item.IndexId})");
            return;
        }
        if (Decoy222Logic.IsSpoofableHere(item) && !Utils.IsAdministrator())
        {
            NoticeManager.Instance.SendMessageAndEnqueue(Decoy222Logic.AdminMessage(item.Remarks));
            Logging.SaveLog($"SNI spoof guard: connect refused without administrator for {item.Remarks} ({item.IndexId})");
            return;
        }

        if (await ConfigTextHandler.SetDefaultServerIndex(indexId) == 0)
        {
            await RefreshServers();
            Reload();
        }
    }

    public async Task ShareServerAsync()
    {
        var item = await ConfigDbQuery.GetProfileItem(SelectedProfile.IndexId);
        if (item is null)
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectServer);
            return;
        }
        var url = FmtHandler.GetShareUri(item);
        if (url.IsNullOrEmpty())
        {
            return;
        }

        await ShareServerInteraction.HandleSafe(url);
    }

    private async Task GenGroupAllServer()
    {
        var ret = await ConfigDbHandler.AddGroupAllServer(SelectedSub);
        if (ret.Success != true)
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return;
        }
        _pendingSelectIndexId = ret.Data?.ToString();
        await RefreshServers();
    }

    private async Task GenGroupRegionServer()
    {
        var ret = await ConfigDbHandler.AddGroupRegionServer(SelectedSub);
        if (ret.Success != true)
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return;
        }
        var indexIdList = ret.Data as List<string>;
        _pendingSelectIndexId = indexIdList?.FirstOrDefault();
        await RefreshServers();
    }

    public async Task SortServer(string colName)
    {
        if (colName.IsNullOrEmpty())
        {
            return;
        }

        _dicHeaderSort.TryAdd(colName, true);
        _dicHeaderSort.TryGetValue(colName, out var asc);
        if (await ConfigDbHandler.SortServers(_config.SubIndexId, colName, asc) != 0)
        {
            return;
        }
        _dicHeaderSort[colName] = !asc;
        await RefreshServers();
    }

    public async Task RemoveInvalidServerResult()
    {
        var count = await ConfigDbHandler.RemoveInvalidServerResult(_config.SubIndexId);
        await RefreshServers();
        NoticeManager.Instance.Enqueue(string.Format(ResUI.RemoveInvalidServerResultTip, count));
    }

    // SaeidN S9 (item 5): prune the current group to its best N profiles
    // by delay/health. The active profile, the current selection and
    // group/complex containers always survive; a confirm dialog shows
    // exactly how many rows would go before anything is removed.
    public async Task KeepTopAsync(int keepCount)
    {
        var subId = _config.SubIndexId;
        if (subId.IsNullOrEmpty())
        {
            NoticeManager.Instance.Enqueue(ResUI.LvSubscriptionWorkflowSelectNone);
            return;
        }
        var profiles = await ConfigDbQuery.ProfileItems(subId) ?? [];
        if (profiles.Count <= keepCount)
        {
            NoticeManager.Instance.Enqueue(string.Format(ResUI.MsgKeepTopNothing, profiles.Count));
            return;
        }

        var delays = (await ProfileExManager.Instance.GetProfileExs())
            .Where(ex => ex.IndexId.IsNotEmpty())
            .GroupBy(ex => ex.IndexId)
            .ToDictionary(g => g.Key, g => g.First().Delay);
        var health = (_config.SmartItem?.Health ?? [])
            .Where(h => h.IndexId.IsNotEmpty())
            .GroupBy(h => h.IndexId)
            .ToDictionary(g => g.Key, g => g.First());
        var protectedIds = new HashSet<string>();
        if (_config.IndexId.IsNotEmpty())
        {
            protectedIds.Add(_config.IndexId);
        }
        if (SelectedProfile?.IndexId.IsNotEmpty() == true)
        {
            protectedIds.Add(SelectedProfile.IndexId);
        }
        foreach (var selected in SelectedProfiles ?? [])
        {
            if (selected?.IndexId.IsNotEmpty() == true)
            {
                protectedIds.Add(selected.IndexId);
            }
        }

        var now = DateTime.UtcNow;
        var candidates = profiles.Select(profile =>
        {
            var delay = delays.GetValueOrDefault(profile.IndexId, 0);
            var score = SmartLogic.Score(
                new SmartCandidate(profile.IndexId, profile.ConfigType, profile.Remarks,
                    delay, health.GetValueOrDefault(profile.IndexId)),
                now, _config.SmartItem?.UdpBlocked ?? false, null, null);
            return new KeepTopCandidate(
                profile.IndexId,
                delay,
                score,
                // SaeidN S28: starred configs are never pruned by Keep Best.
                protectedIds.Contains(profile.IndexId) || profile.ConfigType.IsComplexType()
                || profile.IsFavorite);
        }).ToList();

        var result = LargeListLogic.KeepTop(candidates, keepCount);
        if (result.RemoveIds.Count == 0)
        {
            NoticeManager.Instance.Enqueue(string.Format(ResUI.MsgKeepTopNothing, profiles.Count));
            return;
        }
        if (await ShowYesNoInteraction.HandleSafe(
                string.Format(ResUI.MsgKeepTopConfirm, result.KeepIds.Count, result.RemoveIds.Count)) == false)
        {
            return;
        }

        var removeSet = result.RemoveIds.ToHashSet();
        var toRemove = profiles.Where(profile => removeSet.Contains(profile.IndexId)).ToList();
        await ConfigDbHandler.RemoveServers(toRemove);
        await RefreshServers();
        NoticeManager.Instance.Enqueue(
            string.Format(ResUI.MsgKeepTopDone, result.KeepIds.Count, result.RemoveIds.Count));
        Logging.SaveLog(
            $"KeepTop sub={subId} keep={result.KeepIds.Count} removed={result.RemoveIds.Count}");
    }

    //move server
    private async Task MoveToGroup()
    {
        var lstSelected = await GetProfileItems(true);
        if (lstSelected == null)
        {
            return;
        }

        await ConfigDbHandler.MoveToGroup(lstSelected, SelectedMoveToGroup.Id);
        NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);

        await RefreshServers();
        SelectedMoveToGroup = null;
        SelectedMoveToGroup = new();
    }

    public async Task MoveServer(EMove eMove)
    {
        var lstProfile = ProfileItems?.Select(t => t.IndexId).ToList() ?? [];
        var index = lstProfile.IndexOf(SelectedProfile.IndexId);
        if (index < 0)
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectServer);
            return;
        }

        if (await ConfigDbHandler.MoveServer(lstProfile, index, eMove) == 0)
        {
            await RefreshServers();
        }
    }

    public async Task MoveServerTo(int startIndex, ProfileItemModel targetItem)
    {
        var targetIndex = ProfileItems.IndexOf(targetItem);
        if (startIndex >= 0 && targetIndex >= 0 && startIndex != targetIndex)
        {
            var lstProfile = ProfileItems?.Select(t => t.IndexId).ToList() ?? [];
            if (await ConfigDbHandler.MoveServer(lstProfile, startIndex, EMove.Position, targetIndex) == 0)
            {
                await RefreshServers();
            }
        }
    }

    public async Task MoveServersTo(
        IReadOnlyList<int> sourceIndices,
        int insertIndex)
    {
        if (sourceIndices.Count == 0 ||
            insertIndex < 0 ||
            insertIndex > ProfileItems.Count)
        {
            return;
        }

        var orderedProfileIds = ProfileItems
            .Select(item => item.IndexId)
            .ToList();

        var result = await ConfigDbHandler.MoveServersTo(
            orderedProfileIds,
            sourceIndices,
            insertIndex);

        if (result == 0)
        {
            await RefreshServers();
        }
    }

    public async Task ServerSpeedtest(ESpeedActionType actionType)
    {
        List<ProfileItem>? lstSelected;
        if (actionType is ESpeedActionType.Mixedtest or ESpeedActionType.FastRealping)
        {
            if (actionType == ESpeedActionType.FastRealping)
            {
                actionType = ESpeedActionType.Realping;
            }

            lstSelected = JsonUtils.Deserialize<List<ProfileItem>>(JsonUtils.Serialize(ProfileItems?.OrderBy(t => t.Sort).ToList()));
        }
        else
        {
            lstSelected = await GetProfileItems(false);
        }

        if (lstSelected is null || lstSelected.Count <= 0)
        {
            return;
        }

        // SaeidN S19: one grid test at a time; a new run stops the old
        // instead of stacking cores Stop could no longer reach.
        ServerSpeedtestStop();

        var generation = Interlocked.Increment(ref _speedTestGeneration);
        var speedtestService = new SpeedtestService(_config, async (SpeedTestResult result) =>
        {
            if (generation != Volatile.Read(ref _speedTestGeneration))
            {
                return; // stopped or superseded run: drop late results
            }
            // SaeidN S9: stream results into the grid in small batches.
            // Scheduling one UI job per finished row over a 2,460-row
            // group floods the dispatcher; rows still fill in live, just
            // ~10x per second instead of thousands of times.
            if (result.IndexId.IsNullOrEmpty())
            {
                RxSchedulers.MainThreadScheduler.Schedule(() =>
                {
                    _ = SetSpeedTestResult(result);
                });
            }
            else
            {
                EnqueueSpeedTestResult(result);
            }
            await Task.CompletedTask;
        });
        // SaeidN S12: surface the run so a Stop button can show; partial
        // results already streamed into the grid are kept on cancel.
        _activeSpeedtestServices.TryAdd(speedtestService, 0);
        IsSpeedTesting = true;
        _ = speedtestService.RunLoop(actionType, lstSelected)
            .ContinueWith(_ =>
            {
                _activeSpeedtestServices.TryRemove(speedtestService, out var _);
                RxSchedulers.MainThreadScheduler.Schedule(() =>
                {
                    if (generation == Volatile.Read(ref _speedTestGeneration))
                    {
                        IsSpeedTesting = false;
                    }
                });
            });
    }

    public void ServerSpeedtestStop()
    {
        // Invalidate the running generation first: no further row updates,
        // then cancel every active run and kill its in-flight test cores.
        // S19: the button hides at once (partial results are kept); the
        // cancelled loops unwind in the background and their late
        // completion cannot hide a newer run's button.
        Interlocked.Increment(ref _speedTestGeneration);
        while (_speedTestQueue.TryDequeue(out _))
        {
        }
        foreach (var service in _activeSpeedtestServices.Keys)
        {
            service.ExitLoop();
        }
        IsSpeedTesting = false;
    }

    private readonly ConcurrentQueue<SpeedTestResult> _speedTestQueue = new();
    private int _speedTestFlushScheduled;

    private void EnqueueSpeedTestResult(SpeedTestResult result)
    {
        _speedTestQueue.Enqueue(result);
        if (Interlocked.Exchange(ref _speedTestFlushScheduled, 1) != 0)
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(100);
            RxSchedulers.MainThreadScheduler.Schedule(() =>
            {
                while (_speedTestQueue.TryDequeue(out var queued))
                {
                    _ = SetSpeedTestResult(queued);
                }
                Interlocked.Exchange(ref _speedTestFlushScheduled, 0);
                // Anything that arrived while draining gets its own flush.
                if (!_speedTestQueue.IsEmpty
                    && Interlocked.Exchange(ref _speedTestFlushScheduled, 1) == 0)
                {
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(100);
                        RxSchedulers.MainThreadScheduler.Schedule(() =>
                        {
                            while (_speedTestQueue.TryDequeue(out var queued))
                            {
                                _ = SetSpeedTestResult(queued);
                            }
                            Interlocked.Exchange(ref _speedTestFlushScheduled, 0);
                        });
                    });
                }
            });
        });
    }

    private async Task Export2ClientConfigAsync(bool blClipboard)
    {
        var item = await ConfigDbQuery.GetProfileItem(SelectedProfile.IndexId);
        if (item is null)
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectServer);
            return;
        }

        var (context, validatorResult) = await CoreConfigContextBuilder.Build(_config, item);
        if (NoticeManager.Instance.NotifyValidatorResult(validatorResult) && !validatorResult.Success)
        {
            return;
        }

        if (blClipboard)
        {
            var result = await CoreConfigHandler.GenerateClientConfig(context, null);
            if (result.Success != true)
            {
                NoticeManager.Instance.Enqueue(result.Msg);
            }
            else
            {
                await SetClipboardDataInteraction.HandleSafe((string)result.Data);
                NoticeManager.Instance.SendMessage(ResUI.OperationSuccess);
            }
        }
        else
        {
            await SaveFileDialogInteraction.HandleSafe(item);
        }
    }

    public async Task Export2ClientConfigResult(string fileName, ProfileItem item)
    {
        if (fileName.IsNullOrEmpty())
        {
            return;
        }
        var (context, validatorResult) = await CoreConfigContextBuilder.Build(_config, item);
        if (NoticeManager.Instance.NotifyValidatorResult(validatorResult) && !validatorResult.Success)
        {
            return;
        }
        var result = await CoreConfigHandler.GenerateClientConfig(context, fileName);
        if (result.Success != true)
        {
            NoticeManager.Instance.Enqueue(result.Msg);
        }
        else
        {
            NoticeManager.Instance.SendMessageAndEnqueue(string.Format(ResUI.SaveClientConfigurationIn, fileName));
        }
    }

    public async Task Export2ShareUrlAsync(bool blEncode)
    {
        var lstSelected = await GetProfileItems(true);
        if (lstSelected == null)
        {
            return;
        }

        StringBuilder sb = new();
        foreach (var it in lstSelected)
        {
            var url = FmtHandler.GetShareUri(it);
            if (url.IsNullOrEmpty())
            {
                continue;
            }
            sb.Append(url);
            sb.AppendLine();
        }
        if (sb.Length > 0)
        {
            if (blEncode)
            {
                await SetClipboardDataInteraction.HandleSafe(Utils.Base64Encode(sb.ToString()));
            }
            else
            {
                await SetClipboardDataInteraction.HandleSafe(sb.ToString());
            }
            NoticeManager.Instance.SendMessage(ResUI.BatchExportURLSuccessfully);
        }
    }

    public async Task Export2InnerUrlAsync()
    {
        var lstSelected = await GetProfileItems(true);
        if (lstSelected == null)
        {
            return;
        }

        var result = string.Empty;

        await Task.Run(() =>
        {
            result = InnerFmt.ToUri(lstSelected);
        });

        if (!result.IsNullOrEmpty())
        {
            await SetClipboardDataInteraction.HandleSafe(result);
            NoticeManager.Instance.SendMessage(ResUI.BatchExportURLSuccessfully);
        }
        else
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
        }
    }

    #endregion Add Servers

    #region Subscription

    private async Task EditSubAsync(bool blNew)
    {
        SubItem item;
        if (blNew)
        {
            item = new();
        }
        else
        {
            item = await ConfigDbQuery.GetSubItem(_config.SubIndexId);
            if (item is null)
            {
                return;
            }
        }
        var subEditViewModel = new SubEditViewModel(item);
        if (await AppManager.Instance.WindowDialog.ShowDialogAsync(subEditViewModel) == true)
        {
            await RefreshSubscriptions();
            await SubSelectedChangedAsync();
        }
    }

    private async Task DeleteSubAsync()
    {
        var item = await ConfigDbQuery.GetSubItem(_config.SubIndexId);
        if (item is null)
        {
            return;
        }

        if (await ShowYesNoInteraction.HandleSafe(ResUI.RemoveServer) == false)
        {
            return;
        }
        await ConfigDbHandler.DeleteSubItem(item.Id);

        await RefreshSubscriptions();
        await SubSelectedChangedAsync();
    }

    #endregion Subscription
}
