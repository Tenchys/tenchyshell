using Xunit;

namespace TenchyShell.Win32.Tests;

public sealed class HotkeyInterceptionTests
{
    [Theory]
    [InlineData(0x5B)]
    [InlineData(0x5C)]
    public void WinMenuMaskRunsOnlyForFirstPostedPhysicalWinDown(int winKey)
    {
        uint modifiers = ConflictingHotkeyHook.ReadModifiers(key => key == winKey);
        Assert.Equal(8u, modifiers);
        var sequence = new HotkeyInterceptionSequence(new Dictionary<HotkeyCombination, int>
        {
            [new(0x4008, '1')] = 7
        });
        int masks = 0;
        bool SendMask() { masks++; return true; }
        var first = sequence.Process('1', modifiers, true, false);
        HotkeyWindowsMenuMask.TryMask(first, true, true, false, modifiers, SendMask);
        var repeat = sequence.Process('1', modifiers, true, false);
        HotkeyWindowsMenuMask.TryMask(repeat, true, true, false, modifiers, SendMask);
        var up = sequence.Process('1', 0, false, true);
        HotkeyWindowsMenuMask.TryMask(up, true, false, false, 0, SendMask);
        Assert.Equal(1, masks);
        Assert.Equal(new HotkeyInterceptionResult(7, true), first);
        Assert.True(repeat.Suppress);
        Assert.True(up.Suppress);
    }

    [Fact]
    public void WinMenuMaskSkipsUnpostedInjectedUnrelatedAndNonWinEvents()
    {
        int masks = 0;
        bool SendMask() { masks++; return true; }
        var first = new HotkeyInterceptionResult(7, true);
        HotkeyWindowsMenuMask.TryMask(first, false, true, false, 8, SendMask);
        HotkeyWindowsMenuMask.TryMask(first, true, true, true, 8, SendMask);
        HotkeyWindowsMenuMask.TryMask(first, true, false, false, 8, SendMask);
        HotkeyWindowsMenuMask.TryMask(first, true, true, false, 1, SendMask);
        HotkeyWindowsMenuMask.TryMask(default, true, true, false, 8, SendMask);
        HotkeyWindowsMenuMask.TryMask(new(null, true), true, true, false, 8, SendMask);
        Assert.Equal(0, masks);
    }

    [Fact]
    public void WinMenuMaskFailureDoesNotChangePostedAction()
    {
        var result = new HotkeyInterceptionResult(7, true);
        HotkeyWindowsMenuMask.TryMask(result, true, true, false, 8, () => false);
        HotkeyWindowsMenuMask.TryMask(result, true, true, false, 8, () => throw new InvalidOperationException());
        Assert.Equal(new HotkeyInterceptionResult(7, true), result);
    }

    [Fact]
    public void AltGrRemainsExcludedFromMasking()
    {
        uint modifiers = ConflictingHotkeyHook.ReadModifiers(key => key is 0x11 or 0x12 or 0xA5);
        Assert.Equal(0x103u, modifiers);
        var sequence = new HotkeyInterceptionSequence(new Dictionary<HotkeyCombination, int>
        {
            [new(0x4003, 'E')] = 7
        });
        Assert.Equal(default, sequence.Process('E', modifiers, true, false));
    }

    [Fact]
    public void FallbackRequiresOptInConflictAndOptionalAction()
    {
        var combination = new HotkeyCombination(0x4001, 'S');
        Assert.True(HotkeyInterceptionPolicy.CanFallback(true, false, 1409, combination));
        Assert.False(HotkeyInterceptionPolicy.CanFallback(false, false, 1409, combination));
        Assert.False(HotkeyInterceptionPolicy.CanFallback(true, true, 1409, combination));
        Assert.False(HotkeyInterceptionPolicy.CanFallback(true, false, 5, combination));
    }

    [Theory]
    [InlineData(1, 0x09)]
    [InlineData(1, 0x73)]
    [InlineData(3, 0x73)]
    [InlineData(8, 0x4C)]
    [InlineData(8, 0x55)]
    [InlineData(8, 0x50)]
    [InlineData(8, 0x58)]
    [InlineData(11, 0x42)]
    [InlineData(0x103, 0x45)]
    [InlineData(0, 0x70)]
    public void ProtectedCombinationsCannotBeIntercepted(int modifiers, int key) =>
        Assert.False(HotkeyInterceptionPolicy.IsAllowed((uint)modifiers, (uint)key));

