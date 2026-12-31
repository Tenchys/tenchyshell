using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TenchyShell.Win32;

public enum ExplorerShellState
{
    Stopped,
    Running,
    ResidualProcess,
    Ambiguous
}

public sealed record ExplorerShellExitResult(bool Succeeded, ExplorerShellState State, string Message, int? ProcessId = null)
{
    public bool CanContinueWithoutExplorer => Succeeded && State == ExplorerShellState.Stopped;
    public bool WasForced { get; init; }
    public bool ShellExitRequested { get; init; }
}

/// <summary>
/// Solicita la salida cooperativa del shell Explorer en la sesión actual.
/// La terminación forzada de un residual identificado requiere autorización explícita.
/// </summary>
public sealed class ExplorerShellController
{
    private const int MaximumAttempts = 4;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan DefaultStablePeriod = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan DefaultForcedTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);
    private readonly IExplorerShellPlatform platform;

    public ExplorerShellController() : this(new ExplorerShellPlatform())
    {
    }

    internal ExplorerShellController(IExplorerShellPlatform platform)
    {
        this.platform = platform;
    }

    public ExplorerShellExitResult TryExitCurrentSession(
        bool allowForcedTermination = false,
        CancellationToken cancellationToken = default,
        Action<string>? reportProgress = null,
        Action<bool>? recordExitRequest = null) =>
        TryExitCurrentSession(DefaultTimeout, DefaultStablePeriod, DefaultPollInterval,
            allowForcedTermination, cancellationToken, reportProgress, DefaultForcedTimeout, recordExitRequest);

    internal ExplorerShellExitResult TryExitCurrentSession(
        TimeSpan timeout,
        TimeSpan stablePeriod,
        TimeSpan pollInterval,
        bool allowForcedTermination = false,
        CancellationToken cancellationToken = default,
        Action<string>? reportProgress = null,
        TimeSpan? forcedTimeout = null,
        Action<bool>? recordExitRequest = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(stablePeriod, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(pollInterval, TimeSpan.Zero);
        var terminationTimeout = forcedTimeout ?? DefaultForcedTimeout;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(terminationTimeout, TimeSpan.Zero);

        var forceIssued = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var session = platform.CurrentSessionId;
            var initial = Observe(session);
            var initialState = Describe(initial);
            if (initialState.State == ExplorerShellState.Ambiguous) return initialState;

            var processId = initialState.ProcessId;
            var originallyShell = initialState.State == ExplorerShellState.Running;
            using var target = processId.HasValue
                ? platform.OpenExplorerProcess(processId.Value, session, allowForcedTermination && originallyShell)
                : null;
            var start = platform.MonotonicTime;
            var deadline = start + timeout;
            var completionDeadline = deadline + stablePeriod;
            var nextRequest = start;
            var attempts = 0;
            var successfulRequest = false;
            string? lastRejection = null;
            TimeSpan? shellAbsentSince = null;
            TimeSpan? allAbsentSince = null;
            string? lastState = null;
            var lastProgressAt = start;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var snapshot = Observe(session);
                var state = Describe(snapshot);
                var now = platform.MonotonicTime;

                if (state.State == ExplorerShellState.Ambiguous) return state with { WasForced = forceIssued };
                if (state.ProcessId is int currentPid &&
                    (processId != currentPid || (snapshot.HasTray || snapshot.HasDesktop) && target?.HasExited == true))
                {
                    return new ExplorerShellExitResult(false, state.State,
                        $"Windows relanzó explorer.exe con PID {currentPid}; se canceló la transición.", currentPid)
                        { WasForced = forceIssued };
                }

                var shellAbsent = !snapshot.HasTray && !snapshot.HasDesktop;
                shellAbsentSince = shellAbsent ? shellAbsentSince ?? now : null;
                var allAbsent = state.State == ExplorerShellState.Stopped && (target is null || target.HasExited);
                allAbsentSince = allAbsent ? allAbsentSince ?? now : null;
                if (lastState != state.Message || now - lastProgressAt >= TimeSpan.FromSeconds(1))
                {
                    lastState = state.Message;
                    lastProgressAt = now;
                    reportProgress?.Invoke($"{(now - start).TotalSeconds:0.0} s: {state.Message}");
                }

                if (allAbsentSince.HasValue && now - allAbsentSince.Value >= stablePeriod)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var prefix = forceIssued ? "Salida tras solicitud de terminación forzada." :
                        originallyShell ? "Salida cooperativa de Explorer." : "Explorer ya estaba ausente o terminó naturalmente.";
                    return new ExplorerShellExitResult(true, ExplorerShellState.Stopped,
                        $"{prefix} Escritorio, bandeja y procesos Explorer ausentes durante {stablePeriod.TotalSeconds:0.###} s.")
                        { WasForced = forceIssued, ShellExitRequested = originallyShell && successfulRequest };
                }

                if (!forceIssued && now < deadline && originallyShell &&
                    state.State == ExplorerShellState.Running &&
                    attempts < MaximumAttempts && now >= nextRequest)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var destination = Observe(session);
                    if (target is null || target.HasExited ||
                        Describe(destination).State != ExplorerShellState.Running ||
                        destination.TrayOwner != processId ||
                        destination.DesktopOwner != processId)
                    {
                        return new ExplorerShellExitResult(false, ExplorerShellState.Ambiguous,
                            "Cambió la identidad del destinatario de la solicitud cooperativa.", processId);
                    }

                    attempts++;
                    nextRequest = now + RetryDelay;
                    // Se registra la intención antes del efecto y el resultado al volver.
                    recordExitRequest?.Invoke(false);
                    var accepted = platform.PostExplorerExit(destination.Tray);
                    if (accepted) recordExitRequest?.Invoke(true);
                    if (accepted)
                    {
                        successfulRequest = true;
                        reportProgress?.Invoke($"Intento cooperativo {attempts}: solicitud enviada a Explorer (PID {processId}).");
                    }
                    else
                    {
                        lastRejection = $"Explorer rechazó la solicitud cooperativa (error Win32 {platform.LastError}).";
                        reportProgress?.Invoke($"Intento cooperativo {attempts}: {lastRejection}");
                    }
                }

                if (now >= deadline && !allAbsent)
                {
                    if (forceIssued)
                    {
                        return state with
                        {
                            Succeeded = false,
                            Message = $"Explorer no terminó dentro del plazo tras la solicitud forzada. {state.Message}",
                            WasForced = true
                        };
                    }

                    if (!allowForcedTermination || !originallyShell || !successfulRequest ||
                        target is null || target.HasExited || !shellAbsentSince.HasValue ||
                        now - shellAbsentSince.Value < stablePeriod)
                    {
                        return state with
                        {
                            Succeeded = false,
                            Message = $"Agotado el plazo cooperativo de {timeout.TotalSeconds:0.###} s. " +
                                $"{state.Message} {lastRejection}".TrimEnd()
                        };
                    }

                    // La enumeración puede revelar ventanas de Explorer incluso cuando ya no
                    // existe su escritorio. Cualquier consulta inconclusa impide el fallback.
                    reportProgress?.Invoke($"Verificando condiciones para la terminación forzada del residual Explorer (PID {processId}).");
                    cancellationToken.ThrowIfCancellationRequested();
                    var forceConditionsVerified =
                        target.CanTerminate && target.ValidateIdentity() &&
                        platform.HasNoApplicationWindows(target.ProcessId) &&
                        target.ValidateIdentity() && platform.HasNoApplicationWindows(target.ProcessId);

                    var revalidated = Observe(session);
                    cancellationToken.ThrowIfCancellationRequested();
                    // Una salida natural simultánea sigue la misma comprobación de estabilidad.
                    if (!revalidated.HasTray && !revalidated.HasDesktop &&
                        revalidated.Processes.Count == 0 && target.HasExited)
                    {
                        deadline = now + stablePeriod;
                        completionDeadline = deadline;
                        continue;
                    }

                    if (!forceConditionsVerified)
                    {
                        return state with
                        {
                            Succeeded = false,
                            Message = $"Terminación forzada descartada: identidad, permisos o ventanas de Explorer no verificables. {state.Message}"
                        };
                    }

                    if (revalidated.HasTray || revalidated.HasDesktop ||
                        revalidated.Processes.Count != 1 || revalidated.Processes[0] != target.ProcessId ||
                        target.HasExited)
                    {
                        return new ExplorerShellExitResult(false, ExplorerShellState.Ambiguous,
                            "El estado del proceso cambió antes de la terminación forzada.", processId);
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    forceIssued = true;
                    recordExitRequest?.Invoke(false);
                    var terminated = target.TryTerminate(out var error);
                    if (terminated) recordExitRequest?.Invoke(true);
                    if (!terminated && !target.HasExited)
                    {
                        return state with
                        {
                            Succeeded = false,
                            Message = $"Falló TerminateProcess (error Win32 {error}). {state.Message}",
                            WasForced = true
                        };
                    }

                    reportProgress?.Invoke($"Solicitud de terminación forzada del residual Explorer (PID {processId}) emitida.");
                    deadline = platform.MonotonicTime + terminationTimeout;
                    completionDeadline = deadline + stablePeriod;
                }

                if (now >= completionDeadline)
                {
                    return state with
                    {
                        Succeeded = false,
                        Message = $"No se confirmó la ausencia estable de Explorer. {state.Message}",
                        WasForced = forceIssued
                    };
                }

                var remaining = (allAbsent ? completionDeadline : deadline) - platform.MonotonicTime;
                if (remaining <= TimeSpan.Zero) continue;
                platform.Delay(remaining < pollInterval ? remaining : pollInterval, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var state = GetCurrentSessionState();
            return state with
            {
                Succeeded = false,
                Message = $"Transición de Explorer cancelada. {state.Message}",
                WasForced = forceIssued
            };
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return new ExplorerShellExitResult(false, ExplorerShellState.Ambiguous,
                $"No se pudo verificar el estado de Explorer: {ex.Message}") { WasForced = forceIssued };
        }
    }

    public ExplorerShellExitResult GetCurrentSessionState()
    {
        try
        {
            return Describe(Observe(platform.CurrentSessionId));
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return new ExplorerShellExitResult(false, ExplorerShellState.Ambiguous,
                $"No se pudo verificar el estado de Explorer: {ex.Message}");
        }
    }

    private ShellSnapshot Observe(int sessionId)
    {
        var processes = platform.GetExplorerProcessIds(sessionId);
        var tray = platform.FindShellTrayWindow();
        var desktop = platform.FindShellDesktopWindow();
        return new ShellSnapshot(processes, tray, desktop,
            tray == IntPtr.Zero ? null : platform.GetWindowProcessId(tray),
            desktop == IntPtr.Zero ? null : platform.GetWindowProcessId(desktop));
    }

    private static ExplorerShellExitResult Describe(ShellSnapshot snapshot)
    {
        var processes = snapshot.Processes;
        var processId = processes.Count == 1 ? processes[0] : (int?)null;
        if (processes.Count > 1 || ((snapshot.HasTray || snapshot.HasDesktop) && processId is null))
        {
            return new ExplorerShellExitResult(false, ExplorerShellState.Ambiguous,
                $"Estado ambiguo: se requiere exactamente un explorer.exe asociado a las superficies del shell; se encontraron {processes.Count} procesos.");
        }

        if (snapshot.HasTray && snapshot.TrayOwner != processId || snapshot.HasDesktop && snapshot.DesktopOwner != processId)
        {
            return new ExplorerShellExitResult(false, ExplorerShellState.Ambiguous,
                $"Superficies del shell ambiguas: Shell_TrayWnd PID {snapshot.TrayOwner}, escritorio PID {snapshot.DesktopOwner}, Explorer esperado PID {processId}.",
                processId);
        }

        if (processId is null)
        {
            return new ExplorerShellExitResult(true, ExplorerShellState.Stopped,
                "Shell_TrayWnd, escritorio y procesos Explorer ausentes en la sesión actual.");
        }

        if (snapshot.HasTray && snapshot.HasDesktop)
        {
            return new ExplorerShellExitResult(true, ExplorerShellState.Running,
                $"Explorer actúa como shell de la sesión (PID {processId}).", processId);
        }

        return new ExplorerShellExitResult(false, ExplorerShellState.ResidualProcess,
            $"Explorer residual (PID {processId}): bandeja {(snapshot.HasTray ? "presente" : "ausente")}, escritorio {(snapshot.HasDesktop ? "presente" : "ausente")}.",
            processId);
    }

    private sealed record ShellSnapshot(IReadOnlyList<int> Processes, IntPtr Tray, IntPtr Desktop, int? TrayOwner, int? DesktopOwner)
    {
        public bool HasTray => Tray != IntPtr.Zero;
        public bool HasDesktop => Desktop != IntPtr.Zero;
    }
}

