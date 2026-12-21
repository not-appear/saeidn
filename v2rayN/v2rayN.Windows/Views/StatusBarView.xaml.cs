using System.Windows.Media;
using v2rayN.Manager;

namespace v2rayN.Views;

public partial class StatusBarView
{
    private static Config _config;

    public StatusBarView()
    {
        InitializeComponent();
        _config = ConfigTextHandler.Config;

        menuExit.Click += menuExit_Click;
        txtActiveConfig.PreviewMouseDown += txtRunningInfoDisplay_MouseDoubleClick;
        txtRunningInfoDisplay.PreviewMouseDown += txtRunningInfoDisplay_MouseDoubleClick;

        this.WhenActivated(disposables =>
        {
            //system proxy
            this.OneWayBind(ViewModel, vm => vm.BlSystemProxyClear, v => v.menuSystemProxyClear2.Visibility, conversionHint: BooleanToVisibilityHints.UseHidden, converter: new BooleanToVisibilityTypeConverter()).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.BlSystemProxySet, v => v.menuSystemProxySet2.Visibility, conversionHint: BooleanToVisibilityHints.UseHidden, converter: new BooleanToVisibilityTypeConverter()).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.BlSystemProxyNothing, v => v.menuSystemProxyNothing2.Visibility, conversionHint: BooleanToVisibilityHints.UseHidden, converter: new BooleanToVisibilityTypeConverter()).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.BlSystemProxyPac, v => v.menuSystemProxyPac2.Visibility, conversionHint: BooleanToVisibilityHints.UseHidden, converter: new BooleanToVisibilityTypeConverter()).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SystemProxyClearCmd, v => v.menuSystemProxyClear).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SystemProxySetCmd, v => v.menuSystemProxySet).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SystemProxyNothingCmd, v => v.menuSystemProxyNothing).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SystemProxyPacCmd, v => v.menuSystemProxyPac).DisposeWith(disposables);

            //tray menu
            this.BindCommand(ViewModel, vm => vm.AddServerViaClipboardCmd, v => v.menuAddServerViaClipboard2).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddServerViaScanCmd, v => v.menuAddServerViaScan2).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubUpdateCmd, v => v.menuSubUpdate2).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubUpdateViaProxyCmd, v => v.menuSubUpdateViaProxy2).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.CopyProxyCmdToClipboardCmd, v => v.menuCopyProxyCmdToClipboard).DisposeWith(disposables);

            this.OneWayBind(ViewModel, vm => vm.RunningServerToolTipText, v => v.tbNotify.ToolTipText).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.NotifyLeftClickCmd, v => v.tbNotify.LeftClickCommand).DisposeWith(disposables);

            //status bar
            this.OneWayBind(ViewModel, vm => vm.InboundDisplay, v => v.txtInboundDisplay.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.InboundLanDisplay, v => v.txtInboundLanDisplay.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.ActiveConfigText, v => v.txtActiveConfig.Text).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.GoToActiveCmd, v => v.btnGoToActive).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.RunningInfoDisplay, v => v.txtRunningInfoDisplay.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.RunningInfoToolTipText, v => v.brdRunningInfo.ToolTip).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.SpeedProxyDisplay, v => v.txtSpeedProxyDisplay.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.SpeedDirectDisplay, v => v.txtSpeedDirectDisplay.Text).DisposeWith(disposables);
            // SaeidN: power button. S11: drive the circle colour from
            // code-behind — the XAML DataTrigger bound against the view's
            // DataContext (never set to the view model here), so the
            // button stayed grey while the core was running.
            this.BindCommand(ViewModel, vm => vm.PowerToggleCmd, v => v.btnPower).DisposeWith(disposables);
            ViewModel.WhenAnyValue(x => x.IsCoreRunning)
                .Subscribe(running =>
                {
                    var brush = new SolidColorBrush(
                        (Color)ColorConverter.ConvertFromString(running ? "#16A34A" : "#737373"));
                    btnPower.Background = brush;
                    txtPower.Foreground = brush;
                })
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.PowerButtonText, v => v.txtPower.Text).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.PowerToolTipText, v => v.btnPower.ToolTip).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.EnableTun, v => v.togEnableTun.IsChecked).DisposeWith(disposables);
            // SaeidN: per-app bypass toggle
            this.Bind(ViewModel, vm => vm.EnablePerApp, v => v.togEnablePerApp.IsChecked).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.PerAppAppsCmd, v => v.btnPerAppApps).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.PerAppAppsText, v => v.btnPerAppApps.Content).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.DiagnosticsCmd, v => v.btnDiagnostics).DisposeWith(disposables); // SaeidN S7
            // SaeidN S8: smart select + auto-fallback + Iran preset
            this.BindCommand(ViewModel, vm => vm.SmartSelectCmd, v => v.btnSmartSelect).DisposeWith(disposables);
            // SaeidN S23: Own List toggle + editor (code-behind bind, no DataContext)
            this.Bind(ViewModel, vm => vm.EnableOwnList, v => v.togOwnList.IsChecked).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.OwnListText, v => v.togOwnList.Content).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.OwnListEditCmd, v => v.btnOwnListEdit).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.EnableSmartAuto, v => v.togSmartAuto.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.EnableIranPreset, v => v.togIranPreset.IsChecked).DisposeWith(disposables);

            this.Bind(ViewModel, vm => vm.SystemProxySelected, v => v.cmbSystemProxy.SelectedIndex).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.RoutingItems, v => v.cmbRoutings2.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedRouting, v => v.cmbRoutings2.SelectedItem).DisposeWith(disposables);

            ViewModel.SetClipboardDataInteraction.RegisterHandler(interaction =>
            {
                var strData = interaction.Input;
                WindowsUtils.SetClipboardData(strData);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            ViewModel.DispatcherRefreshIconInteraction.RegisterHandler(interaction =>
            {
                Application.Current?.Dispatcher.Invoke(async () => await RefreshIcon(), DispatcherPriority.Normal);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);
        });

        _ = RefreshIcon();
    }

    private async Task RefreshIcon()
    {
        tbNotify.Icon = await WindowsManager.Instance.GetNotifyIcon(_config);
        Application.Current.MainWindow?.Icon = WindowsManager.Instance.GetAppIcon(_config);
    }

    private async void menuExit_Click(object sender, RoutedEventArgs e)
    {
        tbNotify.Dispose();
        await AppManager.Instance.AppExitAsync(true);
    }

    private void txtRunningInfoDisplay_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        ViewModel?.TestServerAvailability();
    }
}
