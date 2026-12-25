namespace ServiceLib.ViewModels;

// SaeidN S32: the Speed Test window — Ookla-like download+upload test
// through a config, short (~5-8 s of transfer per config). Three
// scopes: the selected config, every config of the current
// subscription/group (sequential, stoppable), or configs ticked in a
// checkbox list (pre-ticked from the grid selection). The data/time
// estimate is always visible before Start, and a run over more than
// one config asks first with the worst-case numbers. Results are
// saved to history (full config spec, date/time, down/up, ping, exit
// IP, ISP, country) and shown beside past runs for comparison.
// User-initiated only: nothing here runs on a timer or at startup.
public partial class SpeedTestViewModel : MyReactiveObject
{
    public Interaction<string, bool> ShowYesNoInteraction { get; } = new();

    public enum Scope
    {
        Selected,
        AllInGroup,
        Choose,
    }

    // One tickable config in the Choose list (light row; the full
    // profile is fetched only when its test starts).
    public sealed class PickRow : ReactiveObject
    {
        public required string IndexId { get; init; }
        public required string Remarks { get; init; }
        public required string ConfigType { get; init; }
        public string SubRemarks { get; init; } = string.Empty;

        private bool _isChecked;
        public bool IsChecked
        {
            get => _isChecked;
            set => this.RaiseAndSetIfChanged(ref _isChecked, value);
        }

        public string Display => SubRemarks.IsNotEmpty()
            ? $"{Remarks}  [{ConfigType}]  — {SubRemarks}"
            : $"{Remarks}  [{ConfigType}]";
    }

    // A history/result row with display formatting; numeric properties
    // delegate so grid sorting compares numbers, not text.
    public sealed class HistoryRow(SpeedTestHistoryItem item)
    {
        public SpeedTestHistoryItem Item { get; } = item;
        public string DateText => DateTimeOffset.FromUnixTimeSeconds(Item.TestedAt)
            .LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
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

    public BulkObservableCollection<PickRow> PickRows { get; } = [];
    public BulkObservableCollection<HistoryRow> Results { get; } = [];
    public BulkObservableCollection<HistoryRow> History { get; } = [];

    [Reactive] public partial Scope SelectedScope { get; set; }
    [Reactive] public partial string EstimateText { get; set; }
    [Reactive] public partial string StatusText { get; set; }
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

    public SpeedTestViewModel(
        string groupSubId, string groupName, int groupCount,
        string? selectedIndexId, string selectedRemarks,
        IReadOnlyList<string> preselectedIds)
    {
        _config = ConfigTextHandler.Config;
        _groupSubId = groupSubId ?? string.Empty;
        _groupName = groupName ?? string.Empty;
        _groupCount = groupCount;
        _selectedIndexId = selectedIndexId;
        _selectedRemarks = selectedRemarks ?? string.Empty;
        _preselectedIds = preselectedIds.Where(t => t.IsNotEmpty()).ToHashSet();

        SelectedScope = _selectedIndexId.IsNotEmpty() ? Scope.Selected : Scope.Choose;
        EstimateText = string.Empty;
        StatusText = "Pick a scope, check the estimate, then Start. " +
                     "The test runs through a separate test core; your current connection is not touched.";
        PickFilter = string.Empty;
        ProgressMax = 1;

        this.WhenAnyValue(x => x.SelectedScope)
            .SubscribeAsync(async _ =>
            {
                if (SelectedScope == Scope.Choose)
                {
                    await LoadPickRowsAsync();
                }
                RefreshEstimate();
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

        _ = LoadHistoryAsync();
        RefreshEstimate();
    }

    private async Task LoadHistoryAsync()
    {
        try
        {
            var rows = await SpeedTestHistoryStore.AllAsync();
            RxSchedulers.MainThreadScheduler.Schedule(() =>
                History.ReplaceRange(rows.Select(t => new HistoryRow(t))));
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(SpeedTestViewModel), ex);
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
                })
                .ToList();
            foreach (var row in rows)
            {
                row.WhenAnyValue(x => x.IsChecked)
                    .Subscribe(_ => RefreshEstimate());
            }
            RxSchedulers.MainThreadScheduler.Schedule(() =>
            {
                PickRows.ReplaceRange(rows);
                RefreshEstimate();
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
        RefreshEstimate();
    }

    private int ScopeCount() => SelectedScope switch
    {
        Scope.Selected => _selectedIndexId.IsNotEmpty() ? 1 : 0,
        Scope.AllInGroup => _groupCount,
        _ => CheckedCount,
    };

    private void RefreshEstimate()
    {
        var count = ScopeCount();
        EstimateText = count <= 0
            ? SelectedScope == Scope.Choose
                ? "Tick at least one config."
                : "Nothing to test in this scope."
            : "Estimate: " + SpeedTestLogic.EstimateFor(count).Describe();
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
            RefreshEstimate();
            return;
        }
        // Data estimate first: anything beyond a single config asks,
        // with the worst-case time and data in the question.
        if (ids.Count > 1)
        {
            var estimate = SpeedTestLogic.EstimateFor(ids.Count);
            var scopeName = SelectedScope == Scope.AllInGroup
                ? $"every config in \"{_groupName}\""
                : "the ticked configs";
            if (await ShowYesNoInteraction.HandleSafe(
                    $"Speed-test {scopeName}?\n\n{estimate.Describe()}\n\n" +
                    "Each config is tested through its own short-lived core; " +
                    "your current connection stays as it is.") == false)
            {
                StatusText = "Cancelled before starting — nothing was tested.";
                return;
            }
        }

        IsRunning = true;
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
                        RxSchedulers.MainThreadScheduler.Schedule(() =>
                        {
                            Results.Insert(0, historyRow);
                            History.Insert(0, historyRow);
                            SelectedResult = historyRow;
                        });
                    },
                    progress => RxSchedulers.MainThreadScheduler.Schedule(() =>
                    {
                        StatusText = $"{index + 1}/{ids.Count}  {profile.Remarks} — " +
                                     progress.Text.Split(" — ", 2).LastOrDefault();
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
        History.Remove(row);
        Results.Remove(row);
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
        History.Clear();
        Results.Clear();
        SelectedHistory = null;
        SelectedResult = null;
    }
}
