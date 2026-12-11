using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>The item list's thumbnails format: tiles row by row, each a picture over its name, asked for only while on screen.</summary>
public class PSItemThumbnailTests
{
    private const int TilesAcross = 2;
    private const int PictureColumns = PSItemListView.TileWidth - 1; // the gutter is the tile's first cell
    private const int PictureRows = PSItemListView.TilePictureRows;
    private const int TileHeight = PictureRows + 1; // the name under the picture
    private const int NameRow = TileHeight - 1;
    private const int SecondTile = PSItemListView.TileWidth + PSItemListView.TileGap; // its left edge
    private const int Width = (TilesAcross * PSItemListView.TileWidth) + ((TilesAcross - 1) * PSItemListView.TileGap);
    private const int Gutter = 0;
    private const int AfterGutter = 1;
    private static readonly (int Width, int Height) CellPixels = (10, 20);
    private static readonly Color Ink = Color.FromRgb(255, 0, 0);

    private sealed class Source(IReadOnlyList<PSItemEntry> entries) : IPSItemSource
    {
        public Task<IReadOnlyList<PSItemEntry>> GetPSItemsAsync(string container, CancellationToken cancellationToken) => Task.FromResult(entries);
    }

    // Answers every item with the same thumbnail, and records what was asked.
    private sealed class Pictures(PSItemThumbnail answer) : IPSItemThumbnails
    {
        public List<(string[] Names, PSItemThumbnailSize Size)> Asked { get; } = [];

        public IReadOnlyList<PSItemThumbnail> Show(IReadOnlyList<PSItemEntry> entries, PSItemThumbnailSize size)
        {
            Asked.Add(([.. entries.Select(e => e.Name)], size));
            return [.. entries.Select(_ => answer)];
        }
    }

