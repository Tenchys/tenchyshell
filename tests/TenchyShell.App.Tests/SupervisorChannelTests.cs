using TenchyShell.App;
using TenchyShell.Win32;
using System.Text.Json;
using Xunit;

namespace TenchyShell.App.Tests;

public sealed class SupervisorChannelTests
{
    [Theory]
    [InlineData(true, VisibilityStage.Unknown)]
    [InlineData(false, VisibilityStage.Unknown)]
    [InlineData(true, VisibilityStage.RequestRejected)]
    [InlineData(false, VisibilityStage.Completed)]
    [InlineData(false, (VisibilityStage)999)]
    public void InvalidVisibilityRepliesCannotAcknowledgeSuccess(bool success, VisibilityStage stage)
    {
        var result = ShellHost.DecodeVisibilityReply(new(success, Visibility: new(stage)));
        Assert.Equal(VisibilityStage.ChannelFailure, result.Stage);
        Assert.False(result.Success);
    }

    [Fact]
    public void EmptyVisibilityResultIsInvalid()
    {
        var result = JsonSerializer.Deserialize<VisibilityResult>("{}");
        Assert.False(result.Success);
        Assert.Equal(VisibilityStage.Unknown, result.Stage);
    }

    [Theory]
    [InlineData(VisibilityStage.Completed, null)]
    [InlineData(VisibilityStage.RequestRejected, 5)]
    [InlineData(VisibilityStage.ConfirmationTimeout, null)]
    public void VisibilityResultSurvivesReplySerialization(VisibilityStage stage, int? error)
    {
        var reply = new SupervisorReply(stage == VisibilityStage.Completed, Visibility: new(stage, error, VisibilityOrigin.Supervisor));
        var json = JsonSerializer.Serialize(reply);
        var restored = JsonSerializer.Deserialize<SupervisorReply>(json);
        Assert.Equal(reply, restored);
        Assert.Equal(stage == VisibilityStage.Completed, restored!.Visibility!.Value.Success);
        Assert.DoesNotContain("Handle", json);
        Assert.DoesNotContain("ClassName", json);
        Assert.DoesNotContain("Title", json);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task SupervisorExitWaitsForPreviousShutdownBeforeRetry(bool previousResult, int expectedRetries)
    {
        var previous = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var retries = 0;
        var result = ShellHost.RetryStopAfterSupervisorExitAsync(previous.Task, () =>
        {
            Interlocked.Increment(ref retries);
            return Task.FromResult(true);
        });
        Assert.Equal(0, retries);
        Assert.False(result.IsCompleted);
        previous.SetResult(previousResult);
        Assert.True(await result);
        Assert.Equal(expectedRetries, retries);
    }

    [Fact]
    public async Task RequestDeadlineIncludesBlockedWrite()
    {
        using var channel = new SupervisorChannel(new BlockedStream(), _ => Task.FromResult(new SupervisorReply(false)));
        await Assert.ThrowsAsync<TimeoutException>(() =>
            channel.SendAsync(new(SupervisorCommand.Hello), TimeSpan.FromMilliseconds(100)));
    }

    private sealed class BlockedStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }
}
