using System.Text;
using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>The viewer: pages of a file of any size, its modes, search, go to, and what reaches the screen.</summary>
public class ViewerTests
{
    private static string Lines(int count) => string.Concat(Enumerable.Range(1, count).Select(i => $"line {i}\n"));

    private static async Task<ViewerModel> OpenAsync(byte[] bytes, int rows = 10, int columns = 80)
    {
        var model = new ViewerModel(new MemoryByteSource(bytes));
        await model.ResizeAsync(rows, columns);
        await model.OpenAsync();
        return model;
    }

    private static Task<ViewerModel> OpenAsync(string text, int rows = 10, int columns = 80) => OpenAsync(Encoding.UTF8.GetBytes(text), rows, columns);

    private static async Task SettleAsync(ViewerModel model)
    {
        for (var i = 0; i < 2000 && (model.IsBusy || model.CountPercent is not null); i++)
        {
            await Task.Delay(10);
        }
    }

    private static string[] Texts(ViewerModel model) => model.Page.Select(r => r.Text).ToArray();

    [Fact]
    public async Task Line_numbers_go_in_a_gutter_and_a_wrapped_line_is_numbered_once()
    {
        const int width = 20, rows = 3, viewRows = rows + 2; // the status and command lines below
        const int longLine = 30;
        using var model = await OpenAsync($"one\n{new string('x', longLine)}\nthree\n", rows, width);
        await model.SetModeAsync(ViewMode.Wrap);
        var screen = new Screen(viewRows, width, new UiThread());
        screen.Add(new ViewerView(model) { Bounds = new Rect(0, 0, viewRows, width), LineNumbers = true });
        var surface = new Surface(viewRows, width);

        screen.Render(surface); // the page takes the width the gutter leaves
        await SettleAsync(model);
        screen.Render(surface);

        Assert.StartsWith("  1 one", surface.RowText(0), StringComparison.Ordinal);
        Assert.StartsWith("  2 xxx", surface.RowText(1), StringComparison.Ordinal);
        Assert.StartsWith("    xxx", surface.RowText(2), StringComparison.Ordinal); // the same line, wrapped: no number
    }

    [Fact]
    public async Task L_turns_line_numbers_on_and_off_and_says_so()
    {
        using var model = await OpenAsync(Lines(3));
        var view = new ViewerView(model);
        var controller = new ViewerController(view);
        var changes = 0;
        view.LineNumbersChanged += (s, e) => changes++;

        controller.Execute(ViewerCommand.LineNumbers);
        var on = view.LineNumbers;
        controller.Execute(ViewerCommand.LineNumbers);

        const int twice = 2;
        Assert.True(on);
        Assert.False(view.LineNumbers);
        Assert.Equal(twice, changes);
    }

    [Fact]
    public async Task It_pages_through_lines_and_knows_the_line_number()
    {
        using var model = await OpenAsync(Lines(100));

        Assert.Equal(Enumerable.Range(1, 10).Select(i => $"line {i}"), Texts(model));
        await model.DownAsync();
        Assert.Equal("line 2", model.Page[0].Text);
        Assert.Equal(2, model.TopLine);
        await model.PageDownAsync();
        Assert.Equal("line 12", model.Page[0].Text);
        Assert.Equal(12, model.TopLine);

        await model.EndAsync();
        Assert.Equal(Enumerable.Range(91, 10).Select(i => $"line {i}"), Texts(model)); // no empty line after the last line end
        Assert.True(model.AtEnd);
        Assert.Equal(91, model.TopLine);
        await model.DownAsync();
        Assert.Equal("line 91", model.Page[0].Text); // the last line stays at the bottom

        await model.UpAsync();
        Assert.Equal("line 90", model.Page[0].Text);
        await model.HomeAsync();
        Assert.Equal("line 1", model.Page[0].Text);
        Assert.Equal(1, model.TopLine);
    }

    [Fact]
    public async Task Line_ends_are_not_shown_and_a_last_line_without_one_counts()
    {
        using var model = await OpenAsync("a\r\nb\r\n\r\nc");

        Assert.Equal(["a", "b", "", "c"], Texts(model));
    }

