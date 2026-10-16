namespace PwrZTree.Widgets;

/// <summary>
/// One leaf item of a container, as the file window shows it: a file, an
/// environment variable, a registry value... Whatever the provider has, the
/// fields it lacks stay null and their columns stay blank.
/// </summary>
/// <param name="Name">The item's name (with its extension).</param>
/// <param name="Path">Its identity: a drive-qualified path.</param>
public sealed record FileEntry(string Name, string Path)
{
    /// <summary>Size in bytes, where the provider has one.</summary>
    public long? Length { get; init; }

    /// <summary>Last written, where the provider has it.</summary>
    public DateTime? Modified { get; init; }

    /// <summary>The provider's attributes as text (FileSystem: PowerShell's <c>Mode</c>, e.g. <c>-a---</c> or <c>-rw-r--r--</c>).</summary>
    public string? Attributes { get; init; }

    /// <summary>A value instead of a size (an environment variable's, a registry value's).</summary>
    public string? Value { get; init; }

    /// <summary>The provider's object, for the host.</summary>
    public object? Data { get; init; }

    /// <summary>The name without its extension (all of it for <c>.gitignore</c> or <c>LICENSE</c>).</summary>
    public string Stem => Split(Name).Stem;

    /// <summary>The extension with its dot (<c>.txt</c>), or empty.</summary>
    public string Extension => Split(Name).Extension;

    // A leading dot starts a name, not an extension (spec §1.4.2).
    private static (string Stem, string Extension) Split(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? (name[..dot], name[dot..]) : (name, string.Empty);
    }
}

/// <summary>Reads a container's leaf items. Implemented over PowerShell providers by the module.</summary>
public interface IFileSource
{
    /// <summary>The leaf items of <paramref name="container"/>, in the provider's order.</summary>
    Task<IReadOnlyList<FileEntry>> GetFilesAsync(string container, CancellationToken cancellationToken);
}

/// <summary>What a file list holds.</summary>
public enum FileListState
{
    /// <summary>No container yet (ZTW: "Directory not logged").</summary>
    None,

    /// <summary>Being read.</summary>
    Loading,

    /// <summary>Read; <see cref="FileListModel.Entries"/> may be empty.</summary>
    Loaded,

    /// <summary>The read failed: <see cref="FileListModel.Error"/>.</summary>
    Failed,
}

/// <summary>Sort keys (ZTW Alt-S). The tie-breakers follow the spec, §1.2.4.</summary>
public enum FileSort
{
    /// <summary>Name, then extension.</summary>
    Name,

    /// <summary>Extension, then name.</summary>
    Extension,

    /// <summary>Last written, then name.</summary>
    Date,

    /// <summary>Size, then name.</summary>
    Size,

    /// <summary>The provider's order.</summary>
    Unsorted,
}

/// <summary>
/// The file window's Model: the leaf items of one container, read through an
/// <see cref="IFileSource"/> and kept sorted. Loading another container
/// cancels the read in progress, so moving through the tree never shows a
/// list that arrived late for a folder already left.
/// </summary>
public sealed class FileListModel : IDisposable
{
    private readonly IFileSource _source;
    private CancellationTokenSource? _load;
    private List<FileEntry> _unsorted = [];

    /// <summary>A model reading through <paramref name="source"/>.</summary>
    public FileListModel(IFileSource source) => _source = source ?? throw new ArgumentNullException(nameof(source));

    /// <summary>The container listed, or null.</summary>
    public string? Container { get; private set; }

    /// <summary>The state of <see cref="Entries"/>.</summary>
    public FileListState State { get; private set; }

    /// <summary>Why the last read failed.</summary>
    public Exception? Error { get; private set; }

    /// <summary>The items, sorted.</summary>
    public IReadOnlyList<FileEntry> Entries { get; private set; } = [];

    /// <summary>The sort key.</summary>
    public FileSort Sort { get; private set; } = FileSort.Name;

    /// <summary>Largest first, newest first, Z to A.</summary>
    public bool Descending { get; private set; }

