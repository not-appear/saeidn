using v2rayN.Desktop.Base;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views;

// SaeidN S25: subscription category manager (create/rename/delete/reorder).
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
            this.BindCommand(ViewModel, vm => vm.MoveTopCmd, v => v.btnMoveTop).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveUpCmd, v => v.btnMoveUp).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveDownCmd, v => v.btnMoveDown).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveBottomCmd, v => v.btnMoveBottom).DisposeWith(disposables);

            ViewModel.ShowYesNoInteraction.RegisterHandler(async interaction =>
            {
                var result = await UI.ShowYesNo(interaction.Input);
                interaction.SetOutput(result == ButtonResult.Yes);
            }).DisposeWith(disposables);
        });
    }

    // SaeidN S26: Show toggle beside the category name.
    private async void ChkShow_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Avalonia.Controls.CheckBox { DataContext: SubCategoriesViewModel.CategoryRow row } checkBox
            && ViewModel != null)
        {
            await ViewModel.SetShownAsync(row, checkBox.IsChecked == true);
        }
    }
}
