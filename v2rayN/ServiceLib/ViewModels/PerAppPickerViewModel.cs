namespace ServiceLib.ViewModels;

// SaeidN: one row of the Per-App picker.
public partial class PerAppRowViewModel : MyReactiveObject
{
    public AppCatalogEntry Entry { get; }
    public string Label => Entry.Label;
    public string ExePath => Entry.ExePath;
    public string ExeName => Entry.ExeName;
    public bool IsSystem => Entry.IsSystem;

    // The stored selection string this row represents. A legacy bare name
    // ("firefox.exe") stays bare unless the user toggles the row off, so an
    // untouched OK does not rewrite his config.
    public string SelectionValue { get; set; }

    [Reactive]
    public partial bool IsSelected { get; set; }

    private byte[]? _iconPng;
    private bool _iconLoaded;

    // Lazy + cached in the catalog; only rows the list realizes ask for it.
    public byte[]? IconPng
    {
        get
        {
            if (!_iconLoaded)
            {
                _iconLoaded = true;
                _iconPng = WindowsAppCatalog.GetIconPng(ExePath);
            }
            return _iconPng;
        }
    }

    public PerAppRowViewModel(AppCatalogEntry entry, string selectionValue, bool isSelected)
    {
        Entry = entry;
        SelectionValue = selectionValue;
        IsSelected = isSelected;
    }
}

// SaeidN: Per-App bypass app picker (bypass-only; the listed apps go direct
// in TUN mode). OK saves guiNConfig and reloads the core when Per-App is on.
public partial class PerAppPickerViewModel : MyReactiveObject, ICloseable
{
    public event EventHandler? RequestClose;

    public Interaction<RxVoid, string?> BrowseExeFileInteraction { get; } = new();

    public BulkObservableCollection<PerAppRowViewModel> Rows { get; } = [];
    public BulkObservableCollection<PerAppRowViewModel> ShownRows { get; } = [];

    [Reactive]
    public partial string SearchText { get; set; }

    [Reactive]
    public partial bool ShowSystemApps { get; set; }

    [Reactive]
    public partial bool IsLoading { get; set; }

    [Reactive]
    public partial string SelectedCountText { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> SelectAllShownCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ClearShownCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> InvertShownCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddProgramCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SaveCmd { get; }

    private readonly List<string> _initialApps;

    public PerAppPickerViewModel()
    {
        _config = ConfigTextHandler.Config;
        _initialApps = _config.PerAppItem?.Apps?.ToList() ?? [];
        SearchText = string.Empty;
        SelectedCountText = string.Empty;

        SelectAllShownCmd = ReactiveCommand.Create(() => SetShown(true));
        ClearShownCmd = ReactiveCommand.Create(() => SetShown(false));
        InvertShownCmd = ReactiveCommand.Create(() =>
        {
            foreach (var row in ShownRows)
            {
                row.IsSelected = !row.IsSelected;
            }
            RefreshShown();
        });
        AddProgramCmd = ReactiveCommand.CreateFromTask(AddProgramAsync);
        SaveCmd = ReactiveCommand.CreateFromTask(SaveAsync);

        this.WhenAnyValue(x => x.SearchText, x => x.ShowSystemApps)
            .Subscribe(_ => RefreshShown());

        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var catalog = await Task.Run(WindowsAppCatalog.Load).ConfigureAwait(false);
            var rows = BuildRows(catalog, _initialApps);
            await Signal.FromAsync(async () =>
                {
                    Rows.ReplaceRange(rows);
                    foreach (var row in rows)
                    {
                        row.WhenAnyValue(x => x.IsSelected)
                            .Subscribe(_ => UpdateSelectedCount());
                    }
                    RefreshShown();
                    return RxVoid.Default;
                })
                .SubscribeOn(RxSchedulers.MainThreadScheduler)
                .ToTask()
                .ConfigureAwait(false);
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Catalog rows pre-checked from the stored selection, plus a
    /// synthetic row for every selected entry the catalog does not know.
    /// A legacy bare name pre-checks the matching catalog row and is kept
    /// as the row's selection value.</summary>
    public static List<PerAppRowViewModel> BuildRows(List<AppCatalogEntry> catalog, List<string> selectedApps)
    {
        var rows = new List<PerAppRowViewModel>();
        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in catalog)
        {
            var selection = selectedApps.FirstOrDefault(t => WindowsAppCatalog.MatchesSelection(entry, t));
            if (selection != null)
            {
                matched.Add(selection);
            }
            rows.Add(new PerAppRowViewModel(entry, selection ?? entry.ExePath, selection != null));
        }
        foreach (var selected in selectedApps.Where(t => t.IsNotEmpty() && !matched.Contains(t)))
        {
            var isPath = !WindowsAppCatalog.IsBareName(selected);
            rows.Add(new PerAppRowViewModel(new AppCatalogEntry
            {
                Label = isPath ? Path.GetFileNameWithoutExtension(selected) : Path.GetFileNameWithoutExtension(selected),
                ExePath = selected,
                IsSystem = false,
                Source = "Saved",
            }, selected, true));
        }
        return rows;
    }

    public static List<string> CollectSelection(IEnumerable<PerAppRowViewModel> rows)
        => rows.Where(t => t.IsSelected)
            .Select(t => t.SelectionValue)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private void RefreshShown()
    {
        var search = SearchText?.Trim() ?? string.Empty;
        var shown = Rows
            .Where(t => ShowSystemApps || !t.IsSystem || t.IsSelected)
            .Where(t => search.IsNullOrEmpty()
                        || t.Label.Contains(search, StringComparison.OrdinalIgnoreCase)
                        || t.ExePath.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(t => t.IsSelected)
            .ThenBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        ShownRows.ReplaceRange(shown);
        UpdateSelectedCount();
    }

    private void SetShown(bool selected)
    {
        foreach (var row in ShownRows)
        {
            row.IsSelected = selected;
        }
        RefreshShown();
    }

    private void UpdateSelectedCount()
    {
        SelectedCountText = $"{Rows.Count(t => t.IsSelected)} selected";
    }

    private async Task AddProgramAsync()
    {
        var fileName = await BrowseExeFileInteraction.HandleSafe(RxVoid.Default);
        if (fileName.IsNullOrEmpty())
        {
            return;
        }
        var existing = Rows.FirstOrDefault(t =>
            string.Equals(t.ExePath, fileName, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.IsSelected = true;
        }
        else
        {
            var row = new PerAppRowViewModel(new AppCatalogEntry
            {
                Label = Path.GetFileNameWithoutExtension(fileName),
                ExePath = fileName,
                IsSystem = WindowsAppCatalog.IsSystemPath(
                    fileName, Environment.GetFolderPath(Environment.SpecialFolder.Windows)),
                Source = "Added",
            }, fileName, true);
            row.WhenAnyValue(x => x.IsSelected).Subscribe(_ => UpdateSelectedCount());
            Rows.Add(row);
        }
        RefreshShown();
    }

    private async Task SaveAsync()
    {
        _config.PerAppItem ??= new PerAppItem();
        _config.PerAppItem.Apps = CollectSelection(Rows);
        await ConfigTextHandler.SaveConfig();
        IsModified = true;
        RequestClose?.Invoke(this, EventArgs.Empty);
    }

    public bool IsModified { get; set; }
}
