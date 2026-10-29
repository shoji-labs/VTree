using System.Text;
using ShojiTty.Controls;
using ShojiTty.Terminal;

namespace PwrZTree.Controls.Tests;

/// <summary>The viewer's source colours: lines coloured in order through their state, drawn under the search's hits.</summary>
public class SyntaxColorsTests
{
    private const string Language = "Fake";
    private const string Keyword = "key";
    private const string Open = "/*", Close = "*/";

    // A language with one keyword and block comments: enough to see the state go from line to line.
    private sealed class FakeColorizer : ILineColorizer
    {
        public string Language => SyntaxColorsTests.Language;

        public int Calls { get; private set; }

        public ColorizedLine Colorize(string line, object? state)
        {
            Calls++;
            var inComment = state is true || line.Contains(Open, StringComparison.Ordinal);
            if (inComment)
            {
                return new ColorizedLine([new SyntaxSpan(0, line.Length, SyntaxRole.Comment)], !line.Contains(Close, StringComparison.Ordinal));
            }

            var spans = new List<SyntaxSpan>();
            for (var at = line.IndexOf(Keyword, StringComparison.Ordinal); at >= 0; at = line.IndexOf(Keyword, at + Keyword.Length, StringComparison.Ordinal))
            {
                spans.Add(new SyntaxSpan(at, Keyword.Length, SyntaxRole.Keyword));
            }

            return new ColorizedLine(spans, null);
        }
    }

    // Rows as the model makes them: each line at its offset.
    private static List<ViewRow> Rows(params string[] lines)
    {
        var rows = new List<ViewRow>();
        long offset = 0;
        foreach (var line in lines)
        {
            rows.Add(new ViewRow(new ViewPosition(offset), Encoding.UTF8.GetBytes(line)) { Text = line });
            offset += line.Length + 1;
        }

        return rows;
    }

    [Fact]
    public void A_comment_opened_above_colours_the_lines_after_it()
    {
        var coloring = new LineColoring(new FakeColorizer());
        var page = Rows("code /* opens", "inside", "closes */", "key after");

        var spans = coloring.For(page);

        Assert.Equal(SyntaxRole.Comment, Assert.Single(spans[1]).Role);
        Assert.Equal(SyntaxRole.Comment, Assert.Single(spans[2]).Role);
        Assert.Equal(new SyntaxSpan(0, Keyword.Length, SyntaxRole.Keyword), Assert.Single(spans[3]));
    }

    [Fact]
    public void A_page_reached_by_a_jump_guesses_then_is_corrected_once_the_lines_above_are_known()
    {
        var colorizer = new FakeColorizer();
        var coloring = new LineColoring(colorizer);
        var file = Rows("/* opens", "inside", "closes */");
        var fromInside = file.Skip(1).ToList(); // a jump straight to the second line

        var guessed = coloring.For(fromInside);
        coloring.For(file); // the user scrolls from the top
        var known = coloring.For(fromInside);

        Assert.Empty(guessed[0]); // afresh: not known to be in the comment
        Assert.Equal(SyntaxRole.Comment, Assert.Single(known[0]).Role);
    }

    [Fact]
    public void A_line_coloured_once_is_not_coloured_again()
    {
        var colorizer = new FakeColorizer();
        var coloring = new LineColoring(colorizer);
        var page = Rows("key one", "key two");

        coloring.For(page);
        var calls = colorizer.Calls;
        coloring.For(page);

        Assert.Equal(calls, colorizer.Calls);
    }

    [Fact]
    public async Task The_viewer_draws_the_colours_says_the_language_and_U_turns_them_off()
    {
        const int width = 60, rows = 2, viewRows = rows + 2; // the status and command lines below
        const int keywordAt = 4;
        var colorizer = new FakeColorizer();
        using var model = new ViewerModel(new MemoryByteSource(Encoding.UTF8.GetBytes($"the {Keyword} here\nplain\n"))) { Colorizer = colorizer };
        await model.ResizeAsync(rows, width);
        await model.OpenAsync();
        var screen = new Screen(viewRows, width, new UiThread());
        var view = screen.Add(new ViewerView(model) { Bounds = new Rect(0, 0, viewRows, width) });
        var controller = new ViewerController(view);
        var surface = new Surface(viewRows, width);
        var keyword = view.Colors.Syntax(SyntaxRole.Keyword);

        screen.Render(surface);
        var coloured = surface.StyleAt(0, keywordAt);
        var status = surface.RowText(rows);
        controller.Execute(ViewerCommand.Colors);
        screen.Render(surface);

        Assert.Equal((keyword.Foreground, keyword.Background), (coloured.Foreground, coloured.Background));
        Assert.Contains(Language, status, StringComparison.Ordinal);
        Assert.Contains("Colo&urs", view.Commands.Commands);
        Assert.False(view.SyntaxColors);
        Assert.Equal(view.Colors.Text.Foreground, surface.StyleAt(0, keywordAt).Foreground);
    }

    [Fact]
    public void A_theme_colours_code_on_its_own_text_background()
    {
        var blue = Style.Colors(Color.BrightWhite, Color.Blue);
        var theme = Theme.Ansi with { Text = blue };

        var keyword = theme.Syntax(SyntaxRole.Keyword);

        Assert.Equal(Color.Blue, keyword.Background);
        Assert.Equal(Theme.Ansi.Keyword.Foreground, keyword.Foreground);
        Assert.Equal(blue, theme.Syntax(SyntaxRole.None));
    }
}
