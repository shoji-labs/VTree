using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>Pictures in cells: Sixel where the terminal draws it, else half blocks; the Info panel's thumbnail.</summary>
public class ImageViewTests
{
    private const string HalfBlock = "▀";
    private const int Columns = 4;
    private const int Rows = 3;
    private static readonly (int Width, int Height) CellPixels = (10, 20);
    private static readonly Color Top = Color.FromRgb(255, 0, 0);
    private static readonly Color Bottom = Color.FromRgb(0, 0, 255);

    // Each column red on its top row, blue below: two pixels a cell.
    private static TerminalImage Stripes(int width, int height)
    {
        var pixels = new byte[width * height];
        for (var x = 0; x < width; x++)
        {
            pixels[width + x] = 1;
        }

        return new TerminalImage(width, height, [Top, Bottom], pixels);
    }

    private static Surface Render(Element element, int height, int width)
    {
        var screen = new Screen(height, width, new UiThread());
        screen.Add(element);
        screen.UpdateLayout();
        var surface = new Surface(height, width);
        screen.Render(surface);
        return surface;
    }

    [Fact]
    public void Without_Sixel_a_picture_is_half_blocks_the_top_pixel_in_front_the_bottom_one_behind()
    {
        var pixelRows = 2;
        var view = new ImageView { Bounds = new Rect(0, 0, 1, Columns), Image = Stripes(Columns, pixelRows) };

        var surface = Render(view, 1, Columns);

        Assert.Equal(string.Concat(Enumerable.Repeat(HalfBlock, Columns)), surface.RowText(0));
        Assert.Equal(Top, surface.StyleAt(0, 0).Foreground);
        Assert.Equal(Bottom, surface.StyleAt(0, 0).Background);
    }

    [Fact]
    public void The_picture_is_asked_for_at_the_cells_pixels_with_Sixel_and_two_pixels_a_cell_without()
    {
        var view = new ImageView { Bounds = new Rect(0, 0, Rows, Columns), CellPixels = CellPixels };
        Assert.Equal((Columns, Rows * 2), view.PixelSize);

        view.Sixel = true;
        Assert.Equal((Columns * CellPixels.Width, Rows * CellPixels.Height), view.PixelSize);

        view.Caption = "file.png";
        Assert.Equal((Columns * CellPixels.Width, (Rows - ImageView.ViewerLines) * CellPixels.Height), view.PixelSize); // the viewer's lines are not the picture's
    }

    [Fact]
    public void With_Sixel_the_picture_is_placed_over_its_cells_centred()
    {
        var pictureCells = 2;
        var image = Stripes(pictureCells * CellPixels.Width, pictureCells * CellPixels.Height);
        var view = new ImageView { Bounds = new Rect(0, 0, Rows + 1, Columns), CellPixels = CellPixels, Sixel = true, Image = image };

        var surface = Render(view, Rows + 1, Columns);

        var placed = Assert.Single(surface.Images);
        Assert.Same(image, placed.Image);
        var centred = new Rect(1, 1, pictureCells, pictureCells);
        Assert.Equal(centred, placed.Area);
    }

    [Fact]
    public void Without_a_picture_its_message_is_shown()
    {
        var reading = "reading";
        var view = new ImageView { Bounds = new Rect(0, 0, Rows, Columns * 4), Message = reading };

        var surface = Render(view, Rows, Columns * 4);

        Assert.Contains(reading, surface.RowText(Rows / 2), StringComparison.Ordinal);
        Assert.Empty(surface.Images);
    }

    [Fact]
    public void The_viewers_keys_close_it_and_its_mode_letters_show_the_file_in_that_mode_with_no_R_option()
    {
        var view = new ImageView { Bounds = new Rect(0, 0, Rows, Columns), IsFocusable = true };
        var controller = new ImageController(view);
        var closed = 0;
        ViewMode? raw = null;
        controller.Closed += (s, e) => closed++;
        controller.RawRequested += (s, e) => raw = e.Mode;
        var screen = new Screen(Rows, Columns, new UiThread());
        screen.Add(view);
        screen.Focus.Focus(view);

        screen.Dispatch(new KeyInput(KeyCode.Character, 'q'));
        screen.Dispatch(new KeyInput(KeyCode.Escape));
        screen.Dispatch(new KeyInput(KeyCode.Character, 'r'));
        screen.Dispatch(new KeyInput(KeyCode.Character, 'h'));

        var closings = 2;
        Assert.Equal(closings, closed);
        Assert.Equal(ViewMode.Hex, raw); // the r before it did nothing
    }

    [Fact]
    public void O_opens_the_file_with_its_program_and_the_command_line_says_so()
    {
        var view = new ImageView { Bounds = new Rect(0, 0, Rows, Columns), IsFocusable = true };
        var controller = new ImageController(view);
        var opened = 0;
        controller.OpenRequested += (s, e) => opened++;
        var screen = new Screen(Rows, Columns, new UiThread());
        screen.Add(view);
        screen.Focus.Focus(view);

        screen.Dispatch(new KeyInput(KeyCode.Character, 'o'));
        screen.Dispatch(new KeyInput(KeyCode.Character, 'O'));

        var presses = 2;
        var open = "&Open";
        Assert.Equal(presses, opened);
        Assert.Contains(open, ImageView.Commands.Commands);
    }

    [Fact]
    public void A_notice_follows_the_zoom_on_the_status_line_in_red_when_it_failed()
    {
        var (width, height) = (80, Rows); // room for the file, the zoom and the notice
        var failure = "Open failed: no program";
        var view = new ImageView { Bounds = new Rect(0, 0, height, width), Caption = "a.png", Notice = failure, NoticeFailed = true };

        var surface = Render(view, height, width);

        var status = height - ImageView.ViewerLines;
        var at = surface.RowText(status).IndexOf(failure, StringComparison.Ordinal);
        Assert.True(at > 0, surface.RowText(status));
        Assert.Equal(ViewerColors.From(view.Theme).Error.Foreground, surface.StyleAt(status, at).Foreground);
    }

