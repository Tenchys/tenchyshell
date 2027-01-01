using TenchyShell.Core.Applications;
using TenchyShell.Win32;
using Xunit;

namespace TenchyShell.Win32.Tests;

public sealed class WindowsSettingsLauncherTests
{
    private const string SettingsId = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";

    [Theory]
    [InlineData(SettingsId)]
    [InlineData("Windows.ImmersiveControlPanel_cw5n1h2txyewy!Microsoft.Windows.ImmersiveControlPanel")]
    public void SettingsUsesDirectLaunchWithoutCom(string id)
    {
        var platform = new RecordingActivationPlatform();
        var calls = new List<string>();
        var activator = new WindowsPackagedApplicationActivator(platform, uri =>
        {
            calls.Add(uri);
            return new SettingsLaunchResult(0, null);
        });

        var result = activator.Activate(CreateApplication(id));

        Assert.True(result.Succeeded);
        Assert.Null(result.ProcessId);
        Assert.Equal(PackagedActivationDiagnosticStage.DirectSettingsLaunch, result.Stage);
        Assert.Equal(new[] { "ms-settings:" }, calls);
        Assert.Equal(0, platform.Calls);
    }

    [Fact]
    public void DirectLaunchFailureIsReportedWithoutComOrRetry()
    {
        var platform = new RecordingActivationPlatform();
        var calls = 0;
        var activator = new WindowsPackagedApplicationActivator(platform, _ =>
        {
            calls++;
            return new SettingsLaunchResult(unchecked((int)0x80070002), "Archivo no encontrado.");
        });

        var result = activator.Activate(CreateApplication(SettingsId));

        Assert.False(result.Succeeded);
        Assert.False(result.TimedOut);
        Assert.Equal("0x80070002", result.HResultHex);
        Assert.Equal(PackagedActivationDiagnosticStage.DirectSettingsLaunch, result.Stage);
        Assert.Contains("Archivo no encontrado", result.Error);
        Assert.Equal(1, calls);
        Assert.Equal(0, platform.Calls);
    }

    [Fact]
    public void OtherPackagedApplicationsStillUseCom()
    {
        var platform = new RecordingActivationPlatform();
        var activator = new WindowsPackagedApplicationActivator(platform, _ => throw new InvalidOperationException());

        var result = activator.Activate(CreateApplication("windows.immersivecontrolpanel_cw5n1h2txyewy!Other"));

        Assert.True(result.Succeeded);
        Assert.Equal(PackagedActivationDiagnosticStage.ActivateApplication, result.Stage);
        Assert.Equal(1, platform.Calls);
    }

    [Theory]
    [InlineData("ms-settings:")]
    [InlineData("ms-settings:network")]
    [InlineData("ms-settings:network-wifi")]
    public void SettingsStartInfoUsesRegisteredProtocol(string uri)
    {
        var startInfo = WindowsSettingsLauncher.CreateStartInfo(uri);

        Assert.Equal(uri, startInfo.FileName);
        Assert.True(startInfo.UseShellExecute);
        Assert.Empty(startInfo.ArgumentList);
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"C:\Windows\explorer.exe")]
    [InlineData("ms-settings:other")]
    [InlineData("https://example.com")]
    public void SettingsRejectsUnapprovedTargetsWithoutStarting(string uri)
    {
        var calls = 0;
        var result = WindowsSettingsLauncher.Open(uri, _ => { calls++; return null; });

        Assert.False(result.Succeeded);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void ProtocolAcceptanceDoesNotRequireProcessHandle()
    {
        var calls = 0;
        var result = WindowsSettingsLauncher.Open("ms-settings:", _ => { calls++; return null; });

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.HResult);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void ProtocolFailurePreservesWin32ErrorWithoutRetry()
    {
        var calls = 0;
        var result = WindowsSettingsLauncher.Open("ms-settings:", _ =>
        {
            calls++;
            throw new System.ComponentModel.Win32Exception(2);
        });

        Assert.False(result.Succeeded);
        Assert.Equal(unchecked((int)0x80070002), result.HResult);
        Assert.Equal(1, calls);
    }
    private static ApplicationEntry CreateApplication(string id) =>
        new("Configuración", ApplicationActivationKind.ShellApplication, @"shell:AppsFolder\" + id, id);

    private sealed class RecordingActivationPlatform : IApplicationActivationPlatform
    {
        public int Calls { get; private set; }

        public PackagedActivationAttempt ActivateApplicationOnDedicatedMta(
            string appUserModelId, string arguments, PackagedApplicationActivationContext context)
        {
            Calls++;
            return new PackagedActivationAttempt(0, 123, "Activación aceptada.", PackagedActivationDiagnosticStage.ActivateApplication);
        }
    }
}
