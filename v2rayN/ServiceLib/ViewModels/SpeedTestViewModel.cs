namespace ServiceLib.ViewModels;

// SaeidN S32, S33 parity with SaeidNG 2.4.7.12: the Speed Test
// window — Ookla-like download+upload test through a config
// (4.5 s down / 6 s up). Three scopes: the selected config, every
// config of the current subscription/group (sequential, stoppable),
// or configs ticked in a checkbox list (pre-ticked from the grid
// selection). No estimate/description clutter (S33); a run over more
// than one config still asks first. The gauge shows the live rate
// and returns to zero after each test — results live only in the
// Results/History grids. Rows carry the connected network, the
// composite Best-overall score, a favorite star and Set active; the
// active config is marked everywhere. History filters by network
// (and optionally to one config, from the main list's context menu).
// User-initiated only: nothing here runs on a timer or at startup.
public partial class SpeedTestViewModel : MyReactiveObject
{
    public const string AllNetworks = "All networks";

    public Interaction<string, bool> ShowYesNoInteraction { get; } = new();

    public enum Scope
    {
        Selected,
        AllInGroup,
        Choose,
    }

    // One tickable config in the Choose list (light row; the full
    // profile is fetched only when its test starts).
    public sealed partial class PickRow : ReactiveObject
    {
        public required string IndexId { get; init; }
        public required string Remarks { get; init; }
        public required string ConfigType { get; init; }
        public string SubRemarks { get; init; } = string.Empty;

        // S33: active/favorite state on the test screen itself.
        [Reactive] public partial bool IsActive { get; set; }
        [Reactive] public partial bool IsFavorite { get; set; }
        public string StarText => IsFavorite ? "★" : "☆";

        private bool _isChecked;
        public bool IsChecked
        {
            get => _isChecked;
            set => this.RaiseAndSetIfChanged(ref _isChecked, value);
        }

        public void RefreshStar() => this.RaisePropertyChanged(nameof(StarText));

        public string Display => SubRemarks.IsNotEmpty()
            ? $"{Remarks}  [{ConfigType}]  — {SubRemarks}"
            : $"{Remarks}  [{ConfigType}]";
    }

    // A history/result row with display formatting; numeric properties
    // delegate so grid sorting compares numbers, not text.
    public sealed partial class HistoryRow(SpeedTestHistoryItem item) : ReactiveObject
    {
        public SpeedTestHistoryItem Item { get; } = item;

        // S33: active/favorite state in Results and History rows.
        [Reactive] public partial bool IsActive { get; set; }
        [Reactive] public partial bool IsFavorite { get; set; }
        public string StarText => IsFavorite ? "★" : "☆";
        public string SetActiveText => IsActive ? "Active" : "Set active";
        public void RefreshRowState()
        {
            this.RaisePropertyChanged(nameof(StarText));
            this.RaisePropertyChanged(nameof(SetActiveText));
        }

        public string DateText => SpeedTestLogic.FormatDate(Item.TestedAt);
        public string ConnectedNetwork => Item.ConnectedNetwork.IsNotEmpty()
            ? Item.ConnectedNetwork : "Unknown";
        public double Score => Item.Status == "OK" || Item.DownloadMbps > 0
            ? SpeedTestLogic.CompositeScore(Item.DownloadMbps, Item.UploadMbps, Item.PingMs)
            : 0;
        public string ScoreText => SpeedTestLogic.FormatScore(Score);
        public string Remarks => Item.Remarks;
        public string SubRemarks => Item.SubRemarks;
        public string ConfigType => Item.ConfigType;
        public int PingMs => Item.PingMs;
        public string PingText => Item.PingMs > 0 ? Item.PingMs.ToString() : "—";
        public double DownloadMbps => Item.DownloadMbps;
        public string DownloadText => SpeedTestLogic.FormatMbps(Item.DownloadMbps);
        public double UploadMbps => Item.UploadMbps;
        public string UploadText => SpeedTestLogic.FormatMbps(Item.UploadMbps);
        public string ExitIp => Item.ExitIp;
        public string Isp => Item.Isp;
        public string Country => Item.Country;
        public string Status => Item.Status;
        public string DetailText =>
            $"{Item.Remarks}\n" +
            $"Subscription: {Item.SubRemarks}\n" +
            $"Tested: {DateText}\n" +
            $"Ping: {PingText} ms   Download: {DownloadText} Mbps ({SpeedTestLogic.FormatBytes(Item.DownloadBytes)})   " +
            $"Upload: {UploadText} Mbps ({SpeedTestLogic.FormatBytes(Item.UploadBytes)})\n" +
            $"Network: {ConnectedNetwork}   Score: {ScoreText}\n" +
            $"Exit IP: {Item.ExitIp}   ISP: {Item.Isp}   Country: {Item.Country}\n" +
            $"Status: {Item.Status}\n\nFull config:\n{Item.FullSpec}";
    }

