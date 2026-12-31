using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TenchyShell.Win32;

public sealed class MessageLoopHost : IDisposable
{
    private readonly NativeMethods.WindowProc windowProcedure;
    private readonly string windowClassName = $"TenchyShell.MessageWindow.{Guid.NewGuid():N}";
    private readonly IntPtr moduleHandle;
    private readonly Dictionary<int, HotkeyCombination> hotkeys = new();
    private readonly HashSet<int> requiredHotkeys = new();
    private readonly HashSet<int> registeredHotkeys = new();
    private readonly HashSet<int> overridableHotkeys = new();
    private readonly HashSet<int> layoutZoneHotkeys = new();
    private readonly Dictionary<HotkeyCombination, int> interceptedHotkeys = new();
    private ConflictingHotkeyHook? conflictingHotkeyHook;
    private readonly PostedActionQueue postedActions = new();
    private readonly Action? onPostRejected;
    private IntPtr windowHandle;
    private IntPtr modelessDialog;
    private ushort windowClassAtom;
    private int messageLoopManagedThreadId;
    private bool isRunning;
    private bool isDisposed;
    private bool acceptsConfiguration;
    public MessageLoopHost(Action? onPostRejected = null)
    {
        this.onPostRejected = onPostRejected;
        windowProcedure = WindowProcedure;
        moduleHandle = NativeMethods.GetModuleHandle(null);
    }

    public event Action<Exception>? FatalError;

    public event Action<int>? HotkeyPressed;

    public event Action<int>? HotkeyRegistered;

    public event Action<int, int>? HotkeyRegistrationFailed;

    public event Action<int>? HotkeyIntercepted;

    public event Action<int, int>? HotkeyInterceptionFailed;

    /// <summary>Indica si el código se está ejecutando en el hilo que posee la cola Win32.</summary>
    public bool IsOnMessageLoopThread => isRunning && messageLoopManagedThreadId == Environment.CurrentManagedThreadId;

    public IntPtr WindowHandle => windowHandle;

    /// <summary>Trabajo pendiente observado sin sondeo; útil para telemetría opt-in.</summary>
    public int PendingActionCount => postedActions.Count;

    /// <summary>Máxima profundidad observada desde la creación del host.</summary>
    public int MaximumPendingActionCount => postedActions.MaximumCount;

    /// <summary>Encola trabajo en el hilo que posee la cola Win32.</summary>
    public void Post(Action action)
    {
        if (!TryPost(action))
        {
            if (onPostRejected is not null) onPostRejected();
            else System.Diagnostics.Trace.TraceWarning("El message loop rechazó una acción.");
        }
    }

    /// <summary>Intenta encolar trabajo y permite al llamador registrar un fallo observable.</summary>
    public bool TryPost(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        return !isDisposed && postedActions.TryEnqueue(action, SignalPostedAction);
    }

    /// <summary>Combina acciones de una superficie y difiere su entrada si la cola está llena.</summary>
    internal bool TryPostCoalesced(object key, Action action) =>
        !isDisposed && postedActions.TryEnqueueCoalesced(key, action, SignalPostedAction);

