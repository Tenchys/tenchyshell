using TenchyShell.Core.Session;
using Xunit;

namespace TenchyShell.Core.Tests;

public sealed class SupervisorWindowsOrderingTests
{
    private static SupervisorState Active()
    {
        var state = new SupervisorState();
        Assert.True(state.BeginStartup());
        Assert.True(state.Activate());
        return state;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WindowsDecisionAfterHostExitControlsRecovery(bool confirmed, bool disconnectFirst)
    {
        var state = Active();
        state.QueryWindows();
        if (disconnectFirst) Assert.False(state.ChannelDisconnected());
        Assert.False(state.HostExited());
        if (!disconnectFirst) Assert.False(state.ChannelDisconnected());
        Assert.Equal(SupervisorPhase.WindowsPending, state.Phase);

        state.EndWindows(confirmed);
        Assert.Equal(confirmed ? SupervisorPhase.WindowsConfirmed : SupervisorPhase.Recovering, state.Phase);
        Assert.Equal(!confirmed, state.IsCurrent(SupervisorPhase.Recovering, state.Generation));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueryInvalidatesAlreadyScheduledRecovery(bool confirmed)
    {
        var state = Active();
        Assert.True(state.HostExited());
        var recoveryGeneration = state.Generation;
        Assert.True(state.IsCurrent(SupervisorPhase.Recovering, recoveryGeneration));

        state.QueryWindows();
        Assert.False(state.IsCurrent(SupervisorPhase.Recovering, recoveryGeneration));
        state.EndWindows(confirmed);
        Assert.False(state.IsCurrent(SupervisorPhase.Recovering, recoveryGeneration));
        Assert.Equal(confirmed ? SupervisorPhase.WindowsConfirmed : SupervisorPhase.Recovering, state.Phase);
        Assert.Equal(!confirmed, state.IsCurrent(SupervisorPhase.Recovering, state.Generation));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WindowsDecisionAfterFinalExitDoesNotCreateRecovery(bool confirmed)
    {
        var state = Active();
        Assert.True(state.RequestExit());
        Assert.True(state.CompleteExit(state.Generation));
        state.QueryWindows();
        Assert.True(state.ChannelDisconnected());
        Assert.False(state.HostExited());
        state.EndWindows(confirmed);
        Assert.Equal(confirmed ? SupervisorPhase.WindowsConfirmed : SupervisorPhase.Finished, state.Phase);
        Assert.False(state.BeginRecovery());
    }

    [Fact]
    public void HostExitBeforeQueryMakesRecoveryEligibleUntilQueryIsDelivered()
    {
        var state = Active();
        Assert.True(state.HostExited());
        var generation = state.Generation;
        // The supervisor cannot observe a broadcast that has not been delivered to its window.
        Assert.True(state.IsCurrent(SupervisorPhase.Recovering, generation));
        state.QueryWindows();
        Assert.False(state.IsCurrent(SupervisorPhase.Recovering, generation));
        state.EndWindows(true);
        Assert.False(state.IsCurrent(SupervisorPhase.Recovering, state.Generation));
    }
}
