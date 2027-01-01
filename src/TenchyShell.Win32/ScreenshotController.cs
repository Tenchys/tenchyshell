using System.Runtime.InteropServices;
using TenchyShell.Core.Configuration;
using TenchyShell.Core.Diagnostics;
using TenchyShell.Core.Windows;

namespace TenchyShell.Win32;

/// <summary>Controlador de capturas. Las superficies y el portapapeles pertenecen al hilo del message loop.</summary>
public sealed class ScreenshotController : IDisposable
{
    private readonly DesktopScreenshotCapture capture = new();
    private readonly Action<string> report;
    private readonly string directory;
    private readonly LiveBenchmarkRecorder? benchmark;
    private readonly CancellationTokenSource cancellation = new();
    private ScreenshotSelection? selection;
    private ScreenshotPixels? selectionPixels;
    private Task? writing;
    private int busy;
    private volatile bool disposed;
    private ScreenshotResourceMeasurement? measurement;

    public ScreenshotController(string directory, Action<string> report, LiveBenchmarkRecorder? benchmark = null)
    {
        if (!ScreenshotDirectory.IsValidSyntax(directory)) throw new ArgumentException("Directorio de capturas inválido.", nameof(directory));
        this.directory = directory;
        this.report = report;
        this.benchmark = benchmark;
    }

    public void Start(bool region)
    {
        if (disposed || Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
        var operation = ScreenshotResourceMeasurement.Start(benchmark?.IsEnabled == true,
            region ? ScreenshotResourceMode.Region : ScreenshotResourceMode.Full,
            ScreenshotResourceSampler.Sample, PublishResources);
        measurement = operation;
        try
        {
            var pixels = capture.Capture();
            if (!region) { Deliver(pixels, operation); return; }
            selectionPixels = pixels;
            var selectionFailed = false;
            selection = new ScreenshotSelection(pixels, rect =>
            {
                selection = null;
                selectionPixels = null;
                using (pixels)
                {
                    if (rect is null)
                    {
                        operation?.Finish(selectionFailed ? ScreenshotResourceOutcome.Error : ScreenshotResourceOutcome.Cancelled);
                        Interlocked.Exchange(ref busy, 0);
                        return;
                    }
                    try { Deliver(pixels.Crop(rect.Value), operation); }
                    catch (Exception exception) { Fail("selection_crop", exception, operation); }
                }
            }, message => { selectionFailed = true; report(message); });
            selection.Show();
        }
        catch (Exception exception)
        {
            selection?.Dispose();
            selection = null;
            selectionPixels?.Dispose();
            selectionPixels = null;
            Fail("capture", exception, operation);
        }
    }

    private void PublishResources(ScreenshotResourceMode mode, string phase, string outcome,
        ScreenshotResourceSnapshot? snapshot) => benchmark?.RecordScreenshotResources(mode, phase, outcome, snapshot);

    private void Deliver(ScreenshotPixels pixels, ScreenshotResourceMeasurement? operation)
    {
        try
        {
            var clipboardOk = false;
            try
            {
                var result = ScreenshotDestinations.CopyToClipboard(ClipboardOwner, pixels);
                clipboardOk = result == "clipboard_ok";
                report(result);
            }
            catch (Exception exception) { report($"clipboard_error:{exception.HResult}"); }
            // El worker recibe la propiedad del DIB; SavePng lo libera en todas las rutas.
            ScreenshotPixels? pending = pixels;
            writing = Task.Run(() =>
            {
                var outcome = ScreenshotResourceOutcome.Error;
                try
                {
                    ScreenshotDestinations.SavePng(ref pending, directory, cancellation.Token);
                    outcome = clipboardOk ? ScreenshotResourceOutcome.Success : ScreenshotResourceOutcome.Partial;
                    report("png_ok");
                }
                catch (OperationCanceledException)
                {
                    outcome = disposed ? ScreenshotResourceOutcome.Shutdown : ScreenshotResourceOutcome.Cancelled;
                    report("png_cancelled");
                }
                catch (Exception exception)
                {
                    outcome = clipboardOk ? ScreenshotResourceOutcome.Partial : ScreenshotResourceOutcome.Error;
                    ReportFailure("png", exception);
                }
                finally
                {
                    pending?.Dispose();
                    operation?.Finish(outcome);
                    Interlocked.Exchange(ref busy, 0);
                }
            });
        }
        catch
        {
            pixels.Dispose();
            throw;
        }
    }

    /// <summary>Asignar la ventana de mensajes del shell antes de aceptar atajos.</summary>
    public IntPtr ClipboardOwner { get; set; }

    private void Fail(string stage, Exception exception, ScreenshotResourceMeasurement? operation)
    {
        operation?.Finish(ScreenshotResourceOutcome.Error);
        ReportFailure(stage, exception);
        Interlocked.Exchange(ref busy, 0);
    }

    private void ReportFailure(string stage, Exception exception)
    {
        if (exception is ScreenshotFailure failure) report($"{failure.Stage}:{failure.Code}");
        else report($"{stage}:{Marshal.GetHRForException(exception)}");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        selection?.Dispose();
        selection = null;
        selectionPixels?.Dispose();
        selectionPixels = null;
        cancellation.Cancel();
        // El escritor no necesita el message loop para terminar.
        writing?.GetAwaiter().GetResult();
        measurement?.Finish(ScreenshotResourceOutcome.Shutdown);
        measurement = null;
        cancellation.Dispose();
        Interlocked.Exchange(ref busy, 0);
    }
}
