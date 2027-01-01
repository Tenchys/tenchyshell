using System.Diagnostics;
using System.IO.Pipes;
using TenchyShell.Core.Runtime;
using TenchyShell.Core.Logging;
using TenchyShell.Core.Session;
using TenchyShell.Win32;

namespace TenchyShell.App;

/// <summary>Propietario de las mutaciones de sesión. Vive hasta que el host termine realmente.</summary>
internal sealed class SessionSupervisor : IDisposable
{
    private readonly FileLogger logger = new(logFileName: "supervisor.log");
    private readonly SupervisorState state = new();
    private readonly VisibilityLedger visibility = new();
    private readonly HashSet<WindowOwnership> uncertainVisibility = new();
    private readonly SemaphoreSlim operations = new(1);
    private readonly ExplorerShellController explorer = new();
    private SupervisorWindow? window;
    private SupervisorChannel? channel;
    private bool explorerOwned;
    private ExplorerShellExitResult? initial;
    private readonly object phaseGate = new();
    private int explicitRecovery;
    private long intentUntil;
    private long explorerLaunchIssuedAt;
    private int activityFlags;
    private int activityGeneration;
    private readonly CancellationTokenSource transitionCancellation = new();
    private readonly ManualResetEventSlim windowsResolved = new(false);
    private readonly Dictionary<long, WindowOwnership> initialWindows = new();

    public static int Run()
    {
        var name = Environment.GetEnvironmentVariable("TENCHY_SUPERVISOR_PIPE");
        var hostId = Environment.GetEnvironmentVariable("TENCHY_SUPERVISOR_HOST");
        var created = Environment.GetEnvironmentVariable("TENCHY_SUPERVISOR_CREATED");
        var desktop = Environment.GetEnvironmentVariable("TENCHY_SUPERVISOR_DESKTOP");
        Environment.SetEnvironmentVariable("TENCHY_SUPERVISOR_PIPE", null);
        Environment.SetEnvironmentVariable("TENCHY_SUPERVISOR_HOST", null);
        Environment.SetEnvironmentVariable("TENCHY_SUPERVISOR_CREATED", null);
        Environment.SetEnvironmentVariable("TENCHY_SUPERVISOR_DESKTOP", null);
        if (string.IsNullOrWhiteSpace(name) || !name.StartsWith("TenchyShell.Supervisor.", StringComparison.Ordinal) ||
            !int.TryParse(hostId, out var pid) || !long.TryParse(created, out var ticks)) return 1;
        try
        {
            using var host = Process.GetProcessById(pid);
            if (host.StartTime.ToUniversalTime().Ticks != ticks || host.SessionId != Process.GetCurrentProcess().SessionId ||
                !string.Equals(host.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) ||
                !SupervisorPlatform.SameUserAndIntegrity(host) || desktop is null ||
                !string.Equals(desktop, SupervisorPlatform.CurrentDesktop(), StringComparison.Ordinal)) return 1;
            using var guard = SingleInstanceGuard.TryAcquire("Local\\TenchyShell.SessionSupervisor", out var acquired) ? acquired : null;
            if (guard is null) return 1;
            using var server = NamedPipeSessionSecurity.CreateServer(name, 1);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            server.WaitForConnectionAsync(timeout.Token).GetAwaiter().GetResult();
            if (!SupervisorPipePeer.IsClient(server, pid)) return 1;
            using var supervisor = new SessionSupervisor();
            supervisor.logger.Info("Supervisor conectado al host verificado.");
            using var channel = new SupervisorChannel(server, supervisor.HandleAsync);
            supervisor.channel = channel;
            var monitor = supervisor.MonitorAsync(host);
            var hostExit = host.WaitForExitAsync();
            Task.WhenAny(hostExit, channel.Disconnected).GetAwaiter().GetResult();
            var waitForHost = false;
            lock (supervisor.phaseGate)
            {
                if (host.HasExited) supervisor.state.HostExited();
                else
                {
                    waitForHost = supervisor.state.ChannelDisconnected();
                    if (!waitForHost)
                        supervisor.logger.Error("Canal desconectado sin cierre final. Se recuperan las obligaciones antes de salir.");
                }
                supervisor.transitionCancellation.Cancel();
            }
            // Una orden final válida acredita la limpieza, pero el host todavía puede
            // conservar recursos. Nunca esperar su salida bajo phaseGate.
            if (waitForHost)
            {
                hostExit.GetAwaiter().GetResult();
                lock (supervisor.phaseGate) supervisor.state.HostExited();
            }
            var recovered = true;
            while (true)
            {
                var phase = supervisor.state.Phase;
                if (phase == SupervisorPhase.WindowsPending)
                {
                    if (!supervisor.windowsResolved.Wait(TimeSpan.FromSeconds(30)))
                        supervisor.logger.Error("Cierre de Windows sin resolver. Se conserva la recuperación pendiente.");
                    continue;
                }
                var generation = supervisor.state.Generation;
                if (phase == SupervisorPhase.Recovering)
                {
                    recovered = supervisor.RecoverAsync().GetAwaiter().GetResult();
                }
                lock (supervisor.phaseGate)
                {
                    if (supervisor.state.Phase == SupervisorPhase.WindowsPending ||
                        supervisor.state.Generation != generation) continue;
                    supervisor.state.Finish();
                    break;
                }
            }
            supervisor.state.Finish();
            supervisor.logger.Info("Supervisor finalizado.");
            return recovered ? 0 : 2;
        }
        catch (Exception ex)
        {
            new FileLogger(logFileName: "supervisor.log").Error("Falló el supervisor.", ex);
            return 1;
        }
    }

