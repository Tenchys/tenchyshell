using TenchyShell.Win32;
using Xunit;

namespace TenchyShell.Win32.Tests;

public sealed class NetworkOperationTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(5, false)]
    public async Task ExitCodeDeterminesResult(int exitCode, bool expectedSuccess)
    {
        var result = await NetworkService.WaitForNetworkExitAsync(
            _ => Task.FromResult(exitCode), TimeSpan.FromSeconds(1), CancellationToken.None);

        Assert.Equal(expectedSuccess, result.Succeeded);
        if (!expectedSuccess) Assert.Contains("5", result.Error);
    }

    [Fact]
    public async Task TimeoutReportsThatProcessMayContinue()
    {
        var result = await NetworkService.WaitForNetworkExitAsync(async token =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return 0;
        }, TimeSpan.FromMilliseconds(50), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("podría continuar", result.Error);
    }

    [Fact]
    public async Task CancellationReportsThatProcessMayContinue()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var result = await NetworkService.WaitForNetworkExitAsync(async token =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return 0;
        }, TimeSpan.FromSeconds(1), cancellation.Token);

        Assert.False(result.Succeeded);
        Assert.Contains("canceló", result.Error);
    }
}
