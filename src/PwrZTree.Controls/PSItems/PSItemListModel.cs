using ShojiTty.Controls;
namespace PwrZTree.Controls;

/// <summary>
/// One leaf item of a container, as the item list shows it: whatever the
/// provider lists (an environment variable, a registry value, a FileSystem
/// item...). The fields a provider lacks stay null and their columns blank.
/// </summary>
/// <param name="Name">The item's name (with its extension).</param>
/// <param name="Path">Its identity: a drive-qualified path.</param>
public sealed record PSItemEntry(string Name, string Path)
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
public interface IPSItemSource
{
    /// <summary>The leaf items of <paramref name="container"/>, in the provider's order.</summary>
    Task<IReadOnlyList<PSItemEntry>> GetPSItemsAsync(string container, CancellationToken cancellationToken);

    /// <summary>
    /// A viewport of them: <paramref name="take"/> items after the first
    /// <paramref name="skip"/>, in the provider's order (the module's:
    /// <c>Get-ChildItem | Select-Object -Skip $IndexStart -First $Size</c>,
    /// which stops reading once it has them). Fewer than asked: the end.
    /// </summary>
    async Task<IReadOnlyList<PSItemEntry>> GetPSItemsAsync(string container, int skip, int take, CancellationToken cancellationToken) =>
        [.. (await GetPSItemsAsync(container, cancellationToken).ConfigureAwait(false)).Skip(skip).Take(take)];
}

/// <summary>What an item list holds.</summary>
public enum PSItemListState
{
    /// <summary>No container, or one not logged (ZTW's "not logged").</summary>
    None,

    /// <summary>Being read.</summary>
    Loading,

    /// <summary>Read; <see cref="PSItemListModel.Entries"/> may be empty.</summary>
    Loaded,

    /// <summary>The read failed: <see cref="PSItemListModel.Error"/>.</summary>
    Failed,
}

/// <summary>Sort keys (ZTW Alt-S). The tie-breakers follow the spec, §1.2.4.</summary>
public enum PSItemSort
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

    /// <summary>Time of day, then date, then name.</summary>
    Time,

    /// <summary>The length of the name, then the name.</summary>
    Length,

    /// <summary>The name with its leading digits and punctuation skipped.</summary>
    Alpha,

    /// <summary>Runs of digits compared as numbers (<c>file2</c> before <c>file10</c>).</summary>
    Number,

    /// <summary>The number after any leading non-digits, then the name.</summary>
    Value,
}

/// <summary>What an item list lists (ZTW's modes of its item list).</summary>
public enum PSItemScope
{
    /// <summary>One container's items.</summary>
    Container,

    /// <summary>Branch: the container and every logged one below it.</summary>
    Branch,

    /// <summary>Showall: every logged container of the drive.</summary>
    Showall,

    /// <summary>Global: every logged container of every logged drive.</summary>
    Global,
}

/// <summary>
/// The item list's Model: the leaf items of one container, read through an
/// <see cref="IPSItemSource"/> a viewport at a time and kept sorted. Loading
/// another container cancels the read in progress, so moving through the
/// tree never shows a list that arrived late for a container already left.
/// </summary>
public sealed class PSItemListModel : IDisposable
{
    private readonly IPSItemSource _source;
    private CancellationTokenSource? _load;
    private List<PSItemEntry> _unsorted = [];

    /// <summary>A model reading through <paramref name="source"/>.</summary>
    public PSItemListModel(IPSItemSource source) => _source = source ?? throw new ArgumentNullException(nameof(source));

    /// <summary>The container listed, or null (for several: the first, where the list was asked for).</summary>
    public string? Container { get; private set; }

    /// <summary>What is listed: one container, or a branch, a drive, every drive.</summary>
    public PSItemScope Scope { get; private set; }

    /// <summary>While several containers are read: how many are done, of how many.</summary>
    public (int Done, int Of) Reading { get; private set; }

    /// <summary>Which items are listed (<see cref="PSItemSpec.All"/>: all).</summary>
    public PSItemSpec Spec { get; private set; } = PSItemSpec.All;

    /// <summary>Only the tagged items are listed (ZTW's Tags-Only mode).</summary>
    public bool TagsOnly { get; private set; }

    /// <summary>All the items read, before the filespec: their count (ZTW's Total).</summary>
    public int TotalCount => _unsorted.Count;

    /// <summary>All the items read: their bytes.</summary>
    public long TotalBytes => _unsorted.Sum(e => e.Length ?? 0);

    /// <summary>The state of <see cref="Entries"/>.</summary>
    public PSItemListState State { get; private set; }

    /// <summary>Why the last read failed.</summary>
    public Exception? Error { get; private set; }

