using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>
/// What Tab completes in a <see cref="PromptBar"/>: the part of the line to
/// replace and the texts that can take its place, in order (the host's,
/// e.g. PowerShell's own completion).
/// </summary>
/// <param name="Start">Where the part to replace starts in the line.</param>
/// <param name="Length">How long it is.</param>
/// <param name="Choices">What can replace it; Tab steps through them, Shift+Tab back.</param>
public sealed record PromptCompletion(int Start, int Length, IReadOnlyList<string> Choices);

/// <summary>
/// ZTW's command prompt in the command menu's place: what the command acts
/// on (<c>COPY item: notes.txt</c>), the line it asks for (<c>to:</c>), and
/// its keys. Modal while it has the focus: every key is the prompt's.
/// </summary>
/// <remarks>
/// <para>Enter raises <see cref="Accepted"/> with the line; Esc raises <see cref="Cancelled"/>.</para>
/// <para>
/// Up and Down recall <see cref="LineEditor.History"/> (the host's: one of
/// PwrZTree's lists, or PowerShell's history; CLAUDE.md rule 5); Tab asks
/// <see cref="Complete"/> and steps through what it offers,
/// Shift+Tab steps back, any other key keeps the choice.
/// </para>
/// </remarks>
public sealed class PromptBar : Element
{
    private PromptCompletion? _completion; // being stepped through
    private int _choice;
    private int _replaced; // the length of the text the current choice put in

    /// <summary>A prompt for <paramref name="title"/> (<c>COPY item:</c>) on <paramref name="subject"/>, reading <paramref name="editor"/>'s line.</summary>
    public PromptBar(string title, string subject, LineEditor editor)
    {
        Title = title ?? throw new ArgumentNullException(nameof(title));
        Subject = subject ?? throw new ArgumentNullException(nameof(subject));
        Editor = editor ?? throw new ArgumentNullException(nameof(editor));
        IsFocusable = true;
        KeyPressed += OnKey;
    }

    /// <summary>What is being done (<c>COPY item:</c>), in the title column.</summary>
    public string Title { get; }

    /// <summary>What it is done to (the item's name, <c>3 tagged items</c>); the host may change it (Prune shows its options there).</summary>
    public string Subject { get; set; }

    /// <summary>
    /// Keys the host gives a meaning (Prune's F2, F5, F6 options), pressed
    /// without modifiers; they are not typed into the line.
    /// </summary>
    public IReadOnlyDictionary<KeyCode, Action>? Toggles { get; set; }

    /// <summary>The line being read.</summary>
    public LineEditor Editor { get; }

    /// <summary>
    /// Completion for Tab, given the line and the cursor; null: none. It
    /// reads the drive (paths), so the host finds it off the UI thread: a
    /// ring turns meanwhile, and what comes after the line changed is dropped.
    /// </summary>
    public Func<string, int, Task<PromptCompletion?>>? Complete { get; set; }

    /// <summary>The completion being found, or null: what the ring follows.</summary>
    public Task? Completing { get; private set; }

    /// <summary>The ring turning while <see cref="Completing"/> runs.</summary>
    public BusyRing Ring => _ring ??= new BusyRing(this);

    private BusyRing? _ring;

    /// <summary>Words.</summary>
    public Style Text { get => _text ?? Theme.Frame; set => _text = value; }

    private Style? _text;

    /// <summary>Keys, the subject and the line.</summary>
    public Style Value { get => _value ?? Theme.Value; set => _value = value; }

    private Style? _value;

    /// <summary>The cursor's cell.</summary>
    public Style Cursor { get => _cursor ?? Theme.Cursor; set => _cursor = value; }

    private Style? _cursor;

    /// <summary>
    /// A note about the line, shown in the keys' place while set: what it
    /// means (a rename mask's PowerShell, <c>= '{0}_{1:D3}{2}' -f …</c>) or
    /// why it cannot be done.
    /// </summary>
    public string? Note { get; set; }

    /// <summary>The note says why the line cannot be done (drawn in <see cref="Error"/>).</summary>
    public bool NoteIsError { get; set; }

    /// <summary>A note that is an error.</summary>
    public Style Error { get => _error ?? Theme.On(Theme.Error, Theme.Frame); set => _error = value; }

    private Style? _error;

    /// <summary>Which keys the key line lists.</summary>
    public IReadOnlyList<string> Keys { get; set; } = ["{◄─┘} OK", "{Esc} Cancel", "{↑↓} History", "{Tab} Complete"];

    /// <summary>
    /// The prompt's own history lists (ZTW's, spec §3.6): with a store, Up and
    /// Down open the history window (<see cref="HistoryWindow"/>) instead of
    /// stepping through <see cref="LineEditor.History"/>; F3 recalls the
    /// newest entry; Ctrl with a letter or digit recalls the entry it marks,
    /// Alt with it recalls and accepts; Alt+Up keeps the line in the list.
    /// </summary>
    public IHistoryStore? HistoryStore { get; set; }

