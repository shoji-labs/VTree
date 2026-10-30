namespace PwrZTree;

/// <summary>
/// A file's content brought to the local disk off the UI thread, before
/// something that must run on it opens the file (mounting a database): the
/// first read of a OneDrive placeholder downloads it, on a pool thread here.
/// </summary>
public static class ItemContent
{
    private const int Block = 4096;

    /// <summary>Reads the first block of <paramref name="path"/> off the UI thread; a file that cannot be read is left for the opener to report.</summary>
    public static Task WarmAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Task.Run(new Warmup(path).ReadAsync);
    }

    private sealed class Warmup(string path)
    {
        public async Task ReadAsync()
        {
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Block, useAsync: true);
                var buffer = new byte[Block];
                _ = await stream.ReadAsync(buffer).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The mount says why it cannot open the file.
            }
        }
    }
}