    [Fact]
    public async Task A_line_longer_than_the_most_shown_is_cut_and_moved_past()
    {
        var text = new string('x', 300_000) + "\nafter\n";
        using var model = await OpenAsync(text, rows: 1);

        Assert.True(model.Page[0].Cut);
        Assert.Equal(ViewerModel.MaxLineBytes, model.Page[0].Bytes.Length);

        await model.DownAsync();
        Assert.Equal("after", model.Page[0].Text);
        await model.UpAsync();
        Assert.Equal(0, model.Top.Offset); // back to the start of the long line, wherever it is
    }

    [Fact]
    public async Task UTF16_with_a_byte_order_mark_is_read_as_UTF16()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("héllo\r\nwörld\n")).ToArray();
        using var model = await OpenAsync(bytes);

        Assert.Equal(ViewEncoding.Utf16LE, model.Encoding);
        Assert.Equal(["héllo", "wörld"], Texts(model));
    }

    [Fact]
    public async Task UTF16_without_a_mark_is_recognised_by_its_zeros()
    {
        using var model = await OpenAsync(Encoding.BigEndianUnicode.GetBytes(Lines(20)));

        Assert.Equal(ViewEncoding.Utf16BE, model.Encoding);
        Assert.Equal("line 1", model.Page[0].Text);
        await model.EndAsync();
        Assert.Equal("line 20", model.Page[^1].Text);
    }

    [Fact]
    public async Task A_binary_file_opens_in_hex_sixteen_bytes_a_row()
    {
        using var model = await OpenAsync(Enumerable.Range(0, 256).Select(i => (byte)i).ToArray());

        Assert.Equal(ViewMode.Hex, model.Mode);
        Assert.Equal(16, model.BytesPerRow);
        Assert.Equal(16, model.Page[0].Bytes.Length);
        Assert.Equal(16, model.Page[1].Position.Offset);

        await model.SetModeAsync(ViewMode.Hex); // the same mode again: back to the previous one
        Assert.Equal(ViewMode.Alpha, model.Mode);
    }

    [Fact]
    public async Task Search_finds_forward_backward_and_on_from_the_hit()
    {
        var text = Lines(1000);
        using var model = await OpenAsync(text);

        await model.SearchAsync("LINE 50", forward: true, SearchStart.Edge); // case does not matter by default
        Assert.Equal(text.IndexOf("line 50\n", StringComparison.Ordinal), model.Hit!.Value.Offset);
        Assert.Contains("line 50", Texts(model));

        await model.ContinueSearchAsync(forward: true);
        Assert.Equal(text.IndexOf("line 500", StringComparison.Ordinal), model.Hit!.Value.Offset);
        Assert.Equal(500 - 3, model.TopLine); // a few rows of context above the hit

        await model.ContinueSearchAsync(forward: false);
        Assert.Equal(text.IndexOf("line 50\n", StringComparison.Ordinal), model.Hit!.Value.Offset);

        await model.SearchAsync("line 7", forward: false, SearchStart.Edge);
        Assert.Equal(text.LastIndexOf("line 7", StringComparison.Ordinal), model.Hit!.Value.Offset);

        await model.SearchAsync("nowhere", forward: true, SearchStart.Edge);
        Assert.Contains("not found", model.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_crosses_chunks_and_multibyte_text()
    {
        var text = new string('a', 1_500_000) + "\n" + string.Concat(Enumerable.Repeat("café ", 300_000)) + "\nthe end été\n";
        var bytes = Encoding.UTF8.GetBytes(text);
        using var model = await OpenAsync(bytes);

        await model.SearchAsync("end ÉTÉ", forward: true, SearchStart.Edge);

        var expected = Encoding.UTF8.GetByteCount(text[..text.IndexOf("end", StringComparison.Ordinal)]);
        Assert.Equal(expected, model.Hit!.Value.Offset);
        Assert.Equal(Encoding.UTF8.GetByteCount("end été"), model.Hit!.Value.Length);
    }

    [Fact]
    public async Task Go_to_a_line_an_offset_or_a_percentage()
    {
        using var model = await OpenAsync(Lines(1000));

        await model.GoToAsync("500");
        Assert.Equal("line 500", model.Page[0].Text);
        Assert.Equal(500, model.TopLine);

        await model.GoToAsync("99999");
        Assert.True(model.AtEnd);
        Assert.Contains("no line", model.Message, StringComparison.Ordinal);

        await model.GoToAsync("50%");
        await SettleAsync(model);
        Assert.InRange(model.TopLine!.Value, 480, 520);

        await model.SetModeAsync(ViewMode.Hex);
        await model.GoToAsync("100");
        Assert.Equal(0x100, model.Top.Offset);
    }

    [Fact]
    public async Task Wrap_mode_moves_through_the_rows_of_a_long_line()
    {
        using var model = await OpenAsync("short\n" + new string('w', 25) + "\nlast\n", rows: 3, columns: 10);
        await model.SetModeAsync(ViewMode.Wrap);

        Assert.Equal([new(0), new(6, 0), new(6, 1)], model.Page.Select(r => r.Position).ToArray());
        await model.DownAsync(5); // as far as the last row at the bottom
        Assert.Equal([new(6, 1), new(6, 2), new(32)], model.Page.Select(r => r.Position).ToArray());
        Assert.Equal(new ViewPosition(6, 1), model.Top);
        await model.UpAsync();
        Assert.Equal(new ViewPosition(6, 0), model.Top);
    }

    [Fact]
    public async Task Far_from_the_last_known_line_the_number_is_counted_in_the_background()
    {
        const int count = 2_500_000; // 20 MB: past what is counted in place
        var bytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("1234567\n", count)));
        using var model = await OpenAsync(bytes);

        await model.EndAsync();
        await SettleAsync(model);

        Assert.Equal(count - model.Rows + 1, model.TopLine);
    }

    [Fact]
    public async Task Escape_sequences_in_a_file_never_reach_the_terminal()
    {
        using var model = await OpenAsync("a\u001b[31mb\tc‮d\n");
        var screen = new Screen(5, 40, new UiThread());
        var view = screen.Add(new ViewerView(model) { Bounds = new Rect(0, 0, 5, 40) });
        var surface = new Surface(5, 40);

        screen.Render(surface);
        await SettleAsync(model);
        screen.Render(surface);

        Assert.Equal("a·[31mb c·d", surface.RowText(0).TrimEnd());
        Assert.Equal(3, model.Rows); // the status and command lines below
        Assert.StartsWith("Line 1", surface.RowText(3), StringComparison.Ordinal);
        Assert.StartsWith("VIEW", surface.RowText(4), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hex_rows_show_the_offset_the_bytes_and_the_characters()
    {
        using var model = await OpenAsync([.. Enumerable.Range(0x41, 20).Select(i => (byte)i), 0, 1], rows: 4, columns: 80);
        var screen = new Screen(6, 80, new UiThread());
        screen.Add(new ViewerView(model) { Bounds = new Rect(0, 0, 6, 80) });
        var surface = new Surface(6, 80);

        screen.Render(surface);

        Assert.Equal("00000000  41 42 43 44 45 46 47 48  49 4A 4B 4C 4D 4E 4F 50 ABCDEFGHIJKLMNOP", surface.RowText(0).TrimEnd());
        Assert.StartsWith("00000010  51 52 53 54 00 01 ", surface.RowText(1), StringComparison.Ordinal);
        Assert.Equal(59, surface.RowText(1).IndexOf("QRST··", StringComparison.Ordinal)); // the characters stay in their column
    }

    [Fact]
    public async Task Digits_open_the_go_to_prompt_and_its_line_is_remembered()
    {
        using var model = await OpenAsync(Lines(100));
        var screen = new Screen(12, 80, new UiThread());
        var view = screen.Add(new ViewerView(model) { Bounds = new Rect(0, 0, 12, 80) });
        var remembered = new List<string>();
        var controller = new ViewerController(view) { History = () => ["42"], Remember = remembered.Add };
        var closed = false;
        controller.Closed += (s, e) => closed = true;
        screen.Focus.Focus(view);

        screen.Dispatch(new KeyInput(KeyCode.Character, '7'));
        Assert.Equal("7", view.Editor!.Text);
        screen.Dispatch(new KeyInput(KeyCode.Character, '0'));
        screen.Dispatch(new KeyInput(KeyCode.Enter));
        await SettleAsync(model);

        Assert.Null(view.Editor);
        Assert.Equal("line 70", model.Page[0].Text);
        Assert.Equal(["70"], remembered);

        screen.Dispatch(new KeyInput(KeyCode.Character, 'g'));
        screen.Dispatch(new KeyInput(KeyCode.Up)); // PowerShell's history
        Assert.Equal("42", view.Editor!.Text);
        screen.Dispatch(new KeyInput(KeyCode.Escape)); // closes the prompt, not the viewer
        Assert.Null(view.Editor);
        Assert.False(closed);

        screen.Dispatch(new KeyInput(KeyCode.Escape));
        Assert.True(closed);
    }
}
