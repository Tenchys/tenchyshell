using TenchyShell.App;
using Xunit;

namespace TenchyShell.App.Tests;

public sealed class TuiTerminalCommandBuilderTests
{
    [Theory]
    [InlineData("wt.exe", true)]
    [InlineData("C:/Program Files/Windows Terminal/wt.exe", true)]
    [InlineData("wezterm-gui.exe", false)]
    public void KeepsTargetAndConfigurationPathsAsSingleArguments(string terminal, bool windowsTerminal)
    {
        var target = new TuiProcessTarget("C:/Program Files/dotnet/dotnet.exe", new[] { "C:/Program Files/TenchyShell/TenchyShell.dll" });
        var arguments = TuiTerminalCommandBuilder.BuildArguments(terminal, target, "C:/My Config/config.toml");
        var prefix = windowsTerminal
            ? new[] { "-w", "new", "new-tab" }
            : new[] { "start", "--always-new-process", "--" };
        Assert.Equal(prefix.Concat(new[] { target.FileName, target.PrefixArguments[0], "--tui", "C:/My Config/config.toml" }), arguments);
    }
}
