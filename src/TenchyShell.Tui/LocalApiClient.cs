using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TenchyShell.Core.LocalApi;
using TenchyShell.Win32;

namespace TenchyShell.Tui;

public enum LocalApiClientState { Disabled, Connecting, Connected, Unavailable, Faulted }

public interface ILocalApiClient : IAsyncDisposable
{
    LocalApiClientState State { get; }
    LocalApiSnapshot? Snapshot { get; }
    string? Error { get; }
    event EventHandler<LocalApiStateChangedEventArgs>? StateChanged;
    event EventHandler<LocalApiSnapshotEventArgs>? SnapshotReceived;
    event EventHandler<LocalApiSnapshotEventArgs>? UpdateReceived;
    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task<LocalApiSnapshot?> RequestSnapshotAsync(CancellationToken cancellationToken = default);
    Task SubscribeAsync(CancellationToken cancellationToken = default);
    Task DisconnectAsync();
}

public sealed class LocalApiSnapshotEventArgs : EventArgs
{
    public LocalApiSnapshotEventArgs(LocalApiSnapshot snapshot, string? topic = null)
    {
        Snapshot = snapshot;
        Topic = topic;
    }
    public LocalApiSnapshot Snapshot { get; }
    public string? Topic { get; }
}

public sealed class LocalApiStateChangedEventArgs : EventArgs
{
    public LocalApiStateChangedEventArgs(LocalApiClientState state, string? error)
    {
        State = state;
        Error = error;
    }
    public LocalApiClientState State { get; }
    public string? Error { get; }
}