internal interface IExplorerShellPlatform
{
    int CurrentSessionId { get; }
    int LastError { get; }
    TimeSpan MonotonicTime { get; }
    IReadOnlyList<int> GetExplorerProcessIds(int sessionId);
    IntPtr FindShellTrayWindow();
    IntPtr FindShellDesktopWindow();
    int GetWindowProcessId(IntPtr window);
    IExplorerProcess OpenExplorerProcess(int processId, int sessionId, bool allowTerminate);
    bool HasNoApplicationWindows(int processId);
    bool PostExplorerExit(IntPtr window);
    void Delay(TimeSpan duration, CancellationToken cancellationToken);
}

internal interface IExplorerProcess : IDisposable
{
    int ProcessId { get; }
    bool HasExited { get; }
    bool CanTerminate { get; }
    bool ValidateIdentity();
    bool TryTerminate(out int error);
}

internal sealed class ExplorerShellPlatform : IExplorerShellPlatform
{
    // Mensaje privado usado por la acción interactiva "Salir de Explorer".
    private const uint ExplorerExitMessage = NativeMethods.WM_USER + 436;
    private const uint Synchronize = 0x00100000;
    private const uint QueryLimitedInformation = 0x1000;
    private const uint Terminate = 0x0001;

    public int CurrentSessionId
    {
        get
        {
            using var current = Process.GetCurrentProcess();
            return current.SessionId;
        }
    }

