using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;
using v2rayN.Base;
using Point = System.Windows.Point;

namespace v2rayN.Views;

public partial class ProfilesView
{
    private static Config _config;
    private static readonly string _tag = "ProfilesView";
    // SaeidN S29: amber of the ★ row star, for the Favorites button's
    // highlighted state while the Favorites group is selected.
    private static readonly SolidColorBrush FavoritesActiveBrush = CreateFrozenBrush(0xF5, 0x9E, 0x0B);

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public ProfilesView()
    {
        InitializeComponent();

        _config = ConfigTextHandler.Config;

        btnAutofitColumnWidth.Click += BtnAutofitColumnWidth_Click;
        txtServerFilter.PreviewKeyDown += TxtServerFilter_PreviewKeyDown;
        lstProfiles.PreviewKeyDown += LstProfiles_PreviewKeyDown;
        lstProfiles.SelectionChanged += LstProfiles_SelectionChanged;
        lstProfiles.LoadingRow += LstProfiles_LoadingRow;
        menuSelectAll.Click += menuSelectAll_Click;
        // SaeidN S25: category assignment for the selected subscription.
        cmbGroup.ContextMenuOpening += CmbGroup_ContextMenuOpening;
        // SaeidN S28: Favorites menu header follows the selection.
        lstProfiles.ContextMenuOpening += LstProfiles_ContextMenuOpening;
        menuManageCategories.Click += MenuManageCategories_Click;
        // SaeidN S32: download+upload speed test window.
        menuSpeedTestWindow.Click += MenuSpeedTestWindow_Click;
        btnSpeedTestWindow.Click += MenuSpeedTestWindow_Click;
        menuSpeedTestHistory.Click += MenuSpeedTestHistory_Click;

        if (_config.UiItem.EnableDragDropSort)
        {
            lstProfiles.AllowDrop = true;
            lstProfiles.PreviewMouseLeftButtonDown += LstProfiles_PreviewMouseLeftButtonDown;
            lstProfiles.MouseMove += LstProfiles_MouseMove;
            lstProfiles.DragEnter += LstProfiles_DragEnter;
            lstProfiles.Drop += LstProfiles_Drop;
        }

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.ProfileItems, v => v.lstProfiles.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedProfile, v => v.lstProfiles.SelectedItem).DisposeWith(disposables);

