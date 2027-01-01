using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TenchyShell.Win32;

/// <summary>Ventana superior oculta para broadcasts de sesión y el atajo de recuperación.</summary>
public sealed class SupervisorWindow : IDisposable
{
    private readonly Thread thread;
    private readonly ManualResetEventSlim ready = new();
    private readonly NativeMethods.WindowProc procedure;
    private readonly HotkeyCombination? hotkey;
    private readonly Action<bool, bool, bool> session;
    private readonly Action recovery;
    private readonly Action<long>? invalidated;
    private readonly Action<int, bool>? activity;
    private readonly NativeMethods.WinEventProc eventProcedure;
    private IntPtr window;
    private Exception? failure;
    private readonly string className = "TenchyShell.Supervisor." + Guid.NewGuid().ToString("N");
    private const uint DisposeMessage = 0x8057;
    private readonly int disposeToken = Random.Shared.Next(1, int.MaxValue);

    public SupervisorWindow(HotkeyCombination? hotkey, Action<bool, bool, bool> session, Action recovery,
        Action<long>? invalidated = null, Action<int, bool>? activity = null)
    {
        this.hotkey = hotkey;
        this.session = session;
        this.recovery = recovery;
        this.invalidated = invalidated;
        this.activity = activity;
        eventProcedure = OnWindowEvent;
        procedure = Procedure;
        thread = new Thread(Run) { IsBackground = true, Name = "TenchyShell session messages" };
        thread.Start();
        if (!ready.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("No se creó la ventana de sesión.");
        if (failure is not null)
        {
            thread.Join(); // La limpieza nativa termina antes de informar el fallo.
            if (failure is RecoveryHotkeyRegistrationException recoveryFailure) throw recoveryFailure;
            throw new InvalidOperationException("No se pudo iniciar la ventana de sesión.", failure);
        }
    }

    private void Run()
    {
        var module = NativeMethods.GetModuleHandle(null);
        ushort atom = 0;
        var eventHook = IntPtr.Zero;
        var desktopHook = IntPtr.Zero;
        var registeredSession = false;
        try
        {
            var definition = new NativeMethods.WindowClass
            {
                Size = (uint)Marshal.SizeOf<NativeMethods.WindowClass>(),
                WindowProcedure = procedure, Instance = module, ClassName = className
            };
            atom = NativeMethods.RegisterClassEx(ref definition);
            if (atom == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            window = NativeMethods.CreateWindowEx(0, className, "TenchyShell session", 0,
                0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
            if (window == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (hotkey is { } key && !NativeMethods.RegisterHotKey(window, 1, key.Modifiers, key.VirtualKey))
                throw new RecoveryHotkeyRegistrationException(Marshal.GetLastWin32Error());
            if (invalidated is not null)
            {
                eventHook = NativeMethods.SetWinEventHook(0x8001, 0x8002, IntPtr.Zero, eventProcedure,
                    0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT);
                if (eventHook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "No se pudo observar la visibilidad.");
            }
            if (activity is not null)
            {
                registeredSession = WTSRegisterSessionNotification(window, 0);
                if (!registeredSession) throw new Win32Exception(Marshal.GetLastWin32Error(), "No se pudo observar la sesión.");
                desktopHook = NativeMethods.SetWinEventHook(0x0020, 0x0020, IntPtr.Zero, eventProcedure,
                    0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT);
                if (desktopHook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "No se pudo observar el escritorio.");
            }
            ready.Set();
            while (true)
            {
                var result = NativeMethods.GetMessage(out var message, IntPtr.Zero, 0, 0);
                if (result == 0) break;
                if (result == -1) throw new Win32Exception(Marshal.GetLastWin32Error());
                NativeMethods.TranslateMessage(ref message);
                NativeMethods.DispatchMessage(ref message);
            }
        }
        catch (Exception ex) { failure = ex; ready.Set(); }
        finally
        {
            if (registeredSession) WTSUnRegisterSessionNotification(window);
            if (desktopHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(desktopHook);
            if (eventHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(eventHook);
            if (window != IntPtr.Zero)
            {
                if (hotkey.HasValue) NativeMethods.UnregisterHotKey(window, 1);
                NativeMethods.DestroyWindow(window);
                window = IntPtr.Zero;
            }
            if (atom != 0) NativeMethods.UnregisterClass(className, module);
        }
    }

    private void OnWindowEvent(IntPtr hook, uint type, IntPtr hwnd, int objectId, int childId, uint thread, uint time)
    {
        if (type == 0x0020) { activity?.Invoke(0, false); return; }
        if (hwnd != IntPtr.Zero && objectId == NativeMethods.OBJID_WINDOW && childId == 0)
            invalidated?.Invoke(hwnd.ToInt64());
    }

    private IntPtr Procedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == 0x0218)
        {
            if (wParam.ToInt64() == 4) activity?.Invoke(1, true);
            else if (wParam.ToInt64() is 7 or 18) activity?.Invoke(1, false);
        }
        if (message == 0x02B1)
        {
            if (wParam.ToInt64() is 2 or 7) activity?.Invoke(2, true);
            else if (wParam.ToInt64() is 1 or 8) activity?.Invoke(2, false);
        }
        // WM_QUERYENDSESSION y WM_ENDSESSION deben responder sin esperar al proceso remoto.
        if (message == 0x0011 || message == 0x0016)
        {
            try { session(message == 0x0011, message == 0x0016 && wParam != IntPtr.Zero,
                (lParam.ToInt64() & 0x80000000L) != 0); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceError(ex.ToString()); }
            return new IntPtr(1);
        }
        if (message == NativeMethods.WM_HOTKEY)
        {
            try { recovery(); } catch (Exception ex) { System.Diagnostics.Trace.TraceError(ex.ToString()); }
            return IntPtr.Zero;
        }
        if (message == NativeMethods.WM_CLOSE)
            return IntPtr.Zero;
        if (message == DisposeMessage && wParam.ToInt64() == disposeToken)
        {
            NativeMethods.PostQuitMessage(0);
            return IntPtr.Zero;
        }
        return NativeMethods.DefWindowProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (window != IntPtr.Zero) NativeMethods.PostMessage(window, DisposeMessage, new IntPtr(disposeToken), IntPtr.Zero);
        if (Thread.CurrentThread != thread) thread.Join(TimeSpan.FromSeconds(2));
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(IntPtr window, uint flags);
    [DllImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr window);
}

public sealed class RecoveryHotkeyRegistrationException(int errorCode)
    : Win32Exception(errorCode, "No se pudo registrar el atajo obligatorio de recuperación.");
