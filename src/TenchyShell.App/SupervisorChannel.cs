using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using TenchyShell.Core.LocalApi;
using TenchyShell.Core.Session;
using TenchyShell.Win32;
using System.Diagnostics;

namespace TenchyShell.App;

internal enum SupervisorCommand { Hello, BeginStartup, Activate, ExitExplorer, RecoverExplorer, Visibility, PrepareExit, CancelExit, Probe, CancelTransition, SessionIntent, CompleteExit, SessionResumed }
internal sealed record SupervisorRequest(SupervisorCommand Command, string? Hotkey = null,
    bool Flag = false, WindowOwnership? Window = null, long Sequence = 0);
internal sealed record SupervisorReply(bool Success, string? Error = null, bool Requested = false, long Generation = 0,
    bool Retryable = false, bool SessionPending = false, VisibilityResult? Visibility = null);
internal sealed record SupervisorFrame(long Id, bool Response, SupervisorRequest? Request = null, SupervisorReply? Reply = null, int Version = 1);

/// <summary>Decide qué avisos de reanudación puede aceptar el host.</summary>
internal sealed class SupervisorSessionNotifications
{
    private int windowsPhase;
    public int Phase => Volatile.Read(ref windowsPhase);
    public bool OnWindowsMessage(bool query, bool confirmed)
    {
        if (query) { Interlocked.CompareExchange(ref windowsPhase, 1, 0); return false; }
        if (confirmed) { Interlocked.Exchange(ref windowsPhase, 2); return false; }
        return Interlocked.CompareExchange(ref windowsPhase, 0, 1) == 1;
    }
    public bool AcceptRemoteResume() => Phase == 0;
    public SupervisorReply? RejectWhileSuspended(SupervisorCommand command)
    {
        var phase = Phase;
        return phase != 0 && command != SupervisorCommand.CancelExit
            ? new(false, "Cierre de Windows pendiente o confirmado.",
                Retryable: command == SupervisorCommand.PrepareExit && phase == 1, SessionPending: phase == 1)
            : null;
    }
}

