using System.Management.Automation;
using PwrZTree.Widgets;

namespace PwrZTree;

/// <summary>
/// The file window's data source over PowerShell providers: a container's
/// leaf items (files, environment variables, functions...), or, for a
/// registry key, its values (spec §5.1: values are the Registry's "files").
/// Read with provider cmdlets in a <see cref="ProviderSpace"/>, off the UI
/// thread, like <see cref="ProviderTreeSource"/>.
/// </summary>
public sealed class ProviderFileSource : IFileSource
{
    // For each item: the object, its drive-qualified path, and PowerShell's
    // Mode text, UnixMode on Linux and macOS (ETS members, so they are read
    // here, in a runspace).
    // A registry value's PSPath (its identity in $Tagged) is its key's plus
    // its name, as PowerShell's paths would address a subkey of that name:
    // the file window lists values only, so the two never meet there.
    private const string FilesScript = """
        param([string] $Path)
        $provider = $ExecutionContext.SessionState.Path.GetResolvedPSPathFromPSPath($Path)[0].Provider.Name
        if ($provider -eq 'Registry') {
            $key = Get-Item -LiteralPath $Path -ErrorAction Stop
            foreach ($name in $key.GetValueNames()) {
                $shown = if ($name) { $name } else { '(default)' }
                [pscustomobject]@{
                    Name = $shown; Value = $key.GetValue($name); Kind = $key.GetValueKind($name).ToString()
                    PSPath = $key.PSPath + '\' + $shown; PSParentPath = $key.PSPath
                }
                $ExecutionContext.SessionState.Path.Combine($Path, $shown)
                $null
            }
            return
        }

        # -Force: hidden and system files too, as ZTW lists them (their Mode says so).
        foreach ($child in Get-ChildItem -LiteralPath $Path -Force -ErrorAction Stop) {
            if (-not $child.PSIsContainer) {
                # Env: items listed with -LiteralPath have an empty PSChildName: their Name is it.
                $name = if ($child.PSChildName) { $child.PSChildName } else { $child.Name }
                $child
                $ExecutionContext.SessionState.Path.Combine($Path, $name)
                # On Linux and macOS, Mode keeps Windows' flags (-----); the permissions are UnixMode (-rw-r--r--).
                if ($IsWindows) { $child.Mode } else { $child.UnixMode }
            }
        }
        """;

    private readonly SessionState _session;
    private readonly ProviderSpace _space;

    /// <summary>A source over the user's session, reading in <paramref name="space"/> (default: the global one).</summary>
    public ProviderFileSource(SessionState session, ProviderSpace? space = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _space = space ?? ProviderSpace.Global;
    }

    /// <inheritdoc/>
    /// <remarks>Call on the user's pipeline thread; the read itself runs in the space.</remarks>
    public async Task<IReadOnlyList<FileEntry>> GetFilesAsync(string container, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(container);
        cancellationToken.ThrowIfCancellationRequested();
        var drive = DriveSpec.Of(_session, container);   // on the caller's thread, before the first await
        var results = await _space.InvokeAsync(
            FilesScript, new Dictionary<string, object?> { ["Path"] = container }, drive, cancellationToken)
            .ConfigureAwait(false);

        var entries = new List<FileEntry>(results.Count / 3);
        for (var i = 0; i + 2 < results.Count; i += 3)
        {
            entries.Add(Entry(results[i], (string)results[i + 1].BaseObject, results[i + 2]?.BaseObject as string));
        }

        return entries;
    }

    private static FileEntry Entry(PSObject item, string path, string? mode)
    {
        var name = item.Properties["PSChildName"]?.Value as string ?? item.Properties["Name"]?.Value as string ?? path;
        if (item.BaseObject is FileSystemInfo file)
        {
            return new FileEntry(name, path)
            {
                Length = file is FileInfo f ? f.Length : null,
                Modified = file.LastWriteTime,
                Attributes = mode,
                Data = item,
            };
        }

        // Everything else: a value instead of a size (Env:, Variable:, Alias:, registry values).
        var value = item.Properties["Value"]?.Value ?? item.Properties["Definition"]?.Value;
        var kind = item.Properties["Kind"]?.Value as string;
        return new FileEntry(name, path)
        {
            Value = value is null ? null : ItemInfo.Text(value),
            Attributes = kind ?? mode,
            Data = item,
        };
    }
}
