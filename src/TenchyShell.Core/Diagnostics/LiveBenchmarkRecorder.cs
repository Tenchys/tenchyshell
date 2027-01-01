using System.Diagnostics;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using TenchyShell.Core.Configuration;
using TenchyShell.Core.Logging;

namespace TenchyShell.Core.Diagnostics;

/// <summary>
/// Registro local y opt-in para observar una sesión real. No controla procesos
/// ni modifica el comportamiento del shell.
/// </summary>
public sealed class LiveBenchmarkRecorder : IDisposable
{
    private static readonly ConcurrentDictionary<string, object> fileWriteLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly BenchmarkConfiguration configuration;
    private readonly ILogger logger;
    private readonly string directory;
    private readonly bool suppressed;
    private readonly object syncRoot = new();
    private readonly List<(bool Error, string Message)> pendingNotices = new();
    private readonly string sessionId;
    private readonly string writerId = Guid.NewGuid().ToString("N");
    private readonly Dictionary<string, DateTimeOffset> lastSampledEventAt = new(StringComparer.Ordinal);
    private Timer? timer;
    private bool disposed;
    private bool sessionEnded;
    private bool quotaReported;

    public LiveBenchmarkRecorder(
        BenchmarkConfiguration configuration,
        ILogger logger,
        string? rootDirectory = null,
        bool suppressed = false,
        string? sessionId = null)
    {
        this.configuration = configuration;
        this.logger = logger;
        this.suppressed = suppressed;
        this.sessionId = string.IsNullOrWhiteSpace(sessionId) ? Guid.NewGuid().ToString("N") : sessionId;
        directory = rootDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TenchyShell", "benchmarks", "live");
    }

    public string DirectoryPath => directory;

    public string SessionId => sessionId;

    public bool IsEnabled => configuration.Enabled && !suppressed && !disposed && !sessionEnded;

    public void Start()
    {
        if (!IsEnabled) return;
        try
        {
            Directory.CreateDirectory(directory);
            Record("session_started", new { profile = configuration.CaptureProfile });
            var interval = TimeSpan.FromSeconds(configuration.SampleIntervalSeconds);
            timer = new Timer(_ => CaptureSample(), null, interval, interval);
        }
        catch (Exception exception)
        {
            SafeLogError("No se pudo iniciar el benchmark de sesión; TenchyShell continuará activo.", exception);
        }
    }

    public void Record(string eventName, object? details = null)
    {
        if (!IsEnabled) return;
        try
        {
            Write(new { timestamp = DateTimeOffset.UtcNow, sessionId, type = "event", name = eventName, details });
        }
        catch (Exception exception)
        {
            SafeLogError($"No se pudo registrar el evento de benchmark '{eventName}'.", exception);
        }
    }

    /// <summary>
    /// Registra un evento agregado como máximo una vez por intervalo de muestra.
    /// Evita que una ruta de refresco frecuente altere el benchmark que observa.
    /// </summary>
    public bool RecordAtMostEverySampleInterval(string eventName, object? details = null)
    {
        if (!IsEnabled) return false;
        try
        {
            lock (syncRoot)
            {
                if (disposed || sessionEnded) return false;

                var now = DateTimeOffset.UtcNow;
                var interval = TimeSpan.FromSeconds(configuration.SampleIntervalSeconds);
                if (lastSampledEventAt.TryGetValue(eventName, out var lastRecordedAt) && now - lastRecordedAt < interval)
                {
                    return false;
                }

                if (!WriteUnsafe(new { timestamp = now, sessionId, type = "event", name = eventName, details })) return false;
                lastSampledEventAt[eventName] = now;
                return true;
            }
        }
        catch (Exception exception)
        {
            SafeLogError($"No se pudo registrar el evento de benchmark limitado '{eventName}'.", exception);
            return false;
        }
        finally { FlushNotices(); }
    }

