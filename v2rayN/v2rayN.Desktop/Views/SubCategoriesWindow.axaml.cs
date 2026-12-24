using v2rayN.Desktop.Base;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views;

// SaeidN S25: subscription category manager (create/rename/delete).
public partial class SubCategoriesWindow : WindowBase<SubCategoriesViewModel>
{
    public SubCategoriesWindow()
    {
        InitializeComponent();

        // Callers check ViewModel.IsModified after the dialog, so the
        // close result itself does not matter.
        btnClose.Click += (_, _) => Close(ViewModel?.IsModified);

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.Rows, v => v.lstCategories.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedRow, v => v.lstCategories.SelectedItem).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.NameText, v => v.txtName.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.ErrorText, v => v.txtError.Text).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddCmd, v => v.btnAdd).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RenameCmd, v => v.btnRename).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.DeleteCmd, v => v.btnDelete).DisposeWith(disposables);

            ViewModel.ShowYesNoInteraction.RegisterHandler(async interaction =>
            {
                var result = await UI.ShowYesNo(interaction.Input);
                interaction.SetOutput(result == ButtonResult.Yes);
            }).DisposeWith(disposables);
        });
    }
}
