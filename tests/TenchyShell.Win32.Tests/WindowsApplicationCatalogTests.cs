using System.Reflection;
using System.Runtime.InteropServices;
using TenchyShell.Core.Applications;
using TenchyShell.Win32;
using Xunit;

namespace TenchyShell.Win32.Tests;

public sealed class WindowsApplicationCatalogTests
{
    [Theory]
    [InlineData("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", true)]
    [InlineData("Contoso.App_8wekyb3d8bbwe!Main", true)]
    [InlineData("Desktop_ID!App", false)]
    [InlineData("Ab_8wekyb3d8bbwe!App", false)]
    [InlineData("{01234567-89AB-CDEF-0123-456789ABCDEF}\\app.exe", false)]
    [InlineData("Microsoft.Windows.Explorer", false)]
    [InlineData("family!App", false)]
    [InlineData("family_123!", false)]
    [InlineData("family_123!App!Other", false)]
    [InlineData("family_123!../App", false)]
    public void RecognizesOnlyPackagedIds(string id, bool expected) =>
        Assert.Equal(expected, ApplicationUserModelId.IsPackaged(id));

    [Fact]
    public void ClassifiesPackagedAndVerifiedDesktopTargetsWithoutLaunchingAnything()
    {
        const string prefix = "shell:AppsFolder\\";
        const string id = "Contoso.App_8wekyb3d8bbwe!Main";
        const string shortcut = @"C:\Start Menu\Editor.lnk";
        const string executable = @"C:\Apps\Editor.exe";
        bool Exists(string file) => file == shortcut || file == executable;

        var packaged = WindowsApplicationCatalog.BuildShellApplication("Editor", prefix + id, id, null, Exists);
        var desktop = WindowsApplicationCatalog.BuildShellApplication("Editor", prefix + "Desktop.Id", "Desktop.Id", shortcut, Exists);
        var exe = WindowsApplicationCatalog.BuildShellApplication("Editor", executable, "Desktop.Id", null, Exists);
        var virtualItem = WindowsApplicationCatalog.BuildShellApplication("Editor", prefix + "{GUID}\\app.exe", "Desktop.Id", @"C:\Missing.exe", Exists);
        var pathId = WindowsApplicationCatalog.BuildShellApplication("Editor", prefix + id, null, null, Exists);
        var packagedWithLink = WindowsApplicationCatalog.BuildShellApplication("Editor", prefix + id, id, executable, Exists);
        const string url = @"C:\Start Menu\Editor.url";
        var internetShortcut = WindowsApplicationCatalog.BuildShellApplication("Editor", url, null, null, file => file == url);

        Assert.Equal(ApplicationActivationKind.ShellApplication, packaged!.ActivationKind);
        Assert.Equal(id, packaged.AppUserModelId);
        Assert.Equal(id, pathId!.AppUserModelId);
        Assert.Equal(ApplicationActivationKind.ShellApplication, packagedWithLink!.ActivationKind);
        Assert.Equal(url, internetShortcut!.Target);
        Assert.Equal(ApplicationActivationKind.Executable, desktop!.ActivationKind);
        Assert.Equal(shortcut, desktop.Target);
        Assert.Equal(executable, exe!.Target);
        Assert.Null(virtualItem);
        var catalog = new ApplicationSearchCatalog([packaged, desktop, exe, desktop]);
        Assert.Equal(3, catalog.GetAll().Count);
    }

    [Fact]
    public void ActivationChecksHResultAndProcessId()
    {
        const int invalidArgument = unchecked((int)0x80070057);
        var failed = ApplicationActivationPlatform.CheckActivationResult(invalidArgument, 42);
        Assert.False(failed.Succeeded);
        Assert.Equal(invalidArgument, failed.HResult);
        Assert.Equal(0u, failed.ProcessId);
        Assert.False(ApplicationActivationPlatform.CheckActivationResult(0, 0).Succeeded);
        var succeeded = ApplicationActivationPlatform.CheckActivationResult(0, 42);
        Assert.True(succeeded.Succeeded);
        Assert.Equal(42u, succeeded.ProcessId);
        Assert.Equal(unchecked((int)0x80004002), ApplicationActivationPlatform.CheckCreateResult(0, false));
        Assert.Equal(invalidArgument, ApplicationActivationPlatform.CheckCreateResult(invalidArgument, true));
        Assert.Equal(0, ApplicationActivationPlatform.CheckCreateResult(0, true));
        Assert.Equal(invalidArgument, ApplicationActivationPlatform.Win32ErrorToHResult(87));
        Assert.True(ApplicationActivationPlatform.Win32ErrorToHResult(0) < 0);
    }

    [Fact]
    public void ComMethodsPreserveHResult()
    {
        var manager = typeof(ApplicationActivationPlatform).GetNestedType("IApplicationActivationManager", BindingFlags.NonPublic)!;
        var methods = manager.GetMethods();
        Assert.Equal(3, methods.Length);
        Assert.All(methods, method => Assert.True((method.MethodImplementationFlags & MethodImplAttributes.PreserveSig) != 0));
    }
}