    /// <summary>
    /// Publica solo contadores y recursos agregados de un ejecutor periódico.
    /// Los comandos, argumentos y salida nunca forman parte de este registro.
    /// </summary>
    public void RecordPeriodicExecutionMetrics(PeriodicExecutionMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        if (string.IsNullOrWhiteSpace(metrics.Executor))
        {
            throw new ArgumentException("El ejecutor de métricas es obligatorio.", nameof(metrics));
        }

        Record("periodic_execution_metrics", new
        {
            executor = metrics.Executor,
            processesStarted = Math.Max(0, metrics.ProcessesStarted),
            overlapsAvoided = Math.Max(0, metrics.OverlapsAvoided),
            cancellations = Math.Max(0, metrics.Cancellations),
            timeouts = Math.Max(0, metrics.Timeouts),
            errors = Math.Max(0, metrics.Errors),
            cpuMilliseconds = NonNegative(metrics.CpuMilliseconds),
            readBytes = NonNegative(metrics.ReadBytes),
            writtenBytes = NonNegative(metrics.WrittenBytes),
            peakWorkingSetBytes = NonNegative(metrics.PeakWorkingSetBytes),
            lastValidOutputAgeMilliseconds = Math.Max(0, metrics.LastValidOutputAgeMilliseconds),
            durationMilliseconds = Math.Max(0, metrics.DurationMilliseconds)
        });
    }

    /// <summary>
    /// Publica el agregado seguro del logger de archivos. La fuente debe
    /// entregar únicamente contadores y duraciones; el recorder no acepta ni
    /// serializa detalles libres para este evento.
    /// </summary>
    public void RecordFileLoggerMetrics(FileLoggerMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);

