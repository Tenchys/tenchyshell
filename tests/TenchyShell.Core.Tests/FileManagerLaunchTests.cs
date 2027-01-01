using TenchyShell.Core.Commands;
using TenchyShell.Core.Configuration;
using TenchyShell.Core.Logging;
using TenchyShell.Core.Processes;
using System.Text;
using Xunit;

namespace TenchyShell.Core.Tests;

public sealed class FileManagerLaunchTests
{
    [Fact]
    public void StartupWithoutConfigurationLaunchesArkeDirectly()
    {
        var directory = Directory.CreateTempSubdirectory("TenchyShell-files-");
        try
        {
            var logger = new FileLogger(directory.FullName);
            var result = new TomlConfigurationProvider(logger).Load();
            Assert.True(result.IsValid);
            Assert.True(result.UsedDefaults);
            Assert.False(result.Configuration.FileManager.UseTerminal);
            var launcher = new RecordingLauncher();
            new ShellActions(result.Configuration, launcher, logger).LaunchFiles();
            Assert.NotNull(launcher.Request);
            Assert.Equal(Environment.ExpandEnvironmentVariables(FileManagerConfiguration.DefaultCommand), launcher.Request!.FileName);
            Assert.Empty(launcher.Request.Arguments);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("%SystemRoot%/Arke/arke.exe")]
    [InlineData("C:/Program Files/Arke/arke.exe")]
    public void GraphicalManagerLaunchesDirectlyWithExpandedCommand(string command)
    {
        var directory = Directory.CreateTempSubdirectory("TenchyShell-files-");
        try
        {
            var path = Path.Combine(directory.FullName, "config.toml");
            File.WriteAllText(path, $"[file_manager]\ncommand = '{command}'\nuse_terminal = false\n");
            var logger = new FileLogger(directory.FullName);
            var result = new TomlConfigurationProvider(logger).Load(path);
            Assert.True(result.IsValid);
            Assert.False(result.Configuration.FileManager.UseTerminal);
            var launcher = new RecordingLauncher();
            Assert.True(new ShellActions(result.Configuration, launcher, logger).LaunchFiles().Succeeded);
            Assert.NotNull(launcher.Request);
            Assert.Equal(Environment.ExpandEnvironmentVariables(command), launcher.Request!.FileName);
            Assert.Empty(launcher.Request.Arguments);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void LegacyManagerConfigurationStillUsesTerminal()
    {
        var directory = Directory.CreateTempSubdirectory("TenchyShell-files-");
        try
        {
            var path = Path.Combine(directory.FullName, "config.toml");
            File.WriteAllText(path, "[file_manager]\ncommand = 'yazi.exe'\n");
            var logger = new FileLogger(directory.FullName);
            var result = new TomlConfigurationProvider(logger).Load(path);
            Assert.True(result.IsValid);
            Assert.True(result.Configuration.FileManager.UseTerminal);
            var launcher = new RecordingLauncher();
            new ShellActions(result.Configuration, launcher, logger).LaunchFiles();
            Assert.NotNull(launcher.Request);
            Assert.Equal("wt.exe", launcher.Request!.FileName);
            Assert.Equal(new[] { "-w", "new", "new-tab", "yazi.exe" }, launcher.Request.Arguments);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("C:/Program Files/Windows Terminal/wt.exe", "-w new new-tab", "-w new new-tab {shell} -NoExit -Command")]
    [InlineData("C:/Program Files/WezTerm/wezterm-gui.exe", "start --always-new-process --", "start --always-new-process -- {shell} -NoExit -Command")]
    public void ConfiguredTerminalSelectsCompatibleDefaults(string terminal, string fileArguments, string commandArguments)
    {
        var directory = Directory.CreateTempSubdirectory("TenchyShell-terminal-");
        try
        {
            var path = Path.Combine(directory.FullName, "config.toml");
            File.WriteAllText(path, $"[terminal]\ncommand = '{terminal}'\ncommand_shell = 'C:/Program Files/PowerShell/pwsh.exe'\n[file_manager]\ncommand = 'C:/Program Files/Yazi/yazi.exe'\nuse_terminal = true\n");
            var logger = new FileLogger(directory.FullName);
            var result = new TomlConfigurationProvider(logger).Load(path);
            Assert.True(result.IsValid);
            Assert.Equal(fileArguments, result.Configuration.Terminal.FileManagerArguments);
            Assert.Equal(commandArguments, result.Configuration.Terminal.CommandArguments);
            var launcher = new RecordingLauncher();
            var actions = new ShellActions(result.Configuration, launcher, logger);
            Assert.True(actions.LaunchFiles().Succeeded);
            Assert.Equal(terminal, launcher.Request!.FileName);
            Assert.Equal("C:/Program Files/Yazi/yazi.exe", launcher.Request.Arguments.Last());
            Assert.True(actions.LaunchCommand("git status --short").Succeeded);
            Assert.Contains("C:/Program Files/PowerShell/pwsh.exe", launcher.Request!.Arguments);
            Assert.Equal("git status --short", launcher.Request.Arguments.Last());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ExplicitTerminalArgumentsOverrideDefaults()
    {
        var directory = Directory.CreateTempSubdirectory("TenchyShell-terminal-");
        try
        {
            var path = Path.Combine(directory.FullName, "config.toml");
            File.WriteAllText(path, "[terminal]\ncommand = 'wezterm-gui.exe'\nfile_manager_arguments = 'start --'\ncommand_arguments = 'start -- {shell} -Command'\n[file_manager]\ncommand = 'yazi.exe'\nuse_terminal = true\n");
            var logger = new FileLogger(directory.FullName);
            var result = new TomlConfigurationProvider(logger).Load(path);
            Assert.True(result.IsValid);
            var launcher = new RecordingLauncher();
            var actions = new ShellActions(result.Configuration, launcher, logger);
            actions.LaunchFiles();
            Assert.Equal(new[] { "start", "--", "yazi.exe" }, launcher.Request!.Arguments);
            actions.LaunchCommand("dir");
            Assert.Equal(new[] { "start", "--", "powershell.exe", "-Command", "dir" }, launcher.Request!.Arguments);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("start --")]
    [InlineData("start")]
    [InlineData("  start\t--")]
    public void LegacyArgumentsWithoutExecutableKeepWezTerm(string fileArguments)
    {
        var directory = Directory.CreateTempSubdirectory("TenchyShell-terminal-");
        try
        {
            var path = Path.Combine(directory.FullName, "config.toml");
            var tomlArguments = fileArguments;
            File.WriteAllText(path, $"[terminal]\nfile_manager_arguments = '{tomlArguments}'\n");
            var result = new TomlConfigurationProvider(new FileLogger(directory.FullName)).Load(path);
            Assert.True(result.IsValid);
            Assert.Equal("wezterm-gui.exe", result.Configuration.Terminal.Command);
            Assert.Equal(tomlArguments, result.Configuration.Terminal.FileManagerArguments);
            Assert.Equal("start --always-new-process -- {shell} -NoExit -Command", result.Configuration.Terminal.CommandArguments);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void WindowsTerminalPreservesPowerShellSemicolons()
    {
        var directory = Directory.CreateTempSubdirectory("TenchyShell-terminal-");
        try
        {
            var launcher = new RecordingLauncher();
            var actions = new ShellActions(ShellConfiguration.CreateDefault(), launcher, new FileLogger(directory.FullName));
            const string command = "Write-Output 'uno'; Write-Output 'dos'";
            Assert.True(actions.LaunchCommand(command).Succeeded);
            Assert.Equal("wt.exe", launcher.Request!.FileName);
            Assert.Equal(new[] { "-w", "new", "new-tab", "powershell.exe", "-NoExit", "-EncodedCommand" }, launcher.Request.Arguments.Take(6));
            Assert.Equal(command, Encoding.Unicode.GetString(Convert.FromBase64String(launcher.Request.Arguments[6])));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("cmd.exe", "powershell.exe", false)]
    [InlineData("--title pwsh.exe cmd.exe", "powershell.exe", false)]
    [InlineData("pwsh.exe", "cmd.exe", true)]
    public void WindowsTerminalUsesActualCommandTemplateToSelectEncoding(string templateShell, string configuredShell, bool encoded)
    {
        var directory = Directory.CreateTempSubdirectory("TenchyShell-terminal-");
        try
        {
            var configuration = new ShellConfiguration
            {
                Terminal = new TerminalConfiguration
                {
                    CommandShell = configuredShell,
                    CommandArguments = $"-w new new-tab {templateShell} -Command"
                }
            };
            var launcher = new RecordingLauncher();
            var actions = new ShellActions(configuration, launcher, new FileLogger(directory.FullName));
            const string command = "first; second";
            actions.LaunchCommand(command);
            var arguments = launcher.Request!.Arguments;
            Assert.Equal(encoded ? "-EncodedCommand" : "-Command", arguments[^2]);
            Assert.Equal(command, encoded ? Encoding.Unicode.GetString(Convert.FromBase64String(arguments[^1])) : arguments[^1]);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void TerminalArgumentTemplatesSplitAllWhitespace()
    {
        var directory = Directory.CreateTempSubdirectory("TenchyShell-terminal-");
        try
        {
            var configuration = new ShellConfiguration
            {
                Terminal = new TerminalConfiguration
                {
                    Command = "wezterm-gui.exe",
                    FileManagerArguments = "start\t--",
                    CommandArguments = "start\t--\t{shell}\t-Command"
                },
                FileManager = new FileManagerConfiguration { Command = "yazi.exe", UseTerminal = true }
            };
            var launcher = new RecordingLauncher();
            var actions = new ShellActions(configuration, launcher, new FileLogger(directory.FullName));
            actions.LaunchFiles();
            Assert.Equal(new[] { "start", "--", "yazi.exe" }, launcher.Request!.Arguments);
            actions.LaunchCommand("dir");
            Assert.Equal(new[] { "start", "--", "powershell.exe", "-Command", "dir" }, launcher.Request!.Arguments);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class RecordingLauncher : IProcessLauncher
    {
        public ProcessLaunchRequest? Request { get; private set; }

        public ProcessLaunchResult Launch(ProcessLaunchRequest request)
        {
            Request = request;
            return ProcessLaunchResult.Success(1234);
        }
    }
}
