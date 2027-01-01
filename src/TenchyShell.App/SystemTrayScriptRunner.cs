using System.Diagnostics;
using System.Text;
using System.Text.Json;
using TenchyShell.Core.Diagnostics;
using TenchyShell.Core.SystemTray;
using TenchyShell.Win32;

namespace TenchyShell.App;

public sealed class SystemTrayScriptRunner : ISystemTrayScriptRunner
{
    private const int MaximumOutputBytes = 32 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };
    private readonly LiveBenchmarkRecorder? benchmarkRecorder;

    public SystemTrayScriptRunner(LiveBenchmarkRecorder? benchmarkRecorder = null)
    {
        this.benchmarkRecorder = benchmarkRecorder;
    }

    public async Task<SystemTrayScriptOutputResult> RunAsync(
        SystemTrayItemConfiguration item,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(item.Command))
        {
            return SystemTrayScriptOutputResult.Failure("El elemento no tiene command configurado.");
        }

        var command = ResolvePath(item.Command, workingDirectory);
        var startInfo = new ProcessStartInfo
        {
            FileName = command,
            WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory : Environment.CurrentDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (var argument in item.Arguments)
        {
            startInfo.ArgumentList.Add(ResolvePath(argument, workingDirectory));
        }

        // The service also owns its refresh lifetime, but keeping a runner-local
        // deadline lets its outcome distinguish a configured timeout from an
        // external cancellation (close, disposal, or superseding refresh).
        using var cancellation = new CancellationGate();
        using var executionTimeout = new CancellationTokenSource();
        using var callerRegistration = cancellationToken.Register(() => cancellation.Cancel(CancellationOrigin.Caller));
        using var timeoutRegistration = executionTimeout.Token.Register(() => cancellation.Cancel(CancellationOrigin.Timeout));
        if (item.TimeoutMilliseconds == 0) executionTimeout.Cancel();
        else executionTimeout.CancelAfter(item.TimeoutMilliseconds);
        var executionToken = cancellation.Token;
        var stopwatch = Stopwatch.StartNew();
        ContainedProcess? contained = null;

        try
        {
            executionToken.ThrowIfCancellationRequested();
            contained = ContainedProcess.Start(startInfo);
            var process = contained.Process;

            using (executionToken.Register(() => TryTerminate(contained)))
            {
                // Draining both pipes continues after the retained output reaches
                // its cap, so a noisy child cannot block on either redirected pipe.
                var outputTask = ReadLimitedAsync(contained.StandardOutput, MaximumOutputBytes, executionToken);
                var errorTask = ReadLimitedAsync(contained.StandardError, MaximumOutputBytes, executionToken);
                await process.WaitForExitAsync(executionToken).ConfigureAwait(false);
                var output = await outputTask.WaitAsync(executionToken).ConfigureAwait(false);
                var error = await errorTask.WaitAsync(executionToken).ConfigureAwait(false);
                if (process.ExitCode != 0)
                {
                    RecordCompletedMetrics(false);
                    return SystemTrayScriptOutputResult.Failure(
                        string.IsNullOrWhiteSpace(error)
                            ? $"El script terminó con código {process.ExitCode}."
                            : error.Trim(),
                        SystemTrayScriptExecutionOutcome.ProcessError);
                }

                if (output.Truncated)
                {
                    RecordCompletedMetrics(false);
                    return SystemTrayScriptOutputResult.Failure(
                        "La salida JSON del script supera 32 KiB.",
                        SystemTrayScriptExecutionOutcome.InvalidOutput);
                }

                try
                {
                    var result = JsonSerializer.Deserialize<SystemTrayScriptOutput>(output.Value, JsonOptions);
                    if (result is null)
                    {
                        RecordCompletedMetrics(false);
                        return SystemTrayScriptOutputResult.Failure(
                            "El script devolvió JSON vacío.",
                            SystemTrayScriptExecutionOutcome.InvalidOutput);
                    }
                    RecordCompletedMetrics(true);
                    return SystemTrayScriptOutputResult.Success(result);
                }
                catch (JsonException exception)
                {
                    RecordCompletedMetrics(false);
                    return SystemTrayScriptOutputResult.Failure(
                        $"JSON inválido: {exception.Message}",
                        SystemTrayScriptExecutionOutcome.InvalidOutput);
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (contained is not null)
            {
                TryTerminate(contained);
                await AwaitExitQuietly(contained.Process).ConfigureAwait(false);
            }
            var timedOut = cancellation.Origin == CancellationOrigin.Timeout;
            benchmarkRecorder?.RecordPeriodicExecutionMetrics(PeriodicExecutionMetrics.Completed(
                "system_tray",
                succeeded: false,
                cancelled: !timedOut,
                timedOut: timedOut,
                durationMilliseconds: stopwatch.ElapsedMilliseconds));
            return SystemTrayScriptOutputResult.Failure(
                "El script fue cancelado o superó el timeout.",
                timedOut
                    ? SystemTrayScriptExecutionOutcome.TimedOut
                    : SystemTrayScriptExecutionOutcome.Cancelled);
        }
        catch (Exception exception)
        {
            benchmarkRecorder?.RecordPeriodicExecutionMetrics(PeriodicExecutionMetrics.Completed(
                "system_tray", succeeded: false, durationMilliseconds: stopwatch.ElapsedMilliseconds));
            return SystemTrayScriptOutputResult.Failure(
                $"No se pudo ejecutar el script: {exception.Message}",
                SystemTrayScriptExecutionOutcome.ExecutionError);
        }
        finally
        {
            contained?.Dispose();
        }

        void RecordCompletedMetrics(bool succeeded)
        {
            var resources = ProcessResourceSampler.Capture(contained!.Process);
            benchmarkRecorder?.RecordPeriodicExecutionMetrics(
                PeriodicExecutionMetrics.Completed(
                    "system_tray",
                    succeeded,
                    cpuMilliseconds: resources.CpuMilliseconds,
                    readBytes: resources.ReadBytes,
                    writtenBytes: resources.WrittenBytes,
                    peakWorkingSetBytes: resources.PeakWorkingSetBytes,
                    durationMilliseconds: stopwatch.ElapsedMilliseconds));
        }
    }

    private static string ResolvePath(string value, string workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(value) || Path.IsPathRooted(value))
        {
            return value;
        }

        var candidate = Path.GetFullPath(Path.Combine(workingDirectory, value));
        return File.Exists(candidate) ? candidate : value;
    }

    private static void TryTerminate(ContainedProcess process)
    {
        try
        {
            process.Terminate();
        }
        catch
        {
            // El resultado del script ya informa del timeout; no ocultar el error original.
        }
    }

    private static async Task<LimitedOutput> ReadLimitedAsync(StreamReader reader, int maximumBytes, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        var bytes = 0;
        var truncated = false;
        var buffer = new char[512];

        while (true)
        {
            var count = await reader.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (count == 0) break;

            var chunk = new string(buffer, 0, count);
            var chunkBytes = Encoding.UTF8.GetBytes(chunk);
            var remaining = maximumBytes - bytes;
            if (remaining <= 0)
            {
                truncated = true;
            }
            else if (chunkBytes.Length <= remaining)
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

        return new LimitedOutput(builder.ToString(), truncated);
    }

    private static async Task AwaitExitQuietly(Process process)
    {
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // The process was not started.
        }
        catch (TimeoutException) { }
    }

    internal enum CancellationOrigin { None, Caller, Timeout }

    internal sealed class CancellationGate : IDisposable
    {
        private readonly CancellationTokenSource source = new();
        private int origin;
        public CancellationToken Token => source.Token;
        public CancellationOrigin Origin => (CancellationOrigin)Volatile.Read(ref origin);

        public void Cancel(CancellationOrigin reason)
        {
            if (Interlocked.CompareExchange(ref origin, (int)reason, (int)CancellationOrigin.None) == (int)CancellationOrigin.None)
                source.Cancel();
        }

        public void Dispose() => source.Dispose();
    }

    private sealed record LimitedOutput(string Value, bool Truncated)
    {
        public string Trim() => Value.Trim();

        public static implicit operator string(LimitedOutput output) => output.Value;
    }
}