    /// <summary>The sum of the items' sizes (those that have one).</summary>
    public long Bytes => Entries.Sum(e => e.Length ?? 0);

    /// <summary>The tag set the items are tagged in (the module's: <c>$Tagged</c>), or null: nothing can be tagged.</summary>
    public IFileTags? Tags { get; set; }

    /// <summary>The listed items that are tagged, in list order.</summary>
    public IEnumerable<FileEntry> Tagged => Tags is { } tags ? Entries.Where(tags.IsTagged) : [];

    /// <summary>How many listed items are tagged.</summary>
    public int TaggedCount => Tagged.Count();

    /// <summary>The sum of the tagged items' sizes.</summary>
    public long TaggedBytes => Tagged.Sum(e => e.Length ?? 0);

    /// <summary>Whether <paramref name="entry"/> is tagged.</summary>
    public bool IsTagged(FileEntry entry) => Tags?.IsTagged(entry) ?? false;

    /// <summary>Tags (ZTW <c>T</c>, Ctrl-T) or untags (<c>U</c>, Ctrl-U) <paramref name="entries"/>.</summary>
    public void SetTagged(IEnumerable<FileEntry> entries, bool tagged) => Tags?.SetTagged(entries, tagged);

    /// <summary>Flips the tags of <paramref name="entries"/> (ZTW <c>I</c>, Ctrl-I).</summary>
    public void InvertTags(IEnumerable<FileEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (Tags is not { } tags)
        {
            return;
        }

        var list = entries.ToList();
        var tagged = list.Where(tags.IsTagged).ToList();
        tags.SetTagged(list.Except(tagged), tagged: true);
        tags.SetTagged(tagged, tagged: false);
    }

    /// <summary>Anything changed (the view redraws).</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Lists <paramref name="container"/>. Resumes on the caller's context,
    /// so the UI thread mutates the model. A read cancelled by a later one
    /// changes nothing.
    /// </summary>
    public async Task LoadAsync(string container)
    {
        ArgumentNullException.ThrowIfNull(container);
        _load?.Cancel();
        var load = _load = new CancellationTokenSource();
        Container = container;
        State = FileListState.Loading;
        Error = null;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            var entries = await _source.GetFilesAsync(container, load.Token);
            if (load.IsCancellationRequested)
            {
                return;
            }

            _unsorted = [.. entries];
            State = FileListState.Loaded;
            Arrange();
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
            // A later load took over.
        }
        catch (Exception ex) when (!load.IsCancellationRequested)
        {
            State = FileListState.Failed;
            Error = ex;
            _unsorted = [];
            Entries = [];
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Lists nothing.</summary>
    public void Clear()
    {
        _load?.Cancel();
        Container = null;
        State = FileListState.None;
        Error = null;
        _unsorted = [];
        Entries = [];
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Cancels the read in progress.</summary>
    public void Dispose()
    {
        _load?.Cancel();
        _load?.Dispose();
        _load = null;
    }

    /// <summary>Sorts by <paramref name="sort"/>.</summary>
    public void SetSort(FileSort sort, bool descending = false)
    {
        Sort = sort;
        Descending = descending;
        Arrange();
    }

    private void Arrange()
    {
        IEnumerable<FileEntry> sorted = _unsorted;
        var names = StringComparer.CurrentCultureIgnoreCase;
        if (Sort != FileSort.Unsorted)
        {
            sorted = Sort switch
            {
                FileSort.Extension => _unsorted.OrderBy(e => e.Extension, names).ThenBy(e => e.Stem, names),
                FileSort.Date => _unsorted.OrderBy(e => e.Modified ?? DateTime.MinValue).ThenBy(e => e.Name, names),
                FileSort.Size => _unsorted.OrderBy(e => e.Length ?? -1).ThenBy(e => e.Name, names),
                _ => _unsorted.OrderBy(e => e.Stem, names).ThenBy(e => e.Extension, names),
            };
            if (Descending)
            {
                sorted = sorted.Reverse();
            }
        }

        Entries = [.. sorted];
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
