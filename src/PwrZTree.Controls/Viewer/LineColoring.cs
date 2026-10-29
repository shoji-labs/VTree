using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>
/// A viewer page's source colours (<see cref="ILineColorizer"/>), a line at a
/// time: each line starts from the state the line before it ended in, so a
/// block comment opened above the page still colours the page. The viewer
/// keeps no line index, so the state at a line's start is known only once
/// the lines above it were coloured in order (from the top of the file, as
/// the user scrolls); a page reached by a jump starts afresh, which is right
/// unless it is inside a comment or string, and is coloured again when the
/// lines above it are.
/// </summary>
internal sealed class LineColoring(ILineColorizer colorizer)
{
    // Longer lines stay plain (a minified file): their colours would cost more than they are worth.
    private const int LongestLine = 4096;

    // Lines kept: past this, the cache starts again.
    private const int KeptLines = 20_000;

    private readonly Dictionary<long, object?> _startStates = []; // a line's offset -> the state it starts in, when known
    private readonly Dictionary<long, Cached> _lines = [];

    /// <summary>The colorizer.</summary>
    public ILineColorizer Colorizer { get; } = colorizer;

    /// <summary>The spans of each row of <paramref name="page"/> (a wrapped line's rows share their line's).</summary>
    public IReadOnlyList<IReadOnlyList<SyntaxSpan>> For(IReadOnlyList<ViewRow> page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (_lines.Count > KeptLines)
        {
            _lines.Clear();
            _startStates.Clear();
        }

        var spans = new List<IReadOnlyList<SyntaxSpan>>(page.Count);
        object? carried = null;
        var chained = false; // carried is a known state (the lines above were coloured in order)
        long? lineOffset = null;
        IReadOnlyList<SyntaxSpan> lineSpans = [];
        foreach (var row in page)
        {
            var offset = row.Position.Offset;
            if (offset == lineOffset)
            {
                spans.Add(lineSpans); // the next row of a wrapped line
                continue;
            }

            lineOffset = offset;
            var known = Start(offset, chained, carried, out var start);
            if (row.Cut || row.Text.Length > LongestLine)
            {
                lineSpans = [];
                chained = false; // what follows a line not coloured is not known
                spans.Add(lineSpans);
                continue;
            }

            if (!_lines.TryGetValue(offset, out var cached) || cached.Text != row.Text || (known && !cached.Known))
            {
                cached = new Cached(row.Text, Colorizer.Colorize(row.Text, start), known);
                _lines[offset] = cached;
            }

            lineSpans = cached.Colors.Spans;
            carried = cached.Colors.EndState;
            chained = cached.Known;
            spans.Add(lineSpans);
        }

        return spans;
    }

    // The state a line starts in, and whether it is known: remembered, carried
    // in order from the line above, or the top of the file; else a fresh guess.
    private bool Start(long offset, bool chained, object? carried, out object? start)
    {
        if (_startStates.TryGetValue(offset, out start))
        {
            return true;
        }

        if (chained || offset == 0)
        {
            start = chained ? carried : null;
            _startStates[offset] = start;
            return true;
        }

        start = null;
        return false;
    }

    private sealed record Cached(string Text, ColorizedLine Colors, bool Known);
}