    public void ConfigureHotkey(int id, HotkeyCombination combination, bool required = false,
        bool allowConflictOverride = false, bool isLayoutZone = false)
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);

        if (isRunning && !acceptsConfiguration)
        {
            throw new InvalidOperationException("No se pueden configurar hotkeys mientras el message loop está ejecutándose.");
        }

        if (id <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(id), "El identificador del hotkey debe ser positivo.");
        }

        if (hotkeys.ContainsKey(id) || hotkeys.Values.Any(existing => existing == combination))
        {
            throw new InvalidOperationException("No se puede registrar la misma combinación para dos acciones.");
        }

        hotkeys[id] = combination;
        if (isLayoutZone) layoutZoneHotkeys.Add(id);
        if (allowConflictOverride && !required) overridableHotkeys.Add(id);
        if (required)
        {
            requiredHotkeys.Add(id);
        }
    }

    public int Run(
        Action? onInitialized = null,
        Action? onHotkeysReady = null,
        bool deferOptionalHotkeys = false)
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);

        if (isRunning)
        {
            throw new InvalidOperationException("El message loop ya está ejecutándose.");
        }

        CreateMessageWindow();
        isRunning = true;
        messageLoopManagedThreadId = Environment.CurrentManagedThreadId;
        acceptsConfiguration = true;

        try
        {
            onInitialized?.Invoke();
            acceptsConfiguration = false;
            RegisterAndNotifyHotkeys(RegisterConfiguredHotkeys, onHotkeysReady, TryPost, deferOptionalHotkeys);

            while (true)
            {
                var result = NativeMethods.GetMessage(out var message, IntPtr.Zero, 0, 0);

                if (result == -1)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "GetMessage falló.");
                }

                if (result == 0)
                {
                    return 0;
                }

                if (modelessDialog != IntPtr.Zero &&
                    (message.WindowHandle == modelessDialog || NativeMethods.IsChild(modelessDialog, message.WindowHandle)) &&
                    NativeMethods.IsDialogMessage(modelessDialog, ref message))
                    continue;

                NativeMethods.TranslateMessage(ref message);
                NativeMethods.DispatchMessage(ref message);
            }
        }
        finally
        {
            acceptsConfiguration = false;
            isRunning = false;
            messageLoopManagedThreadId = 0;
            ReleaseNativeResources();
        }
    }

    // En el arranque diferido, el callback que inicia la transición debe
    // ejecutarse por la cola de mensajes tras el registro obligatorio.
    internal static void RegisterAndNotifyHotkeys(
        Action<bool> registerConfigured,
        Action? onHotkeysReady,
        Func<Action, bool> tryPost,
        bool deferOptionalHotkeys)
    {
        registerConfigured(true);
        if (!deferOptionalHotkeys)
        {
            registerConfigured(false);
            onHotkeysReady?.Invoke();
        }
        else if (onHotkeysReady is not null && !tryPost(onHotkeysReady))
        {
            throw new InvalidOperationException("No se pudo encolar la transición en el message loop.");
        }
    }

    /// <summary>Registra hotkeys opcionales después de una transición asíncrona de arranque.</summary>
    public void RegisterDeferredHotkeys()
    {
        if (!IsOnMessageLoopThread || acceptsConfiguration)
            throw new InvalidOperationException("Los hotkeys diferidos deben registrarse desde el message loop.");

        RegisterConfiguredHotkeys(requiredOnly: false);
    }

    public void Stop()
    {
        if (!TryStop()) System.Diagnostics.Trace.TraceWarning("No se pudo publicar WM_CLOSE en el message loop.");
    }

    internal void SetModelessDialog(IntPtr handle)
    {
        if (isRunning && !IsOnMessageLoopThread) throw new InvalidOperationException("El diálogo debe pertenecer al message loop.");
        modelessDialog = handle;
    }

    /// <summary>Informa si Windows aceptó la solicitud de cierre del loop.</summary>
    public bool TryStop() => windowHandle != IntPtr.Zero &&
        NativeMethods.PostMessage(windowHandle, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }

        Stop();

        if (!isRunning)
        {
            ReleaseNativeResources();
        }

        isDisposed = true;
        GC.SuppressFinalize(this);
    }

    private void CreateMessageWindow()
    {
        var windowClass = new NativeMethods.WindowClass
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.WindowClass>(),
            WindowProcedure = windowProcedure,
            Instance = moduleHandle,
            ClassName = windowClassName
        };

        windowClassAtom = NativeMethods.RegisterClassEx(ref windowClass);

        if (windowClassAtom == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "No se pudo registrar la clase de ventana del shell.");
        }

        windowHandle = NativeMethods.CreateWindowEx(
            0,
            windowClassName,
            "TenchyShell",
            0,
            0,
            0,
            0,
            0,
            NativeMethods.HWND_MESSAGE,
            IntPtr.Zero,
            moduleHandle,
            IntPtr.Zero);

        if (windowHandle == IntPtr.Zero)
        {
            ReleaseNativeResources();
            throw new Win32Exception(Marshal.GetLastWin32Error(), "No se pudo crear la ventana de mensajes del shell.");
        }

        postedActions.Open();
    }

    private void RegisterConfiguredHotkeys(bool requiredOnly)
    {
        var conflicts = new List<KeyValuePair<HotkeyCombination, int>>();
        foreach (var registration in hotkeys)
        {
            if (registeredHotkeys.Contains(registration.Key) || interceptedHotkeys.ContainsKey(registration.Value) ||
                requiredHotkeys.Contains(registration.Key) != requiredOnly)
            {
                continue;
            }

            if (!NativeMethods.RegisterHotKey(
                    windowHandle,
                    registration.Key,
                    registration.Value.Modifiers,
                    registration.Value.VirtualKey))
            {
                var error = Marshal.GetLastWin32Error();

                if (requiredOnly)
                {
                    ReleaseNativeResources();
                    throw new Win32Exception(error, $"No se pudo registrar el hotkey con identificador {registration.Key}.");
                }

                if (HotkeyInterceptionPolicy.CanFallback(overridableHotkeys.Contains(registration.Key),
                        requiredOnly, error, registration.Value, layoutZoneHotkeys.Contains(registration.Key)))
                    conflicts.Add(new(registration.Value, registration.Key));
                else
                    HotkeyRegistrationFailed?.Invoke(registration.Key, error);
                continue;
            }

            registeredHotkeys.Add(registration.Key);
            HotkeyRegistered?.Invoke(registration.Key);
        }

        if (conflicts.Count == 0) return;
        foreach (var conflict in conflicts) interceptedHotkeys.Add(conflict.Key, conflict.Value);
        conflictingHotkeyHook ??= new ConflictingHotkeyHook(interceptedHotkeys, layoutZoneHotkeys,
            id => TryPost(() => HotkeyPressed?.Invoke(id)));
        if (conflictingHotkeyHook.TryStart(out var hookError))
        {
            foreach (var conflict in conflicts) HotkeyIntercepted?.Invoke(conflict.Value);
        }
        else
        {
            foreach (var conflict in conflicts)
            {
                interceptedHotkeys.Remove(conflict.Key);
                HotkeyInterceptionFailed?.Invoke(conflict.Value, hookError);
            }
        }
    }

    private IntPtr WindowProcedure(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == NativeMethods.WM_APP_EXECUTE)
        {
            for (var count = 0; count < PostedActionQueue.MaximumActionsPerDispatch &&
                 postedActions.TryTake(out var action); count++)
            {
                try
                {
                    action();
                }
                catch (Exception exception)
                {
                    postedActions.Close();
                    if (FatalError is null) Stop();
                    else FatalError.Invoke(exception);
                    return IntPtr.Zero;
                }
            }

            if (!postedActions.FinishDispatch(SignalPostedAction))
            {
                var exception = new Win32Exception(Marshal.GetLastWin32Error(), "No se pudo continuar el despacho del message loop.");
                if (FatalError is null) Stop();
                else FatalError.Invoke(exception);
            }
            return IntPtr.Zero;
        }

        if (message == NativeMethods.WM_HOTKEY)
        {
            try
            {
                HotkeyPressed?.Invoke(wParam.ToInt32());
            }
            catch (Exception exception)
            {
                if (FatalError is null) Stop();
                else FatalError.Invoke(exception);
            }

            return IntPtr.Zero;
        }

        if (message == NativeMethods.WM_CLOSE)
        {
            NativeMethods.DestroyWindow(hWnd);
            return IntPtr.Zero;
        }

        if (message == NativeMethods.WM_DESTROY)
        {
            NativeMethods.PostQuitMessage(0);
            return IntPtr.Zero;
        }

        return NativeMethods.DefWindowProc(hWnd, message, wParam, lParam);
    }

    private void ReleaseNativeResources()
    {
        postedActions.Close();
        conflictingHotkeyHook?.Dispose();
        conflictingHotkeyHook = null;
        interceptedHotkeys.Clear();

        if (windowHandle != IntPtr.Zero)
        {
            foreach (var hotkeyId in registeredHotkeys)
            {
                NativeMethods.UnregisterHotKey(windowHandle, hotkeyId);
            }

            registeredHotkeys.Clear();
            NativeMethods.DestroyWindow(windowHandle);
            windowHandle = IntPtr.Zero;
        }

        if (windowClassAtom != 0)
        {
            NativeMethods.UnregisterClass(windowClassName, moduleHandle);
            windowClassAtom = 0;
        }
    }

    private bool SignalPostedAction() =>
        windowHandle != IntPtr.Zero &&
        NativeMethods.PostMessage(windowHandle, NativeMethods.WM_APP_EXECUTE, IntPtr.Zero, IntPtr.Zero);
}