            // SaeidN: searchable group dropdown + recent-group chips
            GroupSelector.Attach(cmbGroup, ViewModel.SubItems, () => ViewModel.SelectedSub, hideHiddenCategories: true).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedSubGroup, v => v.cmbGroup.SelectedItem).DisposeWith(disposables);
            // SaeidN S20: selected sub's config count beside the box.
            this.OneWayBind(ViewModel, vm => vm.SelectedSubCountText, v => v.txtSelectedSubCount.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.PinnedSubItems, v => v.lstPinnedGroup.ItemsSource).DisposeWith(disposables);
            // SaeidN S12: Stop test button, visible only while testing
            this.BindCommand(ViewModel, vm => vm.StopSpeedtestCmd, v => v.btnStopSpeedtest).DisposeWith(disposables);
            ViewModel.WhenAnyValue(x => x.IsSpeedTesting)
                .Subscribe(testing => btnStopSpeedtest.Visibility = testing ? Visibility.Visible : Visibility.Collapsed)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.ServerFilter, v => v.txtServerFilter.Text).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddSubCmd, v => v.btnAddSub).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.EditSubCmd, v => v.btnEditSub).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.EditSubCmd, v => v.menuSubEdit).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddSubCmd, v => v.menuSubAdd).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.DeleteSubCmd, v => v.menuSubDelete).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.TogglePinSelectedSubCmd, v => v.btnPinSub).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.CanPinSelectedSub, v => v.btnPinSub.IsEnabled).DisposeWith(disposables);
            // SaeidN S28: Favorites empty state + no edit-subscription there.
            this.OneWayBind(ViewModel, vm => vm.ShowFavoritesEmpty, v => v.txtFavoritesEmpty.Visibility,
                show => show ? Visibility.Visible : Visibility.Collapsed).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.CanEditSelectedSub, v => v.btnEditSub.IsEnabled).DisposeWith(disposables);
            // SaeidN S29: star button beside the filter box (toggle into
            // Favorites / back), its ☆/★ + count text, and the amber
            // highlight while Favorites is selected. Set from code: a
            // XAML DataTrigger would bind to the never-set DataContext.
            this.BindCommand(ViewModel, vm => vm.ToggleFavoritesGroupCmd, v => v.btnFavorites).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.FavoritesButtonText, v => v.txtFavoritesButton.Text).DisposeWith(disposables);
            ViewModel.WhenAnyValue(x => x.IsFavoritesSelected)
                .Subscribe(active =>
                {
                    if (active)
                    {
                        btnFavorites.Background = FavoritesActiveBrush;
                        btnFavorites.BorderBrush = FavoritesActiveBrush;
                        btnFavorites.Foreground = Brushes.Black;
                        txtFavoritesButton.FontWeight = FontWeights.Bold;
                    }
                    else
                    {
                        btnFavorites.ClearValue(Button.BackgroundProperty);
                        btnFavorites.ClearValue(Button.BorderBrushProperty);
                        btnFavorites.ClearValue(Button.ForegroundProperty);
                        txtFavoritesButton.FontWeight = FontWeights.Normal;
                    }
                })
                .DisposeWith(disposables);

            //servers delete
            this.BindCommand(ViewModel, vm => vm.EditServerCmd, v => v.menuEditServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RemoveServerCmd, v => v.menuRemoveServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RemoveDuplicateServerCmd, v => v.menuRemoveDuplicateServer).DisposeWith(disposables);
            // PattN: no "Remove insecure configs" menu item (ProfilesView.xaml)
            // this.BindCommand(ViewModel, vm => vm.RemoveInsecureServerCmd, v => v.menuRemoveInsecureServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CopyServerCmd, v => v.menuCopyServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SetDefaultServerCmd, v => v.menuSetDefaultServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ToggleFavoriteCmd, v => v.menuToggleFavorite).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ShareServerCmd, v => v.menuShareServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.GenGroupAllServerCmd, v => v.menuGenGroupAllServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.GenGroupRegionServerCmd, v => v.menuGenGroupRegionServer).DisposeWith(disposables);

            //servers move
            this.OneWayBind(ViewModel, vm => vm.SubItems, v => v.cmbMoveToGroup.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedMoveToGroup, v => v.cmbMoveToGroup.SelectedItem).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.MoveTopCmd, v => v.menuMoveTop).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveUpCmd, v => v.menuMoveUp).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveDownCmd, v => v.menuMoveDown).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveBottomCmd, v => v.menuMoveBottom).DisposeWith(disposables);

            //servers ping
            this.BindCommand(ViewModel, vm => vm.MixedTestServerCmd, v => v.menuMixedTestServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.TcpingServerCmd, v => v.menuTcpingServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RealPingServerCmd, v => v.menuRealPingServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.UdpTestServerCmd, v => v.menuUdpTestServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SpeedServerCmd, v => v.menuSpeedServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SortServerResultCmd, v => v.menuSortServerResult).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RemoveInvalidServerResultCmd, v => v.menuRemoveInvalidServerResult).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.KeepTop100Cmd, v => v.menuKeepTop100).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.KeepTop200Cmd, v => v.menuKeepTop200).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.FastRealPingCmd, v => v.btnFastRealPing).DisposeWith(disposables);

            //servers export
            this.BindCommand(ViewModel, vm => vm.Export2ClientConfigCmd, v => v.menuExport2ClientConfig).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.Export2ClientConfigClipboardCmd, v => v.menuExport2ClientConfigClipboard).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.Export2ShareUrlCmd, v => v.menuExport2ShareUrl).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.Export2ShareUrlBase64Cmd, v => v.menuExport2ShareUrlBase64).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.Export2InnerUriCmd, v => v.menuExport2InnerUri).DisposeWith(disposables);

            ViewModel.ShowYesNoInteraction.RegisterHandler(interaction =>
            {
                var message = interaction.Input;
                var result = UI.ShowYesNo(message) != MessageBoxResult.No;
                interaction.SetOutput(result);
            }).DisposeWith(disposables);

            ViewModel.SaveFileDialogInteraction.RegisterHandler(async interaction =>
            {
                var viewModel = ViewModel;
                if (viewModel is null)
                {
                    interaction.SetOutput(false);
                    return;
                }
                var profileItem = interaction.Input;
                if (UI.SaveFileDialog(out var fileName, "Config|*.json") != true)
                {
                    interaction.SetOutput(false);
                    return;
                }
                await viewModel.Export2ClientConfigResult(fileName, profileItem);
                interaction.SetOutput(true);
            }).DisposeWith(disposables);

            ViewModel.SetClipboardDataInteraction.RegisterHandler(interaction =>
            {
                var strData = interaction.Input;
                WindowsUtils.SetClipboardData(strData);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            ViewModel.ProfilesFocusInteraction.RegisterHandler(interaction =>
            {
                // SaeidN: answer immediately and focus via the dispatcher.
                // The handler can be invoked off the UI thread; calling
                // Focus() there throws before SetOutput and stalls the
                // serialized selection pipeline behind this interaction.
                interaction.SetOutput(RxVoid.Default);
                Application.Current?.Dispatcher.BeginInvoke(
                    () => lstProfiles.Focus(), DispatcherPriority.Background);
            }).DisposeWith(disposables);

            ViewModel.ShareServerInteraction.RegisterHandler(async interaction =>
            {
                var url = interaction.Input;
                if (url.IsNullOrEmpty())
                {
                    interaction.SetOutput(RxVoid.Default);
                    return;
                }
                await ShareServer(url);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            ViewModel.DispatcherRefreshServersBizInteraction.RegisterHandler(interaction =>
            {
                // SaeidN: never block the refresh pipeline on the UI thread.
                Application.Current?.Dispatcher.BeginInvoke(RefreshServersBiz, DispatcherPriority.Normal);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            // SaeidN S11: smart select / auto-fallback moved the selection;
            // scroll the winner into view (explicit user-visible switch,
            // unlike a group change where deep scroll stays limited).
            ViewModel.ScrollToSelectedInteraction.RegisterHandler(interaction =>
            {
                interaction.SetOutput(RxVoid.Default);
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (lstProfiles.SelectedItem != null)
                    {
                        lstProfiles.ScrollIntoView(lstProfiles.SelectedItem, null);
                    }
                }, DispatcherPriority.Background);
            }).DisposeWith(disposables);

            ViewModel.AdjustMainLvColWidthInteraction.RegisterHandler(interaction =>
            {
                AutofitColumnWidth();
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            AppEvents.AppExitRequested
              .AsObservable()
              .ObserveOn(RxSchedulers.MainThreadScheduler)
              .Subscribe(_ => StorageUI())
              .DisposeWith(disposables);
        });

        RestoreUI();
    }

    #region Event

    public async Task ShareServer(string url)
    {
        var img = QRCodeWindowsUtils.GetQRCode(url);
        var dialog = new QrcodeView()
        {
            imgQrcode = { Source = img },
            txtContent = { Text = url },
        };

        await DialogHost.Show(dialog, "RootDialog");
    }

    public void RefreshServersBiz()
    {
        var stopwatch = Stopwatch.StartNew();
        // SaeidN: ScrollIntoView deep into a 10k-row virtualized grid can
        // force measuring thousands of rows; only scroll for near rows.
        if (lstProfiles.SelectedIndex is >= 0 and < 500)
        {
            lstProfiles.ScrollIntoView(lstProfiles.SelectedItem, null);
        }
        // SaeidN: a Background-priority callback runs after pending render
        // work, so this marker separates "swap done" from "grid rendered"
        // in the log when a group switch hangs.
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            Logging.SaveLog(
                $"ProfilesView renderDone rows={lstProfiles.Items.Count} ms={stopwatch.ElapsedMilliseconds}");
        }, DispatcherPriority.Background);
    }

    private void LstProfiles_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (ViewModel != null)
        {
            ViewModel.SelectedProfiles = lstProfiles.SelectedItems.Cast<ProfileItemModel>().ToList();
        }
    }

    private void LstProfiles_LoadingRow(object? sender, DataGridRowEventArgs e)
    {
        e.Row.Header = $" {e.Row.GetIndex() + 1}";
    }

    private void LstProfiles_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_config.UiItem.DoubleClick2Activate)
        {
            ViewModel?.SetDefaultServer();
        }
        else
        {
            ViewModel?.EditServerAsync();
        }
    }

    private void LstProfiles_ColumnHeader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not DataGridColumnHeader colHeader || colHeader.TabIndex < 0 || colHeader.Column == null)
        {
            return;
        }

        var colName = ((MyDGTextColumn)colHeader.Column).ExName;
        ViewModel?.SortServer(colName);
    }

    // SaeidN S28: star button on a row toggles Favorites for that config.
    private void FavoriteStar_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: ProfileItemModel row })
        {
            _ = ViewModel?.ToggleFavoriteAsync(row);
        }
    }

    // A double-click on the star must not also connect/edit the row.
    private void FavoriteStar_PreviewMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    private void LstProfiles_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var rows = ViewModel?.SelectedProfiles is { Count: > 0 } selected
            ? selected
            : ViewModel?.SelectedProfile != null
                ? new List<ProfileItemModel> { ViewModel.SelectedProfile }
                : [];
        menuToggleFavorite.Header = rows.Count > 0 && rows.All(t => t.IsFavorite)
            ? "☆ Remove from Favorites"
            : "★ Add to Favorites";
        // S33: per-config speed history only when the config has any.
        menuSpeedTestHistory.IsEnabled = rows.Count == 1 && rows[0].HasSpeedTest;
    }

    private void menuSelectAll_Click(object sender, RoutedEventArgs e)
    {
        lstProfiles.SelectAll();
    }

    private void LstProfiles_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl))
        {
            switch (e.Key)
            {
                case Key.A:
                    menuSelectAll_Click(null, null);
                    break;

                case Key.C:
                    ViewModel?.Export2ShareUrlAsync(false);
                    break;

                case Key.D:
                    ViewModel?.EditServerAsync();
                    break;

                case Key.F:
                    ViewModel?.ShareServerAsync();
                    break;

                case Key.O:
                    ViewModel?.ServerSpeedtest(ESpeedActionType.Tcping);
                    break;

                case Key.R:
                    ViewModel?.ServerSpeedtest(ESpeedActionType.Realping);
                    break;

                case Key.T:
                    ViewModel?.ServerSpeedtest(ESpeedActionType.Speedtest);
                    break;

                case Key.E:
                    ViewModel?.ServerSpeedtest(ESpeedActionType.Mixedtest);
                    break;
            }
        }
        else
        {
            switch (e.Key)
            {
                case Key.Enter:
                    //case Key.Return:
                    ViewModel?.SetDefaultServer();
                    break;

                case Key.Delete:
                case Key.Back:
                    ViewModel?.RemoveServerAsync();
                    break;

                case Key.T:
                    ViewModel?.MoveServer(EMove.Top);
                    break;

                case Key.U:
                    ViewModel?.MoveServer(EMove.Up);
                    break;

                case Key.D:
                    ViewModel?.MoveServer(EMove.Down);
                    break;

                case Key.B:
                    ViewModel?.MoveServer(EMove.Bottom);
                    break;

                case Key.Escape:
                    ViewModel?.ServerSpeedtestStop();
                    break;
            }
        }
    }

    // SaeidN S12: pinned chip click switches group (same path as dropdown).
    private void PinnedChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SubItem sub })
        {
            ViewModel?.SelectSubCmd.Execute(sub).Subscribe();
        }
    }

    // SaeidN: right-click a pinned chip to unpin it.
    private void PinnedChipUnpin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SubItem sub })
        {
            ViewModel?.TogglePinSubCmd.Execute(sub).Subscribe();
        }
    }

    // SaeidN S25: "Set category" submenu of the group selector, built
    // fresh on each opening for the currently selected subscription.
    private async void CmbGroup_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var sub = ViewModel?.SelectedSub;
        // SaeidN S28: "All" and Favorites are not subscriptions.
        var isRealSub = sub?.Id.IsNotEmpty() == true && !FavoritesLogic.IsFavoritesGroup(sub.Id);
        menuSetCategory.IsEnabled = isRealSub;
        menuSubEdit.IsEnabled = isRealSub;
        menuSubDelete.IsEnabled = isRealSub;
        if (ViewModel == null || sub == null)
        {
            return;
        }
        await SubCategoryMenu.FillAsync(
            menuSetCategory,
            sub,
            categoryId => ViewModel.AssignSubCategoryAsync(sub, categoryId),
            name => ViewModel.CreateAndAssignSubCategoryAsync(sub, name));
    }

    // SaeidN S32/S33: open the speed test window for the current group
    // and selection. The grid multi-selection pre-ticks the checkbox
    // list; nothing is tested until he presses GO there. Star/Set
    // active inside the window go through this view model, so guards,
    // reload and the active marker behave exactly like the main list.
    private async void MenuSpeedTestWindow_Click(object sender, RoutedEventArgs e)
        => await OpenSpeedTestWindowAsync(historyFilterIndexId: null);

    // S33: right-click a config with the "Speed" mark -> its history.
    private async void MenuSpeedTestHistory_Click(object sender, RoutedEventArgs e)
    {
        var id = ViewModel?.SelectedProfile?.IndexId;
        if (id.IsNotEmpty())
        {
            await OpenSpeedTestWindowAsync(id);
        }
    }

    private async Task OpenSpeedTestWindowAsync(string? historyFilterIndexId)
    {
        if (ViewModel == null)
        {
            return;
        }
        var sub = ViewModel.SelectedSub;
        var preselected = (ViewModel.SelectedProfiles ?? [])
            .Where(t => t?.IndexId.IsNotEmpty() == true)
            .Select(t => t.IndexId)
            .ToList();
        var profiles = ViewModel;
        var viewModel = new SpeedTestViewModel(
            sub?.Id ?? string.Empty,
            sub?.Remarks ?? string.Empty,
            sub?.ServerCount ?? ViewModel.ProfileItems.Count,
            ViewModel.SelectedProfile?.IndexId,
            ViewModel.SelectedProfile?.Remarks ?? string.Empty,
            preselected,
            historyFilterIndexId,
            setActiveAsync: id => profiles.SetDefaultServer(id),
            setFavoriteAsync: (id, fav) => profiles.SetFavoriteByIdAsync(id, fav));
        await AppManager.Instance.WindowDialog.ShowDialogAsync(viewModel);
        // S33: "Speed" marks / stars / active pill may have changed.
        await ViewModel.RefreshServers();
    }

    private async void MenuManageCategories_Click(object sender, RoutedEventArgs e)
    {
        var manager = new SubCategoriesViewModel();
        await AppManager.Instance.WindowDialog.ShowDialogAsync(manager);
        if (manager.IsModified && ViewModel != null)
        {
            await ViewModel.RefreshSubscriptions();
        }
    }

    // SaeidN S25: "Set category" on a pinned chip.
    private async void PinnedChipCategory_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem menuItem
            && menuItem.DataContext is SubItem sub
            && ViewModel != null)
        {
            await SubCategoryMenu.FillAsync(
                menuItem,
                sub,
                categoryId => ViewModel.AssignSubCategoryAsync(sub, categoryId),
                name => ViewModel.CreateAndAssignSubCategoryAsync(sub, name));
        }
    }

    private void BtnAutofitColumnWidth_Click(object sender, RoutedEventArgs e)
    {
        AutofitColumnWidth();
    }

    private void AutofitColumnWidth()
    {
        // SaeidN: autofit measures every row; with 10k+ profiles that freezes
        // the window, so keep the saved widths instead.
        if (lstProfiles.Items.Count > 1000)
        {
            return;
        }
        try
        {
            foreach (var it in lstProfiles.Columns)
            {
                it.Width = new DataGridLength(1, DataGridLengthUnitType.Auto);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private void TxtServerFilter_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Return)
        {
            ViewModel?.RefreshServers();
        }
    }

    #endregion Event

    #region UI

    private void RestoreUI()
    {
        try
        {
            var lvColumnItem = _config.UiItem.MainColumnItem.OrderBy(t => t.Index).ToList();
            var displayIndex = 0;
            foreach (var item in lvColumnItem)
            {
                foreach (var item2 in lstProfiles.Columns.OfType<MyDGTextColumn>())
                {
                    if (item2.ExName == item.Name)
                    {
                        if (item.Width < 0)
                        {
                            item2.Visibility = Visibility.Hidden;
                        }
                        else
                        {
                            item2.Width = item.Width;
                            item2.DisplayIndex = displayIndex++;
                        }
                        if (item.Name.StartsWith("to", StringComparison.CurrentCultureIgnoreCase))
                        {
                            item2.Visibility = _config.GuiItem.EnableStatistics ? Visibility.Visible : Visibility.Hidden;
                        }
                        if (item.Name.Equals("IpInfo", StringComparison.CurrentCultureIgnoreCase))
                        {
                            item2.Visibility = _config.SpeedTestItem.IPAPIUrl.IsNotEmpty() && !_config.UiItem.HideColumnIpInfo ? Visibility.Visible : Visibility.Hidden;
                        }
                    }
                }
            }
            // SaeidN S28: the star column is always first; saved column
            // order predates it and would otherwise push it aside.
            colFavorite.DisplayIndex = 0;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private void StorageUI()
    {
        try
        {
            List<ColumnItem> lvColumnItem = [];
            foreach (var item2 in lstProfiles.Columns.OfType<MyDGTextColumn>())
            {
                lvColumnItem.Add(new()
                {
                    Name = item2.ExName,
                    Width = (int)(item2.Visibility == Visibility.Visible ? item2.ActualWidth : -1),
                    Index = item2.DisplayIndex
                });
            }
            _config.UiItem.MainColumnItem = lvColumnItem;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    #endregion UI

    #region Drag and Drop

    private Point startPoint = new();
    private int startIndex = -1;
    private readonly string formatData = "ProfileItemModel";

    /// <summary>
    /// Helper to search up the VisualTree
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="current"></param>
    /// <returns></returns>
    private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        do
        {
            if (current is T)
            {
                return (T)current;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        while (current != null);
        return null;
    }

    private void LstProfiles_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Get current mouse position
        startPoint = e.GetPosition(null);
    }

    private void LstProfiles_MouseMove(object sender, MouseEventArgs e)
    {
        // Get the current mouse position
        var mousePos = e.GetPosition(null);
        var diff = startPoint - mousePos;

        if (e.LeftButton == MouseButtonState.Pressed &&
            (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                   Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance))
        {
            // Get the dragged Item
            if (sender is not DataGrid listView)
            {
                return;
            }

            var listViewItem = FindAncestor<DataGridRow>((DependencyObject)e.OriginalSource);
            if (listViewItem == null)
            {
                return;           // Abort
            }
            // Find the data behind the ListViewItem
            var item = (ProfileItemModel)listView.ItemContainerGenerator.ItemFromContainer(listViewItem);
            if (item == null)
            {
                return;                   // Abort
            }
            // Initialize the drag & drop operation
            startIndex = lstProfiles.SelectedIndex;
            DataObject dragData = new(formatData, item);
            DragDrop.DoDragDrop(listViewItem, dragData, DragDropEffects.Copy | DragDropEffects.Move);
        }
    }

    private void LstProfiles_DragEnter(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(formatData) || sender != e.Source)
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void LstProfiles_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(formatData) && sender == e.Source)
        {
            // Get the drop Item destination
            if (sender is not DataGrid listView)
            {
                return;
            }

            var listViewItem = FindAncestor<DataGridRow>((DependencyObject)e.OriginalSource);
            if (listViewItem == null)
            {
                // Abort
                e.Effects = DragDropEffects.None;
                return;
            }
            // Find the data behind the Item
            var item = (ProfileItemModel)listView.ItemContainerGenerator.ItemFromContainer(listViewItem);
            if (item == null)
            {
                return;
            }
            // Move item into observable collection
            // (this will be automatically reflected to lstView.ItemsSource)
            e.Effects = DragDropEffects.Move;

            ViewModel?.MoveServerTo(startIndex, item);

            startIndex = -1;
        }
    }

    #endregion Drag and Drop

    // SaeidN S26: persisted category collapse (see SubCategoryExpander).
    private void CategoryExpander_Expanded(object sender, System.Windows.RoutedEventArgs e)
        => SubCategoryExpander.OnExpanded(sender, e);

    private void CategoryExpander_Collapsed(object sender, System.Windows.RoutedEventArgs e)
        => SubCategoryExpander.OnCollapsed(sender, e);
}
