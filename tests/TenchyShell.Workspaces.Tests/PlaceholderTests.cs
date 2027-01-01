using Xunit;
using TenchyShell.Core.Windows;
using TenchyShell.Win32;
using TenchyShell.Workspaces;

namespace TenchyShell.Workspaces.Tests;

public sealed class PlaceholderTests
{
    [Fact]
    public void TestProjectIsConfigured()
    {
        Assert.True(true);
    }

    [Fact]
    public void HotkeyParserSupportsLauncherCombination()
    {
        var parsed = HotkeyParser.TryParse("Ctrl+Alt+Space", out var combination, out var error);

        Assert.True(parsed, error);
        Assert.NotEqual(0u, combination.Modifiers);
        Assert.Equal(0x20u, combination.VirtualKey);
    }

    [Fact]
    public void HotkeyParserSupportsTabForWindowSwitcher()
    {
        var parsed = HotkeyParser.TryParse("Tab", out var combination, out var error);

        Assert.True(parsed, error);
        Assert.Equal(0x09u, combination.VirtualKey);
    }

    [Fact]
    public void WindowSwitcherStateCyclesForwardAndBackward()
    {
        var state = new WindowSwitcherState(new[]
        {
            new WindowSwitcherItem((IntPtr)101, "Notepad"),
            new WindowSwitcherItem((IntPtr)202, "WezTerm")
        });

        Assert.Equal((IntPtr)101, state.SelectedItem?.Handle);
        state.Move();
        Assert.Equal((IntPtr)202, state.SelectedItem?.Handle);
        state.Move();
        Assert.Equal((IntPtr)101, state.SelectedItem?.Handle);
        state.Move(backwards: true);
        Assert.Equal((IntPtr)202, state.SelectedItem?.Handle);
    }

    [Fact]
    public void WindowSwitcherStartsFromThePreviouslyFocusedWindow()
    {
        var state = new WindowSwitcherState(new[]
        {
            new WindowSwitcherItem((IntPtr)10, "First"),
            new WindowSwitcherItem((IntPtr)20, "Focused"),
            new WindowSwitcherItem((IntPtr)30, "Last")
        }, (IntPtr)20);
        Assert.Equal(new[] { (IntPtr)20, (IntPtr)10, (IntPtr)30 }, state.Items.Select(item => item.Handle));
        Assert.Equal((IntPtr)20, state.SelectedItem?.Handle);
        state.Move();
        Assert.Equal((IntPtr)10, state.SelectedItem?.Handle);
        state.Move(backwards: true);
        Assert.Equal((IntPtr)20, state.SelectedItem?.Handle);
        state.Move(backwards: true);
        Assert.Equal((IntPtr)30, state.SelectedItem?.Handle);
    }

    [Fact]
    public void WindowSwitcherStateScrollsWhenSelectionPassesVisibleRows()
    {
        var state = new WindowSwitcherState(Enumerable.Range(1, 10)
            .Select(index => new WindowSwitcherItem((IntPtr)index, $"Window {index}")));

        for (var index = 0; index < 5; index++)
        {
            state.Move(visibleItemCount: 3);
        }

        Assert.Equal(5, state.SelectedIndex);
        Assert.Equal(3, state.FirstVisibleIndex);
        Assert.InRange(state.SelectedIndex, state.FirstVisibleIndex, state.FirstVisibleIndex + 2);
    }

    [Fact]
    public void WindowSwitcherStateScrollsBackWhenSelectionMovesToPreviousRows()
    {
        var state = new WindowSwitcherState(Enumerable.Range(1, 10)
            .Select(index => new WindowSwitcherItem((IntPtr)index, $"Window {index}")));

        state.SelectLast(visibleItemCount: 3);
        state.Move(backwards: true, visibleItemCount: 3);

        Assert.Equal(8, state.SelectedIndex);
        Assert.Equal(7, state.FirstVisibleIndex);
        Assert.InRange(state.SelectedIndex, state.FirstVisibleIndex, state.FirstVisibleIndex + 2);
    }