    [Fact]
    public void Plus_and_minus_zoom_by_steps_and_the_arrows_move_only_inside_the_picture()
    {
        var view = new ImageView { Bounds = new Rect(0, 0, Rows, Columns), IsFocusable = true };
        _ = new ImageController(view);
        var screen = new Screen(Rows, Columns, new UiThread());
        screen.Add(view);
        screen.Focus.Focus(view);
        var whole = ImageView.ZoomSteps[0];
        var middle = 0.5;

        screen.Dispatch(new KeyInput(KeyCode.Right));
        Assert.Equal((middle, middle), view.Center); // the whole picture shown: nowhere to move

        screen.Dispatch(new KeyInput(KeyCode.Character, '+'));
        screen.Dispatch(new KeyInput(KeyCode.Character, '+'));
        Assert.Equal(ImageView.ZoomSteps[2], view.Zoom);

        var arrows = 10; // far more than the picture allows
        for (var i = 0; i < arrows; i++)
        {
            screen.Dispatch(new KeyInput(KeyCode.Right));
            screen.Dispatch(new KeyInput(KeyCode.Up));
        }

        var halfView = 0.5 / view.Zoom;
        Assert.Equal((1 - halfView, halfView), view.Center); // stopped at the top right corner

        screen.Dispatch(new KeyInput(KeyCode.Character, '-'));
        Assert.Equal(ImageView.ZoomSteps[1], view.Zoom);
        var wider = 0.5 / view.Zoom;
        Assert.Equal((1 - wider, wider), view.Center); // still on the picture at the smaller zoom

        screen.Dispatch(new KeyInput(KeyCode.Home));
        Assert.Equal(whole, view.Zoom);
        Assert.Equal((middle, middle), view.Center);
    }

    [Fact]
    public void The_wheel_zooms_keeping_the_point_under_the_pointer_and_a_drag_moves_the_picture()
    {
        var (rows, columns) = (10, 40);
        var view = new ImageView { Bounds = new Rect(0, 0, rows, columns), IsFocusable = true };
        _ = new ImageController(view);
        var screen = new Screen(rows, columns, new UiThread());
        screen.Add(view);
        var middle = 0.5;
        var (row, rightColumn) = (rows / 2, columns - 1); // the middle of the view's right edge

        screen.Dispatch(new MouseInput(MouseAction.WheelUp, MouseButton.None, row, rightColumn));
        Assert.Equal(ImageView.ZoomSteps[1], view.Zoom);
        Assert.True(view.Center.X > middle, $"zoomed towards the pointer on the right: {view.Center}");

        var before = view.Center;
        var dragged = 4;
        screen.Dispatch(new MouseInput(MouseAction.Press, MouseButton.Left, row, columns / 2));
        screen.Dispatch(new MouseInput(MouseAction.Move, MouseButton.Left, row, (columns / 2) + dragged));
        screen.Dispatch(new MouseInput(MouseAction.Release, MouseButton.Left, row, (columns / 2) + dragged));
        Assert.True(view.Center.X < before.X, $"dragged right, the picture follows: the view goes left ({before} to {view.Center})");

        screen.Dispatch(new MouseInput(MouseAction.WheelDown, MouseButton.None, row, rightColumn));
        Assert.Equal(ImageView.ZoomSteps[0], view.Zoom);
        Assert.Equal((middle, middle), view.Center); // the whole picture again
    }

    [Fact]
    public void Under_the_picture_are_the_viewers_status_and_command_lines_with_its_modes_always_there()
    {
        var (width, rows) = (100, Rows + 2);
        var name = "photo.jpg";
        var view = new ImageView { Bounds = new Rect(0, 0, rows, width), Caption = name };
        var zoomedView = new ImageView { Bounds = view.Bounds, Caption = name };
        zoomedView.ZoomIn();
        var (statusRow, commandRow) = (rows - ImageView.ViewerLines, rows - 1);

        var fitted = Render(view, rows, width);
        var zoomed = Render(zoomedView, rows, width);

        Assert.Contains(name, fitted.RowText(statusRow), StringComparison.Ordinal);
        Assert.Contains("100%", fitted.RowText(statusRow), StringComparison.Ordinal);
        Assert.Contains("150%", zoomed.RowText(statusRow), StringComparison.Ordinal);
        foreach (var command in new[] { "VIEW", "Alpha", "Dump", "Hex", "Wrap", "Zoom", "Move", "Quit" })
        {
            Assert.Contains(command, fitted.RowText(commandRow), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_panels_preview_is_square_at_its_foot_under_a_rule_and_the_lines_stop_above_it()
    {
        var (height, width) = (30, 22);
        var preview = new ImageView { CellPixels = CellPixels };
        var panel = new InfoPanel { Bounds = new Rect(0, 0, height, width), Preview = preview, Lines = [new("Files", "4")] };

        Render(panel, height, width);

        var inner = width - 2; // inside the frame
        var square = inner * CellPixels.Width / CellPixels.Height;
        Assert.Equal(new Rect(height - 1 - square, 1, square, inner), preview.Bounds);
    }

    [Fact]
    public void A_panel_too_short_for_a_useful_preview_shows_none()
    {
        var (height, width) = (6, 22);
        var preview = new ImageView { CellPixels = CellPixels };
        var panel = new InfoPanel { Bounds = new Rect(0, 0, height, width), Preview = preview, Lines = [new("Files", "4")] };

        Render(panel, height, width);

        Assert.Equal(0, preview.Bounds.Height);
    }
}
