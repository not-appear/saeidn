using v2rayN.Desktop.Base;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views;

// SaeidN S7: network diagnostics window (starts on open, cancellable).
public partial class DiagnosticsWindow : WindowBase<DiagnosticsViewModel>
{
    public DiagnosticsWindow()
    {
        InitializeComponent();

        btnClose.Click += (_, _) => Close(false);
        Loaded += (_, _) => ViewModel?.StartOnOpen();
        Closed += (_, _) => ViewModel?.Cancel();

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.SummaryText, v => v.txtSummary.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.StatusLineText, v => v.txtStatusLine.Text).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RunCmd, v => v.btnRun).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CancelCmd, v => v.btnCancel).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CopyCmd, v => v.btnCopy).DisposeWith(disposables);

            ViewModel.SetClipboardDataInteraction.RegisterHandler(async interaction =>
            {
                await AvaUtils.SetClipboardData(this, interaction.Input);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);
        });
    }
}
