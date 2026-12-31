using Xunit;

namespace TenchyShell.Win32.Tests;

public class ScreenshotSelectionFocusTests
{
    [Theory]
    [InlineData(true, 10, 20, true)]
    [InlineData(false, 10, 20, false)]
    [InlineData(true, 10, 30, false)]
    [InlineData(true, 10, 10, false)]
    [InlineData(true, 10, 0, false)]
    [InlineData(true, 0, 20, false)]
    [InlineData(true, 10, 21, true)]
    public void RestoresOnlyWhenSelectionStillOwnsForeground(bool requested, int previous, int foreground, bool expected)
    {
        Assert.Equal(expected, ScreenshotSelection.ShouldRestoreFocus(requested, new IntPtr(previous),
            new IntPtr(foreground), new[] { new IntPtr(20), new IntPtr(21) }));
    }
}
