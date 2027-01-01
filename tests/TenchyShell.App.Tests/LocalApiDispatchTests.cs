using TenchyShell.App;
using TenchyShell.Core.LocalApi;
using Xunit;

namespace TenchyShell.App.Tests;

public sealed class LocalApiDispatchTests
{
    [Fact]
    public void TimeoutCancelsActionThatHasNotStarted()
    {
        Action? queued = null;
        var invoked = false;

        Assert.Throws<TimeoutException>(() => LocalApiDispatch.Run(action =>
        {
            queued = action;
            return true;
        }, () => { invoked = true; return 0; }, TimeSpan.FromMilliseconds(25)));

        Assert.NotNull(queued);
        queued();
        Assert.False(invoked);
    }

    [Fact]
    public async Task TimeoutReportsOperationThatAlreadyStarted()
    {
        var posted = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var dispatch = Task.Run(() => LocalApiDispatch.Run(action =>
        {
            posted.SetResult(action);
            return true;
        }, () =>
        {
            started.SetResult();
            release.Wait();
            return 1;
        }, TimeSpan.FromSeconds(2)));

        var queued = await posted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var worker = Task.Run(queued);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<LocalApiOperationInProgressException>(async () => { await dispatch; });
        }
        finally
        {
            release.Set();
            await worker;
        }
    }
}
