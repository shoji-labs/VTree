using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// A prompt's history lists, from a <c>ZTW.HST</c> file (<see cref="ZtwHistory"/>):
/// the history window's store and the prompt's Up and Down.
/// </summary>
/// <remarks>
/// The file is never read or written on the UI thread (it is under the
/// user's Documents, often on OneDrive): <see cref="LoadAsync"/> reads its
/// lists off it (seeding the file from ZTreeWin's the first time), and until
/// then the lists are empty. Changes apply to the lists at once and are
/// written by one writer, in order, off the UI thread; a write that fails
/// is said (<see cref="Failed"/>).
/// </remarks>
public sealed class ZtwHistoryStore : IHistoryStore
{
    private readonly ProviderSpace _space;
    private readonly IReadOnlyList<string> _wanted;
    private readonly Dictionary<string, List<HistoryEntry>> _lists = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();
    private readonly System.Threading.Channels.Channel<HistoryChange> _changes = System.Threading.Channels.Channel.CreateUnbounded<HistoryChange>(new() { SingleReader = true });

    /// <summary>The lists <paramref name="lists"/> of <paramref name="path"/> (<c>$PwrZTreeHistoryPath</c>), seeded through <paramref name="space"/>.</summary>
    public ZtwHistoryStore(string path, IReadOnlyList<string> lists, ProviderSpace space)
    {
        Path = path ?? throw new ArgumentNullException(nameof(path));
        _wanted = lists ?? throw new ArgumentNullException(nameof(lists));
        _space = space ?? throw new ArgumentNullException(nameof(space));
        _loaded = Task.Run(LoadCoreAsync);
        _ = Task.Run(WriteAllAsync);
    }

    private readonly Task<string?> _loaded;

    /// <summary>The file.</summary>
    public string Path { get; }

    /// <summary>Raised off the UI thread when the file could not be written or read: what failed.</summary>
    public event EventHandler<string>? Failed;

    /// <summary>
    /// The lists being read off the UI thread (started when the store is
    /// made), after seeding the file from ZTreeWin's the first time: where
    /// it was seeded from, or null.
    /// </summary>
    public Task<string?> LoadAsync() => _loaded;

    /// <summary>A list's entries, newest first (as loaded and changed since).</summary>
    public IReadOnlyList<string> Recent(string list) => Snapshot(list).Select(e => e.Text).ToList();


    private async Task<string?> LoadCoreAsync()
    {
        try
        {
            var seeded = await ZtwHistory.SeedAsync(_space, Path).ConfigureAwait(false);
            foreach (var list in _wanted)
            {
                var entries = ZtwHistory.Entries(Path, list).ToList();
                lock (_lock)
                {
                    _lists.TryAdd(list, entries); // a list changed meanwhile keeps its change
                }
            }

            return seeded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Management.Automation.RuntimeException)
        {
            Failed?.Invoke(this, $"history: {Path}: {ex.Message}");
            return null;
        }
    }

    // One writer, in order: each change read, applied and written whole, as ZtwHistory does.
    private async Task WriteAllAsync()
    {
        await _loaded.ConfigureAwait(false); // the file is seeded before anything is written to it
        await foreach (var change in _changes.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                change.WriteTo(Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Failed?.Invoke(this, $"history: {Path}: {ex.Message}");
            }
        }
    }

    private List<HistoryEntry> Snapshot(string list)
    {
        lock (_lock)
        {
            return _lists.TryGetValue(list, out var entries) ? [.. entries] : [];
        }
    }

    // A list to change, made when it was never loaded.
    private List<HistoryEntry> ListOf(string list)
    {
        if (!_lists.TryGetValue(list, out var entries))
        {
            entries = [];
            _lists[list] = entries;
        }

        return entries;
    }

    // One change to write: what it is, and the file call that makes it.
    private sealed record HistoryChange(string List, string Text, char? Mark, HistoryChangeKind Kind)
    {
        public void WriteTo(string path)
        {
            switch (Kind)
            {
                case HistoryChangeKind.Add:
                    ZtwHistory.Add(path, List, Text);
                    break;
                case HistoryChangeKind.Remove:
                    ZtwHistory.Remove(path, List, Text);
                    break;
                case HistoryChangeKind.Mark:
                    ZtwHistory.SetMark(path, List, Text, Mark);
                    break;
            }
        }
    }

    private enum HistoryChangeKind
    {
        Add,
        Remove,
        Mark,
    }

    /// <summary>
    /// A prompt's lists for the window's Tab, and which one is its own:
    /// a rename's (and Copy/Move's "as:") are ZTW's File and Dir lists; any
    /// other prompt has its one list.
    /// </summary>
    public static (IReadOnlyList<HistoryMode> Modes, int Mode) ModesFor(string list)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (list is ZtwHistory.FileRename or ZtwHistory.DirectoryRename)
        {
            return ([new("File", ZtwHistory.FileRename), new("Dir", ZtwHistory.DirectoryRename)], list == ZtwHistory.FileRename ? 0 : 1);
        }

        var name = list switch
        {
            ZtwHistory.Destination => "Path",
            ZtwHistory.PSItemSpec => "Filespec",
            ZtwHistory.Execute => "Command",
            _ => list,
        };
        return ([new(name, list)], 0);
    }

    /// <summary>What goes between the line and an entry appended from the window: <c>|</c> chains renames, <c>,</c> joins filespecs (spec §3.6.1).</summary>
    public static string? SeparatorFor(string list) => list switch
    {
        ZtwHistory.FileRename or ZtwHistory.DirectoryRename => "|",
        ZtwHistory.PSItemSpec => ",",
        _ => null,
    };

    /// <inheritdoc/>
    public IReadOnlyList<HistoryItem> Read(string list) =>
        Snapshot(list).Select(e => new HistoryItem(e.Text, e.Mark)).ToList();

    /// <inheritdoc/>
    public void Add(string list, string text)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(text);
        if (!ZtwHistory.Fits(text))
        {
            return;
        }

        lock (_lock)
        {
            _lists[list] = ZtwHistory.Added(ListOf(list), list, text);
        }

        _changes.Writer.TryWrite(new HistoryChange(list, text, null, HistoryChangeKind.Add));
    }

    /// <inheritdoc/>
    public bool Remove(string list, string text)
    {
        bool removed;
        lock (_lock)
        {
            removed = ZtwHistory.RemoveFrom(ListOf(list), text);
        }

        if (removed)
        {
            _changes.Writer.TryWrite(new HistoryChange(list, text, null, HistoryChangeKind.Remove));
        }

        return removed;
    }

    /// <inheritdoc/>
    public bool SetMark(string list, string text, char? mark)
    {
        if (mark is { } m && m != '+' && !char.IsAsciiLetterOrDigit(m))
        {
            throw new ArgumentOutOfRangeException(nameof(mark), mark, "A mark is +, a letter or a digit.");
        }

        bool set;
        lock (_lock)
        {
            set = ZtwHistory.MarkIn(ListOf(list), text, mark);
        }

        if (set)
        {
            _changes.Writer.TryWrite(new HistoryChange(list, text, mark, HistoryChangeKind.Mark));
        }

        return set;
    }
}
