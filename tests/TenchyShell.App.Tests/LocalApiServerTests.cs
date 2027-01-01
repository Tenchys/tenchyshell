using System.IO.Pipes;
using System.Text;
using System.Text.RegularExpressions;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using System.Collections.Concurrent;
using TenchyShell.App;
using TenchyShell.Core.LocalApi;
using TenchyShell.Core.Logging;
using TenchyShell.Tui;
using Xunit;
using LocalApiStateChangedEventArgs = TenchyShell.Core.LocalApi.LocalApiStateChangedEventArgs;

namespace TenchyShell.App.Tests;

[Collection("LocalApiServer")]
public sealed class LocalApiServerTests
{
    private readonly string pipeName = $"{LocalApiDefaults.PipeName}.test.{Guid.NewGuid():N}";
    [Fact]
    public async Task FifthClientReceivesConnectionLimitResponse()
    {
        var state = new TestStateProvider();
        using var server = new LocalApiServer(state, new TestLogger(), pipeName: pipeName);
        server.Start();
        var clients = new List<NamedPipeClientStream>();
        try
        {
            for (var index = 0; index < LocalApiDefaults.MaxConnections; index++)
            {
                var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(5000);
                clients.Add(client);
            }

            using var rejected = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await rejected.ConnectAsync(5000);
            using var reader = new StreamReader(rejected, new UTF8Encoding(false), leaveOpen: true);
            var response = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Contains("connection_limit", response ?? string.Empty, StringComparison.Ordinal);
        }
        finally
        {
            foreach (var client in clients) client.Dispose();
        }
    }

    [Fact]
    public async Task DisconnectedSubscribedClientDoesNotBreakSubsequentPublicationOrShutdown()
    {
        var state = new TestStateProvider();
        using var server = new LocalApiServer(state, new TestLogger(), pipeName: pipeName);
        server.Start();

        using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await client.ConnectAsync(5000);
            await using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, new UTF8Encoding(false), leaveOpen: true);
            await writer.WriteLineAsync("{\"version\":1,\"id\":\"subscribe-1\",\"type\":\"subscribe\",\"topics\":[\"windows\"]}");
            Assert.NotNull(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        }