    public int LastError => Marshal.GetLastWin32Error();
    public TimeSpan MonotonicTime => Stopwatch.GetElapsedTime(0);

    public IReadOnlyList<int> GetExplorerProcessIds(int sessionId)
    {
        var matching = new List<int>();
        var explorers = Process.GetProcessesByName("explorer");
        try
        {
            foreach (var explorer in explorers)
            {
                try
                {
                    if (explorer.SessionId == sessionId) matching.Add(explorer.Id);
                }
                catch (InvalidOperationException) when (explorer.HasExited)
                {
                    // La instancia terminó durante la consulta.
                }
            }
        }
        finally
        {
            foreach (var explorer in explorers) explorer.Dispose();
        }

        matching.Sort();
        return matching;
    }

    public IntPtr FindShellTrayWindow() => NativeMethods.FindWindow("Shell_TrayWnd", null);
    public IntPtr FindShellDesktopWindow() => NativeMethods.GetShellWindow();

    public int GetWindowProcessId(IntPtr window)
    {
        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        return checked((int)processId);
    }

    public IExplorerProcess OpenExplorerProcess(int processId, int sessionId, bool allowTerminate)
    {
        var access = Synchronize | QueryLimitedInformation;
        var handle = NativeMethods.OpenProcess(access | (allowTerminate ? Terminate : 0), false, (uint)processId);
        if (handle.IsInvalid && allowTerminate)
        {
            handle.Dispose();
            handle = NativeMethods.OpenProcess(access, false, (uint)processId);
            allowTerminate = false;
        }

        if (handle.IsInvalid)
        {
            var error = LastError;
            handle.Dispose();
            throw new Win32Exception(error, $"No se pudo abrir el proceso Explorer (PID {processId}).");
        }

        try
        {
            return new ExplorerProcess(handle, processId, sessionId, allowTerminate);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public bool HasNoApplicationWindows(int processId)
    {
        var clear = true;
        var enumerated = NativeMethods.EnumWindows((window, _) =>
        {
            var owner = GetWindowProcessId(window);
            if (owner == 0 && NativeMethods.IsWindow(window))
                clear = false;
            if (owner != processId) return true;

            var windowClass = NativeMethods.GetWindowClassName(window);
            if (string.IsNullOrEmpty(windowClass) || NativeMethods.IsWindowVisible(window) ||
                windowClass is "CabinetWClass" or "ExploreWClass" or "#32770")
            {
                clear = false;
            }

            return true;
        }, IntPtr.Zero);

        return enumerated && clear;
    }

    public bool PostExplorerExit(IntPtr window) =>
        NativeMethods.PostMessage(window, ExplorerExitMessage, IntPtr.Zero, IntPtr.Zero);

    public void Delay(TimeSpan duration, CancellationToken cancellationToken)
    {
        if (cancellationToken.WaitHandle.WaitOne(duration))
            cancellationToken.ThrowIfCancellationRequested();
    }

    private sealed class ExplorerProcess : IExplorerProcess
    {
        private readonly SafeProcessHandle handle;
        private readonly int sessionId;
        private readonly long creationTime;

        public ExplorerProcess(SafeProcessHandle handle, int processId, int sessionId, bool canTerminate)
        {
            this.handle = handle;
            ProcessId = processId;
            this.sessionId = sessionId;
            CanTerminate = canTerminate;
            creationTime = ReadCreationTime();

            if (!ValidateIdentity())
                throw new InvalidOperationException($"No se pudo comprobar la identidad de Explorer (PID {processId}).");
        }

        public int ProcessId { get; }
        public bool CanTerminate { get; }

        public bool HasExited => NativeMethods.WaitForSingleObject(handle, 0) switch
        {
            0 => true,
            258 => false,
            _ => throw new Win32Exception(Marshal.GetLastWin32Error(), "No se pudo consultar el handle de Explorer.")
        };

        private long ReadCreationTime()
        {
            if (!NativeMethods.GetProcessTimes(handle, out var created, out _, out _, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "No se pudo consultar el inicio de Explorer.");
            return created;
        }

        public bool ValidateIdentity()
        {
            if (HasExited || NativeMethods.GetProcessId(handle) != (uint)ProcessId ||
                !NativeMethods.ProcessIdToSessionId((uint)ProcessId, out var currentSession) ||
                currentSession != (uint)sessionId || ReadCreationTime() != creationTime)
                return false;

            var image = new StringBuilder(32768);
            uint size = (uint)image.Capacity;
            if (!NativeMethods.QueryFullProcessImageName(handle, 0, image, ref size))
                return false;

            var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            return string.Equals(expected, image.ToString(), StringComparison.OrdinalIgnoreCase) && !HasExited;
        }

        public bool TryTerminate(out int error)
        {
            var result = NativeMethods.TerminateProcess(handle, 1);
            error = result ? 0 : Marshal.GetLastWin32Error();
            return result;
        }

        public void Dispose() => handle.Dispose();
    }
}
