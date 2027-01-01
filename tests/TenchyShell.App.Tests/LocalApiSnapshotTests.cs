using TenchyShell.App;
using TenchyShell.Core.Applications;
using TenchyShell.Core.Windows;
using TenchyShell.Win32;
using TenchyShell.Workspaces;
using Xunit;

namespace TenchyShell.App.Tests;

public sealed class LocalApiSnapshotTests
{
    [Fact]
    public void SnapshotUsesWorkspaceFromTheSameCaptureAsItsWindows()
    {
        var windows = new TestWindows();
        var manager = new WorkspaceManager(windows);
        using var loop = new MessageLoopHost();
        var catalog = new SwitchingCatalog(() => Assert.True(manager.SwitchTo(2).Succeeded));
        using var state = new LocalApiStateProvider(loop, manager, windows, catalog);

        var snapshot = state.BuildSnapshot();

        Assert.Equal(2, manager.CurrentWorkspace);
        Assert.Equal(1, snapshot.ActiveWorkspace);
        Assert.Equal(1, Assert.Single(snapshot.Windows).Workspace);
        Assert.Equal(1, Assert.Single(snapshot.Workspaces, workspace => workspace.Id == 1).WindowCount);
    }

    private sealed class SwitchingCatalog(Action switchWorkspace) : IRefreshableApplicationCatalog
    {
        public event EventHandler<ApplicationCatalogRefreshMetrics>? Refreshed { add { } remove { } }
        public IReadOnlyList<ApplicationEntry> GetAll() { switchWorkspace(); return []; }
        public IReadOnlyList<ApplicationEntry> Search(string query) => [];
        public void Refresh() { }
        public void Refresh(string source) { }
    }

    private sealed class TestWindows : IWorkspaceWindowService
    {
        private bool visible = true;
        public IReadOnlyList<IntPtr> GetVisibleTopLevelWindows() => visible ? [(IntPtr)1] : [];
        public string GetWindowTitle(IntPtr handle) => "Application";
        public WorkspaceWindowMetadata GetWindowMetadata(IntPtr handle) => handle == (IntPtr)1
            ? new(true, visible, false, "Application", visible, 20, 30) : default;
        public IntPtr GetForegroundWindow() => (IntPtr)1;
        public void SetVisible(IntPtr handle, bool value) => visible = value;
        public WorkspaceFocusResult Focus(IntPtr handle) => WorkspaceFocusResult.Success();
    }
}
