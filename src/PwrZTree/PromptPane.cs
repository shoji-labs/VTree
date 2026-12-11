using ShojiTty.Hosting;
using ShojiTty.Terminal;

namespace PwrZTree;

/// <summary>
/// The console PSReadLine draws on while a prompt reads in a pane: the
/// pane, not the terminal (docs/notes/consoles.md, "PSReadLine draws in the
/// pane"). Rows and columns are the pane's, 0-based.
/// </summary>
internal interface IPromptPane
{
    /// <summary>Where the next text goes.</summary>
    (int Row, int Column) Cursor { get; }

    /// <summary>The pane's rows and columns: the console's buffer and window, to PSReadLine.</summary>
    (int Rows, int Columns) Size { get; }

    /// <summary>Text with its colours, drawn before this returns.</summary>
    void Write(string text);

    /// <summary>The cursor to a row and column.</summary>
    void MoveTo(int row, int column);

    /// <summary>Blanks from the cursor to the end of its row.</summary>
    void EraseToEndOfLine();

    /// <summary>Shows or hides the cursor.</summary>
    void ShowCursor(bool visible);
}

/// <summary>
/// A console's pane as PSReadLine's console. Everything goes through the
/// pane as a program's output does, so it is placed, wrapped and scrolled
/// at the pane's edges wherever the pane is on the screen, and kept in the
/// pane's history for replays. Called on the console's thread, which waits
/// for the UI thread to draw (never the other way round).
/// </summary>
internal sealed class PromptPane(PaneSession pane) : IPromptPane
{
    public (int Row, int Column) Cursor => pane.Cursor;

    public (int Rows, int Columns) Size => (pane.Rows, pane.Columns);

    // A console starts a new line at its left edge; a terminal's line feed only moves down.
    public void Write(string text) =>
        pane.WriteAndWait(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal));

    public void MoveTo(int row, int column) => pane.WriteAndWait(PaneSequences.MoveTo(row, column));

    public void EraseToEndOfLine() => pane.WriteAndWait(PaneSequences.EraseToEndOfLine);

    public void ShowCursor(bool visible) => pane.WriteAndWait(PaneSequences.CursorVisible(visible));
}
