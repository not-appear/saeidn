namespace ServiceLib.ViewModels;

// SaeidN S25: manage subscription categories — create, rename, delete.
// Deleting a category leaves its subscriptions uncategorized, it never
// deletes subscriptions. English labels (Saeid keeps apps in English).
// S26: move up/down (to top/bottom) reorders the categories everywhere;
// Uncategorized is not listed here and always stays last.
public partial class SubCategoriesViewModel : MyReactiveObject
{
    public Interaction<string, bool> ShowYesNoInteraction { get; } = new();

    public sealed class CategoryRow
    {
        public required SubCategoryItem Category { get; init; }
        public int Count { get; init; }
        public string Display => Category.Hidden
            ? $"{Category.Name} ({Count}) — hidden"
            : $"{Category.Name} ({Count})";

        // SaeidN S26: the Show toggle beside the category name.
        public bool IsShown => !Category.Hidden;
    }

    public BulkObservableCollection<CategoryRow> Rows { get; } = [];

    [Reactive]
    public partial CategoryRow? SelectedRow { get; set; }

    [Reactive]
    public partial string NameText { get; set; }

    [Reactive]
    public partial string ErrorText { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> AddCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> RenameCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> DeleteCmd { get; }
    // SaeidN S26: reorder the selected category.
    public ReactiveCommand<RxVoid, RxVoid> MoveTopCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveUpCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveDownCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> MoveBottomCmd { get; }

    public bool IsModified { get; set; }

    public SubCategoriesViewModel()
    {
        NameText = string.Empty;
        ErrorText = string.Empty;

        this.WhenAnyValue(x => x.SelectedRow)
            .Subscribe(row =>
            {
                if (row != null)
                {
                    NameText = row.Category.Name;
                }
            });

        AddCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var result = await ConfigDbHandler.CreateSubCategory(NameText);
            await ApplyResult(result, result.Category?.Id);
        });
        RenameCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            if (SelectedRow == null)
            {
                ErrorText = "Select a category first.";
                return;
            }
            var result = await ConfigDbHandler.RenameSubCategory(SelectedRow.Category.Id, NameText);
            await ApplyResult(result, SelectedRow.Category.Id);
        });
        DeleteCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            if (SelectedRow == null)
            {
                ErrorText = "Select a category first.";
                return;
            }
            var row = SelectedRow;
            var message = row.Count > 0
                ? $"Delete category '{row.Category.Name}'? Its {row.Count} subscription(s) become uncategorized; no subscription is deleted."
                : $"Delete category '{row.Category.Name}'?";
            if (await ShowYesNoInteraction.HandleSafe(message) == false)
            {
                return;
            }
            var result = await ConfigDbHandler.DeleteSubCategory(row.Category.Id);
            await ApplyResult(result, null);
            if (result.Ok)
            {
                NameText = string.Empty;
            }
        });
        MoveTopCmd = ReactiveCommand.CreateFromTask(async () => await MoveAsync(EMove.Top));
        MoveUpCmd = ReactiveCommand.CreateFromTask(async () => await MoveAsync(EMove.Up));
        MoveDownCmd = ReactiveCommand.CreateFromTask(async () => await MoveAsync(EMove.Down));
        MoveBottomCmd = ReactiveCommand.CreateFromTask(async () => await MoveAsync(EMove.Bottom));

        _ = RefreshAsync();
    }

    // SaeidN S26: Show toggle beside the category name. Hidden only
    // removes the category's subs from the main window's top group
    // selector; they stay here and in subscription settings.
    public async Task SetShownAsync(CategoryRow? row, bool shown)
    {
        if (row == null || row.IsShown == shown)
        {
            return;
        }
        var result = await ConfigDbHandler.SetSubCategoryHidden(row.Category.Id, !shown);
        if (!result.Ok)
        {
            ErrorText = result.Error ?? "Operation failed.";
            await RefreshAsync(row.Category.Id);
            return;
        }
        ErrorText = string.Empty;
        IsModified = true;
        await RefreshAsync(row.Category.Id);
    }

    // SaeidN S26: persist the new category order and keep the moved
    // category selected, so repeated Move up/down clicks walk it along.
    private async Task MoveAsync(EMove move)
    {
        if (SelectedRow == null)
        {
            ErrorText = "Select a category first.";
            return;
        }
        var id = SelectedRow.Category.Id;
        if (await ConfigDbHandler.MoveSubCategory(id, move))
        {
            ErrorText = string.Empty;
            IsModified = true;
            await RefreshAsync(id);
        }
    }

    private async Task ApplyResult(CategoryOpResult result, string? selectId)
    {
        if (!result.Ok)
        {
            ErrorText = result.Error ?? "Operation failed.";
            return;
        }
        ErrorText = string.Empty;
        IsModified = true;
        await RefreshAsync(selectId);
    }

    public async Task RefreshAsync(string? selectId = null)
    {
        var categories = await ConfigDbQuery.SubCategories();
        var subs = await ConfigDbQuery.SubItems() ?? [];
        var counts = subs
            .Where(t => t.CategoryId.IsNotEmpty())
            .GroupBy(t => t.CategoryId!)
            .ToDictionary(g => g.Key, g => g.Count());
        Rows.ReplaceRange(categories.Select(t => new CategoryRow
        {
            Category = t,
            Count = counts.GetValueOrDefault(t.Id),
        }));
        SelectedRow = Rows.FirstOrDefault(t => t.Category.Id == selectId) ?? Rows.FirstOrDefault();
    }
}
