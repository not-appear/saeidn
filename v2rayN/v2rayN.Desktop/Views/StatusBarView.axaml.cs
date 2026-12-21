using DialogHostAvalonia;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views;

public partial class StatusBarView : ReactiveUserControl<StatusBarViewModel>
{
    private static Config _config;

    public StatusBarView()
    {
        InitializeComponent();

        _config = ConfigTextHandler.Config;

        txtActiveConfig.Tapped += TxtRunningServerDisplay_Tapped;
        txtRunningInfoDisplay.Tapped += TxtRunningServerDisplay_Tapped;

        this.WhenActivated(disposables =>
        {
            //status bar
            this.OneWayBind(ViewModel, vm => vm.InboundDisplay, v => v.txtInboundDisplay.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.InboundLanDisplay, v => v.txtInboundLanDisplay.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.ActiveConfigText, v => v.txtActiveConfig.Text).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.GoToActiveCmd, v => v.btnGoToActive).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.RunningInfoDisplay, v => v.txtRunningInfoDisplay.Text).DisposeWith(disposables);
            ViewModel.WhenAnyValue(x => x.RunningInfoToolTipText)
                .Subscribe(t => ToolTip.SetTip(brdRunningInfo, t)).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.SpeedProxyDisplay, v => v.txtSpeedProxyDisplay.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.SpeedDirectDisplay, v => v.txtSpeedDirectDisplay.Text).DisposeWith(disposables);
            // SaeidN: power button. S11: drive the circle colour from
            // code-behind too, so ON is unmistakably green.
            this.BindCommand(ViewModel, vm => vm.PowerToggleCmd, v => v.btnPower).DisposeWith(disposables);
            ViewModel.WhenAnyValue(x => x.IsCoreRunning)
                .Subscribe(running =>
                {
                    var brush = new SolidColorBrush(Color.Parse(running ? "#16A34A" : "#737373"));
                    powerCircle.Background = brush;
                    txtPower.Foreground = brush;
                })
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.EnableTun, v => v.togEnableTun.IsChecked).DisposeWith(disposables);
            // SaeidN: per-app bypass toggle
            this.Bind(ViewModel, vm => vm.EnablePerApp, v => v.togEnablePerApp.IsChecked).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.PerAppAppsCmd, v => v.btnPerAppApps).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.PerAppAppsText, v => v.btnPerAppApps.Content).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.DiagnosticsCmd, v => v.btnDiagnostics).DisposeWith(disposables); // SaeidN S7
            // SaeidN S8: smart select + auto-fallback + Iran preset
            this.BindCommand(ViewModel, vm => vm.SmartSelectCmd, v => v.btnSmartSelect).DisposeWith(disposables);
            // SaeidN S23: Own List toggle + editor
            this.Bind(ViewModel, vm => vm.EnableOwnList, v => v.togOwnList.IsChecked).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.OwnListText, v => v.togOwnList.Content).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.OwnListEditCmd, v => v.btnOwnListEdit).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.EnableSmartAuto, v => v.togSmartAuto.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.EnableIranPreset, v => v.togIranPreset.IsChecked).DisposeWith(disposables);

            this.Bind(ViewModel, vm => vm.SystemProxySelected, v => v.cmbSystemProxy.SelectedIndex).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedRouting, v => v.cmbRoutings2.SelectedItem).DisposeWith(disposables);

            ViewModel.SetClipboardDataInteraction.RegisterHandler(async interaction =>
            {
                var strData = interaction.Input;
                await AvaUtils.SetClipboardData(this, strData);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            ViewModel.PasswordInputInteraction.RegisterHandler(async interaction =>
            {
                var result = await PasswordInputAsync();
                interaction.SetOutput(result);
            }).DisposeWith(disposables);

            ViewModel.DispatcherRefreshIconInteraction.RegisterHandler(interaction =>
            {
                Dispatcher.UIThread.Post(RefreshIcon, DispatcherPriority.Default);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);
        });

        //spEnableTun.IsVisible = (Utils.IsWindows() || AppHandler.Instance.IsAdministrator);

        if (Utils.IsNonWindows() && cmbSystemProxy.Items.IsReadOnly == false)
        {
            cmbSystemProxy.Items.RemoveAt(cmbSystemProxy.Items.Count - 1);
        }

        // Because this view has not yet been initialized when DispatcherRefreshIconInteraction is first called.
        RefreshIcon();
    }

    private void RefreshIcon()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow.Icon = AvaUtils.GetAppIcon(_config.SystemProxyItem.SysProxyType);
            var iconslist = TrayIcon.GetIcons(Application.Current);
            iconslist[0].Icon = desktop.MainWindow.Icon;
            TrayIcon.SetIcons(Application.Current, iconslist);
        }
    }

    private async Task<string?> PasswordInputAsync()
    {
        var dialog = new SudoPasswordInputView();
        var obj = await DialogHost.Show(dialog);

        var password = obj?.ToString();
        if (password.IsNullOrEmpty())
        {
            togEnableTun.IsChecked = false;
            return password;
        }

        AppManager.Instance.LinuxSudoPwd = password;
        return password;
    }

    private void TxtRunningServerDisplay_Tapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        ViewModel?.TestServerAvailability();
    }
}
