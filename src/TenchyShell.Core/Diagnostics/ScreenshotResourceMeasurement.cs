namespace TenchyShell.Core.Diagnostics;

public readonly record struct ScreenshotResourceSnapshot(
    long? PrivateBytes, long? WorkingSetBytes, long? HeapBytes, long? CommittedBytes,
    long? FragmentedBytes, int? Gen2Collections, uint? GdiObjects, uint? UserObjects);

public enum ScreenshotResourceMode { Region, Full }
public enum ScreenshotResourceOutcome { Success, Cancelled, Error, Partial, Shutdown }

/// <summary>Una muestra inicial y una terminal por captura aceptada, sólo con opt-in.</summary>
public sealed class ScreenshotResourceMeasurement
{
    private readonly Func<ScreenshotResourceSnapshot> sample;
    private readonly Action<ScreenshotResourceMode, string, string, ScreenshotResourceSnapshot?> publish;
    private readonly ScreenshotResourceMode mode;
    private int finished;

    private ScreenshotResourceMeasurement(ScreenshotResourceMode mode, Func<ScreenshotResourceSnapshot> sample,
        Action<ScreenshotResourceMode, string, string, ScreenshotResourceSnapshot?> publish)
    {
        this.mode = mode;
        this.sample = sample;
        this.publish = publish;
        Record("before", "started");
    }

    public static ScreenshotResourceMeasurement? Start(bool enabled, ScreenshotResourceMode mode,
        Func<ScreenshotResourceSnapshot> sample,
        Action<ScreenshotResourceMode, string, string, ScreenshotResourceSnapshot?> publish) =>
        enabled ? new(mode, sample, publish) : null;

    public void Finish(ScreenshotResourceOutcome outcome)
    {
        if (Interlocked.Exchange(ref finished, 1) != 0) return;
        Record("after", outcome.ToString().ToLowerInvariant());
    }

    private void Record(string phase, string outcome)
    {
        ScreenshotResourceSnapshot? snapshot = null;
        try { snapshot = sample(); }
        catch (Exception) { /* La medición no interrumpe la captura. */ }
        try { publish(mode, phase, outcome, snapshot); }
        catch (Exception) { /* El diagnóstico no interrumpe la captura. */ }
    }
}