    private readonly string _groupSubId;
    private readonly string _groupName;
    private readonly int _groupCount;
    private readonly string? _selectedIndexId;
    private readonly string _selectedRemarks;
    private readonly HashSet<string> _preselectedIds;
    private CancellationTokenSource? _runCts;
    private bool _pickLoaded;
    private readonly List<HistoryRow> _allHistory = [];
    private readonly string? _historyFilterIndexId;
    private readonly Func<string, Task>? _setActiveAsync;
    private readonly Func<string, bool, Task>? _setFavoriteAsync;

    public BulkObservableCollection<PickRow> PickRows { get; } = [];
    public BulkObservableCollection<HistoryRow> Results { get; } = [];
    public BulkObservableCollection<HistoryRow> History { get; } = [];

    [Reactive] public partial Scope SelectedScope { get; set; }
    [Reactive] public partial string StatusText { get; set; }
    // S33 gauge: live Mbps + phase; back to zero after each test.
    [Reactive] public partial double GaugeMbps { get; set; }
    [Reactive] public partial string GaugePhase { get; set; }
    public string GaugeText => $"{SpeedTestLogic.FormatMbps(GaugeMbps)} Mbps";
    public string ScoreCaption => SpeedTestLogic.ScoreFormulaCaption;
    [Reactive] public partial string NetworkFilter { get; set; }
    public BulkObservableCollection<string> NetworkOptions { get; } = [];
    public bool HistoryFilterActive => _historyFilterIndexId.IsNotEmpty();
    public string HistoryFilterLabel => HistoryFilterActive
        ? $"History for: {_selectedRemarks}"
        : string.Empty;
    [Reactive] public partial bool IsRunning { get; set; }
    [Reactive] public partial double ProgressValue { get; set; }
    [Reactive] public partial double ProgressMax { get; set; }
    [Reactive] public partial string PickFilter { get; set; }
    [Reactive] public partial HistoryRow? SelectedHistory { get; set; }
    [Reactive] public partial HistoryRow? SelectedResult { get; set; }

    public string GroupLabel => $"Group: {_groupName} ({_groupCount})";
    public string SelectedLabel => _selectedIndexId.IsNotEmpty()
        ? $"Selected config: {_selectedRemarks}"
        : "Selected config: (none — select a config in the list first)";
    public string DetailText => (SelectedHistory ?? SelectedResult)?.DetailText ?? string.Empty;
    public int CheckedCount => PickRows.Count(t => t.IsChecked);

    public ReactiveCommand<RxVoid, RxVoid> StartCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> StopCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> CheckAllCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> CheckNoneCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> DeleteHistoryCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ClearHistoryCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SortBestCmd { get; }
    public ReactiveCommand<HistoryRow, RxVoid> ToggleFavoriteRowCmd { get; }
    public ReactiveCommand<HistoryRow, RxVoid> SetActiveRowCmd { get; }
    public ReactiveCommand<PickRow, RxVoid> ToggleFavoritePickCmd { get; }
    public ReactiveCommand<PickRow, RxVoid> SetActivePickCmd { get; }

