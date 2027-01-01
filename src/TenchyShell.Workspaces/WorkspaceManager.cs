using TenchyShell.Core.Diagnostics;
using TenchyShell.Core.Logging;
using TenchyShell.Core.Windows;

namespace TenchyShell.Workspaces;

public sealed class WorkspaceManager : IWorkspaceWindowSource
{
    public const int FirstWorkspace = 1;
    public const int LastWorkspace = 9;

    private readonly IWorkspaceWindowService windowService;
    private readonly ILogger? logger;
    private readonly LiveBenchmarkRecorder? benchmarkRecorder;
    private readonly Dictionary<int, HashSet<IntPtr>> windowsByWorkspace =
        Enumerable.Range(FirstWorkspace, LastWorkspace)
            .ToDictionary(workspace => workspace, _ => new HashSet<IntPtr>());
    private readonly Dictionary<IntPtr, int> workspaceByWindow = new();
    private readonly Dictionary<IntPtr, WorkspaceWindowSnapshot> trackedWindows = new();
    private readonly Dictionary<IntPtr, WorkspaceWindowSnapshot> hiddenByWorkspace = new();
    private int currentWorkspace = FirstWorkspace;
    private readonly object transitionGate = new();
    private Task<WorkspaceOperationResult>? activeTransition;
    private WorkspaceOperationSnapshot? lastSnapshot;
    private WorkspaceOperationSnapshot? transitionSnapshot;
    private bool shutdownRequested;

    public WorkspaceManager(IWorkspaceWindowService windowService, ILogger? logger = null, LiveBenchmarkRecorder? benchmarkRecorder = null)
    {
        this.windowService = windowService;
        this.logger = logger;
        this.benchmarkRecorder = benchmarkRecorder?.IsEnabled == true ? benchmarkRecorder : null;
    }

    public int CurrentWorkspace
    {
        get
        {
            lock (transitionGate)
                return IsExternalTransitionReader() ? GetTransitionSnapshot().CurrentWorkspace : currentWorkspace;
        }
    }

    public bool IsTransitionPending
    {
        get { lock (transitionGate) return activeTransition is not null; }
    }

    public event EventHandler? StateChanged;

    public event EventHandler? TransitionCompleted;

    public IReadOnlyList<IntPtr> GetCurrentWorkspaceWindows()
    {
        lock (transitionGate)
            return IsExternalTransitionReader() ? GetTransitionSnapshot().CurrentWindows.Select(window => window.Handle).ToArray() :
                windowsByWorkspace[currentWorkspace].ToArray();
    }

