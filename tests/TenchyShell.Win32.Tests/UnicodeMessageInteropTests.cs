using System.Reflection;
using System.Runtime.InteropServices;
using TenchyShell.Win32;
using Xunit;

namespace TenchyShell.Win32.Tests;

public sealed class UnicodeMessageInteropTests
{
    [Theory]
    [InlineData(nameof(NativeMethods.DefWindowProc), "DefWindowProcW")]
    [InlineData(nameof(NativeMethods.GetMessage), "GetMessageW")]
    [InlineData(nameof(NativeMethods.DispatchMessage), "DispatchMessageW")]
    public void WindowMessageInteropUsesExplicitUnicodeEntryPoints(string method, string entryPoint)
    {
        var import = typeof(NativeMethods).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!
            .GetCustomAttribute<DllImportAttribute>()!;

        Assert.Equal(entryPoint, import.EntryPoint);
        Assert.Equal(CharSet.Unicode, import.CharSet);
        Assert.True(import.ExactSpelling);
    }
}
