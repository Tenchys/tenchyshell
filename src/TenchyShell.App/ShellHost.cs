using System.Diagnostics;
using TenchyShell.Core.Applications;
using TenchyShell.Core.Commands;
using TenchyShell.Core.Configuration;
using TenchyShell.Core.Diagnostics;
using TenchyShell.Core.Logging;
using TenchyShell.Core.Network;
using TenchyShell.Core.Layout;
using TenchyShell.Core.Processes;
using TenchyShell.Core.Session;
using TenchyShell.Core.Startup;
using TenchyShell.Core.Windows;
using TenchyShell.Core.SystemTray;
using TenchyShell.Core.Wallpaper;
using TenchyShell.Win32;
using TenchyShell.Workspaces;
using TenchyShell.Tui;

namespace TenchyShell.App;

internal sealed class ShellHost : IDisposable
{
    private readonly SupervisorClient? supervisor;
    private readonly StartupHotkeyNotice startupHotkeyNotice = new();
    private readonly bool showStartupHotkeyNotice;
    private StartupNoticeWindow? startupNoticeWindow;
    private readonly DeferredStopState deferredStop = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, TenchyShell.Core.Session.WindowOwnership> supervisedHidden = new();
    private const int RecoveryHotkeyId = 1;
    private const int LauncherHotkeyId = 2;
    private const int TerminalHotkeyId = 3;
    private const int FilesHotkeyId = 4;
    private const int BrowserHotkeyId = 5;
    private const int CloseWindowHotkeyId = 6;
    private const int WorkspaceSwitchHotkeyStart = 10;
    private const int WorkspaceMoveHotkeyStart = 20;
    private const int WindowMoveLeftHotkeyId = 30;
    private const int WindowMoveRightHotkeyId = 31;
    private const int WindowMoveUpHotkeyId = 32;
    private const int WindowMoveDownHotkeyId = 33;
    private const int WindowResizeGrowHotkeyId = 34;
    private const int WindowResizeShrinkHotkeyId = 35;
    private const int WindowMaximizeHotkeyId = 36;
    private const int WindowRestoreHotkeyId = 37;
    private const int WindowFocusHotkeyId = 38;
    private const int StatusPanelHotkeyId = 40;
    private const int LayoutZoneHotkeyStart = 50;
    private const int WindowSwitcherHotkeyId = 70;
    private const int SystemTrayHotkeyId = 71;
    private const int InputLanguageHotkeyId = 72;
    private const int RegionScreenshotHotkeyId = 73;
    private const int FullScreenshotHotkeyId = 74;
    private ScreenshotController? screenshotController;

    private readonly ShellConfiguration configuration;
    private readonly OptionalComponentsSelection optionalComponents;
    private readonly ILogger logger;
    private readonly MessageLoopHost messageLoop;
    private readonly ShellActions actions;
    private readonly SessionActionService sessionActions;
    private readonly SessionConfirmationStateMachine sessionConfirmation = new();
    private readonly WindowsApplicationCatalog? applicationCatalog;
    private readonly ProcessApplicationLauncher? applicationLauncher;
    private readonly LauncherWindow? launcherWindow;
    private readonly IWindowService windowService;
    private readonly bool stopExplorerAfterHotkeys;
    private readonly bool allowForcedExplorerTermination;
    private readonly bool suppressAutomaticExplorerRecovery;
    private readonly CancellationTokenSource explorerTransitionCancellation = new();
    private readonly bool startTui;
    private readonly string effectiveConfigurationPath;
    private readonly WorkspaceManager workspaceManager;
    private readonly IWorkspaceWindowService workspaceWindowService;
    private readonly IMinimizedWindowService? minimizedWindowService;
    private readonly MinimizedWindowVisibilityService? minimizedWindowVisibilityService;
    private readonly StatusPanelWindow? statusPanelWindow;
    private readonly LayoutZoneCatalog layoutZoneCatalog;
    private readonly LayoutInteractionHost? layoutInteractionHost;
    private readonly WindowSwitcherWindow? windowSwitcherWindow;
    private readonly WindowSwitcherAltTabHook? windowSwitcherAltTabHook;
    private readonly SystemTrayService systemTrayService;
    private readonly SystemTrayScriptRunner systemTrayScriptRunner;
    private readonly WallpaperService wallpaperService;
    private readonly IWallpaperStateStore wallpaperStateStore;
    private readonly ExplorerShellController explorerShellController;
    private readonly DesktopAreaPolicy desktopAreaPolicy;
    private readonly LiveBenchmarkRecorder benchmarkRecorder;
    private readonly SessionStabilityMetrics stabilityMetrics;
    private readonly string sessionId;
    private readonly IStartupProgressReporter? startupProgress;
    private bool abnormalTermination;
    private string terminationReason = "normal";
    private readonly WindowsApplicationCatalog? localApiApplicationCatalog;
    private readonly LocalApiStateProvider? localApiStateProvider;
    private readonly LocalApiServer? localApiServer;
    private readonly LocalApiWindowChangeMonitor? localApiWindowMonitor;
    private readonly LocalApiApplicationWatcher? localApiApplicationWatcher;
    private bool isDisposed;
    private int workspaceShutdownInProgress;
    private Task<bool>? workspaceShutdownTask;
    private readonly object workspaceShutdownGate = new();
    private int supervisorExitRetryScheduled;
    private int packagedLaunchInProgress;
    private bool explorerTransitionInProgress;
    private bool sessionReady;
    private bool closeAfterExplorerRecovery;
    private bool explorerRecoveryRequested;
    private bool explorerRecoveryInProgress;
    private bool explorerStoppedByShell;
    private Task? explorerTransitionTask;
    private Task? explorerRecoveryTask;
    private readonly ExplorerRecoveryCoordinator explorerRecovery;

    public ShellHost(
        ShellConfiguration configuration,
        ILogger logger,
        bool stopExplorerAfterHotkeys = false,
        bool startTui = true,
        string? effectiveConfigurationPath = null,
        string? sessionId = null,
        bool suppressLiveBenchmark = false,
        IStartupProgressReporter? startupProgress = null,
        bool allowForcedExplorerTermination = false,
        SupervisorClient? supervisor = null,
        bool showStartupHotkeyNotice = false)
    {
        this.supervisor = supervisor;
        this.showStartupHotkeyNotice = showStartupHotkeyNotice;
        if (supervisor is not null) supervisor.WindowInvalidated += ForgetSupervisedWindow;
        this.configuration = configuration;
        this.logger = logger;
        explorerRecovery = new ExplorerRecoveryCoordinator(RestoreExplorerCore);
        this.stopExplorerAfterHotkeys = stopExplorerAfterHotkeys;
        this.allowForcedExplorerTermination = allowForcedExplorerTermination;
        suppressAutomaticExplorerRecovery = suppressLiveBenchmark;
        this.startTui = startTui;
        this.sessionId = string.IsNullOrWhiteSpace(sessionId) ? Guid.NewGuid().ToString("N") : sessionId;
        this.startupProgress = startupProgress;
        this.effectiveConfigurationPath = effectiveConfigurationPath ?? configuration.ConfigurationPath;
        optionalComponents = OptionalComponentsSelection.From(configuration);
        LogOptionalComponentState();

        if (DpiAwareness.TryEnablePerMonitorV2(out var dpiError))
        {
            logger.Info("Conciencia DPI por monitor habilitada.");
        }
        else
        {
            logger.Error($"No se pudo habilitar la conciencia DPI por monitor: {dpiError}");
        }

        messageLoop = new MessageLoopHost(() => logger.Error("El message loop rechazó una acción."));
        if (supervisor is not null)
        {
            supervisor.SupervisorUnavailable += OnSupervisorUnavailable;
            supervisor.SessionResumed += OnSessionResumed;
        }
        supervisor?.Attach(messageLoop);
        stabilityMetrics = new SessionStabilityMetrics();
        benchmarkRecorder = new LiveBenchmarkRecorder(
            configuration.Benchmark,
            logger,
            suppressed: suppressLiveBenchmark,
            sessionId: this.sessionId);
        var processLauncher = new ProcessLauncher(logger, benchmarkRecorder);
        actions = new ShellActions(configuration, processLauncher, logger);
        sessionActions = new SessionActionService(processLauncher, logger);
        applicationCatalog = optionalComponents.ApplicationSearchEnabled
            ? new WindowsApplicationCatalog()
            : null;
        applicationLauncher = optionalComponents.ApplicationSearchEnabled
            ? new ProcessApplicationLauncher(
                processLauncher,
                new WindowsPackagedApplicationActivator(),
                logger,
                stabilityMetrics,
                benchmarkRecorder)
            : null;
        launcherWindow = optionalComponents.ApplicationSearchEnabled
            ? new LauncherWindow(applicationCatalog!)
            : null;
        desktopAreaPolicy = new DesktopAreaPolicy();
        if (applicationLauncher is not null)
        {
            applicationLauncher.PackagedApplicationActivationFailed += OnPackagedApplicationActivationFailed;
        }
        windowService = new WindowService(desktopAreaPolicy: desktopAreaPolicy);
        workspaceWindowService = new WorkspaceWindowService(benchmarkRecorder, logger,
            supervisor is null ? null : SetManagedVisibility,
            supervisor is null ? null : IsSupervisedVisibilityOwned);
        workspaceManager = new WorkspaceManager(workspaceWindowService, logger, benchmarkRecorder);
        workspaceManager.StateChanged += OnWorkspaceManagerChanged;
        if (configuration.Api.Enabled)
        {
            localApiApplicationCatalog = applicationCatalog ?? new WindowsApplicationCatalog();
            localApiStateProvider = new LocalApiStateProvider(
                messageLoop,
                workspaceManager,
                workspaceWindowService,
                localApiApplicationCatalog,
                benchmarkRecorder);
            localApiServer = new LocalApiServer(localApiStateProvider, logger, benchmarkRecorder);
            localApiWindowMonitor = new LocalApiWindowChangeMonitor(messageLoop, localApiStateProvider.RefreshWindows, logger, benchmarkRecorder);
            localApiApplicationWatcher = new LocalApiApplicationWatcher(messageLoop, localApiStateProvider, logger, benchmarkRecorder);
        }
        else
        {
            logger.Info("API local deshabilitada; no se crearán Named Pipe, hooks ni watchers.");
        }
        var catalogForTelemetry = applicationCatalog ?? localApiApplicationCatalog;
        if (catalogForTelemetry is not null)
        {
            catalogForTelemetry.Refreshed += OnApplicationCatalogRefreshed;
        }
        statusPanelWindow = optionalComponents.DockEnabled
            ? new StatusPanelWindow(configuration.StatusPanel, logger, desktopAreaPolicy, configuration.Dock, benchmarkRecorder)
            : null;
        minimizedWindowVisibilityService = optionalComponents.DockEnabled
            ? new MinimizedWindowVisibilityService(
                messageLoop,
                workspaceManager,
                workspaceWindowService,
                logger,
                restoreOnDispose: false)
            : null;
        minimizedWindowService = optionalComponents.DockEnabled
            ? new MinimizedWindowService(
                workspaceManager,
                workspaceWindowService,
                minimizedWindowVisibilityService)
            : null;
        layoutZoneCatalog = new LayoutZoneCatalog(configuration.Layout.Zones, configuration.Layout.MaxZones);
        layoutInteractionHost = configuration.Layout.Enabled
            ? new LayoutInteractionHost(
                messageLoop,
                windowService,
                layoutZoneCatalog,
                configuration.Layout.ZoneNumberSizePercent,
                logger,
                desktopAreaPolicy,
                benchmarkRecorder,
                PlaceCapturedWindowAsync)
            : null;
        windowSwitcherWindow = configuration.WindowSwitcher.Enabled
            ? new WindowSwitcherWindow(workspaceManager, workspaceWindowService, configuration.WindowSwitcher, logger, benchmarkRecorder, stabilityMetrics, messageLoop)
            : null;
        windowSwitcherAltTabHook = configuration.WindowSwitcher.Enabled && IsAltTabHotkey(configuration.WindowSwitcher.Hotkey)
            ? new WindowSwitcherAltTabHook(messageLoop, windowSwitcherWindow!, logger)
            : null;
        systemTrayScriptRunner = new SystemTrayScriptRunner(benchmarkRecorder);
        wallpaperStateStore = new WallpaperStateStore();
        explorerShellController = new ExplorerShellController();
        wallpaperService = new WallpaperService(configuration.Wallpaper, wallpaperStateStore, logger);
        systemTrayService = new SystemTrayService(
            configuration,
            actions,
            systemTrayScriptRunner,
            new NetworkService(benchmarkRecorder),
            wallpaperService,
            new InputLanguageService(),
            logger,
            messageLoop,
            desktopAreaPolicy,
            benchmarkRecorder,
            minimizedWindowService);
    }