    [Theory]
    [InlineData(0x31)]
    [InlineData(0x32)]
    [InlineData(0x33)]
    [InlineData(0x34)]
    [InlineData(0x35)]
    [InlineData(0x36)]
    [InlineData(0x37)]
    [InlineData(0x38)]
    [InlineData(0x39)]
    public void LayoutZonesCanInterceptOnlyTheirConfiguredCtrlWinDigits(int key)
    {
        var combination = new HotkeyCombination(0x400A, (uint)key);
        Assert.True(HotkeyInterceptionPolicy.CanFallback(true, false, 1409, combination, isLayoutZone: true));
        Assert.False(HotkeyInterceptionPolicy.CanFallback(true, false, 1409, combination));
        Assert.False(HotkeyInterceptionPolicy.CanFallback(false, false, 1409, combination, isLayoutZone: true));
        Assert.False(HotkeyInterceptionPolicy.CanFallback(true, true, 1409, combination, isLayoutZone: true));
        Assert.False(HotkeyInterceptionPolicy.CanFallback(true, false, 5, combination, isLayoutZone: true));

        var sequence = new HotkeyInterceptionSequence(
            new Dictionary<HotkeyCombination, int> { [combination] = 7 }, new HashSet<int> { 7 });
        Assert.Equal(new HotkeyInterceptionResult(7, true), sequence.Process((uint)key, 0xA, true, false));
        Assert.Equal(new HotkeyInterceptionResult(null, true), sequence.Process((uint)key, 0xA, true, false));
        Assert.Equal(new HotkeyInterceptionResult(null, true), sequence.Process((uint)key, 0, false, true));
        var otherAction = new HotkeyInterceptionSequence(
            new Dictionary<HotkeyCombination, int> { [combination] = 8 }, new HashSet<int> { 7 });
        Assert.Equal(default, otherAction.Process((uint)key, 0xA, true, false));
    }

    [Theory]
    [InlineData(0xA, 0x30)]
    [InlineData(0xA, 0x60)]
    [InlineData(0xA, 0x61)]
    [InlineData(0xA, 0x25)]
    [InlineData(0xA, 0x39 + 1)]
    [InlineData(0xB, 0x31)]
    [InlineData(0xE, 0x31)]
    [InlineData(0xF, 0x31)]
    [InlineData(0x10A, 0x31)]
    public void LayoutExceptionRejectsOtherCtrlWinKeysAndModifiers(int modifiers, int key)
    {
        var combination = new HotkeyCombination((uint)modifiers | 0x4000u, (uint)key);
        Assert.False(HotkeyInterceptionPolicy.CanFallback(true, false, 1409, combination, isLayoutZone: true));
        var sequence = new HotkeyInterceptionSequence(
            new Dictionary<HotkeyCombination, int> { [combination] = 7 }, new HashSet<int> { 7 });
        Assert.Equal(default, sequence.Process((uint)key, (uint)modifiers, true, false));
    }

    [Fact]
    public void OnlyConfiguredDownAndItsRepeatsAndUpAreConsumed()
    {
        var sequence = new HotkeyInterceptionSequence(new Dictionary<HotkeyCombination, int>
        {
            [new(0x4001, 'S')] = 7
        });
        Assert.Equal(default, sequence.Process('S', 0, true, false));
        Assert.Equal(default, sequence.Process('S', 1, true, false));
        Assert.Equal(default, sequence.Process('S', 1, false, true));
        Assert.Equal(default, sequence.Process('E', 1, true, false));
        Assert.Equal(new HotkeyInterceptionResult(7, true), sequence.Process('S', 1, true, false));
        Assert.Equal(new HotkeyInterceptionResult(null, true), sequence.Process('S', 1, true, false));
        Assert.Equal(new HotkeyInterceptionResult(null, true), sequence.Process('S', 0, false, true));
        Assert.Equal(default, sequence.Process('S', 0, false, true));
        Assert.Equal(new HotkeyInterceptionResult(7, true), sequence.Process('S', 1, true, false));
        sequence.PassThroughUntilUp('S');
        Assert.Equal(default, sequence.Process('S', 1, true, false));
        Assert.Equal(default, sequence.Process('S', 1, false, true));
        Assert.Equal(new HotkeyInterceptionResult(7, true), sequence.Process('S', 1, true, false));
        Assert.Equal(new HotkeyInterceptionResult(null, true), sequence.Process('S', 0, false, true));
    }

    [Fact]
    public void RepeatAfterHookInstallationDoesNotConsumeAnExistingPress()
    {
        var sequence = new HotkeyInterceptionSequence(new Dictionary<HotkeyCombination, int>
        {
            [new(0x4001, 'S')] = 7
        });
        Assert.Equal(default, sequence.Process('S', 1, true, false, alreadyDown: true));
        Assert.Equal(default, sequence.Process('S', 1, true, false));
        Assert.Equal(default, sequence.Process('S', 0, false, true));
        Assert.Equal(new HotkeyInterceptionResult(7, true), sequence.Process('S', 1, true, false));
        Assert.Equal(new HotkeyInterceptionResult(null, true), sequence.Process('S', 0, false, true));
    }
}
