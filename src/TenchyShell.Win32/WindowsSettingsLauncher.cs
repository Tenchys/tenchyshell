using System.ComponentModel;
using System.Diagnostics;

namespace TenchyShell.Win32;

internal sealed record SettingsLaunchResult(int HResult, string? Error)
{
    public bool Succeeded => Error is null;
}

/// <summary>Solicita abrir Configuración mediante el protocolo registrado en Windows.</summary>
internal static class WindowsSettingsLauncher
{
    internal static ProcessStartInfo CreateStartInfo(string uri)
    {
        if (uri is not ("ms-settings:" or "ms-settings:network" or "ms-settings:network-wifi"))
            throw new ArgumentException("La URI de Configuración no está permitida.", nameof(uri));

        return new ProcessStartInfo
        {
            FileName = uri,
            UseShellExecute = true
        };
    }

    internal static SettingsLaunchResult Open(string uri) => Open(uri, Process.Start);

    internal static SettingsLaunchResult Open(string uri, Func<ProcessStartInfo, Process?> start)
    {
        try
        {
            var startInfo = CreateStartInfo(uri);
            // La activación del protocolo puede reutilizar un proceso existente.
            // La ausencia de un handle no implica que Windows rechazara la solicitud.
            using var process = start(startInfo);
            return new(0, null);
        }
        catch (Win32Exception exception)
        {
            return new(ApplicationActivationPlatform.Win32ErrorToHResult(exception.NativeErrorCode), exception.Message);
        }
        catch (Exception exception)
        {
            return new(exception.HResult, exception.Message);
        }
    }
}
