using ServiceLib.ViewModels;

namespace ServiceLib.Tests.ViewModels;

// SaeidN: the main-window power button. A click stops a running core and
// starts a stopped one; while a start/stop is in flight it does nothing.
public class StatusBarPowerTests
{
    [Test]
    public async Task DecidePowerAction_RunningCore_Stops()
    {
        await StatusBarViewModel.DecidePowerAction(coreRunning: true, busy: false)
            .Should().BeEqualTo(StatusBarViewModel.PowerAction.Stop);
    }

    [Test]
    public async Task DecidePowerAction_StoppedCore_Starts()
    {
        await StatusBarViewModel.DecidePowerAction(coreRunning: false, busy: false)
            .Should().BeEqualTo(StatusBarViewModel.PowerAction.Start);
    }

    [Test]
    public async Task DecidePowerAction_Busy_DoesNothing()
    {
        await StatusBarViewModel.DecidePowerAction(coreRunning: true, busy: true)
            .Should().BeEqualTo(StatusBarViewModel.PowerAction.None);
        await StatusBarViewModel.DecidePowerAction(coreRunning: false, busy: true)
            .Should().BeEqualTo(StatusBarViewModel.PowerAction.None);
    }

    [Test]
    public async Task CoreEnabled_DefaultsToTrue_SoExistingConfigsStillStart()
    {
        await new GUIItem().CoreEnabled.Should().BeEqualTo(true);
    }
}
