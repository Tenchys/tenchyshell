using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using TenchyShell.Core.Configuration;
using TenchyShell.Core.Diagnostics;
using TenchyShell.Core.Logging;
using Xunit;

namespace TenchyShell.Core.Tests;

public sealed class LiveBenchmarkRecorderConcurrencyTests
{
    [Fact]
    public void ExternalLockDeadlineStartsAfterLocalLockIsAcquired()
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Path.Combine(Path.GetTempPath(), "tenchy-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var logger = new CapturingLogger();
        var lockPath = Path.GetFullPath(Path.Combine(directory, ".live-writer.lock"));
        var locks = (ConcurrentDictionary<string, object>)typeof(LiveBenchmarkRecorder)
            .GetField("fileWriteLocks", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        var localLock = locks.GetOrAdd(lockPath, _ => new object());
        var recorder = new LiveBenchmarkRecorder(Configuration(), logger, directory);
        using var started = new ManualResetEventSlim();
        var worker = new Thread(() => { started.Set(); recorder.Record("after_wait"); });
        try
        {
            using var external = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            lock (localLock)
            {
                worker.Start();
                Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
                Assert.True(SpinWait.SpinUntil(() => (worker.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(5)));
                Thread.Sleep(100);
            }
            Thread.Sleep(10);
            external.Dispose();
            Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
            Assert.Empty(logger.Errors);
            Assert.Contains("after_wait", File.ReadAllText(Assert.Single(Directory.GetFiles(directory, "live-*.jsonl"))));
        }
        finally
        {
            if (worker.IsAlive) worker.Join(TimeSpan.FromSeconds(5));
            recorder.Dispose();
            locks.TryRemove(lockPath, out _);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task AnotherProcessHoldingDirectoryLockIsObservedAndWritingResumesAfterExit()
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Path.Combine(Path.GetTempPath(), "tenchy-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var logger = new CapturingLogger();
        Process? child = null;
        try
        {
            var lockPath = Path.Combine(directory, ".live-writer.lock").Replace("'", "''", StringComparison.Ordinal);
            var readyPath = Path.Combine(directory, "ready").Replace("'", "''", StringComparison.Ordinal);
            var script = $"$stream = [IO.File]::Open('{lockPath}', 'OpenOrCreate', 'ReadWrite', 'None'); " +
                         $"try {{ [IO.File]::WriteAllText('{readyPath}', 'ready'); Start-Sleep -Seconds 3 }} finally {{ $stream.Dispose() }}";
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-EncodedCommand");
            start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
            child = Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el proceso de prueba.");
            var deadline = Stopwatch.StartNew();
            while (!File.Exists(Path.Combine(directory, "ready")) && deadline.Elapsed < TimeSpan.FromSeconds(10))
            {
                await Task.Delay(25);
            }
            Assert.True(File.Exists(Path.Combine(directory, "ready")), "El proceso de prueba no adquirió el bloqueo.");
            using var recorder = new LiveBenchmarkRecorder(Configuration(), logger, directory);
            recorder.Record("while_locked");
            Assert.Single(logger.Errors);
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, child.ExitCode);
            recorder.Record("after_exit");
            var file = Assert.Single(Directory.GetFiles(directory, "live-*.jsonl"));
            Assert.Contains("after_exit", File.ReadAllText(file));
        }
        finally
        {
            if (child is not null)
            {
                if (!child.HasExited)
                {
                    child.Kill(entireProcessTree: true);
                    await child.WaitForExitAsync();
                }
                child.Dispose();
            }
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ConcurrentRecordersWriteWholeJsonLines()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tenchy-live-" + Guid.NewGuid().ToString("N"));
        var logger = new CapturingLogger();
        try
        {
            var configuration = Configuration();
            using var first = new LiveBenchmarkRecorder(configuration, logger, directory, sessionId: "first");
            using var second = new LiveBenchmarkRecorder(configuration, logger, directory, sessionId: "second");
            await Task.WhenAll(
                Task.Run(() => { for (var index = 0; index < 100; index++) first.Record("event", new { index }); }),
                Task.Run(() => { for (var index = 0; index < 100; index++) second.Record("event", new { index }); }));

            var lines = Directory.GetFiles(directory, "live-*.jsonl").SelectMany(File.ReadAllLines).ToArray();
            Assert.Equal(200, lines.Length);
            foreach (var line in lines)
            {
                using var document = JsonDocument.Parse(line);
                Assert.Equal("event", document.RootElement.GetProperty("name").GetString());
            }
            Assert.Empty(logger.Errors);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void QuotaPreservesExistingDataReportsOnceAndResumesAfterSpaceIsAvailable()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tenchy-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var logger = new CapturingLogger();
        try
        {
            var path = Path.Combine(directory, $"live-{DateTime.UtcNow:yyyyMMdd}.jsonl");
            using (var file = new FileStream(path, FileMode.CreateNew)) file.SetLength(1024 * 1024);
            using var recorder = new LiveBenchmarkRecorder(Configuration(), logger, directory);
            recorder.Record("first");
            recorder.Record("second");
            Assert.Equal(1024 * 1024, new FileInfo(path).Length);
            Assert.Single(logger.Errors);

            File.Delete(path);
            Assert.True(recorder.RecordAtMostEverySampleInterval("resumed"));
            Assert.Contains("resumed", File.ReadAllText(Assert.Single(Directory.GetFiles(directory, "live-*.jsonl"))));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void RecorderPreservesExpiredAndUnmarkedFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tenchy-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var old = Path.Combine(directory, $"live-{DateTime.UtcNow.AddDays(-30):yyyyMMdd}.jsonl");
            var unrelated = Path.Combine(directory, "live-user-data.jsonl");
            File.WriteAllText(old, "old");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-30));
            File.WriteAllText(unrelated, "keep");
            using (var recorder = new LiveBenchmarkRecorder(Configuration(), new CapturingLogger(), directory))
                recorder.Record("old_owned");
            var owned = Assert.Single(Directory.GetFiles(directory, "live-*-*.jsonl"),
                path => Path.GetFileName(path).Length == 52);
            var expired = Path.Combine(directory, Path.GetFileName(owned).Replace(DateTime.UtcNow.ToString("yyyyMMdd"), DateTime.UtcNow.AddDays(-30).ToString("yyyyMMdd"), StringComparison.Ordinal));
            File.Move(owned, expired);
            File.Move(owned + ".owner", expired + ".owner");
            File.SetLastWriteTimeUtc(expired, DateTime.UtcNow.AddDays(-30));
            var replacement = Path.Combine(directory, $"live-{DateTime.UtcNow.AddDays(-30):yyyyMMdd}-{Guid.NewGuid():N}.jsonl");
            File.WriteAllText(replacement, "user content");
            File.SetCreationTimeUtc(replacement, DateTime.UtcNow.AddDays(-20));
            File.SetLastWriteTimeUtc(replacement, DateTime.UtcNow.AddDays(-30));
            File.Copy(expired + ".owner", replacement + ".owner");
            using var next = new LiveBenchmarkRecorder(Configuration(), new CapturingLogger(), directory);
            next.Start();
            Assert.True(File.Exists(expired));
            Assert.True(File.Exists(old));
            Assert.True(File.Exists(unrelated));
            Assert.Equal("user content", File.ReadAllText(replacement));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static BenchmarkConfiguration Configuration() => new()
    {
        Enabled = true,
        SampleIntervalSeconds = 3600,
        RetentionDays = 14,
        MaxStorageMb = 1
    };

    private sealed class CapturingLogger : ILogger
    {
        public ConcurrentQueue<string> Errors { get; } = new();
        public void Info(string message) { }
        public void Error(string message) => Errors.Enqueue(message);
        public void Error(string message, Exception exception) => Errors.Enqueue(message);
    }
}
