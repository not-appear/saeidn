using v2rayN.Desktop.Base;

namespace v2rayN.Desktop.Views;

// SaeidN S21: «استثناهای مستقیم» list editor.
public partial class DirectExceptionsWindow : WindowBase<DirectExceptionsViewModel>
{
    public DirectExceptionsWindow()
    {
        InitializeComponent();

        btnCancel.Click += (_, _) => Close(false);

        this.WhenActivated(disposables =>
        {
            this.Bind(ViewModel, vm => vm.EntriesText, v => v.txtEntries.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.ErrorText, v => v.txtError.Text).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SaveCmd, v => v.btnSave).DisposeWith(disposables);
        });
    }
}
