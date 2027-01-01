using TenchyShell.Core.Diagnostics;
using Xunit;

namespace TenchyShell.Core.Tests;

public sealed class ScreenshotResourceMeasurementTests
{
    [Fact]
    public void DisabledDoesNotSampleOrPublish()
    {
        var calls = 0;
        var measurement = ScreenshotResourceMeasurement.Start(false, ScreenshotResourceMode.Region,
            () => { calls++; return default; },
            (_, _, _, _) => calls++);

        Assert.Null(measurement);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void PublishesOneBeforeAndOneTerminalEvenWhenFinishedConcurrently()
    {
        var events = new List<(ScreenshotResourceMode Mode, string Phase, string Outcome, ScreenshotResourceSnapshot? Snapshot)>();
        var samples = 0;
        var snapshot = new ScreenshotResourceSnapshot(1, 2, 3, 4, 5, 6, 7, 8);
        var measurement = ScreenshotResourceMeasurement.Start(true, ScreenshotResourceMode.Full,
            () => { Interlocked.Increment(ref samples); return snapshot; },
            (mode, phase, outcome, value) => { lock (events) events.Add((mode, phase, outcome, value)); })!;

        Parallel.For(0, 20, _ => measurement.Finish(ScreenshotResourceOutcome.Success));

        Assert.Equal(2, samples);
        Assert.Equal(2, events.Count);
        Assert.Equal((ScreenshotResourceMode.Full, "before", "started", (ScreenshotResourceSnapshot?)snapshot), events[0]);
        Assert.Equal((ScreenshotResourceMode.Full, "after", "success", (ScreenshotResourceSnapshot?)snapshot), events[1]);
    }

    [Theory]
    [InlineData(ScreenshotResourceOutcome.Cancelled, "cancelled")]
    [InlineData(ScreenshotResourceOutcome.Error, "error")]
    [InlineData(ScreenshotResourceOutcome.Partial, "partial")]
    [InlineData(ScreenshotResourceOutcome.Shutdown, "shutdown")]
    public void SamplingAndPublishingFailuresDoNotEscape(ScreenshotResourceOutcome outcome, string expected)
    {
        var events = new List<(string Phase, string Outcome, ScreenshotResourceSnapshot? Snapshot)>();
        var measurement = ScreenshotResourceMeasurement.Start(true, ScreenshotResourceMode.Region,
            () => throw new InvalidOperationException(),
            (_, phase, result, snapshot) =>
            {
                events.Add((phase, result, snapshot));
                throw new InvalidOperationException();
            })!;

        measurement.Finish(outcome);
        measurement.Finish(outcome);

        Assert.Equal(2, events.Count);
        Assert.Equal(("before", "started", (ScreenshotResourceSnapshot?)null), events[0]);
        Assert.Equal(("after", expected, (ScreenshotResourceSnapshot?)null), events[1]);
    }
}
