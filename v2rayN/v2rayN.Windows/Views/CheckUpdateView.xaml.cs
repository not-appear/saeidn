namespace v2rayN.Views;

public partial class CheckUpdateView
{
    public CheckUpdateView()
    {
        InitializeComponent();

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.CheckUpdateModels, v => v.lstCheckUpdates.ItemsSource).DisposeWith(disposables);

            this.Bind(ViewModel, vm => vm.EnableUpdateViaProxy, v => v.togEnableUpdateViaProxy.IsChecked).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CheckOnlyCmd, v => v.btnCheckOnly).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CheckUpdateCmd, v => v.btnCheckUpdate).DisposeWith(disposables);
            // SaeidN S33: in-app SaeidN update section + progress.
            this.BindCommand(ViewModel, vm => vm.SelfUpdateCmd, v => v.btnSelfUpdate).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.SelfUpdateStatus, v => v.txtSelfUpdateStatus.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.SelfUpdateProgress, v => v.progressSelfUpdate.Value).DisposeWith(disposables);
            ViewModel.ShowYesNoInteraction.RegisterHandler(interaction =>
            {
                var result = UI.ShowYesNo(interaction.Input) != MessageBoxResult.No;
                interaction.SetOutput(result);
            }).DisposeWith(disposables);
        });
    }

    // SaeidN S33: per-row Update button (app / one core / geo / Psiphon).
    private void RowUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: CheckUpdateModel model })
        {
            ViewModel?.UpdateRowCmd.Execute(model).Subscribe();
        }
    }
}
