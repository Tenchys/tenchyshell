using System.ComponentModel;
using System.Runtime.InteropServices;
using TenchyShell.Core.Logging;
using TenchyShell.Core.Windows;
using CoreWorkspaceWindowSnapshot = TenchyShell.Core.Windows.WorkspaceWindowSnapshot;

namespace TenchyShell.Win32;

/// <summary>
/// Oculta los HWND administrados cuando Windows termina de minimizarlos y los
/// vuelve a mostrar al restaurarse. Usa eventos Win32, no polling.
/// </summary>
public sealed class MinimizedWindowVisibilityService : IMinimizedWindowVisibilityService
{
    private readonly MessageLoopHost messageLoop;
    private readonly IWorkspaceWindowSource workspaceSource;
    private readonly IWorkspaceWindowService windowService;
    private readonly ILogger logger;
    private readonly bool restoreOnDispose;
    private readonly NativeMethods.WinEventProc eventProcedure;
    private readonly Dictionary<IntPtr, CoreWorkspaceWindowSnapshot> managedHiddenWindows = new();
    private readonly object hiddenWindowsGate = new();
    private IntPtr eventHook;
    private bool isDisposed;
    private int synchronizationPending;

    public MinimizedWindowVisibilityService(
        MessageLoopHost messageLoop,
        IWorkspaceWindowSource workspaceSource,
        IWorkspaceWindowService windowService,
        ILogger logger,
        bool restoreOnDispose = true)
    {
        this.messageLoop = messageLoop;
        this.workspaceSource = workspaceSource;
        this.windowService = windowService;
        this.logger = logger;
        this.restoreOnDispose = restoreOnDispose;
        eventProcedure = OnWinEvent;
        workspaceSource.TransitionCompleted += OnTransitionCompleted;
    }

