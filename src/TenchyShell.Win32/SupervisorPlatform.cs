using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using TenchyShell.Core.Session;

namespace TenchyShell.Win32;

/// <summary>Etapas públicas y acotadas del cambio de visibilidad.</summary>
public enum VisibilityStage
{
    Unknown, Completed, InvalidIdentity, HungWindow, RequestRejected, IdentityLost,
    ConfirmationTimeout, SessionSuspended, NotOwned, ChannelFailure,
    SupervisorUnavailable, ObservationMismatch, WindowThreadUnavailable,
    SessionLookupFailed, ProcessAccessFailed, ProcessIdentityFailed, ClassUnavailable
}

public enum VisibilityOrigin { Local, Host, Supervisor }

public readonly record struct VisibilityResult(VisibilityStage Stage, int? Win32Error = null,
    VisibilityOrigin Origin = VisibilityOrigin.Local)
{
    public bool Success => Stage == VisibilityStage.Completed;
}

/// <summary>Observación y cambios acotados de visibilidad para el supervisor.</summary>
public static class SupervisorPlatform
{
    public static void ShowWarning(string message) => MessageBox(IntPtr.Zero, message, "TenchyShell", 0x30);
    public static bool IsInJob()
    {
        using var process = Process.GetCurrentProcess();
        if (!IsProcessInJob(process.SafeHandle, IntPtr.Zero, out var inJob))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return inJob;
    }

