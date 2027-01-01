using System.Text;
using TenchyShell.Core.LocalApi;
using Xunit;

namespace TenchyShell.Core.Tests;

public sealed class BoundedNdjsonReaderTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task MultipleLinesInOneReadArePreservedAndDecodedAsUtf8()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("sí\r\nno\n"));
        var reader = new BoundedNdjsonReader(stream, 16);
        Assert.Equal("sí", await reader.ReadLineAsync(Timeout, Timeout));
        Assert.Equal("no", await reader.ReadLineAsync(Timeout, Timeout));
        Assert.Null(await reader.ReadLineAsync(Timeout, Timeout));
    }

    [Fact]
    public async Task LimitCountsBytesInsteadOfUtf16Characters()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("ééé\n"));
        var reader = new BoundedNdjsonReader(stream, 5);
        await Assert.ThrowsAsync<NdjsonMessageTooLargeException>(() => reader.ReadLineAsync(null, Timeout));
    }

    [Fact]
    public async Task OverlongLineWithoutDelimiterIsRejectedBeforeReadingTheEntireStream()
    {
        using var stream = new MemoryStream(new byte[200_000]);
        var reader = new BoundedNdjsonReader(stream, 64 * 1024);
        await Assert.ThrowsAsync<NdjsonMessageTooLargeException>(() => reader.ReadLineAsync(Timeout, Timeout));
        Assert.InRange(stream.Position, 64 * 1024 + 1, 64 * 1024 + 4096);
    }

    [Fact]
    public async Task PartialLineCannotBeTreatedAsACompleteRequestOnEof()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("partial"));
        var reader = new BoundedNdjsonReader(stream, 16);
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadLineAsync(null, Timeout));
    }
}
