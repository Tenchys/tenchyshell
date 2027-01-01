using TenchyShell.App;
using Xunit;

namespace TenchyShell.App.Tests;

public sealed class StartupHotkeyNoticeTests
{
    [Fact]
    public void EmptyNoticeHasNoWindowContent()
    {
        Assert.Null(new StartupHotkeyNotice().CreateText());
    }

    [Fact]
    public void AggregatesDistinctFailuresWithActionCombinationAndReason()
    {
        var notice = new StartupHotkeyNotice();
        notice.Add(3, "terminal", "Win+Enter", "Código Win32 1409");
        notice.Add(4, "archivos", "Ctrl+Alt+E", "Código Win32 5");
        notice.Add(3, "terminal", "Win+Enter", "duplicado");
        var text = Assert.IsType<string>(notice.CreateText());
        Assert.Contains("2 atajo", text);
        Assert.Contains("terminal (Win+Enter) — Código Win32 1409", text);
        Assert.Contains("archivos (Ctrl+Alt+E) — Código Win32 5", text);
        Assert.DoesNotContain("duplicado", text);
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    public void SuppressesNoticeInNonInteractiveModes(bool benchmark, bool diagnostic, bool timed, bool expected)
    {
        Assert.Equal(expected, StartupHotkeyNotice.ShouldShow(benchmark, diagnostic, timed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedRecoveryDisconnectsAndWaitsBeforeDisposing(bool waitFails)
    {
        var calls = new List<string>();
        SupervisorClient.DisposeAfterRejectedRecovery(
            () => calls.Add("disconnect"),
            () =>
            {
                calls.Add("wait");
                if (waitFails) throw new InvalidOperationException();
            },
            () => calls.Add("dispose"));
        Assert.Equal(new[] { "disconnect", "wait", "dispose" }, calls);
    }
}
