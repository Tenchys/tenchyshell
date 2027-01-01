using TenchyShell.App;
using TenchyShell.Core.SystemTray;
using Xunit;

namespace TenchyShell.App.Tests;

public sealed class SystemTrayScriptRunnerTests
{
    [Fact]
    public async Task RunAsyncDoesNotStartAProcessWhenAlreadyCancelled()
    {
        var markerName = Guid.NewGuid().ToString("N") + ".started";
        var marker = Path.Combine(Environment.CurrentDirectory, markerName);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            var result = await RunCommandAsync($"echo started > {markerName}", cancellation.Token, 30000);
            Assert.False(result.Succeeded);
            Assert.Equal(SystemTrayScriptExecutionOutcome.Cancelled, result.Outcome);
            Assert.False(File.Exists(marker));
        }
        finally { File.Delete(marker); }
    }

    [Fact]
    public async Task RunAsyncReturnsScriptStderrForANonZeroExitCode()
    {
        var result = await RunCommandAsync("echo controlled-error 1>&2 & exit /b 7");

        Assert.False(result.Succeeded);
        Assert.Contains("controlled-error", result.Error, StringComparison.Ordinal);
        Assert.Equal(SystemTrayScriptExecutionOutcome.ProcessError, result.Outcome);
    }

    [Fact]
    public async Task RunAsyncDrainsLargeStandardOutputAndStandardErrorWithoutDeadlocking()
    {
        var block = new string('x', 1024);
        var result = await RunCommandAsync(
            $"(for /L %i in (1,1,40) do @echo {block}) & (for /L %i in (1,1,40) do @echo {block} 1>&2)",
            timeoutMilliseconds: 30000);

        Assert.False(result.Succeeded);
        Assert.Equal("La salida JSON del script supera 32 KiB.", result.Error);
    }

    [Fact]
    public async Task RunAsyncCancelsAndReturnsWithoutWaitingForTheChildCommand()
    {
        using var cancellation = new CancellationTokenSource();
        var markerName = Guid.NewGuid().ToString("N") + ".started";
        var marker = Path.Combine(Environment.CurrentDirectory, markerName);
        var startedAt = DateTimeOffset.UtcNow;
        Task<SystemTrayScriptOutputResult>? running = null;
        try
        {
            running = RunCommandAsync($"echo started > {markerName} & ping -n 30 127.0.0.1 > nul", cancellation.Token, 30000);
            while (!File.Exists(marker) && !running.IsCompleted && DateTimeOffset.UtcNow - startedAt < TimeSpan.FromSeconds(3))
                await Task.Delay(10);
            Assert.True(File.Exists(marker), "El proceso no inició antes de cancelar.");
            cancellation.Cancel();
            var result = await running;

            Assert.False(result.Succeeded);
            Assert.Contains("cancelado", result.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(SystemTrayScriptExecutionOutcome.Cancelled, result.Outcome);
            Assert.True(DateTimeOffset.UtcNow - startedAt < TimeSpan.FromSeconds(5));
        }
        finally
        {
            cancellation.Cancel();
            if (running is not null) await running;
            File.Delete(marker);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationOriginRemainsFirstDuringCleanup(bool callerFirst)
    {
        using var gate = new SystemTrayScriptRunner.CancellationGate();
        var first = callerFirst ? SystemTrayScriptRunner.CancellationOrigin.Caller : SystemTrayScriptRunner.CancellationOrigin.Timeout;
        var second = callerFirst ? SystemTrayScriptRunner.CancellationOrigin.Timeout : SystemTrayScriptRunner.CancellationOrigin.Caller;
        gate.Cancel(first);
        await Task.Yield(); // Simulate cleanup before the second cancellation arrives.
        gate.Cancel(second);
        Assert.True(gate.Token.IsCancellationRequested);
        Assert.Equal(first, gate.Origin);
    }

    [Fact]
    public async Task RunAsyncAppliesTheItemTimeoutWhenTheCallerDoesNotCancel()
    {
        var startedAt = DateTimeOffset.UtcNow;

        var result = await RunCommandAsync("ping -n 30 127.0.0.1 > nul", timeoutMilliseconds: 200);

        Assert.False(result.Succeeded);
        Assert.Contains("timeout", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(SystemTrayScriptExecutionOutcome.TimedOut, result.Outcome);
        Assert.True(DateTimeOffset.UtcNow - startedAt < TimeSpan.FromSeconds(5));
    }

    private static Task<SystemTrayScriptOutputResult> RunCommandAsync(
        string command,
        CancellationToken cancellationToken = default,
        int timeoutMilliseconds = 1500)
    {
        var item = new SystemTrayItemConfiguration
        {
            Id = "controlled-test",
            Title = "Controlled test",
            Command = "cmd.exe",
            Arguments = ["/d", "/s", "/c", command],
            TimeoutMilliseconds = timeoutMilliseconds
        };

        return new SystemTrayScriptRunner().RunAsync(item, Environment.CurrentDirectory, cancellationToken);
    }
}
