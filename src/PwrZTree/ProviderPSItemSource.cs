using System.Management.Automation;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// The item list's data source over PowerShell providers: a container's
/// leaf items (a FileSystem container's, environment variables, functions...),
/// or, for a registry key, its values (spec §5.1: the Registry's leaf items).
/// Read with provider cmdlets in a <see cref="ProviderSpace"/>, off the UI
/// thread, like <see cref="ProviderTreeSource"/>, a viewport at a time:
/// <c>Get-ChildItem | Select-Object -Skip $IndexStart -First $Size</c>, the
/// same on every provider; <c>-First</c> stops <c>Get-ChildItem</c> once it
/// has the viewport, so a big container's first items come at once.
/// </summary>
public sealed class ProviderPSItemSource : IPSItemSource
{
    // The items alone, in the provider's order, the viewport cut by
    // Select-Object. A registry value's PSPath (its identity in $Tagged) is
    // its key's plus its name, as PowerShell's paths would address a subkey
    // of that name: the list shows values only, so the two never meet there.
    private const string ItemsScript = """
        param([string] $Path, [int] $IndexStart, [int] $Size)
        $provider = $ExecutionContext.SessionState.Path.GetResolvedPSPathFromPSPath($Path)[0].Provider.Name
        $items = if ($provider -eq 'Registry') {
            $key = Get-Item -LiteralPath $Path -ErrorAction Stop
            foreach ($name in $key.GetValueNames()) {
                $shown = if ($name) { $name } else { '(default)' }
                [pscustomobject]@{
                    Name = $shown; Value = $key.GetValue($name); Kind = $key.GetValueKind($name).ToString()
                    PSChildName = $shown; PSPath = $key.PSPath + '\' + $shown; PSParentPath = $key.PSPath
                }
            }
        } else {
            # -Force: hidden and system items too, as ZTW lists them (their Mode says so).
            Get-ChildItem -LiteralPath $Path -Force -ErrorAction Stop | Where-Object { -not $_.PSIsContainer }
        }
        if ($Size -gt 0) { $items | Select-Object -Skip $IndexStart -First $Size } else { $items | Select-Object -Skip $IndexStart }
        """;

    private readonly SessionState _session;
    private readonly ProviderSpace _space;

    /// <summary>A source over the user's session, reading in <paramref name="space"/> (default: the global one).</summary>
    public ProviderPSItemSource(SessionState session, ProviderSpace? space = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _space = space ?? ProviderSpace.Global;
    }

