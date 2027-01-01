using TenchyShell.Core.Logging;
using TenchyShell.Core.Windows;
using Xunit;
using CoreSnapshot = TenchyShell.Core.Windows.WorkspaceWindowSnapshot;

namespace TenchyShell.Win32.Tests;

public sealed class MinimizedWindowIdentityTests
{
    [Fact]
    public void ClosingVisibilityServiceDoesNotRestoreReusedWindow()
    {
        var windows = new TestWindows();
        var source = new TestSource(windows);
        using var loop = new MessageLoopHost();
        using var service = new MinimizedWindowVisibilityService(loop, source, windows, new NoopLogger());

        service.Synchronize();
        Assert.True(service.IsManagedHidden((IntPtr)10));
        windows.Current = Window(processId: 102, visible: false);
        service.Dispose();

        Assert.Equal(new[] { false }, windows.VisibilityRequests);
    }

    [Fact]
    public void ClosingVisibilityServiceRestoresOriginalWindowEvenAfterTitleChanges()
    {
        var windows = new TestWindows();
        using var loop = new MessageLoopHost();
        using var service = new MinimizedWindowVisibilityService(loop, new TestSource(windows), windows, new NoopLogger());
        service.Synchronize();
        windows.Current = windows.Current with { Metadata = windows.Current.Metadata with { Title = "Changed" } };
        service.Dispose();

        Assert.Equal(new[] { false, true }, windows.VisibilityRequests);
    }

    private static CoreSnapshot Window(uint processId, bool visible = true) =>
        new((IntPtr)10, new WorkspaceWindowMetadata(true, visible, true, "Application", visible, processId, 201));

    private sealed class TestWindows : IWorkspaceWindowService
    {
        public CoreSnapshot Current { get; set; } = Window(101);
        public List<bool> VisibilityRequests { get; } = new();
        public IReadOnlyList<IntPtr> GetVisibleTopLevelWindows() => new[] { Current.Handle };
        public string GetWindowTitle(IntPtr handle) => Current.Title;
        public IntPtr GetForegroundWindow() => IntPtr.Zero;
        public bool RevalidateWindowIdentity(CoreSnapshot snapshot) => snapshot.HasSameIdentity(Current);
        public void SetVisible(IntPtr handle, bool visible)
        {
            VisibilityRequests.Add(visible);
            Current = Current with { Metadata = Current.Metadata with { IsVisible = visible, IsOperable = visible } };
        }
        public WorkspaceFocusResult Focus(IntPtr handle) => WorkspaceFocusResult.Success();
    }

    private sealed class TestSource(TestWindows windows) : IWorkspaceWindowSource
    {
        public int CurrentWorkspace => 1;
        public IReadOnlyList<IntPtr> GetCurrentWorkspaceWindows() => new[] { windows.Current.Handle };
        public WorkspaceOperationSnapshot CaptureCurrentWorkspaceSnapshot(string operation = "workspace") =>
            new(operation, 1, new Dictionary<int, IReadOnlyList<CoreSnapshot>> { [1] = new[] { windows.Current } });
        public void Refresh() { }
    }

    private sealed class NoopLogger : ILogger
    {
        public void Info(string message) { }
        public void Error(string message) { }
        public void Error(string message, Exception exception) { }
    }
}
