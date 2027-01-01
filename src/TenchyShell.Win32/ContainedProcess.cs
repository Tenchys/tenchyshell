using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TenchyShell.Win32;

/// <summary>A process started suspended and assigned to a private job before it can create children.</summary>
public sealed class ContainedProcess : IDisposable
{
    private readonly SafeFileHandle job;
    public Process Process { get; }
    public StreamReader StandardOutput { get; }
    public StreamReader StandardError { get; }

    private ContainedProcess(SafeFileHandle job, Process process, StreamReader output, StreamReader error)
    {
        this.job = job;
        Process = process;
        StandardOutput = output;
        StandardError = error;
    }

    public static ContainedProcess Start(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (startInfo.UseShellExecute || !startInfo.RedirectStandardOutput || !startInfo.RedirectStandardError ||
            startInfo.RedirectStandardInput || !string.IsNullOrEmpty(startInfo.Arguments))
            throw new ArgumentException("Unsupported process options.", nameof(startInfo));

        using var job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid) throw new Win32Exception();
        var limits = new ExtendedLimitInformation();
        limits.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        var size = Marshal.SizeOf<ExtendedLimitInformation>();
        var limitsPtr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(limits, limitsPtr, false);
            if (!SetInformationJobObject(job, 9, limitsPtr, (uint)size)) throw new Win32Exception();
        }
        finally { Marshal.FreeHGlobal(limitsPtr); }

        var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), InheritHandle = true };
        if (!CreatePipe(out var stdoutRead, out var stdoutWrite, ref attributes, 0)) throw new Win32Exception();
        using (stdoutRead)
        using (stdoutWrite)
        {
            if (!CreatePipe(out var stderrRead, out var stderrWrite, ref attributes, 0)) throw new Win32Exception();
            using (stderrRead)
            using (stderrWrite)
            using (var stdin = DuplicateStandardInput(ref attributes))
            {
                if (stdin.IsInvalid || !SetHandleInformation(stdoutRead, 1, 0) || !SetHandleInformation(stderrRead, 1, 0))
                    throw new Win32Exception();

                nuint attributeSize = 0;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attributeSize);
                var attributeList = Marshal.AllocHGlobal(checked((int)attributeSize));
                var handles = Marshal.AllocHGlobal(IntPtr.Size * 3);
                var environment = Marshal.StringToHGlobalUni(string.Join('\0', startInfo.Environment
                    .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(pair => $"{pair.Key}={pair.Value}")) + "\0\0");
                var initialized = false;
                try
                {
                    if (!InitializeProcThreadAttributeList(attributeList, 1, 0, ref attributeSize)) throw new Win32Exception();
                    initialized = true;
                    Marshal.WriteIntPtr(handles, 0, stdin.DangerousGetHandle());
                    Marshal.WriteIntPtr(handles, IntPtr.Size, stdoutWrite.DangerousGetHandle());
                    Marshal.WriteIntPtr(handles, IntPtr.Size * 2, stderrWrite.DangerousGetHandle());
                    if (!UpdateProcThreadAttribute(attributeList, 0, (IntPtr)0x20002, handles,
                            (nuint)(IntPtr.Size * 3), IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();

                    var startup = new StartupInfoEx();
                    startup.StartupInfo.Size = Marshal.SizeOf<StartupInfoEx>();
                    startup.StartupInfo.Flags = 0x100;
                    startup.StartupInfo.StdInput = stdin.DangerousGetHandle();
                    startup.StartupInfo.StdOutput = stdoutWrite.DangerousGetHandle();
                    startup.StartupInfo.StdError = stderrWrite.DangerousGetHandle();
                    startup.AttributeList = attributeList;
                    var commandLine = new StringBuilder(Quote(startInfo.FileName));
                    foreach (var argument in startInfo.ArgumentList) commandLine.Append(' ').Append(Quote(argument));
                    var flags = 0x4u | 0x80000u | 0x400u | (startInfo.CreateNoWindow ? 0x08000000u : 0u);
                    if (!CreateProcess(null, commandLine, IntPtr.Zero, IntPtr.Zero, true, flags, environment,
                            string.IsNullOrEmpty(startInfo.WorkingDirectory) ? null : startInfo.WorkingDirectory,
                            ref startup, out var info)) throw new Win32Exception();

                    using var processHandle = new SafeFileHandle(info.Process, true);
                    using var threadHandle = new SafeFileHandle(info.Thread, true);
                    Process? process = null;
                    StreamReader? output = null;
                    StreamReader? error = null;
                    try
                    {
                        if (!AssignProcessToJobObject(job, processHandle))
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "No se pudo asignar el proceso al Job Object.");
                        process = Process.GetProcessById(info.ProcessId);
                        // Retain the process handle while the child is still suspended so
                        // its exit code remains available even when it exits immediately.
                        _ = process.SafeHandle;
                        // Transfer ownership of the read handles to the streams.
                        output = new StreamReader(new FileStream(DuplicateOwnedHandle(stdoutRead), FileAccess.Read, 4096, false), Console.OutputEncoding);
                        error = new StreamReader(new FileStream(DuplicateOwnedHandle(stderrRead), FileAccess.Read, 4096, false), Console.OutputEncoding);
                        if (ResumeThread(threadHandle) == uint.MaxValue) throw new Win32Exception();
                        var ownedJob = DuplicateOwnedHandle(job);
                        return new ContainedProcess(ownedJob, process, output, error);
                    }
                    catch
                    {
                        TerminateProcess(processHandle, 1);
                        output?.Dispose();
                        error?.Dispose();
                        process?.Dispose();
                        throw;
                    }
                }
                finally
                {
                    if (initialized) DeleteProcThreadAttributeList(attributeList);
                    Marshal.FreeHGlobal(environment);
                    Marshal.FreeHGlobal(attributeList);
                    Marshal.FreeHGlobal(handles);
                }
            }
        }
    }

    public void Terminate() { if (!job.IsClosed && !TerminateJobObject(job, 1)) throw new Win32Exception(); }

    public void Dispose()
    {
        job.Dispose();
        StandardOutput.Dispose();
        StandardError.Dispose();
        Process.Dispose();
    }

    private static SafeFileHandle DuplicateOwnedHandle(SafeFileHandle original)
    {
        if (!DuplicateHandle(GetCurrentProcess(), original, GetCurrentProcess(), out var duplicate, 0, false, 2))
            throw new Win32Exception();
        return duplicate;
    }

    private static SafeFileHandle DuplicateStandardInput(ref SecurityAttributes attributes)
    {
        var standardInput = GetStdHandle(-10);
        if (standardInput == IntPtr.Zero || standardInput == new IntPtr(-1))
            return CreateFile("NUL", 0x80000000, 3, ref attributes, 3, 0, IntPtr.Zero);
        if (!DuplicateRawHandle(GetCurrentProcess(), standardInput, GetCurrentProcess(), out var duplicate, 0, true, 2))
            throw new Win32Exception();
        return duplicate;
    }

    internal static string Quote(string value)
    {
        if (value.Length > 0 && !value.Any(character => character is ' ' or '\t' or '"')) return value;
        var result = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in value)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') result.Append('\\', slashes * 2 + 1);
            else result.Append('\\', slashes);
            result.Append(c);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes { public int Length; public IntPtr SecurityDescriptor; [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct StartupInfo { public int Size; public string? Reserved, Desktop, Title; public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags; public short ShowWindow, Reserved2; public IntPtr ReservedPtr, StdInput, StdOutput, StdError; }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfoEx { public StartupInfo StartupInfo; public IntPtr AttributeList; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public IntPtr Process, Thread; public int ProcessId, ThreadId; }
    [StructLayout(LayoutKind.Sequential)] private struct BasicLimitInformation { public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public nuint MinimumWorkingSetSize, MaximumWorkingSetSize; public uint ActiveProcessLimit; public nuint Affinity; public uint PriorityClass, SchedulingClass; }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }
    [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimitInformation { public BasicLimitInformation BasicLimitInformation; public IoCounters IoInfo; public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateJobObject(IntPtr security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, IntPtr info, uint length);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(SafeFileHandle process, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SecurityAttributes security, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string name, uint access, uint share, ref SecurityAttributes security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, nuint size, IntPtr previous, IntPtr returnSize);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcess(string? application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string? currentDirectory, ref StartupInfoEx startup, out ProcessInformation information);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GetStdHandle(int standardHandle);
    [DllImport("kernel32.dll", EntryPoint = "DuplicateHandle", SetLastError = true)] private static extern bool DuplicateRawHandle(IntPtr sourceProcess, IntPtr source, IntPtr targetProcess, out SafeFileHandle target, uint access, bool inherit, uint options);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DuplicateHandle(IntPtr sourceProcess, SafeFileHandle source, IntPtr targetProcess, out SafeFileHandle target, uint access, bool inherit, uint options);
}
