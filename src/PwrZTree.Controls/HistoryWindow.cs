using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>An entry of a history list.</summary>
/// <param name="Text">What was typed.</param>
/// <param name="Mark">Null when unmarked; <c>+</c> kept (Ins); a letter or digit, its bookmark.</param>
public sealed record HistoryItem(string Text, char? Mark = null);

/// <summary>One of a prompt's history lists, as the window's Tab steps through them (ZTW: File, Dir).</summary>
/// <param name="Name">Its name in the window (<c>File</c>).</param>
/// <param name="List">Its code in the store (<c>ws</c>).</param>
public sealed record HistoryMode(string Name, string List);

/// <summary>Where history lists live (the module: ZTW.HST). Read and written on the UI thread: small files.</summary>
public interface IHistoryStore
{
    /// <summary>A list, newest first.</summary>
    IReadOnlyList<HistoryItem> Read(string list);

    /// <summary>Puts a line first in a list.</summary>
    void Add(string list, string text);

    /// <summary>Removes an unmarked entry; false when there was none.</summary>
    bool Remove(string list, string text);

    /// <summary>Marks an entry (<c>+</c>, a letter or digit) or unmarks it (null); false when a letter is another entry's.</summary>
    bool SetMark(string list, string text, char? mark);
}

/// <summary>A list kept in memory (the session's bookmarks): one list, newest first, no marks.</summary>
public sealed class MemoryHistoryStore : IHistoryStore
{
    private readonly List<string> _items = [];

    /// <summary>The entries, newest first.</summary>
    public IReadOnlyList<string> Items => _items;

    /// <inheritdoc/>
    public IReadOnlyList<HistoryItem> Read(string list) => _items.Select(i => new HistoryItem(i)).ToList();

    /// <inheritdoc/>
    public void Add(string list, string text)
    {
        _items.Remove(text);
        _items.Insert(0, text);
    }

    /// <inheritdoc/>
    public bool Remove(string list, string text) => _items.Remove(text);

    /// <inheritdoc/>
    public bool SetMark(string list, string text, char? mark) => false;

    /// <summary>Keeps the newest <paramref name="count"/>.</summary>
    public void Trim(int count)
    {
        if (_items.Count > count)
        {
            _items.RemoveRange(count, _items.Count - count);
        }
    }

    /// <summary>Forgets every entry.</summary>
    public void Clear() => _items.Clear();
}

/// <summary>Which entries the window shows (Left/Right).</summary>
public enum HistoryFilter
{
    /// <summary>Every entry.</summary>
    All,

    /// <summary>Marked ones (kept or bookmarked).</summary>
    Marked,

    /// <summary>Bookmarked ones (a letter or digit).</summary>
    Bookmarked,

    /// <summary>Unmarked ones.</summary>
    Unmarked,
}

/// <summary>The window's order (Alt+Left/Right).</summary>
public enum HistorySort
{
    /// <summary>As kept: oldest at the top, newest at the bottom.</summary>
    None,

    /// <summary>By mark: bookmarks in order, then kept, then unmarked.</summary>
    Mark,

    /// <summary>By text.</summary>
    Text,
}

/// <summary>An entry was taken from the window.</summary>
/// <param name="text">The entry.</param>
/// <param name="execute">Alt+mark: do it at once (the prompt accepts it).</param>
/// <param name="append">| or +: added to the line; the window stays open.</param>
public sealed class HistoryRetrievedEventArgs(string text, bool execute, bool append) : EventArgs
{
    /// <summary>The entry.</summary>
    public string Text { get; } = text;

    /// <summary>Do it at once.</summary>
    public bool Execute { get; } = execute;

    /// <summary>Added to the line, the window still open.</summary>
    public bool Append { get; } = append;
}

