using TenchyShell.Win32;
using Xunit;

namespace TenchyShell.Win32.Tests;

public sealed class StatusPanelKeyTests
{
    [Theory]
    [InlineData(1, false)]
    [InlineData(0x40000001, true)]
    [InlineData(unchecked((int)0xC0000001), true)]
    public void RepeatFlagUsesPreviousKeyState(int messageFlags, bool expected)
    {
        Assert.Equal(expected, StatusPanelWindow.IsKeyRepeat(new IntPtr(messageFlags)));
    }
}
