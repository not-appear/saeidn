namespace ServiceLib.ViewModels;

public partial class SubEditViewModel : MyReactiveObject, ICloseable
{
    public event EventHandler? RequestClose;

    [Reactive]
    public partial SubItem SelectedSource { get; set; }

    [Reactive]
    public partial ESubItemType SubItemType { get; set; }

    [Reactive]
    public partial bool IsShowSubscription { get; set; }

    [Reactive]
    public partial string CustomCoreType { get; set; }

    [Reactive]
    public partial string PrevProfile { get; set; }

    [Reactive]
    public partial string NextProfile { get; set; }

    // SaeidN S25: category of this subscription, by name. Pick an
    // existing one or type a new name (created on save); empty = no
    // category. CategoryNames feeds the editable combo box.
    [Reactive]
    public partial string CategoryName { get; set; }

    public BulkObservableCollection<string> CategoryNames { get; } = [];

    public ReactiveCommand<RxVoid, RxVoid> SelectPrevProfileCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SelectNextProfileCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SaveCmd { get; }

    public SubEditViewModel(SubItem subItem)
    {
        _config = ConfigTextHandler.Config;

        SelectPrevProfileCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var profileItem = await SelectProfileAsync();
            if (profileItem != null)
            {
                PrevProfile = profileItem.Remarks;
            }
        });
        SelectNextProfileCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var profileItem = await SelectProfileAsync();
            if (profileItem != null)
            {
                NextProfile = profileItem.Remarks;
            }
        });
        SaveCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SaveSubAsync();
        });

        SelectedSource = subItem.Id.IsNullOrEmpty() ? subItem : JsonUtils.DeepCopy(subItem);
        SubItemType = subItem.Id.IsNullOrEmpty() ? ESubItemType.Subscription : subItem.SubItemType;
        CustomCoreType = SelectedSource.CustomCoreType?.ToString() ?? string.Empty;
        PrevProfile = SelectedSource.PrevProfile;
        NextProfile = SelectedSource.NextProfile;
        // CategoryName display is filled by ConfigDbQuery; the
        // uncategorized label means "no category" in this editor.
        CategoryName = subItem.CategoryId.IsNotEmpty()
            && subItem.CategoryName != SubCategoryLogic.UncategorizedName
            ? subItem.CategoryName
            : string.Empty;
        _ = LoadCategoryNamesAsync();

        this.WhenAnyValue(x => x.SubItemType)
            .Subscribe(type => IsShowSubscription = type == ESubItemType.Subscription);
    }

    private async Task LoadCategoryNamesAsync()
    {
        try
        {
            var categories = await ConfigDbQuery.SubCategories();
            CategoryNames.ReplaceRange(categories.Select(t => t.Name));
            // The sub may have been opened from a list that did not fill
            // the display name; resolve it from the stored id.
            if (CategoryName.IsNullOrEmpty() && SelectedSource.CategoryId.IsNotEmpty())
            {
                CategoryName = categories.FirstOrDefault(t => t.Id == SelectedSource.CategoryId)?.Name
                               ?? string.Empty;
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(SubEditViewModel), ex);
        }
    }

    private async Task SaveSubAsync()
    {
        var remarks = SelectedSource.Remarks;
        if (remarks.IsNullOrEmpty())
        {
            NoticeManager.Instance.Enqueue(ResUI.PleaseFillRemarks);
            return;
        }

        if (SubItemType is not (ESubItemType.Group or ESubItemType.Subscription))
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
            return;
        }

        if (SubItemType == ESubItemType.Subscription)
        {
            var url = SelectedSource.Url;
            if (url.IsNullOrEmpty())
            {
                NoticeManager.Instance.Enqueue(ResUI.InvalidUrlTip);
                return;
            }
            var uri = Utils.TryUri(url);
            if (uri == null)
            {
                NoticeManager.Instance.Enqueue(ResUI.InvalidUrlTip);
                return;
            }
            //Do not allow http protocol
            if (url.StartsWith(Global.HttpProtocol) && !Utils.IsPrivateNetwork(uri.IdnHost))
            {
                NoticeManager.Instance.Enqueue(ResUI.InsecureUrlProtocol);
                //return;
            }

            if (!HttpRequestHeadersHelper.TryParse(SelectedSource.RequestHeaders, out _))
            {
                NoticeManager.Instance.Enqueue(ResUI.SubRequestHeadersInvalid);
                return;
            }

            SelectedSource.OverrideAddress = SelectedSource.OverrideAddress.IsNullOrEmpty() ? null : SelectedSource.OverrideAddress.Trim();
            if (SelectedSource.OverridePort is int overridePort && overridePort is not (> 0 and <= 65535))
            {
                NoticeManager.Instance.Enqueue(ResUI.FillCorrectServerPort);
                return;
            }
        }

        // PattN: the previous and the next profile are found by their names, as the chain finds them when it runs: a name
        // no profile has, as after a rename or a delete, or several have, is told rather than saved (N1, PattNG
        // SubEditViewModel)
        if (await CoreConfigContextBuilder.SubscriptionNamesProblemAsync(PrevProfile, NextProfile) is { } nameProblem)
        {
            NoticeManager.Instance.Enqueue(nameProblem);
            return;
        }
        // PattN: the previous and the next profile chain every profile of the subscription; either can be Aether, not
        // both, since one core runs and a chain can have one Aether profile
        if (await AetherMembers.SubscriptionProblemAsync(PrevProfile, NextProfile) is { } aetherProblem)
        {
            NoticeManager.Instance.Enqueue(aetherProblem);
            return;
        }

        SelectedSource.SubItemType = SubItemType;
        SelectedSource.CustomCoreType = Enum.TryParse<ECoreType>(CustomCoreType, out var coreType) ? coreType : null;
        SelectedSource.PrevProfile = PrevProfile;
        SelectedSource.NextProfile = NextProfile;

        // SaeidN S25: resolve the category name first (a typed new name
        // is created); an invalid name blocks the save with its reason.
        string? categoryId = null;
        if (SubCategoryLogic.NormalizeName(CategoryName) != null)
        {
            var category = await ConfigDbHandler.GetOrCreateSubCategory(CategoryName);
            if (!category.Ok)
            {
                NoticeManager.Instance.Enqueue(category.Error);
                return;
            }
            categoryId = category.Category!.Id;
        }
        SelectedSource.CategoryId = categoryId;

        if (await ConfigDbHandler.AddSubItem(SelectedSource) == 0)
        {
            // AddSubItem does not copy CategoryId on update (stale-item
            // guard); assignment is this explicit step. For a new sub
            // AddSubItem has just assigned SelectedSource.Id.
            await ConfigDbHandler.SetSubCategory(SelectedSource.Id, categoryId);
            NoticeManager.Instance.Enqueue(ResUI.OperationSuccess);
            RequestClose?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            NoticeManager.Instance.Enqueue(ResUI.OperationFailed);
        }
    }

    private async Task<ProfileItem?> SelectProfileAsync()
    {
        var profileSelectViewModel = new ProfilesSelectViewModel();
        profileSelectViewModel.SetConfigTypeFilter([EConfigType.Custom], exclude: true);
        var result = await AppManager.Instance.WindowDialog.ShowDialogAsync(profileSelectViewModel);
        if (result != true)
        {
            return null;
        }
        var profileItem = await profileSelectViewModel.GetProfileItem();
        return profileItem;
    }
}
