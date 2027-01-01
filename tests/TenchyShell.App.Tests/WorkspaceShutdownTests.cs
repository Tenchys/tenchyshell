using TenchyShell.App;
using TenchyShell.Workspaces;
using Xunit;

namespace TenchyShell.App.Tests;

public sealed class WorkspaceShutdownTests
{
    [Fact]
    public async Task DeferredStopRetriesAfterSupervisorResumesWithoutConsumingIntent()
    {
        var attempts = 0;
        var delays = 0;
        var pending = true;
        var resumed = await ShellHost.RetryDeferredStopAsync(() => pending, () => true,
            () => Task.FromResult(++attempts == 3), () => { delays++; return Task.CompletedTask; });
        Assert.True(resumed);
        Assert.Equal(3, attempts);
        Assert.Equal(2, delays);
    }

    [Fact]
    public async Task DeferredStopRetainsIntentWhenWindowsIsStillPending()
    {
        var pending = true;
        var attempts = 0;
        Assert.False(await ShellHost.RetryDeferredStopAsync(() => pending, () => true,
            () => { attempts++; return Task.FromResult(false); }, () => Task.CompletedTask));
        Assert.True(pending);
        Assert.Equal(3, attempts);
        Assert.False(await ShellHost.RetryDeferredStopAsync(() => pending, () => false,
            () => throw new InvalidOperationException(), () => Task.CompletedTask));
        Assert.True(pending);
    }

    [Fact]
    public async Task DeferredStopDoesNotRetryNonTransientFailure()
    {
        var pending = true;
        var attempts = 0;
        Assert.False(await ShellHost.RetryDeferredStopAsync(() => pending, () => true, () =>
        {
            attempts++;
            pending = false;
            return Task.FromResult(false);
        }, () => throw new InvalidOperationException()));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task DeferredStopWaitsForWindowsSignalWithoutPolling()
    {
        var attempts = 0;
        Assert.False(await ShellHost.RetryDeferredStopAsync(() => true, () => true,
            () => { attempts++; return Task.FromResult(false); },
            () => throw new InvalidOperationException(), () => true));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task SupervisorExitRetriesAfterNativeStopFailureCompletes()
    {
        var previous = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var retried = 0;
        var result = ShellHost.RetryStopAfterSupervisorExitAsync(previous.Task, () =>
        {
            retried++;
            return Task.FromResult(true);
        });
        Assert.Equal(0, retried);
        previous.SetResult(false);
        Assert.True(await result);
        Assert.Equal(1, retried);
    }

    [Fact]
    public async Task FailedExplorerRecoveryKeepsLoopRunningAfterRestoration()
    {
        var posted = false;
        var recovered = false;
        var result = await ShellHost.CompleteRestorationAndStopAsync(
            Task.FromResult(WorkspaceOperationResult.Success()),
            () => { posted = true; return true; },
            () => { recovered = true; return Task.FromResult(false); });

        Assert.True(recovered);
        Assert.False(result.Succeeded);
        Assert.False(posted);
    }

    [Fact]
    public async Task RecoveryRunsAfterRestorationAndBeforeStop()
    {
        var order = new List<string>();
        var result = await ShellHost.CompleteRestorationAndStopAsync(
            Task.FromResult(WorkspaceOperationResult.Success()),
            () => { order.Add("stop"); return true; },
            () => { order.Add("recover"); return Task.FromResult(true); });

        Assert.True(result.Succeeded);
        Assert.Equal(new[] { "recover", "stop" }, order);
    }

    [Fact]
    public async Task FailedRestorationDoesNotAttemptExplorerRecovery()
    {
        var result = await ShellHost.CompleteRestorationAndStopAsync(
            Task.FromResult(WorkspaceOperationResult.Failure("failed")),
            () => throw new InvalidOperationException(),
            () => throw new InvalidOperationException());
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task StopFailureIsReportedOnlyAfterRestorationCompletes()
    {
        var restoration = new TaskCompletionSource<WorkspaceOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = 0;
        var completion = ShellHost.CompleteRestorationAndStopAsync(
            restoration.Task, () => { stopped++; return false; });

        Assert.False(completion.IsCompleted);
        Assert.Equal(0, stopped);

        restoration.SetResult(WorkspaceOperationResult.Success());
        Assert.False((await completion).Succeeded);
        Assert.Equal(1, stopped);
    }

    [Fact]
    public async Task FailedRestorationDoesNotStopTheLoop()
    {
        var posted = false;
        var stopped = false;
        var result = await ShellHost.CompleteRestorationAndStopAsync(
            Task.FromResult(WorkspaceOperationResult.Failure("No se pudo restaurar")),
            () => { posted = true; stopped = true; return true; });

        Assert.False(result.Succeeded);
        Assert.False(posted);
        Assert.False(stopped);
    }

    [Fact]
    public async Task SuccessfulNativeStopIsReportedAfterRestoration()
    {
        var stopped = false;
        var result = await ShellHost.CompleteRestorationAndStopAsync(
            Task.FromResult(WorkspaceOperationResult.Success()),
            () => { stopped = true; return true; });

        Assert.True(result.Succeeded);
        Assert.True(stopped);
    }
}
