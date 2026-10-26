using PwrZTree.Terminal;

namespace PwrZTree.Widgets;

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

    /// <summary>What it is done to (the item's name, <c>3 tagged items</c>).</summary>
    public string Subject { get; }

    /// <summary>The line being read.</summary>
    public LineEditor Editor { get; }

    /// <summary>Completion for Tab, given the line and the cursor; null: none.</summary>
    public Func<string, int, PromptCompletion?>? Complete { get; set; }

    /// <summary>Words.</summary>
    public Style Text { get; set; } = Style.Colors(Color.BrightBlue, Color.Black);

    /// <summary>Keys, the subject and the line.</summary>
    public Style Value { get; set; } = Style.Colors(Color.BrightYellow, Color.Black);

    /// <summary>The cursor's cell.</summary>
    public Style Cursor { get; set; } = Style.Colors(Color.Black, Color.BrightYellow);

    /// <summary>
    /// A note about the line, shown in the keys' place while set: what it
    /// means (a rename mask's PowerShell, <c>= '{0}_{1:D3}{2}' -f …</c>) or
    /// why it cannot be done.
    /// </summary>
    public string? Note { get; set; }

    /// <summary>The note says why the line cannot be done (drawn in <see cref="Error"/>).</summary>
    public bool NoteIsError { get; set; }

    /// <summary>A note that is an error.</summary>
    public Style Error { get; set; } = Style.Colors(Color.BrightRed, Color.Black);

    /// <summary>Which keys the key line lists.</summary>
    public IReadOnlyList<string> Keys { get; set; } = ["{◄─┘} OK", "{Esc} Cancel", "{↑↓} History", "{Tab} Complete"];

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

        if (canvas.Height > keysRow && Note is { Length: > 0 } note)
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
        if (key.Key == KeyCode.Tab)
        {
            Step((key.Modifiers & KeyModifiers.Shift) != 0 ? -1 : 1);
            RaiseEdited(before);
            return;
        }

        _completion = null; // any other key keeps what was chosen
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

    private void RaiseEdited(string before)
    {
        if (Editor.Text != before)
        {
            Edited?.Invoke(this, EventArgs.Empty);
        }
    }

    // Tab: ask for completions the first time, then step through them.
    private void Step(int direction)
    {
        if (_completion is null)
        {
            if (Complete?.Invoke(Editor.Text, Editor.Cursor) is not { Choices.Count: > 0 } offered)
            {
                return;
            }

            _completion = offered;
            _choice = direction > 0 ? 0 : offered.Choices.Count - 1;
            _replaced = offered.Length;
        }
        else
        {
            var count = _completion.Choices.Count;
            _choice = (((_choice + direction) % count) + count) % count;
        }

        var choice = _completion.Choices[_choice];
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