    [Fact]
    public void WindowSwitcherStateSupportsPageAndBoundaryNavigation()
    {
        var state = new WindowSwitcherState(Enumerable.Range(1, 10)
            .Select(index => new WindowSwitcherItem((IntPtr)index, $"Window {index}")));

        state.MovePage(backwards: false, visibleItemCount: 3);
        Assert.Equal(3, state.SelectedIndex);
        state.SelectLast(visibleItemCount: 3);
        Assert.Equal(7, state.FirstVisibleIndex);
        state.SelectFirst(visibleItemCount: 3);
        Assert.Equal(0, state.FirstVisibleIndex);
        Assert.Equal(0, state.SelectedIndex);
    }

    [Fact]
    public void WindowSwitcherStateRemovesInvalidUntitledAndDuplicateItems()
    {
        var state = new WindowSwitcherState(new[]
        {
            new WindowSwitcherItem(IntPtr.Zero, "Invalid"),
            new WindowSwitcherItem((IntPtr)100, string.Empty),
            new WindowSwitcherItem((IntPtr)200, "   "),
            new WindowSwitcherItem((IntPtr)101, "First"),
            new WindowSwitcherItem((IntPtr)101, "Duplicate")
        });

        Assert.Single(state.Items);
        Assert.Equal("First", state.SelectedItem?.Title);
    }

    [Fact]
    public void FocusRestrictionCacheRemembersOnlyAccessDeniedAndMarksTheSameWindow()
    {
        var cache = new WindowFocusRestrictionCache();
        cache.Remember((IntPtr)101, "Administrador de tareas", WorkspaceFocusFailure.WindowsRejected);
        cache.Remember((IntPtr)202, "Administrador de tareas", WorkspaceFocusFailure.AccessDenied);

        Assert.False(cache.IsRestricted((IntPtr)101, "Administrador de tareas"));
        Assert.True(cache.IsRestricted((IntPtr)202, "Administrador de tareas"));
    }

    [Fact]
    public void FocusRestrictionCacheDropsAnAbsentOrReusedWindowHandle()
    {
        var cache = new WindowFocusRestrictionCache();
        cache.Remember((IntPtr)202, "Administrador de tareas", WorkspaceFocusFailure.AccessDenied);

        cache.Reconcile(new[] { new WindowSwitcherItem((IntPtr)202, "Otra ventana") });

        Assert.False(cache.IsRestricted((IntPtr)202, "Otra ventana"));
    }