    public bool IsManagedHidden(IntPtr windowHandle)
    {
        lock (hiddenWindowsGate)
        {
            if (!managedHiddenWindows.TryGetValue(windowHandle, out var snapshot)) return false;
            if (windowService.RevalidateWindowIdentity(snapshot)) return true;
            managedHiddenWindows.Remove(windowHandle);
            return false;
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        if (eventHook != IntPtr.Zero) return;

        eventHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_MINIMIZESTART,
            NativeMethods.EVENT_SYSTEM_MINIMIZEEND,
            IntPtr.Zero,
            eventProcedure,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT);
        if (eventHook == IntPtr.Zero)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "No se pudo registrar el seguimiento de minimización de ventanas.");
        }

        Synchronize();
    }

    public void Synchronize()
    {
        if (isDisposed) return;
        if (workspaceSource.IsTransitionPending)
        {
            Interlocked.Exchange(ref synchronizationPending, 1);
            return;
        }

        _ = workspaceSource.RunFocusOperationAsync(() =>
        {
            SynchronizeCore();
            return WorkspaceFocusResult.Success();
        });
    }

    private void SynchronizeCore()
    {
        if (isDisposed) return;

        var operation = workspaceSource.CaptureCurrentWorkspaceSnapshot("minimized_sync");
        IntPtr[] hiddenHandles;
        lock (hiddenWindowsGate) hiddenHandles = managedHiddenWindows.Keys.ToArray();
        foreach (var windowHandle in hiddenHandles)
        {
            IsManagedHidden(windowHandle);
        }

        foreach (var snapshot in operation.CurrentWindows)
        {
            SynchronizeWindow(snapshot, operation);
        }
    }

    public void Forget(IntPtr windowHandle)
    {
        lock (hiddenWindowsGate) managedHiddenWindows.Remove(windowHandle);
    }

    public bool RestoreHiddenForShutdown()
    {
        CoreWorkspaceWindowSnapshot[] snapshots;
        lock (hiddenWindowsGate) snapshots = managedHiddenWindows.Values.ToArray();
        foreach (var snapshot in snapshots)
        {
            if (!windowService.RevalidateWindowIdentity(snapshot) ||
                !windowService.IsVisibilityOwned(snapshot) ||
                windowService.TrySetVisible(snapshot, visible: true))
            {
                lock (hiddenWindowsGate) managedHiddenWindows.Remove(snapshot.Handle);
            }
        }
        lock (hiddenWindowsGate) return managedHiddenWindows.Count == 0;
    }

    public void Dispose()
    {
        if (isDisposed) return;
        workspaceSource.TransitionCompleted -= OnTransitionCompleted;

        if (eventHook != IntPtr.Zero)
        {
            if (!NativeMethods.UnhookWinEvent(eventHook))
            {
                logger.Error($"No se pudo liberar el seguimiento de minimización. Código Win32: {Marshal.GetLastWin32Error()}.");
            }

            eventHook = IntPtr.Zero;
        }

        if (restoreOnDispose) RestoreHiddenForShutdown();
        lock (hiddenWindowsGate)
        {
            if (managedHiddenWindows.Count > 0)
                logger.Error("Quedan ventanas minimizadas pendientes de restauración al cerrar.");
        }
        isDisposed = true;
        GC.SuppressFinalize(this);
    }

    private void OnWinEvent(
        IntPtr hook,
        uint eventType,
        IntPtr windowHandle,
        int objectId,
        int childId,
        uint eventThread,
        uint eventTime)
    {
        if (isDisposed || objectId != NativeMethods.OBJID_WINDOW || childId != 0 || windowHandle == IntPtr.Zero)
        {
            return;
        }

        // WinEvent callbacks deben ser cortos; la consulta y el ShowWindow se
        // ejecutan en el hilo del message loop para serializarlos con workspaces.
        messageLoop.Post(() => SynchronizeWindow(windowHandle));
    }

    private void SynchronizeWindow(IntPtr windowHandle)
    {
        if (isDisposed) return;
        if (workspaceSource.IsTransitionPending)
        {
            Interlocked.Exchange(ref synchronizationPending, 1);
            return;
        }
        _ = workspaceSource.RunFocusOperationAsync(() =>
        {
            var operation = workspaceSource.CaptureCurrentWorkspaceSnapshot("minimized_event");
            var snapshot = operation.CurrentWindows.FirstOrDefault(item => item.Handle == windowHandle);
            if (snapshot.Handle != IntPtr.Zero) SynchronizeWindow(snapshot, operation);
            return WorkspaceFocusResult.Success();
        });
    }

    private void OnTransitionCompleted(object? sender, EventArgs args)
    {
        if (Interlocked.Exchange(ref synchronizationPending, 0) == 0 || isDisposed) return;
        if (!messageLoop.TryPost(Synchronize))
            logger.Error("No se pudo reanudar la sincronización de ventanas minimizadas.");
    }

    private void SynchronizeWindow(CoreWorkspaceWindowSnapshot snapshot, WorkspaceOperationSnapshot operation)
    {
        if (isDisposed) return;

        if (!snapshot.Exists)
        {
            lock (hiddenWindowsGate) managedHiddenWindows.Remove(snapshot.Handle);
            return;
        }

        CoreWorkspaceWindowSnapshot hidden;
        bool wasManagedHidden;
        lock (hiddenWindowsGate) wasManagedHidden = managedHiddenWindows.TryGetValue(snapshot.Handle, out hidden);
        if (wasManagedHidden && !hidden.HasSameIdentity(snapshot))
        {
            lock (hiddenWindowsGate) managedHiddenWindows.Remove(snapshot.Handle);
            wasManagedHidden = false;
        }
        if (wasManagedHidden && (snapshot.IsVisible || !windowService.IsVisibilityOwned(hidden)))
        {
            lock (hiddenWindowsGate) managedHiddenWindows.Remove(snapshot.Handle);
            return;
        }

        if (snapshot.IsMinimized)
        {
            if (!wasManagedHidden && snapshot.IsVisible && snapshot.IsOperable)
            {
                if (windowService.TrySetVisible(snapshot, visible: false))
                {
                    lock (hiddenWindowsGate) managedHiddenWindows[snapshot.Handle] = snapshot;
                }
                else
                {
                    operation.Capture?.RecordRevalidationFailure();
                }
            }

            return;
        }

        if (wasManagedHidden)
        {
            if (windowService.TrySetVisible(hidden, visible: true))
            {
                lock (hiddenWindowsGate) managedHiddenWindows.Remove(snapshot.Handle);
            }
            else
            {
                operation.Capture?.RecordRevalidationFailure();
            }
        }
    }
}
