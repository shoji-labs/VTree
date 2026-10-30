using System.Management.Automation;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// What the viewer reads for an item (spec §3.8.1, §3.8.9): a file's bytes
/// at any offset, any size; for every other provider, the item's content
/// through the provider's content reader (or, without content, its
/// properties as <c>Format-List</c> shows them), up to <see cref="ContentLimit"/>.
/// </summary>
/// <remarks>
/// A file is read with positional reads on a shared handle, not through
/// <c>Get-Content</c>: no provider cmdlet reads bytes at an offset (CLAUDE.md,
/// "The viewer": a FileSystem feature, like the watcher). It may be written
/// to, renamed or deleted meanwhile.
/// </remarks>
public static class ViewerSources
{
    /// <summary>The most content read from a provider without seeking (spec: 64 MB).</summary>
    public const int ContentLimit = 64 * 1024 * 1024;

    // In the space: the content, as the provider's reader returns it, line by
    // line; objects as Out-String shows them; without content (registry
    // values, items whose provider has no reader), the item as Format-List shows it.
    // What PowerShell formats is made plain: $PSStyle is one for the process,
    // and an eXecute command sets OutputRendering to Ansi while it runs.
    private const string ContentScript = """
        param([string] $Path, [object] $Item, [int] $Width, [int] $Limit)
        function Plain([string] $s) { ($s -split "`n" | ForEach-Object { [ShojiTty.Terminal.ForeignText]::WithoutEscapes($_.TrimEnd("`r")) }) -join "`n" }
        $text = [System.Text.StringBuilder]::new()
        $cut = $false
        # Content when the path is an item and its provider reads content (a
        # registry value is neither: it is shown by its properties).
        $why = if (-not (Test-Path -LiteralPath $Path)) { 'it is not an item of its own' }
            elseif (-not [System.Management.Automation.Provider.IContentCmdletProvider].IsAssignableFrom(
                    $ExecutionContext.SessionState.Path.GetResolvedPSPathFromPSPath($Path)[0].Provider.ImplementingType)) { 'its provider has no content' }
        if ($why) {
            [void]$text.Append((Plain ($Item | Format-List -Property * | Out-String -Width $Width).Trim())).Append("`n")
        }
        else {
            $reader = $ExecutionContext.InvokeProvider.Content.GetReader(@($Path), $false, $true)[0]
            try {
                while (-not $cut -and ($block = $reader.Read(1000)).Count -gt 0) {
                    foreach ($line in $block) {
                        $shown = if ($line -is [string]) { $line } else { Plain ($line | Out-String -Width $Width).TrimEnd() }
                        [void]$text.Append($shown).Append("`n")
                        if ($text.Length -ge $Limit) { $cut = $true; break }
                    }
                }
            }
            finally { $reader.Close() }
        }
        $text.ToString()
        $cut
        $why
        """;

    /// <summary>
    /// A source for <paramref name="entry"/>, and a notice when only part of
    /// it is shown. Call on the user's pipeline thread (drives are snapshot
    /// there); provider content is read in <paramref name="space"/>.
    /// </summary>
    public static async Task<(IByteSource Source, string? Notice)> OpenAsync(SessionState session, ProviderSpace space, PSItemEntry entry, int width, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(entry);
        if ((entry.Data as PSObject)?.BaseObject is FileInfo file)
        {
            var path = file.FullName;
            IByteSource Open() => new FileByteSource(path);
            return (await Task.Run(Open, cancellationToken).ConfigureAwait(false), null); // opening reads the disk: never on the UI thread
        }

        var drive = DriveSpec.Of(session, entry.Path);
        var results = await space.InvokeAsync(
            ContentScript,
            new Dictionary<string, object?> { ["Path"] = entry.Path, ["Item"] = entry.Data, ["Width"] = Math.Max(40, width), ["Limit"] = ContentLimit },
            drive,
            cancellationToken).ConfigureAwait(false);
        var text = results.Count > 0 ? results[0].BaseObject as string ?? string.Empty : string.Empty;
        var cut = results.Count > 1 && results[1].BaseObject is true;
        var why = results.Count > 2 ? results[2]?.BaseObject as string : null;
        var notice = why is not null ? "its properties (no content: " + why + ")"
            : cut ? $"only the first {ContentLimit / (1024 * 1024)} MB"
            : null;
        return (new MemoryByteSource(Encoding.UTF8.GetBytes(text)), notice);
    }
}

/// <summary>A file's bytes at any offset: positional reads on a handle shared with writers.</summary>
public sealed class FileByteSource : IByteSource, IDisposable
{
    private readonly SafeFileHandle _handle;

    /// <summary>Opens <paramref name="path"/> for reading, letting others write, rename and delete it.</summary>
    public FileByteSource(string path) =>
        _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous | FileOptions.RandomAccess);

    /// <inheritdoc/>
    public long Length => RandomAccess.GetLength(_handle);

    /// <inheritdoc/>
    public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken) =>
        RandomAccess.ReadAsync(_handle, buffer, offset, cancellationToken);

    /// <inheritdoc/>
    public void Dispose() => _handle.Dispose();
}
