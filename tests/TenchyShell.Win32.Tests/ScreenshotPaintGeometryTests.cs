using TenchyShell.Core.Windows;
using Xunit;

namespace TenchyShell.Win32.Tests;

public class ScreenshotPaintGeometryTests
{
    [Fact]
    public void MissingOrDisjointSelectionHasNoExclusionOrFrame()
    {
        var monitor = new WindowRect(-1920, -200, 0, 880);
        Assert.Null(ScreenshotPaintGeometry.ForMonitor(monitor, null));
        Assert.Null(ScreenshotPaintGeometry.ForMonitor(monitor, new WindowRect(0, 0, 100, 100)));
        Assert.Null(ScreenshotPaintGeometry.ForMonitor(monitor, new WindowRect(-10, 0, -10, 10)));
    }

    [Fact]
    public void CrossingMonitorsKeepsOriginalFrameAndClipsOnlyTheExclusion()
    {
        var selection = new WindowRect(-20, -10, 31, 21);
        var left = ScreenshotPaintGeometry.ForMonitor(new(-1920, -200, 0, 880), selection);
        var right = ScreenshotPaintGeometry.ForMonitor(new(0, 0, 1920, 1080), selection);
        Assert.NotNull(left);
        Assert.NotNull(right);
        Assert.Equal(new WindowRect(1900, 190, 1951, 221), left.Value.Frame);
        Assert.Equal(new WindowRect(1900, 190, 1920, 221), left.Value.Exclusion);
        Assert.Equal(new WindowRect(-20, -10, 31, 21), right.Value.Frame);
        Assert.Equal(new WindowRect(0, 0, 31, 21), right.Value.Exclusion);
    }

    [Fact]
    public void FullMonitorSelectionIsExcludedWithoutAddingAnEdgeAtTheMonitorBoundary()
    {
        var geometry = ScreenshotPaintGeometry.ForMonitor(new(-100, -50, 0, 50), new(-200, -100, 100, 100));
        Assert.NotNull(geometry);
        Assert.Equal(new WindowRect(-100, -50, 200, 150), geometry.Value.Frame);
        Assert.Equal(new WindowRect(0, 0, 100, 100), geometry.Value.Exclusion);
    }
}
