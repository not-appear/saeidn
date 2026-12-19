namespace v2rayN.Views;

// SaeidN: Per-App bypass app picker.
public partial class PerAppPickerWindow
{
    public PerAppPickerWindow()
    {
        InitializeComponent();

        this.WhenActivated(disposables =>
        {
            this.Bind(ViewModel, vm => vm.SearchText, v => v.txtSearch.Text).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.ShowSystemApps, v => v.chkShowSystem.IsChecked).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.ShownRows, v => v.lstApps.ItemsSource).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.SelectedCountText, v => v.txtSelectedCount.Text).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SelectAllShownCmd, v => v.btnSelectAllShown).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ClearShownCmd, v => v.btnClearShown).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.InvertShownCmd, v => v.btnInvertShown).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddProgramCmd, v => v.btnAddProgram).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SaveCmd, v => v.btnSave).DisposeWith(disposables);

            ViewModel.BrowseExeFileInteraction.RegisterHandler(interaction =>
            {
                interaction.SetOutput(
                    UI.OpenFileDialog(out var fileName, "Programs (*.exe)|*.exe") == true ? fileName : null);
            }).DisposeWith(disposables);
        });
        WindowsUtils.SetDarkBorder(this, ConfigTextHandler.Config.UiItem.CurrentTheme);
    }
}
