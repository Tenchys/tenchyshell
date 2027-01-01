using TenchyShell.App;
using Xunit;

namespace TenchyShell.App.Tests;

public sealed class ExplorerRecoveryCoordinatorTests
{
    [Fact]
    public async Task ConcurrentRequestsShareOneRecoveryAndLaterRequestsCanRetry()
    {
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var coordinator = new ExplorerRecoveryCoordinator(wait =>
        {
            Interlocked.Increment(ref calls);
            started.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return wait;
        });
        var first = coordinator.RunAsync(waitForPendingExit: true);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = coordinator.RunAsync(waitForPendingExit: false);
        Assert.Same(first, second);
        release.Set();
        Assert.True(await first);
        Assert.False(await coordinator.RunAsync(waitForPendingExit: false));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("terminal", false)]
    [InlineData("files", false)]
    [InlineData("recovery", false)]
    [InlineData("exit-shell", true)]
    [InlineData(" SHUTDOWN ", true)]
    public void DockDistinguishesActionsThatUseConfirmation(string action, bool expected)
    {
        Assert.Equal(expected, ShellHost.IsSessionConfirmationAction(action));
    }
}
