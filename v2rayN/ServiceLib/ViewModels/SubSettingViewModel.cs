namespace ServiceLib.ViewModels;

public partial class SubSettingViewModel : MyReactiveObject
{
    public Interaction<string, bool> ShowYesNoInteraction { get; } = new();
    public Interaction<string, RxVoid> ShareSubInteraction { get; } = new();

    public BulkObservableCollection<SubItem> SubItems { get; } = [];

    // SaeidN S25: user categories for the grouped list / assign menu.
    public BulkObservableCollection<SubCategoryItem> Categories { get; } = [];

    // SaeidN S25: search across categories (name, URL or category).
    [Reactive]
    public partial string SearchText { get; set; }

    [Reactive]
    public partial SubItem SelectedSource { get; set; }

    public IList<SubItem> SelectedSources { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> SubAddCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SubDeleteCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SubEditCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SubShareCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveTopCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveUpCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveDownCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveBottomCmd { get; }
    // SaeidN S25: open the category manager (create/rename/delete).
    public ReactiveCommand<RxVoid, RxVoid> CategoriesCmd { get; }
    public bool IsModified { get; set; }

    public SubSettingViewModel()
    {
        _config = ConfigTextHandler.Config;

        var canEditRemove = this.WhenAnyValue(
           x => x.SelectedSource,
           selectedSource => selectedSource != null && !selectedSource.Id.IsNullOrEmpty());

        SubAddCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await EditSubAsync(true);
        });
        SubDeleteCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await DeleteSubAsync();
        }, canEditRemove);
        SubEditCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await EditSubAsync(false);
        }, canEditRemove);
        SubShareCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await ShareSubInteraction.HandleSafe(SelectedSource?.Url);
        }, canEditRemove);
        MoveTopCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveSub(EMove.Top);
        }, canEditRemove);
        MoveUpCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveSub(EMove.Up);
        }, canEditRemove);
        MoveDownCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveSub(EMove.Down);
        }, canEditRemove);
        MoveBottomCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await MoveSub(EMove.Bottom);
        }, canEditRemove);
        CategoriesCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var manager = new SubCategoriesViewModel();
            await AppManager.Instance.WindowDialog.ShowDialogAsync(manager);
            if (manager.IsModified)
            {
                IsModified = true;
                await RefreshSubItems();
            }
        });

        SearchText = string.Empty;
        _ = Init();
    }

    private async Task Init()
    {
        SelectedSource = new();

        await RefreshSubItems();
    }

    public async Task RefreshSubItems()
    {
        Categories.ReplaceRange(await ConfigDbQuery.SubCategories());
        SubItems.ReplaceRange(await ConfigDbQuery.SubItems());
    }

    // SaeidN S25: assign the selected subscription(s) to a category
    // (null = no category), from the row context menu. Multi-select
    // assigns in bulk, so categorizing 157 subs is a few clicks each
    // category instead of one edit dialog per sub.
    public async Task AssignSelectedCategoryAsync(string? categoryId)
    {
        var targets = (SelectedSources is { Count: > 0 } ? SelectedSources : [SelectedSource])
            .Where(t => t?.Id.IsNotEmpty() == true)
            .ToList();
        if (targets.Count == 0)
        {
            return;
        }
        if (await ConfigDbHandler.SetSubsCategory(targets.Select(t => t.Id), categoryId) != 0)
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return;
        }
        IsModified = true;
        var selectedId = SelectedSource?.Id;
        await RefreshSubItems();
        SelectedSource = SubItems.FirstOrDefault(t => t.Id == selectedId) ?? SelectedSource;
        NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);
    }

    // SaeidN S25: create (or reuse) a category by name and assign the
    // selection to it. Returns the error to show, or null on success.
    public async Task<string?> CreateAndAssignCategoryAsync(string? name)
    {
        var result = await ConfigDbHandler.GetOrCreateSubCategory(name);
        if (!result.Ok)
        {
            return result.Error;
        }
        await AssignSelectedCategoryAsync(result.Category!.Id);
        return null;
    }

    public async Task EditSubAsync(bool blNew)
    {
        SubItem item;
        if (blNew)
        {
            item = new();
        }
        else
        {
            item = await ConfigDbQuery.GetSubItem(SelectedSource?.Id);
            if (item is null)
            {
                return;
            }
        }
        var subEditViewModel = new SubEditViewModel(item);
        if (await AppManager.Instance.WindowDialog.ShowDialogAsync(subEditViewModel) == true)
        {
            await RefreshSubItems();
            IsModified = true;
        }
    }

    private async Task DeleteSubAsync()
    {
        if (await ShowYesNoInteraction.HandleSafe(ResUI.RemoveServer) == false)
        {
            return;
        }

        foreach (var it in SelectedSources ?? [SelectedSource])
        {
            await ConfigDbHandler.DeleteSubItem(it.Id);
        }
        await RefreshSubItems();
        NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);
        IsModified = true;
    }

    // SaeidN S26: move within the subscription's own category. The old
    // flat-list move swapped with whatever row was next in Sort order,
    // which under the grouped list could be another category's sub — an
    // invisible no-op in the section. Now Up/Down swap with the previous
    // / next sub of the same category (Uncategorized included), Top /
    // Bottom go to that category's ends, and the grouped settings list
    // and main dropdown both show the result. The selection follows.
    public async Task MoveSub(EMove eMove)
    {
        if (SelectedSource is null || SelectedSource.Id.IsNullOrEmpty())
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseSelectServer);
            return;
        }
        var selectedId = SelectedSource.Id;
        if (!await ConfigDbHandler.MoveSubWithinCategory(selectedId, eMove))
        {
            return;
        }
        IsModified = true;
        await RefreshSubItems();
        SelectedSource = SubItems.FirstOrDefault(t => t.Id == selectedId) ?? SelectedSource;
    }

    /// <summary>
    /// Persist the current row order of SubItems as sort values
    /// (Avalonia drag-drop). SaeidN S26: writes Sort only, so a stale
    /// row cannot wipe category/pin/health state via AddSubItem.
    /// </summary>
    public async Task SaveSortAsync()
    {
        IsModified = true;
        try
        {
            for (var i = 0; i < SubItems.Count; i++)
            {
                SubItems[i].Sort = (i + 1) * 10;
            }
            await ConfigDbHandler.SaveSubSorts(SubItems);
            IsModified = true;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(SubSettingViewModel), ex);
        }
    }
}
