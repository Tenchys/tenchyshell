using TenchyShell.Core.Configuration;
using TenchyShell.Core.Logging;
using TenchyShell.Core.Processes;
using TenchyShell.Core.Session;
using TenchyShell.Core.StatusPanel;
using Xunit;

namespace TenchyShell.Core.Tests;

public sealed class ExitShellTests
{
    [Fact]
    public void LegacyDockAddsExitInMemoryWithoutChangingConfiguration()
    {
        var configuration = new DockConfiguration
        {
            Categories = new[] { new DockCategoryConfiguration
            {
                Id = "sesion", Title = "Sesión", Order = 30,
                Items = new[] { new DockItemConfiguration { Id = "shutdown", Title = "Apagar", Action = "shutdown" } }
            } }
        };
        var items = DockNavigationState.FromConfiguration(configuration).Categories.Single().Items;
        Assert.Contains(items, item => item.Action == "exit-shell");
        Assert.Contains(items, item => item.Action == "recovery");
        Assert.Single(configuration.Categories.Single().Items);
    }

    [Fact]
    public void ExplicitExitIsNotDuplicated()
    {
        var configuration = DockConfiguration.CreateDefault();
        var items = DockNavigationState.FromConfiguration(configuration).Categories.Single(c => c.Id == "sesion").Items;
        Assert.Single(items, item => item.Action == "exit-shell");
    }

    [Fact]
    public void ExitConfiguredInAnotherCategoryIsNotAddedToSession()
    {
        var configuration = new DockConfiguration
        {
            Categories = new[] { new DockCategoryConfiguration
            {
                Id = "aplicaciones", Title = "Aplicaciones", Order = 20,
                Items = new[] { new DockItemConfiguration { Id = "exit-shell", Title = "Cerrar", Action = "EXIT-SHELL" } }
            } }
        };
        var state = DockNavigationState.FromConfiguration(configuration);
        Assert.Single(state.Categories.SelectMany(category => category.Items), item =>
            item.Action.Equals("exit-shell", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(state.Categories.Single(category => category.Id == "sesion").Items,
            item => item.Action.Equals("exit-shell", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ExitRequiresMatchingConfirmation()
    {
        var confirmation = new SessionConfirmationStateMachine();
        Assert.True(confirmation.Request(SessionAction.ExitShell));
        Assert.False(confirmation.Request(SessionAction.Shutdown));
        Assert.False(await confirmation.ConfirmAsync(_ => throw new InvalidOperationException()));
        Assert.True(confirmation.Request(SessionAction.ExitShell));
        var executed = false;
        Assert.True(await confirmation.ConfirmAsync(action =>
        {
            Assert.Equal(SessionAction.ExitShell, action);
            executed = true;
            return Task.FromResult(true);
        }));
        Assert.True(executed);
    }

    [Fact]
    public void ExitNeverLaunchesWindowsShutdown()
    {
        var launcher = new RejectingLauncher();
        var service = new SessionActionService(launcher, new SilentLogger());
        Assert.False(service.Execute(SessionAction.ExitShell, confirmed: true).Succeeded);
        Assert.False(launcher.Called);
    }

    [Fact]
    public void TomlAcceptsExitAction()
    {
        var directory = Directory.CreateTempSubdirectory("tenchy-exit-test-").FullName;
        try
        {
            var path = Path.Combine(directory, "config.toml");
            File.WriteAllText(path, "[[dock.categories]]\nid='sesion'\ntitle='Sesión'\norder=30\n[[dock.categories.items]]\nid='exit-shell'\ntitle='Cerrar TenchyShell'\naction='exit-shell'\n");
            var result = new TomlConfigurationProvider(new SilentLogger()).Load(path);
            Assert.True(result.IsValid, string.Join("; ", result.Errors));
            Assert.Equal("exit-shell", result.Configuration.Dock.Categories.Single().Items.Single().Action);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class RejectingLauncher : IProcessLauncher
    {
        public bool Called { get; private set; }
        public ProcessLaunchResult Launch(ProcessLaunchRequest request)
        {
            Called = true;
            throw new InvalidOperationException();
        }
    }

    private sealed class SilentLogger : ILogger
    {
        public void Info(string message) { }
        public void Error(string message) { }
        public void Error(string message, Exception exception) { }
    }
}