    /// <summary>The lists the window's Tab steps through (File, Dir); the first is the prompt's own unless <see cref="HistoryMode"/> says otherwise.</summary>
    public IReadOnlyList<HistoryMode> HistoryModes { get; set; } = [];

    /// <summary>The list the window opens on.</summary>
    public int HistoryMode { get; set; }

    /// <summary>What goes between the line and an entry appended from the window (<c>|</c> in a rename, <c>,</c> in a filespec), or null.</summary>
    public string? AppendSeparator { get; set; }

    /// <summary>The history window, while it is open.</summary>
    public HistoryWindow? Window { get; private set; }

    /// <summary>
    /// F2 at a path prompt (ZTW's Browse, spec §1.9): the host shows a tree
    /// picker starting from the line, and gives the path chosen, or null
    /// (Esc: the line stays as it was).
    /// </summary>
    public Func<string, Task<string?>>? Browse { get; set; }

    /// <summary>F11 at a path prompt (ZTW's bookmarks, spec §1.3.5): the host shows the list and gives the folder chosen, or null.</summary>
    public Func<string, Task<string?>>? Bookmarks { get; set; }

    /// <summary>Ctrl+Ins in the history window: the host puts the text on the clipboard.</summary>
    public event EventHandler<HistoryRetrievedEventArgs>? CopyRequested;

    /// <summary>The line changed (typed, recalled, completed).</summary>
    public event EventHandler? Edited;

    /// <summary>Enter: the line as typed.</summary>
    public event EventHandler<PromptAcceptedEventArgs>? Accepted;

    /// <summary>Esc.</summary>
    public event EventHandler? Cancelled;

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        const int subjectRow = 0, lineRow = 1, keysRow = 2;
        canvas.Clear(Text);
        var column = Math.Max(CommandMenu.TitleWidth, TextCells.Width(Title) + 1); // the title column, or past a longer title
        canvas.Write(subjectRow, 0, Title, Text);
        canvas.Write(subjectRow, column, TextCells.Truncate(Subject, Math.Max(0, canvas.Width - column)), Value);
        if (canvas.Height > lineRow)
        {
            Editor.Render(canvas, lineRow, Text, Value, Cursor);
        }

        if (canvas.Height > keysRow && BusyRing.IsRunning(Completing))
        {
            Ring.DrawAt(canvas, keysRow, CommandMenu.TitleWidth, Completing, "completing…");
        }
        else if (canvas.Height > keysRow && Note is { Length: > 0 } note)
        {
            var room = Math.Max(0, canvas.Width - CommandMenu.TitleWidth);
            canvas.Write(keysRow, CommandMenu.TitleWidth, TextCells.Truncate(note.ReplaceLineEndings(" "), room), NoteIsError ? Error : Value);
        }
        else if (canvas.Height > keysRow)
        {
            var keys = new CommandMenu { Lines = [new(string.Empty, Keys)], Text = Text, Key = Value };
            keys.Render(canvas.Sub(new Rect(keysRow, CommandMenu.TitleWidth, 1, Math.Max(0, canvas.Width - CommandMenu.TitleWidth))));
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        e.Handled = true; // modal: no key reaches the windows' commands while the prompt reads
        var key = e.Key;
        var before = Editor.Text;
        if (key.Modifiers == KeyModifiers.None && Toggles is { } toggles && toggles.TryGetValue(key.Key, out var toggle))
        {
            toggle();
            return;
        }

        if (key.Key == KeyCode.Tab)
        {
            Step((key.Modifiers & KeyModifiers.Shift) != 0 ? -1 : 1);
            RaiseEdited(before);
            return;
        }

        _completion = null; // any other key keeps what was chosen
        if (HistoryStore is { } store && HistoryModes.Count > 0 && HistoryKey(store, key, before))
        {
            return;
        }

        if ((key.Key == KeyCode.F2 ? Browse : key.Key == KeyCode.F11 ? Bookmarks : null) is { } pick)
        {
            _ = PickAsync(pick, before);
            return;
        }

        switch (key.Key)
        {
            case KeyCode.Enter:
                Accepted?.Invoke(this, new PromptAcceptedEventArgs(Editor.Text));
                break;
            case KeyCode.Escape:
                Cancelled?.Invoke(this, EventArgs.Empty);
                break;
            default:
                Editor.Handle(key);
                RaiseEdited(before);
                break;
        }
    }

