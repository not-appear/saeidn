using System.Windows.Controls;
using System.Windows.Data;
using MaterialDesignThemes.Wpf;
using v2rayN.Base;

namespace v2rayN.Views;

public partial class SubSettingWindow
{
    // SaeidN S25: grouped/filtered view over the flat SubItems list —
    // category sections (collapsible, counts in headers), uncategorized
    // last, search across name/URL/category. View-only sorting, so the
    // subscriptions' own Sort order is untouched.
    private CollectionViewSource? _view;

    public SubSettingWindow()
    {
        InitializeComponent();

        // SaeidN S27: grouped DataGrid star widths can solve to
        // MinColumnWidth on first (empty) layout and never re-solve,
        // blanking all rows. Re-assert star widths after load/resize.
        Loaded += (_, _) => ResolveColumnWidths();
        SizeChanged += (_, _) => ResolveColumnWidths();
        Closing += SubSettingWindow_Closing;
        lstSubscription.MouseDoubleClick += LstSubscription_MouseDoubleClick;
        lstSubscription.SelectionChanged += LstSubscription_SelectionChanged;
        lstSubscription.ContextMenuOpening += LstSubscription_ContextMenuOpening;
        menuClose.Click += menuClose_Click;

        this.WhenActivated(disposables =>
        {
            _view = new CollectionViewSource { Source = ViewModel.SubItems };
            _view.SortDescriptions.Add(new SortDescription(nameof(SubItem.CategorySort), ListSortDirection.Ascending));
            _view.SortDescriptions.Add(new SortDescription(nameof(SubItem.CategoryName), ListSortDirection.Ascending));
            _view.SortDescriptions.Add(new SortDescription(nameof(SubItem.Sort), ListSortDirection.Ascending));
            _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SubItem.CategoryName)));
            _view.Filter += (_, e) =>
                e.Accepted = e.Item is SubItem item
                             && SubCategoryLogic.MatchesFilter(item, ViewModel.SearchText);
            lstSubscription.ItemsSource = _view.View;
            this.Bind(ViewModel, vm => vm.SelectedSource, v => v.lstSubscription.SelectedItem).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SearchText, v => v.txtSearch.Text).DisposeWith(disposables);
            ViewModel.WhenAnyValue(x => x.SearchText)
                .Subscribe(_ =>
                {
                    _view?.View.Refresh();
                    // SaeidN S27: Refresh can re-trigger the collapsed
                    // star-width solve; re-assert after layout settles.
                    Dispatcher.BeginInvoke(ResolveColumnWidths,
                        System.Windows.Threading.DispatcherPriority.Loaded);
                })
                .DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.SubAddCmd, v => v.menuSubAdd).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubDeleteCmd, v => v.menuSubDelete).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubEditCmd, v => v.menuSubEdit).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubShareCmd, v => v.menuSubShare).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.SubAddCmd, v => v.menuSubAdd2).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubDeleteCmd, v => v.menuSubDelete2).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubEditCmd, v => v.menuSubEdit2).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubShareCmd, v => v.menuSubShare2).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveTopCmd, v => v.menuMoveTop).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveUpCmd, v => v.menuMoveUp).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveDownCmd, v => v.menuMoveDown).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveBottomCmd, v => v.menuMoveBottom).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CategoriesCmd, v => v.menuCategories).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CategoriesCmd, v => v.menuManageCategories).DisposeWith(disposables);

            ViewModel.ShowYesNoInteraction.RegisterHandler(interaction =>
            {
                var message = interaction.Input;
                var result = UI.ShowYesNo(message) != MessageBoxResult.No;
                interaction.SetOutput(result);
            }).DisposeWith(disposables);

            ViewModel.ShareSubInteraction.RegisterHandler(async interaction =>
            {
                var url = interaction.Input;
                if (url.IsNullOrEmpty())
                {
                    interaction.SetOutput(RxVoid.Default);
                    return;
                }
                await ShareSub(url);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);
        });
        WindowsUtils.SetDarkBorder(this, ConfigTextHandler.Config.UiItem.CurrentTheme);
    }

    // SaeidN S27: force WPF to re-solve star column widths. Assigning a
    // fresh star DataGridLength invalidates the cached (possibly
    // collapsed-to-20px) solve; MinWidth floors in XAML bound the result.
    private void ResolveColumnWidths()
    {
        foreach (var column in lstSubscription.Columns)
        {
            if (column.Width.IsStar)
            {
                column.Width = new DataGridLength(column.Width.Value, DataGridLengthUnitType.Star);
            }
        }
    }

    private async Task ShareSub(string url)
    {
        if (url.IsNullOrEmpty())
        {
            return;
        }
        var img = QRCodeWindowsUtils.GetQRCode(url);
        var dialog = new QrcodeView()
        {
            imgQrcode = { Source = img },
            txtContent = { Text = url },
        };

        await DialogHost.Show(dialog, "SubDialog");
    }

    private void SubSettingWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (ViewModel?.IsModified == true)
        {
            DialogResult = true;
        }
    }

    private void LstSubscription_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        ViewModel?.EditSubAsync(false);
    }

    // SaeidN S25: "Set category" submenu for the selected row(s),
    // rebuilt on each opening with the current category checked.
    private async void LstSubscription_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ViewModel == null)
        {
            return;
        }
        menuSetCategory.IsEnabled = ViewModel.SelectedSource?.Id.IsNotEmpty() == true;
        await SubCategoryMenu.FillAsync(
            menuSetCategory,
            ViewModel.SelectedSource,
            categoryId => ViewModel.AssignSelectedCategoryAsync(categoryId),
            name => ViewModel.CreateAndAssignCategoryAsync(name));
    }

    private void LstSubscription_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (ViewModel != null)
        {
            ViewModel.SelectedSources = lstSubscription.SelectedItems.Cast<SubItem>().ToList();
        }
    }

    private void menuClose_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (ViewModel?.IsModified == true)
        {
            DialogResult = true;
        }
        else
        {
            Close();
        }
    }
    // SaeidN S26: persisted category collapse (see SubCategoryExpander);
    // IsModified makes the main window reload with the new state.
    private void CategoryExpander_Expanded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (ViewModel != null)
        {
            ViewModel.IsModified = true;
        }
        SubCategoryExpander.OnExpanded(sender, e);
    }

    private void CategoryExpander_Collapsed(object sender, System.Windows.RoutedEventArgs e)
    {
        if (ViewModel != null)
        {
            ViewModel.IsModified = true;
        }
        SubCategoryExpander.OnCollapsed(sender, e);
    }
}