    private Task<SupervisorReply> HandleAsync(SupervisorRequest request)
    {
        var generation = state.Generation;
        if (request.Command == SupervisorCommand.CancelTransition)
        {
            transitionCancellation.Cancel();
            return Task.FromResult(new SupervisorReply(true));
        }
        return Task.Run<SupervisorReply>(async () =>
        {
            await operations.WaitAsync().ConfigureAwait(false);
            try
            {
                if (RejectStaleRequest(state, request.Command, generation) is { } rejection) return rejection;
                switch (request.Command)
                {
                    case SupervisorCommand.Hello:
                        if (window is not null || state.Phase != SupervisorPhase.Preparing ||
                            !HotkeyParser.TryParse(request.Hotkey ?? "", out var key, out var error))
                            return new(false, "Atajo de recuperación inválido o inicio repetido.");
                        initial = explorer.GetCurrentSessionState();
                        foreach (var entry in new WorkspaceWindowService().CaptureSnapshot("supervisor_initial").Windows)
                        {
                            if (SupervisorPlatform.Identify(entry.Handle.ToInt64()) is { } initialIdentity)
                                initialWindows[initialIdentity.Handle] = initialIdentity;
                        }
                        try
                        {
                            window = new SupervisorWindow(key, OnSession, OnRecovery, visibility.Forget, OnActivity);
                        }
                        catch (RecoveryHotkeyRegistrationException exception)
                        {
                            logger.Error("No se pudo registrar el atajo obligatorio de recuperación.", exception);
                            return new(false, SupervisorClient.RecoveryHotkeyUnavailable);
                        }
                        logger.Info("Supervisor preparado.");
                        return new(true);
                    case SupervisorCommand.BeginStartup:
                        return new(state.BeginStartup(generation));
                    case SupervisorCommand.Activate:
                        return new(state.Activate(generation));
                    case SupervisorCommand.ExitExplorer:
                        var exitGeneration = generation;
                        if (!state.CanMutate(exitGeneration) || initial is null) return new(false, "Sesión suspendida.");
                        var current = explorer.GetCurrentSessionState();
                        if (current.State != initial.State || current.ProcessId != initial.ProcessId)
                            return new(false, "Cambió la identidad inicial de Explorer.");
                        var result = explorer.TryExitCurrentSession(request.Flag, transitionCancellation.Token, recordExitRequest: accepted =>
                        {
                            if (!accepted && !state.CanMutate(exitGeneration))
                                transitionCancellation.Cancel();
                            if (!accepted) transitionCancellation.Token.ThrowIfCancellationRequested();
                            if (accepted) explorerOwned = true;
                        });
                        logger.Info($"Transición de Explorer finalizada. Estado {result.State}, éxito {result.Succeeded}, solicitud propia {explorerOwned}.");
                        return new(result.CanContinueWithoutExplorer, result.Message, result.ShellExitRequested);
                    case SupervisorCommand.RecoverExplorer:
                        if (!state.CanMutate(generation)) return new(false, "Sesión suspendida.");
                        if (Volatile.Read(ref intentUntil) > Stopwatch.GetTimestamp()) return new(false, "Acción de sesión pendiente.");
                        if (!request.Flag && !explorerOwned) return new(true);
                        return new(RestoreExplorer(explicitRequest: request.Flag, generation));
                    case SupervisorCommand.SessionIntent:
                        if (!state.IsCurrent(SupervisorPhase.Active, generation)) return new(false, "Sesión suspendida.");
                        Volatile.Write(ref intentUntil, request.Flag ? Stopwatch.GetTimestamp() + 8 * Stopwatch.Frequency : 0);
                        return new(true);
                    case SupervisorCommand.Visibility:
                        var visibilityGeneration = generation;
                        if (request.Window is not { } identity)
                            return new(false, Visibility: new(VisibilityStage.InvalidIdentity));
                        if (!state.CanMutate(visibilityGeneration))
                            return new(false, Visibility: new(VisibilityStage.SessionSuspended));
                        if (request.Flag)
                        {
                            if (!visibility.Owns(identity)) return new(false, Visibility: new(VisibilityStage.NotOwned));
                            if (!state.CanMutate(visibilityGeneration)) return new(false, Visibility: new(VisibilityStage.SessionSuspended));
                            if (uncertainVisibility.Contains(identity))
                            {
                                var observedShow = SupervisorPlatform.Visible(identity, out var showFailure);
                                if (observedShow != true)
                                    return new(false, Visibility: observedShow is null ? showFailure : new(VisibilityStage.ConfirmationTimeout));
                                uncertainVisibility.Remove(identity);
                                visibility.Forget(identity.Handle);
                                return new(true, Visibility: new(VisibilityStage.Completed));
                            }
                            var shown = SupervisorPlatform.SetVisible(identity, true);
                            if (shown.Stage == VisibilityStage.ConfirmationTimeout) uncertainVisibility.Add(identity);
                            if (shown.Success) visibility.Forget(identity.Handle);
                            return new(shown.Success, Visibility: shown);
                        }
                        var observed = SupervisorPlatform.Visible(identity, out var observationFailure);
                        if (observed is null) return new(false, Visibility: observationFailure);
                        if (observed != true) return new(false, Visibility: new(VisibilityStage.ObservationMismatch));
                        initialWindows.TryAdd(identity.Handle, identity);
                        if (!state.CanMutate(visibilityGeneration)) return new(false, Visibility: new(VisibilityStage.SessionSuspended));
                        VisibilityResult hidden;
                        hidden = SupervisorPlatform.SetVisible(identity, false);
                        if (hidden.Success)
                        {
                            visibility.ConfirmHidden(identity);
                        }
                        return new(hidden.Success, Visibility: hidden);
                    case SupervisorCommand.PrepareExit:
                        return PrepareExit(state, generation);
                    case SupervisorCommand.CancelExit:
                        return new(state.CancelExit());
                    case SupervisorCommand.CompleteExit:
                        return new(state.CompleteExit(request.Sequence));
                    default: return new(false, "Orden no admitida.");
                }
            }
            finally { operations.Release(); }
        });
    }