    [Fact]
    public void HotkeyParserRejectsMissingModifier()
    {
        var parsed = HotkeyParser.TryParse("Space", out _, out var error);

        Assert.False(parsed);
        Assert.Contains("modificadores", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HotkeyParserSupportsFunctionKeyWithoutModifier()
    {
        var parsed = HotkeyParser.TryParse("F12", out var combination, out var error);

        Assert.True(parsed, error);
        Assert.Equal(0x7Bu, combination.VirtualKey);
    }

    [Fact]
    public void HotkeyParserSupportsModifiedFunctionKeys()
    {
        var parsed = HotkeyParser.TryParse("Ctrl+F12", out var combination, out var error);

        Assert.True(parsed, error);
        Assert.Equal(0x7Bu, combination.VirtualKey);
    }

    [Fact]
    public void HotkeyParserSupportsArrowKeys()
    {
        var parsed = HotkeyParser.TryParse("Ctrl+Alt+Left", out var combination, out var error);

        Assert.True(parsed, error);
        Assert.Equal(0x25u, combination.VirtualKey);
    }

    [Fact]
    public void HotkeyParserSupportsLayoutCombination()
    {
        var parsed = HotkeyParser.TryParse("Ctrl+Win+1", out var combination, out var error);

        Assert.True(parsed, error);
        Assert.NotEqual(0u, combination.Modifiers);
        Assert.Equal((uint)'1', combination.VirtualKey);
    }

    [Fact]
    public void WindowServiceRejectsAnInvalidForegroundWindow()
    {
        var service = new WindowService(new FakeWindowNativeApi { ForegroundWindow = IntPtr.Zero }, currentProcessId: 10);

        var result = service.CloseActiveWindow();

        Assert.False(result.Succeeded);
        Assert.Contains("válida", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WindowServiceDoesNotCloseTenchyShellWindows()
    {
        var nativeApi = new FakeWindowNativeApi { ForegroundWindow = (IntPtr)123, ProcessId = 10 };
        var service = new WindowService(nativeApi, currentProcessId: 10);

        var result = service.CloseActiveWindow();

        Assert.False(result.Succeeded);
        Assert.False(nativeApi.CloseRequested);
    }

    [Fact]
    public void WindowServicePostsCloseMessageToAnotherProcess()
    {
        var nativeApi = new FakeWindowNativeApi { ForegroundWindow = (IntPtr)123, ProcessId = 20 };
        var service = new WindowService(nativeApi, currentProcessId: 10);

        var result = service.CloseActiveWindow();

        Assert.True(result.Succeeded, result.Error);
        Assert.True(nativeApi.CloseRequested);
    }

    [Fact]
    public void WindowServiceGetsTheWindowUnderThePointerInsteadOfTheForegroundWindow()
    {
        var nativeApi = new FakeWindowNativeApi
        {
            ForegroundWindow = (IntPtr)111,
            PointWindow = (IntPtr)222,
            ProcessId = 20
        };
        var service = new WindowService(nativeApi, currentProcessId: 10);

        var found = service.TryGetWindowAtPoint(500, 300, out var windowHandle, out var error);

        Assert.True(found, error);
        Assert.Equal((IntPtr)222, windowHandle);
    }

    [Fact]
    public void WorkspaceManagerSwitchesVisibilityAndFocus()
    {
        var windowService = new FakeWorkspaceWindowService
        {
            VisibleWindows = new[] { (IntPtr)101, (IntPtr)202 }
        };
        var manager = new WorkspaceManager(windowService);

        var result = manager.SwitchTo(2);

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains((IntPtr)101, windowService.HiddenWindows);
        Assert.Contains((IntPtr)202, windowService.HiddenWindows);
        Assert.Equal(2, manager.CurrentWorkspace);

        Assert.True(manager.SwitchTo(1).Succeeded);
        Assert.Contains((IntPtr)101, windowService.ShownWindows);
        Assert.Contains((IntPtr)202, windowService.ShownWindows);
        Assert.Equal((IntPtr)101, windowService.LastFocusedWindow);
    }

    [Fact]
    public void WorkspaceManagerMovesForegroundWindowToAnotherWorkspace()
    {
        var windowService = new FakeWorkspaceWindowService
        {
            VisibleWindows = new[] { (IntPtr)101 },
            ForegroundWindow = (IntPtr)101
        };
        var manager = new WorkspaceManager(windowService);

        var result = manager.MoveForegroundTo(3);

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains((IntPtr)101, windowService.HiddenWindows);
        Assert.True(manager.SwitchTo(3).Succeeded);
        Assert.Contains((IntPtr)101, windowService.ShownWindows);
    }

    [Fact]
    public void WorkspaceManagerPurgesClosedWindowsWithoutRemovingHiddenLiveWindows()
    {
        var windowService = new FakeWorkspaceWindowService
        {
            VisibleWindows = new[] { (IntPtr)101 },
            ExistingWindows = new HashSet<IntPtr> { (IntPtr)101 }
        };
        var manager = new WorkspaceManager(windowService);

        manager.Refresh();
        Assert.True(manager.SwitchTo(2).Succeeded);

        windowService.VisibleWindows = new[] { (IntPtr)202 };
        windowService.ExistingWindows.Add((IntPtr)202);
        manager.Refresh();
        Assert.Contains((IntPtr)101, manager.GetAllWorkspaceWindows()[1]);
        Assert.Contains((IntPtr)202, manager.GetAllWorkspaceWindows()[2]);

        windowService.ExistingWindows.Remove((IntPtr)101);
        windowService.VisibleWindows = Array.Empty<IntPtr>();
        manager.Refresh();

        Assert.DoesNotContain((IntPtr)101, manager.GetAllWorkspaceWindows().SelectMany(pair => pair.Value));
        Assert.Contains((IntPtr)202, manager.GetAllWorkspaceWindows()[2]);
    }

    [Fact]
    public void WindowServiceMovesActiveWindowAndKeepsItInsideWorkArea()
    {
        var nativeApi = new FakeWindowNativeApi
        {
            ForegroundWindow = (IntPtr)123,
            ProcessId = 20,
            CurrentRect = new WindowRect(100, 100, 500, 400),
            WorkArea = new WindowRect(0, 0, 600, 500)
        };
        var service = new WindowService(nativeApi, currentProcessId: 10);

        var result = service.MoveActiveWindow(1000, 1000);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(new WindowRect(200, 200, 600, 500), nativeApi.LastPosition);
    }

    [Fact]
    public void WindowServiceRestoresAndPlacesActiveWindowInsideRequestedZone()
    {
        var nativeApi = new FakeWindowNativeApi
        {
            ForegroundWindow = (IntPtr)123,
            ProcessId = 20,
            WorkArea = new WindowRect(0, 0, 800, 600)
        };
        var service = new WindowService(nativeApi, currentProcessId: 10);

        var result = service.PlaceActiveWindow(new WindowRect(400, 0, 1000, 600));

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(new WindowRect(200, 0, 800, 600), nativeApi.LastPosition);
        Assert.Equal(9u, nativeApi.LastShowCommand);
        Assert.False(nativeApi.FocusRequested);
    }

    [Fact]
    public void WindowServiceReturnsTheActiveMonitorIdentityAndWorkArea()
    {
        var nativeApi = new FakeWindowNativeApi
        {
            ForegroundWindow = (IntPtr)123,
            ProcessId = 20,
            MonitorId = "\\.\\DISPLAY2",
            IsPrimary = false,
            WorkArea = new WindowRect(-1920, 0, 0, 1080)
        };
        var service = new WindowService(nativeApi, currentProcessId: 10);

        var found = service.TryGetActiveMonitor(out var monitor, out var error);

        Assert.True(found, error);
        Assert.Equal("\\.\\DISPLAY2", monitor.Id);
        Assert.False(monitor.IsPrimary);
        Assert.Equal(new WindowRect(-1920, 0, 0, 1080), monitor.WorkArea);
    }

    [Fact]
    public void WindowServiceUsesTheDestinationMonitorWhenPlacingAcrossMonitors()
    {
        var nativeApi = new FakeWindowNativeApi
        {
            ForegroundWindow = (IntPtr)123,
            ProcessId = 20,
            WorkArea = new WindowRect(0, 0, 1920, 1080),
            PointWorkArea = new WindowRect(-1920, 0, 0, 1080)
        };
        var service = new WindowService(nativeApi, currentProcessId: 10);

        var result = service.PlaceWindow((IntPtr)123, new WindowRect(-1920, 0, -960, 1080));

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(new WindowRect(-1920, 0, -960, 1080), nativeApi.LastPosition);
    }

    [Fact]
    public void WindowServiceMaximizesAndRestoresActiveWindow()
    {
        var nativeApi = new FakeWindowNativeApi { ForegroundWindow = (IntPtr)123, ProcessId = 20 };
        var service = new WindowService(nativeApi, currentProcessId: 10);

        Assert.True(service.MaximizeActiveWindow().Succeeded);
        Assert.True(service.RestoreActiveWindow().Succeeded);
        Assert.True(nativeApi.FocusRequested is false);
        Assert.NotNull(nativeApi.LastShowCommand);
    }

    [Fact]
    public void WindowServiceChecksWindowStateInsteadOfPreviousVisibility()
    {
        var nativeApi = new FakeWindowNativeApi
        {
            ForegroundWindow = (IntPtr)123,
            ProcessId = 20,
            PreviousVisibility = false
        };
        var service = new WindowService(nativeApi, currentProcessId: 10);
        Assert.True(service.MaximizeActiveWindow().Succeeded);
        Assert.True(service.RestoreActiveWindow().Succeeded);

        nativeApi.PreviousVisibility = true;
        nativeApi.ApplyShowCommand = false;
        Assert.False(service.MaximizeActiveWindow().Succeeded);
    }

    private sealed class FakeWorkspaceWindowService : IWorkspaceWindowService
    {
        public IReadOnlyList<IntPtr> VisibleWindows { get; set; } = Array.Empty<IntPtr>();

        public HashSet<IntPtr>? ExistingWindows { get; set; }

        public IntPtr ForegroundWindow { get; set; }

        public List<IntPtr> HiddenWindows { get; } = new();

        public List<IntPtr> ShownWindows { get; } = new();
        private readonly Dictionary<IntPtr, bool> visibility = new();

        public IntPtr LastFocusedWindow { get; private set; }

        public IReadOnlyList<IntPtr> GetVisibleTopLevelWindows() => VisibleWindows;

        public string GetWindowTitle(IntPtr windowHandle) => $"Window {windowHandle}";
        public WorkspaceWindowMetadata GetWindowMetadata(IntPtr handle) =>
            new(WindowExists(handle), visibility.GetValueOrDefault(handle, VisibleWindows.Contains(handle)),
                false, GetWindowTitle(handle), true);

        public bool WindowExists(IntPtr windowHandle) => ExistingWindows?.Contains(windowHandle) ?? windowHandle != IntPtr.Zero;

        public IntPtr GetForegroundWindow() => ForegroundWindow;

        public void SetVisible(IntPtr windowHandle, bool visible)
        {
            visibility[windowHandle] = visible;
            (visible ? ShownWindows : HiddenWindows).Add(windowHandle);
        }

        public WorkspaceFocusResult Focus(IntPtr windowHandle)
        {
            LastFocusedWindow = windowHandle;
            return WorkspaceFocusResult.Success();
        }
    }

    private sealed class FakeWindowNativeApi : IWindowNativeApi
    {
        public IntPtr ForegroundWindow { get; init; }

        public IntPtr PointWindow { get; init; }

        public uint ProcessId { get; init; }

        public string MonitorId { get; init; } = "\\.\\DISPLAY1";

        public bool IsPrimary { get; init; } = true;

        public bool CloseRequested { get; private set; }

        public WindowRect CurrentRect { get; set; } = new(100, 100, 500, 400);

        public WindowRect WorkArea { get; set; } = new(0, 0, 1920, 1080);

        public WindowRect PointWorkArea { get; set; }

        public WindowRect? LastPosition { get; private set; }

        public uint? LastShowCommand { get; private set; }

        public bool FocusRequested { get; private set; }
        public bool PreviousVisibility { get; set; } = true;
        public bool ApplyShowCommand { get; set; } = true;
        public bool Maximized { get; private set; }

        public IntPtr GetForegroundWindow() => ForegroundWindow;

        public IntPtr GetWindowFromPoint(int x, int y) => PointWindow == IntPtr.Zero ? ForegroundWindow : PointWindow;

        public bool IsWindow(IntPtr windowHandle) => windowHandle != IntPtr.Zero;

        public uint GetWindowProcessId(IntPtr windowHandle) => ProcessId;

        public bool PostCloseMessage(IntPtr windowHandle, out int errorCode)
        {
            CloseRequested = true;
            errorCode = 0;
            return true;
        }

        public bool TryGetWindowRect(IntPtr windowHandle, out WindowRect windowRect)
        {
            windowRect = CurrentRect;
            return true;
        }

        public bool TryGetWorkArea(IntPtr windowHandle, out WindowRect workArea)
        {
            workArea = WorkArea;
            return true;
        }

        public bool TryGetMonitor(IntPtr windowHandle, out WindowMonitor monitor)
        {
            monitor = new WindowMonitor(MonitorId, IsPrimary, WorkArea);
            return true;
        }

        public bool TryGetMonitorAtPoint(int x, int y, out WindowMonitor monitor)
        {
            var workArea = PointWorkArea.Width > 0 && PointWorkArea.Height > 0
                ? PointWorkArea
                : WorkArea;
            monitor = new WindowMonitor(MonitorId, IsPrimary, workArea);
            return true;
        }

        public bool SetWindowPosition(IntPtr windowHandle, WindowRect windowRect)
        {
            LastPosition = windowRect;
            CurrentRect = windowRect;
            return true;
        }

        public bool ShowWindow(IntPtr windowHandle, uint command)
        {
            LastShowCommand = command;
            if (ApplyShowCommand) Maximized = command == 3u;
            return PreviousVisibility;
        }

        public bool IsWindowVisible(IntPtr windowHandle) => true;
        public bool IsWindowMaximized(IntPtr windowHandle) => Maximized;
        public bool IsWindowMinimized(IntPtr windowHandle) => false;
        public bool IsWindowHung(IntPtr windowHandle) => false;

        public bool FocusWindow(IntPtr windowHandle)
        {
            FocusRequested = true;
            return true;
        }
    }
}