    public ShellActions Actions => actions;

    public int Run(
        int? exitAfterSeconds = null,
        PackagedActivationDiagnosticOptions? packagedDiagnostic = null)
    {
        Timer? automaticStopTimer = null;
        using var diagnosticCancellation = new CancellationTokenSource();
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        Console.CancelKeyPress += OnCancelKeyPress;
        messageLoop.FatalError += OnFatalError;
        messageLoop.HotkeyPressed += OnHotkeyPressed;
        messageLoop.HotkeyRegistered += OnHotkeyRegistered;
        messageLoop.HotkeyRegistrationFailed += OnHotkeyRegistrationFailed;
        messageLoop.HotkeyIntercepted += OnHotkeyIntercepted;
        messageLoop.HotkeyInterceptionFailed += OnHotkeyInterceptionFailed;
        if (launcherWindow is not null)
        {
            launcherWindow.ApplicationSelected += OnApplicationSelected;
            launcherWindow.CommandRequested += OnCommandRequested;
        }
        if (statusPanelWindow is not null)
        {
            statusPanelWindow.TrayRequested += OpenSystemTrayFromPointer;
            statusPanelWindow.DockItemRequested += OnDockItemRequested;
            statusPanelWindow.Closed += CancelSessionConfirmation;
            systemTrayService.VisibilityChanged += OnSystemTrayVisibilityChanged;
        }

        void PrepareSessionModules()
        {
            startupProgress?.ReportStarted(
                StartupModule.WorkspacesAndWindowTracking,
                "Preparando workspaces y seguimiento de ventanas");
            workspaceManager.Refresh();
            localApiApplicationCatalog?.Refresh("startup");
            if (applicationCatalog is not null && !ReferenceEquals(applicationCatalog, localApiApplicationCatalog))
            {
                applicationCatalog.Refresh("startup");
                logger.Info($"Catálogo de aplicaciones cargado: {applicationCatalog.GetAll().Count} entradas.");
            }
            startupProgress?.ReportCompleted(StartupModule.WorkspacesAndWindowTracking);

            startupProgress?.ReportStarted(
                StartupModule.DockAndStatusPanel,
                "Inicializando dock y panel de estado");
            minimizedWindowVisibilityService?.Start();
            statusPanelWindow?.SetWorkspace(workspaceManager.CurrentWorkspace);
            statusPanelWindow?.Start();
            startupProgress?.ReportCompleted(StartupModule.DockAndStatusPanel);

            startupProgress?.ReportStarted(
                StartupModule.LayoutWindowSelectorAndHooks,
                "Preparando layout, selector de ventanas y hooks");
            windowSwitcherAltTabHook?.Start();
            var monitors = new MonitorService().GetAll();
            logger.Info($"Monitores disponibles para layout: {monitors.Count}.");
            layoutInteractionHost?.Start();
            startupProgress?.ReportCompleted(StartupModule.LayoutWindowSelectorAndHooks);

            startupProgress?.ReportStarted(
                StartupModule.TrayNetworkWallpaperAndLanguage,
                "Inicializando bandeja, red, fondos e idioma");
            RestoreWallpaperOnStartup();
            startupProgress?.ReportCompleted(StartupModule.TrayNetworkWallpaperAndLanguage);

            startupProgress?.ReportStarted(
                StartupModule.LocalApiAndWatchers,
                "Iniciando API local y watchers");
            try
            {
                localApiServer?.Start();
                localApiWindowMonitor?.Start();
                localApiApplicationWatcher?.Start();
            }
            catch (Exception exception)
            {
                logger.Error("No se pudo iniciar completamente la API local; TenchyShell continuará sin esa integración.", exception);
            }

            startupProgress?.ReportCompleted(StartupModule.LocalApiAndWatchers);

            startupProgress?.ReportStarted(
                StartupModule.Hotkeys,
                "Registrando hotkeys globales");
            if (stopExplorerAfterHotkeys)
            {
                messageLoop.RegisterDeferredHotkeys();
            }

            RunPackagedActivationDiagnostics(packagedDiagnostic, diagnosticCancellation.Token);
            if (packagedDiagnostic is not null)
            {
                // El límite de --exit-after-seconds sigue siendo la protección ante
                // una llamada COM que no regrese. Cuando la matriz sí termina, no
                // mantenemos la sesión artificialmente: permite detener una traza
                // ETW inmediatamente después de la última activación.
                RequestStop();
                return;
            }
        }

        void CompleteSession()
        {
            startupProgress?.ReportCompleted(StartupModule.Hotkeys);

            startupProgress?.ReportStarted(
                StartupModule.BenchmarkAndTui,
                "Preparando benchmark y TUI");
            logger.Info($"TenchyShell iniciado. Terminal configurado: {configuration.Terminal.Command}.");
            benchmarkRecorder.Start();
            StartTuiIfConfigured();
            if (benchmarkRecorder.IsEnabled)
            {
                var message = $"Benchmark detallado activo. Los registros se guardan en '{benchmarkRecorder.DirectoryPath}' y pueden incluir títulos y comandos.";
                logger.Info(message);
                Console.WriteLine(message);
            }
            startupProgress?.ReportCompleted(StartupModule.BenchmarkAndTui);

            startupProgress?.ReportStarted(
                StartupModule.FinalSessionPreparation,
                "Completando la preparación de la sesión");
            logger.Info(stopExplorerAfterHotkeys
                ? "Modo de prueba sin Explorer solicitado."
                : "Modo de desarrollo con Explorer disponible.");
            Console.WriteLine("TenchyShell iniciado. Presiona Ctrl+C para salir durante el desarrollo.");
            Console.WriteLine($"Recuperación: {configuration.Hotkeys.Recovery} inicia explorer.exe.");
            if (exitAfterSeconds.HasValue)
            {
                automaticStopTimer = new Timer(
                    _ =>
                    {
                        terminationReason = "exit_after_seconds";
                        diagnosticCancellation.Cancel();
                        RequestStop();
                    },
                    null,
                    TimeSpan.FromSeconds(exitAfterSeconds.Value),
                    Timeout.InfiniteTimeSpan);
                logger.Info($"Cierre automático configurado en {exitAfterSeconds.Value} segundos.");
            }

            startupProgress?.ReportCompleted(StartupModule.FinalSessionPreparation);
            if (supervisor is not null && !supervisor.Send(new(SupervisorCommand.Activate)).Success)
                throw new InvalidOperationException("No se pudo activar el supervisor de sesión.");
            sessionReady = true;
            if (showStartupHotkeyNotice && startupHotkeyNotice.CreateText() is { } notice)
            {
                try
                {
                    startupNoticeWindow = new StartupNoticeWindow(messageLoop);
                    startupNoticeWindow.Show(notice);
                }
                catch (Exception exception)
                {
                    startupNoticeWindow?.Dispose();
                    startupNoticeWindow = null;
                    logger.Error("No se pudo mostrar el resumen de atajos rechazados; la sesión continúa.", exception);
                }
            }
            if (suppressAutomaticExplorerRecovery)
            {
                Console.WriteLine($"TenchyShell benchmark ready [sessionId={sessionId}]");
            }
        }

        try
        {
            var messageLoopResult = messageLoop.Run(() =>
            {
                startupProgress?.ReportStarted(
                    StartupModule.ExplorerTransition,
                    stopExplorerAfterHotkeys
                        ? "Registrando el hotkey obligatorio de recuperación"
                        : "Conservando Explorer en la sesión");
                ConfigureHotkeys();
                if (stopExplorerAfterHotkeys)
                {
                    explorerTransitionInProgress = true;
                    return;
                }

                startupProgress?.ReportCompleted(StartupModule.ExplorerTransition);
            }, () =>
            {
                if (supervisor is not null && !supervisor.Send(new(SupervisorCommand.BeginStartup)).Success)
                    throw new InvalidOperationException("No se pudo preparar el supervisor de sesión.");
                if (!stopExplorerAfterHotkeys)
                {
                    PrepareSessionModules();
                    CompleteSession();
                    return;
                }

                // El hotkey obligatorio ya está registrado. El trabajo de cierre
                // llega mediante la cola de mensajes del arranque diferido.
                explorerTransitionTask = RunExplorerTransitionAsync(() =>
                {
                    PrepareSessionModules();
                    CompleteSession();
                });
            }, deferOptionalHotkeys: stopExplorerAfterHotkeys);

            return abnormalTermination || (!sessionReady && stopExplorerAfterHotkeys) ? 1 : messageLoopResult;
        }
        catch (Exception exception)
        {
            abnormalTermination = true;
            terminationReason = "fatal_error";
            OnFatalError(exception);
            return 1;
        }
        finally
        {
            automaticStopTimer?.Dispose();
            // Si el loop falla antes de recibir el resultado, no dejar un
            // trabajador solicitando el cierre mientras se recupera Explorer.
            explorerTransitionCancellation.Cancel();
            WaitForExplorerWorker(explorerTransitionTask);
            WaitForExplorerWorker(explorerRecoveryTask);
            if (explorerTransitionTask is not null && !sessionReady &&
                explorerRecoveryTask is null &&
                (!suppressAutomaticExplorerRecovery || explorerRecoveryRequested))
            {
                explorerRecovery.RunAsync(waitForPendingExit: true).GetAwaiter().GetResult();
            }
            messageLoop.FatalError -= OnFatalError;
            messageLoop.HotkeyPressed -= OnHotkeyPressed;
            messageLoop.HotkeyRegistered -= OnHotkeyRegistered;
            messageLoop.HotkeyRegistrationFailed -= OnHotkeyRegistrationFailed;
            messageLoop.HotkeyIntercepted -= OnHotkeyIntercepted;
            messageLoop.HotkeyInterceptionFailed -= OnHotkeyInterceptionFailed;
            if (launcherWindow is not null)
            {
                launcherWindow.ApplicationSelected -= OnApplicationSelected;
                launcherWindow.CommandRequested -= OnCommandRequested;
            }
            if (applicationLauncher is not null)
            {
                applicationLauncher.PackagedApplicationActivationFailed -= OnPackagedApplicationActivationFailed;
            }
            if (statusPanelWindow is not null)
            {
                statusPanelWindow.TrayRequested -= OpenSystemTrayFromPointer;
                statusPanelWindow.DockItemRequested -= OnDockItemRequested;
                statusPanelWindow.Closed -= CancelSessionConfirmation;
                systemTrayService.VisibilityChanged -= OnSystemTrayVisibilityChanged;
            }
            Console.CancelKeyPress -= OnCancelKeyPress;
            TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
            if (logger is FileLogger fileLogger && fileLogger.MetricsEnabled)
            {
                benchmarkRecorder.RecordFileLoggerMetrics(fileLogger.GetMetricsSnapshot());
            }
            localApiApplicationWatcher?.Dispose();
            screenshotController?.Dispose();
            benchmarkRecorder.EndSession(!abnormalTermination, terminationReason);
            if (workspaceShutdownTask is { IsCompleted: false } shutdown &&
                !shutdown.Wait(TimeSpan.FromSeconds(5)))
                logger.Error("El message loop terminó con una restauración de ventanas pendiente.");
            Dispose();
        }
    }

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }
        if (supervisor is not null)
        {
            supervisor.SupervisorUnavailable -= OnSupervisorUnavailable;
            supervisor.SessionResumed -= OnSessionResumed;
            supervisor.WindowInvalidated -= ForgetSupervisedWindow;
        }

        layoutInteractionHost?.Dispose();
        screenshotController?.Dispose();
        workspaceManager.StateChanged -= OnWorkspaceManagerChanged;
        localApiServer?.Dispose();
        localApiWindowMonitor?.Dispose();
        localApiApplicationWatcher?.Dispose();
        localApiStateProvider?.Dispose();
        startupNoticeWindow?.Dispose();
        benchmarkRecorder.Dispose();
        minimizedWindowVisibilityService?.Dispose();
        systemTrayService.Dispose();
        wallpaperService.Dispose();
        windowSwitcherAltTabHook?.Dispose();
        windowSwitcherWindow?.Dispose();
        statusPanelWindow?.Dispose();
        messageLoop.Dispose();
        explorerTransitionCancellation.Dispose();
        launcherWindow?.Dispose();
        logger.Info($"Resumen de estabilidad de sesión: {stabilityMetrics.Snapshot()}.");
        logger.Info("TenchyShell finalizado; se liberaron hotkeys y recursos Win32.");
        isDisposed = true;
        GC.SuppressFinalize(this);
    }

    private void OnRecoveryRequested()
    {
        explorerRecoveryRequested = true;
        CancelSessionConfirmation();
        if (explorerTransitionInProgress)
        {
            explorerRecoveryRequested = true;
            explorerTransitionCancellation.Cancel();
            CancelSupervisedTransition();
            logger.Info("Recuperación solicitada durante el cierre de Explorer; esperando el resultado de la transición.");
            startupProgress?.ReportProgress(StartupModule.ExplorerTransition, "Cancelando el cierre para recuperar Explorer…");
            return;
        }

        StartExplorerRecovery(closeAfter: false);
    }

    private void StartExplorerRecovery(bool closeAfter)
    {
        closeAfterExplorerRecovery |= closeAfter;
        if (explorerRecoveryInProgress) return;

        explorerRecoveryInProgress = true;
        explorerRecoveryTask = CompleteExplorerRecoveryAsync(closeAfter);
    }

    private async Task CompleteExplorerRecoveryAsync(bool closeAfter)
    {
        var recovered = await explorerRecovery.RunAsync(waitForPendingExit: closeAfter).ConfigureAwait(false);
        if (messageLoop.TryPost(() =>
        {
            explorerRecoveryInProgress = false;
            if (recovered)
            {
                desktopAreaPolicy.UseMonitorArea = false;
                explorerStoppedByShell = false;
                if (!closeAfterExplorerRecovery) explorerRecoveryRequested = false;
            }
            if (closeAfterExplorerRecovery) _ = BeginStop(recoverExplorer: true);
        })) return;

        logger.Error("No se pudo publicar el resultado de la recuperación en el message loop.");
        if (recovered || !explorerStoppedByShell) _ = BeginStop(recoverExplorer: true);
    }

    private VisibilityResult SetManagedVisibility(WorkspaceWindowSnapshot snapshot, bool visible)
    {
        var result = SetManagedVisibilityCore(snapshot, visible);
        return result.Origin == VisibilityOrigin.Local ? result with { Origin = VisibilityOrigin.Host } : result;
    }

    private VisibilityResult SetManagedVisibilityCore(WorkspaceWindowSnapshot snapshot, bool visible)
    {
        if (supervisor is not null && !supervisor.CanLaunchSessionAction) return new(VisibilityStage.SessionSuspended);
        var identity = SupervisorPlatform.Identify(snapshot.Handle.ToInt64(), out var identityFailure);
        if (identity is null) return identityFailure;
        if (identity is not { } value || value.ProcessId != snapshot.ProcessId ||
            value.ThreadId != snapshot.Metadata.ThreadId) return new(VisibilityStage.InvalidIdentity);
        if (visible && SupervisorPlatform.Visible(value) == true)
        {
            supervisedHidden.TryRemove(value.Handle, out _);
            return new(VisibilityStage.Completed);
        }
        {
            if (visible && (!supervisedHidden.TryGetValue(value.Handle, out var owned) || owned != value)) return new(VisibilityStage.NotOwned);
            try
            {
                // El supervisor conserva la propiedad hasta confirmar la restauración.
                VisibilityResult result;
                if (supervisor!.HasExited)
                    result = visible ? SupervisorPlatform.SetVisible(value, true) : new(VisibilityStage.SupervisorUnavailable);
                else
                {
                    var reply = supervisor.Send(new(SupervisorCommand.Visibility, Flag: visible, Window: value));
                    result = DecodeVisibilityReply(reply);
                }
                if (result.Success)
                {
                    if (visible) supervisedHidden.TryRemove(value.Handle, out _);
                    else supervisedHidden[value.Handle] = value;
                }
                return result;
            }
            catch (Exception)
            {
                return new(VisibilityStage.ChannelFailure);
            }
        }
    }

    internal static VisibilityResult DecodeVisibilityReply(SupervisorReply reply)
    {
        if (reply.Visibility is not { } remote || remote.Stage == VisibilityStage.Unknown ||
            !Enum.IsDefined(remote.Stage) || reply.Success != remote.Success)
            return new(VisibilityStage.ChannelFailure, Origin: VisibilityOrigin.Host);
        return remote with { Origin = VisibilityOrigin.Supervisor };
    }

    private void ForgetSupervisedWindow(long handle)
    {
        supervisedHidden.TryRemove(handle, out _);
    }

    private bool IsSupervisedVisibilityOwned(WorkspaceWindowSnapshot snapshot) =>
        !(supervisor!.HasExited && supervisor.RecoveryCompleted) &&
        supervisedHidden.TryGetValue(snapshot.Handle.ToInt64(), out var owned) &&
        owned.ProcessId == snapshot.ProcessId && owned.ThreadId == snapshot.Metadata.ThreadId &&
        SupervisorPlatform.Identify(owned.Handle) == owned;

    private bool RestoreExplorerCore(bool waitForPendingExit)
    {
        if (supervisor is not null && !supervisor.CanLaunchSessionAction) return false;
        if (supervisor is not null && supervisor.HasExited && supervisor.RecoveryCompleted &&
            !explorerRecoveryRequested) return true;
        if (supervisor is not null && !supervisor.HasExited)
        {
            try { return supervisor.Send(new(SupervisorCommand.RecoverExplorer, Flag: explorerRecoveryRequested)).Success; }
            catch (Exception exception) { logger.Error("Falló la recuperación supervisada de Explorer.", exception); return false; }
        }
        if (supervisor is not null && !explorerStoppedByShell && !explorerRecoveryRequested)
        {
            logger.Info("No hay una solicitud de salida de Explorer confirmada por el host.");
            return true;
        }
        try
        {
            var stabilization = TimeSpan.FromSeconds(2);
            var stopwatch = Stopwatch.StartNew();
            var stableSince = TimeSpan.Zero;
            ExplorerShellExitResult? lastState = null;
            var launchRequested = false;
            var supervisorFailed = supervisor is not null && supervisor.HasExited && !supervisor.RecoveryCompleted;
            while (stopwatch.Elapsed < TimeSpan.FromSeconds(supervisorFailed ? 16 : waitForPendingExit ? 12 : 8))
            {
                var state = explorerShellController.GetCurrentSessionState();
                if (lastState?.State != state.State || lastState?.ProcessId != state.ProcessId)
                    stableSince = stopwatch.Elapsed;

                lastState = state;
                if (state.State == ExplorerShellState.Running &&
                    stopwatch.Elapsed - stableSince >= (supervisorFailed ? TimeSpan.FromSeconds(8) : stabilization) &&
                    (!waitForPendingExit || launchRequested || stopwatch.Elapsed >= TimeSpan.FromSeconds(8)))
                {
                    logger.Info($"Explorer disponible tras la recuperación (PID: {state.ProcessId}); escritorio y bandeja verificados.");
                    benchmarkRecorder.Record("explorer_recovery_verified", new { state.ProcessId });
                    return true;
                }

                // Una solicitud cooperativa ya encolada puede terminar
                // después de cancelar la espera. Verificar ausencia estable
                // antes de crear un proceso nuevo.
                if (state.State == ExplorerShellState.Stopped &&
                    stopwatch.Elapsed - stableSince >= (supervisorFailed ? TimeSpan.FromSeconds(8) : stabilization) &&
                    !launchRequested)
                {
                    if (supervisor is not null && !supervisor.CanLaunchSessionAction) return false;
                    using var process = Process.Start(new ProcessStartInfo
                    {
                        FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                        UseShellExecute = false
                    });
                    launchRequested = true;
                    logger.Info($"Se inició explorer.exe para recuperar la sesión (PID: {process?.Id.ToString() ?? "desconocido"}).");
                    benchmarkRecorder.Record("explorer_recovery_started", new { pid = process?.Id });
                }

                Thread.Sleep(100);
            }

            var message = $"No se pudo verificar la recuperación de Explorer. {lastState?.Message} Abre el Administrador de tareas con Ctrl+Shift+Esc.";
            logger.Error(message);
            benchmarkRecorder.Record("explorer_recovery_blocked", new { state = lastState?.State.ToString(), message, pid = lastState?.ProcessId });
            Console.Error.WriteLine(message);
            return false;
        }
        catch (Exception exception)
        {
            logger.Error("No se pudo recuperar explorer.exe.", exception);
            benchmarkRecorder.Record("explorer_recovery_failed", new { exception.Message });
            Console.Error.WriteLine($"No se pudo recuperar explorer.exe: {exception.Message}. Abre el Administrador de tareas con Ctrl+Shift+Esc.");
            return false;
        }
    }

    private void WaitForExplorerWorker(Task? worker)
    {
        try
        {
            worker?.GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            logger.Error("Error al esperar el trabajo pendiente de transición o recuperación de Explorer.", exception);
        }
    }

    private void RestoreWallpaperOnStartup()
    {
        if (!configuration.Wallpaper.Enabled) return;
        _ = RestoreWallpaperOnStartupAsync();
    }

    private async Task RestoreWallpaperOnStartupAsync()
    {
        WallpaperStateLoadResult state;
        try
        {
            state = await Task.Run(wallpaperStateStore.Load).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            messageLoop.Post(() => logger.Error("No se pudo cargar el estado del wallpaper al iniciar.", exception));
            return;
        }

        messageLoop.Post(() =>
        {
            if (isDisposed)
            {
                if (!string.IsNullOrWhiteSpace(state.Error)) logger.Error(state.Error);
                return;
            }

            if (state.IsNoBackground)
            {
                var noBackgroundResult = wallpaperService.ApplyNoBackground();
                if (!noBackgroundResult.Succeeded) logger.Error(noBackgroundResult.Error ?? "No se pudo restaurar el fondo negro.");
                return;
            }

            if (!state.HasSavedWallpaper)
            {
                if (!string.IsNullOrWhiteSpace(state.Error)) logger.Error(state.Error);
                return;
            }

            if (!File.Exists(state.LastWallpaperPath))
            {
                logger.Info($"El último wallpaper ya no existe: {state.LastWallpaperPath}.");
                return;
            }

            var result = wallpaperService.Apply(state.LastWallpaperPath);
            if (result.Succeeded)
            {
                logger.Info($"Wallpaper restaurado al iniciar: {state.LastWallpaperPath}.");
            }
            else
            {
                logger.Error(result.Error ?? "No se pudo restaurar el último wallpaper.");
            }
        });
    }

    private Task RunExplorerTransitionAsync(Action continueStartup)
    {
        return Task.Run(() =>
        {
            ExplorerShellExitResult? result = null;
            Exception? failure = null;
            try
            {
                logger.Info("El modo sin Explorer solicitará la salida cooperativa tras registrar el hotkey de recuperación.");
                if (supervisor is not null)
                {
                    var reply = supervisor.Send(new(SupervisorCommand.ExitExplorer, Flag: allowForcedExplorerTermination));
                    var observed = explorerShellController.GetCurrentSessionState();
                    result = observed with { Succeeded = reply.Success, Message = reply.Error ?? observed.Message, ShellExitRequested = reply.Requested };
                }
                else result = explorerShellController.TryExitCurrentSession(
                    allowForcedExplorerTermination,
                    explorerTransitionCancellation.Token,
                    message =>
                    {
                        logger.Info(message);
                        messageLoop.TryPost(() =>
                        {
                            if (explorerTransitionInProgress && !explorerTransitionCancellation.IsCancellationRequested)
                                startupProgress?.ReportProgress(StartupModule.ExplorerTransition, message);
                        });
                    });
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            if (!messageLoop.TryPost(() => FinishExplorerTransition(result, failure, continueStartup)))
            {
                logger.Error("No se pudo publicar el resultado del cierre de Explorer en el message loop.");
                RequestStop();
            }
        });
    }

    private void FinishExplorerTransition(ExplorerShellExitResult? result, Exception? failure, Action continueStartup)
    {
        explorerTransitionInProgress = false;
        // La confirmación obtenida en el trabajador puede preceder al envío
        // del resultado al loop. Comprobar de nuevo antes de iniciar módulos.
        if (result?.CanContinueWithoutExplorer == true && !explorerTransitionCancellation.IsCancellationRequested)
        {
            try
            {
                var currentState = explorerShellController.GetCurrentSessionState();
                if (!currentState.CanContinueWithoutExplorer)
                    result = currentState with
                    {
                        Succeeded = false,
                        Message = $"Explorer cambió de estado antes de completar el arranque. {currentState.Message}",
                        WasForced = result.WasForced
                    };
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        }

        var cancelled = explorerTransitionCancellation.IsCancellationRequested;
        if (result is not null)
        {
            if (result.WasForced)
                logger.Info("La transición de Explorer incluyó una solicitud de terminación forzada.");
            benchmarkRecorder.Record("explorer_transition_completed", new
            {
                state = result.State.ToString(),
                result.ProcessId,
                result.WasForced,
                result.Succeeded,
                cancelled
            });
        }
        if (!cancelled && failure is null && result?.CanContinueWithoutExplorer == true)
        {
            logger.Info(result.Message);
            explorerStoppedByShell = result.ShellExitRequested;
            stabilityMetrics.RecordExplorerTransition();
            desktopAreaPolicy.UseMonitorArea = true;
            startupProgress?.ReportCompleted(StartupModule.ExplorerTransition);
            continueStartup();
            return;
        }

        abnormalTermination = true;
        terminationReason = cancelled
            ? explorerRecoveryRequested ? "explorer_recovery_requested" : "ctrl_c"
            : "explorer_transition_failed";
        var message = $"No se puede iniciar TenchyShell sin Explorer: {(cancelled ? "transición cancelada. " : string.Empty)}{failure?.Message ?? result?.Message}";
        if (failure is null) logger.Error(message);
        else logger.Error(message, failure);
        Console.Error.WriteLine(message);
        startupProgress?.ReportError(StartupModule.ExplorerTransition, message, failure);
        if (!suppressAutomaticExplorerRecovery || explorerRecoveryRequested)
            StartExplorerRecovery(closeAfter: true);
        else
            RequestStop();
    }

    private void RunPackagedActivationDiagnostics(
        PackagedActivationDiagnosticOptions? options,
        CancellationToken cancellationToken)
    {
        if (options is null) return;

        var runner = new WindowsPackagedApplicationActivator();
        foreach (var appUserModelId in options.AppUserModelIds)
        {
            foreach (var context in options.Contexts)
            {
                if (cancellationToken.IsCancellationRequested) return;
                var explorerState = explorerShellController.GetCurrentSessionState().State.ToString();
                var result = runner.Diagnose(appUserModelId, context, explorerState);
                ReportPackagedActivationDiagnostic(result);
            }
        }
    }

    private void ReportPackagedActivationDiagnostic(PackagedActivationDiagnosticResult result)
    {
        var consoleMessage = $"[DIAGNÓSTICO MSIX] AUMID='{result.AppUserModelId}' contexto={ToCommandLineContext(result.Context)} " +
                             $"explorer={result.ExplorerShellState} resultado={(result.Succeeded ? "éxito" : "fallo")} " +
                             $"pid={result.ProcessId?.ToString() ?? "desconocido"} etapa={result.Stage} HRESULT={result.HResultHex} " +
                             $"inicio={result.StartedAt:O} fin={result.FinishedAt:O} mensaje={result.Message}";
        Console.WriteLine(consoleMessage);

        var logMessage = $"Diagnóstico de activación empaquetada: contexto={ToCommandLineContext(result.Context)}, " +
                         $"explorer={result.ExplorerShellState}, resultado={(result.Succeeded ? "éxito" : "fallo")}, HRESULT={result.HResultHex}.";
        if (result.Succeeded) logger.Info(logMessage);
        else logger.Error(logMessage);
    }

    private static string ToCommandLineContext(PackagedApplicationActivationContext context) => context switch
    {
        PackagedApplicationActivationContext.InProcess => "in-process",
        PackagedApplicationActivationContext.LocalServer => "local-server",
        _ => context.ToString()
    };

    private void StartTuiIfConfigured()
    {
        if (!startTui)
        {
            logger.Info("Inicio automático de la TUI deshabilitado por --without-tui.");
            return;
        }
        if (!configuration.Tui.Enabled)
        {
            logger.Info("Inicio automático de la TUI deshabilitado por configuración.");
            return;
        }

        try
        {
            var target = TuiProcessTarget.FromCurrentProcess();
            var path = string.IsNullOrWhiteSpace(effectiveConfigurationPath)
                ? ConfigurationPathResolver.GetDefaultPath()
                : effectiveConfigurationPath;
            var request = new ProcessLaunchRequest(
                configuration.Terminal.Command,
                TuiTerminalCommandBuilder.BuildArguments(configuration.Terminal.Command, target, path));
            var result = new ProcessLauncher(logger, benchmarkRecorder).Launch(request);
            if (result.Succeeded)
            {
                logger.Info($"TUI iniciada dentro de '{configuration.Terminal.Command}' (PID: {result.ProcessId?.ToString() ?? "desconocido"}).");
            }
            else
            {
                var message = $"No se pudo iniciar la TUI dentro del terminal: {result.Error}";
                logger.Error(message);
                Console.Error.WriteLine(message);
            }
        }
        catch (Exception exception)
        {
            logger.Error("No se pudo preparar el inicio automático de la TUI.", exception);
            Console.Error.WriteLine($"No se pudo iniciar la TUI: {exception.Message}");
        }
    }

    private void ConfigureHotkeys()
    {
        if (supervisor is null)
            ConfigureHotkey(RecoveryHotkeyId, "recuperación", configuration.Hotkeys.Recovery, required: true);
        ConfigureHotkey(TerminalHotkeyId, "terminal", configuration.Hotkeys.Terminal);
        ConfigureHotkey(FilesHotkeyId, "archivos", configuration.Hotkeys.Files);
        ConfigureHotkey(BrowserHotkeyId, "navegador", configuration.Hotkeys.Browser);
        ConfigureHotkey(CloseWindowHotkeyId, "cerrar ventana", configuration.Hotkeys.CloseWindow);

        for (var workspace = WorkspaceManager.FirstWorkspace; workspace <= WorkspaceManager.LastWorkspace; workspace++)
        {
            ConfigureHotkey(
                WorkspaceSwitchHotkeyStart + workspace - 1,
                $"cambiar al workspace {workspace}",
                configuration.WorkspaceHotkeys.Switch[workspace - 1]);
            ConfigureHotkey(
                WorkspaceMoveHotkeyStart + workspace - 1,
                $"mover al workspace {workspace}",
                configuration.WorkspaceHotkeys.Move[workspace - 1]);
        }

        ConfigureHotkey(WindowMoveLeftHotkeyId, "mover ventana a la izquierda", configuration.WindowHotkeys.MoveLeft);
        ConfigureHotkey(WindowMoveRightHotkeyId, "mover ventana a la derecha", configuration.WindowHotkeys.MoveRight);
        ConfigureHotkey(WindowMoveUpHotkeyId, "mover ventana arriba", configuration.WindowHotkeys.MoveUp);
        ConfigureHotkey(WindowMoveDownHotkeyId, "mover ventana abajo", configuration.WindowHotkeys.MoveDown);
        ConfigureHotkey(WindowResizeGrowHotkeyId, "aumentar ventana", configuration.WindowHotkeys.ResizeGrow);
        ConfigureHotkey(WindowResizeShrinkHotkeyId, "reducir ventana", configuration.WindowHotkeys.ResizeShrink);
        ConfigureHotkey(WindowMaximizeHotkeyId, "maximizar ventana", configuration.WindowHotkeys.Maximize);
        ConfigureHotkey(WindowRestoreHotkeyId, "restaurar ventana", configuration.WindowHotkeys.Restore);
        ConfigureHotkey(WindowFocusHotkeyId, "enfocar ventana", configuration.WindowHotkeys.Focus);

        if (optionalComponents.DockEnabled)
        {
            ConfigureHotkey(StatusPanelHotkeyId, "panel informativo", configuration.StatusPanel.Hotkey);
        }

        if (configuration.WindowSwitcher.Enabled)
        {
            if (IsAltTabHotkey(configuration.WindowSwitcher.Hotkey))
            {
                logger.Info("El selector de ventanas capturará Alt+Tab y mostrará solo el workspace actual.");
            }
            else
            {
                ConfigureHotkey(WindowSwitcherHotkeyId, "selector de ventanas", configuration.WindowSwitcher.Hotkey);
            }
        }

        if (configuration.SystemTray.Enabled)
        {
            ConfigureHotkey(SystemTrayHotkeyId, "bandeja del sistema", configuration.SystemTray.Hotkey);
        }

        if (configuration.InputLanguage.Enabled && !string.IsNullOrWhiteSpace(configuration.InputLanguage.Hotkey))
        {
            ConfigureHotkey(InputLanguageHotkeyId, "selector de idioma", configuration.InputLanguage.Hotkey);
        }

        if (optionalComponents.ApplicationSearchEnabled)
        {
            ConfigureHotkey(LauncherHotkeyId, "launcher", configuration.Hotkeys.Launcher);
        }

        if (configuration.Layout.Enabled)
        {
            for (var zone = 1; zone <= 9; zone++)
            {
                ConfigureOptionalHotkey(
                    LayoutZoneHotkeyStart + zone - 1,
                    $"layout de la zona {zone}",
                    configuration.LayoutHotkeys.Zones[zone - 1]);
            }
        }

        if (configuration.Screenshots.Enabled)
        {
            ConfigureScreenshotHotkey(RegionScreenshotHotkeyId, "captura de región", configuration.Screenshots.RegionHotkey);
            ConfigureScreenshotHotkey(FullScreenshotHotkeyId, "captura de escritorio", configuration.Screenshots.FullHotkey);
        }
    }

    private void ConfigureScreenshotHotkey(int id, string name, string value)
    {
        if (configuration.WindowSwitcher.Enabled && IsAltTabHotkey(configuration.WindowSwitcher.Hotkey) && IsAltTabHotkey(value))
        {
            var message = $"El hotkey opcional de {name} ('{value}') coincide con el selector de ventanas.";
            logger.Error(message);
            Console.Error.WriteLine(message);
            startupHotkeyNotice.Add(id, name, value, "Coincide con el selector de ventanas");
            return;
        }
        ConfigureOptionalHotkey(id, name, value);
    }

    private void ConfigureHotkey(int id, string actionName, string configuredValue, bool required = false)
    {
        if (!HotkeyParser.TryParse(configuredValue, out var combination, out var error))
        {
            throw new InvalidOperationException($"El hotkey de {actionName} no es válido: {error}");
        }

        try
        {
            if (id != RecoveryHotkeyId &&
                HotkeyParser.TryParse(configuration.Hotkeys.Recovery, out var recovery, out _) &&
                combination == recovery)
                throw new InvalidOperationException("Coincide con el hotkey obligatorio de recuperación.");
            if (configuration.WindowSwitcher.Enabled && IsAltTabHotkey(configuration.WindowSwitcher.Hotkey) &&
                IsAltTabHotkey(configuredValue))
                throw new InvalidOperationException("Coincide con el selector Alt+Tab.");
            messageLoop.ConfigureHotkey(id, combination, required, configuration.Hotkeys.OverrideConflicts,
                isLayoutZone: id is >= LayoutZoneHotkeyStart and < LayoutZoneHotkeyStart + 9);
        }
        catch (InvalidOperationException exception)
        {
            if (!required)
            {
                var message = $"Conflicto interno del hotkey de {actionName} ('{configuredValue}'): {exception.Message}";
                logger.Error(message);
                Console.Error.WriteLine(message);
                startupHotkeyNotice.Add(id, actionName, configuredValue, "Conflicto interno");
                return;
            }
            throw new InvalidOperationException(
                $"El hotkey de {actionName} ('{configuredValue}') entra en conflicto con otra acción configurada.",
                exception);
        }
    }

    private void ConfigureOptionalHotkey(int id, string actionName, string configuredValue)
    {
        try
        {
            ConfigureHotkey(id, actionName, configuredValue);
        }
        catch (InvalidOperationException exception)
        {
            var message = $"No se pudo configurar el hotkey opcional de {actionName} ('{configuredValue}'): {exception.Message}";
            logger.Error(message, exception);
            Console.Error.WriteLine(message);
            startupHotkeyNotice.Add(id, actionName, configuredValue, "Conflicto en la configuración");
        }
    }

    private void OnHotkeyPressed(int id)
    {
        logger.Info($"Hotkey recibido: {id}.");
        benchmarkRecorder.Record("hotkey", new { id, action = GetHotkeyDescription(id).ActionName, configuredValue = GetHotkeyDescription(id).ConfiguredValue });

        switch (id)
        {
            case RecoveryHotkeyId:
                OnRecoveryRequested();
                break;
            case LauncherHotkeyId when optionalComponents.ApplicationSearchEnabled:
                launcherWindow?.Toggle();
                logger.Info(launcherWindow?.IsVisible == true ? "Launcher mostrado." : "Launcher ocultado.");
                break;
            case TerminalHotkeyId:
                ReportLaunchFailure("terminal", actions.LaunchTerminal());
                break;
            case FilesHotkeyId:
                ReportLaunchFailure("administrador de archivos", actions.LaunchFiles());
                break;
            case BrowserHotkeyId:
                ReportLaunchFailure("navegador", actions.LaunchBrowser());
                break;
            case CloseWindowHotkeyId:
                CloseActiveWindow();
                break;
            case >= WorkspaceSwitchHotkeyStart and < WorkspaceSwitchHotkeyStart + 9:
                SwitchWorkspace(id - WorkspaceSwitchHotkeyStart + 1);
                break;
            case >= WorkspaceMoveHotkeyStart and < WorkspaceMoveHotkeyStart + 9:
                MoveForegroundToWorkspace(id - WorkspaceMoveHotkeyStart + 1);
                break;
            case WindowMoveLeftHotkeyId:
                RunForegroundWindowOperation(() => windowService.MoveActiveWindow(-40, 0));
                break;
            case WindowMoveRightHotkeyId:
                RunForegroundWindowOperation(() => windowService.MoveActiveWindow(40, 0));
                break;
            case WindowMoveUpHotkeyId:
                RunForegroundWindowOperation(() => windowService.MoveActiveWindow(0, -40));
                break;
            case WindowMoveDownHotkeyId:
                RunForegroundWindowOperation(() => windowService.MoveActiveWindow(0, 40));
                break;
            case WindowResizeGrowHotkeyId:
                RunForegroundWindowOperation(() => windowService.ResizeActiveWindow(80, 50));
                break;
            case WindowResizeShrinkHotkeyId:
                RunForegroundWindowOperation(() => windowService.ResizeActiveWindow(-80, -50));
                break;
            case WindowMaximizeHotkeyId:
                RunForegroundWindowOperation(windowService.MaximizeActiveWindow);
                break;
            case WindowRestoreHotkeyId:
                RunForegroundWindowOperation(windowService.RestoreActiveWindow);
                break;
            case WindowFocusHotkeyId:
                RunForegroundWindowOperation(FocusActiveWindowWithBenchmark);
                break;
            case StatusPanelHotkeyId when optionalComponents.DockEnabled:
                statusPanelWindow?.ToggleByHotkey();
                logger.Info(statusPanelWindow?.IsVisible == true
                    ? "Panel informativo mostrado mediante hotkey."
                    : "Panel informativo ocultado mediante hotkey.");
                break;
            case WindowSwitcherHotkeyId when configuration.WindowSwitcher.Enabled:
                windowSwitcherWindow?.Toggle();
                logger.Info(windowSwitcherWindow?.IsVisible == true
                    ? "Selector de ventanas mostrado."
                    : "Selector de ventanas ocultado.");
                break;
            case SystemTrayHotkeyId when configuration.SystemTray.Enabled:
                OpenSystemTray();
                break;
            case InputLanguageHotkeyId when configuration.InputLanguage.Enabled:
                OpenInputLanguageSelector();
                break;
            case RegionScreenshotHotkeyId when configuration.Screenshots.Enabled:
            case FullScreenshotHotkeyId when configuration.Screenshots.Enabled:
                try
                {
                    screenshotController ??= new ScreenshotController(configuration.Screenshots.Directory, ReportScreenshot, benchmarkRecorder)
                    {
                        ClipboardOwner = messageLoop.WindowHandle
                    };
                    screenshotController.Start(id == RegionScreenshotHotkeyId);
                }
                catch (Exception exception)
                {
                    ReportScreenshot($"initialization:{exception.HResult}");
                }
                break;
            case >= LayoutZoneHotkeyStart and < LayoutZoneHotkeyStart + 9 when configuration.Layout.Enabled:
                PlaceActiveWindowInZone(id - LayoutZoneHotkeyStart + 1);
                break;
        }
    }

    private WindowOperationResult FocusActiveWindowWithBenchmark()
    {
        benchmarkRecorder.Record("focus_operation_started");
        var stopwatch = Stopwatch.StartNew();
        var result = windowService.FocusActiveWindow();
        stopwatch.Stop();
        benchmarkRecorder.Record("focus_operation_completed", new
        {
            succeeded = result.Succeeded,
            error = result.Error,
            durationMs = stopwatch.Elapsed.TotalMilliseconds
        });
        return result;
    }

    private void RunForegroundWindowOperation(Func<WindowOperationResult> operation)
    {
        var handle = workspaceWindowService.GetForegroundWindow();
        var snapshot = new WorkspaceWindowSnapshot(handle, workspaceWindowService.GetWindowMetadata(handle));
        _ = CompleteWindowOperationAsync(() =>
        {
            if (workspaceWindowService.GetForegroundWindow() != handle ||
                !workspaceWindowService.RevalidateWindowIdentity(snapshot))
                return WindowOperationResult.Failure("La ventana activa cambió antes de ejecutar la operación.");
            return windowService.ExecuteForCapturedWindow(handle, snapshot.ProcessId, operation);
        });
    }

    private async Task CompleteWindowOperationAsync(Func<WindowOperationResult> operation)
    {
        var pending = workspaceManager.RunWindowOperationAsync(operation);
        if (await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false) != pending)
            logger.Error("Una operación de ventana sigue pendiente en Windows; se rechazarán operaciones adicionales.");
        var result = await pending.ConfigureAwait(false);
        if (!messageLoop.TryPost(() => ReportWindowOperation(result)))
            logger.Error("No se pudo publicar el resultado de la operación de ventana.");
    }

    private Task<WindowOperationResult> PlaceCapturedWindowAsync(IntPtr handle, WindowRect targetRect)
    {
        var snapshot = new WorkspaceWindowSnapshot(handle, workspaceWindowService.GetWindowMetadata(handle));
        return workspaceManager.RunWindowOperationAsync(() =>
            workspaceWindowService.RevalidateWindowIdentity(snapshot)
                ? windowService.PlaceWindow(handle, targetRect)
                : WindowOperationResult.Failure("La ventana cambió antes de colocarla en la zona."));
    }

    private void OnHotkeyRegistered(int id)
    {
        logger.Info($"Hotkey registrado mediante RegisterHotKey: {id}.");
    }

    private void OnHotkeyIntercepted(int id)
    {
        var (actionName, configuredValue) = GetHotkeyDescription(id);
        logger.Info($"Hotkey de {actionName} ('{configuredValue}') interceptado mediante WH_KEYBOARD_LL.");
    }

    private void OnHotkeyInterceptionFailed(int id, int errorCode)
    {
        var (actionName, configuredValue) = GetHotkeyDescription(id);
        var message = $"No se pudo instalar la interceptación del hotkey de {actionName} ('{configuredValue}'). Código Win32: {errorCode}.";
        logger.Error(message);
        Console.Error.WriteLine(message);
        startupHotkeyNotice.Add(id, actionName, configuredValue, $"Interceptación fallida. Código Win32 {errorCode}");
    }

    private void ReportScreenshot(string result)
    {
        var parts = result.Split(':', 2);
        var description = parts[0] switch
        {
            "clipboard_ok" => "Imagen copiada al portapapeles",
            "png_ok" => "PNG guardado",
            "png_cancelled" => "Escritura de PNG cancelada",
            "clipboard_allocate" or "clipboard_lock" or "clipboard_error" => "No se pudo preparar el portapapeles",
            "clipboard_open" => "No se pudo abrir el portapapeles",
            "clipboard_empty" => "No se pudo vaciar el portapapeles",
            "clipboard_set_may_be_empty" => "No se pudo copiar la imagen y el portapapeles puede estar vacío",
            "png_local_volume" => "La carpeta de capturas debe estar en una unidad local disponible",
            _ => $"Falló la etapa {parts[0]}"
        };
        var message = parts.Length == 2 ? $"Captura. {description}. Código {parts[1]}." : $"Captura. {description}.";
        if (result is "clipboard_ok" or "png_ok" or "png_cancelled")
        {
            logger.Info(message);
            return;
        }
        logger.Error(message);
        Console.Error.WriteLine(message);
    }

    private void OnHotkeyRegistrationFailed(int id, int errorCode)
    {
        var (actionName, configuredValue) = GetHotkeyDescription(id);
        var message = $"No se pudo registrar el hotkey de {actionName} ('{configuredValue}'). Código Win32: {errorCode}.";
        logger.Error(message);
        Console.Error.WriteLine(message);
        startupHotkeyNotice.Add(id, actionName, configuredValue, $"Código Win32 {errorCode}");
    }

    private (string ActionName, string ConfiguredValue) GetHotkeyDescription(int id) => id switch
    {
        LauncherHotkeyId => ("launcher", configuration.Hotkeys.Launcher),
        WindowSwitcherHotkeyId => ("selector de ventanas", configuration.WindowSwitcher.Hotkey),
        SystemTrayHotkeyId => ("bandeja del sistema", configuration.SystemTray.Hotkey),
        InputLanguageHotkeyId => ("selector de idioma", configuration.InputLanguage.Hotkey),
        RegionScreenshotHotkeyId => ("captura de región", configuration.Screenshots.RegionHotkey),
        FullScreenshotHotkeyId => ("captura de escritorio", configuration.Screenshots.FullHotkey),
        RecoveryHotkeyId => ("recuperación", configuration.Hotkeys.Recovery),
        StatusPanelHotkeyId => ("panel informativo", configuration.StatusPanel.Hotkey),
        TerminalHotkeyId => ("terminal", configuration.Hotkeys.Terminal),
        FilesHotkeyId => ("archivos", configuration.Hotkeys.Files),
        BrowserHotkeyId => ("navegador", configuration.Hotkeys.Browser),
        CloseWindowHotkeyId => ("cerrar ventana", configuration.Hotkeys.CloseWindow),
        >= WorkspaceSwitchHotkeyStart and < WorkspaceSwitchHotkeyStart + 9 => (
            $"cambiar al workspace {id - WorkspaceSwitchHotkeyStart + 1}",
            configuration.WorkspaceHotkeys.Switch[id - WorkspaceSwitchHotkeyStart]),
        >= WorkspaceMoveHotkeyStart and < WorkspaceMoveHotkeyStart + 9 => (
            $"mover al workspace {id - WorkspaceMoveHotkeyStart + 1}",
            configuration.WorkspaceHotkeys.Move[id - WorkspaceMoveHotkeyStart]),
        >= LayoutZoneHotkeyStart and < LayoutZoneHotkeyStart + 9 => (
            $"layout de la zona {id - LayoutZoneHotkeyStart + 1}",
            configuration.LayoutHotkeys.Zones[id - LayoutZoneHotkeyStart]),
        WindowMoveLeftHotkeyId => ("mover ventana a la izquierda", configuration.WindowHotkeys.MoveLeft),
        WindowMoveRightHotkeyId => ("mover ventana a la derecha", configuration.WindowHotkeys.MoveRight),
        WindowMoveUpHotkeyId => ("mover ventana arriba", configuration.WindowHotkeys.MoveUp),
        WindowMoveDownHotkeyId => ("mover ventana abajo", configuration.WindowHotkeys.MoveDown),
        WindowResizeGrowHotkeyId => ("aumentar ventana", configuration.WindowHotkeys.ResizeGrow),
        WindowResizeShrinkHotkeyId => ("reducir ventana", configuration.WindowHotkeys.ResizeShrink),
        WindowMaximizeHotkeyId => ("maximizar ventana", configuration.WindowHotkeys.Maximize),
        WindowRestoreHotkeyId => ("restaurar ventana", configuration.WindowHotkeys.Restore),
        WindowFocusHotkeyId => ("enfocar ventana", configuration.WindowHotkeys.Focus),
        _ => ($"identificador {id}", "desconocido")
    };

    private static bool IsAltTabHotkey(string hotkey) =>
        HotkeyParser.TryParse(hotkey, out var parsed, out _) &&
        HotkeyParser.TryParse("Alt+Tab", out var altTab, out _) && parsed == altTab;

    private void SwitchWorkspace(int workspace)
    {
        _ = CompleteWorkspaceSwitchAsync(workspace);
    }

    private void OnWorkspaceManagerChanged(object? sender, EventArgs args)
    {
        if (!messageLoop.TryPost(() => minimizedWindowVisibilityService?.Synchronize()))
            logger.Error("No se pudo publicar la sincronización de ventanas minimizadas.");
    }

    private async Task CompleteWorkspaceSwitchAsync(int workspace)
    {
        var pending = workspaceManager.SwitchToAsync(workspace);
        if (await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false) != pending)
            logger.Error("El cambio de workspace sigue pendiente en Windows; se rechazarán operaciones adicionales.");
        var result = await pending.ConfigureAwait(false);
        if (!messageLoop.TryPost(() => CompleteWorkspaceSwitch(workspace, result)))
            logger.Error("No se pudo publicar el resultado del cambio de workspace.");
    }

    private void CompleteWorkspaceSwitch(int workspace, WorkspaceOperationResult result)
    {
        if (result.Succeeded)
        {
            statusPanelWindow?.AnnounceWorkspace(workspace);
            minimizedWindowVisibilityService?.Synchronize();
            systemTrayService.RefreshMinimizedWindows();
            logger.Info($"Workspace activo: {workspace}.");
        }
        else
        {
            logger.Error($"No se pudo cambiar al workspace {workspace}: {result.Error}");
        }
    }

    private void MoveForegroundToWorkspace(int workspace)
    {
        _ = CompleteWorkspaceMoveAsync(workspace);
    }

    private async Task CompleteWorkspaceMoveAsync(int workspace)
    {
        var pending = workspaceManager.MoveForegroundToAsync(workspace);
        if (await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false) != pending)
            logger.Error("El movimiento de ventana sigue pendiente en Windows; se rechazarán operaciones adicionales.");
        var result = await pending.ConfigureAwait(false);
        if (!messageLoop.TryPost(() => CompleteWorkspaceMove(workspace, result)))
            logger.Error("No se pudo publicar el resultado del movimiento de ventana.");
    }

    private void CompleteWorkspaceMove(int workspace, WorkspaceOperationResult result)
    {
        if (result.Succeeded)
        {
            minimizedWindowVisibilityService?.Synchronize();
            systemTrayService.RefreshMinimizedWindows();
            logger.Info($"Ventana activa movida al workspace {workspace}.");
        }
        else
        {
            logger.Error($"No se pudo mover la ventana activa al workspace {workspace}: {result.Error}");
        }
    }

    private void PlaceActiveWindowInZone(int zoneNumber)
    {
        if (!windowService.TryGetActiveMonitor(out var monitor, out var error))
        {
            logger.Error($"No se pudo obtener el monitor para la zona {zoneNumber}: {error}");
            Console.Error.WriteLine($"No se pudo colocar la ventana en la zona {zoneNumber}: {error}");
            return;
        }

        if (!layoutZoneCatalog.TryGetZone(monitor.Id, monitor.IsPrimary, zoneNumber, out var zone))
        {
            logger.Error($"No existe una zona de layout numerada {zoneNumber} para el monitor '{monitor.Id}'.");
            Console.Error.WriteLine($"No existe una zona de layout numerada {zoneNumber} para el monitor '{monitor.Id}'.");
            return;
        }

        var targetRect = LayoutZoneCalculator.ToWindowRect(zone, desktopAreaPolicy.GetArea(monitor));
        RunForegroundWindowOperation(() => windowService.PlaceActiveWindow(targetRect));
    }

    private void OpenSystemTray()
    {
        if (systemTrayService.TryOpen(out var error))
        {
            logger.Info("Se solicitó acceso a la bandeja del sistema.");
            return;
        }

        logger.Error($"No se pudo abrir la bandeja del sistema: {error}");
        Console.Error.WriteLine($"No se pudo abrir la bandeja del sistema: {error}");
    }

    private void OpenSystemTrayFromPointer()
    {
        if (systemTrayService.TryOpenFromPointer(out var error))
        {
            logger.Info("Se solicitó acceso a la bandeja del sistema mediante el panel.");
            return;
        }

        logger.Error($"No se pudo abrir la bandeja del sistema: {error}");
        Console.Error.WriteLine($"No se pudo abrir la bandeja del sistema: {error}");
    }

    private void OnDockItemRequested(string action)
    {
        logger.Info($"Acción del dock solicitada: {action}.");
        if (!IsSessionConfirmationAction(action))
            CancelSessionConfirmation();
        if (!action.Equals("network", StringComparison.OrdinalIgnoreCase))
            systemTrayService.Close();
        switch (action.Trim().ToLowerInvariant())
        {
            case "terminal": ReportLaunchFailure("terminal", actions.LaunchTerminal()); break;
            case "files": ReportLaunchFailure("administrador de archivos", actions.LaunchFiles()); break;
            case "browser": ReportLaunchFailure("navegador", actions.LaunchBrowser()); break;
            case "launcher": ReportLaunchFailure("launcher", actions.LaunchLauncher()); break;
            case "input-language": OpenInputLanguageSelector(); break;
            case "network":
                if (!systemTrayService.TryOpenNetworkMenu(out var networkError) && networkError is not null)
                    logger.Error(networkError);
                break;
            case "wallpaper":
                if (!systemTrayService.TryOpenWallpaperMenu(out var wallpaperError) && wallpaperError is not null)
                    logger.Error(wallpaperError);
                break;
            case "windows":
                if (!systemTrayService.TryOpenMinimizedWindowsMenu(out var windowsError) && windowsError is not null)
                    logger.Error(windowsError);
                break;
            case "logout": RequestSessionAction(SessionAction.Logout); break;
            case "shutdown": RequestSessionAction(SessionAction.Shutdown); break;
            case "restart": RequestSessionAction(SessionAction.Restart); break;
            case "exit-shell": RequestSessionAction(SessionAction.ExitShell); break;
            case "recovery": OnRecoveryRequested(); break;
            default: logger.Error($"Acción del dock no reconocida: {action}."); break;
        }
    }

    internal static bool IsSessionConfirmationAction(string action) =>
        action.Trim().ToLowerInvariant() is "logout" or "shutdown" or "restart" or "exit-shell";

    private bool ExecuteSessionAction(SessionAction action)
    {
        try
        {
            if (supervisor is not null && !supervisor.Send(new(SupervisorCommand.SessionIntent, Flag: true)).Success)
                return false;
            if (supervisor is not null && !supervisor.CanLaunchSessionAction) return false;
            var result = sessionActions.Execute(action, confirmed: true);
            if (!result.Succeeded && supervisor is not null)
                supervisor.Send(new(SupervisorCommand.SessionIntent, Flag: false));
            return result.Succeeded;
        }
        catch (Exception exception)
        {
            logger.Error("No se pudo coordinar la acción de sesión.", exception);
            return false;
        }
    }

    private void RequestSessionAction(SessionAction action)
    {
        if (sessionConfirmation.Status == SessionConfirmationStatus.AwaitingConfirmation &&
            sessionConfirmation.PendingAction == action)
        {
            statusPanelWindow?.SetSessionConfirmation(SessionConfirmationStatus.Executing, action);
            logger.Info($"Ejecutando acción de sesión confirmada: {action}.");
            _ = sessionConfirmation.ConfirmAsync(confirmedAction => confirmedAction == SessionAction.ExitShell
                ? BeginStop(recoverExplorer: true)
                : Task.FromResult(ExecuteSessionAction(confirmedAction))).ContinueWith(task =>
            {
                if (!task.Result) logger.Error($"La acción de sesión no pudo ejecutarse: {action}.");
                if (action != SessionAction.ExitShell || !task.Result)
                    statusPanelWindow?.SetSessionConfirmation(sessionConfirmation.Status, sessionConfirmation.PendingAction);
            }, TaskScheduler.Default);
            return;
        }

        if (sessionConfirmation.Request(action))
        {
            statusPanelWindow?.SetSessionConfirmation(sessionConfirmation.Status, sessionConfirmation.PendingAction);
            logger.Info($"Se solicitó confirmación para la acción de sesión: {action}. Repite la acción para confirmar.");
        }
        else
        {
            statusPanelWindow?.SetSessionConfirmation(sessionConfirmation.Status, sessionConfirmation.PendingAction);
            logger.Info($"Se canceló la confirmación pendiente al solicitar otra acción de sesión: {action}.");
        }
    }

    private void CancelSessionConfirmation()
    {
        if (sessionConfirmation.Cancel())
        {
            statusPanelWindow?.SetSessionConfirmation(sessionConfirmation.Status, sessionConfirmation.PendingAction);
            logger.Info("Se canceló la confirmación de sesión.");
        }
    }

    private void OnSystemTrayVisibilityChanged(bool isVisible)
    {
        statusPanelWindow?.SetMenuActive("system-tray", isVisible);
    }

    private void OnPackagedApplicationActivationFailed(object? sender, PackagedApplicationActivationFailedEventArgs args)
    {
        if (!messageLoop.IsOnMessageLoopThread)
        {
            if (!messageLoop.TryPost(() => OnPackagedApplicationActivationFailed(sender, args)))
                logger.Error("No se pudo publicar el fallo de activación empaquetada.");
            return;
        }
        var result = args.Result;
        var detail = $"Falló la activación MSIX/UWP de '{args.Application.DisplayName}': " +
                     $"AUMID='{args.Application.AppUserModelId}', etapa={result.Stage}, " +
                     $"HRESULT={result.HResultHex}, timeout={(result.TimedOut ? "sí" : "no")}, detalle={result.Message}";
        logger.Error(detail);
        Console.Error.WriteLine(detail);

        StartupNoticeWindow.ShowError("No se pudo abrir " + args.Application.DisplayName, detail);
    }

    private void OpenInputLanguageSelector()
    {
        if (systemTrayService.TryOpenInputLanguageSelector(out var error))
        {
            logger.Info("Se solicitó acceso al selector de idioma.");
            return;
        }

        logger.Error($"No se pudo abrir el selector de idioma: {error}");
        Console.Error.WriteLine($"No se pudo abrir el selector de idioma: {error}");
    }

    private void ReportWindowOperation(WindowOperationResult result)
    {
        if (!result.Succeeded)
        {
            logger.Error($"No se pudo operar sobre la ventana activa: {result.Error}");
            Console.Error.WriteLine($"No se pudo operar sobre la ventana activa: {result.Error}");
        }
    }

    private void OnApplicationSelected(ApplicationEntry application)
    {
        if (applicationLauncher is null)
        {
            return;
        }

        benchmarkRecorder.Record("application_requested", new { application.DisplayName, application.Target, application.Arguments });
        if (application.ActivationKind == ApplicationActivationKind.ShellApplication &&
            !string.IsNullOrWhiteSpace(application.AppUserModelId))
        {
            if (Interlocked.CompareExchange(ref packagedLaunchInProgress, 1, 0) != 0)
            {
                Console.Error.WriteLine("Ya hay una activación empaquetada en curso.");
                return;
            }
            _ = Task.Run(() =>
            {
                try { applicationLauncher.Launch(application); }
                catch (Exception exception) { logger.Error("Falló la activación empaquetada.", exception); }
                finally { Volatile.Write(ref packagedLaunchInProgress, 0); }
            });
            return;
        }
        var result = applicationLauncher.Launch(application);

        if (!result.Succeeded)
        {
            Console.Error.WriteLine($"No se pudo iniciar '{application.DisplayName}': {result.Error}");
        }
    }

    private void OnApplicationCatalogRefreshed(object? sender, ApplicationCatalogRefreshMetrics metrics)
    {
        logger.Info($"Catálogo de aplicaciones actualizado ({metrics.Source}): {metrics.TotalEntries} entradas; " +
                    $"Menú Inicio={metrics.StartMenuEntries}, AppsFolder={metrics.ShellEntries}, " +
                    $"duración={metrics.DurationMilliseconds:F1} ms, COM={metrics.ComDurationMilliseconds:F1} ms.");
        benchmarkRecorder.Record("application_catalog_refresh", new
        {
            metrics.Source, metrics.StartMenuEntries, metrics.ShellEntries, metrics.TotalEntries,
            metrics.ComEnumerationAttempts, metrics.ComEnumerationFailures,
            metrics.DurationMilliseconds, metrics.ComDurationMilliseconds, metrics.AllocatedBytes
        });
    }

    private void CloseActiveWindow()
    {
        var result = windowService.CloseActiveWindow();

        if (result.Succeeded)
        {
            logger.Info("Se solicitó el cierre de la ventana activa mediante WM_CLOSE.");
            return;
        }

        logger.Error($"No se pudo cerrar la ventana activa: {result.Error}");
        Console.Error.WriteLine($"No se pudo cerrar la ventana activa: {result.Error}");
    }

    private void OnCommandRequested(string command)
    {
        benchmarkRecorder.Record("command_requested", new { command });
        var result = actions.LaunchCommand(command);

        if (!result.Succeeded)
        {
            Console.Error.WriteLine($"No se pudo ejecutar el comando: {result.Error}");
        }
    }

    private static void ReportLaunchFailure(string actionName, ProcessLaunchResult result)
    {
        if (!result.Succeeded)
        {
            Console.Error.WriteLine($"No se pudo iniciar {actionName}: {result.Error}");
        }
    }

    private void OnFatalError(Exception exception)
    {
        abnormalTermination = true;
        terminationReason = "fatal_error";
        var startupSnapshot = startupProgress?.Snapshot;
        if (startupSnapshot?.Status == StartupProgressStatus.InProgress && startupSnapshot.CurrentModule is StartupModule module)
        {
            try
            {
                startupProgress!.ReportError(module, $"Falló {module}.", exception);
            }
            catch (InvalidOperationException)
            {
                // El error puede haber sido informado por otra capa del arranque.
            }
        }
        benchmarkRecorder.Record("fatal_error", new { exception.Message, exception.StackTrace });
        logger.Error("Error no controlado en TenchyShell.", exception);
        Console.Error.WriteLine($"Error no controlado: {exception.Message}");
        RequestStop();
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs args)
    {
        if (args.ExceptionObject is Exception exception)
        {
            logger.Error("Excepción no controlada del proceso.", exception);
            abnormalTermination = true;
            terminationReason = "unhandled_exception";
            benchmarkRecorder.Record("unhandled_exception", new { exception.Message, exception.StackTrace, isTerminating = args.IsTerminating });
        }
        else
        {
            logger.Error($"Excepción no controlada del proceso: {args.ExceptionObject}.");
            abnormalTermination = true;
            terminationReason = "unhandled_exception";
            benchmarkRecorder.Record("unhandled_exception", new { exception = args.ExceptionObject?.ToString(), isTerminating = args.IsTerminating });
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs args)
    {
        logger.Error("Excepción no observada de una tarea.", args.Exception);
        benchmarkRecorder.Record("unobserved_task_exception", new { exception = args.Exception.ToString() });
        args.SetObserved();
    }

    private void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs args)
    {
        args.Cancel = true;
        logger.Info("Cierre solicitado mediante Ctrl+C.");
        terminationReason = "ctrl_c";
        explorerTransitionCancellation.Cancel();
        CancelSupervisedTransition();
        if (!messageLoop.TryPost(() =>
        {
            if (explorerTransitionInProgress) return;
            if (explorerRecoveryInProgress)
            {
                closeAfterExplorerRecovery = true;
                return;
            }
            _ = BeginStop(recoverExplorer: true);
        }))
        {
            _ = BeginStop(recoverExplorer: true);
        }
    }

    private void CancelSupervisedTransition()
    {
        if (supervisor is null || !explorerTransitionInProgress) return;
        _ = Task.Run(() =>
        {
            try { supervisor.Send(new(SupervisorCommand.CancelTransition)); }
            catch (Exception exception) { logger.Error("No se pudo cancelar la transición supervisada.", exception); }
        });
    }

    private void RequestStop() => _ = BeginStop(recoverExplorer: false);

    private void OnSupervisorUnavailable()
    {
        logger.Error("El supervisor terminó. Se solicita el cierre ordenado del host.");
        if (Interlocked.Exchange(ref supervisorExitRetryScheduled, 1) == 0)
            _ = Task.Run(async () =>
            {
                Task<bool>? pending;
                lock (workspaceShutdownGate) pending = workspaceShutdownTask;
                try { await RetryStopAfterSupervisorExitAsync(pending, () => BeginStop(recoverExplorer: true)).ConfigureAwait(false); }
                catch (Exception exception) { logger.Error("No se pudo cerrar tras la salida del supervisor.", exception); }
            });
    }

    internal static async Task<bool> RetryStopAfterSupervisorExitAsync(Task<bool>? pending, Func<Task<bool>> retry)
    {
        if (pending is not null && await pending.ConfigureAwait(false)) return true;
        return await retry().ConfigureAwait(false);
    }

    private void OnSessionResumed()
    {
        deferredStop.Resume();
        ScheduleSessionStopRetry();
    }

    private void ScheduleSessionStopRetry()
    {
        if (!deferredStop.TrySchedule(out var signal)) return;
        _ = Task.Run(async () =>
        {
            var completed = false;
            try
            {
                // Esperar el cierre anterior evita perder la reanudación si llegó
                // mientras se restauraban los workspaces.
                Task<bool>? pending;
                lock (workspaceShutdownGate) pending = workspaceShutdownTask;
                if (pending is not null) await pending.ConfigureAwait(false);
                completed = await RetryDeferredStopAsync(
                    () => deferredStop.Pending,
                    () =>
                    {
                        var observed = deferredStop.SignalVersion;
                        if (supervisor is null || supervisor.CanLaunchSessionAction) return true;
                        deferredStop.Defer(true, observed);
                        if (supervisor.CanLaunchSessionAction) OnSessionResumed();
                        return false;
                    },
                    () =>
                    {
                        // Solo una nueva suspensión puede renovar la intención.
                        deferredStop.Clear();
                        return BeginStop(recoverExplorer: true);
                    },
                    () => Task.Delay(150),
                    () => deferredStop.Waiting).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                deferredStop.Clear();
                logger.Error("Falló el reintento del cierre tras reanudar la sesión.", exception);
            }
            finally
            {
                // La señal y la limpieza se deciden juntas para no perder una reanudación.
                if (deferredStop.FinishSchedule(signal, completed)) ScheduleSessionStopRetry();
            }
        });
    }

    internal static async Task<bool> RetryDeferredStopAsync(Func<bool> pending, Func<bool> canResume,
        Func<Task<bool>> stop, Func<Task> delay, Func<bool>? waitForSignal = null)
    {
        for (var attempt = 0; attempt < 3 && pending() && canResume(); attempt++)
        {
            if (await stop().ConfigureAwait(false)) return true;
            if (!pending() || waitForSignal?.Invoke() == true) return false;
            if (attempt < 2) await delay().ConfigureAwait(false);
        }
        return false;
    }

    private sealed class SessionExitDeferredException(bool waitForSignal, long signal) : Exception
    {
        public bool WaitForSignal { get; } = waitForSignal;
        public long Signal { get; } = signal;
    }

    private void ClearDeferredStop()
    {
        deferredStop.Clear();
    }

    private bool PrepareSupervisorExit()
    {
        if (supervisor is null || supervisor.HasExited) return true;
        try
        {
            var signal = deferredStop.SignalVersion;
            var reply = supervisor.Send(new(SupervisorCommand.PrepareExit));
            if (!reply.Success && reply.Retryable) throw new SessionExitDeferredException(reply.SessionPending, signal);
            return reply.Success;
        }
        catch (Exception) when (supervisor.HasExited) { return true; }
    }

    private Task<bool> BeginStop(bool recoverExplorer)
    {
        var signal = deferredStop.SignalVersion;
        if (supervisor is not null && !supervisor.CanLaunchSessionAction)
        {
            deferredStop.Defer(true, signal);
            if (supervisor.CanLaunchSessionAction) OnSessionResumed();
            return Task.FromResult(false);
        }
        lock (workspaceShutdownGate)
        {
            if (workspaceShutdownInProgress != 0)
                return workspaceShutdownTask ?? Task.FromResult(false);
            workspaceShutdownInProgress = 1;
            workspaceShutdownTask = RestoreAndStopAsync(recoverExplorer);
            return workspaceShutdownTask;
        }
    }

    private async Task<bool> RestoreAndStopAsync(bool recoverExplorer)
    {
        var prepared = false;
        var supervisorPrepared = false;
        try
        {
            var restore = workspaceManager.RestoreForShutdownAsync(
                minimizedWindowVisibilityService is null ? null : minimizedWindowVisibilityService.RestoreHiddenForShutdown);
            if (await Task.WhenAny(restore, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false) != restore)
            {
                const string message = "El cierre espera una operación de ventanas que Windows aún no ha terminado; la recuperación sigue disponible.";
                logger.Error(message);
                Console.Error.WriteLine(message);
            }
            var restored = await restore.ConfigureAwait(false);
            prepared = restored.Succeeded;
            Func<Task<bool>>? recover = null;
            if (recoverExplorer && explorerStoppedByShell && !suppressAutomaticExplorerRecovery)
            {
                recover = async () =>
                {
                    var recovered = await explorerRecovery.RunAsync(waitForPendingExit: false).ConfigureAwait(false);
                    if (recovered)
                    {
                        explorerStoppedByShell = false;
                        desktopAreaPolicy.UseMonitorArea = false;
                    }
                    return recovered;
                };
            }
            var result = await CompleteRestorationAndStopAsync(
                Task.FromResult(restored), () =>
                {
                    if (!PrepareSupervisorExit())
                        throw new InvalidOperationException("El supervisor rechazó la preparación de cierre.");
                    supervisorPrepared = true;
                    // PostMessage es seguro desde el worker y devuelve el resultado real.
                    return messageLoop.TryStop();
                }, recover).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                if (supervisorPrepared) CancelSupervisorExit();
                ClearDeferredStop();
                if (prepared) workspaceManager.CancelPreparedShutdown();
                logger.Error($"No se completó la preparación del cierre: {result.Error}");
                Console.Error.WriteLine($"No se completó la preparación del cierre: {result.Error}");
                lock (workspaceShutdownGate) workspaceShutdownInProgress = 0;
                return false;
            }
            return true;
        }
        catch (SessionExitDeferredException deferred)
        {
            if (prepared) workspaceManager.CancelPreparedShutdown();
            deferredStop.Defer(deferred.WaitForSignal, deferred.Signal);
            lock (workspaceShutdownGate) workspaceShutdownInProgress = 0;
            if (!deferredStop.Waiting && (supervisor is null || supervisor.CanLaunchSessionAction))
                ScheduleSessionStopRetry();
            return false;
        }
        catch (Exception exception)
        {
            ClearDeferredStop();
            CancelSupervisorExit();
            if (prepared) workspaceManager.CancelPreparedShutdown();
            logger.Error("Falló la preparación de cierre de workspaces.", exception);
            lock (workspaceShutdownGate) workspaceShutdownInProgress = 0;
            return false;
        }
    }

    private void CancelSupervisorExit()
    {
        if (supervisor is null || supervisor.HasExited) return;
        try
        {
            if (!supervisor.Send(new(SupervisorCommand.CancelExit)).Success) supervisor.AbandonChannel();
        }
        catch (Exception exception)
        {
            logger.Error("No se pudo cancelar el cierre supervisado.", exception);
            supervisor.AbandonChannel();
        }
    }

    internal static async Task<WorkspaceOperationResult> CompleteRestorationAndStopAsync(
        Task<WorkspaceOperationResult> restoration,
        Func<bool> stop,
        Func<Task<bool>>? recoverExplorer = null)
    {
        var result = await restoration.ConfigureAwait(false);
        if (result.Succeeded && recoverExplorer is not null && !await recoverExplorer().ConfigureAwait(false))
            return WorkspaceOperationResult.Failure("Se conserva TenchyShell activo porque no se pudo recuperar Explorer.");
        if (result.Succeeded && !stop())
            return WorkspaceOperationResult.Failure("Windows rechazó WM_CLOSE. Se conserva TenchyShell activo.");

        return result;
    }

    private void LogOptionalComponentState()
    {
        logger.Info($"Estado efectivo del dock: {(optionalComponents.DockEnabled ? "habilitado" : "deshabilitado")}.");
        if (!optionalComponents.DockEnabled)
        {
            logger.Info($"Dock opcional deshabilitado; no se creará su superficie ni se registrará su hotkey. Motivo: {optionalComponents.DockDisabledReason}");
        }

        logger.Info($"Estado efectivo del buscador de aplicaciones: {(optionalComponents.ApplicationSearchEnabled ? "habilitado" : "deshabilitado")}.");
        if (!optionalComponents.ApplicationSearchEnabled)
        {
            logger.Info($"Buscador de aplicaciones opcional deshabilitado; no se crearán catálogo ni launcher. Motivo: {optionalComponents.ApplicationSearchDisabledReason}");
        }
    }
}

internal sealed class ExplorerRecoveryCoordinator(Func<bool, bool> recover)
{
    private readonly object gate = new();
    private Task<bool>? pending;

    public Task<bool> RunAsync(bool waitForPendingExit)
    {
        lock (gate)
        {
            if (pending is { IsCompleted: false }) return pending;
            return pending = Task.Run(() => recover(waitForPendingExit));
        }
    }
}