    /// <summary>The items that pass the filespec (and Tags-Only), sorted.</summary>
    public IReadOnlyList<PSItemEntry> Entries { get; private set; } = [];

    /// <summary>The sort key.</summary>
    public PSItemSort Sort { get; private set; } = PSItemSort.Name;

    /// <summary>Largest first, newest first, Z to A.</summary>
    public bool Descending { get; private set; }

    /// <summary>The sum of the items' sizes (those that have one).</summary>
    public long Bytes => Entries.Sum(e => e.Length ?? 0);

    /// <summary>The tag set the items are tagged in (the module's: <c>$Tagged</c>), or null: nothing can be tagged.</summary>
    public IPSItemTags? Tags { get; set; }

    /// <summary>The listed items that are tagged, in list order.</summary>
    public IEnumerable<PSItemEntry> Tagged => Tags is { } tags ? Entries.Where(tags.IsTagged) : [];

    /// <summary>How many listed items are tagged.</summary>
    public int TaggedCount => Tagged.Count();

    /// <summary>The sum of the tagged items' sizes.</summary>
    public long TaggedBytes => Tagged.Sum(e => e.Length ?? 0);

    /// <summary>Whether <paramref name="entry"/> is tagged.</summary>
    public bool IsTagged(PSItemEntry entry) => Tags?.IsTagged(entry) ?? false;

    /// <summary>Tags (ZTW <c>T</c>, Ctrl-T) or untags (<c>U</c>, Ctrl-U) <paramref name="entries"/>.</summary>
    public void SetTagged(IEnumerable<PSItemEntry> entries, bool tagged) => Tags?.SetTagged(entries, tagged);

    /// <summary>Flips the tags of <paramref name="entries"/> (ZTW <c>I</c>, Ctrl-I).</summary>
    public void InvertTags(IEnumerable<PSItemEntry> entries)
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
    /// Reads again what is listed (ZTW's F3 in the item list): the same
    /// containers, scope and Tags-Only; tags are kept (they are the tag set's).
    /// </summary>
    public Task ReloadAsync() => _containers is { } containers ? LoadAsync(containers, Scope, TagsOnly) : Task.CompletedTask;

    private IReadOnlyList<string>? _containers;

    /// <summary>
    /// Lists <paramref name="container"/>. Resumes on the caller's context,
    /// so the UI thread mutates the model. A read cancelled by a later one
    /// changes nothing.
    /// </summary>
    public Task LoadAsync(string container)
    {
        ArgumentNullException.ThrowIfNull(container);
        return LoadAsync([container], PSItemScope.Container);
    }

