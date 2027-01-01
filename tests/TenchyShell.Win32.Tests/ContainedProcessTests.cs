using System.Diagnostics;
using System.Text;
using TenchyShell.Win32;
using Xunit;

namespace TenchyShell.Win32.Tests;

public sealed class ContainedProcessTests
{
    [Fact]
    public async Task PreservesUnicodeArgumentsEnvironmentAndWorkingDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"TenchyShell test ñ {Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var scriptPath = Path.Combine(directory, "arguments test.ps1");
        await File.WriteAllTextAsync(scriptPath, "foreach ($value in $args) { [Console]::WriteLine([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($value))) }; [Console]::WriteLine([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($env:TENCHY_TEST_VALUE))); [Console]::WriteLine([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((Get-Location).Path)))", new UTF8Encoding(false));
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.Environment["TENCHY_TEST_VALUE"] = "á雪";
            foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath, "plain", "hello world", "雪", "quote\"inside", @"C:\path with space\" })
                start.ArgumentList.Add(argument);

            using var contained = ContainedProcess.Start(start);
            var output = await contained.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var error = await contained.StandardError.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await contained.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(contained.Process.ExitCode == 0, error);
            var decoded = output.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)
                .Select(line => Encoding.UTF8.GetString(Convert.FromBase64String(line)))
                .ToArray();
            Assert.Equal(new[] { "plain", "hello world", "雪", "quote\"inside", @"C:\path with space\", "á雪", directory }, decoded);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ClosingJobTerminatesChildAfterParentHasExited()
    {
        var script = "$child = Start-Process -FilePath powershell.exe -ArgumentList '-NoProfile','-Command','Start-Sleep -Seconds 60' -NoNewWindow -PassThru; [Console]::Out.WriteLine($child.Id)";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var start = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(encoded);

        using var contained = ContainedProcess.Start(start);
        var line = await contained.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(int.TryParse(line, out var childId), $"Invalid child PID: {line}");
        using var child = Process.GetProcessById(childId);
        await contained.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(child.HasExited);

        contained.Terminate();
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(child.HasExited);
    }
}
