using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using TenchyShell.App;
using TenchyShell.Core.LocalApi;
using TenchyShell.Core.Logging;
using TenchyShell.Core.Windows;
using TenchyShell.Workspaces;
using Xunit;

namespace TenchyShell.App.Tests;

[Collection("LocalApiServer")]
public sealed class LocalApiWorkspaceFailureTests
{
    [Fact]
    public async Task WorkspaceAndMoveFailuresExposeTheirActualCausesOverIpc()
    {
        var windows = new RejectingWindows();
        var state = new WorkspaceState(new WorkspaceManager(windows));
        var pipeName = $"{LocalApiDefaults.PipeName}.test.{Guid.NewGuid():N}";
        using var server = new LocalApiServer(state, new SilentLogger(), pipeName: pipeName);
        server.Start();
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(5000);
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

        async Task<string> RequestError(string method, int workspace)
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                version = 1, id = "request", type = "request", method, @params = new { workspace }
            }));
            var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotNull(line);
            using var response = JsonDocument.Parse(line);
            Assert.False(response.RootElement.GetProperty("ok").GetBoolean());
            return response.RootElement.GetProperty("error").GetProperty("code").GetString()!;
        }

        Assert.Equal("window_operation_rejected", await RequestError("workspace.switch", 2));
        Assert.Equal("window_operation_rejected", await RequestError("window.active.move", 2));
        windows.Foreground = IntPtr.Zero;
        Assert.Equal("no_foreground_window", await RequestError("window.active.move", 2));
        Assert.Equal("invalid_request", await RequestError("workspace.switch", 0));
        Assert.Equal("invalid_request", await RequestError("window.active.move", 10));
    }

    private sealed class WorkspaceState(WorkspaceManager manager) : ILocalApiStateProvider
    {
        public event EventHandler<LocalApiStateChangedEventArgs>? StateChanged { add { } remove { } }
        public LocalApiSnapshot GetSnapshot() => new(1, [], [], []);
        public LocalApiResult SwitchWorkspace(int workspace) =>
            LocalApiStateProvider.MapWorkspaceResult(manager.SwitchTo(workspace), "Error al cambiar.");
        public LocalApiResult MoveActiveWindow(int workspace) =>
            LocalApiStateProvider.MapWorkspaceResult(manager.MoveForegroundTo(workspace), "Error al mover.");
    }

    private sealed class RejectingWindows : IWorkspaceWindowService
    {
        public IntPtr Foreground { get; set; } = (IntPtr)1;
        public IReadOnlyList<IntPtr> GetVisibleTopLevelWindows() => [(IntPtr)1];
        public string GetWindowTitle(IntPtr handle) => "Application";
        public WorkspaceWindowMetadata GetWindowMetadata(IntPtr handle) =>
            handle == (IntPtr)1 ? new(true, true, false, "Application", true, 20, 30) : default;
        public IntPtr GetForegroundWindow() => Foreground;
        public void SetVisible(IntPtr handle, bool visible) { }
        public bool TrySetVisible(WorkspaceWindowSnapshot snapshot, bool visible) => false;
        public WorkspaceFocusResult Focus(IntPtr handle) => WorkspaceFocusResult.Success();
    }

    private sealed class SilentLogger : ILogger
    {
        public void Info(string message) { }
        public void Error(string message) { }
        public void Error(string message, Exception exception) { }
    }
}
