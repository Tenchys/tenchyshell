using TenchyShell.Core.Session;
using Xunit;

namespace TenchyShell.App.Tests;

public sealed class SupervisorWindowsRetryTests
{
    // Controls callback delivery while using the production notification gate,
    // exit decision, deferred state and retry helper.
    private sealed class Delivery
    {
        internal readonly SupervisorState Supervisor = new();
        internal readonly DeferredStopState Stop = new();
        internal readonly SupervisorSessionNotifications Notifications = new();
        internal int Attempts;
        internal int DroppedNotifications;
        internal int Completed;
        internal int Delays;
        private long? scheduled;

        internal Delivery()
        {
            Assert.True(Supervisor.BeginStartup());
            Assert.True(Supervisor.Activate());
            Supervisor.QueryWindows();
            Assert.False(Notifications.OnWindowsMessage(query: true, confirmed: false));
            Stop.Defer(true, Stop.SignalVersion); // BeginStop while host is pending
        }

        private void Schedule()
        {
            if (Stop.TrySchedule(out var signal)) scheduled = signal;
        }

        private void OnSessionResumed()
        {
            Stop.Resume();
            Schedule();
        }

        internal void HostEndCanceled()
        {
            if (Notifications.OnWindowsMessage(query: false, confirmed: false)) OnSessionResumed();
        }

        internal void SupervisorEndCanceled()
        {
            Supervisor.EndWindows(false);
            if (Notifications.AcceptRemoteResume()) OnSessionResumed();
            else DroppedNotifications++;
        }

        internal async Task RunScheduled(bool deliverResumeBeforeRejection = false)
        {
            Assert.True(scheduled.HasValue);
            var signal = scheduled ?? throw new InvalidOperationException("No hay reintento programado.");
            scheduled = null;
            var completed = await ShellHost.RetryDeferredStopAsync(() => Stop.Pending,
                () =>
                {
                    var observed = Stop.SignalVersion;
                    if (Notifications.Phase == 0) return true;
                    Stop.Defer(true, observed);
                    return false;
                },
                () =>
                {
                    Stop.Clear(); // ScheduleSessionStopRetry before BeginStop
                    Attempts++;
                    var observed = Stop.SignalVersion; // PrepareSupervisorExit
                    var reply = SessionSupervisor.PrepareExit(Supervisor, Supervisor.Generation);
                    if (!reply.Success)
                    {
                        Assert.True(reply.Retryable);
                        Assert.True(reply.SessionPending);
                        if (deliverResumeBeforeRejection) SupervisorEndCanceled();
                        Stop.Defer(reply.SessionPending, observed);
                        return Task.FromResult(false);
                    }
                    Assert.True(Supervisor.CompleteExit(reply.Generation));
                    Completed++;
                    return Task.FromResult(true);
                }, () => { Delays++; return Task.CompletedTask; },
                () => Stop.Waiting);
            if (Stop.FinishSchedule(signal, completed)) Schedule();
        }

        internal bool IsScheduled => scheduled.HasValue;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanceledShutdownUsesOnlyDeliveredSignals(bool hostResumesFirst)
    {
        var delivery = new Delivery();
        if (hostResumesFirst)
        {
            delivery.HostEndCanceled();
            await delivery.RunScheduled();
            Assert.Equal(1, delivery.Attempts);
            Assert.Equal(0, delivery.Completed);
            Assert.True(delivery.Stop.Waiting);
            Assert.False(delivery.IsScheduled);
            delivery.SupervisorEndCanceled();
        }
        else
        {
            delivery.SupervisorEndCanceled();
            Assert.Equal(1, delivery.DroppedNotifications);
            Assert.False(delivery.IsScheduled);
            delivery.HostEndCanceled();
        }

        Assert.True(delivery.IsScheduled);
        await delivery.RunScheduled();
        Assert.Equal(hostResumesFirst ? 2 : 1, delivery.Attempts);
        Assert.Equal(1, delivery.Completed);
        Assert.False(delivery.IsScheduled);
        Assert.False(delivery.Stop.Pending);
        Assert.True(delivery.Supervisor.ChannelDisconnected());
        Assert.False(delivery.Supervisor.HostExited());
        Assert.Equal(SupervisorPhase.Finished, delivery.Supervisor.Phase);
    }

    [Fact]
    public async Task ResumeDuringRejectedPrepareRetriesWithinTheScheduledAttempt()
    {
        var delivery = new Delivery();
        delivery.HostEndCanceled();
        await delivery.RunScheduled(deliverResumeBeforeRejection: true);
        Assert.False(delivery.Stop.Waiting);
        Assert.Equal(2, delivery.Attempts);
        Assert.Equal(1, delivery.Delays);
        Assert.Equal(1, delivery.Completed);
        Assert.False(delivery.IsScheduled);
    }

    [Fact]
    public void LocalNotificationGateKeepsConfirmedShutdownSuspended()
    {
        var notifications = new SupervisorSessionNotifications();
        Assert.True(notifications.AcceptRemoteResume());
        Assert.False(notifications.OnWindowsMessage(query: true, confirmed: false));
        Assert.False(notifications.AcceptRemoteResume());
        var pending = Assert.IsType<SupervisorReply>(notifications.RejectWhileSuspended(SupervisorCommand.PrepareExit));
        Assert.False(pending.Success);
        Assert.True(pending.Retryable);
        Assert.True(pending.SessionPending);
        Assert.Null(notifications.RejectWhileSuspended(SupervisorCommand.CancelExit));

        Assert.False(notifications.OnWindowsMessage(query: false, confirmed: true));
        Assert.False(notifications.OnWindowsMessage(query: false, confirmed: false));
        Assert.False(notifications.AcceptRemoteResume());
        var confirmed = Assert.IsType<SupervisorReply>(notifications.RejectWhileSuspended(SupervisorCommand.PrepareExit));
        Assert.False(confirmed.Retryable);
        Assert.False(confirmed.SessionPending);
    }

    [Fact]
    public void StalePrepareAfterCancellationCanRetryWithoutWaitingForWindows()
    {
        var state = new SupervisorState();
        Assert.True(state.BeginStartup());
        Assert.True(state.Activate());
        var old = state.Generation;
        state.QueryWindows();
        state.EndWindows(false);
        var reply = Assert.IsType<SupervisorReply>(SessionSupervisor.RejectStaleRequest(state, SupervisorCommand.PrepareExit, old));
        Assert.False(reply.Success);
        Assert.True(reply.Retryable);
        Assert.False(reply.SessionPending);
        Assert.Null(SessionSupervisor.RejectStaleRequest(state, SupervisorCommand.CancelExit, old));
        Assert.Null(SessionSupervisor.RejectStaleRequest(state, SupervisorCommand.PrepareExit, state.Generation));
        Assert.True(SessionSupervisor.PrepareExit(state, state.Generation).Success);
    }
}
