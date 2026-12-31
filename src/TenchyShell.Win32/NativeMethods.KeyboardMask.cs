using System.Runtime.InteropServices;

namespace TenchyShell.Win32;

internal static partial class NativeMethods
{
    internal static readonly IntPtr HotkeyMaskMarker = new(0x5453484B);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public HardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint MouseData, Flags, Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey, ScanCode;
        public uint Flags, Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint Message;
        public ushort ParameterLow, ParameterHigh;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int size);

    // PowerToys uses an unused virtual key release to mask the Win modifier.
    // No physical key is released or replayed.
    internal static bool TrySendHotkeyMask()
    {
        var input = new Input
        {
            Type = 1,
            Data = new InputUnion
            {
                Keyboard = new KeyboardInput { VirtualKey = 0xFF, Flags = 0x0002, ExtraInfo = HotkeyMaskMarker }
            }
        };
        return SendInput(1, [input], Marshal.SizeOf<Input>()) == 1;
    }
}
