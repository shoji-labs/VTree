namespace PwrZTree.Widgets;

/// <summary>
/// What the viewer reads: bytes at any offset, never all of them. A file of
/// any size (the module's, over the file system), or content held in memory.
/// </summary>
public interface IByteSource
{
    /// <summary>The length now (read again on each call: a log that grows is longer after a reload).</summary>
    long Length { get; }

    /// <summary>
    /// Reads at <paramref name="offset"/> into <paramref name="buffer"/>;
    /// returns how many bytes were read, 0 at the end.
    /// </summary>
    ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken);
}

/// <summary>Bytes held in memory (content read through a provider, tests).</summary>
public sealed class MemoryByteSource(ReadOnlyMemory<byte> bytes) : IByteSource
{
    /// <inheritdoc/>
    public long Length => bytes.Length;

    /// <inheritdoc/>
    public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (offset < 0 || offset >= bytes.Length)
        {
            return ValueTask.FromResult(0);
        }

        var count = (int)Math.Min(buffer.Length, bytes.Length - offset);
        bytes.Slice((int)offset, count).CopyTo(buffer);
        return ValueTask.FromResult(count);
    }
}
