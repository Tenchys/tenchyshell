using System.ComponentModel;
using System.Runtime.InteropServices;
using TenchyShell.Core.Applications;
using TenchyShell.Core.Processes;

namespace TenchyShell.Win32;

/// <summary>
/// Activa aplicaciones MSIX/UWP mediante IApplicationActivationManager, salvo
/// Configuración, que usa su protocolo. El launcher normal conserva CLSCTX_INPROC_SERVER.
/// </summary>
public sealed class WindowsPackagedApplicationActivator : IPackagedApplicationActivator, IPackagedApplicationDiagnosticRunner
{
    private const string SettingsAppUserModelId = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
    private readonly IApplicationActivationPlatform platform;
    private readonly Func<string, SettingsLaunchResult> openSettings;

    public WindowsPackagedApplicationActivator()
        : this(new ApplicationActivationPlatform())
    {
    }

    internal WindowsPackagedApplicationActivator(
        IApplicationActivationPlatform platform,
        Func<string, SettingsLaunchResult>? openSettings = null)
    {
        this.platform = platform;
        this.openSettings = openSettings ?? WindowsSettingsLauncher.Open;
    }

    public PackagedApplicationActivationResult Activate(ApplicationEntry application)
    {
        if (!ApplicationUserModelId.IsPackaged(application.AppUserModelId))
        {
            return PackagedApplicationActivationResult.Failure(
                "La aplicación empaquetada no tiene AppUserModelId.",
                unchecked((int)0x80070057),
                PackagedActivationDiagnosticStage.InputValidation,
                "El AppUserModelId no tiene el formato familia!aplicación.");
        }

        // Configuración usa el protocolo de Windows. No iniciar COM primero,
        // ya que una activación que vence puede completarse después.
        if (string.Equals(application.AppUserModelId, SettingsAppUserModelId, StringComparison.OrdinalIgnoreCase))
        {
            var settings = openSettings("ms-settings:");
            return settings.Succeeded
                ? PackagedApplicationActivationResult.Success(null, settings.HResult,
                    PackagedActivationDiagnosticStage.DirectSettingsLaunch, "Se solicitó abrir Configuración.")
                : PackagedApplicationActivationResult.Failure($"No se pudo abrir Configuración: {settings.Error}",
                    settings.HResult, PackagedActivationDiagnosticStage.DirectSettingsLaunch, settings.Error!);
        }

        var attempt = platform.ActivateNormalApplication(
            application.AppUserModelId!,
            string.Join(" ", application.Arguments.Select(QuoteArgument)),
            PackagedApplicationActivationContext.InProcess);
        return attempt.Succeeded
            ? PackagedApplicationActivationResult.Success(
                attempt.ProcessId == 0 ? null : checked((int)attempt.ProcessId),
                attempt.HResult,
                attempt.Stage,
                attempt.Message)
            : PackagedApplicationActivationResult.Failure(
                attempt.TimedOut
                    ? "La activación empaquetada no respondió dentro de cinco segundos."
                    : $"La activación empaquetada devolvió {ToHResultHex(attempt.HResult)}.",
                attempt.HResult,
                attempt.Stage,
                attempt.Message,
                attempt.TimedOut);
    }

    public PackagedActivationDiagnosticResult Diagnose(
        string appUserModelId,
        PackagedApplicationActivationContext context,
        string explorerShellState)
    {
        var startedAt = DateTimeOffset.Now;
        var attempt = !ApplicationUserModelId.IsPackaged(appUserModelId)
            ? PackagedActivationAttempt.Failure(
                unchecked((int)0x80070057),
                "El AppUserModelId no tiene el formato familia!aplicación.",
                PackagedActivationDiagnosticStage.InputValidation)
            : platform.ActivateApplicationOnDedicatedMta(appUserModelId, string.Empty, context);
        var finishedAt = DateTimeOffset.Now;
        return new PackagedActivationDiagnosticResult(
            appUserModelId,
            context,
            explorerShellState,
            attempt.Succeeded,
            attempt.ProcessId == 0 ? null : checked((int)attempt.ProcessId),
            attempt.HResult,
            attempt.Stage,
            attempt.Message,
            startedAt,
            finishedAt);
    }

    private static string QuoteArgument(string argument) =>
        argument.Contains('"', StringComparison.Ordinal)
            ? $"\"{argument.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\""
            : argument.Contains(' ', StringComparison.Ordinal) ? $"\"{argument}\"" : argument;

    private static string ToHResultHex(int hresult) => $"0x{unchecked((uint)hresult):X8}";
}

