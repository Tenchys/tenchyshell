using TenchyShell.App;
using TenchyShell.Core.Session;
using TenchyShell.Win32;
using Xunit;

namespace TenchyShell.App.Tests;

public sealed class SessionSupervisorRecoveryTests
{
    private static readonly WindowOwnership Window = new(1, 2, 3, 4, 5, "test");

    private static SupervisorState Recovering()
    {
        var state = new SupervisorState();
        state.BeginStartup();
        state.Activate();
        state.HostExited();
        return state;
    }

    [Fact]
    public void VerificationFailureRetainsObligationAndRetriesWithoutMutating()
    {
        var state = Recovering();
        var ledger = new VisibilityLedger();
        ledger.ConfirmHidden(Window);
        var observations = 0;
        var writes = 0;
        var result = SessionSupervisor.RecoverWindows(state, state.Generation, ledger,
            _ => { observations++; return (null, new(VisibilityStage.ProcessAccessFailed, 5)); },
            (_, _) => { writes++; return new(VisibilityStage.Completed); }, _ => { }, () => { });
        Assert.False(result);
        Assert.True(ledger.Owns(Window));
        Assert.Equal(2, observations);
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData(VisibilityStage.IdentityLost, true, false)]
    [InlineData(VisibilityStage.ProcessAccessFailed, false, true)]
    [InlineData(VisibilityStage.Completed, true, false)]
    public void SetResultControlsOwnership(VisibilityStage stage, bool expected, bool retained)
    {
        var state = Recovering();
        var ledger = new VisibilityLedger();
        ledger.ConfirmHidden(Window);
        var writes = 0;
        var result = SessionSupervisor.RecoverWindows(state, state.Generation, ledger,
            _ => (false, default), (_, _) => { writes++; return new(stage); }, _ => { }, () => { });
        Assert.Equal(expected, result);
        Assert.Equal(retained, ledger.Owns(Window));
        Assert.Equal(retained ? 2 : 1, writes);
    }

    [Fact]
    public void RetryCanRecoverAfterTransientVerificationFailure()
    {
        var state = Recovering();
        var ledger = new VisibilityLedger();
        ledger.ConfirmHidden(Window);
        var attempts = 0;
        Assert.True(SessionSupervisor.RecoverWindows(state, state.Generation, ledger,
            _ => ++attempts == 1 ? (null, new(VisibilityStage.ClassUnavailable)) : (false, default),
            (_, _) => new(VisibilityStage.Completed), _ => { }, () => { }));
        Assert.False(ledger.Owns(Window));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConfirmationTimeoutOnlyReobservesWithoutResending(bool becomesVisible)
    {
        var state = Recovering();
        var ledger = new VisibilityLedger();
        ledger.ConfirmHidden(Window);
        var observations = 0;
        var writes = 0;
        var recovered = SessionSupervisor.RecoverWindows(state, state.Generation, ledger,
            _ => (++observations > 1 && becomesVisible, default),
            (_, _) => { writes++; return new(VisibilityStage.ConfirmationTimeout); },
            _ => { }, () => { });
        Assert.Equal(becomesVisible, recovered);
        Assert.Equal(!becomesVisible, ledger.Owns(Window));
        Assert.Equal(2, observations);
        Assert.Equal(1, writes);
    }

    [Fact]
    public void TimeoutSurvivesWindowsInterruptionDuringSetVisible()
    {
        var state = Recovering();
        var ledger = new VisibilityLedger();
        ledger.ConfirmHidden(Window);
        var uncertain = new HashSet<WindowOwnership>();
        var writes = 0;
        VisibilityResult SetVisible(WindowOwnership item, bool visible)
        {
            writes++;
            state.QueryWindows();
            state.EndWindows(false);
            return new(VisibilityStage.ConfirmationTimeout);
        }

        Assert.False(SessionSupervisor.RecoverWindows(state, state.Generation, ledger,
            _ => (false, default), SetVisible, _ => { }, () => { }, uncertain));
        Assert.Contains(Window, uncertain);
        Assert.Equal(SupervisorPhase.Recovering, state.Phase);
        Assert.False(SessionSupervisor.RecoverWindows(state, state.Generation, ledger,
            _ => (false, default), SetVisible, _ => { }, () => { }, uncertain));
        Assert.Equal(1, writes);
        Assert.True(ledger.Owns(Window));
    }

    [Fact]
    public void GenerationChangeDuringObservationPreventsMutation()
    {
        var state = Recovering();
        var ledger = new VisibilityLedger();
        ledger.ConfirmHidden(Window);
        var writes = 0;
        Assert.False(SessionSupervisor.RecoverWindows(state, state.Generation, ledger,
            _ => { state.QueryWindows(); return (false, default); },
            (_, _) => { writes++; return new(VisibilityStage.Completed); }, _ => { }, () => { }));
        Assert.Equal(0, writes);
        Assert.True(ledger.Owns(Window));
    }

    [Fact]
    public void ReplacedOwnershipIsNeverMutatedOrForgotten()
    {
        var state = Recovering();
        var ledger = new VisibilityLedger();
        ledger.ConfirmHidden(Window);
        var replacement = Window with { ProcessCreated = 99 };
        var writes = 0;
        var result = SessionSupervisor.RecoverWindows(state, state.Generation, ledger,
            item =>
            {
                if (item == Window) { ledger.ConfirmHidden(replacement); return (true, default); }
                return (null, new(VisibilityStage.ProcessAccessFailed));
            },
            (_, _) => { writes++; return new(VisibilityStage.Completed); }, _ => { }, () => { });
        Assert.False(result);
        Assert.True(ledger.Owns(replacement));
        Assert.Equal(0, writes);
    }
}
