using System.ComponentModel;
using System.Runtime.InteropServices;
using TenchyShell.Core.Logging;

namespace TenchyShell.Win32;

/// <summary>Captura Alt+Tab para el selector del workspace sin crear otro message loop.</summary>
public sealed class WindowSwitcherAltTabHook : IDisposable
{
    private readonly MessageLoopHost messageLoop;
    private readonly WindowSwitcherWindow switcher;
    private readonly ILogger logger;
    private readonly NativeMethods.LowLevelHookProc procedure;
    private readonly IntPtr moduleHandle;
    private IntPtr hookHandle;
    private readonly AltTabKeySequence sequence = new();
    private int dispatchGeneration;
    private bool disposed;

    public WindowSwitcherAltTabHook(MessageLoopHost messageLoop, WindowSwitcherWindow switcher, ILogger logger)
    {
        this.messageLoop = messageLoop;
        this.switcher = switcher;
        this.logger = logger;
        procedure = OnKeyboardHook;
        moduleHandle = NativeMethods.GetModuleHandle(null);
    }

    public void Start()
    {
        if (disposed || hookHandle != IntPtr.Zero) return;
        sequence.SetAltState(
            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LMENU) & 0x8000) != 0,
            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RMENU) & 0x8000) != 0);
        hookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, procedure, moduleHandle, 0);
        if (hookHandle == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "No se pudo registrar WH_KEYBOARD_LL para el selector de ventanas.");
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        if (hookHandle != IntPtr.Zero)
        {
            if (!NativeMethods.UnhookWindowsHookEx(hookHandle))
            {
                logger.Error($"No se pudo liberar el hook Alt+Tab. Código Win32: {Marshal.GetLastWin32Error()}.");
            }
            hookHandle = IntPtr.Zero;
        }
        disposed = true;
        GC.SuppressFinalize(this);
    }

    private IntPtr OnKeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code < 0 || disposed) return NativeMethods.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);

        try
        {
            var data = Marshal.PtrToStructure<NativeMethods.LowLevelKeyboardHookData>(lParam);
            var message = unchecked((uint)wParam.ToInt64());
            var down = message is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
            var up = message is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP;

            var key = data.VirtualKeyCode;
            var keyEvent = sequence.Process(
                key,
                down,
                up,
                (data.Flags & 0x20) != 0, // LLKHF_ALTDOWN
                (data.Flags & 0x01) != 0, // LLKHF_EXTENDED
                down && key == NativeMethods.VK_TAB &&
                    (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0);

            Action? action = keyEvent.Action switch
            {
                AltTabAction.Next => () => switcher.BeginAltTab(backwards: false),
                AltTabAction.Previous => () => switcher.BeginAltTab(backwards: true),
                AltTabAction.Cancel => switcher.CancelSelection,
                AltTabAction.Confirm => switcher.ConfirmSelection,
                _ => null
            };

            if (action is not null)
            {
                var generation = dispatchGeneration;
                if (!messageLoop.TryPost(() =>
                    {
                        if (!disposed && generation == dispatchGeneration) action();
                    }))
                {
                    InvalidateSelection();
                    logger.Error("No se pudo encolar una acción del selector Alt+Tab.");
                }
                if (keyEvent.Suppress) return new IntPtr(1);
            }
            else if (keyEvent.Suppress) return new IntPtr(1);
        }
        catch (Exception exception)
        {
            logger.Error("Error procesando el hook Alt+Tab del selector.", exception);
            InvalidateSelection();
        }

        return NativeMethods.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private void InvalidateSelection()
    {
        dispatchGeneration++;
        sequence.Cancel();
        // Si PostMessage falla, invalida acciones aún en la cola y cierra
        // el selector en el hilo que lo posee.
        if (messageLoop.IsOnMessageLoopThread && switcher.IsVisible)
            switcher.CancelSelection();
    }
}

internal enum AltTabAction { None, Next, Previous, Confirm, Cancel }

internal readonly record struct AltTabKeyEvent(AltTabAction Action, bool Suppress);

internal sealed class AltTabKeySequence
{
    private readonly HashSet<uint> suppressedKeys = new();
    private bool leftAlt;
    private bool rightAlt;
    private bool switching;

    public void SetAltState(bool leftPressed, bool rightPressed)
    {
        leftAlt = leftPressed;
        rightAlt = rightPressed;
    }

    public AltTabKeyEvent Process(uint key, bool down, bool up, bool altContext, bool extended, bool shift)
    {
        if (key is NativeMethods.VK_MENU or NativeMethods.VK_LMENU or NativeMethods.VK_RMENU)
        {
            var right = key == NativeMethods.VK_RMENU || (key == NativeMethods.VK_MENU && extended);
            if (down || up)
            {
                if (right) rightAlt = down;
                else leftAlt = down;
            }

            if (switching && up && !leftAlt && !rightAlt)
            {
                switching = false;
                // Alt-up siempre llega a Windows para liberar el modificador.
                return new(AltTabAction.Confirm, false);
            }
            return default;
        }

        if (up && suppressedKeys.Remove(key)) return new(AltTabAction.None, true);
        if (!down) return default;
        if (key == NativeMethods.VK_TAB && (altContext || leftAlt || rightAlt))
        {
            switching = true;
            suppressedKeys.Add(key);
            return new(shift ? AltTabAction.Previous : AltTabAction.Next, true);
        }

        if (switching && key is NativeMethods.VK_ESCAPE or NativeMethods.VK_RETURN)
        {
            switching = false;
            suppressedKeys.Add(key);
            return new(key == NativeMethods.VK_ESCAPE ? AltTabAction.Cancel : AltTabAction.Confirm, true);
        }

        // Las repeticiones de una tecla de cancelación/confirmación consumida
        // tampoco deben llegar a la ventana que acaba de recuperar el foco.
        return new(AltTabAction.None, suppressedKeys.Contains(key));
    }

    public void Cancel() => switching = false;
}
