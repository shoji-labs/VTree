using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>What a <see cref="ConfirmBar"/> was answered with.</summary>
public enum ConfirmChoice
{
    /// <summary>This one.</summary>
    Yes,

    /// <summary>Not this one (the rest go on).</summary>
    No,

    /// <summary>This one and every one after it, without asking.</summary>
    All,

    /// <summary>Esc: none from here on.</summary>
    Cancel,
}

/// <summary>
/// ZTW's confirmation in the command menu's place (spec §3.3.8): what is
/// done (<c>RENAMING: a.txt</c>), to what (<c>to: a1.txt</c>), the question
/// and its answers, the default in brackets (<c>All  [No]  Yes  Esc Cancel</c>).
/// Modal while it has the focus. A letter answers (A, N, Y); Enter takes
/// the default; Esc cancels.
/// </summary>
public sealed class ConfirmBar : Element
{
    /// <summary>A confirmation of <paramref name="title"/> (<c>RENAMING:</c>) <paramref name="subject"/> to <paramref name="target"/>.</summary>
    public ConfirmBar(string title, string subject, string label, string target, string question, bool offerAll)
    {
        Title = title ?? throw new ArgumentNullException(nameof(title));
        Subject = subject ?? throw new ArgumentNullException(nameof(subject));
        Label = label ?? throw new ArgumentNullException(nameof(label));
        Target = target ?? throw new ArgumentNullException(nameof(target));
        Question = question ?? throw new ArgumentNullException(nameof(question));
        OfferAll = offerAll;
        IsFocusable = true;
        KeyPressed += OnKey;
    }

    /// <summary>What is being done (<c>RENAMING:</c>).</summary>
    public string Title { get; }

    /// <summary>What it is done to.</summary>
    public string Subject { get; }

    /// <summary>The second line's label (<c>to:</c>).</summary>
    public string Label { get; }

    /// <summary>What it becomes.</summary>
    public string Target { get; }

    /// <summary>The question (<c>Rename this file?</c>).</summary>
    public string Question { get; }

    /// <summary>Whether <see cref="ConfirmChoice.All"/> is offered (several items).</summary>
    public bool OfferAll { get; }

    /// <summary>Enter's answer.</summary>
    public ConfirmChoice Default { get; init; } = ConfirmChoice.No;

    /// <summary>The command's own key, which also answers Yes (Q at Quit's question, spec DN-15).</summary>
    public char? AgainKey { get; init; }

    /// <summary>The Yes answer as shown, keys marked with <c>&amp;</c>: <c>&amp;Yes</c>, or <c>&amp;Yes/&amp;Quit</c> when the command's key also answers.</summary>
    public string YesLabel { get; init; } = "&Yes";

    /// <summary>Words.</summary>
    public Style Text { get => _text ?? Theme.Frame; set => _text = value; }

    private Style? _text;

    /// <summary>Keys, the subject and the target.</summary>
    public Style Value { get => _value ?? Theme.Value; set => _value = value; }

    private Style? _value;

    /// <summary>Answered.</summary>
    public event EventHandler<ConfirmChoice>? Answered;

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        const int subjectRow = 0, targetRow = 1, questionRow = 2;
        canvas.Clear(Text);
        var column = Math.Max(TextCells.Width(Title), TextCells.Width(Label)) + 1;
        canvas.Write(subjectRow, column - 1 - TextCells.Width(Title), Title, Text);
        canvas.Write(subjectRow, column, TextCells.Truncate(Subject, Math.Max(0, canvas.Width - column)), Value);
        if (canvas.Height > targetRow)
        {
            canvas.Write(targetRow, column - 1 - TextCells.Width(Label), Label, Text);
            canvas.Write(targetRow, column, TextCells.Truncate(Target, Math.Max(0, canvas.Width - column)), Value);
        }

        if (canvas.Height > questionRow)
        {
            canvas.Write(questionRow, 0, Question, Text);
            var answers = (OfferAll ? new[] { ConfirmChoice.All } : []).Concat([ConfirmChoice.No, ConfirmChoice.Yes]);
            var markup = string.Join("  ", answers.Select(AnswerMarkup)) + "  {Esc} Cancel";
            var pieces = CommandMenu.Parse(markup);
            var width = pieces.Sum(p => TextCells.Width(p.Text));
            var at = Math.Max(TextCells.Width(Question) + 2, canvas.Width - width);
            foreach (var (piece, isKey) in pieces)
            {
                at = canvas.Write(questionRow, at, piece, isKey ? Value : Text);
            }
        }
    }

    // An answer as command-menu markup, the default in brackets: [&No], &Yes/&Quit.
    private string AnswerMarkup(ConfirmChoice answer)
    {
        var label = answer == ConfirmChoice.Yes ? YesLabel : "&" + answer;
        return answer == Default ? $"[{label}]" : label;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        e.Handled = true; // modal
        ConfirmChoice? choice = e.Key.Key switch
        {
            KeyCode.Enter => Default,
            KeyCode.Escape => ConfirmChoice.Cancel,
            KeyCode.Character => char.ToLowerInvariant(e.Key.Character) switch
            {
                'y' => ConfirmChoice.Yes,
                var c when c == AgainKey => ConfirmChoice.Yes,
                'n' => ConfirmChoice.No,
                'a' when OfferAll => ConfirmChoice.All,
                _ => null,
            },
            _ => null,
        };
        if (choice is { } answer)
        {
            Answered?.Invoke(this, answer);
        }
    }
}
