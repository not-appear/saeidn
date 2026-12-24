using Avalonia.Controls.DataGridFiltering;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;
using DialogHostAvalonia;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views;

public partial class ProfilesView : ReactiveUserControl<ProfilesViewModel>
{
    private static Config _config;
    private static readonly string _tag = "ProfilesView";
    private bool _isDndRegistered = false;
    private readonly Dictionary<DataGridColumn, FlyoutBase> _columnFilterFlyouts = [];

    public ProfilesView()
    {
        InitializeComponent();

        _config = ConfigTextHandler.Config;

        // SaeidN: after searching the group dropdown without picking, show the
        // real selected group again.
        cmbGroup.LostFocus += (_, _) =>
        {
            if (ViewModel?.SelectedSub != null && cmbGroup.SelectedItem == null)
            {
                cmbGroup.SelectedItem = ViewModel.SelectedSub;
                cmbGroup.Text = ViewModel.SelectedSub.Remarks;
            }
        };
        menuSelectAll.Click += menuSelectAll_Click;
        // SaeidN S28: Favorites menu header follows the selection.
        if (lstProfiles.ContextMenu != null)
        {
            lstProfiles.ContextMenu.Opening += LstProfiles_ContextMenuOpening;
        }
        btnAutofitColumnWidth.Click += BtnAutofitColumnWidth_Click;
        txtServerFilter.KeyDown += TxtServerFilter_KeyDown;
        lstProfiles.KeyDown += LstProfiles_KeyDown;
        lstProfiles.SelectionChanged += lstProfiles_SelectionChanged;
        lstProfiles.DoubleTapped += LstProfiles_DoubleTapped;
        lstProfiles.Sorting += LstProfiles_Sorting;
        SetupColumnHeaderContextMenu();
        SetupColumnFiltering();

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.ProfileItems, v => v.lstProfiles.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedProfile, v => v.lstProfiles.SelectedItem).DisposeWith(disposables);

