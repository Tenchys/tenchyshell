namespace TenchyShell.Win32;

using TenchyShell.Core.Windows;

public interface IWindowNativeApi
{
    IntPtr GetForegroundWindow();

    IntPtr GetWindowFromPoint(int x, int y);

    bool IsWindow(IntPtr windowHandle);

    uint GetWindowProcessId(IntPtr windowHandle);

    bool PostCloseMessage(IntPtr windowHandle, out int errorCode);

    bool TryGetWindowRect(IntPtr windowHandle, out WindowRect windowRect);

    bool TryGetWorkArea(IntPtr windowHandle, out WindowRect workArea);

    bool TryGetMonitor(IntPtr windowHandle, out WindowMonitor monitor);

    bool TryGetMonitorAtPoint(int x, int y, out WindowMonitor monitor);

    bool SetWindowPosition(IntPtr windowHandle, WindowRect windowRect);

    bool ShowWindow(IntPtr windowHandle, uint command);

    bool IsWindowVisible(IntPtr windowHandle);

    bool IsWindowMaximized(IntPtr windowHandle);

    bool IsWindowMinimized(IntPtr windowHandle);

    bool IsWindowHung(IntPtr windowHandle);

    bool FocusWindow(IntPtr windowHandle);
}