        state.Publish("windows");
    }

    [Fact]
    public async Task WriteFailureLogsConnectionAndReleasesSlotForAnotherClient()
    {
        var state = new TestStateProvider();
        var logger = new TestLogger();
        var failWrites = false;
        using var server = new LocalApiServer(state, logger, writeClientMessage: (stream, bytes) =>
        {
            if (Volatile.Read(ref failWrites)) throw new IOException("simulated client disconnect");
            return stream.WriteAsync(bytes).AsTask();
        }, pipeName: pipeName);
        server.Start();

        var subscribed = await ConnectAndSubscribeAsync("windows", "disconnect-during-publication");
        Volatile.Write(ref failWrites, true);
        state.Publish("windows");
        subscribed.Pipe.Dispose();

        var error = await logger.WaitForErrorAsync(
            "API local: falló ",
            TimeSpan.FromSeconds(5),
            () => { });
        Assert.Matches(@"API local: falló WriteAsync del escritor en la conexión \d+\.", error);

        var accepted = new List<NamedPipeClientStream>();
        try
        {
            for (var index = 0; index < LocalApiDefaults.MaxConnections; index++)
            {
                var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(5000);
                accepted.Add(client);
            }
            Assert.Single(logger.Errors, message => message == error);
        }
        finally
        {
            foreach (var client in accepted) client.Dispose();
            await subscribed.DisposeAsync();
        }

        server.Dispose();
        Assert.Single(logger.Errors, message => Regex.IsMatch(message, @"API local: falló WriteAsync del escritor en la conexión \d+\."));
    }

    [Fact]
    public void StateChangeWithoutInterestedSubscribersDoesNotBuildSnapshot()
    {
        var state = new TestStateProvider();
        using var server = new LocalApiServer(state, new TestLogger(), pipeName: pipeName);
        server.Start();

        state.Publish("windows");

        Assert.Equal(0, state.SnapshotCalls);
    }

    [Fact]
    public async Task InterestedClientsShareOneSnapshotAndTopicFilter()
    {
        var state = new TestStateProvider();
        using var server = new LocalApiServer(state, new TestLogger(), pipeName: pipeName);
        server.Start();
        await using var windowsOne = await ConnectAndSubscribeAsync("windows", "windows-one");
        await using var windowsTwo = await ConnectAndSubscribeAsync("windows", "windows-two");
        await using var workspace = await ConnectAndSubscribeAsync("workspace", "workspace");

        state.ResetSnapshotCalls();
        state.Publish("windows");

        var first = await windowsOne.Reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var second = await windowsTwo.Reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("\"type\":\"event\"", first);
        Assert.Contains("\"topic\":\"windows\"", second);
        Assert.Equal(1, state.SnapshotCalls);

        var unexpected = workspace.Reader.ReadLineAsync();
        Assert.False(ReferenceEquals(unexpected, await Task.WhenAny(unexpected, Task.Delay(250))));
    }

    [Fact]
    public async Task PendingSubscriptionDoesNotBlockPublicationOnStateThread()
    {
        var state = new SerializedStateProvider();
        using var server = new LocalApiServer(state, new TestLogger(), pipeName: pipeName);
        server.Start();

        var firstConnection = ConnectAndSubscribeAsync("windows", "first");
        state.RunOnStateThread(await state.NextActionAsync());
        await using var first = await firstConnection;

        var secondConnection = ConnectAndSubscribeAsync("windows", "second");
        var pendingSubscription = await state.NextActionAsync();
        try
        {
            await Task.Run(() => state.RunOnStateThread(state.Publish)).WaitAsync(TimeSpan.FromSeconds(2));
            var update = await first.Reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Contains("\"type\":\"event\"", update);
        }
        finally { state.RunOnStateThread(pendingSubscription); }
        await using var second = await secondConnection;
    }

    [Fact]
    public async Task IdleSubscriptionRemainsConnectedBeyondRequestTimeout()
    {
        var state = new TestStateProvider();
        using var server = new LocalApiServer(state, new TestLogger(), pipeName: pipeName);
        server.Start();
        await using var client = await ConnectAndSubscribeAsync("windows", "idle");

        await Task.Delay(LocalApiDefaults.OperationTimeoutMilliseconds + 250);
        state.Publish("windows");
        var update = await client.Reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("\"type\":\"event\"", update);
    }

    [Fact]
    public async Task InvalidSubscriptionsDoNotReplaceValidTopics()
    {
        var state = new TestStateProvider();
        using var server = new LocalApiServer(state, new TestLogger(), pipeName: pipeName);
        server.Start();
        await using var client = await ConnectAndSubscribeAsync("WINDOWS", "valid");
        foreach (var topics in new[] { "null", "[]", "[\" \"]", "[\"unknown\"]", "[\"workspace\",\"unknown\"]" })
        {
            await client.Writer.WriteLineAsync($"{{\"version\":1,\"id\":\"invalid\",\"type\":\"subscribe\",\"topics\":{topics}}}");
            Assert.Contains("invalid_request", await client.Reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        }
        state.Publish("windows");
        Assert.Contains("\"topic\":\"windows\"", await client.Reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task RejectedInitialSubscriptionStillExpiresWhenIdle()
    {
        using var server = new LocalApiServer(new TestStateProvider(), new TestLogger(), pipeName: pipeName);
        server.Start();
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(5000);
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync("{\"version\":1,\"id\":\"invalid\",\"type\":\"subscribe\",\"topics\":[]}");
        Assert.Contains("invalid_request", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("\"timeout\"", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromMilliseconds(LocalApiDefaults.OperationTimeoutMilliseconds + 5000)));
        Assert.Null(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromMilliseconds(LocalApiDefaults.OperationTimeoutMilliseconds + 5000)));
    }

    [Fact]
    public async Task SubscriptionSnapshotPrecedesFollowingUpdate()
    {
        await WithUserOwnerAsync(async () =>
        {
        using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var serving = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            using var reader = new StreamReader(server, new UTF8Encoding(false), leaveOpen: true);
            var request = System.Text.Json.JsonDocument.Parse((await reader.ReadLineAsync())!);
            var id = request.RootElement.GetProperty("id").GetString();
            var first = $"{{\"version\":1,\"type\":\"response\",\"id\":\"{id}\",\"ok\":true,\"result\":{{\"activeWorkspace\":1,\"workspaces\":[],\"windows\":[],\"applications\":[]}}}}";
            var next = "{\"version\":1,\"type\":\"event\",\"topic\":\"workspace\",\"data\":{\"activeWorkspace\":2,\"workspaces\":[],\"windows\":[],\"applications\":[]}}";
            await server.WriteAsync(Encoding.UTF8.GetBytes(first + "\n" + next + "\n"));
            await server.FlushAsync();
        });
        await using var client = new NamedPipeLocalApiClient(pipeName);
        var received = new List<int>();
        var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.SnapshotReceived += (_, args) => received.Add(args.Snapshot.ActiveWorkspace);
        client.UpdateReceived += (_, args) => { received.Add(args.Snapshot.ActiveWorkspace); updated.TrySetResult(); };
        await client.ConnectAsync();
        await client.SubscribeAsync();
        await updated.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await serving;
        Assert.Equal(new[] { 1, 2 }, received);
        Assert.Equal(2, client.Snapshot?.ActiveWorkspace);
        });
    }

    [Fact]
    public async Task OverlongUnterminatedMessageIsRejected()
    {
        using var server = new LocalApiServer(new TestStateProvider(), new TestLogger(), pipeName: pipeName);
        server.Start();
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(5000);
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await pipe.WriteAsync(new byte[LocalApiDefaults.MaxMessageBytes + 1], deadline.Token);
        var response = await reader.ReadLineAsync(deadline.Token);
        Assert.Contains("message_too_large", response);
    }

    [Fact]
    public async Task OversizedResponseIsObservableAndConnectionCanContinue()
    {
        var state = new TestStateProvider
        {
            Applications = [new LocalApiApplication(new string('A', LocalApiDefaults.MaxMessageBytes), "Executable", null)]
        };
        using var server = new LocalApiServer(state, new TestLogger(), pipeName: pipeName);
        server.Start();
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(5000);
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync("""{"version":1,"id":"large","type":"request","method":"applications.get"}""");
        var response = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("\"id\":\"large\"", response);
        Assert.Contains("message_too_large", response);

        await writer.WriteLineAsync("""{"version":1,"id":"small","type":"request","method":"workspace.active.get"}""");
        Assert.Contains("\"ok\":true", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task TuiClientUsesSameSessionEndpointAndClearsCancelledPendingRequests()
    {
        await WithUserOwnerAsync(async () =>
        {
        var logger = new TestLogger();
        using var server = new LocalApiServer(new TestStateProvider(), logger, pipeName: pipeName);
        server.Start();
        await using var client = new NamedPipeLocalApiClient(pipeName);
        await client.ConnectAsync();
        Assert.True(client.State == LocalApiClientState.Connected,
            $"Estado: {client.State}. Categoría del error: {ClassifyClientError(client.Error)}. Errores del servidor: {logger.Errors.Count}.");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        for (var index = 0; index < 20; index++)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SubscribeAsync(cancelled.Token));

        await client.SubscribeAsync();
        Assert.NotNull(client.Snapshot);
        });
    }

    [Fact]
    public async Task DuplicateTokenKeepsUserAndRestoresIdentity()
    {
        using var original = WindowsIdentity.GetCurrent();
        var invoked = false;
        await WithUserOwnerAsync(() =>
        {
            using var current = WindowsIdentity.GetCurrent();
            Assert.Equal(original.User, current.User);
            Assert.Equal(current.User, current.Owner);
            invoked = true;
            return Task.CompletedTask;
        }, forceDuplicate: true);
        Assert.True(invoked);
        VerifyRestored(original.User, original.Owner);
    }

    private static async Task WithUserOwnerAsync(Func<Task> action, bool forceDuplicate = false)
    {
        using var original = WindowsIdentity.GetCurrent();
        var user = original.User ?? throw new InvalidOperationException("Token sin usuario.");
        var owner = original.Owner;
        if (!forceDuplicate && Equals(user, owner))
        {
            try { await action(); }
            finally { VerifyRestored(user, owner); }
            return;
        }
        if (!DuplicateTokenEx(original.AccessToken, 0x008E, IntPtr.Zero, 2, 2, out var duplicate))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        using (duplicate)
        {
            if (GetTokenSession(original.AccessToken) != GetTokenSession(duplicate))
                throw new InvalidOperationException("La sesión del token de prueba cambió.");
            var sid = new byte[user.BinaryLength];
            user.GetBinaryForm(sid, 0);
            var memory = Marshal.AllocHGlobal(sid.Length);
            try
            {
                Marshal.Copy(sid, 0, memory, sid.Length);
                var tokenOwner = new TokenOwner { Owner = memory };
                if (!SetTokenInformation(duplicate, 4, ref tokenOwner, IntPtr.Size))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                await WindowsIdentity.RunImpersonatedAsync(duplicate, async () =>
                {
                    using var current = WindowsIdentity.GetCurrent();
                    if (!Equals(user, current.User) || !Equals(user, current.Owner))
                        throw new InvalidOperationException("No se pudo verificar el token de prueba.");
                    await action();
                });
            }
            finally
            {
                Marshal.FreeHGlobal(memory);
                VerifyRestored(user, owner);
            }
        }
    }

    private static void VerifyRestored(SecurityIdentifier? user, SecurityIdentifier? owner)
    {
        using var restored = WindowsIdentity.GetCurrent();
        if (!Equals(user, restored.User) || !Equals(owner, restored.Owner))
            throw new InvalidOperationException("No se pudo verificar la restauración de identidad.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenOwner { public IntPtr Owner; }

    private static int GetTokenSession(SafeAccessTokenHandle token)
    {
        if (!GetTokenInformation(token, 12, out var session, sizeof(int), out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return session;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        out int information, int length, out int returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle existing, uint access, IntPtr attributes,
        int impersonationLevel, int tokenType, out SafeAccessTokenHandle duplicate);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        ref TokenOwner information, int length);

    private static string ClassifyClientError(string? error) => error switch
    {
        null or "" => "None",
        "Conexión cancelada." => "Cancelled",
        "La API local pertenece a otra sesión o no pudo verificarse." => "SessionVerification",
        "El servidor cerró la conexión." => "ServerClosed",
        _ => "Unknown"
    };

    [Theory]
    [InlineData(null, "None")]
    [InlineData("Conexión cancelada.", "Cancelled")]
    [InlineData("La API local pertenece a otra sesión o no pudo verificarse.", "SessionVerification")]
    [InlineData("El servidor cerró la conexión.", "ServerClosed")]
    [InlineData("untrusted message with private data", "Unknown")]
    public void ClientErrorCategoryDoesNotExposeUnrecognizedMessages(string? error, string expected)
    {
        Assert.Equal(expected, ClassifyClientError(error));
    }

    [Fact]
    public async Task UnresponsiveWriterTimesOutAndReleasesClient()
    {
        var state = new TestStateProvider();
        var logger = new TestLogger();
        var blockWrites = false;
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new LocalApiServer(state, logger, writeClientMessage: (stream, bytes) =>
            Volatile.Read(ref blockWrites) ? blocked.Task : stream.WriteAsync(bytes).AsTask(), pipeName: pipeName);
        server.Start();
        await using var client = await ConnectAndSubscribeAsync("windows", "blocked");
        Volatile.Write(ref blockWrites, true);
        state.Publish("windows");
        var error = await logger.WaitForErrorAsync("API local: falló ", TimeSpan.FromSeconds(8), () => { });
        Assert.Contains("WriteAsync", error);
        Assert.Null(await client.Reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        blocked.TrySetResult();
    }

    private async Task<TestClient> ConnectAndSubscribeAsync(string topic, string id)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(5000);
        var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
        await writer.WriteLineAsync($"{{\"version\":1,\"id\":\"{id}\",\"type\":\"subscribe\",\"topics\":[\"{topic}\"]}}");
        Assert.Contains("\"ok\":true", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        return new TestClient(pipe, writer, reader);
    }

    private sealed class TestClient : IAsyncDisposable
    {
        public TestClient(NamedPipeClientStream pipe, StreamWriter writer, StreamReader reader) { Pipe = pipe; Writer = writer; Reader = reader; }
        public NamedPipeClientStream Pipe { get; }
        public StreamWriter Writer { get; }
        public StreamReader Reader { get; }
        public ValueTask DisposeAsync()
        {
            Reader.Dispose();
            try { Writer.Dispose(); }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
            Pipe.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestStateProvider : ILocalApiStateProvider
    {
        private int snapshotCalls;
        public IReadOnlyList<LocalApiApplication> Applications { get; init; } = Array.Empty<LocalApiApplication>();
        public event EventHandler<LocalApiStateChangedEventArgs>? StateChanged;

        public int SnapshotCalls => Volatile.Read(ref snapshotCalls);
        public LocalApiSnapshot GetSnapshot()
        {
            Interlocked.Increment(ref snapshotCalls);
            return new(1, Array.Empty<LocalApiWorkspace>(), Array.Empty<LocalApiWindow>(), Applications);
        }

        public LocalApiResult SwitchWorkspace(int workspace) => LocalApiResult.Success();

        public LocalApiResult MoveActiveWindow(int workspace) => LocalApiResult.Success();

        public void Publish(string topic) => StateChanged?.Invoke(this, new LocalApiStateChangedEventArgs(topic));
        public void ResetSnapshotCalls() => Interlocked.Exchange(ref snapshotCalls, 0);
    }

    private sealed class SerializedStateProvider : ILocalApiStateProvider
    {
        private readonly ConcurrentQueue<Action> queue = new();
        private readonly SemaphoreSlim queued = new(0);
        private int ownerThread;
        public event EventHandler<LocalApiStateChangedEventArgs>? StateChanged;

        public void ExecuteSerialized(Action action)
        {
            if (Environment.CurrentManagedThreadId == Volatile.Read(ref ownerThread))
            {
                action();
                return;
            }
            LocalApiDispatch.Run(callback =>
            {
                queue.Enqueue(callback);
                queued.Release();
                return true;
            }, () => { action(); return 0; }, TimeSpan.FromSeconds(5));
        }

        public LocalApiSnapshot GetSnapshot()
        {
            LocalApiSnapshot? snapshot = null;
            ExecuteSerialized(() => snapshot = new(1, [], [], []));
            return snapshot!;
        }

        public async Task<Action> NextActionAsync()
        {
            Assert.True(await queued.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(queue.TryDequeue(out var action));
            return action!;
        }
        public void RunOnStateThread(Action action)
        {
            Volatile.Write(ref ownerThread, Environment.CurrentManagedThreadId);
            try { action(); }
            finally { Volatile.Write(ref ownerThread, 0); }
        }
        public void Publish() => StateChanged?.Invoke(this, new LocalApiStateChangedEventArgs("windows"));
        public LocalApiResult SwitchWorkspace(int workspace) => LocalApiResult.Success();
        public LocalApiResult MoveActiveWindow(int workspace) => LocalApiResult.Success();
    }

    private sealed class TestLogger : ILogger
    {
        private readonly ConcurrentQueue<string> errors = new();
        private readonly SemaphoreSlim changed = new(0);
        public void Info(string message) { }
        public void Error(string message) { errors.Enqueue(message); changed.Release(); }
        public void Error(string message, Exception exception) { errors.Enqueue(message); changed.Release(); }
        public IReadOnlyCollection<string> Errors => errors.ToArray();

        public async Task<string> WaitForErrorAsync(string prefix, TimeSpan timeout, Action trigger)
        {
            using var cancellation = new CancellationTokenSource(timeout);
            while (true)
            {
                trigger();
                if (errors.FirstOrDefault(message => message.StartsWith(prefix, StringComparison.Ordinal)) is { } match) return match;
                try { await changed.WaitAsync(cancellation.Token); }
                catch (OperationCanceledException) { throw new TimeoutException($"No apareció el error esperado: {prefix}"); }
            }
        }
    }
}

[CollectionDefinition("LocalApiServer", DisableParallelization = true)]
public sealed class LocalApiServerCollection;
