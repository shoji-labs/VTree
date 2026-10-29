using ShojiTty.Controls;
namespace PwrZTree.Controls;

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

/// <summary>
/// Bytes still being produced (records formatted as they are read): the
/// length grows until <see cref="IsComplete"/>. Reading near the end asks
/// for more.
/// </summary>
public interface IGrowingByteSource : IByteSource
{
    /// <summary>Nothing more will come.</summary>
    bool IsComplete { get; }

    /// <summary>The production: completes when nothing more will come, faults if it stopped on an error.</summary>
    Task Reading { get; }

    /// <summary>What the producer is doing, or why it stopped, for the status line.</summary>
    string? Status { get; }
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