        Record("file_logger_metrics", new
        {
            logCalls = NonNegative(metrics.LogCalls),
            writeFailures = NonNegative(metrics.WriteFailures),
            maintenanceCalls = NonNegative(metrics.MaintenanceCalls),
            archiveScans = NonNegative(metrics.ArchiveScans),
            archiveFilesSeen = NonNegative(metrics.ArchiveFilesSeen),
            archiveFilesDeleted = NonNegative(metrics.ArchiveFilesDeleted),
            rotationsByDay = NonNegative(metrics.RotationsByDay),
            rotationsBySize = NonNegative(metrics.RotationsBySize),
            contentionCount = NonNegative(metrics.ContentionCount),
            contentionWaitMilliseconds = NonNegative(metrics.ContentionWaitMilliseconds),
            writeDurationP95Milliseconds = NonNegative(metrics.WriteDurationP95Milliseconds),
            maintenanceDurationP95Milliseconds = NonNegative(metrics.MaintenanceDurationP95Milliseconds),
            bytesWritten = NonNegative(metrics.BytesWritten),
            archiveCountAtEnd = NonNegative(metrics.ArchiveCountAtEnd)
        });
    }

    /// <summary>
    /// Publica sólo el agregado del coste de los hooks globales del layout.
    /// Nunca incluye coordenadas, teclas, HWND ni títulos.
    /// </summary>
    public void RecordLayoutHookMetrics(LayoutHookMetricsSnapshot metrics)
    {
        Record("layout_hook_metrics", new
        {
            callbacks = NonNegative(metrics.Callbacks),
            mouseCallbacks = NonNegative(metrics.MouseCallbacks),
            keyboardCallbacks = NonNegative(metrics.KeyboardCallbacks),
            callbacksDuringDrag = NonNegative(metrics.CallbacksDuringDrag),
            overlayUpdatesPublished = NonNegative(metrics.OverlayUpdatesPublished),
            cancellations = NonNegative(metrics.Cancellations),
            errors = NonNegative(metrics.Errors),
            totalDurationMilliseconds = NonNegative(metrics.TotalDurationMilliseconds),
            maximumDurationMilliseconds = NonNegative(metrics.MaximumDurationMilliseconds)
        });
    }

    /// <summary>
    /// Publica sólo contadores agregados del renderizado de la bandeja y limita
    /// el evento al intervalo de muestra configurado.
    /// </summary>
    public void RecordSystemTrayMetrics(SystemTrayMetricsSnapshot metrics)
    {
        RecordAtMostEverySampleInterval("system_tray_metrics", new
        {
            repaints = NonNegative(metrics.Repaints),
            iconLoadsSucceeded = NonNegative(metrics.IconLoadsSucceeded),
            iconLoadsFailed = NonNegative(metrics.IconLoadsFailed),
            totalPaintDurationMilliseconds = NonNegative(metrics.TotalPaintDurationMilliseconds),
            maximumPaintDurationMilliseconds = NonNegative(metrics.MaximumPaintDurationMilliseconds),
            readBytes = NonNegative(metrics.ReadBytes),
            writtenBytes = NonNegative(metrics.WrittenBytes),
            gdiHandlesBefore = NonNegative(metrics.GdiHandlesBefore),
            gdiHandlesAfter = NonNegative(metrics.GdiHandlesAfter)
        });
    }

    /// <summary>
    /// Publica solo contadores y duraciones agregadas de una enumeraci?n de
    /// red. No incluye SSID, nombres, rutas, HWND, t?tulos ni datos de sesi?n.
    /// </summary>
    public void RecordNetworkEnumerationMetrics(NetworkEnumerationMetricsSnapshot metrics)
    {
        Record("network_enumeration", new
        {
            ethernetInterfaces = NonNegative(metrics.EthernetInterfaces),
            wifiInterfaces = NonNegative(metrics.WifiInterfaces),
            vpnInterfaces = NonNegative(metrics.VpnInterfaces),
            unknownInterfaces = NonNegative(metrics.UnknownInterfaces),
            wifiNetworksBeforeDeduplication = NonNegative(metrics.WifiNetworksBeforeDeduplication),
            uniqueWifiNetworks = NonNegative(metrics.UniqueWifiNetworks),
            maximumNetworksPerSnapshot = NonNegative(metrics.MaximumNetworksPerSnapshot),
            totalDurationMilliseconds = NonNegative(metrics.TotalDurationMilliseconds),
            interfaceEnumerationDurationMilliseconds = NonNegative(metrics.InterfaceEnumerationDurationMilliseconds),
            wifiEnumerationDurationMilliseconds = NonNegative(metrics.WifiEnumerationDurationMilliseconds),
            hasError = metrics.HasError
        });
    }

    public void RecordScreenshotResources(ScreenshotResourceMode mode, string phase, string outcome,
        ScreenshotResourceSnapshot? snapshot)
    {
        Record("screenshot_resource_metrics", new
        {
            mode = mode.ToString().ToLowerInvariant(),
            phase,
            outcome,
            privateBytes = snapshot?.PrivateBytes,
            workingSetBytes = snapshot?.WorkingSetBytes,
            heapBytes = snapshot?.HeapBytes,
            committedBytes = snapshot?.CommittedBytes,
            fragmentedBytes = snapshot?.FragmentedBytes,
            gen2Collections = snapshot?.Gen2Collections,
            gdiObjects = snapshot?.GdiObjects,
            userObjects = snapshot?.UserObjects
        });
    }

    public void EndSession(bool clean, string reason)
    {
        Exception? failure = null;
        lock (syncRoot)
        {
            if (disposed || sessionEnded) return;
            if (configuration.Enabled && !suppressed)
            {
                try
                {
                    WriteUnsafe(new { timestamp = DateTimeOffset.UtcNow, sessionId, type = "event", name = "session_stopped", details = new { clean, reason } });
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            }
            sessionEnded = true;
        }
        FlushNotices();
        if (failure is not null) SafeLogError("No se pudo registrar el fin de sesión del benchmark.", failure);
    }

    public void Dispose()
    {
        Exception? failure = null;
        lock (syncRoot)
        {
            if (disposed) return;
            timer?.Dispose();
            timer = null;
            if (!sessionEnded && configuration.Enabled && !suppressed)
            {
                try
                {
                    WriteUnsafe(new { timestamp = DateTimeOffset.UtcNow, sessionId, type = "event", name = "session_stopped", details = new { clean = true, reason = "disposed" } });
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
                sessionEnded = true;
            }
            disposed = true;
        }
        FlushNotices();
        if (failure is not null) SafeLogError("No se pudo registrar el cierre del benchmark.", failure, allowDisposed: true);
    }

    private void CaptureSample()
    {
        if (disposed) return;
        try
        {
            using var process = Process.GetCurrentProcess();
            Write(new
            {
                timestamp = DateTimeOffset.UtcNow,
                sessionId,
                type = "sample",
                process = new
                {
                    pid = process.Id,
                    name = process.ProcessName,
                    privateBytes = process.PrivateMemorySize64,
                    workingSetBytes = process.WorkingSet64,
                    handles = process.HandleCount,
                    threads = process.Threads.Count,
                    totalProcessorTimeMs = process.TotalProcessorTime.TotalMilliseconds
                }
            });
        }
        catch (Exception exception)
        {
            SafeLogError("No se pudo capturar una muestra de benchmark.", exception);
        }
    }

    private void Write(object record)
    {
        try
        {
            lock (syncRoot)
            {
                if (disposed || sessionEnded) return;
                WriteUnsafe(record);
            }
        }
        finally { FlushNotices(); }
    }

    private bool WriteUnsafe(object record)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"live-{DateTime.UtcNow:yyyyMMdd}-{writerId}.jsonl");
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(record) + "\n");
        var lockPath = Path.GetFullPath(Path.Combine(directory, ".live-writer.lock"));
        var localLock = fileWriteLocks.GetOrAdd(lockPath, static _ => new object());
        lock (localLock)
        {
            return WriteLocked(path, bytes);
        }
    }

    private bool WriteLocked(string path, byte[] bytes)
    {
        using var directoryLock = AcquireDirectoryLock();
        var total = GetTelemetryFiles().Sum(file => file.Length);
        var limit = configuration.MaxStorageMb * 1024L * 1024L;
        if (bytes.LongLength > limit || total > limit - bytes.LongLength)
        {
            if (!quotaReported)
            {
                quotaReported = true;
                pendingNotices.Add((true, "Cuota de telemetría live agotada; se omitirán registros hasta que exista espacio disponible."));
            }
            return false;
        }
        if (quotaReported)
        {
            pendingNotices.Add((false, "Hay espacio disponible; se reanudó la escritura de telemetría live."));
            quotaReported = false;
        }
        var markerPath = path + ".owner";
        var exists = File.Exists(path);
        if (exists && !HasMatchingOwnerMarker(new FileInfo(path)))
            throw new IOException("No se pudo confirmar la propiedad del archivo de telemetría.");
        using var stream = new FileStream(path, exists ? FileMode.Open : FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        if (!exists)
        {
            using var marker = new StreamWriter(new FileStream(markerPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            marker.Write(File.GetCreationTimeUtc(path).Ticks.ToString(CultureInfo.InvariantCulture));
        }
        var initialLength = stream.Length;
        stream.Position = initialLength;
        try
        {
            stream.Write(bytes);
            stream.Flush();
        }
        catch
        {
            try { stream.SetLength(initialLength); }
            catch (IOException) { }
            throw;
        }
        return true;
    }

    private IEnumerable<FileInfo> GetTelemetryFiles()
    {
        return new DirectoryInfo(directory).EnumerateFiles("live-*.jsonl")
            .Where(file => (file.Attributes & FileAttributes.ReparsePoint) == 0 &&
                (file.Name.Length == 19 || (file.Name.Length == 52 && file.Name[13] == '-' &&
                    Guid.TryParseExact(file.Name.AsSpan(14, 32), "N", out _))) &&
                DateTime.TryParseExact(file.Name.AsSpan(5, 8), "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _));
    }

    private static bool HasMatchingOwnerMarker(FileInfo file)
    {
        var marker = new FileInfo(file.FullName + ".owner");
        if (!marker.Exists || marker.Length > 64 || (marker.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return long.TryParse(File.ReadAllText(marker.FullName), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            && ticks == file.CreationTimeUtc.Ticks;
    }

    private FileStream AcquireDirectoryLock()
    {
        var path = Path.GetFullPath(Path.Combine(directory, ".live-writer.lock"));
        var started = Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (started.Elapsed < TimeSpan.FromMilliseconds(50))
            {
                Thread.Sleep(5);
            }
        }
    }

    private void FlushNotices()
    {
        (bool Error, string Message)[] notices;
        lock (syncRoot)
        {
            notices = pendingNotices.ToArray();
            pendingNotices.Clear();
        }
        foreach (var notice in notices)
        {
            try { if (notice.Error) logger.Error(notice.Message); else logger.Info(notice.Message); }
            catch { /* La telemetría no debe interrumpir la sesión. */ }
        }
    }

    private void SafeLogError(string message, Exception exception, bool allowDisposed = false)
    {
        if (disposed && !allowDisposed) return;
        try
        {
            logger.Error(message, exception);
        }
        catch
        {
            // El diagnóstico no puede terminar el proceso si el destino de log
            // desaparece durante el apagado de una sesión.
        }
    }

    private static double? NonNegative(double? value) => value is null ? null : Math.Max(0, value.Value);
    private static long? NonNegative(long? value) => value is null ? null : Math.Max(0, value.Value);
    private static long NonNegative(long value) => Math.Max(0, value);
    private static double NonNegative(double value) => Math.Max(0, value);
}