    public IReadOnlyDictionary<int, IReadOnlyList<IntPtr>> GetAllWorkspaceWindows()
    {
        lock (transitionGate)
            return IsExternalTransitionReader() ? GetTransitionSnapshot().WindowsByWorkspace.ToDictionary(pair => pair.Key,
                pair => (IReadOnlyList<IntPtr>)pair.Value.Select(window => window.Handle).ToArray()) :
                windowsByWorkspace.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<IntPtr>)pair.Value.ToArray());
    }

    public WorkspaceOperationSnapshot CaptureCurrentWorkspaceSnapshot(string operation = "workspace")
    {
        TaskCompletionSource<WorkspaceOperationResult> completion;
        lock (transitionGate)
        {
            if (IsExternalTransitionReader() || shutdownRequested) return GetTransitionSnapshot();
            transitionSnapshot = lastSnapshot ?? BuildCommittedSnapshot();
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            activeTransition = completion.Task;
        }
        try { return CaptureCurrentWorkspaceSnapshotCore(operation); }
        finally
        {
            lock (transitionGate)
            {
                activeTransition = null;
                transitionSnapshot = null;
            }
            completion.TrySetResult(WorkspaceOperationResult.Success());
        }
    }

    private WorkspaceOperationSnapshot CaptureCurrentWorkspaceSnapshotCore(string operation, HashSet<IntPtr>? replacedHandles = null)
    {
        var capture = windowService.CaptureSnapshot(operation);
        var capturedByHandle = capture.Windows.ToDictionary(window => window.Handle);

        foreach (var windowHandle in workspaceByWindow.Keys.ToArray())
        {
            if (!windowService.WindowExists(windowHandle))
            {
                capture.RecordDiscardedHandle();
                RemoveWindow(windowHandle);
                capturedByHandle.Remove(windowHandle);
                continue;
            }

            if (!capturedByHandle.TryGetValue(windowHandle, out var observed))
            {
                observed = new WorkspaceWindowSnapshot(windowHandle, windowService.GetWindowMetadata(windowHandle));
                capture.RecordMetadataQuery();
            }

            if (!observed.Exists || !trackedWindows[windowHandle].HasSameIdentity(observed))
            {
                capture.RecordDiscardedHandle();
                if (observed.Exists && capturedByHandle.ContainsKey(windowHandle)) replacedHandles?.Add(windowHandle);
                RemoveWindow(windowHandle);
                continue;
            }

            trackedWindows[windowHandle] = observed;
            capturedByHandle[windowHandle] = observed;
        }

        foreach (var window in capture.Windows)
        {
            if (capturedByHandle.ContainsKey(window.Handle) && window.Exists &&
                !workspaceByWindow.ContainsKey(window.Handle))
            {
                windowsByWorkspace[currentWorkspace].Add(window.Handle);
                workspaceByWindow[window.Handle] = currentWorkspace;
                trackedWindows[window.Handle] = window;
            }
        }

        var windowsByWorkspaceSnapshot = new Dictionary<int, IReadOnlyList<WorkspaceWindowSnapshot>>();
        foreach (var pair in windowsByWorkspace)
        {
            var snapshots = new List<WorkspaceWindowSnapshot>();
            foreach (var handle in pair.Value)
            {
                if (capturedByHandle.TryGetValue(handle, out var snapshot))
                {
                    snapshots.Add(snapshot);
                }
            }

            windowsByWorkspaceSnapshot[pair.Key] = snapshots;
        }

        var operationSnapshot = new WorkspaceOperationSnapshot(
            operation,
            currentWorkspace,
            windowsByWorkspaceSnapshot,
            capture);
        lastSnapshot = operationSnapshot;
        RecordOperationTelemetry(operationSnapshot);
        return operationSnapshot;
    }

    public void Refresh()
    {
        CaptureCurrentWorkspaceSnapshot("workspace_refresh");
    }

    /// <summary>Ejecuta una transición en un único worker y rechaza operaciones simultáneas.</summary>
    public Task<WorkspaceOperationResult> SwitchToAsync(int workspace) =>
        StartTransition(() => SwitchToCore(workspace), publishWorkspace: true);

    public Task<WorkspaceOperationResult> MoveForegroundToAsync(int workspace)
    {
        var handle = windowService.GetForegroundWindow();
        var expected = new WorkspaceWindowSnapshot(handle, windowService.GetWindowMetadata(handle));
        return StartTransition(() => MoveForegroundToCore(workspace, expected), publishWorkspace: true);
    }

    public async Task<WindowOperationResult> RunWindowOperationAsync(Func<WindowOperationResult> operation)
    {
        WindowOperationResult? nativeResult = null;
        var result = await StartTransition(() =>
        {
            nativeResult = operation();
            return nativeResult.Succeeded
                ? WorkspaceOperationResult.Success()
                : WorkspaceOperationResult.Failure(nativeResult.Error ?? "Falló la operación de ventana.");
        }).ConfigureAwait(false);
        return nativeResult ?? WindowOperationResult.Failure(result.Error ?? "Falló la operación de ventana.");
    }

    public async Task<WorkspaceFocusResult> RunFocusOperationAsync(Func<WorkspaceFocusResult> operation)
    {
        WorkspaceFocusResult? focus = null;
        await StartTransition(() =>
        {
            focus = operation();
            return focus.Value.Succeeded ? WorkspaceOperationResult.Success() :
                WorkspaceOperationResult.Failure("Windows no permitió enfocar la ventana.");
        }).ConfigureAwait(false);
        return focus ?? WorkspaceFocusResult.Failed(WorkspaceFocusFailure.WindowsRejected);
    }

    public async Task<WorkspaceOperationResult> RestoreForShutdownAsync(Func<bool>? restoreAdditional = null)
    {
        Task<WorkspaceOperationResult>? pending;
        lock (transitionGate)
        {
            if (shutdownRequested)
                return WorkspaceOperationResult.Failure("Ya hay un cierre de workspaces pendiente.");
            shutdownRequested = true;
            pending = activeTransition;
        }
        WorkspaceOperationResult result;
        try
        {
            if (pending is not null) await pending.ConfigureAwait(false);
            result = await StartTransition(() =>
            {
                RestoreHiddenWindowsCore();
                var additionalRestored = restoreAdditional?.Invoke() ?? true;
                return hiddenByWorkspace.Count == 0 && additionalRestored
                    ? WorkspaceOperationResult.Success()
                    : WorkspaceOperationResult.Failure("Hay ventanas que no se pudieron restaurar al cerrar.");
            }, allowShutdown: true).ConfigureAwait(false);
        }
        catch
        {
            lock (transitionGate) shutdownRequested = false;
            throw;
        }
        if (!result.Succeeded)
        {
            // La operación nativa ya terminó. Las ventanas aún ocultas conservan su identidad.
            lock (transitionGate) shutdownRequested = false;
        }
        return result;
    }

    public void CancelPreparedShutdown()
    {
        lock (transitionGate)
        {
            if (activeTransition is not null)
                throw new InvalidOperationException("La restauración de ventanas todavía está en curso.");
            shutdownRequested = false;
        }
    }

    private Task<WorkspaceOperationResult> StartTransition(Func<WorkspaceOperationResult> operation, bool allowShutdown = false,
        bool publishWorkspace = false, bool runInline = false)
    {
        TaskCompletionSource<WorkspaceOperationResult> completion;
        lock (transitionGate)
        {
            if (shutdownRequested && !allowShutdown)
                return Task.FromResult(WorkspaceOperationResult.Failure("El shell está preparando su cierre."));
            if (activeTransition is not null)
                return Task.FromResult(WorkspaceOperationResult.Failure("Hay una transición de workspace pendiente.", WorkspaceOperationFailure.OperationInProgress));

            transitionSnapshot = lastSnapshot ?? new WorkspaceOperationSnapshot("pending", currentWorkspace,
                new Dictionary<int, IReadOnlyList<WorkspaceWindowSnapshot>>());
            completion = new TaskCompletionSource<WorkspaceOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            activeTransition = completion.Task;
        }
        void Execute()
        {
            WorkspaceOperationResult result;
            try { result = operation(); }
            catch (Exception exception) { result = WorkspaceOperationResult.Failure($"Falló la transición de workspace: {exception.Message}"); }
            lock (transitionGate)
            {
                // Publicar la asignación confirmada sin volver a consultar ventanas ajenas.
                lastSnapshot = BuildCommittedSnapshot();
                activeTransition = null;
                transitionSnapshot = null;
            }
            completion.TrySetResult(result);
            try { TransitionCompleted?.Invoke(this, EventArgs.Empty); }
            catch (Exception exception) { logger?.Error("No se pudo publicar el fin de la transición de ventanas.", exception); }
            if (publishWorkspace)
            {
                try { StateChanged?.Invoke(this, EventArgs.Empty); }
                catch (Exception exception) { logger?.Error("No se pudo publicar el estado de workspaces.", exception); }
            }
        }
        if (runInline) Execute();
        else _ = Task.Run(Execute);
        return completion.Task;
    }

    private bool IsExternalTransitionReader() => IsTransitionPending;

    private WorkspaceOperationSnapshot BuildCommittedSnapshot() =>
        new("workspace_committed", currentWorkspace, windowsByWorkspace.ToDictionary(pair => pair.Key,
            pair => (IReadOnlyList<WorkspaceWindowSnapshot>)pair.Value
                .Where(trackedWindows.ContainsKey).Select(handle => trackedWindows[handle]).ToArray()));

    private WorkspaceOperationSnapshot GetTransitionSnapshot()
    {
        lock (transitionGate)
            return transitionSnapshot ?? lastSnapshot ?? new WorkspaceOperationSnapshot("pending", currentWorkspace,
                new Dictionary<int, IReadOnlyList<WorkspaceWindowSnapshot>>());
    }

    public WorkspaceOperationResult SwitchTo(int workspace) =>
        StartTransition(() => SwitchToCore(workspace), publishWorkspace: true, runInline: true).GetAwaiter().GetResult();

    private WorkspaceOperationResult SwitchToCore(int workspace)
    {
        if (!IsValidWorkspace(workspace))
        {
            return WorkspaceOperationResult.Failure($"El workspace {workspace} no es válido. Usa un valor entre 1 y 9.", WorkspaceOperationFailure.InvalidWorkspace);
        }

        var replacedHandles = new HashSet<IntPtr>();
        var operation = CaptureCurrentWorkspaceSnapshotCore("workspace_switch", replacedHandles);

        if (workspace == currentWorkspace)
        {
            // Una compensación anterior pudo dejar ventanas del workspace actual ocultas.
            foreach (var snapshot in hiddenByWorkspace.Values.ToArray())
            {
                if (workspaceByWindow.GetValueOrDefault(snapshot.Handle) != currentWorkspace) continue;
                if (!TryShowOwned(snapshot))
                    return WorkspaceOperationResult.Failure($"No se pudo recuperar la ventana {snapshot.Handle} del workspace actual.");
            }
            return WorkspaceOperationResult.Success();
        }

        var hiddenInTransition = new List<WorkspaceWindowSnapshot>();
        var shownInTransition = new List<WorkspaceWindowSnapshot>();
        var focusCandidates = new List<WorkspaceWindowSnapshot>();
        try
        {
            foreach (var snapshot in operation.WindowsByWorkspace.GetValueOrDefault(currentWorkspace, Array.Empty<WorkspaceWindowSnapshot>()))
            {
                // Un HWND reutilizado pertenece a una ventana nueva de la sesión visible.
                if (replacedHandles.Contains(snapshot.Handle)) continue;
                if (snapshot.IsVisible && snapshot.IsOperable && TryRevalidate(operation, snapshot))
                {
                    if (!TryHide(snapshot))
                    {
                        if (hiddenByWorkspace.ContainsKey(snapshot.Handle)) hiddenInTransition.Add(snapshot);
                        RollbackTransition(shownInTransition, hiddenInTransition);
                        return WorkspaceOperationResult.Failure($"No se pudo ocultar la ventana {snapshot.Handle} para cambiar de workspace.");
                    }
                    hiddenInTransition.Add(snapshot);
                }
            }

            var targetWindows = operation.WindowsByWorkspace.GetValueOrDefault(workspace, Array.Empty<WorkspaceWindowSnapshot>());
            foreach (var snapshot in targetWindows)
            {
                var wasHiddenByWorkspace = hiddenByWorkspace.TryGetValue(snapshot.Handle, out var owned);
                var shouldBeVisible = (snapshot.IsVisible && snapshot.IsOperable) || wasHiddenByWorkspace;
                if (!TryShowOwned(snapshot))
                {
                    // Una solicitud puede haber mostrado la ventana antes de fallar.
                    if (wasHiddenByWorkspace && owned.HasSameIdentity(snapshot)) TryHide(owned);
                    RollbackTransition(shownInTransition, hiddenInTransition);
                    return WorkspaceOperationResult.Failure($"No se pudo mostrar la ventana {snapshot.Handle} para cambiar de workspace.");
                }
                if (shouldBeVisible)
                {
                    focusCandidates.Add(snapshot);
                    // Conservar los metadatos anteriores al ocultamiento, incluida la operabilidad.
                    if (wasHiddenByWorkspace && owned.HasSameIdentity(snapshot)) shownInTransition.Add(owned);
                }
            }
        }
        catch
        {
            RollbackTransition(shownInTransition, hiddenInTransition);
            throw;
        }

        // Las ventanas con HWND reutilizado siguen visibles en el workspace de destino.
        foreach (var handle in replacedHandles)
        {
            windowsByWorkspace[currentWorkspace].Remove(handle);
            windowsByWorkspace[workspace].Add(handle);
            workspaceByWindow[handle] = workspace;
        }

        currentWorkspace = workspace;
        try
        {
            var foreground = focusCandidates.FirstOrDefault(snapshot => TryRevalidate(operation, snapshot));
            if (foreground.Handle != IntPtr.Zero) windowService.Focus(foreground.Handle);
        }
        catch (Exception exception)
        {
            logger?.Error("No se pudo enfocar una ventana tras cambiar de workspace.", exception);
        }

        try { RecordOperationTelemetry(operation); }
        catch (Exception exception) { logger?.Error("No se pudo registrar el cambio de workspace.", exception); }

        return WorkspaceOperationResult.Success();
    }

    private void RollbackTransition(List<WorkspaceWindowSnapshot> shown, List<WorkspaceWindowSnapshot> hidden)
    {
        foreach (var snapshot in shown.AsEnumerable().Reverse())
        {
            if (!TryHide(snapshot))
            {
                // Conservar la identidad para que la restauración o el siguiente cambio
                // puedan resolver el estado aunque Windows rechazara la compensación.
                hiddenByWorkspace[snapshot.Handle] = snapshot;
                logger?.Error("No se pudo volver a ocultar una ventana tras fallar el cambio de workspace.");
            }
        }
        foreach (var snapshot in hidden.AsEnumerable().Reverse())
        {
            if (!TryShowOwned(snapshot))
                logger?.Error("No se pudo restaurar una ventana tras fallar el cambio de workspace.");
        }
    }

    public WorkspaceOperationResult MoveForegroundTo(int workspace)
    {
        var handle = windowService.GetForegroundWindow();
        var expected = new WorkspaceWindowSnapshot(handle, windowService.GetWindowMetadata(handle));
        return StartTransition(() => MoveForegroundToCore(workspace, expected), publishWorkspace: true, runInline: true).GetAwaiter().GetResult();
    }

    private WorkspaceOperationResult MoveForegroundToCore(int workspace, WorkspaceWindowSnapshot expected)
    {
        if (!IsValidWorkspace(workspace))
        {
            return WorkspaceOperationResult.Failure($"El workspace {workspace} no es válido. Usa un valor entre 1 y 9.", WorkspaceOperationFailure.InvalidWorkspace);
        }

        var foregroundWindow = expected.Handle;
        if (foregroundWindow == IntPtr.Zero)
        {
            return WorkspaceOperationResult.Failure("No hay una ventana activa para mover.", WorkspaceOperationFailure.NoForegroundWindow);
        }

        var operation = CaptureCurrentWorkspaceSnapshotCore("workspace_move");
        var snapshot = FindSnapshot(operation, foregroundWindow);
        if (snapshot is null || !snapshot.Value.HasSameIdentity(expected) ||
            windowService.GetForegroundWindow() != foregroundWindow || !snapshot.Value.IsOperable || !snapshot.Value.IsVisible ||
            !workspaceByWindow.TryGetValue(foregroundWindow, out var previousWorkspace) ||
            !TryRevalidate(operation, snapshot.Value))
        {
            return WorkspaceOperationResult.Failure("La ventana activa no pertenece a los workspaces o dejó de ser válida.");
        }

        if (workspace != currentWorkspace)
        {
            if (!TryHide(snapshot.Value))
            {
                // El ocultamiento pudo ocurrir antes de una excepción. La identidad queda
                // registrada hasta que la restauración se confirme.
                if (hiddenByWorkspace.ContainsKey(snapshot.Value.Handle) && !TryShowOwned(snapshot.Value))
                    logger?.Error("No se pudo recuperar una ventana tras fallar el movimiento.");
                return WorkspaceOperationResult.Failure("No se pudo ocultar la ventana activa para moverla.");
            }
        }
        else if (!TryShowOwned(snapshot.Value))
        {
            return WorkspaceOperationResult.Failure("No se pudo mostrar la ventana activa para moverla.");
        }

        windowsByWorkspace[previousWorkspace].Remove(foregroundWindow);
        windowsByWorkspace[workspace].Add(foregroundWindow);
        workspaceByWindow[foregroundWindow] = workspace;

        if (workspace == currentWorkspace && TryRevalidate(operation, snapshot.Value))
            windowService.Focus(foregroundWindow);

        RecordOperationTelemetry(operation);

        return WorkspaceOperationResult.Success();
    }

    private void RemoveWindow(IntPtr windowHandle)
    {
        if (!workspaceByWindow.Remove(windowHandle, out var workspace))
        {
            return;
        }

        windowsByWorkspace[workspace].Remove(windowHandle);
        trackedWindows.Remove(windowHandle);
        hiddenByWorkspace.Remove(windowHandle);
    }

    /// <summary>Devuelve las ventanas ocultadas por el gestor a su estado visible.</summary>
    public void RestoreHiddenWindows()
    {
        var result = StartTransition(() =>
        {
            RestoreHiddenWindowsCore();
            return WorkspaceOperationResult.Success();
        }, runInline: true).GetAwaiter().GetResult();
        if (!result.Succeeded) logger?.Error($"No se pudo restaurar las ventanas de workspace: {result.Error}");
    }

    private void RestoreHiddenWindowsCore()
    {
        foreach (var snapshot in hiddenByWorkspace.Values.ToArray())
        {
            if (!windowService.RevalidateWindowIdentity(snapshot))
            {
                hiddenByWorkspace.Remove(snapshot.Handle);
                continue;
            }
            if (!TryShowOwned(snapshot))
                logger?.Error("No se pudo solicitar la restauración de una ventana al cerrar TenchyShell.");
        }
    }

    private bool TryHide(WorkspaceWindowSnapshot snapshot)
    {
        if (!TrySetVisibility(snapshot, visible: false))
        {
            // El cambio pudo ocurrir antes del fallo. Si no se confirma que sigue visible,
            // conservar la identidad para compensar o restaurar al cerrar.
            if (ReconcileVisibility(snapshot) != true && !hiddenByWorkspace.ContainsKey(snapshot.Handle))
                hiddenByWorkspace[snapshot.Handle] = snapshot;
            return false;
        }
        hiddenByWorkspace[snapshot.Handle] = snapshot;
        SetTrackedVisibility(snapshot, false);
        return true;
    }

    private bool TryShowOwned(WorkspaceWindowSnapshot snapshot)
    {
        if (!hiddenByWorkspace.TryGetValue(snapshot.Handle, out var hidden)) return true;
        if (!hidden.HasSameIdentity(snapshot))
        {
            hiddenByWorkspace.Remove(snapshot.Handle);
            return true;
        }
        var observed = ReconcileVisibility(hidden);
        if (observed == true || !windowService.IsVisibilityOwned(hidden))
        {
            // Una ventana ya visible o sin evidencia propia queda fuera de la reversión.
            hiddenByWorkspace.Remove(snapshot.Handle);
            return true;
        }
        if (!TrySetVisibility(hidden, visible: true))
        {
            // La solicitud pudo mostrar la ventana antes de fallar. Mantener el registro
            // hasta confirmar la restauración o volver a ocultarla durante la compensación.
            ReconcileVisibility(hidden);
            return false;
        }
        hiddenByWorkspace.Remove(snapshot.Handle);
        SetTrackedVisibility(hidden, true);
        return true;
    }

    private bool TrySetVisibility(WorkspaceWindowSnapshot snapshot, bool visible)
    {
        try { return windowService.TrySetVisible(snapshot, visible); }
        catch (Exception)
        {
            logger?.Error("Falló el cambio de visibilidad de la ventana.");
            return false;
        }
    }

    private bool? ReconcileVisibility(WorkspaceWindowSnapshot snapshot)
    {
        try
        {
            var observed = new WorkspaceWindowSnapshot(snapshot.Handle, windowService.GetWindowMetadata(snapshot.Handle));
            if (!observed.Exists || !snapshot.HasSameIdentity(observed)) return null;
            SetTrackedVisibility(snapshot, observed.IsVisible);
            return observed.IsVisible;
        }
        catch (Exception)
        {
            logger?.Error("No se pudo comprobar la visibilidad de la ventana.");
            return null;
        }
    }

    private void SetTrackedVisibility(WorkspaceWindowSnapshot snapshot, bool visible)
    {
        if (trackedWindows.TryGetValue(snapshot.Handle, out var tracked) && tracked.HasSameIdentity(snapshot))
            trackedWindows[snapshot.Handle] = tracked with
            {
                Metadata = tracked.Metadata with { IsVisible = visible, IsOperable = visible && snapshot.IsOperable }
            };
    }

    private static bool IsValidWorkspace(int workspace) => workspace is >= FirstWorkspace and <= LastWorkspace;

    private static WorkspaceWindowSnapshot? FindSnapshot(WorkspaceOperationSnapshot operation, IntPtr handle)
    {
        foreach (var snapshot in operation.WindowsByWorkspace.Values.SelectMany(windows => windows))
        {
            if (snapshot.Handle == handle) return snapshot;
        }
        return null;
    }

    private bool TryRevalidate(WorkspaceOperationSnapshot operation, WorkspaceWindowSnapshot snapshot)
    {
        var valid = windowService.RevalidateWindowIdentity(snapshot);
        if (!valid) operation.Capture?.RecordRevalidationFailure();
        return valid;
    }

    private void RecordOperationTelemetry(WorkspaceOperationSnapshot operation)
    {
        var capture = operation.Capture;
        if (capture is null) return;
        logger?.Info($"Operación de ventanas ({operation.Operation}): EnumWindows={capture.EnumWindowsCalls}, metadata={capture.MetadataQueries}, descartados={capture.DiscardedHandles}, revalidaciones fallidas={capture.RevalidationFailures}, duración={capture.DurationMilliseconds:F2} ms.");
        benchmarkRecorder?.Record("workspace_window_operation", new
        {
            operation = operation.Operation,
            enumWindows = capture.EnumWindowsCalls,
            metadataQueries = capture.MetadataQueries,
            durationMs = capture.DurationMilliseconds,
            discardedHandles = capture.DiscardedHandles,
            revalidationFailures = capture.RevalidationFailures
        });
    }
}
