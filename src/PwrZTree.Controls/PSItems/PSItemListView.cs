using System.Globalization;
using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>The item list's own commands (<see cref="RoutedCommand"/>), bound on its view by <see cref="PSItemListController"/>.</summary>
public static class PSItemListCommands
{
    /// <summary>T: tag the current item, then the next one.</summary>
    public static RoutedCommand Tag { get; } = new("&Tag", "Tag the item, then the next");

    /// <summary>U: untag the current item, then the next one.</summary>
    public static RoutedCommand Untag { get; } = new("&Untag", "Untag the item, then the next");

    /// <summary>I: flip the current item's tag, then the next one.</summary>
    public static RoutedCommand Invert { get; } = new("&Invert", "Flip the item's tag, then the next");

    /// <summary>Space: as I (user: Space tags or untags, as in most file managers).</summary>
    public static RoutedCommand Flip { get; } = new("Flip", "Flip the item's tag (as I)", new KeyInput(KeyCode.Character, ' '));

    /// <summary>Ctrl+T: tag every item listed.</summary>
    public static RoutedCommand TagAll { get; } = new("Tag all", "Tag every item listed", new KeyInput(KeyCode.Character, 't', KeyModifiers.Control));

    /// <summary>Ctrl+U: untag every item listed.</summary>
    public static RoutedCommand UntagAll { get; } = new("Untag all", "Untag every item listed", new KeyInput(KeyCode.Character, 'u', KeyModifiers.Control));

    /// <summary>Alt+I (and Ctrl+I where the terminal tells it from Tab): flip every item listed.</summary>
    public static RoutedCommand InvertAll { get; } = new(
        "Invert all", "Flip the tags of every item listed",
        new KeyInput(KeyCode.Character, 'i', KeyModifiers.Alt), new KeyInput(KeyCode.Character, 'i', KeyModifiers.Control));

    /// <summary>Alt+F: the next display format.</summary>
    public static RoutedCommand Format { get; } = new("{Alt+F} Format", "Display format", new KeyInput(KeyCode.Character, 'f', KeyModifiers.Alt));
}

/// <summary>ZTW's display formats of its list (Alt-F cycles them), in its order, then PwrZTree's thumbnails.</summary>
public enum PSItemListFormat
{
    /// <summary>Multi-column: name and extension.</summary>
    Name,

    /// <summary>Multi-column: name, extension, size and attributes.</summary>
    NameSize,

    /// <summary>One column: name, extension, size, attributes, date and time.</summary>
    Details,

    /// <summary>One column: the name with its extension attached.</summary>
    LongName,

    /// <summary>
    /// A grid of tiles, row by row: each item's picture over its name (user,
    /// 2026-12-06: "quickly view all pictures as thumbnails so I can quickly
    /// tag pictures"). In the cycle only when the view has <see cref="PSItemListView.Thumbnails"/>.
    /// </summary>
    Thumbnails,
}

/// <summary>The item list's colours, by role (ZTW's normal item list in the dark scheme).</summary>
public sealed record PSItemListColors
{
    /// <summary>Names and fields.</summary>
    public Style Normal { get; init; } = Style.Colors(Color.BrightYellow, Color.Black);

    /// <summary>The highlight bar.</summary>
    public Style Highlight { get; init; } = Style.Colors(Color.Black, Color.BrightCyan);

    /// <summary>"No items", "Reading…".</summary>
    public Style Message { get; init; } = Style.Colors(Color.BrightBlue, Color.Black);

    /// <summary>A failed read.</summary>
    public Style Error { get; init; } = Style.Colors(Color.BrightRed, Color.Black);

    /// <summary>The tag mark in the gutter (ZTW: bright magenta; on the cursor's row it takes the bar's colours).</summary>
    public Style Tag { get; init; } = Style.Colors(Color.BrightMagenta, Color.Black);

    /// <summary>The dark scheme.</summary>
    public static PSItemListColors Default { get; } = new();