    /// <summary>Solicita separación del job antes de permitir mutaciones de sesión.</summary>
    public static Process StartDetached(ProcessStartInfo start)
    {
        if (!IsInJob()) return Process.Start(start) ?? throw new IOException("No se inició el supervisor.");
        var environment = string.Join("\0", start.Environment.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => pair.Key + "=" + pair.Value)) + "\0\0";
        var block = Marshal.StringToHGlobalUni(environment);
        try
        {
            var command = new StringBuilder("\"" + start.FileName + "\" " +
                string.Join(" ", start.ArgumentList.Select(argument => "\"" + argument + "\"")));
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
            const uint flags = 0x01000000 | 0x08000000 | 0x00000200 | 0x00000400;
            if (!CreateProcess(start.FileName, command, IntPtr.Zero, IntPtr.Zero, false, flags,
                    block, null, ref startup, out var process))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "El job impide separar el supervisor.");
            try
            {
                if (!IsProcessInJob(process.Process, IntPtr.Zero, out var inJob) || inJob)
                    throw new InvalidOperationException("El supervisor permanece dentro de un job.");
                var child = Process.GetProcessById((int)process.ProcessId);
                if (!GetProcessTimesRaw(process.Process, out var original, out _, out _, out _) ||
                    !NativeMethods.GetProcessTimes(child.SafeHandle, out var reopened, out _, out _, out _) ||
                    original != reopened)
                {
                    child.Dispose();
                    throw new InvalidOperationException("Cambió la identidad del supervisor iniciado.");
                }
                return child;
            }
            finally { CloseHandle(process.Thread); CloseHandle(process.Process); }
        }
        finally { Marshal.FreeHGlobal(block); }
    }

    public static bool SameUserAndIntegrity(Process other)
    {
        using var current = Process.GetCurrentProcess();
        if (!OpenProcessToken(current.SafeHandle, 0x0008, out var currentToken)) return false;
        using (currentToken)
        {
            if (!OpenProcessToken(other.SafeHandle, 0x0008, out var otherToken)) return false;
            using (otherToken)
            {
                using var currentIdentity = new WindowsIdentity(currentToken.DangerousGetHandle());
                using var otherIdentity = new WindowsIdentity(otherToken.DangerousGetHandle());
                return currentIdentity.User is { } user && otherIdentity.User is { } otherUser && user.Equals(otherUser) &&
                    Integrity(currentToken) is { } level && level == Integrity(otherToken);
            }
        }
    }

    private static string? Integrity(SafeAccessTokenHandle token)
    {
        GetTokenInformation(token, 25, IntPtr.Zero, 0, out var size);
        if (size <= 0) return null;
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetTokenInformation(token, 25, memory, size, out _)) return null;
            var sid = Marshal.ReadIntPtr(memory);
            return sid == IntPtr.Zero ? null : new SecurityIdentifier(sid).Value;
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    public static string? CurrentDesktop()
    {
        var station = GetProcessWindowStation();
        var desktop = GetThreadDesktop(NativeMethods.GetCurrentThreadId());
        var stationName = ObjectName(station);
        var desktopName = ObjectName(desktop);
        return stationName is null || desktopName is null ? null : stationName + "\\" + desktopName;
    }

    private static string? ObjectName(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return null;
        GetUserObjectInformation(handle, 2, IntPtr.Zero, 0, out var size);
        if (size <= 0 || size > 65536) return null;
        var memory = Marshal.AllocHGlobal(size);
        try { return GetUserObjectInformation(handle, 2, memory, size, out _) ? Marshal.PtrToStringUni(memory) : null; }
        finally { Marshal.FreeHGlobal(memory); }
    }

    public static WindowOwnership? Identify(long value) => Identify(value, out _);

    public static WindowOwnership? Identify(long value, out VisibilityResult failure)
    {
        failure = new(VisibilityStage.InvalidIdentity);
        var window = new IntPtr(value);
        if (!NativeMethods.IsWindow(window)) { failure = new(VisibilityStage.IdentityLost); return null; }
        var thread = NativeMethods.GetWindowThreadProcessId(window, out var pid);
        if (thread == 0 || pid == 0) { failure = new(VisibilityStage.WindowThreadUnavailable); return null; }
        if (pid == Environment.ProcessId) { failure = new(VisibilityStage.IdentityLost); return null; }
        if (!NativeMethods.ProcessIdToSessionId(pid, out var session))
        {
            var error = Marshal.GetLastPInvokeError();
            failure = new(VisibilityStage.SessionLookupFailed, error == 0 ? null : error);
            return null;
        }
        using var process = NativeMethods.OpenProcess(0x1000, false, pid);
        var openError = Marshal.GetLastPInvokeError();
        if (process.IsInvalid)
        {
            failure = new(VisibilityStage.ProcessAccessFailed, openError == 0 ? null : openError);
            return null;
        }
        if (!NativeMethods.GetProcessTimes(process, out var creation, out _, out _, out _))
        {
            var error = Marshal.GetLastPInvokeError();
            failure = new(VisibilityStage.ProcessIdentityFailed, error == 0 ? null : error);
            return null;
        }
        var name = NativeMethods.GetWindowClassName(window);
        if (string.IsNullOrEmpty(name)) { failure = new(VisibilityStage.ClassUnavailable); return null; }
        return new(value, pid, thread, creation, checked((int)session), name);
    }

    public static bool? Visible(WindowOwnership identity) => Visible(identity, out _);

    public static bool? Visible(WindowOwnership identity, out VisibilityResult failure)
    {
        var identified = Identify(identity.Handle, out failure);
        if (identified != identity)
        {
            if (identified is not null) failure = new(VisibilityStage.IdentityLost);
            return null;
        }
        return NativeMethods.IsWindowVisible(new IntPtr(identity.Handle));
    }

    public static VisibilityResult SetVisible(WindowOwnership identity, bool visible)
    {
        var window = new IntPtr(identity.Handle);
        var identified = Identify(identity.Handle, out var failure);
        if (identified != identity) return identified is null ? failure : new(VisibilityStage.IdentityLost);
        if (NativeMethods.IsHungAppWindow(window)) return new(VisibilityStage.HungWindow);
        // ShowWindowAsync no documenta un código de error obligatorio. Limpiar el
        // valor previo evita atribuir un error antiguo a esta solicitud.
        Marshal.SetLastPInvokeError(0);
        if (!NativeMethods.ShowWindowAsync(window, visible ? NativeMethods.SW_SHOWNA : NativeMethods.SW_HIDE))
        {
            var error = Marshal.GetLastPInvokeError();
            return new(VisibilityStage.RequestRejected, error == 0 ? null : error);
        }
        var deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        do
        {
            var observed = Visible(identity, out var observationFailure);
            if (observed is null) return observationFailure;
            if (observed == visible) return new(VisibilityStage.Completed);
            Thread.Sleep(20);
        } while (Stopwatch.GetTimestamp() < deadline);
        // La solicitud puede seguir en la cola de la ventana. No se atribuye sin confirmación.
        return new(VisibilityStage.ConfirmationTimeout);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(SafeProcessHandle process, IntPtr job, out bool result);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
    [DllImport("kernel32.dll", EntryPoint = "GetProcessTimes", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimesRaw(IntPtr process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, IntPtr information, int length, out int returned);
    [DllImport("user32.dll")]
    private static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, IntPtr information, int length, out int needed);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, ReservedSize;
        public IntPtr ReservedPointer, StandardInput, StandardOutput, StandardError;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public uint ProcessId, ThreadId;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string? directory,
        ref StartupInfo startup, out ProcessInformation process);
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
}

public static class SupervisorPipePeer
{
    public static bool IsServer(System.IO.Pipes.NamedPipeClientStream pipe, int expectedPid) =>
        GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) && pid == expectedPid &&
        NamedPipeSessionSecurity.IsServerInCurrentSession(pipe);

    public static bool IsClient(System.IO.Pipes.NamedPipeServerStream pipe, int expectedPid) =>
        GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) && pid == expectedPid &&
        NamedPipeSessionSecurity.IsClientInCurrentSession(pipe);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
}
