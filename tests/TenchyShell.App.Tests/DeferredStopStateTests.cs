using TenchyShell.App;
using Xunit;

namespace TenchyShell.App.Tests;

public sealed class DeferredStopStateTests
{
    [Fact]
    public void ResumeDuringLastAttemptSurvivesScheduleCleanup()
    {
        var state = new DeferredStopState();
        state.Defer(false, state.SignalVersion);
        Assert.True(state.TrySchedule(out var scheduled));
        state.Clear();
        state.Defer(true, state.SignalVersion);
        state.Resume();
        Assert.True(state.FinishSchedule(scheduled, false));
        Assert.True(state.Pending);
        Assert.True(state.TrySchedule(out _));
    }

    [Fact]
    public void ExhaustedAttemptsWithoutNewSignalClearIntent()
    {
        var state = new DeferredStopState();
        state.Defer(false, state.SignalVersion);
        Assert.True(state.TrySchedule(out var scheduled));
        state.Clear();
        state.Defer(false, state.SignalVersion);
        Assert.False(state.FinishSchedule(scheduled, false));
        state.Resume();
        Assert.False(state.Pending);
        Assert.False(state.TrySchedule(out _));
    }

    [Fact]
    public void ResumeBeforeDeferredReplyDoesNotLeaveWaitingStuck()
    {
        var state = new DeferredStopState();
        var observed = state.SignalVersion;
        state.Resume();
        state.Defer(true, observed);
        Assert.False(state.Waiting);
        Assert.True(state.TrySchedule(out _));
    }

    [Fact]
    public void NonTransientFailureCannotBeRevivedByResume()
    {
        var state = new DeferredStopState();
        state.Defer(false, state.SignalVersion);
        Assert.True(state.TrySchedule(out var scheduled));
        state.Clear();
        state.Resume();
        Assert.False(state.FinishSchedule(scheduled, false));
        Assert.False(state.TrySchedule(out _));
    }
}