    /// <summary>A theme's item list.</summary>
    public static PSItemListColors From(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return new()
        {
            Normal = theme.Item,
            Highlight = theme.Bar,
            Message = Theme.On(theme.Frame, theme.Item),
            Error = Theme.On(theme.Error, theme.Item),
            Tag = Theme.On(theme.Tag, theme.Item),
        };
    }
}

/// <summary>
/// The item list's View (MVC): draws a <see cref="PSItemListModel"/> in one of
/// ZTW's formats, and owns the cursor and scroll position. Multi-column
/// formats fill column by column (ZTW): the first column holds the first
/// rows of items, the next one the following rows. Only what is on screen is
/// drawn.
/// </summary>
/// <remarks>
/// Column 0 is the gutter, where a tagged item has its <see cref="TagMark"/>
/// (tags are the model's <see cref="PSItemListModel.Tags"/>); names start at
/// column 1. The cursor bar covers the gutter too (ZTW). Every name is a
/// terminal hyperlink when <see cref="Links"/> gives one.
/// </remarks>
public sealed class PSItemListView : Element
{
    /// <summary>Spaces between columns (ZTW: 3).</summary>
    public const int ColumnGap = 3;

    /// <summary>The size column's width (ZTW: 13, room for <c>1,234,567,890</c>).</summary>
    public const int SizeWidth = 13;

    /// <summary>The mark of a tagged item, in the gutter (ZTW's diamond).</summary>
    public const char TagMark = '♦';

