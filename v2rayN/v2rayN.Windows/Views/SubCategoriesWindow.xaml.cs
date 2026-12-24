namespace v2rayN.Views;

// SaeidN S25: subscription category manager (create/rename/delete).
public partial class SubCategoriesWindow
{
    public SubCategoriesWindow()
    {
        InitializeComponent();

        Closing += (_, _) =>
        {
            if (ViewModel?.IsModified == true)
            {
                DialogResult = true;
            }
        };

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.Rows, v => v.lstCategories.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedRow, v => v.lstCategories.SelectedItem).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.NameText, v => v.txtName.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.ErrorText, v => v.txtError.Text).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddCmd, v => v.btnAdd).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RenameCmd, v => v.btnRename).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.DeleteCmd, v => v.btnDelete).DisposeWith(disposables);

            ViewModel.ShowYesNoInteraction.RegisterHandler(interaction =>
            {
                var result = UI.ShowYesNo(interaction.Input) != MessageBoxResult.No;
                interaction.SetOutput(result);
            }).DisposeWith(disposables);
        });
        WindowsUtils.SetDarkBorder(this, ConfigTextHandler.Config.UiItem.CurrentTheme);
    }
}
