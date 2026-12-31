using TenchyShell.Core.Windows;
using Xunit;

namespace TenchyShell.Workspaces.Tests;

public sealed class WorkspaceSafetyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExternalVisibilityChangesDoNotBlockRestorationOrMutateForeignState(bool externallyVisible)
    {
        var service = new TestWindowService();
        var handle = (IntPtr)1;
        service.Windows[handle] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        Assert.True(manager.SwitchTo(2).Succeeded);
        service.Windows[handle] = service.Windows[handle] with { IsVisible = externallyVisible, IsOperable = externallyVisible };
        service.OwnsVisibility = false;
        Assert.True((await manager.RestoreForShutdownAsync()).Succeeded);
        Assert.Single(service.VisibilityChanges);
        Assert.Equal(externallyVisible, service.Windows[handle].IsVisible);
    }

    [Fact]
    public async Task CancellingPreparedShutdownRestoresWorkspaceOperations()
    {
        var service = new TestWindowService();
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        Assert.True((await manager.RestoreForShutdownAsync()).Succeeded);
        Assert.False(manager.SwitchTo(2).Succeeded);
        manager.CancelPreparedShutdown();
        Assert.True(manager.SwitchTo(2).Succeeded);
        Assert.True((await manager.RestoreForShutdownAsync()).Succeeded);
    }

    [Fact]
    public void ReentrantReadersSeeCommittedSnapshotWithoutRecapturingDuringTransition()
    {
        var service = new TestWindowService();
        service.Windows[(IntPtr)1] = Window(20, 30);
        service.Windows[(IntPtr)2] = Window(21, 31);
        var manager = new WorkspaceManager(service);
        var committed = manager.CaptureCurrentWorkspaceSnapshot();
        var initialCaptures = service.CaptureCount;
        var observed = new List<WorkspaceOperationSnapshot>();
        var currentHandles = new List<IntPtr[]>();
        service.AfterVisibilityChange = () =>
        {
            observed.Add(manager.CaptureCurrentWorkspaceSnapshot("reentrant"));
            currentHandles.Add(manager.GetCurrentWorkspaceWindows().ToArray());
            Assert.True(manager.IsTransitionPending);
        };

        Assert.True(manager.SwitchTo(2).Succeeded);
        Assert.Equal(2, observed.Count);
        Assert.All(observed, snapshot => Assert.Same(committed, snapshot));
        Assert.All(currentHandles, handles => Assert.Equal(new[] { (IntPtr)1, (IntPtr)2 }, handles.OrderBy(handle => handle.ToInt64())));
        Assert.Equal(initialCaptures + 1, service.CaptureCount);
    }

    [Fact]
    public void SwitchingHidesWindowsWhoseTitlesChangedAfterCapture()
    {
        var service = new TestWindowService { ChangeTitleOnIdentityCheck = true };
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);

        Assert.True(manager.SwitchTo(2).Succeeded);
        Assert.False(service.Windows[(IntPtr)1].IsVisible);
        Assert.True(manager.SwitchTo(1).Succeeded);
        Assert.True(service.Windows[(IntPtr)1].IsVisible);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void FailedHideRollsBackEarlierWindowsEvenWhenTitlesChange(bool throws, bool afterHide)
    {
        var service = new TestWindowService
        {
            ChangeTitleOnIdentityCheck = true,
            RejectHideAfter = 1,
            ThrowOnRejectedHide = throws,
            ThrowAfterRejectedHide = afterHide
        };
        service.Windows[(IntPtr)1] = Window(20, 30);
        service.Windows[(IntPtr)2] = Window(21, 31);
        var manager = new WorkspaceManager(service);

        Assert.False(manager.SwitchTo(2).Succeeded);
        Assert.Equal(1, manager.CurrentWorkspace);
        Assert.All(service.Windows.Values, window => Assert.True(window.IsVisible));
        Assert.Equal(afterHide ? 4 : 2, service.VisibilityChanges.Count);
        var hiddenHandles = service.VisibilityChanges.Where(change => !change.Visible).Select(change => change.Handle).ToArray();
        Assert.Equal(afterHide ? 2 : 1, hiddenHandles.Length);
        foreach (var handle in hiddenHandles)
        {
            var hideIndex = service.VisibilityChanges.FindIndex(change => change.Handle == handle && !change.Visible);
            Assert.Contains(service.VisibilityChanges.Skip(hideIndex + 1), change => change.Handle == handle && change.Visible);
        }
    }

    [Fact]
    public void SwitchingDoesNotHideAReplacementForThePreviousWindow()
    {
        var service = new TestWindowService();
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        manager.Refresh();
        service.Windows[(IntPtr)1] = Window(21, 31);

        Assert.True(manager.SwitchTo(2).Succeeded);
        Assert.Empty(service.VisibilityChanges);
        Assert.True(service.Windows[(IntPtr)1].IsVisible);
        Assert.Contains((IntPtr)1, manager.GetAllWorkspaceWindows()[2]);
        Assert.DoesNotContain((IntPtr)1, manager.GetAllWorkspaceWindows()[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnexpectedFailureAfterHidingRestoresAllAffectedWindows(bool afterNativeHide)
    {
        var service = new TestWindowService
        {
            ThrowOnIdentityAfterHide = !afterNativeHide,
            ThrowAfterSecondHide = afterNativeHide
        };
        service.Windows[(IntPtr)1] = Window(20, 30);
        service.Windows[(IntPtr)2] = Window(21, 31);
        var manager = new WorkspaceManager(service);

        Assert.False(manager.SwitchTo(2).Succeeded);
        Assert.Equal(1, manager.CurrentWorkspace);
        Assert.All(service.Windows.Values, window => Assert.True(window.IsVisible));
        manager.RestoreHiddenWindows();
        Assert.All(service.Windows.Values, window => Assert.True(window.IsVisible));
    }

    [Fact]
    public async Task RollbackPreservesOperabilityOfPreviouslyHiddenWindows()
    {
        var service = new TestWindowService();
        var manager = new WorkspaceManager(service);
        Assert.True(manager.SwitchTo(2).Succeeded);
        service.Windows[(IntPtr)1] = Window(20, 30);
        service.Windows[(IntPtr)2] = Window(21, 31);
        manager.Refresh();
        Assert.True(manager.SwitchTo(1).Succeeded);
        service.RejectShowAfter = 1;

        Assert.False(manager.SwitchTo(2).Succeeded);
        service.RejectShowAfter = null;
        manager.RestoreHiddenWindows();
        var committed = await ReadCommittedWhileBusy(manager);
        Assert.Equal(2, committed.WindowsByWorkspace[2].Count);
        Assert.All(committed.WindowsByWorkspace[2], window =>
        {
            Assert.True(window.IsVisible);
            Assert.True(window.IsOperable);
        });
    }

    [Fact]
    public async Task FailedHideAndRestorePublishObservedHiddenWindow()
    {
        var service = new TestWindowService { ThrowAfterFirstHide = true, RejectShowAfter = 0 };
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);

        Assert.False(manager.SwitchTo(2).Succeeded);
        var committed = await ReadCommittedWhileBusy(manager);
        var window = Assert.Single(committed.CurrentWindows);
        Assert.False(window.IsVisible);
        Assert.False(window.IsOperable);

        service.RejectShowAfter = null;
        Assert.True(manager.SwitchTo(1).Succeeded);
        var restored = Assert.Single((await ReadCommittedWhileBusy(manager)).CurrentWindows);
        Assert.True(restored.IsVisible);
        Assert.True(restored.IsOperable);
    }

    [Fact]
    public async Task FailedShowAndRehidePublishObservedVisibleWindow()
    {
        var service = new TestWindowService();
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        Assert.True(manager.SwitchTo(2).Succeeded);
        service.Windows[(IntPtr)2] = Window(21, 31);
        manager.Refresh();
        service.ThrowAfterShowForHandle = (IntPtr)1;

        Assert.False(manager.SwitchTo(1).Succeeded);
        var committed = await ReadCommittedWhileBusy(manager);
        Assert.Equal(2, committed.CurrentWorkspace);
        var shown = Assert.Single(committed.WindowsByWorkspace[1]);
        Assert.True(shown.IsVisible);
        Assert.True(shown.IsOperable);
        Assert.True(Assert.Single(committed.CurrentWindows).IsVisible);

        service.ThrowAfterShowForHandle = null;
        service.RejectHideAfterShowFailure = false;
        manager.RestoreHiddenWindows();
        Assert.True(service.Windows[(IntPtr)1].IsVisible);
    }

    [Fact]
    public void SwitchingToCurrentWorkspaceRetriesFailedRestoration()
    {
        var service = new TestWindowService { RejectHideAfter = 1, RejectShowAfter = 0 };
        service.Windows[(IntPtr)1] = Window(20, 30);
        service.Windows[(IntPtr)2] = Window(21, 31);
        var manager = new WorkspaceManager(service);

        Assert.False(manager.SwitchTo(2).Succeeded);
        Assert.Equal(1, manager.CurrentWorkspace);
        Assert.Single(service.Windows.Values, window => !window.IsVisible);
        Assert.False(manager.SwitchTo(1).Succeeded);

        service.RejectShowAfter = null;
        Assert.True(manager.SwitchTo(1).Succeeded);
        Assert.All(service.Windows.Values, window => Assert.True(window.IsVisible));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedMoveCompensatesForAnUncertainHide(bool rejectRestore)
    {
        var service = new TestWindowService
        {
            ForegroundWindow = (IntPtr)1,
            ThrowAfterFirstHide = true,
            RejectShowAfter = rejectRestore ? 0 : null
        };
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);

        Assert.False(manager.MoveForegroundTo(2).Succeeded);
        Assert.Contains((IntPtr)1, manager.GetAllWorkspaceWindows()[1]);
        Assert.Empty(manager.GetAllWorkspaceWindows()[2]);
        Assert.Equal(!rejectRestore, service.Windows[(IntPtr)1].IsVisible);
        if (rejectRestore)
        {
            Assert.False(manager.SwitchTo(1).Succeeded);
            service.RejectShowAfter = null;
            Assert.True(manager.SwitchTo(1).Succeeded);
            Assert.True(service.Windows[(IntPtr)1].IsVisible);
        }
    }

    [Fact]
    public void RestoresOnlyItsOwnHiddenWindowsWhenEndingTheSession()
    {
        var service = new TestWindowService();
        service.Windows[(IntPtr)1] = Window(20, 30);
        service.Windows[(IntPtr)2] = Window(21, 31);
        var manager = new WorkspaceManager(service);
        manager.Refresh();
        service.Windows[(IntPtr)2] = Window(21, 31, visible: false);
        Assert.True(manager.SwitchTo(2).Succeeded);
        service.Windows[(IntPtr)1] = service.Windows[(IntPtr)1] with { Title = "New title" };

        manager.RestoreHiddenWindows();
        manager.RestoreHiddenWindows();

        Assert.Equal(new[] { ((IntPtr)1, false), ((IntPtr)1, true) }, service.VisibilityChanges);
        Assert.True(service.Windows[(IntPtr)1].IsVisible);
        Assert.False(service.Windows[(IntPtr)2].IsVisible);
    }

    [Theory]
    [InlineData(22u, 30u)]
    [InlineData(20u, 32u)]
    public void ReusedHandleDoesNotInheritWorkspaceOrRestoration(uint processId, uint threadId)
    {
        var service = new TestWindowService();
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        Assert.True(manager.SwitchTo(2).Succeeded);
        service.Windows[(IntPtr)1] = Window(processId, threadId);
        manager.Refresh();
        manager.RestoreHiddenWindows();

        Assert.DoesNotContain((IntPtr)1, manager.GetAllWorkspaceWindows()[1]);
        Assert.Contains((IntPtr)1, manager.GetAllWorkspaceWindows()[2]);
        Assert.Equal(new[] { ((IntPtr)1, false) }, service.VisibilityChanges);
    }

    [Fact]
    public void RejectsMovingUnmanagedWindowOrFailedVisibilityRequest()
    {
        var service = new TestWindowService();
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        service.ForegroundWindow = (IntPtr)2;
        Assert.False(manager.MoveForegroundTo(2).Succeeded);
        Assert.Empty(manager.GetAllWorkspaceWindows()[2]);

        service.ForegroundWindow = (IntPtr)1;
        service.AllowVisibilityChanges = false;
        Assert.False(manager.MoveForegroundTo(2).Succeeded);
        Assert.Contains((IntPtr)1, manager.GetCurrentWorkspaceWindows());
        Assert.Empty(manager.GetAllWorkspaceWindows()[2]);
    }

    [Fact]
    public void FailedWorkspaceTransitionRestoresWindowsAndReportsFailure()
    {
        var service = new TestWindowService();
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        Assert.True(manager.SwitchTo(2).Succeeded);
        service.Windows[(IntPtr)2] = Window(21, 31);
        manager.Refresh();
        service.RejectedVisibility = ((IntPtr)1, true);

        var result = manager.SwitchTo(1);

        Assert.False(result.Succeeded);
        Assert.Equal(2, manager.CurrentWorkspace);
        Assert.True(service.Windows[(IntPtr)2].IsVisible);
        Assert.False(service.Windows[(IntPtr)1].IsVisible);
        service.RejectedVisibility = null;
        manager.RestoreHiddenWindows();
        Assert.True(service.Windows[(IntPtr)1].IsVisible);
    }

    [Fact]
    public async Task PendingTransitionKeepsPreviousSnapshotAndRejectsConcurrentChanges()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var service = new TestWindowService { VisibilityEntered = entered, VisibilityRelease = release };
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        manager.Refresh();

        var transition = manager.SwitchToAsync(2);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            Assert.True(manager.IsTransitionPending);
            Assert.Contains((IntPtr)1, manager.GetCurrentWorkspaceWindows());
            Assert.False((await manager.SwitchToAsync(3)).Succeeded);
            Assert.Equal(1, manager.CaptureCurrentWorkspaceSnapshot().CurrentWorkspace);
        }
        finally { release.Set(); }

        Assert.True((await transition.WaitAsync(TimeSpan.FromSeconds(5))).Succeeded);
        Assert.False(manager.IsTransitionPending);
        Assert.Equal(2, manager.CurrentWorkspace);
    }

    [Fact]
    public async Task ShutdownWaitsForPendingTransitionBeforeRestoringWindows()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var service = new TestWindowService { VisibilityEntered = entered, VisibilityRelease = release };
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        manager.Refresh();
        var transition = manager.SwitchToAsync(2);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        var shutdown = manager.RestoreForShutdownAsync();
        try
        {
            Assert.False(shutdown.IsCompleted);
            Assert.False((await manager.SwitchToAsync(3)).Succeeded);
        }
        finally { release.Set(); }

        Assert.True((await transition.WaitAsync(TimeSpan.FromSeconds(5))).Succeeded);
        Assert.True((await shutdown.WaitAsync(TimeSpan.FromSeconds(5))).Succeeded);
        Assert.True(service.Windows[(IntPtr)1].IsVisible);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedShutdownAllowsOperationsAndRetry(bool throws)
    {
        var service = new TestWindowService();
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        Assert.True((await manager.SwitchToAsync(2)).Succeeded);
        service.RejectedVisibility = ((IntPtr)1, true);
        service.ThrowOnVisibility = throws;
        Assert.False((await manager.RestoreForShutdownAsync()).Succeeded);
        Assert.False(service.Windows[(IntPtr)1].IsVisible);
        Assert.True((await manager.RunWindowOperationAsync(() => WindowOperationResult.Success())).Succeeded);
        service.RejectedVisibility = null;
        service.ThrowOnVisibility = false;
        Assert.True((await manager.RestoreForShutdownAsync()).Succeeded);
        Assert.True(service.Windows[(IntPtr)1].IsVisible);
    }

    [Fact]
    public async Task ShutdownKeepsOwnershipUntilLateNativeRestoreCompletes()
    {
        var service = new TestWindowService();
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        Assert.True((await manager.SwitchToAsync(2)).Succeeded);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        service.RestoreEntered = entered;
        service.RestoreRelease = release;
        var shutdown = manager.RestoreForShutdownAsync();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            Assert.False((await manager.RestoreForShutdownAsync()).Succeeded);
            Assert.False((await manager.SwitchToAsync(3)).Succeeded);
            Assert.False(shutdown.IsCompleted);
        }
        finally { release.Set(); }
        Assert.True((await shutdown.WaitAsync(TimeSpan.FromSeconds(5))).Succeeded);
    }

    [Fact]
    public async Task CommittedWorkspaceIsVisibleWhileNextOperationIsPending()
    {
        var service = new TestWindowService();
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        Assert.True((await manager.SwitchToAsync(2)).Succeeded);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var operation = manager.RunWindowOperationAsync(() =>
        {
            entered.Set();
            release.Wait();
            return WindowOperationResult.Success();
        });
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            Assert.Equal(2, manager.CurrentWorkspace);
            var snapshot = manager.CaptureCurrentWorkspaceSnapshot();
            Assert.Equal(2, snapshot.CurrentWorkspace);
            Assert.Contains(snapshot.WindowsByWorkspace[1], window => window.Handle == (IntPtr)1);
            Assert.Empty(snapshot.CurrentWindows);
        }
        finally { release.Set(); }
        Assert.True((await operation.WaitAsync(TimeSpan.FromSeconds(5))).Succeeded);
    }

    [Fact]
    public async Task MoveAndRollbackPublishConfirmedAssignments()
    {
        var service = new TestWindowService { ForegroundWindow = (IntPtr)1 };
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        manager.Refresh();
        Assert.True((await manager.MoveForegroundToAsync(2)).Succeeded);
        var moved = manager.CaptureCurrentWorkspaceSnapshot();
        Assert.Contains(moved.WindowsByWorkspace[2], window => window.Handle == (IntPtr)1);
        Assert.Empty(moved.CurrentWindows);

        service.Windows[(IntPtr)2] = Window(21, 31);
        manager.Refresh();
        service.RejectedVisibility = ((IntPtr)1, true);
        Assert.False((await manager.SwitchToAsync(2)).Succeeded);
        var rolledBack = manager.CaptureCurrentWorkspaceSnapshot();
        Assert.Equal(1, rolledBack.CurrentWorkspace);
        Assert.Contains(rolledBack.CurrentWindows, window => window.Handle == (IntPtr)2 && window.IsVisible);
        Assert.Contains(rolledBack.WindowsByWorkspace[2], window => window.Handle == (IntPtr)1 && !window.IsVisible);
    }

    [Fact]
    public async Task ShowingMinimizedWindowPreservesItsOriginalEligibility()
    {
        var service = new TestWindowService();
        service.Windows[(IntPtr)1] = Window(20, 30) with { IsMinimized = true };
        var manager = new WorkspaceManager(service);
        Assert.True(manager.SwitchTo(2).Succeeded);
        var hidden = await ReadCommittedWhileBusy(manager);
        var hiddenWindow = Assert.Single(hidden.WindowsByWorkspace[1]);
        Assert.False(hiddenWindow.IsVisible);
        Assert.False(hiddenWindow.IsOperable);

        Assert.True(manager.SwitchTo(1).Succeeded);
        var shown = await ReadCommittedWhileBusy(manager);
        var shownWindow = Assert.Single(shown.CurrentWindows);
        Assert.True(shownWindow.IsMinimized);
        Assert.True(shownWindow.IsVisible);
        Assert.True(shownWindow.IsOperable);
    }

    [Fact]
    public async Task SynchronousSwitchAndMovePublishBeforeTheNextAsyncOperation()
    {
        var service = new TestWindowService { ForegroundWindow = (IntPtr)1 };
        service.Windows[(IntPtr)1] = Window(20, 30);
        var manager = new WorkspaceManager(service);
        manager.Refresh();
        Assert.True(manager.SwitchTo(2).Succeeded);
        var switched = await ReadCommittedWhileBusy(manager);
        Assert.Equal(2, switched.CurrentWorkspace);
        Assert.Contains(switched.WindowsByWorkspace[1], window => window.Handle == (IntPtr)1);

        Assert.True(manager.SwitchTo(1).Succeeded);
        Assert.True(manager.MoveForegroundTo(2).Succeeded);
        var moved = await ReadCommittedWhileBusy(manager);
        Assert.Equal(1, moved.CurrentWorkspace);
        Assert.Empty(moved.CurrentWindows);
        Assert.Contains(moved.WindowsByWorkspace[2], window => window.Handle == (IntPtr)1);
    }

    private static async Task<WorkspaceOperationSnapshot> ReadCommittedWhileBusy(WorkspaceManager manager)
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var operation = manager.RunWindowOperationAsync(() =>
        {
            entered.Set();
            release.Wait();
            return WindowOperationResult.Success();
        });
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            return manager.CaptureCurrentWorkspaceSnapshot();
        }
        finally
        {
            release.Set();
            Assert.True((await operation.WaitAsync(TimeSpan.FromSeconds(5))).Succeeded);
        }
    }

    [Fact]
    public void MinimizedEntryCannotRestoreWindowReusingItsHandle()
    {
        var service = new TestWindowService();
        service.Windows[(IntPtr)1] = Window(20, 30) with { IsMinimized = true };
        var manager = new WorkspaceManager(service);
        var minimized = new MinimizedWindowService(manager, service);
        var selected = Assert.Single(minimized.GetCurrentState().Items);
        service.Windows[(IntPtr)1] = Window(21, 31) with { IsMinimized = true };

        Assert.Equal(WorkspaceFocusFailure.InvalidWindow, minimized.RestoreAndFocus(selected).Failure);
        Assert.Equal(IntPtr.Zero, service.LastFocused);
    }

    private static WorkspaceWindowMetadata Window(uint processId, uint threadId, bool visible = true) =>
        new(true, visible, false, "Application", visible, processId, threadId);

    private sealed class TestWindowService : IWorkspaceWindowService
    {
        public Dictionary<IntPtr, WorkspaceWindowMetadata> Windows { get; } = new();
        public List<(IntPtr Handle, bool Visible)> VisibilityChanges { get; } = new();
        public IntPtr ForegroundWindow { get; set; }
        public IntPtr LastFocused { get; private set; }
        public bool AllowVisibilityChanges { get; set; } = true;
        public bool OwnsVisibility { get; set; } = true;
        public int CaptureCount { get; private set; }
        public Action? AfterVisibilityChange { get; set; }
        public (IntPtr Handle, bool Visible)? RejectedVisibility { get; set; }
        public bool ThrowOnVisibility { get; set; }
        public bool ChangeTitleOnIdentityCheck { get; set; }
        public int? RejectHideAfter { get; set; }
        public bool ThrowOnRejectedHide { get; set; }
        public bool ThrowAfterRejectedHide { get; set; }
        public bool ThrowOnIdentityAfterHide { get; set; }
        public bool ThrowAfterSecondHide { get; set; }
        public bool ThrowAfterFirstHide { get; set; }
        public IntPtr? ThrowAfterShowForHandle { get; set; }
        public bool RejectHideAfterShowFailure { get; set; }
        public int? RejectShowAfter { get; set; }
        public ManualResetEventSlim? RestoreEntered { get; set; }
        public ManualResetEventSlim? RestoreRelease { get; set; }
        public ManualResetEventSlim? VisibilityEntered { get; init; }
        public ManualResetEventSlim? VisibilityRelease { get; init; }

        public bool WindowExists(IntPtr handle) => Windows.ContainsKey(handle);
        public bool IsVisibilityOwned(WorkspaceWindowSnapshot snapshot) => OwnsVisibility;
        public IReadOnlyList<IntPtr> GetVisibleTopLevelWindows()
        {
            CaptureCount++;
            return Windows.Where(pair => pair.Value.IsOperable && pair.Value.IsVisible).Select(pair => pair.Key).ToArray();
        }
        public string GetWindowTitle(IntPtr handle) => GetWindowMetadata(handle).Title;
        public WorkspaceWindowMetadata GetWindowMetadata(IntPtr handle) => Windows.GetValueOrDefault(handle);
        public IntPtr GetForegroundWindow() => ForegroundWindow;
        public bool RevalidateWindowIdentity(WorkspaceWindowSnapshot snapshot)
        {
            if (ThrowOnIdentityAfterHide && VisibilityChanges.Any(change => !change.Visible))
            {
                ThrowOnIdentityAfterHide = false;
                throw new IOException("simulated identity failure");
            }
            if (!Windows.TryGetValue(snapshot.Handle, out var metadata)) return false;
            if (ChangeTitleOnIdentityCheck)
            {
                metadata = metadata with { Title = "Changed title" };
                Windows[snapshot.Handle] = metadata;
            }
            return snapshot.HasSameIdentity(new WorkspaceWindowSnapshot(snapshot.Handle, metadata));
        }
        public bool RevalidateWindow(WorkspaceWindowSnapshot snapshot) =>
            RevalidateWindowIdentity(snapshot) && Windows[snapshot.Handle].Title == snapshot.Title;
        public bool TrySetVisible(WorkspaceWindowSnapshot snapshot, bool visible)
        {
            if (!visible && RejectHideAfterShowFailure && snapshot.Handle == ThrowAfterShowForHandle) return false;
            if (visible && RejectShowAfter is int showLimit && VisibilityChanges.Count(change => change.Visible) >= showLimit)
                return false;
            if (visible) { RestoreEntered?.Set(); RestoreRelease?.Wait(); }
            if (ThrowOnVisibility && visible) throw new IOException("simulated restore failure");
            VisibilityEntered?.Set();
            VisibilityRelease?.Wait();
            if (!visible && RejectHideAfter is int limit && VisibilityChanges.Count(change => !change.Visible) >= limit)
            {
                if (ThrowOnRejectedHide)
                {
                    if (ThrowAfterRejectedHide) SetVisible(snapshot.Handle, false);
                    throw new IOException("simulated hide failure");
                }
                return false;
            }
            if (!AllowVisibilityChanges || RejectedVisibility == (snapshot.Handle, visible) || !RevalidateWindowIdentity(snapshot)) return false;
            SetVisible(snapshot.Handle, visible);
            AfterVisibilityChange?.Invoke();
            if (visible && snapshot.Handle == ThrowAfterShowForHandle)
            {
                RejectHideAfterShowFailure = true;
                throw new IOException("simulated failure after native show");
            }
            if (!visible && ThrowAfterFirstHide)
            {
                ThrowAfterFirstHide = false;
                throw new IOException("simulated failure after native hide");
            }
            if (!visible && ThrowAfterSecondHide && VisibilityChanges.Count(change => !change.Visible) == 2)
            {
                ThrowAfterSecondHide = false;
                throw new IOException("simulated failure after native hide");
            }
            return true;
        }

        public void SetVisible(IntPtr handle, bool visible)
        {
            VisibilityChanges.Add((handle, visible));
            Windows[handle] = Windows[handle] with { IsVisible = visible, IsOperable = visible };
        }

        public WorkspaceFocusResult Focus(IntPtr handle)
        {
            LastFocused = handle;
            return WorkspaceFocusResult.Success();
        }
    }
}
