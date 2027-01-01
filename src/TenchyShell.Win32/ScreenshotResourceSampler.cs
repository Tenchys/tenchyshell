using System.Diagnostics;
using System.Runtime.InteropServices;
using TenchyShell.Core.Diagnostics;

namespace TenchyShell.Win32;

internal static class ScreenshotResourceSampler
{
    internal static ScreenshotResourceSnapshot Sample()
    {
        long? privateBytes = null, workingSet = null, heap = null, committed = null, fragmented = null;
        int? gen2 = null;
        uint? gdi = null, user = null;
        try
        {
            using var process = Process.GetCurrentProcess();
            privateBytes = process.PrivateMemorySize64;
            workingSet = process.WorkingSet64;
        }
        catch (Exception) { /* Conservar las otras fuentes disponibles. */ }
        try
        {
            var info = GC.GetGCMemoryInfo();
            heap = info.HeapSizeBytes;
            committed = info.TotalCommittedBytes;
            fragmented = info.FragmentedBytes;
            gen2 = GC.CollectionCount(2);
        }
        catch (Exception) { }
        try { gdi = ReadGuiResources(0); } catch (Exception) { }
        try { user = ReadGuiResources(1); } catch (Exception) { }
        return new(privateBytes, workingSet, heap, committed, fragmented, gen2, gdi, user);
    }

    private static uint? ReadGuiResources(uint flags)
    {
        var count = NativeMethods.GetGuiResources(NativeMethods.GetCurrentProcess(), flags);
        return count == 0 && Marshal.GetLastPInvokeError() != 0 ? null : count;
    }
}
