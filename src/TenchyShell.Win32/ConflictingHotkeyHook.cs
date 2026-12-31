using System.Runtime.InteropServices;

namespace TenchyShell.Win32;

/// <summary>Solo intercepta combinaciones cuyo registro global falló por conflicto.</summary>
internal sealed class ConflictingHotkeyHook : IDisposable
{
    private readonly NativeMethods.LowLevelHookProc procedure;
    private readonly HotkeyInterceptionSequence sequence;
    private readonly Func<int, bool> dispatch;
    private IntPtr handle;
    private bool disposed;

    public ConflictingHotkeyHook(IReadOnlyDictionary<HotkeyCombination, int> combinations,
        IReadOnlySet<int> layoutZoneHotkeys, Func<int, bool> dispatch)
    {
        sequence = new HotkeyInterceptionSequence(combinations, layoutZoneHotkeys);
        this.dispatch = dispatch;
        procedure = OnKeyboard;
    }

    public bool TryStart(out int error)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (handle != IntPtr.Zero) { error = 0; return true; }
        handle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, procedure, NativeMethods.GetModuleHandle(null), 0);
        error = handle == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
        return handle != IntPtr.Zero;
    }

    private IntPtr OnKeyboard(int code, IntPtr message, IntPtr pointer)
    {
        if (code >= 0 && !disposed)
        {
            try
            {
                var data = Marshal.PtrToStructure<NativeMethods.LowLevelKeyboardHookData>(pointer);
                // No procesar eventos inyectados, ni siquiera para modificar la secuencia.
                if ((data.Flags & 0x10) == 0 && data.ExtraInfo != NativeMethods.HotkeyMaskMarker)
                {
                    var kind = unchecked((uint)message.ToInt64());
                    bool down = kind is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
                    bool up = kind is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP;
                    if ((down || up) && sequence.ContainsKey(data.VirtualKeyCode))
                    {
                        uint modifiers = down ? ReadModifiers() : 0;
                        // El hook puede instalarse mientras una tecla ya está pulsada.
                        // En un down repetido Windows conserva el estado anterior.
                        bool alreadyDown = down && (NativeMethods.GetAsyncKeyState((int)data.VirtualKeyCode) & 0x8000) != 0;
                        var result = sequence.Process(data.VirtualKeyCode, modifiers, down, up, alreadyDown);
                        if (result.ActionId is int id)
                        {
                            bool posted;
                            try { posted = dispatch(id); }
                            catch { posted = false; }
                            if (!posted)
                            {
                                sequence.PassThroughUntilUp(data.VirtualKeyCode);
                                return NativeMethods.CallNextHookEx(IntPtr.Zero, code, message, pointer);
                            }
                            HotkeyWindowsMenuMask.TryMask(result, posted, down, false, modifiers,
                                NativeMethods.TrySendHotkeyMask);
                        }
                        if (result.Suppress) return new IntPtr(1);
                    }
                }
            }
            catch
            {
                // Un hook no debe impedir la entrada de Windows ante un error.
            }
        }
        return NativeMethods.CallNextHookEx(IntPtr.Zero, code, message, pointer);
    }

    private static uint ReadModifiers() => ReadModifiers(
        static key => (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0);

    internal static uint ReadModifiers(Func<int, bool> pressed)
    {
        uint modifiers = 0;
        if (pressed(NativeMethods.VK_MENU)) modifiers |= 1;
        if (pressed(NativeMethods.VK_CONTROL)) modifiers |= 2;
        if (pressed(NativeMethods.VK_SHIFT)) modifiers |= 4;
        if (pressed(0x5B) || pressed(0x5C)) modifiers |= 8;
        // AltGr suele aparecer como Ctrl+Alt derecho.
        if (pressed(NativeMethods.VK_RMENU) && (modifiers & 2) != 0) modifiers |= 0x100;
        return modifiers;
    }

    public void Dispose()
    {
        if (disposed) return;
        if (handle != IntPtr.Zero)
        {
            if (!NativeMethods.UnhookWindowsHookEx(handle))
                System.Diagnostics.Trace.TraceWarning($"No se pudo liberar el hook de hotkeys. Código Win32: {Marshal.GetLastWin32Error()}.");
            handle = IntPtr.Zero;
        }
        disposed = true;
    }
}

