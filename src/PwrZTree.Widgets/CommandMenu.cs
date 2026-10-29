using System.Text;
using PwrZTree.Terminal;

namespace PwrZTree.Widgets;

/// <summary>One line of a <see cref="CommandMenu"/>: a title column and its commands.</summary>
/// <param name="Title">The first column (<c>TREE</c>, <c>COMMANDS</c>), or empty.</param>
/// <param name="Commands">
/// Each command's text; its key is marked with <c>&amp;</c> before one
/// character (<c>&amp;Copy</c>, <c>s&amp;Witch</c>) or in braces for a longer
/// key (<c>{F1} Help</c>, <c>{◄─┘} File</c>).
/// </param>
public sealed record CommandLine(string Title, IReadOnlyList<string> Commands)
{
    /// <summary>
    /// Commands shown as written, with no keys marked: a message, whose
    /// text (an item's name, an error) may hold <c>&amp;</c> or braces.
    /// </summary>
    public bool IsLiteral { get; init; }

    /// <summary>The style of a literal line (null: the menu's words).</summary>
    public Style? Style { get; init; }

    /// <summary>A literal line's progress (0 to 100), drawn first as a <see cref="ProgressBar"/>, or null.</summary>
    public int? Progress { get; init; }

    /// <summary>What a literal line says is going on (a read), or null: a <see cref="BusyRing"/> turns before the text while it runs.</summary>
    public Task? Work { get; init; }

    /// <summary>A line that says <paramref name="text"/> as it is, in <paramref name="style"/>.</summary>
    public static CommandLine Message(string text, Style? style = null) => new(string.Empty, [text]) { IsLiteral = true, Style = style };

    /// <summary>
    /// ZTW's command menu for <paramref name="commands"/> (the ones within
    /// reach of the focus, <see cref="Element.ReachableCommands"/>): the letter
    /// commands in the order of their keys (ZTW's: <c>sHortcut</c> between
    /// Global and Invert), Quit last, over two lines, <paramref name="title"/>
    /// then <c>COMMANDS</c>; the key commands on the third, in their order.
    /// </summary>
    public static (CommandLine Letters, CommandLine MoreLetters, CommandLine Keys) MenuOf(string title, IEnumerable<RoutedCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var all = commands.ToList();
        var letters = all.Where(c => c.Placement == CommandPlacement.Letters)
            .OrderBy(c => c.Last).ThenBy(c => char.ToUpperInvariant(c.AccessKey ?? ' ')).Select(c => c.Label).ToList();
        var first = (letters.Count + 1) / 2;
        return (
            new CommandLine(title, letters.Take(first).ToList()),
            new CommandLine("COMMANDS", letters.Skip(first).ToList()),
            new CommandLine(string.Empty, all.Where(c => c.Placement == CommandPlacement.Keys).OrderBy(KeyLineRank).Select(c => c.Label).ToList()));
    }

    // ZTW's key line: Enter first, then the function keys in order, then the
    // rest as they came; a line too long for the screen loses its end.
    private static int KeyLineRank(RoutedCommand command) =>
        command.Label.Contains('◄', StringComparison.Ordinal) ? 0
        : command.Keys is [{ Key: >= KeyCode.F1 and <= KeyCode.F12 } key, ..] ? 1 + (key.Key - KeyCode.F1)
        : 1 + KeyCode.F12 - KeyCode.F1 + 1;
}

/// <summary>
/// ZTW's command menu at the bottom of the screen: a title column, then the
/// commands, two spaces apart, each with its key in the key colour
/// (<c>TREE      Avail  Branch  Compare ...</c>).
/// </summary>
public sealed class CommandMenu : Element
{
    /// <summary>The width of the title column (ZTW: 10).</summary>
    public const int TitleWidth = 10;

    /// <summary>The lines, top to bottom.</summary>
    public IReadOnlyList<CommandLine> Lines { get; set; } = [];

    /// <summary>The ring before a literal line whose <see cref="CommandLine.Work"/> runs.</summary>
    public BusyRing Ring => _ring ??= new BusyRing(this);

    private BusyRing? _ring;

    /// <summary>Words.</summary>
    public Style Text { get => _text ?? Theme.Frame; set => _text = value; }

    private Style? _text;

    /// <summary>Keys.</summary>
    public Style Key { get => _key ?? Theme.Value; set => _key = value; }

    private Style? _key;

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize) => availableSize with { Height = Math.Min(availableSize.Height, Lines.Count) };

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        canvas.Clear(Text);
        for (var row = 0; row < Math.Min(Lines.Count, canvas.Height); row++)
        {
            var line = Lines[row];
            var column = 0;
            if (line.Title.Length > 0)
            {
                canvas.Write(row, 0, line.Title, Text);
                column = Math.Max(TitleWidth, TextCells.Width(line.Title) + 1);
            }

            if (line.IsLiteral && line.Progress is { } progress)
            {
                column = ProgressBar.Draw(canvas, row, column, progress, line.Style ?? Text) + 1; // first, so it never moves
            }
            else if (line.IsLiteral && BusyRing.IsRunning(line.Work))
            {
                Ring.Style = line.Style ?? Text;
                column = Ring.DrawAt(canvas, row, column, line.Work) + 1; // a read still going on
            }

            for (var i = 0; i < line.Commands.Count; i++)
            {
                if (i > 0)
                {
                    column += 2;
                }

                if (line.IsLiteral)
                {
                    column = canvas.Write(row, column, TextCells.Truncate(Printable(line.Commands[i]), Math.Max(0, canvas.Width - column)), line.Style ?? Text);
                    continue;
                }

                foreach (var (text, isKey) in Parse(line.Commands[i]))
                {
                    column = canvas.Write(row, column, text, isKey ? Key : Text);
                }
            }
        }
    }

    // A message is one line: control characters (an error's line breaks) become spaces.
    private static string Printable(string text) => string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c));

    /// <summary>A command's text split into runs, each marked key or not.</summary>
    public static IReadOnlyList<(string Text, bool IsKey)> Parse(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var runs = new List<(string, bool)>();
        var plain = new StringBuilder();
        void Flush()
        {
            if (plain.Length > 0)
            {
                runs.Add((plain.ToString(), false));
                plain.Clear();
            }
        }

        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            if (c == '&' && i + 1 < command.Length)
            {
                Flush();
                runs.Add((command[i + 1].ToString(), true));
                i++;
            }
            else if (c == '{' && command.IndexOf('}', i + 1) is var close and > 0)
            {
                Flush();
                runs.Add((command[(i + 1)..close], true));
                i = close;
            }
            else
            {
                plain.Append(c);
            }
        }

        Flush();
        return runs;
    }
}

/// <summary>
/// ZTW's top line: the current path on the left, the date and time on the
/// right, in the frame colour.
/// </summary>
public sealed class HeaderLine : Element
{
    /// <summary>The left text (the current path, shortened in the middle when long).</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>The right text (the clock).</summary>
    public string Right { get; set; } = string.Empty;

    /// <summary>The style.</summary>
    public Style Style { get => _style ?? Theme.Frame; set => _style = value; }

    private Style? _style;

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        canvas.Clear(Style);
        var right = TextCells.Truncate(Right, canvas.Width);
        var rightWidth = TextCells.Width(right);
        canvas.Write(0, canvas.Width - rightWidth, right, Style);
        var room = canvas.Width - rightWidth - 2;
        if (room > 1)
        {
            canvas.Write(0, 1, PathText.Compact(Path, room - 1), Style);
        }
    }
}