internal sealed class PostedActionQueue
{
    internal const int MaximumPendingActions = 256;
    internal const int MaximumActionsPerDispatch = 8;
    private readonly object gate = new();
    internal const int MaximumDeferredActions = 8;
    private readonly Queue<(object? Key, Action Action)> actions = new();
    private readonly Queue<(object Key, Action Action)> deferred = new();
    private readonly HashSet<object> pendingKeys = new(ReferenceEqualityComparer.Instance);
    private bool open;
    private bool wakePending;
    private int maximumCount;

    public int Count { get { lock (gate) return actions.Count; } }
    public int MaximumCount => Volatile.Read(ref maximumCount);

    public void Open()
    {
        lock (gate) open = true;
    }

    public bool TryEnqueue(Action action, Func<bool> signal)
    {
        lock (gate)
        {
            if (!open || actions.Count >= MaximumPendingActions) return false;
            if (!wakePending)
            {
                if (!signal()) return false;
                wakePending = true;
            }
            actions.Enqueue((null, action));
            if (actions.Count > maximumCount) Volatile.Write(ref maximumCount, actions.Count);
            return true;
        }
    }

    public bool TryEnqueueCoalesced(object key, Action action, Func<bool> signal)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(action);
        lock (gate)
        {
            if (!open) return false;
            if (pendingKeys.Contains(key)) return true;
            if (actions.Count >= MaximumPendingActions)
            {
                if (deferred.Count >= MaximumDeferredActions) return false;
                deferred.Enqueue((key, action));
            }
            else
            {
                if (!wakePending)
                {
                    if (!signal()) return false;
                    wakePending = true;
                }
                actions.Enqueue((key, action));
                if (actions.Count > maximumCount) Volatile.Write(ref maximumCount, actions.Count);
            }
            pendingKeys.Add(key);
            return true;
        }
    }

    public bool TryTake(out Action action)
    {
        lock (gate)
        {
            if (!actions.TryDequeue(out var next))
            {
                action = null!;
                return false;
            }
            if (next.Key is not null) pendingKeys.Remove(next.Key);
            if (deferred.TryDequeue(out var waiting))
            {
                actions.Enqueue((waiting.Key, waiting.Action));
                if (actions.Count > maximumCount) Volatile.Write(ref maximumCount, actions.Count);
            }
            action = next.Action;
            return true;
        }
    }

    public bool FinishDispatch(Func<bool> signal)
    {
        lock (gate)
        {
            if (!open || actions.Count == 0)
            {
                wakePending = false;
                return true;
            }
            // Un solo despertador pendiente. Tras un turno acotado se pone al
            // final de la cola Win32 para permitir otras operaciones del shell.
            if (signal()) return true;
            open = false;
            wakePending = false;
            actions.Clear();
            deferred.Clear();
            pendingKeys.Clear();
            return false;
        }
    }

    public void Close()
    {
        lock (gate)
        {
            open = false;
            wakePending = false;
            actions.Clear();
            deferred.Clear();
            pendingKeys.Clear();
        }
    }
}