/// <summary>
/// ZTW's history window (spec §3.6.1), opened from a prompt (Up at the newest
/// entry, Down at the oldest): the list, oldest at the top, each entry with
/// its mark (<c>■</c> kept, or its letter); the keys; what is shown and in
/// which order. Every change is written to the store at once.
/// </summary>
/// <remarks>
/// Keys: arrows, PgUp/PgDn, Home/End move; Enter, or an entry's letter or
/// digit, takes it into the line; Alt with its letter takes it and does it;
/// <c>|</c> or <c>+</c> appends it (with the prompt's separator) and stays;
/// Del removes an unmarked entry; Ins keeps or unkeeps it; Ctrl with a letter
/// or digit bookmarks it (or goes to the entry that has that letter);
/// Left/Right filter; Alt+Left/Right sort; Ctrl+Ins copies it; Tab and
/// Shift+Tab switch lists (File, Dir); F4 reads the file again; Esc closes.
/// </remarks>
public sealed class HistoryWindow : Element
{
    /// <summary>The glyph of a kept entry (stored as <c>+</c>).</summary>
    public const string KeptGlyph = "■";

    /// <summary>Rows under the list: the keys (two) and what is shown.</summary>
    public const int FooterRows = 3;

    private readonly IHistoryStore _store;
    private List<HistoryItem> _shown = [];