    public SpeedTestViewModel(
        string groupSubId, string groupName, int groupCount,
        string? selectedIndexId, string selectedRemarks,
        IReadOnlyList<string> preselectedIds,
        string? historyFilterIndexId = null,
        Func<string, Task>? setActiveAsync = null,
        Func<string, bool, Task>? setFavoriteAsync = null)
    {
        _historyFilterIndexId = historyFilterIndexId;
        _setActiveAsync = setActiveAsync;
        _setFavoriteAsync = setFavoriteAsync;
        _config = ConfigTextHandler.Config;
        _groupSubId = groupSubId ?? string.Empty;
        _groupName = groupName ?? string.Empty;
        _groupCount = groupCount;
        _selectedIndexId = selectedIndexId;
        _selectedRemarks = selectedRemarks ?? string.Empty;
        _preselectedIds = preselectedIds.Where(t => t.IsNotEmpty()).ToHashSet();

        SelectedScope = _selectedIndexId.IsNotEmpty() ? Scope.Selected : Scope.Choose;
        StatusText = "Ready.";
        GaugePhase = string.Empty;
        NetworkFilter = AllNetworks;
        PickFilter = string.Empty;
        ProgressMax = 1;

        this.WhenAnyValue(x => x.SelectedScope)
            .SubscribeAsync(async _ =>
            {
                if (SelectedScope == Scope.Choose)
                {
                    await LoadPickRowsAsync();
                }
                RefreshScopeCount();
            });
        this.WhenAnyValue(x => x.SelectedHistory, x => x.SelectedResult)
            .Subscribe(_ => this.RaisePropertyChanged(nameof(DetailText)));

        StartCmd = ReactiveCommand.CreateFromTask(RunAsync,
            this.WhenAnyValue(x => x.IsRunning, running => !running));
        StopCmd = ReactiveCommand.Create(() => _runCts?.Cancel(),
            this.WhenAnyValue(x => x.IsRunning));
        CheckAllCmd = ReactiveCommand.Create(() => SetAllChecked(true));
        CheckNoneCmd = ReactiveCommand.Create(() => SetAllChecked(false));
        DeleteHistoryCmd = ReactiveCommand.CreateFromTask(DeleteSelectedHistoryAsync);
        ClearHistoryCmd = ReactiveCommand.CreateFromTask(ClearHistoryAsync);
        SortBestCmd = ReactiveCommand.Create(SortBest);
        ToggleFavoriteRowCmd = ReactiveCommand.CreateFromTask<HistoryRow>(
            row => ToggleFavoriteAsync(row.Item.IndexId));
        SetActiveRowCmd = ReactiveCommand.CreateFromTask<HistoryRow>(
            row => SetActiveAsync(row.Item.IndexId));
        ToggleFavoritePickCmd = ReactiveCommand.CreateFromTask<PickRow>(
            row => ToggleFavoriteAsync(row.IndexId));
        SetActivePickCmd = ReactiveCommand.CreateFromTask<PickRow>(
            row => SetActiveAsync(row.IndexId));
        this.WhenAnyValue(x => x.GaugeMbps)
            .Subscribe(_ => this.RaisePropertyChanged(nameof(GaugeText)));
        this.WhenAnyValue(x => x.NetworkFilter)
            .Subscribe(_ => ApplyHistoryFilter());

        _ = LoadHistoryAsync();
        RefreshScopeCount();
    }

