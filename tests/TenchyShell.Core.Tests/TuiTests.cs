using System.Text;
using TenchyShell.Core.Configuration;
using TenchyShell.Core.Logging;
using TenchyShell.Core.Diagnostics;
using TenchyShell.Tui;
using TenchyShell.Core.Yazi;
using Xunit;

namespace TenchyShell.Core.Tests;

public sealed class TuiTests
{
    [Fact]
    public void TuiArgumentParserRequiresExactlyOneTomlPath()
    {
        Assert.True(TuiArgumentParser.TryGetConfigurationPath(
            new[] { "--tui", "settings.toml" }, out var path, out var error));
        Assert.Equal("settings.toml", path);
        Assert.Null(error);
        Assert.False(TuiArgumentParser.TryGetConfigurationPath(
            new[] { "--tui" }, out _, out error));
        Assert.Contains("ruta", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TuiMenuWrapsSelectionInBothDirections()
    {
        var menu = new TuiMenu(new[]
        {
            new TuiMenuItem("one", "Uno"),
            new TuiMenuItem("two", "Dos")
        });

        menu.MovePrevious();
        Assert.Equal("two", menu.SelectedItem!.Id);
        menu.MoveNext();
        menu.MoveNext();
        Assert.Equal("two", menu.SelectedItem!.Id);
    }

    [Fact]
    public void TuiListViewportKeepsSelectionVisibleAndSupportsPages()
    {
        var viewport = new TuiListViewport();
        viewport.SetItems(10, 3, resetSelection: true);

        viewport.Move(2);
        Assert.Equal(2, viewport.SelectedIndex);
        Assert.Equal(0, viewport.Offset);
        viewport.Move(1);
        Assert.Equal(1, viewport.Offset);
        Assert.Equal("Atajos 2–4 de 10", viewport.RangeText());

        viewport.PageDown();
        Assert.Equal(6, viewport.SelectedIndex);
        Assert.Equal(4, viewport.Offset);
        viewport.Home();
        Assert.Equal(0, viewport.SelectedIndex);
        Assert.Equal(0, viewport.Offset);
        viewport.End();
        Assert.Equal(9, viewport.SelectedIndex);
        Assert.Equal(7, viewport.Offset);
    }

    [Fact]
    public void TuiListViewportNormalizesEmptyAndResizedLists()
    {
        var viewport = new TuiListViewport();
        viewport.SetItems(0, 4, resetSelection: true);
        Assert.Equal(-1, viewport.SelectedIndex);
        Assert.Empty(viewport.VisibleIndexes());

        viewport.SetItems(20, 5, resetSelection: true);
        viewport.End();
        viewport.SetItems(20, 2);
        Assert.InRange(viewport.SelectedIndex, 0, 19);
        Assert.InRange(viewport.Offset, 0, 18);
        Assert.Contains(viewport.SelectedIndex, viewport.VisibleIndexes());
    }

    [Fact]
    public void TelemetrySummaryScriptLocatorOnlyUsesApplicationDirectory()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var fakeScripts = Path.Combine(directory, "scripts");
            Directory.CreateDirectory(fakeScripts);
            File.WriteAllText(Path.Combine(fakeScripts, TelemetrySummaryScriptLocator.ScriptFileName), "# outside product");

            var applicationDirectory = Path.Combine(directory, "app");
            Assert.Null(TelemetrySummaryScriptLocator.Find(applicationDirectory));
            Assert.Null(TelemetrySummaryScriptLocator.Find("relative"));

            var installedScripts = Path.Combine(applicationDirectory, "scripts");
            Directory.CreateDirectory(installedScripts);
            var installedScript = Path.Combine(installedScripts, TelemetrySummaryScriptLocator.ScriptFileName);
            File.WriteAllText(installedScript, "# product");

            Assert.Equal(installedScript, TelemetrySummaryScriptLocator.Find(applicationDirectory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TelemetrySummaryScriptIsDistributedWithApplicationBinaries()
    {
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "scripts", TelemetrySummaryScriptLocator.ScriptFileName),
            TelemetrySummaryScriptLocator.Find());
    }

    [Fact]
    public void YaziViewScrollsReloadsAndExitsWithRedirectedAnsiInput()
    {
        var generation = 0;
        YaziShortcutReadResult ReadResult()
        {
            generation++;
            var shortcuts = Enumerable.Range(1, generation == 1 ? 20 : 3)
                .Select(index => new YaziShortcut("mgr", "keymap", $"k{index}", $"run{index}", $"desc{index}"))
                .ToArray();
            return new(new("C:\\yazi", "C:\\yazi\\keymap.toml", true), YaziShortcutLoadStatus.Loaded, shortcuts, Array.Empty<string>());
        }

        using var input = new StringReader("\x1b[B\x1b[B\x1b[B\x1b[B\r\x1b[6~r\x1b\x1b");
        using var output = new StringWriter();
        var tui = new TuiApplication(
            ShellConfiguration.CreateDefault(), Array.Empty<string>(), "config.toml", new NullLogger(), input, output,
            yaziReader: ReadResult, widthProvider: () => 80, heightProvider: () => 15);

        Assert.Equal(0, tui.RunInteractive());
        var rendered = output.ToString();
        Assert.Contains("Atajos 1–4 de 20", rendered);
        Assert.Contains("Atajos 2–5 de 20", rendered);
        Assert.Contains("Atajos 1–3 de 3", rendered);
        Assert.Contains("run5", rendered);
        Assert.Contains("TUI finalizada", rendered);
        Assert.Equal(2, generation);
    }

    [Fact]
    public void TuiValueResolverRendersConfiguredHotkeyAndMissingValuesClearly()
    {
        var configuration = ShellConfiguration.CreateDefault();

        Assert.Equal("Win+Enter", TuiValueResolver.Resolve(configuration, "hotkeys.terminal", "config.toml"));
        Assert.Contains("ausente", TuiValueResolver.Resolve(configuration, "unknown.value", "config.toml"));
    }

    [Fact]
    public void WidgetOutputLimiterTruncatesByUtf8Bytes()
    {
        var result = WidgetOutputLimiter.Limit("áéí", 4);

        Assert.True(result.Truncated);
        Assert.Equal(4, Encoding.UTF8.GetByteCount(result.Output));
    }

    [Fact]
    public async Task ExternalWidgetReportsTruncatedOutput()
    {
        var widget = new TuiWidgetConfiguration
        {
            Command = "powershell.exe",
            Arguments = new[] { "-NoProfile", "-Command", "[Console]::Out.Write('abcdefgh')" },
            MaxOutputBytes = 4,
            TimeoutMilliseconds = 10000
        };

        var result = await new ExternalWidgetCommandRunner().ExecuteAsync(widget);

        Assert.True(result.Succeeded);
        Assert.True(result.Truncated);
        Assert.Equal("abcd", result.Output);
    }

    [Fact]
    public void TuiConfigurationLoadsStaticConfigurationAndCommandWidgets()
    {
        var directory = CreateTemporaryDirectory();
        var path = Path.Combine(directory, "tui.toml");
        try
        {
            File.WriteAllText(path, """
                [tui]
                enabled = true
                title = "Panel"

                [[tui.widgets]]
                id = "hello"
                title = "Saludo"
                type = "static"
                source = "Hola"

                [[tui.widgets]]
                id = "hotkey"
                title = "Terminal"
                type = "configuration"
                source = "hotkeys.terminal"

                [[tui.widgets]]
                id = "external"
                title = "Proceso"
                type = "command"
                command = "cmd.exe"
                arguments = ["/c", "echo", "ok"]
                timeout_ms = 1000
                max_output_bytes = 128
                """);

            var result = new TomlConfigurationProvider(new NullLogger()).Load(path);

            Assert.True(result.IsValid, string.Join(Environment.NewLine, result.Errors));
            Assert.Equal(Path.GetFullPath(path), result.Configuration.ConfigurationPath);
            Assert.Equal(3, result.Configuration.Tui.Widgets.Count);
            Assert.Equal(TuiWidgetType.Command, result.Configuration.Tui.Widgets[2].Type);
            Assert.Equal(new[] { "/c", "echo", "ok" }, result.Configuration.Tui.Widgets[2].Arguments);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void InvalidTuiWidgetConfigurationReportsDuplicatesAndCommandErrors()
    {
        var directory = CreateTemporaryDirectory();
        var path = Path.Combine(directory, "invalid-tui.toml");
        try
        {
            File.WriteAllText(path, """
                [tui]
                title = ""

                [[tui.widgets]]
                id = "same"
                title = "Uno"
                type = "command"

                [[tui.widgets]]
                id = "same"
                title = "Dos"
                type = "unknown"
                """);

            var result = new TomlConfigurationProvider(new NullLogger()).Load(path);

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, error => error.Contains("tui.title"));
            Assert.Contains(result.Errors, error => error.Contains("duplicado"));
            Assert.Contains(result.Errors, error => error.Contains("command"));
            Assert.Contains(result.Errors, error => error.Contains("tui.widgets.same.type"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TuiCanExitWithEscapeAndLeavesAReadableMessage()
    {
        using var input = new StringReader("\x1b");
        using var output = new StringWriter();
        var tui = new TuiApplication(
            ShellConfiguration.CreateDefault(),
            Array.Empty<string>(),
            "C:\\config.toml",
            new NullLogger(),
            input,
            output);

        Assert.Equal(0, tui.RunInteractive());
        Assert.Contains("TUI finalizada", output.ToString());
    }

    [Fact]
    public void TelemetryViewIsAvailableAndReportsMissingScriptWithoutEndingTui()
    {
        using var input = new StringReader("\x1b[B\x1b[B\x1b[B\r\x1b\x1b");
        using var output = new StringWriter();
        var tui = new TuiApplication(
            ShellConfiguration.CreateDefault(),
            Array.Empty<string>(),
            "C:\\config.toml",
            new NullLogger(),
            input,
            output,
            telemetryScriptPathResolver: () => null);

        Assert.Contains(tui.MainMenu.Items, item => item.Id == "telemetry");
        Assert.Equal(0, tui.RunInteractive());
        Assert.Contains("Telemetría de sesión", output.ToString());
        Assert.Contains("No se encontró scripts", output.ToString());
        Assert.Contains("TUI finalizada", output.ToString());
    }

    [Fact]
    public void MainMenuContainsLocalApiAndDisabledViewShowsGuidance()
    {
        using var input = new StringReader("\x1b");
        using var output = new StringWriter();
        var tui = new TuiApplication(ShellConfiguration.CreateDefault(), Array.Empty<string>(), "config.toml", new NullLogger(), input, output);

        Assert.Contains(tui.MainMenu.Items, item => item.Id == "api");
        tui.HandleKey(ConsoleKey.DownArrow);
        tui.HandleKey(ConsoleKey.Enter);
        Assert.Equal(0, tui.RunInteractive());
        Assert.Contains("API local de TenchyShell", output.ToString());
        Assert.Contains("API está deshabilitada", output.ToString());
        Assert.Contains("enabled = true", output.ToString());
    }

    [Fact]
    public async Task ApiCallbacksDoNotBlockConnectionOrDisconnection()
    {
        var client = new CallbackDuringConnectionClient();
        using var output = new StringWriter();
        var tui = new TuiApplication(
            new ShellConfiguration { Api = new LocalApiConfiguration { Enabled = true } },
            Array.Empty<string>(), "config.toml", new NullLogger(),
            new StringReader("\u001b"), output, apiClientFactory: () => client);

        await Task.Run(() =>
        {
            tui.HandleKey(ConsoleKey.DownArrow);
            tui.HandleKey(ConsoleKey.Enter);
            tui.HandleKey(ConsoleKey.Escape);
        }).WaitAsync(TimeSpan.FromSeconds(3));

        Assert.True(client.Disconnected);
    }

    [Fact]
    public async Task ApiBurstDuringConnectionRendersLatestSnapshot()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var rendered = new ManualResetEventSlim();
        var client = new BurstApiClient(entered, release);
        using var output = new SnapshotWriter(rendered);
        var tui = new TuiApplication(
            new ShellConfiguration { Api = new LocalApiConfiguration { Enabled = true } },
            Array.Empty<string>(), "config.toml", new NullLogger(),
            new StringReader("\u001b"), output, apiClientFactory: () => client);
        var connecting = Task.Run(() => { tui.HandleKey(ConsoleKey.DownArrow); tui.HandleKey(ConsoleKey.Enter); });
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            await Task.Run(() =>
            {
                for (var index = 1; index <= 1000; index++) client.Emit(index);
            }).WaitAsync(TimeSpan.FromSeconds(5));
            // El render sigue retenido por la suscripción. Sólo queda el último snapshot.
            var pending = typeof(TuiApplication).GetField("pendingApiSnapshot",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var snapshot = Assert.IsType<TenchyShell.Core.LocalApi.LocalApiSnapshot>(pending!.GetValue(tui));
            Assert.Equal(1000, snapshot.ActiveWorkspace);
        }
        finally { release.Set(); }
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(rendered.Wait(TimeSpan.FromSeconds(5)));
        tui.HandleKey(ConsoleKey.Escape);
    }

    [Fact]
    public async Task DelayedSubscriptionContinuationDoesNotReplaceLaterEvent()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var rendered = new ManualResetEventSlim();
        var client = new BurstApiClient(entered, release);
        using var output = new SnapshotWriter(rendered, 2);
        var tui = new TuiApplication(
            new ShellConfiguration { Api = new LocalApiConfiguration { Enabled = true } },
            Array.Empty<string>(), "config.toml", new NullLogger(),
            new StringReader("\u001b"), output, apiClientFactory: () => client);
        var connecting = Task.Run(() => { tui.HandleKey(ConsoleKey.DownArrow); tui.HandleKey(ConsoleKey.Enter); });
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            client.EmitInitial(1);
            client.Emit(2);
        }
        finally { release.Set(); }
        await connecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(rendered.Wait(TimeSpan.FromSeconds(5)));
        Assert.DoesNotContain("Workspace activo: 1" + Environment.NewLine, output.ToString());
        tui.HandleKey(ConsoleKey.Escape);
    }

    [Fact]
    public async Task ApiReconnectDropsCallbacksFromPreviousConnection()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var rendered = new ManualResetEventSlim();
        using var firstEntered = new ManualResetEventSlim();
        using var firstRelease = new ManualResetEventSlim(true);
        using var output = new SnapshotWriter(rendered);
        var first = new BurstApiClient(firstEntered, firstRelease);
        var second = new BurstApiClient(entered, release);
        var clients = new Queue<ILocalApiClient>([first, second]);
        var tui = new TuiApplication(
            new ShellConfiguration { Api = new LocalApiConfiguration { Enabled = true } },
            Array.Empty<string>(), "config.toml", new NullLogger(),
            new StringReader("\u001b"), output, apiClientFactory: () => clients.Dequeue());
        tui.HandleKey(ConsoleKey.DownArrow);
        tui.HandleKey(ConsoleKey.Enter);
        var late = first.CaptureUpdate();
        var lateState = first.CaptureState();
        first.EmitState(LocalApiClientState.Faulted, "connection failed");
        var reconnecting = Task.Run(() => tui.HandleKey(ConsoleKey.R));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            second.Emit(1000);
            late(999);
            lateState(LocalApiClientState.Faulted, "old connection");
        }
        finally { release.Set(); }
        await reconnecting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(rendered.Wait(TimeSpan.FromSeconds(5)));
        tui.HandleKey(ConsoleKey.Escape);
    }

    private sealed class SnapshotWriter(ManualResetEventSlim rendered, int expectedWorkspace = 1000) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            if (value == $"Workspace activo: {expectedWorkspace}") rendered.Set();
        }
    }