internal readonly record struct HotkeyInterceptionResult(int? ActionId, bool Suppress);

internal static class HotkeyWindowsMenuMask
{
    // El despacho ya se confirmó. Un fallo de SendInput no cambia el consumo.
    internal static void TryMask(HotkeyInterceptionResult result, bool posted, bool down,
        bool injected, uint modifiers, Func<bool> sendMask)
    {
        if (!posted || !down || injected || !result.Suppress || result.ActionId is null || (modifiers & 8) == 0)
            return;
        try { _ = sendMask(); }
        catch { /* No bloquear el hook si la máscara falla. */ }
    }
}

internal sealed class HotkeyInterceptionSequence
{
    private readonly IReadOnlyDictionary<HotkeyCombination, int> combinations;
    private readonly IReadOnlySet<int> layoutZoneHotkeys;
    private readonly HashSet<uint> candidateKeys;
    private readonly HashSet<uint> consumed = new();
    private readonly HashSet<uint> passedThrough = new();

    public HotkeyInterceptionSequence(IReadOnlyDictionary<HotkeyCombination, int> combinations,
        IReadOnlySet<int>? layoutZoneHotkeys = null)
    {
        this.combinations = combinations;
        this.layoutZoneHotkeys = layoutZoneHotkeys ?? new HashSet<int>();
        candidateKeys = combinations.Keys.Select(key => key.VirtualKey).ToHashSet();
    }

    public bool ContainsKey(uint key) => candidateKeys.Contains(key);

    public HotkeyInterceptionResult Process(uint key, uint modifiers, bool down, bool up, bool alreadyDown = false)
    {
        if (up)
        {
            passedThrough.Remove(key);
            return new(null, consumed.Remove(key));
        }
        if (!down) return default;
        if (consumed.Contains(key)) return new(null, true);
        if (passedThrough.Contains(key)) return default;
        if (alreadyDown ||
            !combinations.TryGetValue(new HotkeyCombination(modifiers | 0x4000u, key), out var id) ||
            !HotkeyInterceptionPolicy.IsAllowed(modifiers, key, layoutZoneHotkeys.Contains(id)))
        {
            passedThrough.Add(key);
            return default;
        }
        consumed.Add(key);
        return new(id, true);
    }

    // Si no se pudo despachar, el down se entrega a Windows. Las repeticiones
    // y el up deben seguir la misma ruta aunque cambien los modificadores.
    public void PassThroughUntilUp(uint key)
    {
        consumed.Remove(key);
        passedThrough.Add(key);
    }
}

internal static class HotkeyInterceptionPolicy
{
    public const int AlreadyRegistered = 1409;

    public static bool CanFallback(bool enabled, bool required, int error, HotkeyCombination combination,
        bool isLayoutZone = false) =>
        enabled && !required && error == AlreadyRegistered &&
        IsAllowed(combination.Modifiers & ~0x4000u, combination.VirtualKey, isLayoutZone);

    public static bool IsAllowed(uint modifiers, uint key, bool isLayoutZone = false)
    {
        // Solo las zonas pueden interceptar Ctrl+Win y los dígitos superiores 1 a 9.
        if (modifiers == 0xAu && key is >= 0x31 and <= 0x39) return isLayoutZone;
        if (modifiers == 0 || (modifiers & ~0xFu) != 0) return false;
        // Alt+Tab tiene su propio selector. Windows conserva los atajos de seguridad,
        // accesibilidad, entrada y recuperación del sistema.
        if (key is 0x09 or 0x1B or 0x2E or 0x5B or 0x5C or 0x10 or 0x11 or 0x12 or
            >= 0xA0 and <= 0xA5) return false;
        if ((modifiers & 8) != 0 && key is 0x4C or 0x55 or 0x50 or 0x58 or 0x20) return false;
        if ((modifiers & 8) != 0 && (modifiers & 2) != 0) return false;
        if (modifiers == 1 && key == 0x73) return false; // Alt+F4
        if ((modifiers & 3) == 3 && key is >= 0x70 and <= 0x87) return false;
        return true;
    }
}