    private async Task LoadHistoryAsync()
    {
        try
        {
            var rows = await SpeedTestHistoryStore.AllAsync();
            var historyRows = rows.Select(t => new HistoryRow(t)).ToList();
            await RefreshRowStatesAsync(historyRows);
            RxSchedulers.MainThreadScheduler.Schedule(() =>
            {
                _allHistory.Clear();
                _allHistory.AddRange(historyRows);
                RefreshNetworkOptions();
                ApplyHistoryFilter();
            });
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(SpeedTestViewModel), ex);
        }
    }

    // S33: mark which rows are the active config / starred, from the
    // live config + profile table (history rows are snapshots).
    private async Task RefreshRowStatesAsync(IEnumerable<HistoryRow> rows)
    {
        var list = rows.ToList();
        var activeId = _config?.IndexId ?? string.Empty;
        foreach (var row in list)
        {
            row.IsActive = row.Item.IndexId.IsNotEmpty()
                           && row.Item.IndexId == activeId;
            row.RefreshRowState();
        }
        try
        {
            var ids = list.Select(t => t.Item.IndexId)
                .Where(t => t.IsNotEmpty()).Distinct().ToList();
            if (ids.Count > 0)
            {
                var profiles = await ConfigDbQuery.GetProfileItemsByIndexIdsAsMap(ids);
                foreach (var row in list)
                {
                    row.IsFavorite = profiles.TryGetValue(row.Item.IndexId, out var profile)
                                     && profile.IsFavorite;
                    row.RefreshRowState();
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(SpeedTestViewModel), ex);
        }
    }

    private void RefreshNetworkOptions()
    {
        var networks = _allHistory.Select(t => t.ConnectedNetwork)
            .Distinct().OrderBy(t => t).ToList();
        var current = NetworkFilter;
        NetworkOptions.ReplaceRange(
            new[] { AllNetworks }.Concat(networks));
        NetworkFilter = networks.Contains(current) ? current : AllNetworks;
    }

    private void ApplyHistoryFilter()
    {
        var filtered = _allHistory
            .Where(t => _historyFilterIndexId.IsNullOrEmpty()
                        || t.Item.IndexId == _historyFilterIndexId)
            .Where(t => NetworkFilter.IsNullOrEmpty()
                        || NetworkFilter == AllNetworks
                        || t.ConnectedNetwork == NetworkFilter)
            .ToList();
        History.ReplaceRange(filtered);
    }

    // S33 "Best overall": composite score descending, failures last
    // (score 0), newest first within a score.
    private void SortBest()
    {
        var sorted = History
            .OrderByDescending(t => t.Score)
            .ThenByDescending(t => t.Item.TestedAt)
            .ToList();
        History.ReplaceRange(sorted);
        var sortedResults = Results
            .OrderByDescending(t => t.Score)
            .ThenByDescending(t => t.Item.TestedAt)
            .ToList();
        Results.ReplaceRange(sortedResults);
    }

    private async Task ToggleFavoriteAsync(string indexId)
    {
        if (indexId.IsNullOrEmpty())
        {
            return;
        }
        var current = _allHistory.FirstOrDefault(t => t.Item.IndexId == indexId)?.IsFavorite
                      ?? Results.FirstOrDefault(t => t.Item.IndexId == indexId)?.IsFavorite
                      ?? PickRows.FirstOrDefault(t => t.IndexId == indexId)?.IsFavorite
                      ?? false;
        var next = !current;
        if (_setFavoriteAsync != null)
        {
            await _setFavoriteAsync(indexId, next);
        }
        else
        {
            await ConfigDbHandler.SetProfileFavorite(indexId, next);
        }
        foreach (var row in _allHistory.Concat(Results)
                     .Where(t => t.Item.IndexId == indexId))
        {
            row.IsFavorite = next;
            row.RefreshRowState();
        }
        foreach (var row in PickRows.Where(t => t.IndexId == indexId))
        {
            row.IsFavorite = next;
            row.RefreshStar();
        }
    }

    private async Task SetActiveAsync(string indexId)
    {
        if (indexId.IsNullOrEmpty())
        {
            return;
        }
        if (_setActiveAsync != null)
        {
            // The main list's own path: Decoy222/SNI guards, reload,
            // active-marker refresh all apply.
            await _setActiveAsync(indexId);
        }
        else
        {
            await ConfigTextHandler.SetDefaultServerIndex(indexId);
        }
        var activeId = _config?.IndexId ?? indexId;
        foreach (var row in _allHistory.Concat(Results))
        {
            row.IsActive = row.Item.IndexId == activeId;
            row.RefreshRowState();
        }
        foreach (var row in PickRows)
        {
            row.IsActive = row.IndexId == activeId;
        }
    }

    private async Task LoadPickRowsAsync()
    {
        if (_pickLoaded)
        {
            return;
        }
        _pickLoaded = true;
        try
        {
            StatusText = "Loading configs…";
            var models = await ConfigDbQuery.ProfileModels(_groupSubId, string.Empty) ?? [];
            var rows = models
                .Where(t => t.IndexId.IsNotEmpty())
                .Select(t => new PickRow
                {
                    IndexId = t.IndexId,
                    Remarks = t.Remarks ?? string.Empty,
                    ConfigType = t.ConfigType.ToString(),
                    SubRemarks = t.SubRemarks ?? string.Empty,
                    IsChecked = _preselectedIds.Contains(t.IndexId),
                    IsActive = t.IndexId == (_config?.IndexId ?? string.Empty),
                    IsFavorite = t.IsFavorite,
                })
                .ToList();
            foreach (var row in rows)
            {
                row.WhenAnyValue(x => x.IsChecked)
                    .Subscribe(_ => RefreshScopeCount());
            }
            RxSchedulers.MainThreadScheduler.Schedule(() =>
            {
                PickRows.ReplaceRange(rows);
                RefreshScopeCount();
            });
            StatusText = $"{rows.Count} config(s) in {_groupName}; tick the ones to test.";
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(SpeedTestViewModel), ex);
            StatusText = $"Could not load configs: {ex.Message}";
        }
    }

    private void SetAllChecked(bool value)
    {
        foreach (var row in PickRows)
        {
            if (PickFilter.IsNullOrEmpty()
                || row.Display.Contains(PickFilter, StringComparison.CurrentCultureIgnoreCase))
            {
                row.IsChecked = value;
            }
        }
        RefreshScopeCount();
    }

    private void RefreshScopeCount()
    {
        // S33: no estimate sentence; only the ticked count is kept
        // current for the Choose scope.
        this.RaisePropertyChanged(nameof(CheckedCount));
    }

    private async Task<List<string>> ResolveIdsAsync()
    {
        switch (SelectedScope)
        {
            case Scope.Selected:
                return _selectedIndexId.IsNotEmpty() ? [_selectedIndexId!] : [];
            case Scope.Choose:
                return PickRows.Where(t => t.IsChecked).Select(t => t.IndexId).ToList();
            default:
                return await ConfigDbQuery.ProfileItemIndexes(_groupSubId) ?? [];
        }
    }

    private async Task RunAsync()
    {
        if (IsRunning)
        {
            return;
        }
        var ids = await ResolveIdsAsync();
        if (ids.Count == 0)
        {
            StatusText = "Nothing to test in this scope.";
            RefreshScopeCount();
            return;
        }
        // S33: a batch still asks first, without the estimate text.
        if (ids.Count > 1)
        {
            var scopeName = SelectedScope == Scope.AllInGroup
                ? $"every config in \"{_groupName}\""
                : "the ticked configs";
            if (await ShowYesNoInteraction.HandleSafe(
                    $"Speed-test {scopeName} ({ids.Count} configs, one by one)?\n\n" +
                    "You can stop at any time; finished results are kept in History. " +
                    "Each config is tested through its own short-lived core; " +
                    "your current connection stays as it is.") == false)
            {
                StatusText = "Cancelled before starting — nothing was tested.";
                return;
            }
        }

        IsRunning = true;
        GaugeMbps = 0;
        GaugePhase = string.Empty;
        _runCts = new CancellationTokenSource();
        var ct = _runCts.Token;
        ProgressMax = ids.Count;
        ProgressValue = 0;
        var tester = new OoklaSpeedTester(_config!);
        var subNames = new Dictionary<string, string>();
        var done = 0;
        try
        {
            foreach (var id in ids)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }
                var profile = await ConfigDbQuery.GetProfileItem(id);
                if (profile == null)
                {
                    done++;
                    ProgressValue = done;
                    continue;
                }
                if (!subNames.TryGetValue(profile.Subid ?? string.Empty, out var subRemarks))
                {
                    subRemarks = (await ConfigDbQuery.GetSubItem(profile.Subid))?.Remarks
                                 ?? string.Empty;
                    subNames[profile.Subid ?? string.Empty] = subRemarks;
                }
                var index = done;
                await tester.RunAsync([(profile, subRemarks)],
                    async row =>
                    {
                        await SpeedTestHistoryStore.AddAsync(row);
                        var historyRow = new HistoryRow(row);
                        await RefreshRowStatesAsync([historyRow]);
                        RxSchedulers.MainThreadScheduler.Schedule(() =>
                        {
                            Results.Insert(0, historyRow);
                            _allHistory.Insert(0, historyRow);
                            RefreshNetworkOptions();
                            ApplyHistoryFilter();
                            SelectedResult = historyRow;
                            // Gauge back to zero; the result is in
                            // the grids only, not duplicated (S33).
                            GaugeMbps = 0;
                            GaugePhase = string.Empty;
                        });
                    },
                    progress => RxSchedulers.MainThreadScheduler.Schedule(() =>
                    {
                        StatusText = $"{index + 1}/{ids.Count}  {profile.Remarks} — " +
                                     progress.Text.Split(" — ", 2).LastOrDefault();
                        GaugeMbps = progress.LiveMbps;
                        GaugePhase = progress.Phase;
                    }),
                    ct);
                done++;
                ProgressValue = done;
            }
            StatusText = ct.IsCancellationRequested
                ? $"Stopped. {done}/{ids.Count} config(s) done; finished results are in History."
                : $"Done. {done}/{ids.Count} config(s) tested; results are in History.";
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(SpeedTestViewModel), ex);
            StatusText = $"Speed test failed: {ex.Message}";
        }
        finally
        {
            GaugeMbps = 0;
            GaugePhase = string.Empty;
            IsRunning = false;
            _runCts?.Dispose();
            _runCts = null;
        }
    }

    private async Task DeleteSelectedHistoryAsync()
    {
        var row = SelectedHistory;
        if (row == null)
        {
            return;
        }
        await SpeedTestHistoryStore.DeleteAsync(row.Item);
        _allHistory.Remove(row);
        History.Remove(row);
        Results.Remove(row);
        RefreshNetworkOptions();
        SelectedHistory = null;
    }

    private async Task ClearHistoryAsync()
    {
        if (History.Count == 0)
        {
            return;
        }
        if (await ShowYesNoInteraction.HandleSafe(
                $"Delete all {History.Count} speed-test history row(s)?") == false)
        {
            return;
        }
        await SpeedTestHistoryStore.ClearAsync();
        _allHistory.Clear();
        History.Clear();
        RefreshNetworkOptions();
        Results.Clear();
        SelectedHistory = null;
        SelectedResult = null;
    }
}