    private sealed class BurstApiClient(ManualResetEventSlim entered, ManualResetEventSlim release) : ILocalApiClient
    {
        public LocalApiClientState State => LocalApiClientState.Connected;
        public TenchyShell.Core.LocalApi.LocalApiSnapshot? Snapshot => null;
        public string? Error => null;
        public event EventHandler<LocalApiStateChangedEventArgs>? StateChanged;
        public event EventHandler<LocalApiSnapshotEventArgs>? SnapshotReceived;
        public event EventHandler<LocalApiSnapshotEventArgs>? UpdateReceived;
        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<TenchyShell.Core.LocalApi.LocalApiSnapshot?> RequestSnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<TenchyShell.Core.LocalApi.LocalApiSnapshot?>(null);
        public Task SubscribeAsync(CancellationToken cancellationToken = default)
        {
            entered.Set();
            release.Wait(cancellationToken);
            return Task.CompletedTask;
        }
        public void Emit(int workspace) => UpdateReceived?.Invoke(this,
            new LocalApiSnapshotEventArgs(new(workspace, [], [], [])));
        public void EmitInitial(int workspace) => SnapshotReceived?.Invoke(this,
            new LocalApiSnapshotEventArgs(new(workspace, [], [], [])));
        public Action<int> CaptureUpdate()
        {
            var callback = UpdateReceived;
            return workspace => callback?.Invoke(this, new LocalApiSnapshotEventArgs(new(workspace, [], [], [])));
        }
        public void EmitState(LocalApiClientState state, string? error) => StateChanged?.Invoke(this, new(state, error));
        public Action<LocalApiClientState, string?> CaptureState()
        {
            var callback = StateChanged;
            return (state, error) => callback?.Invoke(this, new(state, error));
        }
        public Task DisconnectAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task BenchmarkingWidgetRunnerWritesOnlySafeAggregateMetrics()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            using var recorder = new LiveBenchmarkRecorder(
                new BenchmarkConfiguration { Enabled = true, SampleIntervalSeconds = 3600, MaxStorageMb = 16 },
                new NullLogger(), Path.Combine(directory, "live"));
            recorder.Start();
            var runner = new BenchmarkingWidgetCommandRunner(
                new FixedWidgetRunner(WidgetExecutionResult.Success("secret-output")), recorder);

