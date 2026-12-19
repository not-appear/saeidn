using Avalonia.Platform.Storage;
using v2rayN.Desktop.Base;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views;

// SaeidN: Per-App bypass app picker.
public partial class PerAppPickerWindow : WindowBase<PerAppPickerViewModel>
{
    public PerAppPickerWindow()
    {
        InitializeComponent();

        btnCancel.Click += (_, _) => Close(false);

        this.WhenActivated(disposables =>
        {
            this.Bind(ViewModel, vm => vm.SearchText, v => v.txtSearch.Text).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.ShowSystemApps, v => v.chkShowSystem.IsChecked).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.SelectedCountText, v => v.txtSelectedCount.Text).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SelectAllShownCmd, v => v.btnSelectAllShown).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ClearShownCmd, v => v.btnClearShown).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.InvertShownCmd, v => v.btnInvertShown).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddProgramCmd, v => v.btnAddProgram).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SaveCmd, v => v.btnSave).DisposeWith(disposables);

            ViewModel.BrowseExeFileInteraction.RegisterHandler(async interaction =>
            {
                var filter = new FilePickerFileType("Programs") { Patterns = ["*.exe"] };
                interaction.SetOutput(await UI.OpenFileDialog(filter));
            }).DisposeWith(disposables);
        });
    }
}
