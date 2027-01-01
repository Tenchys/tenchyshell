using System.Buffers;
using System.Text;

namespace TenchyShell.Core.LocalApi;

/// <summary>Lee una línea UTF-8 sin acumular más bytes de los permitidos.</summary>
public sealed class BoundedNdjsonReader
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Stream stream;
    private readonly int maximumBytes;
    private readonly byte[] buffer = new byte[4096];
    private int offset;
    private int count;

    public BoundedNdjsonReader(Stream stream, int maximumBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        this.stream = stream;
        this.maximumBytes = maximumBytes;
    }

    /// <summary>El plazo de trama comienza al recibir datos, no durante una suscripción ociosa.</summary>
    public async Task<string?> ReadLineAsync(TimeSpan? idleTimeout, TimeSpan frameTimeout, CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (idleTimeout.HasValue) deadline.CancelAfter(idleTimeout.Value);
        var line = new ArrayBufferWriter<byte>();
        try
        {
            if (offset == count && !await ReadBufferAsync(deadline.Token).ConfigureAwait(false)) return null;
            deadline.CancelAfter(frameTimeout);
            while (true)
            {
                var newline = Array.IndexOf(buffer, (byte)'\n', offset, count - offset);
                var length = (newline >= 0 ? newline : count) - offset;
                if (length > maximumBytes - line.WrittenCount)
                {
                    throw new NdjsonMessageTooLargeException();
                }

                if (length > 0)
                {
                    buffer.AsSpan(offset, length).CopyTo(line.GetSpan(length));
                    line.Advance(length);
                }

                offset += length;
                if (newline >= 0)
                {
                    offset++;
                    return Decode(line.WrittenMemory);
                }

                if (!await ReadBufferAsync(deadline.Token).ConfigureAwait(false))
                    throw new InvalidDataException("La conexión terminó a mitad de una línea NDJSON.");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("La línea NDJSON no se completó dentro del plazo.");
        }
    }

    private async Task<bool> ReadBufferAsync(CancellationToken cancellationToken)
    {
        offset = 0;
        count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        return count != 0;
    }

    private static string Decode(ReadOnlyMemory<byte> bytes)
    {
        var span = bytes.Span;
        if (span.Length > 0 && span[^1] == (byte)'\r') span = span[..^1];
        return Utf8.GetString(span);
    }
}

public sealed class NdjsonMessageTooLargeException : IOException
{
    public NdjsonMessageTooLargeException() : base("El mensaje supera el límite permitido.") { }
}