internal readonly record struct PackagedActivationAttempt(
    int HResult,
    uint ProcessId,
    string Message,
    PackagedActivationDiagnosticStage Stage,
    bool TimedOut = false)
{
    public bool Succeeded => HResult >= 0;

    public static PackagedActivationAttempt Failure(
        int hresult,
        string message,
        PackagedActivationDiagnosticStage stage) => new(hresult, 0, message, stage);

    public static PackagedActivationAttempt Timeout(string message, PackagedActivationDiagnosticStage stage) => new(
        unchecked((int)0x800705B4),
        0,
        message,
        stage,
        TimedOut: true);
}

internal interface IApplicationActivationPlatform
{
    PackagedActivationAttempt ActivateApplicationOnDedicatedMta(string appUserModelId, string arguments, PackagedApplicationActivationContext context);
    PackagedActivationAttempt ActivateNormalApplication(string appUserModelId, string arguments, PackagedApplicationActivationContext context) =>
        ActivateApplicationOnDedicatedMta(appUserModelId, arguments, context);
}

internal sealed class ApplicationActivationPlatform : IApplicationActivationPlatform
{
    private static readonly TimeSpan DiagnosticAttemptTimeout = TimeSpan.FromSeconds(5);
    private static readonly NormalActivationGate normalActivationGate = new();

    public PackagedActivationAttempt ActivateNormalApplication(string appUserModelId, string arguments, PackagedApplicationActivationContext context)
    {
        if (!normalActivationGate.TryAcquire())
            return PackagedActivationAttempt.Failure(unchecked((int)0x800700AA),
                "Ya hay una activación empaquetada pendiente.", PackagedActivationDiagnosticStage.ActivateApplication);
        try
        {
            return RunActivation(appUserModelId, arguments, context, normalActivationGate.Release);
        }
        catch
        {
            normalActivationGate.Release();
            throw;
        }
    }

    public PackagedActivationAttempt ActivateApplicationOnDedicatedMta(string appUserModelId, string arguments, PackagedApplicationActivationContext context)
        => RunActivation(appUserModelId, arguments, context, null);

    private static PackagedActivationAttempt RunActivation(string appUserModelId, string arguments, PackagedApplicationActivationContext context, Action? completed)
    {
        PackagedActivationAttempt? attempt = null;
        var currentStage = (int)PackagedActivationDiagnosticStage.CoInitializeEx;
        var thread = new Thread(() =>
        {
            try
            {
                attempt = ActivateApplicationCore(appUserModelId, arguments, context,
                    stage => Volatile.Write(ref currentStage, (int)stage));
            }
            catch (Exception exception)
            {
                attempt = PackagedActivationAttempt.Failure(exception.HResult, exception.Message,
                    (PackagedActivationDiagnosticStage)Volatile.Read(ref currentStage));
            }
            finally { completed?.Invoke(); }
        })
        {
            IsBackground = true,
            Name = "TenchyShell packaged activation"
        };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        if (!thread.Join(DiagnosticAttemptTimeout))
        {
            return PackagedActivationAttempt.Timeout(
                $"La activación COM no completó dentro de {DiagnosticAttemptTimeout.TotalSeconds:0} s.",
                (PackagedActivationDiagnosticStage)Volatile.Read(ref currentStage));
        }

        return attempt ?? PackagedActivationAttempt.Failure(
            unchecked((int)0x80004005),
            "El hilo MTA de diagnóstico terminó sin resultado.",
            (PackagedActivationDiagnosticStage)Volatile.Read(ref currentStage));
    }

