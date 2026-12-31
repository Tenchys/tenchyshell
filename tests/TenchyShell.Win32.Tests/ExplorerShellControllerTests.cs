using TenchyShell.Win32;
using TenchyShell.Core.Applications;
using Xunit;

namespace TenchyShell.Win32.Tests;

public sealed class ExplorerShellControllerTests
{
    [Fact]
    public void WorkspaceTrackingAcceptsAnAltTabRepresentativeWithAnOwner()
    {
        var window = CreateWorkspaceWindow(owner: (IntPtr)20, rootOwner: (IntPtr)20, altTabRepresentative: (IntPtr)10);

        var decision = WorkspaceWindowService.DecideWindowTracking(window, currentProcessId: 1);

        Assert.True(decision.Include);
        Assert.Equal("alt_tab_representative", decision.Reason);
    }

    [Fact]
    public void PackagedApplicationActivatorRejectsAnEntryWithoutAppUserModelId()
    {
        var application = new ApplicationEntry(
            "Calculadora",
            ApplicationActivationKind.ShellApplication,
            "shell:AppsFolder\\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App");

        var result = new WindowsPackagedApplicationActivator().Activate(application);

        Assert.False(result.Succeeded);
        Assert.Contains("AppUserModelId", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void PackagedApplicationActivatorRunsNormalLaunchOnDedicatedMtaInProcessContext()
    {
        var platform = new FakeApplicationActivationPlatform(
            new PackagedActivationAttempt(
                0,
                42,
                "Activación aceptada por Windows.",
                PackagedActivationDiagnosticStage.ActivateApplication));
        var activator = new WindowsPackagedApplicationActivator(platform);
        var application = new ApplicationEntry(
            "Calculadora",
            ApplicationActivationKind.ShellApplication,
            "shell:AppsFolder\\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
            "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App");

        var result = activator.Activate(application);

        Assert.True(result.Succeeded);
        Assert.Equal(42, result.ProcessId);
        Assert.Equal(PackagedApplicationActivationContext.InProcess, platform.DedicatedMtaContext);
        Assert.Equal(1, platform.DedicatedMtaCalls);
    }

    [Fact]
    public void PackagedActivationDiagnosticUsesDedicatedMtaAndKeepsAumidOutOfFailureMessage()
    {
        const int hresult = unchecked((int)0x80040900);
        var platform = new FakeApplicationActivationPlatform(PackagedActivationAttempt.Failure(
            hresult,
            "La activación fue rechazada.",
            PackagedActivationDiagnosticStage.CoCreateInstance));
        var activator = new WindowsPackagedApplicationActivator(platform);

        var result = activator.Diagnose("Contoso.Private_8wekyb3d8bbwe!App", PackagedApplicationActivationContext.LocalServer, "Stopped");

        Assert.False(result.Succeeded);
        Assert.Equal(hresult, result.HResult);
        Assert.Equal("0x80040900", result.HResultHex);
        Assert.Equal(PackagedApplicationActivationContext.LocalServer, platform.DedicatedMtaContext);
        Assert.Equal(PackagedActivationDiagnosticStage.CoCreateInstance, result.Stage);
        Assert.Equal(1, platform.DedicatedMtaCalls);
        Assert.DoesNotContain("Contoso.Private_8wekyb3d8bbwe!App", result.Message, StringComparison.Ordinal);
        Assert.True(result.FinishedAt >= result.StartedAt);
    }

    [Fact]
    public void PackagedApplicationActivatorPreservesTimeoutHResultAndComStage()
    {
        var platform = new FakeApplicationActivationPlatform(PackagedActivationAttempt.Timeout(
            "La activación COM no completó dentro de 5 s.",
            PackagedActivationDiagnosticStage.ActivateApplication));
        var activator = new WindowsPackagedApplicationActivator(platform);
        var application = new ApplicationEntry(
            "Calculadora",
            ApplicationActivationKind.ShellApplication,
            "shell:AppsFolder\\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
            "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App");

        var result = activator.Activate(application);

        Assert.False(result.Succeeded);
        Assert.True(result.TimedOut);
        Assert.Equal("0x800705B4", result.HResultHex);
        Assert.Equal(PackagedActivationDiagnosticStage.ActivateApplication, result.Stage);
        Assert.DoesNotContain(application.AppUserModelId!, result.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkspaceTrackingExcludesAnOwnedPopupWhenAnotherWindowRepresentsItInAltTab()
    {
        var window = CreateWorkspaceWindow(owner: (IntPtr)20, rootOwner: (IntPtr)20, altTabRepresentative: (IntPtr)20);

        var decision = WorkspaceWindowService.DecideWindowTracking(window, currentProcessId: 1);

        Assert.False(decision.Include);
        Assert.Equal("owned_or_popup_window", decision.Reason);
    }

    [Fact]
    public void WorkspaceTrackingExcludesToolWindowsBeforeApplyingAltTabRules()
    {
        var window = CreateWorkspaceWindow(extendedStyle: NativeMethods.WS_EX_TOOLWINDOW);

        var decision = WorkspaceWindowService.DecideWindowTracking(window, currentProcessId: 1);

        Assert.False(decision.Include);
        Assert.Equal("tool_window", decision.Reason);
    }

    [Fact]
    public void WorkspaceTrackingExcludesVisibleWindowsWithAnEmptyNativeTitle()
    {
        var window = CreateWorkspaceWindow(title: string.Empty);

        var decision = WorkspaceWindowService.DecideWindowTracking(window, currentProcessId: 1);

        Assert.False(decision.Include);
        Assert.Equal("empty_title", decision.Reason);
    }

    [Fact]
    public void CooperativeExitRequiresTwoSecondsOfAbsence()
    {
        var platform = new FakePlatform(time => time < Seconds(2) ? Sample.Running : Sample.Absent);
        var result = Run(platform);

        Assert.True(result.CanContinueWithoutExplorer, result.Message);
        Assert.False(result.WasForced);
        Assert.True(result.ShellExitRequested);
        Assert.Equal(Seconds(4), platform.MonotonicTime);
        Assert.Equal(1, platform.PostCount);
    }

    [Fact]
    public void CooperativeExitWaitsForResidualWithoutSendingEmptyRequests()
    {
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Running :
            time < Seconds(5) ? Sample.Residual : Sample.Absent);
        var progress = new List<string>();
        var result = Run(platform, reportProgress: progress.Add);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(Seconds(7), platform.MonotonicTime);
        Assert.Contains(progress, entry => entry.Contains("residual", StringComparison.Ordinal));
        Assert.Equal(1, platform.PostCount);
    }

    [Fact]
    public void CooperativeExitRetriesOnlyWhileTheOriginalShellIsPresent()
    {
        var platform = new FakePlatform();
        var result = Run(platform);

        Assert.False(result.Succeeded);
        Assert.Equal(ExplorerShellState.Running, result.State);
        Assert.Equal(Seconds(8), platform.MonotonicTime);
        Assert.Equal(4, platform.PostCount);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void CooperativeExitResendsWhenTheSameShellReappears()
    {
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Running :
            time < Seconds(2) ? Sample.Residual : time < Seconds(4) ? Sample.Running : Sample.Absent);

        Assert.True(Run(platform).Succeeded);
        Assert.Equal(2, platform.PostCount);
    }

    [Fact]
    public void CooperativeExitReportsRejectedMessage()
    {
        var platform = new FakePlatform { PostSucceeds = false, LastError = 5 };
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.Contains("error Win32 5", result.Message, StringComparison.Ordinal);
        Assert.Equal(4, platform.PostCount);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void CooperativeExitRequiresBothDesktopAndTrayToDisappear()
    {
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Running :
            new Sample([42], HasTray: false, HasDesktop: true));
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.Contains("escritorio presente", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void InitiallyAbsentExplorerStillRequiresStablePeriod()
    {
        var platform = new FakePlatform(_ => Sample.Absent);
        var result = Run(platform);

        Assert.True(result.CanContinueWithoutExplorer);
        Assert.False(result.ShellExitRequested);
        Assert.Equal(Seconds(2), platform.MonotonicTime);
        Assert.Equal(0, platform.PostCount);
        Assert.Equal(0, platform.OpenCount);
    }

    [Fact]
    public void InitiallyAbsentExplorerThatAppearsDuringVerificationAborts()
    {
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Absent : Sample.Running);

        Assert.False(Run(platform).Succeeded);
        Assert.Equal(0, platform.PostCount);
    }

    [Fact]
    public void InitiallyResidualExplorerIsNeverForced()
    {
        var platform = new FakePlatform(_ => Sample.Residual);
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.Equal(ExplorerShellState.ResidualProcess, result.State);
        Assert.Equal(0, platform.PostCount);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void InitiallyResidualExplorerCanExitNaturally()
    {
        var platform = new FakePlatform(time => time < Seconds(2) ? Sample.Residual : Sample.Absent);
        var result = Run(platform, allowForce: true);

        Assert.True(result.Succeeded);
        Assert.Equal(Seconds(4), platform.MonotonicTime);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void CurrentSessionStateDistinguishesPartialShellFromFullyRunning()
    {
        var platform = new FakePlatform(_ => new Sample([42], HasTray: true, HasDesktop: false));
        var result = new ExplorerShellController(platform).GetCurrentSessionState();

        Assert.False(result.Succeeded);
        Assert.Equal(ExplorerShellState.ResidualProcess, result.State);
        Assert.Equal(42, result.ProcessId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void CooperativeExitRejectsUnidentifiedOrMultipleInitialProcesses(int count)
    {
        var platform = new FakePlatform(_ => new Sample(Enumerable.Range(40, count).ToArray()));
        var result = Run(platform);

        Assert.False(result.Succeeded);
        Assert.Equal(ExplorerShellState.Ambiguous, result.State);
        Assert.Equal(0, platform.PostCount);
    }

    [Fact]
    public void CooperativeExitRejectsTrayFromAnotherProcess()
    {
        var platform = new FakePlatform(_ => new Sample([42], TrayOwner: 99));
        var result = Run(platform);

        Assert.False(result.Succeeded);
        Assert.Contains("PID 99", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, platform.PostCount);
    }

    [Fact]
    public void CooperativeExitRejectsDesktopFromAnotherProcess()
    {
        var platform = new FakePlatform(_ => new Sample([42], DesktopOwner: 99));
        var result = Run(platform);

        Assert.False(result.Succeeded);
        Assert.Contains("escritorio PID 99", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, platform.PostCount);
    }

    [Fact]
    public void CooperativeExitRejectsRelaunchedExplorerWithoutAVisibleShell()
    {
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Running :
            new Sample([99], HasTray: false, HasDesktop: false));
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.Contains("PID 99", result.Message, StringComparison.Ordinal);
        Assert.Equal(1, platform.PostCount);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void CooperativeExitRejectsAdditionalExplorerProcess()
    {
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Running : new Sample([42, 99]));
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.Equal(ExplorerShellState.Ambiguous, result.State);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void CooperativeExitRequiresVerifiedProcessIdentityBeforePosting()
    {
        var platform = new FakePlatform { FailOpenProcess = true };
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.Equal(ExplorerShellState.Ambiguous, result.State);
        Assert.Equal(0, platform.PostCount);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void CancellationStopsNewCooperativeRequests()
    {
        using var cancellation = new CancellationTokenSource();
        var platform = new FakePlatform { OnDelay = cancellation.Cancel };
        var result = Run(platform, allowForce: true, cancellationToken: cancellation.Token);

        Assert.False(result.Succeeded);
        Assert.Contains("cancelada", result.Message, StringComparison.Ordinal);
        Assert.Equal(1, platform.PostCount);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void DefaultCooperativeExitNeverTerminatesPersistentResidual()
    {
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Running : Sample.Residual);
        var result = Run(platform);

        Assert.False(result.Succeeded);
        Assert.Equal(ExplorerShellState.ResidualProcess, result.State);
        Assert.Equal(1, platform.PostCount);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void AuthorizedFallbackWaitsForExactResidualHandleAndStableAbsence()
    {
        var platform = new FakePlatform();
        platform.Samples = time => time < Seconds(1) ? Sample.Running :
            platform.TerminateCount == 0 || time < Seconds(9) ? Sample.Residual : Sample.Absent;
        var result = Run(platform, allowForce: true);

        Assert.True(result.Succeeded, result.Message);
        Assert.True(result.WasForced);
        Assert.Equal(Seconds(11), platform.MonotonicTime);
        Assert.Equal(1, platform.TerminateCount);
        Assert.Equal(42, platform.TerminatedProcessId);
        Assert.Equal(Seconds(8), platform.TerminatedAt);
    }

    [Fact]
    public void AuthorizedFallbackRequiresStableAbsenceOfBothSurfaces()
    {
        var platform = new FakePlatform(time => time < Seconds(7) ? Sample.Running : Sample.Residual);
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void AuthorizedFallbackRequiresVerifiedPermissionsIdentityAndNoApplicationWindows(
        bool canTerminate, bool validIdentity, bool noApplicationWindows)
    {
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Running : Sample.Residual)
        {
            CanTerminate = canTerminate,
            ValidIdentity = validIdentity,
            NoApplicationWindows = noApplicationWindows
        };
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.False(result.WasForced);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void AuthorizedFallbackRejectsChangedObservationImmediatelyBeforeTermination()
    {
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Running : Sample.Residual);
        platform.OnApplicationWindowQuery = () =>
            platform.Samples = _ => new Sample([99], false, false);
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void NaturalExitDuringFallbackVerificationStillRequiresStableAbsence()
    {
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Running : Sample.Residual);
        platform.OnApplicationWindowQuery = () => platform.Samples = _ => Sample.Absent;
        var result = Run(platform, allowForce: true);

        Assert.True(result.Succeeded, result.Message);
        Assert.False(result.WasForced);
        Assert.Equal(Seconds(10), platform.MonotonicTime);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void RejectedCooperativeRequestNeverAuthorizesForcedExit()
    {
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Running : Sample.Residual)
        {
            PostSucceeds = false
        };
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void AuthorizedFallbackRechecksApplicationWindowsAfterIdentityValidation()
    {
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Running : Sample.Residual);
        var validations = 0;
        platform.OnValidateIdentity = () =>
        {
            if (++validations == 2) platform.NoApplicationWindows = false;
        };
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void CancellationAtFallbackPreventsTerminateProcess()
    {
        using var cancellation = new CancellationTokenSource();
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Running : Sample.Residual);
        var result = Run(platform, allowForce: true, cancellationToken: cancellation.Token,
            reportProgress: message =>
            {
                if (message.Contains("terminación forzada", StringComparison.Ordinal))
                    cancellation.Cancel();
            });

        Assert.False(result.Succeeded);
        Assert.False(result.WasForced);
        Assert.Equal(0, platform.TerminateCount);
    }

    [Fact]
    public void SuccessfulTerminationRequestWithoutSignalTimesOut()
    {
        var platform = new FakePlatform();
        platform.Samples = time => time < Seconds(1) ? Sample.Running :
            platform.TerminateCount == 0 ? Sample.Residual : Sample.Absent;
        platform.ExitSignal = () => false;
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.True(result.WasForced);
        Assert.Equal(Seconds(13), platform.MonotonicTime);
        Assert.Equal(1, platform.TerminateCount);
    }

    [Fact]
    public void TerminationFailureAbortsWithoutAdditionalAttempts()
    {
        var platform = new FakePlatform(time => time < Seconds(1) ? Sample.Running : Sample.Residual)
        {
            TerminateSucceeds = false,
            LastError = 5
        };
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.True(result.WasForced);
        Assert.Contains("error Win32 5", result.Message, StringComparison.Ordinal);
        Assert.Equal(1, platform.TerminateCount);
    }

    [Fact]
    public void RelaunchAfterForceAbortsWithoutTerminatingNewPid()
    {
        var platform = new FakePlatform();
        platform.Samples = time => time < Seconds(1) ? Sample.Running :
            platform.TerminateCount == 0 ? Sample.Residual : new Sample([99], TrayOwner: 99, DesktopOwner: 99);
        var result = Run(platform, allowForce: true);

        Assert.False(result.Succeeded);
        Assert.True(result.WasForced);
        Assert.Contains("PID 99", result.Message, StringComparison.Ordinal);
        Assert.Equal(1, platform.TerminateCount);
        Assert.Equal(42, platform.TerminatedProcessId);
    }

    private static TimeSpan Seconds(int value) => TimeSpan.FromSeconds(value);

    private static ExplorerShellExitResult Run(
        FakePlatform platform,
        bool allowForce = false,
        CancellationToken cancellationToken = default,
        Action<string>? reportProgress = null) =>
        new ExplorerShellController(platform).TryExitCurrentSession(
            Seconds(8), Seconds(2), Seconds(1), allowForce, cancellationToken, reportProgress, Seconds(5));

    private static WorkspaceWindowSnapshot CreateWorkspaceWindow(
        IntPtr? owner = null,
        IntPtr? rootOwner = null,
        IntPtr? altTabRepresentative = null,
        long extendedStyle = 0,
        string title = "Administrador de tareas") => new(
            Handle: (IntPtr)10,
            IsVisible: true,
            ProcessId: 2,
            Title: title,
            ClassName: "TaskManagerWindow",
            Owner: owner ?? IntPtr.Zero,
            RootOwner: rootOwner ?? (IntPtr)10,
            AltTabRepresentative: altTabRepresentative ?? (IntPtr)10,
            ExtendedStyle: extendedStyle,
            IsCloaked: false);

    private sealed record Sample(
        int[] Processes, bool HasTray = true, bool HasDesktop = true, int TrayOwner = 42, int DesktopOwner = 42)
    {
        public static Sample Running => new([42]);
        public static Sample Residual => new([42], false, false);
        public static Sample Absent => new([], false, false);
    }

    private sealed class FakePlatform(Func<TimeSpan, Sample>? samples = null) : IExplorerShellPlatform
    {
        public Func<TimeSpan, Sample> Samples { get; set; } = samples ?? (_ => Sample.Running);
        private Sample Current => Samples(MonotonicTime);

        public int CurrentSessionId => 8;
        public int LastError { get; set; }
        public TimeSpan MonotonicTime { get; private set; }
        public bool PostSucceeds { get; set; } = true;
        public bool TerminateSucceeds { get; set; } = true;
        public bool CanTerminate { get; set; } = true;
        public bool ValidIdentity { get; set; } = true;
        public bool NoApplicationWindows { get; set; } = true;
        public bool FailOpenProcess { get; set; }
        public int PostCount { get; private set; }
        public int OpenCount { get; private set; }
        public int TerminateCount { get; private set; }
        public int? TerminatedProcessId { get; private set; }
        public TimeSpan? TerminatedAt { get; private set; }
        public Action? OnDelay { get; set; }
        public Action? OnApplicationWindowQuery { get; set; }
        public Action? OnValidateIdentity { get; set; }
        public Func<bool>? ExitSignal { get; set; }
        public IReadOnlyList<int> GetExplorerProcessIds(int sessionId)
        {
            Assert.Equal(8, sessionId);
            return Current.Processes;
        }

        public IntPtr FindShellTrayWindow() => Current.HasTray ? new IntPtr(1234) : IntPtr.Zero;
        public IntPtr FindShellDesktopWindow() => Current.HasDesktop ? new IntPtr(5678) : IntPtr.Zero;
        public int GetWindowProcessId(IntPtr window) =>
            window == new IntPtr(1234) ? Current.TrayOwner : Current.DesktopOwner;

        public bool PostExplorerExit(IntPtr window)
        {
            Assert.Equal(FindShellTrayWindow(), window);
            PostCount++;
            return PostSucceeds;
        }

        public IExplorerProcess OpenExplorerProcess(int processId, int sessionId, bool allowTerminate)
        {
            Assert.Equal(8, sessionId);
            Assert.Equal(42, processId);
            OpenCount++;
            if (FailOpenProcess) throw new InvalidOperationException("Identidad sin verificar.");
            return new FakeProcess(this, processId, allowTerminate);
        }

        public bool HasNoApplicationWindows(int processId)
        {
            Assert.Equal(42, processId);
            OnApplicationWindowQuery?.Invoke();
            return NoApplicationWindows;
        }

        public void Delay(TimeSpan duration, CancellationToken cancellationToken)
        {
            MonotonicTime += duration;
            OnDelay?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
        }

        private sealed class FakeProcess(FakePlatform platform, int processId, bool allowTerminate) : IExplorerProcess
        {
            public int ProcessId => processId;
            public bool HasExited => platform.ExitSignal?.Invoke() ?? !platform.Current.Processes.Contains(processId);
            public bool CanTerminate => allowTerminate && platform.CanTerminate;
            public bool ValidateIdentity()
            {
                platform.OnValidateIdentity?.Invoke();
                return platform.ValidIdentity;
            }

            public bool TryTerminate(out int error)
            {
                platform.TerminateCount++;
                platform.TerminatedProcessId = ProcessId;
                platform.TerminatedAt = platform.MonotonicTime;
                error = platform.LastError;
                return platform.TerminateSucceeds;
            }

            public void Dispose()
            {
            }
        }
    }

    private sealed class FakeApplicationActivationPlatform(PackagedActivationAttempt result) : IApplicationActivationPlatform
    {
        public PackagedApplicationActivationContext? DedicatedMtaContext { get; private set; }
        public int DedicatedMtaCalls { get; private set; }

        public PackagedActivationAttempt ActivateApplicationOnDedicatedMta(string appUserModelId, string arguments, PackagedApplicationActivationContext context)
        {
            DedicatedMtaContext = context;
            DedicatedMtaCalls++;
            return result;
        }
    }
}