    /// <summary>A view of <paramref name="model"/>.</summary>
    public PSItemListView(PSItemListModel model)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        IsFocusable = true;
        model.Changed += (_, _) =>
        {
            Clamp();
            if (_toEnd)
            {
                ToLast(); // End while the rest was read: the cursor stays on the last item
                _toEnd = !Model.IsComplete;
            }
        };
    }

    private bool _toEnd; // End was pressed before every item was read

    /// <summary>The last item (End): every item is read first, the cursor following the end as they come.</summary>
    public void ToEnd()
    {
        MoveTo(int.MaxValue);
        if (!Model.IsComplete)
        {
            _toEnd = true;
            _ = Model.CompleteAsync();
        }
    }

    private void ToLast()
    {
        var before = Cursor;
        Cursor = Math.Max(0, Model.Entries.Count - 1);
        EnsureVisible();
        if (Cursor != before)
        {
            CursorMoved?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The model drawn.</summary>
    public PSItemListModel Model { get; }

    /// <summary>The display format.</summary>
    public PSItemListFormat Format { get; set; }

    /// <summary>The ring before "Reading…" (it follows the model's <see cref="PSItemListModel.Read"/>).</summary>
    public BusyRing Ring => _ring ??= new BusyRing(this);

    private BusyRing? _ring;

    /// <summary>The highlighted item's index.</summary>
    public int Cursor { get; private set; }

    /// <summary>The first item on screen.</summary>
    public int Top { get; private set; }

    /// <summary>Whether the cursor bar is drawn (the window has the focus, or shows the current item).</summary>
    public bool ShowCursor { get; set; } = true;

    /// <summary>Colours by role.</summary>
    public PSItemListColors Colors { get => _colors ?? PSItemListColors.From(Theme); set => _colors = value; }

    private PSItemListColors? _colors;

    /// <summary>Where an item's name leads (a FileSystem item's <c>file://</c> link), or null.</summary>
    public Func<PSItemEntry, Hyperlink?>? Links { get; set; }

    /// <summary>
    /// Who makes the items' pictures for <see cref="PSItemListFormat.Thumbnails"/>;
    /// null: the format is not in Alt-F's cycle.
    /// </summary>
    public IPSItemThumbnails? Thumbnails { get; set; }

    /// <summary>The terminal draws Sixel images; otherwise the thumbnails are half blocks.</summary>
    public bool Sixel { get; set; }

    /// <summary>A cell's size in pixels on this terminal (as <see cref="ImageView.CellPixels"/>).</summary>
    public (int Width, int Height) CellPixels { get; set; } = (10, 20);

    /// <summary>
    /// A tile's width in cells: the gutter, then 16 cells of picture, 160
    /// pixels in a 10 pixel cell, the size thumbnails were measured at
    /// (docs/notes/viewer.md, "Thumbnails").
    /// </summary>
    public const int TileWidth = 1 + 16;

    /// <summary>A tile's rows of picture: 8, as tall in pixels as it is wide where a cell is twice as tall as wide. The name is the row under them.</summary>
    public const int TilePictureRows = 8;

    /// <summary>Spaces between tiles.</summary>
    public const int TileGap = 1;

    /// <summary>The highlighted item, or null when there is none.</summary>
    public PSItemEntry? Current => Cursor < Model.Entries.Count ? Model.Entries[Cursor] : null;

    /// <summary>Rows of items on screen.</summary>
    public int Rows => IsGrid ? Math.Max(1, Bounds.Height / TileHeight) : Math.Max(1, Bounds.Height);

    /// <summary>Columns of items on screen (1 for the single-column formats).</summary>
    public int Columns
    {
        get
        {
            if (IsGrid)
            {
                return Math.Max(1, (Bounds.Width + TileGap) / (TileWidth + TileGap));
            }

            return IsMultiColumn ? Math.Max(1, (Bounds.Width + ColumnGap) / (EntryWidth + ColumnGap)) : 1;
        }
    }

    /// <summary>Items on one screen.</summary>
    public int PageSize => Rows * Columns;

    /// <summary>Raised after the cursor moved to another item.</summary>
    public event EventHandler? CursorMoved;

    // Thumbnails: items run row by row (the other multi-column formats column by column).
    private bool IsGrid => Format == PSItemListFormat.Thumbnails;

    // A window lower than a tile keeps the name's row and gives the picture what is left.
    private int PictureRows => Math.Clamp(Bounds.Height - 1, 0, TilePictureRows);

    private int TileHeight => PictureRows + 1;

    private int FormatCount => (int)PSItemListFormat.Thumbnails + (Thumbnails is null ? 0 : 1);

    // Values (Env:, registry values) are long: their size format is one column.
    private bool IsMultiColumn => Format == PSItemListFormat.Name || (Format == PSItemListFormat.NameSize && !ValuesOnly);

    private bool ValuesOnly => Model.Entries.Count > 0 && Model.Entries.All(e => e.Length is null && e.Value is not null);

    private int ExtensionWidth => Math.Max(4, Model.Entries.Count == 0 ? 0 : Math.Min(10, Model.Entries.Max(e => e.Extension.Length)));

    private int AttributesWidth => Model.Entries.Count == 0 ? 0 : Model.Entries.Max(e => e.Attributes?.Length ?? 0);

    // The gutter, then the fields of the format.
    private int EntryWidth => Format switch
    {
        PSItemListFormat.Name => 1 + 18 + ExtensionWidth,
        PSItemListFormat.NameSize when !ValuesOnly => 1 + 23 + ExtensionWidth + 1 + SizeColumn + 1 + AttributesWidth,
        _ => Bounds.Width,
    };

    /// <summary>The next format (Alt-F).</summary>
    public void CycleFormat()
    {
        Format = (PSItemListFormat)(((int)Format + 1) % FormatCount);
        Top = 0;
        EnsureVisible();
    }

    /// <summary>The item index drawn at a cell (view coordinates), or -1.</summary>
    public int IndexAt(int row, int column)
    {
        if (IsGrid)
        {
            var (tileRow, tileColumn) = (row / TileHeight, column / (TileWidth + TileGap));
            if (row < 0 || column < 0 || tileRow >= Rows || tileColumn >= Columns)
            {
                return -1;
            }

            var tile = Top + (tileRow * Columns) + tileColumn;
            return tile < Model.Entries.Count ? tile : -1;
        }

        var col = column / (EntryWidth + (IsMultiColumn ? ColumnGap : 0));
        if (row < 0 || row >= Rows || col >= Columns)
        {
            return -1;
        }

        var index = Top + (col * Rows) + row;
        return index < Model.Entries.Count ? index : -1;
    }

    /// <summary>Moves the cursor to an item (clamped) and scrolls it into view.</summary>
    public void MoveTo(int index)
    {
        _toEnd = false;
        var before = Cursor;
        Cursor = Math.Clamp(index, 0, Math.Max(0, Model.Entries.Count - 1));
        EnsureVisible();
        if (Cursor != before)
        {
            CursorMoved?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Moves by items; returns whether it moved.</summary>
    public bool MoveBy(int items)
    {
        var before = Cursor;
        MoveTo(Cursor + items);
        return Cursor != before;
    }

    /// <summary>
    /// Moves one row up or down: the next item, or in <see cref="PSItemListFormat.Thumbnails"/>
    /// the tile above or below (from the row before the last, the last item
    /// when there is none below); false when there is no row that way.
    /// </summary>
    public bool MoveRow(int direction)
    {
        if (!IsGrid)
        {
            return MoveBy(direction);
        }

        var last = Model.Entries.Count - 1;
        var target = Cursor + (direction * Columns);
        if (target < 0 || (target > last && Cursor / Columns == last / Columns))
        {
            return false; // already in the first or last row
        }

        return MoveBy(direction * Columns);
    }

    /// <summary>Moves one column left or right (multi-column formats; a tile in thumbnails); false when there is none.</summary>
    public bool MoveColumn(int direction)
    {
        if (IsGrid)
        {
            return MoveBy(direction);
        }

        if (!IsMultiColumn)
        {
            return false;
        }

        var target = Cursor + (direction * Rows);
        if (target < 0 || (target >= Model.Entries.Count && Cursor / Rows == (Model.Entries.Count - 1) / Rows))
        {
            return false; // already in the first or last column
        }

        MoveTo(target);
        return true;
    }

    /// <summary>A screen down (ZTW PgDn: first to the last item on screen).</summary>
    public void PageDown()
    {
        var last = Math.Min(Top + PageSize - 1, Model.Entries.Count - 1);
        MoveTo(Cursor < last ? last : Cursor + PageSize);
    }

    /// <summary>A screen up (ZTW PgUp: first to the first item on screen).</summary>
    public void PageUp() => MoveTo(Cursor > Top ? Top : Cursor - PageSize);

    /// <summary>Scrolls without moving the cursor (the wheel): by rows, or by columns in multi-column formats.</summary>
    public void ScrollBy(int steps)
    {
        var step = IsMultiColumn ? Rows : 1;
        Top = ClampTop(Top + (steps * (IsGrid ? Columns : step)));
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        if (IsGrid && Top % Columns != 0)
        {
            Top = ClampTop(Top); // the width changed: a row starts at a multiple of the columns again
            EnsureVisible();
        }

        Model.SetViewport(Top, PageSize); // the next viewport is read as this one nears the end of what is read
        canvas.Clear(Colors.Normal);
        if (Model.Entries.Count == 0)
        {
            var (text, style) = Model.State switch
            {
                PSItemListState.Loading when Model.Reading.Of > 1 => ($"Reading {Model.Reading.Done:N0} of {Model.Reading.Of:N0} containers…", Colors.Message),
                PSItemListState.Loading => ("Reading…", Colors.Message),
                PSItemListState.Loaded when Model.TotalCount > 0 => ($"No items match {Model.Spec.Text}{(Model.TagsOnly ? " and are tagged" : "")}", Colors.Message),
                PSItemListState.Failed => (Model.Error?.Message ?? "Failed", Colors.Error),
                PSItemListState.None => ("Not logged", Colors.Message),
                _ => ("No items", Colors.Message),
            };
            if (BusyRing.IsRunning(Model.Read))
            {
                Ring.Style = style;
                Ring.DrawAt(canvas, 0, 1, Model.Read, text); // a big container takes a while: the ring turns meanwhile
            }
            else
            {
                canvas.Write(0, 1, TextCells.Truncate(text.ReplaceLineEndings(" "), canvas.Width - 1), style);
            }

            return;
        }

        if (IsGrid)
        {
            DrawTiles(canvas);
            return;
        }

        _sizeColumn = (Model.Entries.Max(e => e.Length) ?? 0).ToString("N0", CultureInfo.CurrentCulture).Length;
        var width = EntryWidth;
        for (var col = 0; col < Columns; col++)
        {
            var left = col * (width + ColumnGap);
            for (var row = 0; row < Rows; row++)
            {
                var index = Top + (col * Rows) + row;
                if (index >= Model.Entries.Count)
                {
                    return;
                }

                DrawEntry(canvas, row, left, Math.Min(width, canvas.Width - left), Model.Entries[index], ShowCursor && index == Cursor);
            }
        }
    }

    // Thumbnails: the tiles on screen, row by row. Only their pictures are
    // asked for, at the size drawn (docs/notes/viewer.md, "Thumbnails").
    private void DrawTiles(Canvas canvas)
    {
        var count = Math.Min(PageSize, Model.Entries.Count - Top);
        List<PSItemEntry> visible = [.. Enumerable.Range(Top, Math.Max(0, count)).Select(i => Model.Entries[i])];
        var pictureRows = PictureRows;
        var pictures = Thumbnails is { } thumbnails && pictureRows > 0 ? thumbnails.Show(visible, PictureSize(pictureRows)) : null;
        for (var i = 0; i < visible.Count; i++)
        {
            var left = i % Columns * (TileWidth + TileGap);
            var width = Math.Min(TileWidth, canvas.Width - left);
            if (width > 1)
            {
                var tile = canvas.Sub(new Rect(i / Columns * TileHeight, left, TileHeight, width));
                DrawTile(tile, visible[i], pictures?[i] ?? default, ShowCursor && Top + i == Cursor);
            }
        }
    }

    // A tile's picture in pixels: the cells' with Sixel, else two pixels a cell (half blocks).
    private PSItemThumbnailSize PictureSize(int pictureRows)
    {
        var columns = TileWidth - 1;
        var background = Colors.Normal.Background ?? Color.Black;
        return Sixel
            ? new(columns * CellPixels.Width, pictureRows * CellPixels.Height, background)
            : new(columns, pictureRows * 2, background);
    }

    // A tile: the gutter down its left (the cursor's bar, the tag mark on
    // every row, so tagged pictures stand out), the picture, the name under
    // it. A picture cannot be tinted, so the cursor is the gutter and the name.
    private void DrawTile(Canvas tile, PSItemEntry entry, PSItemThumbnail thumbnail, bool isCursor)
    {
        var tagged = Model.IsTagged(entry);
        var nameRow = tile.Height - 1;
        if (isCursor)
        {
            tile.Fill(new Rect(0, 0, tile.Height, 1), ' ', Colors.Highlight);
            tile.Fill(new Rect(nameRow, 0, 1, tile.Width), ' ', Colors.Highlight);
        }

        for (var row = 0; tagged && row < tile.Height; row++)
        {
            tile.Write(row, 0, TagMark.ToString(), isCursor ? Colors.Highlight : Colors.Tag);
        }

        tile.Write(nameRow, 1, TextCells.Truncate(entry.Name, tile.Width - 1), NameStyle(isCursor, tagged), Links?.Invoke(entry));
        if (nameRow == 0 || tile.Width < TileWidth)
        {
            return; // no room for a picture: the name alone
        }

        var picture = tile.Sub(new Rect(0, 1, nameRow, tile.Width - 1));
        if (thumbnail.Image is { } image)
        {
            ImageView.Draw(picture, image, Sixel, CellPixels, Colors.Normal);
            return;
        }

        var (text, style) = thumbnail.State switch
        {
            PSItemThumbnailState.Reading => ("reading…", Colors.Message),
            PSItemThumbnailState.Failed => ("no picture", Colors.Error),
            _ => (entry.Extension, Colors.Message), // not a picture: its kind
        };
        text = TextCells.Truncate(text, picture.Width);
        picture.Write(picture.Height / 2, Math.Max(0, (picture.Width - TextCells.Width(text)) / 2), text, style);
    }

    // A tile's name: the bar under the cursor, else the tag's colour when tagged.
    private Style NameStyle(bool isCursor, bool tagged)
    {
        if (isCursor)
        {
            return Colors.Highlight;
        }

        return tagged ? Colors.Tag : Colors.Normal;
    }

    private void DrawEntry(Canvas canvas, int row, int left, int width, PSItemEntry entry, bool isCursor)
    {
        var style = isCursor ? Colors.Highlight : Colors.Normal;
        var link = Links?.Invoke(entry);
        if (isCursor)
        {
            canvas.Fill(new Rect(row, left, 1, Math.Max(0, width)), ' ', style);
        }

        if (Model.IsTagged(entry))
        {
            canvas.Write(row, left, TagMark.ToString(), isCursor ? style : Colors.Tag);
        }

        var x = left + 1;
        var room = width - 1;
        if (Format == PSItemListFormat.LongName)
        {
            canvas.Write(row, x, TextCells.Truncate(entry.Name, room), style, link);
            return;
        }

        var extension = ExtensionWidth;
        var tail = Format switch
        {
            PSItemListFormat.Name => 0,
            PSItemListFormat.NameSize => 1 + SizeColumn + 1 + AttributesWidth,
            _ => 1 + SizeColumn + 1 + AttributesWidth + 1 + 10 + 1 + 11,
        };
        // Details, as ZTW lays it out: the name on the left, the extension, size,
        // attributes, date and time a block against the right edge, the name
        // column taking what is left (not the longest name's width, which moved
        // every field right as longer names were read).
        var gap = Format == PSItemListFormat.Details ? ExtensionGap : 0;
        var nameWidth = Format switch
        {
            PSItemListFormat.Name => 18,
            PSItemListFormat.NameSize => 23,
            _ => Math.Max(MinimumNameWidth, room - extension - tail - gap) + gap,
        };
        canvas.Write(row, x, TextCells.Truncate(entry.Stem, Math.Min(nameWidth - gap, room)), style, link);
        if (entry.Extension.Length > 0 && room > nameWidth)
        {
            canvas.Write(row, x + nameWidth, TextCells.Truncate(entry.Extension, Math.Min(extension, room - nameWidth)), style, link);
        }

        if (tail == 0)
        {
            return;
        }

        var at = x + nameWidth + extension;
        var end = left + width;
        if (entry.Length is null && entry.Value is { } value)
        {
            // Providers without sizes (Env:, Variable:, registry values): the value instead.
            Write(canvas, row, at + 1, end, TextCells.Truncate(value.ReplaceLineEndings(" "), Math.Max(0, end - at - 1)), style);
            return;
        }

        var size = entry.Length?.ToString("N0", CultureInfo.CurrentCulture) ?? string.Empty;
        Write(canvas, row, at + 1 + SizeColumn - TextCells.Width(size), end, size, style);
        at += 1 + SizeColumn;
        Write(canvas, row, at + 1, end, entry.Attributes ?? string.Empty, style);
        at += 1 + AttributesWidth;
        if (Format == PSItemListFormat.Details && entry.Modified is { } when)
        {
            Write(canvas, row, at + 1, end, when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), style);
            var time = when.ToString("h:mm:ss tt", CultureInfo.InvariantCulture).ToLowerInvariant();
            Write(canvas, row, at + 1 + 10 + 1 + 11 - time.Length, end, time, style);
        }
    }

    // The size column: ZTW's 13 cells, or wider for a size that needs more
    // (40,216,813,568 ran into the extension); measured once a frame.
    private int SizeColumn => Math.Max(SizeWidth, _sizeColumn);

    private int _sizeColumn;

    // Details: at least one cell between the name column and the extension
    // column (ZTW's extension column of its own).
    private const int ExtensionGap = 1;

    // Details' name column never shrinks below this, however narrow the window.
    private const int MinimumNameWidth = 8;

    // Writes only what fits before `end`.
    private static void Write(Canvas canvas, int row, int column, int end, string text, Style style)
    {
        if (column < end)
        {
            canvas.Write(row, column, TextCells.Truncate(text, end - column, string.Empty), style);
        }
    }

    private void EnsureVisible()
    {
        if (IsGrid)
        {
            // Scroll by whole rows of tiles.
            var row = Cursor / Columns;
            var first = Top / Columns;
            if (row < first)
            {
                first = row;
            }
            else if (row >= first + Rows)
            {
                first = row - Rows + 1;
            }

            Top = first * Columns;
            return;
        }

        if (IsMultiColumn)
        {
            // Scroll by whole columns.
            var column = Cursor / Rows;
            var first = Top / Rows;
            if (column < first)
            {
                first = column;
            }
            else if (column >= first + Columns)
            {
                first = column - Columns + 1;
            }

            Top = first * Rows;
            return;
        }

        if (Cursor < Top)
        {
            Top = Cursor;
        }
        else if (Cursor >= Top + Rows)
        {
            Top = Cursor - Rows + 1;
        }
    }

    private int ClampTop(int top)
    {
        var count = Model.Entries.Count;
        if (IsGrid)
        {
            var lastRow = Math.Max(0, (count - 1) / Columns);
            return Math.Clamp(top / Columns, 0, Math.Max(0, lastRow - Rows + 1)) * Columns;
        }

        if (IsMultiColumn)
        {
            var lastColumn = Math.Max(0, (count - 1) / Rows);
            return Math.Clamp(top / Rows, 0, Math.Max(0, lastColumn - Columns + 1)) * Rows;
        }

        return Math.Clamp(top, 0, Math.Max(0, count - Rows));
    }

    // After the list changed: keep the cursor and the scroll position inside it.
    private void Clamp()
    {
        Cursor = Math.Clamp(Cursor, 0, Math.Max(0, Model.Entries.Count - 1));
        Top = ClampTop(Top);
        EnsureVisible();
    }
}

/// <summary>
/// The item list's Controller (MVC): arrows and gamepads arrive as
/// <c>Navigate</c> (Up/Down by item, Left/Right by column), ZTW's keys
/// through <see cref="Keymap"/>, clicks select, a double-click or Enter
/// raises <see cref="Activated"/>.
/// </summary>
/// <remarks>
/// Tagging, as ZTW: <c>T</c> / <c>U</c> tag or untag the current item and
/// move down, <c>I</c> flips its tag (ZTW asks "tags or filespec?" first;
/// there is no filespec to invert yet), Ctrl-T / Ctrl-U tag or untag every
/// listed item, Ctrl-I flips them all. Terminals send Ctrl-I as Tab unless
/// they encode modified keys, so Ctrl-I usually arrives as Tab: Alt+I flips
/// them all too, everywhere.
/// </remarks>
public sealed class PSItemListController
{
    /// <summary>Attaches to <paramref name="view"/>'s routed events.</summary>
    public PSItemListController(PSItemListView view)
    {
        View = view ?? throw new ArgumentNullException(nameof(view));
        BindCommands(view);
        view.KeyPressed += OnKey;
        view.Navigate += OnNavigate;
        view.Wheel += (_, e) => { View.ScrollBy(-e.Delta); e.Handled = true; };
        view.Click += OnClick;
    }

    /// <summary>The view controlled.</summary>
    public PSItemListView View { get; }

    /// <summary>Key → action; data, so any key can be rebound.</summary>
    public Dictionary<KeyInput, Action<PSItemListView>> Keymap { get; } = new()
    {
        [new KeyInput(KeyCode.Home)] = v => v.MoveTo(0),
        [new KeyInput(KeyCode.End)] = v => v.ToEnd(),
        [new KeyInput(KeyCode.PageUp)] = v => v.PageUp(),
        [new KeyInput(KeyCode.PageDown)] = v => v.PageDown(),
    };

    // The list's commands (RoutedCommand): bound on the view, so the command
    // menu and F1 show them; the keys come from their labels.
    private static void BindCommands(PSItemListView view)
    {
        var commands = view.CommandBindings;
        commands.Add(new CommandBinding(PSItemListCommands.Tag, () => TagCurrent(view, tagged: true)));
        commands.Add(new CommandBinding(PSItemListCommands.Untag, () => TagCurrent(view, tagged: false)));
        commands.Add(new CommandBinding(PSItemListCommands.Invert, () => InvertCurrent(view)));
        commands.Add(new CommandBinding(PSItemListCommands.Flip, () => InvertCurrent(view)));
        // The whole list: every item is read first (a container is read a viewport at a time).
        commands.Add(new CommandBinding(PSItemListCommands.TagAll, () => _ = view.Model.SetAllTaggedAsync(tagged: true)));
        commands.Add(new CommandBinding(PSItemListCommands.UntagAll, () => _ = view.Model.SetAllTaggedAsync(tagged: false)));
        commands.Add(new CommandBinding(PSItemListCommands.InvertAll, () => _ = view.Model.InvertAllAsync()));
        commands.Add(new CommandBinding(PSItemListCommands.Format, view.CycleFormat));
    }

    // T / U: the current item, then the next one, so the key can be held down the list.
    private static void TagCurrent(PSItemListView view, bool tagged)
    {
        if (view.Current is { } entry && view.Model.Tags is not null)
        {
            view.Model.SetTagged([entry], tagged);
            view.MoveBy(1);
        }
    }

    // I and Space: flip the current item's tag, then the next one.
    private static void InvertCurrent(PSItemListView view)
    {
        if (view.Current is { } entry && view.Model.Tags is not null)
        {
            view.Model.InvertTags([entry]);
            view.MoveBy(1);
        }
    }

    /// <summary>Enter or a double-click on an item (ZTW: back to the tree).</summary>
    public event EventHandler? Activated;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (Keymap.TryGetValue(e.Key, out var action))
        {
            action(View);
            e.Handled = true;
        }
        else if (SpellSearch.CharacterOf(e.Key) is { } first)
        {
            var entries = View.Model.Entries;
            if (SpellSearch.Next(entries, NameOf, View.Cursor, first) is >= 0 and var index)
            {
                View.MoveTo(index);
            }

            e.Handled = true;
        }
    }

    private static string NameOf(PSItemEntry entry) => entry.Name;

    private void OnNavigate(object? sender, NavigateEventArgs e)
    {
        switch (e.Action)
        {
            case NavigationAction.Up:
                e.Handled = View.MoveRow(-1);
                break;
            case NavigationAction.Down:
                e.Handled = View.MoveRow(1);
                break;
            case NavigationAction.Left:
                e.Handled = View.MoveColumn(-1);
                break;
            case NavigationAction.Right:
                e.Handled = View.MoveColumn(1);
                break;
            case NavigationAction.Accept when Activated is not null:
                Activated(this, EventArgs.Empty);
                e.Handled = true;
                break;
        }
    }

    private void OnClick(object? sender, ClickEventArgs e)
    {
        var at = e.PositionIn(View);
        var index = View.IndexAt(at.Row, at.Column);
        if (index < 0 || e.Button != MouseButton.Left)
        {
            return;
        }

        View.MoveTo(index);
        e.Handled = true;
        if (e.IsDoubleClick)
        {
            Activated?.Invoke(this, EventArgs.Empty);
        }
    }
}