    /// <summary>The window over <paramref name="modes"/>' lists of <paramref name="store"/>, showing <paramref name="mode"/>, the cursor at the newest entry or the oldest.</summary>
    public HistoryWindow(IHistoryStore store, IReadOnlyList<HistoryMode> modes, int mode, bool atNewest)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        Modes = modes is { Count: > 0 } ? modes : throw new ArgumentException("A history window needs a list.", nameof(modes));
        Mode = Math.Clamp(mode, 0, modes.Count - 1);
        IsFocusable = true;
        ZIndex = int.MaxValue;
        KeyPressed += OnKey;
        Reload();
        Cursor = atNewest ? Math.Max(0, _shown.Count - 1) : 0;
    }

    /// <summary>The prompt's lists.</summary>
    public IReadOnlyList<HistoryMode> Modes { get; }

    /// <summary>
    /// A plain list (ZTW's F11 bookmarks): Up/Down, Enter and Del only; no
    /// marks, filters, sorting or lists to switch.
    /// </summary>
    public bool Plain { get; init; }

    /// <summary>The title on the top border, or null.</summary>
    public string? Title { get; init; }

    /// <summary>The list shown.</summary>
    public int Mode { get; private set; }

    /// <summary>Which entries are shown.</summary>
    public HistoryFilter Filter { get; private set; }

    /// <summary>In which order.</summary>
    public HistorySort Sort { get; private set; }

    /// <summary>The highlighted entry's index in <see cref="Shown"/>.</summary>
    public int Cursor { get; private set; }

    /// <summary>The first entry on screen.</summary>
    public int Top { get; private set; }

    /// <summary>The entries shown, top to bottom.</summary>
    public IReadOnlyList<HistoryItem> Shown => _shown;

    /// <summary>The highlighted entry, or null when the list is empty.</summary>
    public HistoryItem? Current => Cursor < _shown.Count ? _shown[Cursor] : null;

    /// <summary>Frame and words.</summary>
    public Style Text { get => _text ?? Theme.Frame; set => _text = value; }

    private Style? _text;

    /// <summary>Entries and keys.</summary>
    public Style Value { get => _value ?? Theme.Value; set => _value = value; }

    private Style? _value;

    /// <summary>The highlighted entry.</summary>
    public Style Highlight { get => _highlight ?? Theme.Bar; set => _highlight = value; }

    private Style? _highlight;

    /// <summary>An entry was taken (Enter, its mark, Alt+mark, | or +).</summary>
    public event EventHandler<HistoryRetrievedEventArgs>? Retrieved;

    /// <summary>Esc.</summary>
    public event EventHandler? Cancelled;

    /// <summary>Ctrl+Ins: the host puts the text on the clipboard.</summary>
    public event EventHandler<HistoryRetrievedEventArgs>? CopyRequested;

    /// <summary>Rows the window wants for <paramref name="entries"/> entries: the frame, the entries, the footer.</summary>
    public static int HeightFor(int entries) => 2 + Math.Max(1, entries) + 1 + FooterRows;

    private int ListRows => Math.Max(1, Bounds.Height - 3 - FooterRows);

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        var width = canvas.Width;
        var height = canvas.Height;
        if (width < 4 || height < 4)
        {
            return;
        }

        canvas.Clear(Text);
        var rule = height - 2 - FooterRows;
        canvas.Write(0, 0, "┌" + new string('─', width - 2) + "┐", Text);
        for (var row = 1; row < height - 1; row++)
        {
            canvas.Write(row, 0, "│", Text);
            canvas.Write(row, width - 1, "│", Text);
        }

        if (Title is { Length: > 0 } title)
        {
            var shown = TextCells.Truncate($" {title} ", width - 2);
            canvas.Write(0, Math.Max(1, (width - TextCells.Width(shown)) / 2), shown, Text);
        }

        canvas.Write(rule, 0, "├" + new string('─', width - 2) + "┤", Text);
        canvas.Write(height - 1, 0, "└" + new string('─', width - 2) + "┘", Text);

        var rows = rule - 1;
        Top = Math.Clamp(Top, Math.Max(0, Cursor - rows + 1), Math.Max(0, Math.Min(Cursor, _shown.Count - rows)));
        if (_shown.Count == 0)
        {
            canvas.Write(1, 2, Filter == HistoryFilter.All ? "(no entries)" : "(no entries shown)", Text);
        }

        for (var i = 0; i < rows && Top + i < _shown.Count; i++)
        {
            var item = _shown[Top + i];
            var style = Top + i == Cursor ? Highlight : Value;
            var mark = item.Mark is null ? " " : item.Mark == '+' ? KeptGlyph : item.Mark.ToString()!;
            canvas.Write(1 + i, 1, mark, Top + i == Cursor ? Highlight : Text);
            canvas.Fill(new Rect(1 + i, 2, 1, width - 3), ' ', style);
            canvas.Write(1 + i, 3, TextCells.Truncate(item.Text, Math.Max(0, width - 5)), style);
        }

        if (Plain)
        {
            Line(canvas, rule + 1, ["{↑↓ PgUp PgDn Home End} Navigate", "{◄─┘} Go", "{Del} Delete", "{Esc} Cancel"]);
            return;
        }

        var modes = Modes.Count > 1 ? $"{{Tab}} List ({Modes[Mode].Name})" : $"List ({Modes[Mode].Name})";
        Line(canvas, rule + 1, ["{↑↓ PgUp PgDn Home End} Navigate", "{←→} Filter", "{Alt+←→} Sort", "{Del} Delete", "{Ins} Mark"]);
        Line(canvas, rule + 2, ["{A..Z 0..9 ◄─┘} Retrieve", "{|} Append", "{Ctrl+Ins} Copy", "{F4} Reload", modes]);
        canvas.Write(rule + 3, 2, $"Shown: {Filter}    Sorted by: {Sort}", Text);
        canvas.Write(rule + 3, Math.Max(2, width - 13), "Esc Cancel", Text);
    }

    private void Line(Canvas canvas, int row, IReadOnlyList<string> commands)
    {
        var column = 2;
        foreach (var command in commands)
        {
            foreach (var (text, isKey) in CommandMenu.Parse(command))
            {
                column = canvas.Write(row, column, text, isKey ? Value : Text);
            }

            column += 2;
        }
    }

    // The mode's list, filtered and sorted, the cursor on the same entry when it is still shown.
    private void Reload(string? keep = null)
    {
        var items = _store.Read(Modes[Mode].List).Reverse(); // oldest at the top
        items = Filter switch
        {
            HistoryFilter.Marked => items.Where(i => i.Mark is not null),
            HistoryFilter.Bookmarked => items.Where(i => i.Mark is { } m && m != '+'),
            HistoryFilter.Unmarked => items.Where(i => i.Mark is null),
            _ => items,
        };
        items = Sort switch
        {
            HistorySort.Mark => items.OrderBy(i => i.Mark is null ? 2 : i.Mark == '+' ? 1 : 0).ThenBy(i => i.Mark ?? ' '),
            HistorySort.Text => items.OrderBy(i => i.Text, StringComparer.CurrentCultureIgnoreCase),
            _ => items,
        };
        _shown = items.ToList();
        var at = keep is null ? -1 : _shown.FindIndex(i => i.Text == keep);
        Cursor = at >= 0 ? at : Math.Clamp(Cursor, 0, Math.Max(0, _shown.Count - 1));
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        e.Handled = true; // modal
        var key = e.Key;
        var alt = (key.Modifiers & KeyModifiers.Alt) != 0;
        var control = (key.Modifiers & KeyModifiers.Control) != 0;
        var current = Current;
        if (Plain && key.Key is not (KeyCode.Up or KeyCode.Down or KeyCode.PageUp or KeyCode.PageDown or KeyCode.Home or KeyCode.End
            or KeyCode.Enter or KeyCode.Escape or KeyCode.Delete))
        {
            return; // a plain list: no marks, filters, sorts or lists
        }

        switch (key.Key)
        {
            case KeyCode.Up:
                Cursor = Math.Max(0, Cursor - 1);
                break;
            case KeyCode.Down:
                Cursor = Math.Min(Math.Max(0, _shown.Count - 1), Cursor + 1);
                break;
            case KeyCode.PageUp:
                Cursor = Math.Max(0, Cursor - ListRows);
                break;
            case KeyCode.PageDown:
                Cursor = Math.Min(Math.Max(0, _shown.Count - 1), Cursor + ListRows);
                break;
            case KeyCode.Home:
                Cursor = 0;
                break;
            case KeyCode.End:
                Cursor = Math.Max(0, _shown.Count - 1);
                break;
            case KeyCode.Left or KeyCode.Right when alt:
                Sort = Next(Sort, key.Key == KeyCode.Right ? 1 : -1);
                Reload(current?.Text);
                break;
            case KeyCode.Left or KeyCode.Right:
                Filter = Next(Filter, key.Key == KeyCode.Right ? 1 : -1);
                Reload(current?.Text);
                break;
            case KeyCode.Tab when Modes.Count > 1:
                Mode = (Mode + ((key.Modifiers & KeyModifiers.Shift) != 0 ? Modes.Count - 1 : 1)) % Modes.Count;
                Cursor = int.MaxValue;
                Reload();
                break;
            case KeyCode.Enter when current is not null:
                Retrieved?.Invoke(this, new HistoryRetrievedEventArgs(current.Text, execute: false, append: false));
                break;
            case KeyCode.Escape:
                Cancelled?.Invoke(this, EventArgs.Empty);
                break;
            case KeyCode.Delete when current is not null:
                _store.Remove(Modes[Mode].List, current.Text);
                Reload();
                break;
            case KeyCode.Insert when control && current is not null:
                CopyRequested?.Invoke(this, new HistoryRetrievedEventArgs(current.Text, execute: false, append: false));
                break;
            case KeyCode.Insert when current is not null:
                _store.SetMark(Modes[Mode].List, current.Text, current.Mark is null ? '+' : null);
                Reload(current.Text);
                break;
            case KeyCode.F4:
                Reload(current?.Text);
                break;
            case KeyCode.Character when key.Character is '|' or '+' && current is not null:
                Retrieved?.Invoke(this, new HistoryRetrievedEventArgs(current.Text, execute: false, append: true));
                break;
            case KeyCode.Character when char.IsAsciiLetterOrDigit(key.Character) && control && current is not null:
                Bookmark(char.ToUpperInvariant(key.Character), current);
                break;
            case KeyCode.Character when char.IsAsciiLetterOrDigit(key.Character):
                var marked = _store.Read(Modes[Mode].List).FirstOrDefault(i => i.Mark == char.ToUpperInvariant(key.Character));
                if (marked is not null)
                {
                    Retrieved?.Invoke(this, new HistoryRetrievedEventArgs(marked.Text, execute: alt, append: false));
                }

                break;
        }
    }

    // Ctrl+letter: that letter on the entry (again: taken off); another entry's letter: go to it.
    private void Bookmark(char letter, HistoryItem current)
    {
        var list = Modes[Mode].List;
        if (current.Mark == letter)
        {
            _store.SetMark(list, current.Text, null);
        }
        else if (!_store.SetMark(list, current.Text, letter))
        {
            var holder = _shown.FindIndex(i => i.Mark == letter);
            if (holder >= 0)
            {
                Cursor = holder;
            }

            return;
        }

        Reload(current.Text);
    }

    private static T Next<T>(T value, int step) where T : struct, Enum
    {
        var values = Enum.GetValues<T>();
        var at = Array.IndexOf(values, value);
        return values[(((at + step) % values.Length) + values.Length) % values.Length];
    }
}