    internal static SupervisorReply? RejectStaleRequest(SupervisorState state, SupervisorCommand command, long generation)
    {
        if (command == SupervisorCommand.CancelExit || state.Generation == generation) return null;
        return new(false, "Solicitud de una generación anterior.",
            Retryable: command == SupervisorCommand.PrepareExit &&
                state.Phase is SupervisorPhase.Active or SupervisorPhase.WindowsPending,
            SessionPending: state.Phase == SupervisorPhase.WindowsPending);
    }

    internal static SupervisorReply PrepareExit(SupervisorState state, long generation)
    {
        if (!state.RequestExit(generation)) return new(false, "Sesión suspendida.",
            Retryable: state.Phase is SupervisorPhase.Active or SupervisorPhase.WindowsPending,
            SessionPending: state.Phase == SupervisorPhase.WindowsPending);
        return new(true, Generation: generation + 1);
    }

    private void OnSession(bool query, bool confirmed, bool logoff)
    {
        // El callback solo cambia la fase. Nunca espera al canal ni ejecuta recuperación.
        lock (phaseGate)
        {
            if (logoff) System.Diagnostics.Trace.TraceInformation("Windows notificó cierre de sesión.");
            if (query) { windowsResolved.Reset(); state.QueryWindows(); transitionCancellation.Cancel(); }
            else { state.EndWindows(confirmed); Volatile.Write(ref intentUntil, 0); windowsResolved.Set(); }
        }
        // El host puede haber recibido antes su propio WM_ENDSESSION. Avisar también
        // desde este proceso permite reintentar cuando ambos observadores reanudaron.
        if (!query && !confirmed && channel is { } current)
        {
            _ = Task.Run(async () =>
            {
                try { await current.SendAsync(new(SupervisorCommand.SessionResumed), TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
                catch (Exception) { }
            });
        }
    }

    private void OnRecovery()
    {
        var generation = state.Generation;
        if (Interlocked.Exchange(ref explicitRecovery, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            await operations.WaitAsync().ConfigureAwait(false);
            try
            {
                if (state.CanMutate(generation) &&
                    Volatile.Read(ref intentUntil) <= Stopwatch.GetTimestamp()) RestoreExplorer(explicitRequest: true, generation);
            }
            finally { operations.Release(); Interlocked.Exchange(ref explicitRecovery, 0); }
        });
    }

    private void OnActivity(int flag, bool paused)
    {
        lock (phaseGate)
        {
            if (flag != 0) activityFlags = paused ? activityFlags | flag : activityFlags & ~flag;
            Interlocked.Increment(ref activityGeneration);
        }
    }

    private async Task MonitorAsync(Process host)
    {
        var health = new LoopHealth();
        var alerted = false;
        var startup = Stopwatch.StartNew();
        var activity = Volatile.Read(ref activityGeneration);
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            try
            {
                if (host.HasExited || state.Phase is SupervisorPhase.Finished or SupervisorPhase.WindowsConfirmed) return;
                if (state.Phase is SupervisorPhase.Preparing or SupervisorPhase.Starting && startup.Elapsed > TimeSpan.FromSeconds(60))
                {
                    if (state.ExpireStartup())
                    {
                        logger.Error("La preparación agotó su plazo. Se suspenden nuevas mutaciones.");
                        _ = Task.Run(() => SupervisorPlatform.ShowWarning("La preparación de TenchyShell agotó su plazo. Abra el Administrador de tareas con Ctrl+Shift+Esc si necesita recuperar la sesión."));
                    }
                    continue;
                }
                long sequence;
                lock (health)
                {
                    var currentActivity = Volatile.Read(ref activityGeneration);
                    if (currentActivity != activity) { activity = currentActivity; health.Reset(); alerted = false; }
                    if (state.Phase != SupervisorPhase.Active || Volatile.Read(ref activityFlags) != 0)
                    { health.Reset(); alerted = false; continue; }
                    sequence = health.Probe();
                    if (health.Suspected && !alerted)
                    {
                        alerted = true;
                        _ = Task.Run(() => SupervisorPlatform.ShowWarning(
                            "TenchyShell no responde. Use el atajo de recuperación configurado para iniciar Explorer, o Ctrl+Shift+Esc para abrir el Administrador de tareas."));
                    }
                    if (!health.Suspected) alerted = false;
                }
                _ = ProbeAsync(sequence, health);
            }
            catch (Exception) { health.Reset(); }
        }
    }

    private async Task ProbeAsync(long sequence, LoopHealth health)
    {
        try
        {
            var reply = await channel!.SendAsync(new(SupervisorCommand.Probe, Sequence: sequence), TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            lock (health) { if (reply.Success) health.Reply(sequence); }
        }
        catch (Exception) { }
    }

    private async Task<bool> RecoverAsync()
    {
        while (state.Phase == SupervisorPhase.Recovering && Volatile.Read(ref intentUntil) > Stopwatch.GetTimestamp())
            await Task.Delay(100).ConfigureAwait(false);
        await operations.WaitAsync().ConfigureAwait(false);
        try
        {
            var generation = state.Generation;
            if (!state.IsCurrent(SupervisorPhase.Recovering, generation)) return false;
            var recovered = RecoverWindows(state, generation, visibility,
                item => (SupervisorPlatform.Visible(item, out var failure), failure),
                SupervisorPlatform.SetVisible,
                result => logger.Error($"No se pudo restaurar una ventana administrada. etapa={result.Stage}, Win32={result.Win32Error?.ToString() ?? "sin_codigo"}."),
                () => Thread.Sleep(100), uncertainVisibility);
            if (explorerOwned && state.IsCurrent(SupervisorPhase.Recovering, generation))
                recovered &= RestoreExplorer(false, generation);
            return recovered;
        }
        finally { operations.Release(); }
    }

    /// <summary>Conserva obligaciones no verificadas y reintenta una vez mientras siga vigente la generación.</summary>
    internal static bool RecoverWindows(SupervisorState state, long generation, VisibilityLedger ledger,
        Func<WindowOwnership, (bool? Visible, VisibilityResult Failure)> observe,
        Func<WindowOwnership, bool, VisibilityResult> setVisible, Action<VisibilityResult> reportFailure,
        Action retryDelay, HashSet<WindowOwnership>? uncertain = null)
    {
        uncertain ??= new();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (!state.IsCurrent(SupervisorPhase.Recovering, generation)) return false;
            foreach (var item in ledger.Entries())
            {
                if (!state.IsCurrent(SupervisorPhase.Recovering, generation)) return false;
                if (!ledger.Owns(item)) continue;
                var (visible, failure) = observe(item);
                if (!state.IsCurrent(SupervisorPhase.Recovering, generation)) return false;
                if (!ledger.Owns(item)) continue;
                if (visible == true || visible is null && failure.Stage == VisibilityStage.IdentityLost)
                {
                    uncertain.Remove(item);
                    ledger.Forget(item.Handle);
                    continue;
                }
                if (visible == false)
                {
                    // Una solicitud asíncrona puede seguir en la cola tras el timeout.
                    if (uncertain.Contains(item))
                    {
                        reportFailure(new(VisibilityStage.ConfirmationTimeout));
                        continue;
                    }
                    // SetVisible vuelve a verificar la identidad antes de actuar.
                    failure = setVisible(item, true);
                    if (failure.Stage == VisibilityStage.ConfirmationTimeout) uncertain.Add(item);
                    if (!state.IsCurrent(SupervisorPhase.Recovering, generation)) return false;
                    if (!ledger.Owns(item)) continue;
                    if (failure.Success || failure.Stage == VisibilityStage.IdentityLost)
                    {
                        uncertain.Remove(item);
                        ledger.Forget(item.Handle);
                        continue;
                    }
                }
                reportFailure(failure);
            }
            if (ledger.Entries().Length == 0) return true;
            if (attempt == 0) retryDelay();
        }
        return false;
    }

    private bool RestoreExplorer(bool explicitRequest, long generation)
    {
        var phase = state.Phase;
        var watch = Stopwatch.StartNew();
        var stable = TimeSpan.Zero;
        ExplorerShellExitResult? last = null;
        var launched = false;
        while (watch.Elapsed < TimeSpan.FromSeconds(12))
        {
            if (phase is not (SupervisorPhase.Starting or SupervisorPhase.Active or SupervisorPhase.Recovering) ||
                !state.IsCurrent(phase, generation)) return false;
            var current = explorer.GetCurrentSessionState();
            if (current.State != last?.State || current.ProcessId != last?.ProcessId) stable = watch.Elapsed;
            last = current;
            if (watch.Elapsed - stable >= TimeSpan.FromSeconds(2))
            {
                if (current.State == ExplorerShellState.Running) { explorerOwned = false; explorerLaunchIssuedAt = 0; return true; }
                if (current.State == ExplorerShellState.Stopped && !launched && (explicitRequest || explorerOwned) &&
                    (explorerLaunchIssuedAt == 0 || Stopwatch.GetElapsedTime(explorerLaunchIssuedAt) >= TimeSpan.FromSeconds(12)))
                {
                    // No mantener el bloqueo del callback de Windows durante Process.Start.
                    // Una emisión anterior puede seguir pendiente tras una cancelación.
                    if (!state.IsCurrent(phase, generation) ||
                        Volatile.Read(ref intentUntil) > Stopwatch.GetTimestamp()) return false;
                    explorerLaunchIssuedAt = Stopwatch.GetTimestamp();
                    launched = true;
                    try
                    {
                        using var process = Process.Start(new ProcessStartInfo
                        {
                            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                            UseShellExecute = false
                        });
                    }
                    catch { explorerLaunchIssuedAt = 0; throw; }
                }
            }
            Thread.Sleep(100);
        }
        logger.Error("No se pudo verificar Explorer. Abra el Administrador de tareas con Ctrl+Shift+Esc.");
        return false;
    }

    public void Dispose() { state.Finish(); window?.Dispose(); }
}