/// <summary>Canal bilateral acotado. La lectura nunca espera a una operación de sesión.</summary>
internal sealed class SupervisorChannel : IDisposable
{
    private readonly Stream stream;
    private readonly Func<SupervisorRequest, Task<SupervisorReply>> handle;
    private readonly BoundedNdjsonReader reader;
    private readonly TimeSpan frameTimeout;
    private readonly SemaphoreSlim writer = new(1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<SupervisorReply>> pending = new();
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Disconnected => disconnected.Task;
    private long next;
    private int incoming;
    public SupervisorChannel(Stream stream, Func<SupervisorRequest, Task<SupervisorReply>> handle, TimeSpan? frameTimeout = null)
    {
        this.stream = stream; this.handle = handle;
        this.frameTimeout = frameTimeout ?? TimeSpan.FromSeconds(5);
        reader = new(stream, 16384);
        _ = Task.Run(ReadAsync);
    }
    public async Task<SupervisorReply> SendAsync(SupervisorRequest request, TimeSpan timeout)
    {
        if (pending.Count >= 32) throw new IOException("Demasiadas solicitudes al supervisor.");
        using var timeoutSource = new CancellationTokenSource(timeout);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, timeoutSource.Token);
        var id = Interlocked.Increment(ref next);
        var completion = new TaskCompletionSource<SupervisorReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = completion;
        try
        {
            await WriteAsync(new(id, false, request), deadline.Token).ConfigureAwait(false);
            return await completion.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
        { throw new TimeoutException("La solicitud al supervisor agotó su plazo."); }
        finally { pending.TryRemove(id, out _); }
    }
    private async Task WriteAsync(SupervisorFrame frame, CancellationToken cancellationToken = default)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(frame) + "\n");
        if (bytes.Length > 16384) throw new IOException("Trama demasiado grande.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        await writer.WaitAsync(deadline.Token).ConfigureAwait(false);
        try { await stream.WriteAsync(bytes, deadline.Token).ConfigureAwait(false); }
        catch { stop.Cancel(); stream.Dispose(); throw; }
        finally { writer.Release(); }
    }
    private async Task ReadAsync()
    {
        var received = new Dictionary<long, (SupervisorRequest Request, Task<SupervisorReply> Result)>();
        long highest = 0;
        long retiredThrough = 0;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(null, frameTimeout, stop.Token).ConfigureAwait(false);
                if (line is null) break;
                var frame = JsonSerializer.Deserialize<SupervisorFrame>(line);
                if (frame is null || frame.Version != 1 || frame.Id <= 0) throw new InvalidDataException("Protocolo inválido.");
                if (frame.Response)
                {
                    if (frame.Reply is null) throw new InvalidDataException();
                    if (pending.TryGetValue(frame.Id, out var result)) result.TrySetResult(frame.Reply);
                }
                else
                {
                    if (frame.Request is null || Interlocked.Increment(ref incoming) > 32) throw new InvalidDataException();
                    if (frame.Id <= retiredThrough || frame.Id < highest - 128) throw new InvalidDataException("Solicitud caducada.");
                    highest = Math.Max(highest, frame.Id);
                    if (received.TryGetValue(frame.Id, out var previous))
                    {
                        if (previous.Request != frame.Request) throw new InvalidDataException("Identificador reutilizado.");
                    }
                    else
                    {
                        if (received.Count >= 128)
                        {
                            var oldest = received.Where(pair => pair.Value.Result.IsCompleted).Select(pair => pair.Key).DefaultIfEmpty(-1).Min();
                            if (oldest < 0) throw new InvalidDataException("Registro de solicitudes lleno.");
                            received.Remove(oldest);
                            retiredThrough = Math.Max(retiredThrough, oldest);
                        }
                        var request = frame.Request;
                        Task<SupervisorReply> result;
                        try { result = handle(request); }
                        catch (Exception) { result = Task.FromResult(new SupervisorReply(false, "Falló la operación del supervisor.")); }
                        previous = (request, result);
                        received.Add(frame.Id, previous);
                    }
                    var responseTask = previous.Result;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            SupervisorReply reply;
                            try { reply = await responseTask.ConfigureAwait(false); }
                            catch (Exception) { reply = new(false, "Falló la operación del supervisor."); }
                            await WriteAsync(new(frame.Id, true, Reply: reply)).ConfigureAwait(false);
                        }
                        catch (Exception) { stop.Cancel(); }
                        finally { Interlocked.Decrement(ref incoming); }
                    });
                }
            }
        }
        catch (Exception) { }
        finally
        {
            stop.Cancel();
            stream.Dispose();
            disconnected.TrySetResult();
            foreach (var item in pending.Values) item.TrySetException(new IOException("Canal del supervisor desconectado."));
        }
    }
    public void Dispose() { stop.Cancel(); stream.Dispose(); }
}