public sealed class NamedPipeLocalApiClient : ILocalApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private const int MaximumPendingRequests = 16;
    private readonly string pipeName;
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private sealed record PendingRequest(TaskCompletionSource<LocalApiEnvelope> Completion, bool Subscribe);
    private readonly Dictionary<string, PendingRequest> pending = new(StringComparer.Ordinal);
    private readonly object sync = new();
    private NamedPipeClientStream? pipe;
    private Task? readerTask;
    private CancellationTokenSource? connectionCancellation;
    private bool disposed;

    public NamedPipeLocalApiClient(string? pipeName = null) =>
        this.pipeName = pipeName ?? LocalApiDefaults.PipeName;

    public LocalApiClientState State { get; private set; } = LocalApiClientState.Unavailable;
    public LocalApiSnapshot? Snapshot { get; private set; }
    public string? Error { get; private set; }
    public event EventHandler<LocalApiStateChangedEventArgs>? StateChanged;
    public event EventHandler<LocalApiSnapshotEventArgs>? SnapshotReceived;
    public event EventHandler<LocalApiSnapshotEventArgs>? UpdateReceived;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await DisconnectAsync().ConfigureAwait(false);
        SetState(LocalApiClientState.Connecting, null);
        Error = null;
        connectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(LocalApiDefaults.OperationTimeoutMilliseconds, connectionCancellation.Token).ConfigureAwait(false);
            if (!NamedPipeSessionSecurity.IsServerInCurrentSession(pipe))
                throw new UnauthorizedAccessException("La API local pertenece a otra sesión o no pudo verificarse.");
            readerTask = ReadLoopAsync(pipe, connectionCancellation.Token);
            SetState(LocalApiClientState.Connected, null);
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            SetState(LocalApiClientState.Unavailable, exception is OperationCanceledException ? "Conexión cancelada." : exception.Message);
            await DisconnectAsync().ConfigureAwait(false);
        }
    }

    public async Task<LocalApiSnapshot?> RequestSnapshotAsync(CancellationToken cancellationToken = default)
    {
        if (State != LocalApiClientState.Connected) return null;
        try
        {
            var active = await RequestAsync("workspace.active.get", cancellationToken).ConfigureAwait(false);
            var workspaces = await RequestAsync("workspaces.get", cancellationToken).ConfigureAwait(false);
            var applications = await RequestAsync("applications.get", cancellationToken).ConfigureAwait(false);
            var windows = await RequestAsync("windows.get", cancellationToken).ConfigureAwait(false);
            var snapshot = new LocalApiSnapshot(
                active.GetProperty("activeWorkspace").GetInt32(),
                workspaces.Deserialize<IReadOnlyList<LocalApiWorkspace>>(JsonOptions) ?? Array.Empty<LocalApiWorkspace>(),
                windows.Deserialize<IReadOnlyList<LocalApiWindow>>(JsonOptions) ?? Array.Empty<LocalApiWindow>(),
                applications.Deserialize<IReadOnlyList<LocalApiApplication>>(JsonOptions) ?? Array.Empty<LocalApiApplication>());
            Snapshot = snapshot;
            SnapshotReceived?.Invoke(this, new LocalApiSnapshotEventArgs(snapshot));
            return snapshot;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or InvalidOperationException or JsonException or OperationCanceledException)
        {
            SetFaulted(exception.Message);
            return null;
        }
    }

    public async Task SubscribeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendAsync(new LocalApiRequest(LocalApiDefaults.Version, Guid.NewGuid().ToString("N"), "subscribe", Topics: LocalApiCapabilityCatalog.Topics), cancellationToken).ConfigureAwait(false);
            if (response.Ok != true) throw new InvalidDataException(response.Error?.Message ?? "La API rechazó la suscripción.");
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or InvalidDataException or JsonException or OperationCanceledException)
        {
            SetFaulted(exception.Message);
            throw;
        }
    }

    public async Task DisconnectAsync()
    {
        connectionCancellation?.Cancel();
        var current = pipe;
        pipe = null;
        if (current is not null) await current.DisposeAsync().ConfigureAwait(false);
        if (readerTask is not null) { try { await readerTask.ConfigureAwait(false); } catch { } }
        readerTask = null;
        connectionCancellation?.Dispose();
        connectionCancellation = null;
        FailPending();
        if (!disposed) SetState(LocalApiClientState.Unavailable, Error);
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        await DisconnectAsync().ConfigureAwait(false);
        writeLock.Dispose();
    }

    private async Task<JsonElement> RequestAsync(string method, CancellationToken cancellationToken)
    {
        var response = await SendAsync(new LocalApiRequest(LocalApiDefaults.Version, Guid.NewGuid().ToString("N"), "request", method), cancellationToken).ConfigureAwait(false);
        if (response.Ok != true) throw new InvalidOperationException(response.Error?.Message ?? "La API rechazó la consulta.");
        return response.Result is JsonElement result ? result : throw new InvalidDataException("Respuesta sin resultado.");
    }

    private async Task<LocalApiEnvelope> SendAsync(LocalApiRequest request, CancellationToken cancellationToken)
    {
        var activePipe = pipe ?? throw new IOException("La API local no está conectada.");
        var source = new TaskCompletionSource<LocalApiEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(LocalApiDefaults.OperationTimeoutMilliseconds);
        lock (sync)
        {
            if (pending.Count >= MaximumPendingRequests)
                throw new IOException("Se alcanzó el límite de solicitudes de API pendientes.");
            pending.Add(request.Id, new PendingRequest(source, request.Type == "subscribe"));
        }
        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, JsonOptions) + "\n");
            if (bytes.Length > LocalApiDefaults.MaxMessageBytes)
                throw new NdjsonMessageTooLargeException();
            await writeLock.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                await activePipe.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
                await activePipe.FlushAsync(timeout.Token).ConfigureAwait(false);
            }
            finally { writeLock.Release(); }
            return await source.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (sync) pending.Remove(request.Id);
            if (source.Task.IsFaulted) _ = source.Task.Exception;
        }
    }

    private async Task ReadLoopAsync(NamedPipeClientStream activePipe, CancellationToken token)
    {
        try
        {
            var reader = new BoundedNdjsonReader(activePipe, LocalApiDefaults.MaxMessageBytes);
            while (!token.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(null, TimeSpan.FromMilliseconds(LocalApiDefaults.OperationTimeoutMilliseconds), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (line is null) break;
                var envelope = JsonSerializer.Deserialize<LocalApiEnvelope>(line, JsonOptions);
                if (envelope is null) continue;
                if (string.Equals(envelope.Type, "event", StringComparison.OrdinalIgnoreCase) && envelope.Data is JsonElement data)
                {
                    var snapshot = data.Deserialize<LocalApiSnapshot>(JsonOptions);
                    if (snapshot is not null)
                    {
                        Snapshot = snapshot;
                        UpdateReceived?.Invoke(this, new LocalApiSnapshotEventArgs(snapshot, envelope.Topic));
                    }
                }
                else if (envelope.Id is not null)
                {
                    PendingRequest? request;
                    lock (sync) pending.TryGetValue(envelope.Id, out request);
                    if (request is null || token.IsCancellationRequested) continue;
                    if (request.Subscribe && envelope.Ok == true)
                    {
                        var snapshot = envelope.Result is JsonElement result
                            ? result.Deserialize<LocalApiSnapshot>(JsonOptions) : null;
                        if (snapshot is null)
                        {
                            request.Completion.TrySetException(new InvalidDataException("La suscripción no devolvió un snapshot válido."));
                            continue;
                        }
                        // Aplicar en el lector conserva el orden respecto al siguiente evento.
                        Snapshot = snapshot;
                        SnapshotReceived?.Invoke(this, new LocalApiSnapshotEventArgs(snapshot));
                    }
                    request.Completion.TrySetResult(envelope);
                }
            }
            if (!token.IsCancellationRequested) SetState(LocalApiClientState.Unavailable, "El servidor cerró la conexión.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) { SetFaulted(exception.Message); }
        finally { FailPending(); }
    }

    private void FailPending()
    {
        lock (sync)
        {
            foreach (var request in pending.Values) request.Completion.TrySetException(new IOException("La conexión se cerró."));
            pending.Clear();
        }
    }

    private void SetFaulted(string error) => SetState(LocalApiClientState.Faulted, error);

    private void SetState(LocalApiClientState state, string? error)
    {
        State = state;
        Error = error;
        StateChanged?.Invoke(this, new LocalApiStateChangedEventArgs(state, error));
    }
}
