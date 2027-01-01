using TenchyShell.Core.Session;
using Xunit;

namespace TenchyShell.Core.Tests;

public sealed class SupervisorStateTests
{
    private static SupervisorState ActiveState()
    {
        var state = new SupervisorState();
        Assert.True(state.BeginStartup());
        Assert.True(state.Activate());
        return state;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparedExitAloneNeverSuppressesRecovery(bool hostExitsFirst)
    {
        var state = ActiveState();
        Assert.True(state.RequestExit());
        if (hostExitsFirst) Assert.True(state.HostExited());
        else Assert.False(state.ChannelDisconnected());
        Assert.Equal(SupervisorPhase.Recovering, state.Phase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FinalExitWaitsForRealHostExit(bool hostExitsFirst)
    {
        var state = ActiveState();
        Assert.True(state.RequestExit());
        Assert.True(state.CompleteExit(state.Generation));
        Assert.False(state.CancelExit());
        if (hostExitsFirst) Assert.False(state.HostExited());
        Assert.True(state.ChannelDisconnected());
        if (!hostExitsFirst)
        {
            Assert.Equal(SupervisorPhase.ExitRequested, state.Phase);
            Assert.False(state.HostExited());
        }
        Assert.Equal(SupervisorPhase.Finished, state.Phase);
    }

    [Fact]
    public void CanceledExitCannotCompleteAnOldGeneration()
    {
        var state = ActiveState();
        Assert.True(state.RequestExit());
        var old = state.Generation;
        Assert.True(state.CancelExit());
        Assert.False(state.CompleteExit(old));
        Assert.True(state.RequestExit());
        Assert.False(state.CompleteExit(old));
        Assert.False(state.ChannelDisconnected());
        Assert.Equal(SupervisorPhase.Recovering, state.Phase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FinalExitRespectsWindowsShutdownDecision(bool confirmed)
    {
        var state = ActiveState();
        Assert.True(state.RequestExit());
        Assert.True(state.CompleteExit(state.Generation));
        state.QueryWindows();
        Assert.True(state.ChannelDisconnected());
        Assert.False(state.HostExited());
        state.EndWindows(confirmed);
        Assert.Equal(confirmed ? SupervisorPhase.WindowsConfirmed : SupervisorPhase.Finished, state.Phase);
    }

    [Fact]
    public void DisconnectBeforeFinalDuringWindowsQueryRecoversAfterCancellation()
    {
        var state = ActiveState();
        Assert.True(state.RequestExit());
        var generation = state.Generation;
        state.QueryWindows();
        Assert.False(state.ChannelDisconnected());
        Assert.False(state.CompleteExit(generation));
        Assert.False(state.HostExited());
        Assert.True(state.EndWindows(false));
        Assert.Equal(SupervisorPhase.Recovering, state.Phase);
    }

    [Fact]
    public void QueuedExitCannotUseGenerationFromBeforeWindowsCancellation()
    {
        var state = new SupervisorState();
        state.BeginStartup();
        state.Activate();
        var queued = state.Generation;
        state.QueryWindows();
        state.EndWindows(false);
        Assert.False(state.RequestExit(queued));
        Assert.True(state.RequestExit(state.Generation));
    }

    [Fact]
    public void ChannelLossDuringWindowsQueryPreservesRecoveryAfterCancellation()
    {
        var state = new SupervisorState();
        state.BeginStartup();
        state.Activate();
        state.QueryWindows();
        Assert.True(state.BeginRecovery());
        Assert.Equal(SupervisorPhase.WindowsPending, state.Phase);
        state.EndWindows(false);
        Assert.Equal(SupervisorPhase.Recovering, state.Phase);
        Assert.False(state.CanMutate(state.Generation));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelExitFencesAnUnacknowledgedOrQueuedExit(bool alreadyPrepared)
    {
        var state = new SupervisorState();
        state.BeginStartup();
        state.Activate();
        var queuedGeneration = state.Generation;
        if (alreadyPrepared) Assert.True(state.RequestExit());
        state.QueryWindows();
        Assert.True(state.CancelExit());
        state.EndWindows(false);
        Assert.Equal(SupervisorPhase.Active, state.Phase);
        Assert.False(state.CanMutate(queuedGeneration));
    }

    [Fact]
    public void StartupAllowsManagedVisibilityBeforeHealthMonitoringAndCanExpire()
    {
        var state = new SupervisorState();
        Assert.False(state.CanMutate(state.Generation));
        Assert.True(state.BeginStartup());
        var generation = state.Generation;
        Assert.True(state.CanMutate(generation));
        Assert.True(state.ExpireStartup());
        Assert.False(state.CanMutate(generation));
        Assert.False(state.Activate());
    }

    [Fact]
    public void WindowsCancellationDuringRecoveryInvalidatesInFlightWork()
    {
        var state = new SupervisorState();
        state.BeginStartup();
        state.Activate();
        Assert.True(state.HostExited());
        var generation = state.Generation;
        state.QueryWindows();
        Assert.False(state.IsCurrent(SupervisorPhase.Recovering, generation));
        Assert.True(state.EndWindows(false));
        Assert.Equal(SupervisorPhase.Recovering, state.Phase);
        Assert.False(state.IsCurrent(SupervisorPhase.Recovering, generation));
    }

    [Fact]
    public void ConfirmedWindowsShutdownNeverRecovers()
    {
        var state = new SupervisorState();
        Assert.True(state.BeginStartup());
        Assert.True(state.Activate());
        state.QueryWindows();
        Assert.False(state.HostExited());
        Assert.False(state.EndWindows(true));
        Assert.Equal(SupervisorPhase.WindowsConfirmed, state.Phase);
        Assert.False(state.HostExited());
        Assert.False(state.BeginRecovery());
    }

    [Fact]
    public void CanceledWindowsShutdownRecoversOnlyAfterHostExit()
    {
        var state = new SupervisorState();
        state.BeginStartup();
        state.Activate();
        var generation = state.Generation;
        state.QueryWindows();
        Assert.False(state.CanMutate(generation));
        Assert.False(state.EndWindows(false));
        Assert.Equal(SupervisorPhase.Active, state.Phase);
        state.QueryWindows();
        Assert.False(state.HostExited());
        Assert.True(state.EndWindows(false));
        Assert.Equal(SupervisorPhase.Recovering, state.Phase);
    }

    [Fact]
    public void CanceledWindowsShutdownPreservesRequestedExit()
    {
        var state = new SupervisorState();
        state.BeginStartup();
        state.Activate();
        Assert.True(state.RequestExit());
        state.QueryWindows();
        state.EndWindows(false);
        Assert.Equal(SupervisorPhase.ExitRequested, state.Phase);
        Assert.True(state.CancelExit());
    }

    [Fact]
    public void LateProbeCannotClearNewerFailure()
    {
        var health = new LoopHealth();
        var first = health.Probe();
        health.Probe(); health.Probe(); var latest = health.Probe();
        Assert.True(health.Suspected);
        Assert.False(health.Reply(first));
        Assert.True(health.Reply(latest));
        Assert.False(health.Suspected);
    }

    [Fact]
    public void VisibilityRequiresExactIdentityAndInvalidation()
    {
        var ledger = new VisibilityLedger();
        var identity = new WindowOwnership(123, 4, 5, 6, 7, "class");
        ledger.ConfirmHidden(identity);
        Assert.True(ledger.Owns(identity));
        Assert.False(ledger.Owns(identity with { ProcessCreated = 8 }));
        ledger.Forget(identity.Handle);
        Assert.False(ledger.Owns(identity));
    }
}
