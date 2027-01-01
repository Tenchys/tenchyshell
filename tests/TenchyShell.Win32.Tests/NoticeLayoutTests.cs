using TenchyShell.Win32;
using Xunit;

namespace TenchyShell.Win32.Tests;

public sealed class NoticeLayoutTests
{
    [Theory]
    [InlineData(560, 320, 96)]
    [InlineData(840, 480, 144)]
    [InlineData(1120, 640, 192)]
    public void ControlsFitAndDoNotOverlapAtDifferentDpi(int width, int height, int dpi)
    {
        var layout = NoticeLayout.Calculate(width, height, (uint)dpi);
        Assert.True(layout.EditX >= 0 && layout.EditY >= 0);
        Assert.True(layout.EditX + layout.EditWidth <= width);
        Assert.True(layout.EditY + layout.EditHeight < layout.ButtonY);
        Assert.True(layout.ButtonX + layout.ButtonWidth <= width);
        Assert.True(layout.ButtonY + layout.ButtonHeight <= height);
    }

    [Theory]
    [InlineData(100, 92, 192)]
    [InlineData(10, 10, 192)]
    [InlineData(2, 2, 192)]
    public void ReducedClientAreaKeepsCloseButtonSeparate(int width, int height, int dpi)
    {
        var layout = NoticeLayout.Calculate(width, height, (uint)dpi);
        Assert.True(layout.EditY + layout.EditHeight <= layout.ButtonY);
        Assert.True(layout.ButtonX + layout.ButtonWidth <= width);
        Assert.True(layout.ButtonY + layout.ButtonHeight <= height);
    }
}
