using Xunit;

namespace TenchyShell.Win32.Tests;

public sealed class AltTabKeySequenceTests
{
    [Fact]
    public void RepeatedTabCyclesUntilAltIsReleased()
    {
        var sequence = new AltTabKeySequence();
        Assert.Equal(default, sequence.Process(NativeMethods.VK_LMENU, true, false, false, false, false));
        Assert.Equal(new AltTabKeyEvent(AltTabAction.Next, true),
            sequence.Process(NativeMethods.VK_TAB, true, false, true, false, false));
        Assert.Equal(new AltTabKeyEvent(AltTabAction.None, true),
            sequence.Process(NativeMethods.VK_TAB, false, true, true, false, false));
        Assert.Equal(new AltTabKeyEvent(AltTabAction.Previous, true),
            sequence.Process(NativeMethods.VK_TAB, true, false, true, false, true));
        Assert.Equal(new AltTabKeyEvent(AltTabAction.Confirm, false),
            sequence.Process(NativeMethods.VK_LMENU, false, true, true, false, false));
        Assert.Equal(new AltTabKeyEvent(AltTabAction.None, true),
            sequence.Process(NativeMethods.VK_TAB, false, true, false, false, false));
    }

    [Fact]
    public void ReleasingOneAltWhileOtherRemainsPressedDoesNotConfirm()
    {
        var sequence = new AltTabKeySequence();
        sequence.Process(NativeMethods.VK_LMENU, true, false, false, false, false);
        sequence.Process(NativeMethods.VK_RMENU, true, false, true, true, false);
        sequence.Process(NativeMethods.VK_TAB, true, false, true, false, false);
        Assert.Equal(default, sequence.Process(NativeMethods.VK_LMENU, false, true, true, false, false));
        Assert.Equal(new AltTabKeyEvent(AltTabAction.Confirm, false),
            sequence.Process(NativeMethods.VK_RMENU, false, true, true, true, false));
    }

    [Theory]
    [InlineData(NativeMethods.VK_ESCAPE, (int)AltTabAction.Cancel)]
    [InlineData(NativeMethods.VK_RETURN, (int)AltTabAction.Confirm)]
    public void ExplicitCompletionDoesNotRepeatOnAltRelease(int key, int expected)
    {
        var sequence = new AltTabKeySequence();
        sequence.Process(NativeMethods.VK_TAB, true, false, true, false, false);
        Assert.Equal(new AltTabKeyEvent((AltTabAction)expected, true),
            sequence.Process((uint)key, true, false, true, false, false));
        Assert.Equal(default, sequence.Process(NativeMethods.VK_LMENU, false, true, true, false, false));
        Assert.Equal(new AltTabKeyEvent(AltTabAction.None, true),
            sequence.Process((uint)key, false, true, false, false, false));
    }

    [Fact]
    public void PlainTabRemainsAvailableToOtherApplications()
    {
        var sequence = new AltTabKeySequence();
        Assert.Equal(default, sequence.Process(NativeMethods.VK_TAB, true, false, false, false, false));
        Assert.Equal(default, sequence.Process(NativeMethods.VK_TAB, false, true, false, false, false));
    }
}
