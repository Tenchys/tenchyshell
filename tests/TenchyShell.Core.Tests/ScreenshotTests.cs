using TenchyShell.Core.Configuration;
using TenchyShell.Core.Logging;
using TenchyShell.Core.Screenshots;
using TenchyShell.Core.Windows;
using Xunit;

namespace TenchyShell.Core.Tests;

public class ScreenshotTests
{
    private static readonly WindowRect[] Monitors =
    [
        new(-1920, -200, 0, 880),
        new(0, 0, 1920, 1080)
    ];

    [Fact]
    public void BoundsAndReverseDragUsePhysicalExclusiveCoordinates()
    {
        Assert.True(ScreenshotGeometry.TryGetBounds(Monitors, out var bounds));
        Assert.Equal(new WindowRect(-1920, -200, 1920, 1080), bounds);
        Assert.True(ScreenshotGeometry.TrySelect(30, 20, -10, -5, Monitors, out var selected));
        Assert.Equal(new WindowRect(-10, -5, 31, 21), selected);
        Assert.True(ScreenshotGeometry.TryGetSize(selected, out var size));
        Assert.Equal(new ScreenshotSize(41, 26, 164, 4264), size);
    }

    [Fact]
    public void SinglePixelClippingAndGapsAreHandled()
    {
        Assert.True(ScreenshotGeometry.TrySelect(-1, 1, -1, 1, Monitors, out var pixel));
        Assert.Equal(new WindowRect(-1, 1, 0, 2), pixel);
        Assert.True(ScreenshotGeometry.TrySelect(1919, 1079, 4000, 2000, Monitors, out var clipped));
        Assert.Equal(new WindowRect(1919, 1079, 1920, 1080), clipped);
        Assert.False(ScreenshotGeometry.TrySelect(1, -150, 20, -20, Monitors, out _));
        Assert.False(ScreenshotGeometry.TrySelect(3000, 2000, 3100, 2100, Monitors, out _));
    }

    [Fact]
    public void InvalidAndOverflowingDimensionsAreRejected()
    {
        Assert.False(ScreenshotGeometry.TryGetSize(new(0, 0, 0, 1), out _));
        Assert.False(ScreenshotGeometry.TryGetSize(new(int.MinValue, 0, int.MaxValue, 1), out _));
        Assert.False(ScreenshotGeometry.TryGetSize(new(0, 0, 50000, 50000), out _));
        Assert.False(ScreenshotGeometry.TryGetBounds(Array.Empty<WindowRect>(), out _));
    }

    [Theory]
    [InlineData(@"C:\Users\Test\Pictures", true)]
    [InlineData("D:/Images/Captures", true)]
    [InlineData(@"C:\a\..\b", false)]
    [InlineData(@"\\server\share", false)]
    [InlineData(@"\\?\C:\file", false)]
    [InlineData(@"C:relative", false)]
    [InlineData(@"C:\%UNRESOLVED%\file", false)]
    [InlineData(@"C:\Images\CON", false)]
    [InlineData(@"C:\Images\nul.png", false)]
    [InlineData(@"C:\Images\COM1.txt", false)]
    [InlineData(@"C:\Images\LPT²", false)]
    public void DirectoryMustBeAnAbsoluteLocalPath(string path, bool valid) =>
        Assert.Equal(valid, ScreenshotDirectory.IsValid(path));

    [Theory]
    [InlineData("[screenshots]\nenabled = 'false'", "screenshots.enabled")]
    [InlineData("[screenshots]\nregion_hotkey = 1", "screenshots.region_hotkey")]
    [InlineData("[screenshots]\nfull_hotkey = 'invalid'", "screenshots.full_hotkey")]
    [InlineData("[screenshots]\ndirectory = 'relative'", "screenshots.directory")]
    [InlineData("screenshots = false", "screenshots")]
    public void InvalidConfigurationIsReported(string toml, string field)
    {
        var directory = Path.Combine(Path.GetTempPath(), "TenchyShell-screenshots-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "config.toml");
            File.WriteAllText(file, toml);
            var result = new TomlConfigurationProvider(new FileLogger(directory)).Load(file);
            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.Contains(field, StringComparison.Ordinal));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void LegacyConfigurationInheritsDefaultsWithoutChangingFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TenchyShell-screenshots-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "config.toml");
            const string original = "[logging]\nconsole = false";
            File.WriteAllText(file, original);
            var result = new TomlConfigurationProvider(new FileLogger(directory)).Load(file);
            Assert.True(result.IsValid, string.Join(", ", result.Errors));
            Assert.True(result.Configuration.Screenshots.Enabled);
            Assert.Equal("Alt+S", result.Configuration.Screenshots.RegionHotkey);
            Assert.Equal("Alt+Shift+S", result.Configuration.Screenshots.FullHotkey);
            Assert.Equal(original, File.ReadAllText(file));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void HotkeyAliasesNormalizeToTheSameCombination()
    {
        Assert.True(HotkeySyntax.TryParse("Ctrl+Alt+S", out var first, out _));
        Assert.True(HotkeySyntax.TryParse("ALT+CONTROL+s", out var second, out _));
        Assert.Equal(first, second);
    }
}
