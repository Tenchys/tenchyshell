using TenchyShell.Win32;
using Xunit;

namespace TenchyShell.Win32.Tests;

public sealed class NormalActivationGateTests
{
    [Fact]
    public async Task StalledActivationPreventsAnotherUntilWorkerReleasesGate()
    {
        var gate = new NormalActivationGate();
        using var releaseWorker = new ManualResetEventSlim();
        using var workerStarted = new ManualResetEventSlim();
        var worker = Task.Run(() =>
        {
            Assert.True(gate.TryAcquire());
            workerStarted.Set();
            releaseWorker.Wait();
            gate.Release();
        });

        Assert.True(workerStarted.Wait(TimeSpan.FromSeconds(5)));
        try { Assert.False(gate.TryAcquire()); }
        finally { releaseWorker.Set(); }
        await worker.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(gate.TryAcquire());
        gate.Release();
    }
}
