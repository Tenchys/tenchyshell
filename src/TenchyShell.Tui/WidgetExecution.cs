using System.Diagnostics;
using System.Text;
using TenchyShell.Core.Configuration;
using TenchyShell.Core.Diagnostics;
using TenchyShell.Win32;

namespace TenchyShell.Tui;

public sealed record WidgetExecutionResult(
    bool Succeeded,
    string Output,
    string? Error = null,
    bool TimedOut = false,
    bool Truncated = false,
    ProcessResourceSnapshot? Resources = null)
{
    public static WidgetExecutionResult Success(string output, bool truncated = false, ProcessResourceSnapshot? resources = null) =>
        new(true, output, null, false, truncated, resources);

    public static WidgetExecutionResult Failure(string error, bool timedOut = false) =>
        new(false, string.Empty, error, timedOut, false);
}

public interface IWidgetCommandRunner
{
    Task<WidgetExecutionResult> ExecuteAsync(
        TuiWidgetConfiguration widget,
        CancellationToken cancellationToken = default);
}

public static class WidgetOutputLimiter
{
    public static (string Output, bool Truncated) Limit(string value, int maximumBytes)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maximumBytes, 0);

        var bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length <= maximumBytes) return (value, false);
        return (Encoding.UTF8.GetString(bytes, 0, maximumBytes), true);
    }
}

public sealed class ExternalWidgetCommandRunner : IWidgetCommandRunner
{
    public async Task<WidgetExecutionResult> ExecuteAsync(
        TuiWidgetConfiguration widget,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(widget.Command))
        {
            return WidgetExecutionResult.Failure("El comando del widget está vacío.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = widget.Command,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in widget.Arguments) startInfo.ArgumentList.Add(argument);

        ContainedProcess contained;
        try
        {
            contained = ContainedProcess.Start(startInfo);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return WidgetExecutionResult.Failure($"No se pudo iniciar el widget: {exception.Message}");
        }

        using var ownedProcess = contained;
        var process = contained.Process;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(widget.TimeoutMilliseconds);
        var outputTask = ReadLimitedAsync(contained.StandardOutput, widget.MaxOutputBytes, timeout.Token);
        var errorTask = ReadLimitedAsync(contained.StandardError, widget.MaxOutputBytes, timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var output = await outputTask.WaitAsync(timeout.Token);
            var errorOutput = await errorTask.WaitAsync(timeout.Token);
            if (process.ExitCode != 0)
            {
                var error = string.IsNullOrWhiteSpace(errorOutput.Output)
                    ? $"El widget terminó con código {process.ExitCode}."
                    : errorOutput.Output.Trim();
                return WidgetExecutionResult.Failure(error);
            }

            return WidgetExecutionResult.Success(output.Output, output.Truncated, ProcessResourceSampler.Capture(process));
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            TryTerminate(contained);
            await AwaitExitQuietly(process);
            return cancellationToken.IsCancellationRequested
                ? WidgetExecutionResult.Failure("Actualización cancelada.")
                : WidgetExecutionResult.Failure("El widget superó su tiempo límite.", timedOut: true);
        }

    }

    private static async Task<(string Output, bool Truncated)> ReadLimitedAsync(
        StreamReader reader,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        var bytes = 0;
        var truncated = false;
        var buffer = new char[512];
        while (true)
        {
            var count = await reader.ReadAsync(buffer, cancellationToken);
            if (count == 0) break;
            if (bytes >= maximumBytes) { truncated = true; continue; }
            var chunk = new string(buffer, 0, count);
            var chunkBytes = Encoding.UTF8.GetBytes(chunk);
            var remaining = maximumBytes - bytes;
            if (chunkBytes.Length <= remaining)
            {
                builder.Append(chunk);
                bytes += chunkBytes.Length;
            }
            else
            {
                builder.Append(Encoding.UTF8.GetString(chunkBytes, 0, remaining));
                bytes = maximumBytes;
                truncated = true;
            }
        }
        return (builder.ToString(), truncated);
    }

    private static void TryTerminate(ContainedProcess process)
    {
        try
        {
            process.Terminate();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static async Task AwaitExitQuietly(Process process)
    {
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (InvalidOperationException) { }
        catch (TimeoutException) { }
    }
}