    /// <summary>
    /// Lists the items of every container in <paramref name="containers"/>
    /// together (Branch, Showall, Global), read one after the other; the
    /// first one is where the list was asked for. Tags-Only ends with a new
    /// list unless <paramref name="tagsOnly"/>.
    /// </summary>
    public async Task LoadAsync(IReadOnlyList<string> containers, PSItemScope scope, bool tagsOnly = false)
    {
        ArgumentNullException.ThrowIfNull(containers);
        _load?.Cancel();
        var load = _load = new CancellationTokenSource();
        _containers = containers;
        Container = containers.Count > 0 ? containers[0] : null;
        Scope = scope;
        TagsOnly = tagsOnly;
        State = PSItemListState.Loading;
        Reading = (0, containers.Count);
        Error = null;
        IndexStart = 0;
        _wantAll = false;

        // One container is read a viewport at a time; a scope's containers are read whole.
        _byViewport = scope == PSItemScope.Container && containers.Count == 1 ? containers[0] : null;
        IsComplete = _byViewport is null;
        var take = ViewportTake();
        Task<List<PSItemEntry>> read = _byViewport is { } container
            ? FirstViewportAsync(container, take, load.Token)
            : ReadContainersAsync(containers, load.Token);
        Read = read;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            var all = await read;
            if (load.IsCancellationRequested)
            {
                return;
            }

            _unsorted = all;
            IsComplete = _byViewport is null || all.Count < take;
            State = PSItemListState.Loaded;
            Arrange();
            ReadAhead();
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
            // A later load took over.
        }
        catch (Exception ex) when (!load.IsCancellationRequested)
        {
            State = PSItemListState.Failed;
            Error = ex;
            _unsorted = [];
            Entries = [];
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The read of what is listed while it is read (it faults when the read
    /// fails, as <see cref="PSItemListState.Failed"/>), or null: what a view's
    /// <see cref="BusyRing"/> follows.
    /// </summary>
    public Task? Read { get; private set; }

    /// <summary>The items read before the view says its viewport (and the least a viewport reads).</summary>
    public const int FirstViewport = 200;

    /// <summary>The viewport the view shows: the index of its first item in <see cref="Entries"/>.</summary>
    public int IndexStart { get; private set; }

    /// <summary>The viewport the view shows: how many items it holds (until the view says: half the first viewport, so a load reads that viewport alone).</summary>
    public int Size { get; private set; } = FirstViewport / 2;

    /// <summary>
    /// Every item of the container has been read. A container is read a viewport at
    /// a time (<see cref="SetViewport"/>): until then, counts and totals are
    /// those read so far.
    /// </summary>
    public bool IsComplete { get; private set; } = true;

    private string? _byViewport; // the container read a viewport at a time, or null (a scope, read whole)
    private Task? _more;       // the next viewport being read
    private bool _wantAll;     // something needs every item: read the rest

    /// <summary>
    /// The view's viewport (<paramref name="indexStart"/>, <paramref name="size"/>
    /// items), set as it draws: when it comes near the end of what has been
    /// read, the next viewport is read, one more viewport ahead.
    /// </summary>
    public void SetViewport(int indexStart, int size)
    {
        IndexStart = Math.Max(0, indexStart);
        Size = Math.Max(1, size);
        ReadAhead();
    }

    /// <summary>Reads every item of the container that is not read yet (End, a sort by date, tagging the whole list); returns when they are.</summary>
    public async Task CompleteAsync()
    {
        _wantAll = true;
        while (!IsComplete && State == PSItemListState.Loaded && _load is { IsCancellationRequested: false })
        {
            if (_more is not { IsCompleted: false })
            {
                ReadAhead();
            }

            if (_more is { } more)
            {
                await more;
            }
        }
    }

    /// <summary>Tags or untags every listed item, once all of them have been read (Ctrl-T, Ctrl-U).</summary>
    public async Task SetAllTaggedAsync(bool tagged)
    {
        await CompleteAsync();
        SetTagged(Entries, tagged);
    }

    /// <summary>Flips every listed item's tag, once all of them have been read (Alt-I).</summary>
    public async Task InvertAllAsync()
    {
        await CompleteAsync();
        InvertTags(Entries);
    }

    // A sort by anything but the name (or the provider's order) needs every item.
    private bool NeedsAll => _wantAll || Sort is not (PSItemSort.Name or PSItemSort.Unsorted);

    // How many items the next read takes: everything, or two viewports from where the view is.
    private int ViewportTake() => NeedsAll ? int.MaxValue : Math.Max(FirstViewport, 2 * Size);

    private async Task<List<PSItemEntry>> FirstViewportAsync(string container, int take, CancellationToken cancellationToken) =>
        [.. await _source.GetPSItemsAsync(container, 0, take, cancellationToken)];

    // The next viewport, when the view's viewport reaches past what is read (or everything is wanted).
    private void ReadAhead()
    {
        if (IsComplete || _byViewport is null || State != PSItemListState.Loaded || _more is { IsCompleted: false } || _load is not { } load)
        {
            return;
        }

        if (!NeedsAll && Entries.Count >= IndexStart + (2 * Size))
        {
            return;
        }

        _more = NextViewportAsync(_byViewport, ViewportTake(), load.Token);
    }

    private async Task NextViewportAsync(string container, int take, CancellationToken cancellationToken)
    {
        var read = _source.GetPSItemsAsync(container, _unsorted.Count, take, cancellationToken);
        Read = read;
        try
        {
            // No ConfigureAwait(false): the model is changed on the caller's (UI) context.
            var items = await read;
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            _unsorted.AddRange(items);
            IsComplete = items.Count < take;
            Arrange();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return; // another container took over
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            State = PSItemListState.Failed;
            Error = ex;
            IsComplete = true;
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        _more = null;
        ReadAhead(); // a filespec may leave the viewport short: read on
    }

    // Every container's items, one container after the other, counted in Reading.
    private async Task<List<PSItemEntry>> ReadContainersAsync(IReadOnlyList<string> containers, CancellationToken cancellationToken)
    {
        var all = new List<PSItemEntry>();
        foreach (var container in containers)
        {
            // No ConfigureAwait(false): the count is the model's, changed on the caller's (UI) context.
            all.AddRange(await _source.GetPSItemsAsync(container, cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            Reading = (Reading.Done + 1, containers.Count);
            if (containers.Count > 1)
            {
                Changed?.Invoke(this, EventArgs.Empty); // "Reading 3 of 40 containers"
            }
        }

        return all;
    }

    /// <summary>Lists nothing: no container (a container not logged), and the scope back to a container.</summary>
    public void Clear()
    {
        _load?.Cancel();
        _containers = null;
        _byViewport = null;
        IsComplete = true;
        Container = null;
        Scope = PSItemScope.Container;
        TagsOnly = false;
        State = PSItemListState.None;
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
    public void SetSort(PSItemSort sort, bool descending = false)
    {
        Sort = sort;
        Descending = descending;
        Arrange();
        ReadAhead(); // a sort by date or size needs every item
    }

    /// <summary>Lists only the items that pass <paramref name="spec"/> (ZTW F).</summary>
    public void SetSpec(PSItemSpec spec)
    {
        Spec = spec ?? throw new ArgumentNullException(nameof(spec));
        Arrange();
        ReadAhead();
    }

    /// <summary>Lists only the tagged items, or all again (ZTW's Tags-Only).</summary>
    public void SetTagsOnly(bool tagsOnly)
    {
        TagsOnly = tagsOnly;
        Arrange();
        ReadAhead();
    }

    private void Arrange()
    {
        var listed = _unsorted.Where(Spec.IsMatch).Where(e => !TagsOnly || IsTagged(e)).ToList();
        IEnumerable<PSItemEntry> sorted = listed;
        var names = StringComparer.CurrentCultureIgnoreCase;
        if (Sort != PSItemSort.Unsorted)
        {
            var ordered = Sort switch
            {
                PSItemSort.Extension => listed.OrderBy(e => e.Extension, names).ThenBy(e => e.Stem, names),
                PSItemSort.Date => listed.OrderBy(e => e.Modified ?? DateTime.MinValue).ThenBy(e => e.Name, names),
                PSItemSort.Time => listed.OrderBy(e => e.Modified?.TimeOfDay ?? TimeSpan.Zero).ThenBy(e => e.Modified ?? DateTime.MinValue).ThenBy(e => e.Name, names),
                PSItemSort.Size => listed.OrderBy(e => e.Length ?? -1).ThenBy(e => e.Name, names),
                PSItemSort.Length => listed.OrderBy(e => e.Name.Length).ThenBy(e => e.Name, names),
                PSItemSort.Alpha => listed.OrderBy(e => FromFirstLetter(e.Name), names).ThenBy(e => e.Name, names),
                PSItemSort.Number => listed.OrderBy(e => e.Name, NaturalOrder.Instance),
                PSItemSort.Value => listed.OrderBy(e => NaturalOrder.LeadingNumber(e.Name)).ThenBy(e => e.Name, names),
                _ => listed.OrderBy(e => e.Stem, names).ThenBy(e => e.Extension, names),
            };
            sorted = ordered.ThenBy(e => e.Path, names); // the same name in several containers: by its path
            if (Descending)
            {
                sorted = sorted.Reverse();
            }
        }

        Entries = [.. sorted];
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ZTW's Alpha sort: leading digits and punctuation skipped.
    private static string FromFirstLetter(string name)
    {
        var first = 0;
        while (first < name.Length && !char.IsLetter(name[first]))
        {
            first++;
        }

        return name[first..];
    }
}

/// <summary>Names compared with their runs of digits as numbers: <c>file2</c> before <c>file10</c> (ZTW's nuMber sort).</summary>
public sealed class NaturalOrder : IComparer<string>
{
    /// <summary>The comparer.</summary>
    public static NaturalOrder Instance { get; } = new();

    /// <summary>The number after any leading non-digits (ZTW's Value sort); items without one come last.</summary>
    public static decimal LeadingNumber(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var start = 0;
        while (start < name.Length && !char.IsAsciiDigit(name[start]))
        {
            start++;
        }

        var end = start;
        while (end < name.Length && (char.IsAsciiDigit(name[end]) || (name[end] == '.' && end + 1 < name.Length && char.IsAsciiDigit(name[end + 1]))))
        {
            end++;
        }

        return end > start && decimal.TryParse(name[start..end], System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : decimal.MaxValue;
    }

    /// <inheritdoc/>
    public int Compare(string? x, string? y)
    {
        if (x is null || y is null)
        {
            return x is null ? (y is null ? 0 : -1) : 1;
        }

        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                var (a, b) = (Run(x, ref i), Run(y, ref j));
                var byValue = a.TrimStart('0').Length.CompareTo(b.TrimStart('0').Length);
                if (byValue == 0)
                {
                    byValue = string.CompareOrdinal(a.TrimStart('0'), b.TrimStart('0'));
                }

                if (byValue != 0)
                {
                    return byValue;
                }

                continue;
            }

            var byChar = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
            if (byChar != 0)
            {
                return byChar;
            }

            i++;
            j++;
        }

        return (x.Length - i).CompareTo(y.Length - j);
    }

    private static string Run(string text, ref int at)
    {
        var start = at;
        while (at < text.Length && char.IsAsciiDigit(text[at]))
        {
            at++;
        }

        return text[start..at];
    }
}
