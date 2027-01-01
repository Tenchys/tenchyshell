using TenchyShell.Core.Configuration;
using TenchyShell.Core.Logging;
using Xunit;

namespace TenchyShell.Core.Tests;

public sealed class NotificationConfigurationTests
{
    [Theory]
    [InlineData("[notifications]\nenabled = false")]
    [InlineData("[notifications]\nenabled = true")]
    [InlineData("[notifications]\nenabled = \"legacy\"")]
    public void LegacyNotificationTableIsIgnoredWithoutRewriting(string toml)
    {
        var directory = Path.Combine(Path.GetTempPath(), "TenchyShell-legacy-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "config.toml");
            File.WriteAllText(path, toml);
            var result = new TomlConfigurationProvider(new FileLogger(directory)).Load(path);

            Assert.True(result.IsValid);
            Assert.Equal(toml, File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