internal sealed class SupervisorClient : IDisposable
{
    internal const string RecoveryHotkeyUnavailable = "recovery_hotkey_unavailable";
    private readonly Process process;
    private readonly SupervisorChannel channel;
    private MessageLoopHost? loop;
    private readonly SupervisorWindow sessionWindow;
    private readonly SupervisorSessionNotifications notifications = new();
    private int disposed;
    private long exitGeneration;
    public event Action<long>? WindowInvalidated;
    public event Action? SupervisorUnavailable;
    public event Action? SessionResumed;
    private SupervisorClient(Process process, NamedPipeClientStream pipe)
    {
        this.process = process;
        channel = new(pipe, HandleAsync);
        sessionWindow = new(null, (query, confirmed, logoff) =>
        {
            if (notifications.OnWindowsMessage(query, confirmed))
                _ = Task.Run(() => SessionResumed?.Invoke());
            if (logoff) System.Diagnostics.Trace.TraceInformation("Windows notificó cierre de sesión.");
        }, () => { }, handle => WindowInvalidated?.Invoke(handle));
    }
    public static SupervisorClient Start(string hotkey)
    {
        var name = "TenchyShell.Supervisor." + Guid.NewGuid().ToString("N");
        using var current = Process.GetCurrentProcess();
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException())
        {
            UseShellExecute = false, CreateNoWindow = true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
        start.ArgumentList.Add("--session-supervisor");
        start.Environment["TENCHY_SUPERVISOR_PIPE"] = name;
        start.Environment["TENCHY_SUPERVISOR_HOST"] = current.Id.ToString();
        start.Environment["TENCHY_SUPERVISOR_CREATED"] = current.StartTime.ToUniversalTime().Ticks.ToString();
        start.Environment["TENCHY_SUPERVISOR_DESKTOP"] = SupervisorPlatform.CurrentDesktop()
            ?? throw new InvalidOperationException("No se pudo identificar el escritorio del host.");
        var child = SupervisorPlatform.StartDetached(start);
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            pipe.Connect(10000);
            if (!SupervisorPipePeer.IsServer(pipe, child.Id) || !SupervisorPlatform.SameUserAndIntegrity(child))
                throw new IOException("Identidad o integridad del supervisor incorrecta.");
            var client = new SupervisorClient(child, pipe);
            var reply = client.Send(new(SupervisorCommand.Hello, hotkey));
            if (!reply.Success)
            {
                if (reply.Error == RecoveryHotkeyUnavailable)
                {
                    // El supervisor no ha iniciado mutaciones. Esperar su limpieza
                    // antes de presentar el aviso fatal en el host.
                    DisposeAfterRejectedRecovery(client.AbandonChannel, () => child.WaitForExit(5000), client.Dispose);
                    throw new StartupRecoveryHotkeyException(hotkey);
                }
                client.Dispose();
                throw new IOException(reply.Error);
            }
            return client;
        }
        catch { pipe.Dispose(); child.Dispose(); throw; }
    }

    internal static void DisposeAfterRejectedRecovery(Action disconnect, Action waitForExit, Action dispose)
    {
        try
        {
            disconnect();
            try { waitForExit(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
        finally { dispose(); }
    }
    public void Attach(MessageLoopHost host)
    {
        loop = host;
        _ = WatchSupervisorAsync();
    }
    private async Task WatchSupervisorAsync()
    {
        try
        {
            await channel.Disconnected.ConfigureAwait(false);
            await process.WaitForExitAsync().ConfigureAwait(false);
            if (Volatile.Read(ref disposed) == 0) SupervisorUnavailable?.Invoke();
        }
        catch (Exception) { System.Diagnostics.Trace.TraceError("Falló la observación del supervisor."); }
    }
    public bool HasExited
    {
        get { try { return process.HasExited; } catch (InvalidOperationException) { return false; } }
    }
    public bool RecoveryCompleted
    {
        get { try { return process.HasExited && process.ExitCode == 0; } catch (InvalidOperationException) { return false; } }
    }
    private Task<SupervisorReply> HandleAsync(SupervisorRequest request)
    {
        if (request.Command == SupervisorCommand.SessionResumed)
        {
            if (notifications.AcceptRemoteResume()) _ = Task.Run(() => SessionResumed?.Invoke());
            return Task.FromResult(new SupervisorReply(true));
        }
        if (request.Command != SupervisorCommand.Probe || loop is null) return Task.FromResult(new SupervisorReply(false));
        var completion = new TaskCompletionSource<SupervisorReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!loop.TryPost(() => completion.TrySetResult(new(true)))) completion.TrySetResult(new(false));
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }
    public SupervisorReply Send(SupervisorRequest request)
    {
        if (notifications.RejectWhileSuspended(request.Command) is { } rejection) return rejection;
        try
        {
            var reply = channel.SendAsync(request, TimeSpan.FromSeconds(40)).GetAwaiter().GetResult();
            if (reply.Success && request.Command == SupervisorCommand.PrepareExit)
                Interlocked.Exchange(ref exitGeneration, reply.Generation);
            if (reply.Success && request.Command == SupervisorCommand.CancelExit)
                Interlocked.Exchange(ref exitGeneration, 0);
            return reply;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException)
        {
            // Un ACK perdido deja el resultado incierto. El auxiliar drena y recupera
            // antes de salir; el host espera su handle antes de usar la ruta local.
            channel.Dispose();
            throw;
        }
    }
    /// <summary>Se envía después de que el host haya liberado sus recursos.</summary>
    public bool CompleteExit()
    {
        var generation = Interlocked.Read(ref exitGeneration);
        return generation != 0 && Send(new(SupervisorCommand.CompleteExit, Sequence: generation)).Success;
    }
    public bool CanLaunchSessionAction => notifications.Phase == 0;
    public void AbandonChannel() => channel.Dispose();
    public void Dispose() { Interlocked.Exchange(ref disposed, 1); sessionWindow.Dispose(); channel.Dispose(); process.Dispose(); }
}

internal sealed class StartupRecoveryHotkeyException(string hotkey)
    : Exception($"No se pudo registrar el atajo obligatorio de recuperación ({hotkey}).")
{
    public string Hotkey { get; } = hotkey;
}
