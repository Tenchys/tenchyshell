using TenchyShell.Core.Configuration;
using TenchyShell.Core.Logging;
using Xunit;

namespace TenchyShell.Core.Tests;

public class ConfigurationTypeTests
{
    [Theory]
    [InlineData("[window_switcher]\nenabled = 'false'", "enabled")]
    [InlineData("[hotkeys]\noverride_conflicts = 'true'", "override_conflicts")]
    [InlineData("[status_panel]\nwidth = '220'", "width")]
    [InlineData("[terminal]\ncommand = 1", "command")]
    [InlineData("[layout]\nzone_number_size_percent = nan", "zone_number_size_percent")]
    [InlineData("[layout]\nzone_number_size_percent = inf", "zone_number_size_percent")]
    [InlineData("[layout]\nzones = 'invalid'", "layout.zones")]
    [InlineData("[system_tray]\nitems = 42", "system_tray.items")]
    [InlineData("[tui]\nwidgets = false", "tui.widgets")]
    [InlineData("[wallpaper]\nextensions = ['jpg', 1]", "extensions")]
    [InlineData("[[system_tray.items]]\nid = 'test'\ntitle = 'test'\narguments = 42", "arguments")]
    [InlineData("[system_tray.actions]\nexample = 1", "system_tray.actions.example")]
    public void InvalidTypesAndNonFiniteGeometryAreRejected(string text, string key)
    {
        var directory = Path.Combine(Path.GetTempPath(), "TenchyShell-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "config.toml");
            File.WriteAllText(path, text);
            var result = new TomlConfigurationProvider(new FileLogger(directory)).Load(path);
            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.Contains(key, StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