    private static PackagedActivationAttempt ActivateApplicationCore(
        string appUserModelId,
        string arguments,
        PackagedApplicationActivationContext context,
        Action<PackagedActivationDiagnosticStage>? stageChanged = null)
    {
        stageChanged?.Invoke(PackagedActivationDiagnosticStage.CoInitializeEx);
        using var apartment = ComApartmentScope.InitializeMta();
        if (!apartment.CanUseCom)
        {
            return PackagedActivationAttempt.Failure(
                apartment.HResult,
                DescribeHResult(apartment.HResult),
                PackagedActivationDiagnosticStage.CoInitializeEx);
        }

        stageChanged?.Invoke(PackagedActivationDiagnosticStage.CoCreateInstance);
        var classId = new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C");
        var interfaceId = new Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D");
        var createResult = NativeMethods.CoCreateInstance(
            ref classId,
            IntPtr.Zero,
            context == PackagedApplicationActivationContext.InProcess
                ? NativeMethods.CLSCTX_INPROC_SERVER
                : NativeMethods.CLSCTX_LOCAL_SERVER,
            ref interfaceId,
            out var activationManagerObject);
        var checkedCreateResult = CheckCreateResult(createResult, activationManagerObject is IApplicationActivationManager);
        if (checkedCreateResult < 0)
        {
            if (activationManagerObject is not null && Marshal.IsComObject(activationManagerObject))
                Marshal.FinalReleaseComObject(activationManagerObject);
            return PackagedActivationAttempt.Failure(
                checkedCreateResult,
                DescribeHResult(checkedCreateResult),
                PackagedActivationDiagnosticStage.CoCreateInstance);
        }

        var manager = (IApplicationActivationManager)activationManagerObject!;

        try
        {
            stageChanged?.Invoke(PackagedActivationDiagnosticStage.ActivateApplication);
            var activateResult = manager.ActivateApplication(appUserModelId, arguments, ActivateOptions.None, out var processId);
            return CheckActivationResult(activateResult, processId);
        }
        catch (COMException exception)
        {
            return PackagedActivationAttempt.Failure(
                exception.HResult,
                exception.Message,
                PackagedActivationDiagnosticStage.ActivateApplication);
        }
        catch (Win32Exception exception)
        {
            return PackagedActivationAttempt.Failure(
                Win32ErrorToHResult(exception.NativeErrorCode),
                exception.Message,
                PackagedActivationDiagnosticStage.ActivateApplication);
        }
        catch (Exception exception)
        {
            return PackagedActivationAttempt.Failure(
                exception.HResult,
                exception.Message,
                PackagedActivationDiagnosticStage.ActivateApplication);
        }
        finally
        {
            Marshal.FinalReleaseComObject(manager);
        }
    }

    internal static PackagedActivationAttempt CheckActivationResult(int hresult, uint processId)
    {
        const PackagedActivationDiagnosticStage stage = PackagedActivationDiagnosticStage.ActivateApplication;
        if (hresult < 0) return PackagedActivationAttempt.Failure(hresult, DescribeHResult(hresult), stage);
        if (processId == 0 || processId > int.MaxValue)
            return PackagedActivationAttempt.Failure(unchecked((int)0x80004005), "Windows no devolvió un PID válido.", stage);
        return new PackagedActivationAttempt(hresult, processId, "Activación aceptada por Windows.", stage);
    }

    internal static int CheckCreateResult(int hresult, bool hasInterface) =>
        hresult < 0 || hasInterface ? hresult : unchecked((int)0x80004002);

    internal static int Win32ErrorToHResult(int error) => error < 0 ? error : error == 0
        ? unchecked((int)0x80004005)
        : unchecked((int)(0x80070000u | ((uint)error & 0xffff)));

    private static string DescribeHResult(int hresult) => hresult >= 0
        ? "Operación COM completada."
        : Marshal.GetExceptionForHR(hresult)?.Message ?? $"HRESULT 0x{unchecked((uint)hresult):X8}.";

    [ComImport]
    [Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string arguments, ActivateOptions options, out uint processId);

        [PreserveSig]
        int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, IntPtr itemArray, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint processId);

        [PreserveSig]
        int ActivateForProtocol([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, IntPtr itemArray, out uint processId);
    }

    [Flags]
    private enum ActivateOptions
    {
        None = 0
    }
}

internal sealed class NormalActivationGate
{
    private int inProgress;

    public bool TryAcquire() => Interlocked.CompareExchange(ref inProgress, 1, 0) == 0;

    public void Release() => Volatile.Write(ref inProgress, 0);
}

/// <summary>Equilibra CoInitializeEx/CoUninitialize dentro de la capa Win32.</summary>
internal sealed class ComApartmentScope : IDisposable
{
    private readonly bool uninitialize;
    private bool disposed;

    private ComApartmentScope(int hresult, bool uninitialize)
    {
        HResult = hresult;
        this.uninitialize = uninitialize;
    }

    public int HResult { get; }

    public bool CanUseCom => HResult >= 0 || HResult == NativeMethods.RPC_E_CHANGED_MODE;

    public static ComApartmentScope InitializeMta()
    {
        var result = NativeMethods.CoInitializeEx(IntPtr.Zero, NativeMethods.COINIT_MULTITHREADED);
        return new ComApartmentScope(result, result >= 0);
    }

    public void Dispose()
    {
        if (disposed) return;
        if (uninitialize) NativeMethods.CoUninitialize();
        disposed = true;
    }
}
