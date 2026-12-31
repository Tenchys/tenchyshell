using TenchyShell.Core.Configuration;
using TenchyShell.Core.Logging;
using TenchyShell.Core.Processes;
using System.Text;

namespace TenchyShell.Core.Commands;

public sealed class ShellActions
{
    private readonly ShellConfiguration configuration;
    private readonly IProcessLauncher processLauncher;
    private readonly ILogger logger;

    public ShellActions(
        ShellConfiguration configuration,
        IProcessLauncher processLauncher,
        ILogger logger)
    {
        this.configuration = configuration;
        this.processLauncher = processLauncher;
        this.logger = logger;
    }

    public ProcessLaunchResult LaunchTerminal() => Launch(
        "terminal",
        new ProcessLaunchRequest(configuration.Terminal.Command));

    public ProcessLaunchResult LaunchFiles() => Launch(
        "administrador de archivos",
        configuration.FileManager.UseTerminal ? new ProcessLaunchRequest(
            configuration.Terminal.Command,
            BuildFileManagerArguments()) : new ProcessLaunchRequest(configuration.FileManager.Command));

    public ProcessLaunchResult LaunchLauncher() => Launch(
        "Command Palette",
        new ProcessLaunchRequest(configuration.Launcher.Command));

    public ProcessLaunchResult LaunchBrowser() => Launch(
        "navegador",
        new ProcessLaunchRequest(configuration.Applications.Browser));

    public ProcessLaunchResult LaunchCommand(string command)
    {
        var normalizedCommand = command.Trim();

        if (normalizedCommand.Length == 0)
        {
            var result = ProcessLaunchResult.Failure("El comando no puede estar vacío.");
            logger.Error(result.Error!);
            return result;
        }

        var arguments = configuration.Terminal.CommandArguments
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(argument => argument.Equals("{shell}", StringComparison.OrdinalIgnoreCase)
                ? configuration.Terminal.CommandShell
                : argument)
            .ToList();

        // Windows Terminal interprets semicolons as its own command separators, even inside arguments.
        // PowerShell's encoded command preserves the complete user command through that parser.
        var terminalName = Path.GetFileNameWithoutExtension(configuration.Terminal.Command);
        // Find the executable immediately before the shell's switches, ignoring WT option values.
        var shellArgument = arguments.Count > 0 && string.Equals(arguments[^1], "-Command", StringComparison.OrdinalIgnoreCase)
            ? arguments.Take(arguments.Count - 1).Reverse().FirstOrDefault(argument => !argument.StartsWith('-'))
            : null;
        var shellName = shellArgument is null ? string.Empty : Path.GetFileNameWithoutExtension(shellArgument);
        var usesPowerShell = string.Equals(shellName, "powershell", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(shellName, "pwsh", StringComparison.OrdinalIgnoreCase);
        if (normalizedCommand.Contains(';') &&
            string.Equals(terminalName, "wt", StringComparison.OrdinalIgnoreCase) &&
            usesPowerShell &&
            arguments.Count > 0 && string.Equals(arguments[^1], "-Command", StringComparison.OrdinalIgnoreCase))
        {
            arguments[^1] = "-EncodedCommand";
            arguments.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(normalizedCommand)));
        }
        else
        {
            arguments.Add(normalizedCommand);
        }

        return Launch(
            "comando de terminal",
            new ProcessLaunchRequest(configuration.Terminal.Command, arguments));
    }

    public ProcessLaunchResult LaunchApplication(string fileName, params string[] arguments) => Launch(
        $"aplicación '{fileName}'",
        new ProcessLaunchRequest(fileName, arguments));

    private ProcessLaunchResult Launch(string actionName, ProcessLaunchRequest request)
    {
        var result = processLauncher.Launch(request);

        if (result.Succeeded)
        {
            logger.Info($"Se lanzó {actionName} (PID: {result.ProcessId?.ToString() ?? "desconocido"}).");
        }
        else
        {
            logger.Error($"No se pudo lanzar {actionName}: {result.Error}");
        }

        return result;
    }

    private IEnumerable<string> BuildFileManagerArguments()
    {
        foreach (var argument in configuration.Terminal.FileManagerArguments.Split(
                     (char[]?)null,
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            yield return argument;
        }

        yield return configuration.FileManager.Command;
    }
}
