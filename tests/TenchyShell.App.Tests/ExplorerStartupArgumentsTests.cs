using TenchyShell.App;
using Xunit;

namespace TenchyShell.App.Tests;

public sealed class ExplorerStartupArgumentsTests
{
    [Fact]
    public void ForcedTerminationRequiresExplicitWithoutExplorerMode()
    {
        Assert.NotNull(Program.ValidateExplorerForceArguments(["--force-explorer-residual"]));
        Assert.Null(Program.ValidateExplorerForceArguments(["--without-explorer", "--FORCE-EXPLORER-RESIDUAL"]));
        Assert.Null(Program.ValidateExplorerForceArguments(["--without-explorer"]));
    }

    [Theory]
    [InlineData("--automated-benchmark")]
    [InlineData("--check")]
    [InlineData("--tui")]
    [InlineData("--launch")]
    [InlineData("--session")]
    [InlineData("--diagnose-packaged")]
    public void ForcedTerminationIsRejectedForNonInteractiveModes(string incompatibleMode)
    {
        Assert.NotNull(Program.ValidateExplorerForceArguments(
            ["--without-explorer", "--force-explorer-residual", incompatibleMode]));
    }
}