    // The keys of ZTW's history at a prompt; true when the key was one of them.
    private bool HistoryKey(IHistoryStore store, KeyInput key, string before)
    {
        var alt = (key.Modifiers & KeyModifiers.Alt) != 0;
        var control = (key.Modifiers & KeyModifiers.Control) != 0;
        var list = HistoryModes[Math.Clamp(HistoryMode, 0, HistoryModes.Count - 1)].List;
        switch (key.Key)
        {
            case KeyCode.Up when alt:
                if (Editor.Text.Length > 0)
                {
                    store.Add(list, Editor.Text); // kept in the list, the line still being edited
                }

                return true;
            case KeyCode.Up or KeyCode.Down:
                OpenWindow(store, atNewest: key.Key == KeyCode.Up);
                return true;
            case KeyCode.F3:
                if (store.Read(list) is { Count: > 0 } entries)
                {
                    Put(entries[0].Text, before); // the newest
                }

                return true;
            case KeyCode.Character when (alt || control) && char.IsAsciiLetterOrDigit(key.Character):
                var mark = char.ToUpperInvariant(key.Character);
                if (store.Read(list).FirstOrDefault(i => i.Mark == mark) is { } marked)
                {
                    Put(marked.Text, before);
                    if (alt)
                    {
                        Accepted?.Invoke(this, new PromptAcceptedEventArgs(Editor.Text));
                    }
                }

                return true;
            default:
                return false;
        }
    }

    // The host's picker (Browse, bookmarks); what it chose replaces the line, and focus comes back here.
    private async Task PickAsync(Func<string, Task<string?>> pick, string before)
    {
        var chosen = await pick(Editor.Text);
        if (chosen is not null)
        {
            Put(chosen, before);
        }

        Screen?.Focus.Focus(this);
    }

    private void Put(string text, string before)
    {
        Editor.Replace(0, Editor.Text.Length, text);
        RaiseEdited(before);
    }

    // The window just above the prompt, as wide as the line, as tall as its entries (at most what is above).
    private void OpenWindow(IHistoryStore store, bool atNewest)
    {
        if (Screen is not { } screen || Window is not null)
        {
            return;
        }

        var window = new HistoryWindow(store, HistoryModes, HistoryMode, atNewest) { Text = Text, Value = Value };
        var at = ScreenBounds;
        var height = Math.Min(HistoryWindow.HeightFor(window.Shown.Count), Math.Max(HistoryWindow.HeightFor(1), at.Row));
        var column = Math.Min(CommandMenu.TitleWidth - 1, Math.Max(0, at.Width - 20));
        window.Bounds = new Rect(Math.Max(0, at.Row - height), at.Column + column, Math.Min(height, Math.Max(1, at.Row)), Math.Max(20, at.Width - column));
        Window = window;
        screen.Add(window);
        screen.Focus.Focus(window);
        window.Retrieved += (s, e) =>
        {
            var before = Editor.Text;
            if (e.Append)
            {
                var separator = Editor.Text.Length > 0 ? AppendSeparator ?? string.Empty : string.Empty;
                Put(Editor.Text + separator + e.Text, before); // the window stays for more
                return;
            }

            CloseWindow();
            Put(e.Text, before);
            if (e.Execute)
            {
                Accepted?.Invoke(this, new PromptAcceptedEventArgs(Editor.Text));
            }
        };
        window.Cancelled += (s, e) => CloseWindow();
        window.CopyRequested += (s, e) => CopyRequested?.Invoke(this, e);
    }

    private void CloseWindow()
    {
        if (Window is not { } window)
        {
            return;
        }

        Window = null;
        window.Parent?.Remove(window);
        Screen?.Focus.Focus(this);
    }

    private void RaiseEdited(string before)
    {
        if (Editor.Text != before)
        {
            Edited?.Invoke(this, EventArgs.Empty);
        }
    }

    // Tab: ask for completions the first time (off the UI thread), then step through them.
    private void Step(int direction)
    {
        if (_completion is not null)
        {
            var count = _completion.Choices.Count;
            _choice = (((_choice + direction) % count) + count) % count;
            Choose();
            return;
        }

        if (Complete is { } complete && !BusyRing.IsRunning(Completing))
        {
            var asking = complete(Editor.Text, Editor.Cursor);
            Completing = asking;
            _ = OfferAsync(asking, Editor.Text, Editor.Cursor, direction);
        }
    }

    // The choices, when they come, if the line is still the one they were asked for.
    private async Task OfferAsync(Task<PromptCompletion?> asking, string text, int cursor, int direction)
    {
        PromptCompletion? offered;
        try
        {
            offered = await asking;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            return; // nothing to offer: the line stays as typed
        }

        if (offered is not { Choices.Count: > 0 } || Editor.Text != text || Editor.Cursor != cursor)
        {
            return;
        }

        var before = Editor.Text;
        _completion = offered;
        _choice = direction > 0 ? 0 : offered.Choices.Count - 1;
        _replaced = offered.Length;
        Choose();
        RaiseEdited(before);
    }

    private void Choose()
    {
        var choice = _completion!.Choices[_choice];
        Editor.Replace(_completion.Start, _replaced, choice);
        _replaced = choice.Length;
    }
}

/// <summary>The line a <see cref="PromptBar"/> accepted.</summary>
public sealed class PromptAcceptedEventArgs(string text) : EventArgs
{
    /// <summary>The line, as typed.</summary>
    public string Text { get; } = text;
}