    /// <inheritdoc/>
    /// <remarks>Call on the user's pipeline thread; the read itself runs in the space.</remarks>
    public Task<IReadOnlyList<PSItemEntry>> GetPSItemsAsync(string container, CancellationToken cancellationToken) =>
        GetPSItemsAsync(container, 0, int.MaxValue, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>Call on the user's pipeline thread; the read itself runs in the space.</remarks>
    public async Task<IReadOnlyList<PSItemEntry>> GetPSItemsAsync(string container, int skip, int take, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(container);
        cancellationToken.ThrowIfCancellationRequested();
        var drive = DriveSpec.Of(_session, container);   // on the caller's thread, before the first await
        var parameters = new Dictionary<string, object?>
        {
            ["Path"] = container,
            ["IndexStart"] = skip,
            ["Size"] = take == int.MaxValue ? 0 : take, // 0: to the end
        };
        var items = await _space.InvokeAsync(ItemsScript, parameters, drive, cancellationToken).ConfigureAwait(false);
        return [.. items.Select(item => Entry(item, container))];
    }

    // The item's drive-qualified path: container, separator, name - exactly
    // what PowerShell's Join-Path answers (verified: Join-Path 'Env:\' X is
    // Env:\X on Windows and Env:/X on Unix). The .NET Path provisions do not
    // fit a provider namespace path: TrimEndingDirectorySeparator considers
    // `Env:\` a whole root and leaves the backslash, and Path.Join's reading
    // of a trailing backslash differs between runtimes (net10 yields Env:\X,
    // net11 Env:\/X - observed). So: drop the caller's trailing separators
    // and join with the platform's. Both separators are named as characters
    // because PowerShell's parser treats both on every platform, while
    // Path.AltDirectorySeparatorChar is '/' on Unix and cannot say so (a
    // TrimEnd of its char left `Env:\/X` there - the observed failure).
    private static string ChildPath(string container, string name)
    {
        return container.TrimEnd('/', '\\')
            + System.IO.Path.DirectorySeparatorChar
            + name;
    }

    // The item's projection to a row. Internal: the provider-generic rules of
    // the fallback (what counts as a size, what does not) are tested directly.
    internal static PSItemEntry Entry(PSObject item, string container)
    {
        // Env: items listed with -LiteralPath have an empty PSChildName: their Name is it.
        var name = item.Properties["PSChildName"]?.Value as string is { Length: > 0 } child ? child
            : item.Properties["Name"]?.Value as string ?? string.Empty;
        var path = ChildPath(container, name);
        if (item.BaseObject is FileSystemInfo info) // the FileSystem provider's specialisation: size, date, Mode
        {
            return new PSItemEntry(name, path)
            {
                Length = info is FileInfo leaf ? leaf.Length : null,
                Modified = info.LastWriteTime,
                Attributes = ModeOf(info),
                Data = item,
            };
        }

        // Any provider whose items carry their own facts fills the same columns
        // (PwrArchive's archive members: Length, LastWriteTime, a unix Mode
        // text; a SQLite table could too). Only a long counts as a size: an
        // int Length (a string's, a byte[]'s) is a count of elements, not the
        // item's bytes, and the column would silently lie.
        long? size = item.Properties["Length"]?.Value is long itemLength ? itemLength : null;
        var date = item.Properties["LastWriteTime"]?.Value as DateTime?;
        var mode = item.Properties["Mode"]?.Value as string;
        if (size is not null || date is not null || mode is not null)
        {
            return new PSItemEntry(name, path)
            {
                Length = size,
                Modified = date,
                Attributes = mode,
                Data = item,
            };
        }

        // Everything else: a value instead of a size (Env:, Variable:, Alias:, registry values).
        var value = item.Properties["Value"]?.Value ?? item.Properties["Definition"]?.Value;
        var kind = item.Properties["Kind"]?.Value as string;
        return new PSItemEntry(name, path)
        {
            Value = value is null ? null : ItemInfo.Text(value),
            Attributes = kind,
            Data = item,
        };
    }

    // PowerShell's Mode text (larhs, d for a container), or on Linux and macOS
    // the Unix mode (-rw-r--r--), whose Mode keeps Windows' flags: as pwsh's
    // own table shows them.
    private static string ModeOf(FileSystemInfo item)
    {
        if (!OperatingSystem.IsWindows())
        {
            return UnixModeOf(item);
        }

        var attributes = item.Attributes;
        return string.Concat(
            item.LinkTarget is not null ? 'l' : (attributes & FileAttributes.Directory) != 0 ? 'd' : '-',
            (attributes & FileAttributes.Archive) != 0 ? 'a' : '-',
            (attributes & FileAttributes.ReadOnly) != 0 ? 'r' : '-',
            (attributes & FileAttributes.Hidden) != 0 ? 'h' : '-',
            (attributes & FileAttributes.System) != 0 ? 's' : '-');
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static string UnixModeOf(FileSystemInfo item)
    {
        var mode = item.UnixFileMode;
        char Bit(UnixFileMode flag, char on) => (mode & flag) != 0 ? on : '-';
        var kind = item.LinkTarget is not null ? 'l' : item is DirectoryInfo ? 'd' : '-';
        return string.Concat(
            kind,
            Bit(UnixFileMode.UserRead, 'r'), Bit(UnixFileMode.UserWrite, 'w'), Bit(UnixFileMode.UserExecute, 'x'),
            Bit(UnixFileMode.GroupRead, 'r'), Bit(UnixFileMode.GroupWrite, 'w'), Bit(UnixFileMode.GroupExecute, 'x'),
            Bit(UnixFileMode.OtherRead, 'r'), Bit(UnixFileMode.OtherWrite, 'w'), Bit(UnixFileMode.OtherExecute, 'x'));
    }
}