            // SaeidN: searchable group dropdown (ItemsSource in XAML) + recent chips.
            // SelectedSubGroup ignores the transient null while typing a search.
            this.Bind(ViewModel, vm => vm.SelectedSubGroup, v => v.cmbGroup.SelectedItem).DisposeWith(disposables);
            // SaeidN S20: selected sub's config count beside the box.
            this.OneWayBind(ViewModel, vm => vm.SelectedSubCountText, v => v.txtSelectedSubCount.Text).DisposeWith(disposables);
            ViewModel.WhenAnyValue(x => x.SelectedSub)
                .Subscribe(sub =>
                {
                    if (sub != null && cmbGroup.Text != sub.Remarks)
                    {
                        cmbGroup.Text = sub.Remarks;
                    }
                })
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.ServerFilter, v => v.txtServerFilter.Text).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddSubCmd, v => v.btnAddSub).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.EditSubCmd, v => v.btnEditSub).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.EditSubCmd, v => v.menuSubEdit).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddSubCmd, v => v.menuSubAdd).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.DeleteSubCmd, v => v.menuSubDelete).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.TogglePinSelectedSubCmd, v => v.btnPinSub).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.CanPinSelectedSub, v => v.btnPinSub.IsEnabled).DisposeWith(disposables);
            // SaeidN S28: no edit-subscription in Favorites/"All".
            this.OneWayBind(ViewModel, vm => vm.CanEditSelectedSub, v => v.btnEditSub.IsEnabled).DisposeWith(disposables);
            // SaeidN S29: star button beside the filter box (toggle into
            // Favorites / back), its ☆/★ + count text, amber highlight
            // while Favorites is selected.
            this.BindCommand(ViewModel, vm => vm.ToggleFavoritesGroupCmd, v => v.btnFavorites).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.FavoritesButtonText, v => v.txtFavoritesButton.Text).DisposeWith(disposables);
            ViewModel.WhenAnyValue(x => x.IsFavoritesSelected)
                .Subscribe(active => btnFavorites.Classes.Set("favoritesActive", active))
                .DisposeWith(disposables);
            // SaeidN S12: Stop test button, visible only while testing
            this.BindCommand(ViewModel, vm => vm.StopSpeedtestCmd, v => v.btnStopSpeedtest).DisposeWith(disposables);
            ViewModel.WhenAnyValue(x => x.IsSpeedTesting)
                .Subscribe(testing => btnStopSpeedtest.IsVisible = testing)
                .DisposeWith(disposables);

            //servers delete
            this.BindCommand(ViewModel, vm => vm.EditServerCmd, v => v.menuEditServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RemoveServerCmd, v => v.menuRemoveServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RemoveDuplicateServerCmd, v => v.menuRemoveDuplicateServer).DisposeWith(disposables);
            // PattN: no "Remove insecure configs" menu item (ProfilesView.axaml)
            // this.BindCommand(ViewModel, vm => vm.RemoveInsecureServerCmd, v => v.menuRemoveInsecureServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CopyServerCmd, v => v.menuCopyServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SetDefaultServerCmd, v => v.menuSetDefaultServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ToggleFavoriteCmd, v => v.menuToggleFavorite).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ShareServerCmd, v => v.menuShareServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.GenGroupAllServerCmd, v => v.menuGenGroupAllServer).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.GenGroupRegionServerCmd, v => v.menuGenGroupRegionServer).DisposeWith(disposables);

            //servers move
            //this.OneWayBind(ViewModel, vm => vm.SubItems, v => v.cmbMoveToGroup.ItemsSource).DisposeWith(disposables);
            //this.Bind(ViewModel, vm => vm.SelectedMoveToGroup, v => v.cmbMoveToGroup.SelectedItem).DisposeWith(disposables);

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

            if (_config.UiItem.EnableDragDropSort && !_isDndRegistered)
            {
                DataGridDragSort.Attach(lstProfiles, new ProfileRowDropHandler(ViewModel), DataGridRowDragHandle.RowHeaderAndRow);
                _isDndRegistered = true;
            }

            ViewModel.ShowYesNoInteraction.RegisterHandler(async interaction =>
            {
                var message = interaction.Input;
                var result = await UI.ShowYesNo(message);
                interaction.SetOutput(result == ButtonResult.Yes);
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
                var fileName = await UI.SaveFileDialog("");
                if (fileName.IsNullOrEmpty())
                {
                    interaction.SetOutput(false);
                    return;
                }
                await viewModel.Export2ClientConfigResult(fileName, profileItem);
                interaction.SetOutput(true);
            }).DisposeWith(disposables);

            ViewModel.SetClipboardDataInteraction.RegisterHandler(async interaction =>
            {
                var strData = interaction.Input;
                await AvaUtils.SetClipboardData(this, strData);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            ViewModel.ProfilesFocusInteraction.RegisterHandler(interaction =>
            {
                lstProfiles.Focus();
                interaction.SetOutput(RxVoid.Default);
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
                Dispatcher.UIThread.Post(RefreshServersBiz, DispatcherPriority.Default);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            // SaeidN S11: smart select / auto-fallback moved the selection;
            // scroll the winner into view.
            ViewModel.ScrollToSelectedInteraction.RegisterHandler(interaction =>
            {
                interaction.SetOutput(RxVoid.Default);
                Dispatcher.UIThread.Post(() =>
                {
                    if (lstProfiles.SelectedItem != null)
                    {
                        lstProfiles.ScrollIntoView(lstProfiles.SelectedItem, null);
                    }
                }, DispatcherPriority.Background);
            }).DisposeWith(disposables);

            ViewModel.AdjustMainLvColWidthInteraction.RegisterHandler(interaction =>
            {
                //AutofitColumnWidth();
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

    private async void LstProfiles_Sorting(object? sender, DataGridColumnEventArgs e)
    {
        e.Handled = true;

        if (ViewModel != null && e.Column?.Tag?.ToString() != null)
        {
            await ViewModel.SortServer(e.Column.Tag.ToString());
        }

        e.Handled = false;
    }

    #region Event

    public async Task ShareServer(string url)
    {
        if (url.IsNullOrEmpty())
        {
            return;
        }

        var dialog = new QrcodeView(url);
        await DialogHost.Show(dialog);
    }

    public void RefreshServersBiz()
    {
        // SaeidN: only scroll for near rows; deep ScrollIntoView in a
        // 10k-row grid can force measuring thousands of rows.
        if (lstProfiles.SelectedIndex is >= 0 and < 500)
        {
            lstProfiles.ScrollIntoView(lstProfiles.SelectedItem, null);
        }
    }

    private void lstProfiles_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ViewModel != null)
        {
            ViewModel.SelectedProfiles = lstProfiles.SelectedItems.Cast<ProfileItemModel>().ToList();
        }
    }

    private void LstProfiles_DoubleTapped(object? sender, TappedEventArgs e)
    {
        // SaeidN S28: double-clicking the star must not connect/edit.
        if ((e.Source as Control)?.FindAncestorOfType<Button>() != null)
        {
            return;
        }
        var source = e.Source as Border;
        if (source?.Name == "HeaderBackground")
        {
            return;
        }

        if (_config.UiItem.DoubleClick2Activate)
        {
            ViewModel?.SetDefaultServer();
        }
        else
        {
            ViewModel?.EditServerAsync();
        }
    }

    //private void LstProfiles_ColumnHeader_Click(object? sender, RoutedEventArgs e)
    //{
    //    var colHeader = sender as DataGridColumnHeader;
    //    if (colHeader == null || colHeader.TabIndex < 0 || colHeader.Column == null)
    //    {
    //        return;
    //    }

    //    var colName = ((MyDGTextColumn)colHeader.Column).ExName;
    //    ViewModel?.SortServer(colName);
    //}

    // SaeidN S12: pinned chip click switches group (same path as dropdown).
    private void PinnedChip_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: SubItem sub })
        {
            ViewModel?.SelectSubCmd.Execute(sub).Subscribe();
        }
    }

    // SaeidN: right-click a pinned chip to unpin it.
    private void PinnedChipUnpin_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: SubItem sub })
        {
            ViewModel?.TogglePinSubCmd.Execute(sub).Subscribe();
        }
    }

    // SaeidN S28: star button on a row toggles Favorites for that config.
    private void FavoriteStar_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Control { DataContext: ProfileItemModel row })
        {
            _ = ViewModel?.ToggleFavoriteAsync(row);
        }
    }

    private void LstProfiles_ContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var rows = ViewModel?.SelectedProfiles is { Count: > 0 } selected
            ? selected
            : ViewModel?.SelectedProfile != null
                ? new List<ProfileItemModel> { ViewModel.SelectedProfile }
                : [];
        menuToggleFavorite.Header = rows.Count > 0 && rows.All(t => t.IsFavorite)
            ? "☆ Remove from Favorites"
            : "★ Add to Favorites";
    }

    private void menuSelectAll_Click(object? sender, RoutedEventArgs e)
    {
        lstProfiles.SelectAll();
    }

    private void LstProfiles_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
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

    private void BtnAutofitColumnWidth_Click(object? sender, RoutedEventArgs e)
    {
        AutofitColumnWidth();
    }

    private void AutofitColumnWidth()
    {
        // SaeidN: autofit measures every row; skip it for very large lists.
        if (ViewModel?.ProfileItems.Count > 1000)
        {
            return;
        }
        try
        {
            //First scroll horizontally to the initial position to avoid the control crash bug
            if (lstProfiles.SelectedIndex >= 0)
            {
                lstProfiles.ScrollIntoView(lstProfiles.SelectedItem, lstProfiles.Columns[0]);
            }
            else
            {
                var model = lstProfiles.ItemsSource.Cast<ProfileItemModel>();
                if (model.Any())
                {
                    lstProfiles.ScrollIntoView(model.First(), lstProfiles.Columns[0]);
                }
                else
                {
                    return;
                }
            }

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

    private void TxtServerFilter_KeyDown(object? sender, KeyEventArgs e)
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
                foreach (var item2 in lstProfiles.Columns)
                {
                    if (item2.Tag == null)
                    {
                        continue;
                    }
                    if (item2.Tag.Equals(item.Name))
                    {
                        if (item.Width < 0)
                        {
                            item2.IsVisible = false;
                        }
                        else
                        {
                            item2.Width = new DataGridLength(item.Width, DataGridLengthUnitType.Pixel);
                            item2.DisplayIndex = displayIndex++;
                        }
                        if (item.Name.StartsWith("to", StringComparison.CurrentCultureIgnoreCase))
                        {
                            item2.IsVisible = _config.GuiItem.EnableStatistics;
                        }
                        if (item.Name.Equals("IpInfo", StringComparison.CurrentCultureIgnoreCase))
                        {
                            item2.IsVisible = _config.SpeedTestItem.IPAPIUrl.IsNotEmpty() && !_config.UiItem.HideColumnIpInfo;
                        }
                    }
                }
            }
            // SaeidN S28: saved column order predating the star column
            // would push it aside; it belongs first.
            if (!lvColumnItem.Any(t => t.Name == "Favorite"))
            {
                var star = lstProfiles.Columns.FirstOrDefault(t => t.Tag?.ToString() == "Favorite");
                if (star != null)
                {
                    star.DisplayIndex = 0;
                }
            }
            lstProfiles.FrozenColumnCount = _config.UiItem.FrozenColumnCount ?? 0;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private async void CopyIpInfo_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is MenuItem { CommandParameter: string text } && !text.IsNullOrEmpty())
            {
                await AvaUtils.SetClipboardData(this, text);
            }
        }
        catch
        {
            // Ignore
        }
    }

    private void StorageUI()
    {
        try
        {
            _config.UiItem.FrozenColumnCount = lstProfiles.FrozenColumnCount;
            List<ColumnItem> lvColumnItem = [];
            foreach (var item2 in lstProfiles.Columns)
            {
                if (item2.Tag == null)
                {
                    continue;
                }
                lvColumnItem.Add(new()
                {
                    Name = (string)item2.Tag,
                    Width = (int)(item2.IsVisible == true ? item2.ActualWidth : -1),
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

    private void SetupColumnHeaderContextMenu()
    {
        lstProfiles.AddHandler(PointerPressedEvent, (sender, e) =>
        {
            if (e.GetCurrentPoint(lstProfiles).Properties.IsRightButtonPressed)
            {
                var header = (e.Source as Visual)?.FindAncestorOfType<DataGridColumnHeader>();
                if (header?.OwningColumn != null)
                {
                    e.Handled = true;
                    ShowColumnHeaderContextMenu(header, header.OwningColumn);
                }
            }
        }, RoutingStrategies.Tunnel);
    }

    private void SetupColumnFiltering()
    {
        var valuesTemplate = Resources["ColumnFilterValuesTemplate"] as IDataTemplate;
        var textTemplate = Resources["ColumnFilterTextTemplate"] as IDataTemplate;

        foreach (var column in lstProfiles.Columns)
        {
            var tag = column.Tag as string;
            IDataGridColumnValueAccessor? accessor = tag switch
            {
                "ConfigType" => new DataGridColumnValueAccessor<ProfileItemModel, EConfigType>(item => item.ConfigType),
                "Remarks" => new DataGridColumnValueAccessor<ProfileItemModel, string>(item => item.Remarks),
                "Address" => new DataGridColumnValueAccessor<ProfileItemModel, string>(item => item.Address),
                "Network" => new DataGridColumnValueAccessor<ProfileItemModel, string>(item => item.Network),
                "StreamSecurity" => new DataGridColumnValueAccessor<ProfileItemModel, string>(item => item.StreamSecurity),
                "SubRemarks" => new DataGridColumnValueAccessor<ProfileItemModel, string>(item => item.SubRemarks),
                _ => null
            };
            if (accessor == null)
            {
                continue;
            }

            DataGridColumnFilter.SetValueAccessor(column, accessor);
            if (tag is "Remarks" or "Address")
            {
                var context = new ColumnTextFilterContext(lstProfiles.FilteringModel!, column.ColumnKey ?? column, tag);
                _columnFilterFlyouts[column] = new Flyout
                {
                    Placement = PlacementMode.BottomEdgeAlignedLeft,
                    Content = context,
                    ContentTemplate = textTemplate,
                    FlyoutPresenterClasses = { "column-filter" }
                };
            }
            else
            {
                _columnFilterFlyouts[column] = new DataGridDistinctValueFilterFlyout
                {
                    Placement = PlacementMode.BottomEdgeAlignedLeft,
                    ContentTemplate = valuesTemplate
                };
            }
        }
    }

    private void FilterButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control button
            && button.FindAncestorOfType<DataGridColumnHeader>()?.OwningColumn is { } column
            && _columnFilterFlyouts.TryGetValue(column, out var flyout))
        {
            flyout.ShowAt(button);
        }
    }

    private void ShowColumnHeaderContextMenu(DataGridColumnHeader header, DataGridColumn column)
    {
        var menu = new ContextMenu();
        var colTitle = column.Header?.ToString() ?? string.Empty;

        var visibleColumns = lstProfiles.Columns
            .Where(c => c.IsVisible)
            .OrderBy(c => c.DisplayIndex < 0 ? int.MaxValue : c.DisplayIndex)

            .ToList();
        var targetIndex = visibleColumns.IndexOf(column);
        var targetCount = targetIndex >= 0 ? targetIndex + 1 : 0;

        var autofitColumnWidthColumn = new MenuItem
        {
            Header = ResUI.menuProfileAutofitColumnWidth,
        };
        autofitColumnWidthColumn.Click += (s, ev) =>
        {
            AutofitColumnWidth();
        };

        var hideColumn = new MenuItem
        {
            Header = ResUI.menuHideThisColumn,
            IsEnabled = column.IsVisible,
        };
        hideColumn.Click += (s, ev) =>
        {
            column.IsVisible = false;
        };

        var showColumns = new MenuItem
        {
            Header = ResUI.menuShowColumns,
        };
        var dgColumnLst = lstProfiles.Columns.OrderBy(c => c.DisplayIndex < 0 ? int.MaxValue : c.DisplayIndex).ToList();
        foreach (var col in dgColumnLst)
        {
            var columnItem = new MenuItem
            {
                Header = col.Header,
                IsChecked = col.IsVisible,
                IsEnabled = col.CanUserHide,
                Padding = new Thickness(6, 2),
                StaysOpenOnClick = true,
                ToggleType = MenuItemToggleType.CheckBox,
            };
            columnItem.Click += (_, _) => col.IsVisible = columnItem.IsChecked;
            showColumns.Items.Add(columnItem);
        }

        var freezeToHereStr = ResUI.menuFreezeToThisColumn;
        if (!string.IsNullOrEmpty(colTitle))
        {
            freezeToHereStr += $" ({colTitle})";
        }
        var freezeToHere = new MenuItem
        {
            Header = freezeToHereStr,
            IsEnabled = targetCount > 0,
        };
        freezeToHere.Click += (s, ev) =>
        {
            lstProfiles.FrozenColumnCount = targetCount;
        };

        var unfreezeAll = new MenuItem
        {
            Header = ResUI.menuUnfreezeAllColumns,
            IsEnabled = lstProfiles.FrozenColumnCount > 0,
        };
        unfreezeAll.Click += (s, ev) =>
        {
            lstProfiles.FrozenColumnCount = 0;
        };

        var statusItemStr = string.Format(ResUI.menuCurrentlyFrozenColumns, lstProfiles.FrozenColumnCount);
        var statusItem = new MenuItem
        {
            Header = statusItemStr,
            IsEnabled = false,
        };

        menu.Items.Add(autofitColumnWidthColumn);
        menu.Items.Add(new Separator());
        menu.Items.Add(hideColumn);
        menu.Items.Add(showColumns);
        menu.Items.Add(new Separator());
        menu.Items.Add(freezeToHere);
        menu.Items.Add(unfreezeAll);
        menu.Items.Add(new Separator());
        menu.Items.Add(statusItem);

        header.ContextMenu = menu;
        menu.Open(header);
    }

    #endregion UI

    private sealed class ProfileRowDropHandler(ProfilesViewModel viewModel) : IDataGridRowDropHandler
    {
        private readonly DataGridRowReorderHandler _reorderHandler = new();

        public bool Validate(DataGridRowDropEventArgs args)
        {
            ArgumentNullException.ThrowIfNull(args);
            return _reorderHandler.Validate(args);
        }

        public bool Execute(DataGridRowDropEventArgs args)
        {
            ArgumentNullException.ThrowIfNull(args);

            if (!_reorderHandler.Execute(args))
            {
                return false;
            }

            if (viewModel?.ProfileItems != null)
            {
                for (var index = 0; index < viewModel.ProfileItems.Count; index++)
                {
                    var item = viewModel.ProfileItems[index];
                    var sort = (index + 1) * 10;
                    item.Sort = sort;
                    ProfileExManager.Instance.SetSort(item.IndexId, sort);
                }
            }

            return true;
        }
    }
}