            var result = await runner.ExecuteAsync(new TuiWidgetConfiguration
            {
                Id = "secret-widget-id",
                Command = "C:\\secret-command.exe",
                Arguments = ["--token", "secret-value"]
            });

            Assert.True(result.Succeeded);
            var path = Assert.Single(Directory.GetFiles(recorder.DirectoryPath, "live-*.jsonl"));
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            var telemetry = await reader.ReadToEndAsync();
            Assert.Contains("periodic_execution_metrics", telemetry, StringComparison.Ordinal);
            Assert.Contains("\"executor\":\"tui\"", telemetry, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-output", telemetry, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-command", telemetry, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-value", telemetry, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-widget-id", telemetry, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task BenchmarkingWidgetRunnerReportsAgeSinceLastValidOutput()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            using var recorder = new LiveBenchmarkRecorder(
                new BenchmarkConfiguration { Enabled = true, SampleIntervalSeconds = 3600, MaxStorageMb = 16 },
                new NullLogger(), Path.Combine(directory, "live"));
            recorder.Start();
            var times = new Queue<DateTimeOffset>([
                DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch.AddMilliseconds(1500)
            ]);
            var runner = new BenchmarkingWidgetCommandRunner(
                new SequenceWidgetRunner(WidgetExecutionResult.Success("ok"), WidgetExecutionResult.Failure("failed")),
                recorder,
                () => times.Dequeue());
            var widget = new TuiWidgetConfiguration { Id = "widget" };

            await runner.ExecuteAsync(widget);
            await runner.ExecuteAsync(widget);

            var path = Assert.Single(Directory.GetFiles(recorder.DirectoryPath, "live-*.jsonl"));
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            var telemetry = await reader.ReadToEndAsync();
            Assert.Contains("\"lastValidOutputAgeMilliseconds\":1500", telemetry, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TenchyShell.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class NullLogger : ILogger
    {
        public void Info(string message) { }
        public void Error(string message) { }
        public void Error(string message, Exception exception) { }
    }

    private sealed class CallbackDuringConnectionClient : ILocalApiClient
    {
        public LocalApiClientState State => LocalApiClientState.Connected;
        public TenchyShell.Core.LocalApi.LocalApiSnapshot? Snapshot => null;
        public string? Error => null;
        public bool Disconnected { get; private set; }
        public event EventHandler<TenchyShell.Tui.LocalApiStateChangedEventArgs>? StateChanged;
        public event EventHandler<LocalApiSnapshotEventArgs>? SnapshotReceived { add { } remove { } }
        public event EventHandler<LocalApiSnapshotEventArgs>? UpdateReceived { add { } remove { } }

        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
            StateChanged?.Invoke(this, new(TenchyShell.Tui.LocalApiClientState.Connected, null)), cancellationToken);
        public Task<TenchyShell.Core.LocalApi.LocalApiSnapshot?> RequestSnapshotAsync(CancellationToken cancellationToken = default) => Task.FromResult<TenchyShell.Core.LocalApi.LocalApiSnapshot?>(null);
        public Task SubscribeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.Run(() =>
        {
            StateChanged?.Invoke(this, new(TenchyShell.Tui.LocalApiClientState.Unavailable, null));
            Disconnected = true;
        });
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FixedWidgetRunner(WidgetExecutionResult result) : IWidgetCommandRunner
    {
        public Task<WidgetExecutionResult> ExecuteAsync(TuiWidgetConfiguration widget, CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }

    private sealed class SequenceWidgetRunner(params WidgetExecutionResult[] results) : IWidgetCommandRunner
    {
        private readonly Queue<WidgetExecutionResult> results = new(results);

        public Task<WidgetExecutionResult> ExecuteAsync(TuiWidgetConfiguration widget, CancellationToken cancellationToken = default) =>
            Task.FromResult(results.Dequeue());
    }
}
