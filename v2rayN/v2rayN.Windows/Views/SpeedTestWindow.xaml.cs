using System.Windows.Controls;
using System.Windows.Data;

namespace v2rayN.Views;

// SaeidN S32/S33: Speed Test window (download + upload through a config).
// Bindings are set from code-behind like the other SaeidN windows, so
// nothing depends on a DataContext that is never set.
public partial class SpeedTestWindow
{
    public SpeedTestWindow()
    {
        InitializeComponent();

        rdoSelected.Checked += (_, _) => SetScope(SpeedTestViewModel.Scope.Selected);
        rdoAll.Checked += (_, _) => SetScope(SpeedTestViewModel.Scope.AllInGroup);
        rdoChoose.Checked += (_, _) =>
        {
            SetScope(SpeedTestViewModel.Scope.Choose);
            tabs.SelectedItem = tabChoose;
        };

        this.WhenActivated(disposables =>
        {
            txtGroup.Text = ViewModel.GroupLabel;
            txtSelected.Text = ViewModel.SelectedLabel;
            txtHistoryFilter.Text = ViewModel.HistoryFilterLabel;
            txtScoreCaption.Text = ViewModel.ScoreCaption;
            if (ViewModel.HistoryFilterActive)
            {
                tabs.SelectedItem = tabHistory;
            }
            switch (ViewModel.SelectedScope)
            {
                case SpeedTestViewModel.Scope.AllInGroup:
                    rdoAll.IsChecked = true;
                    break;
                case SpeedTestViewModel.Scope.Choose:
                    rdoChoose.IsChecked = true;
                    break;
                default:
                    rdoSelected.IsChecked = true;
                    break;
            }

            this.OneWayBind(ViewModel, vm => vm.GaugeText, v => v.txtGauge.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.GaugePhase, v => v.txtGaugePhase.Text)
                .DisposeWith(disposables);
            cmbNetworkFilter.ItemsSource = ViewModel.NetworkOptions;
            this.Bind(ViewModel, vm => vm.NetworkFilter, v => v.cmbNetworkFilter.SelectedItem)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.StatusText, v => v.txtStatus.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.DetailText, v => v.txtDetail.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.ProgressValue, v => v.progress.Value)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.ProgressMax, v => v.progress.Maximum)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.PickFilter, v => v.txtPickFilter.Text)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedResult, v => v.gridResults.SelectedItem)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedHistory, v => v.gridHistory.SelectedItem)
                .DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.StartCmd, v => v.btnStart)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.StopCmd, v => v.btnStop)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CheckAllCmd, v => v.btnCheckAll)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CheckNoneCmd, v => v.btnCheckNone)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.DeleteHistoryCmd, v => v.btnDeleteHistory)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ClearHistoryCmd, v => v.btnClearHistory)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SortBestCmd, v => v.btnSortBest)
                .DisposeWith(disposables);

            // Checkbox picker with a text filter over the current group.
            var pickView = new CollectionViewSource { Source = ViewModel.PickRows };
            pickView.Filter += (_, e) =>
            {
                var filter = ViewModel.PickFilter;
                e.Accepted = filter.IsNullOrEmpty()
                             || e.Item is SpeedTestViewModel.PickRow row
                             && row.Display.Contains(filter,
                                 StringComparison.CurrentCultureIgnoreCase);
            };
            lstPick.ItemsSource = pickView.View;
            ViewModel.WhenAnyValue(x => x.PickFilter)
                .Subscribe(_ => pickView.View.Refresh())
                .DisposeWith(disposables);

            gridResults.ItemsSource = ViewModel.Results;
            gridHistory.ItemsSource = ViewModel.History;

            ViewModel.ShowYesNoInteraction.RegisterHandler(interaction =>
            {
                var result = UI.ShowYesNo(interaction.Input) != MessageBoxResult.No;
                interaction.SetOutput(result);
            }).DisposeWith(disposables);
        });
        WindowsUtils.SetDarkBorder(this, ConfigTextHandler.Config.UiItem.CurrentTheme);
    }

    // S33: star / Set active on Results, History and Choose rows.
    private void RowStar_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SpeedTestViewModel.HistoryRow row })
        {
            ViewModel?.ToggleFavoriteRowCmd.Execute(row).Subscribe();
        }
    }

    private void RowSetActive_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SpeedTestViewModel.HistoryRow row })
        {
            ViewModel?.SetActiveRowCmd.Execute(row).Subscribe();
        }
    }

    private void PickStar_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SpeedTestViewModel.PickRow row })
        {
            ViewModel?.ToggleFavoritePickCmd.Execute(row).Subscribe();
        }
    }

    private void PickSetActive_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SpeedTestViewModel.PickRow row })
        {
            ViewModel?.SetActivePickCmd.Execute(row).Subscribe();
        }
    }

    private void SetScope(SpeedTestViewModel.Scope scope)
    {
        if (ViewModel != null && ViewModel.SelectedScope != scope)
        {
            ViewModel.SelectedScope = scope;
        }
    }
}