    private static PSItemEntry Item(string name) => new(name, @"Z:\" + name) { Length = 1 };

    private static (PSItemListView View, Surface Surface, Screen Screen) Make(int tileRows, IPSItemThumbnails? pictures, params string[] names)
    {
        var height = tileRows * TileHeight;
        var model = new PSItemListModel(new Source([.. names.Select(Item)])) { Tags = new PSItemTags() };
        model.LoadAsync("Z:\\").GetAwaiter().GetResult();
        var screen = new Screen(height, Width, new UiThread());
        var view = screen.Add(new PSItemListView(model) { Bounds = new Rect(0, 0, height, Width), Thumbnails = pictures, Format = PSItemListFormat.Thumbnails });
        return (view, new Surface(height, Width), screen);
    }

    private static TerminalImage Picture(int width, int height) => new(width, height, [Ink], new byte[width * height]);

    private static readonly PSItemThumbnail Reading = new(PSItemThumbnailState.Reading);

    [Fact]
    public void Alt_F_reaches_thumbnails_after_long_name_only_when_something_makes_the_pictures()
    {
        const int oneRow = 1;
        var (with, _, _) = Make(oneRow, new Pictures(Reading), "a.png");
        var (without, _, _) = Make(oneRow, pictures: null, "a.png");
        with.Format = PSItemListFormat.LongName;
        without.Format = PSItemListFormat.LongName;

        with.CycleFormat();
        without.CycleFormat();

        Assert.Equal(PSItemListFormat.Thumbnails, with.Format);
        Assert.Equal(PSItemListFormat.Name, without.Format);
        with.CycleFormat();
        Assert.Equal(PSItemListFormat.Name, with.Format);
    }

    [Fact]
    public void Tiles_run_row_by_row_each_name_under_its_picture()
    {
        const int twoRows = 2;
        string[] names = ["a.png", "b.png", "c.png"];
        var (_, surface, screen) = Make(twoRows, new Pictures(Reading), names);

        screen.Render(surface);

        var firstRowNames = surface.RowText(NameRow);
        var secondRowNames = surface.RowText(TileHeight + NameRow);
        Assert.StartsWith(names[0], firstRowNames[AfterGutter..]);
        Assert.StartsWith(names[1], firstRowNames[(SecondTile + AfterGutter)..]);
        Assert.StartsWith(names[2], secondRowNames[AfterGutter..]);
    }

    [Fact]
    public void Only_the_tiles_on_screen_are_asked_for_at_the_size_they_are_drawn()
    {
        const int oneRow = 1;
        const int halfBlockPixelsACell = 2;
        string[] names = ["a.png", "b.png", "c.png"];
        var pictures = new Pictures(Reading);
        var (view, surface, screen) = Make(oneRow, pictures, names);

        screen.Render(surface);
        view.Sixel = true;
        view.CellPixels = CellPixels;
        screen.Render(surface);

        var (halfBlocks, sixel) = (pictures.Asked[0], pictures.Asked[1]);
        Assert.Equal(names[..TilesAcross], halfBlocks.Names);
        Assert.Equal((PictureColumns, PictureRows * halfBlockPixelsACell), (halfBlocks.Size.Width, halfBlocks.Size.Height));
        Assert.Equal((PictureColumns * CellPixels.Width, PictureRows * CellPixels.Height), (sixel.Size.Width, sixel.Size.Height));
    }

    [Fact]
    public void A_picture_made_fills_its_tile_beside_the_gutter()
    {
        const int oneRow = 1;
        var picture = Picture(PictureColumns * CellPixels.Width, PictureRows * CellPixels.Height);
        var (view, surface, screen) = Make(oneRow, new Pictures(new PSItemThumbnail(PSItemThumbnailState.Ready, picture)), "a.png");
        view.Sixel = true;
        view.CellPixels = CellPixels;

        screen.Render(surface);

        var placed = Assert.Single(surface.Images);
        Assert.Same(picture, placed.Image);
        Assert.Equal(new Rect(0, AfterGutter, PictureRows, PictureColumns), placed.Area);
    }

    [Fact]
    public void Without_Sixel_a_picture_is_half_blocks_in_its_tile()
    {
        const int oneRow = 1;
        const int halfBlockPixelsACell = 2;
        const string halfBlock = "▀";
        var picture = Picture(PictureColumns, PictureRows * halfBlockPixelsACell);
        var (_, surface, screen) = Make(oneRow, new Pictures(new PSItemThumbnail(PSItemThumbnailState.Ready, picture)), "a.png");

        screen.Render(surface);

        Assert.Equal(string.Concat(Enumerable.Repeat(halfBlock, PictureColumns)), surface.RowText(0)[AfterGutter..PSItemListView.TileWidth]);
        Assert.Equal(Ink, surface.StyleAt(0, AfterGutter).Foreground);
    }

    [Theory]
    [InlineData(PSItemThumbnailState.Reading, "reading…")]
    [InlineData(PSItemThumbnailState.Failed, "no picture")]
    [InlineData(PSItemThumbnailState.None, ".txt")] // not a picture: its kind
    public void A_tile_without_a_picture_says_why(PSItemThumbnailState state, string said)
    {
        const int oneRow = 1;
        var (_, surface, screen) = Make(oneRow, new Pictures(new PSItemThumbnail(state)), "notes.txt");

        screen.Render(surface);

        var middle = PictureRows / 2;
        Assert.Equal(said, surface.RowText(middle)[AfterGutter..PSItemListView.TileWidth].Trim());
    }

    [Fact]
    public void Left_and_right_move_a_tile_up_and_down_a_row_and_the_list_scrolls_by_rows()
    {
        const int oneRow = 1;
        const int right = 1, down = 1, up = -1;
        string[] names = ["a.png", "b.png", "c.png", "d.png", "e.png"];
        var last = names.Length - 1;
        var (view, _, _) = Make(oneRow, new Pictures(Reading), names);

        Assert.True(view.MoveColumn(right));
        Assert.Equal(right, view.Cursor);
        Assert.True(view.MoveRow(down));
        Assert.Equal(right + TilesAcross, view.Cursor);
        Assert.Equal(TilesAcross, view.Top); // the second row of tiles is the one on screen

        Assert.True(view.MoveRow(down)); // no tile under it in the last row: the last item
        Assert.Equal(last, view.Cursor);
        Assert.False(view.MoveRow(down));
        Assert.True(view.MoveRow(up));
        Assert.Equal(last - TilesAcross, view.Cursor);
    }

    [Fact]
    public void T_tags_the_tile_marks_its_gutter_and_moves_to_the_next_tile()
    {
        const int oneRow = 1;
        var (view, surface, screen) = Make(oneRow, new Pictures(Reading), "a.png", "b.png");
        _ = new PSItemListController(view);
        screen.Focus.Focus(view);

        screen.Dispatch(new KeyInput(KeyCode.Character, 't'));
        screen.Render(surface);

        var next = 1;
        Assert.Equal(next, view.Cursor);
        var mark = PSItemListView.TagMark.ToString();
        Assert.All(Enumerable.Range(0, TileHeight), row => Assert.Equal(mark, surface.RowText(row)[Gutter..AfterGutter]));
        Assert.NotEqual(mark, surface.RowText(0)[SecondTile..(SecondTile + AfterGutter)]);
    }

    [Fact]
    public void A_cell_belongs_to_the_tile_drawn_there()
    {
        const int oneRow = 1;
        const int nothing = -1;
        var (view, _, _) = Make(oneRow, new Pictures(Reading), "a.png", "b.png", "c.png");

        Assert.Equal(0, view.IndexAt(0, AfterGutter));
        Assert.Equal(1, view.IndexAt(NameRow, SecondTile));
        Assert.Equal(nothing, view.IndexAt(TileHeight, AfterGutter)); // under the row of tiles on screen
    }
}
