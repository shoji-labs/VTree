using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>A document already laid out: the same rows (one layout) at any width.</summary>
internal sealed class FakeLaidOut(DocumentLayout layout, Task? reading = null) : IDocumentSource
{
    public Task Reading { get; } = reading ?? Task.CompletedTask;

    public string? Status => null;

    public DocumentLayout Lay(int width) => Reading.IsCompleted ? layout : DocumentLayout.Empty;
}

/// <summary>The Markdown viewer's view: rows from the top, the status line, search, links that go somewhere.</summary>
public class DocumentViewTests
{
    private const int Height = 12;
    private const int Width = 60;
    private const int Filler = 40;
    private const string Title = "Intro";
    private const string Section = "Usage";
    private const string SectionAnchor = "usage";
    private const string Needle = "needle";
    private const string Web = "https://example.com/docs";
    private const string Relative = "docs/guide.md";
    private const string Folder = "repo";

    // Intro, a link to the web, one to a file, one to Usage, filler rows, then Usage with the needle under it.
    private static (DocumentView View, Surface Surface) Sample()
    {
        var lines = new List<DocumentLine>
        {
            new([new DocumentRun(Title, DocumentRole.Heading)]),
            new([new DocumentRun("site", DocumentRole.Link, Link: Web), new DocumentRun(" "), new DocumentRun("guide", DocumentRole.Link, Link: Relative)]),
            new([new DocumentRun("below", DocumentRole.Link, Link: "#" + SectionAnchor)]),
        };
        lines.AddRange(Enumerable.Range(0, Filler).Select(i => new DocumentLine([new DocumentRun("row " + i)])));
        var sectionLine = lines.Count;
        lines.Add(new([new DocumentRun(Section, DocumentRole.Heading)]));
        lines.Add(new([new DocumentRun("the " + Needle + " is here")]));
        var headings = new List<DocumentHeading> { new(1, Title, 0, "intro"), new(1, Section, sectionLine, SectionAnchor) };
        var view = new DocumentView(new FakeLaidOut(new DocumentLayout(Width, lines, headings)))
        {
            Bounds = new Rect(0, 0, Height, Width),
            BaseFolder = Path.GetFullPath(Folder),
        };
        return (view, new Surface(Height, Width));
    }

    private static string Row(DocumentView view, Surface surface, int row)
    {
        view.Render(surface.Canvas);
        return surface.RowText(row).TrimEnd();
    }

    [Fact]
    public void Rows_are_drawn_from_the_top_and_the_status_line_says_where_and_in_which_section()
    {
        var (view, surface) = Sample();

        Assert.Equal(Title, Row(view, surface, 0));
        var status = surface.RowText(view.PageRows);
        Assert.StartsWith("Line 1 of", status, StringComparison.Ordinal);
        Assert.Contains(Title, status, StringComparison.Ordinal);
    }

    [Fact]
    public void A_web_link_and_a_file_beside_the_document_are_the_terminals_links_a_heading_link_is_not()
    {
        var (view, surface) = Sample();
        var guideColumn = "site ".Length;

        view.Render(surface.Canvas);

        Assert.Equal(new Uri(Web).AbsoluteUri, surface.LinkAt(1, 0)?.Uri);
        Assert.Equal(Hyperlink.ForFile(Path.Combine(Path.GetFullPath(Folder), Relative)).Uri, surface.LinkAt(1, guideColumn)?.Uri);
        Assert.Null(surface.LinkAt(2, 0));
    }

    [Fact]
    public void A_heading_link_followed_shows_its_heading_at_the_top()
    {
        var (view, surface) = Sample();
        view.Render(surface.Canvas);

        view.Follow("#" + SectionAnchor);

        Assert.Equal(Section, Row(view, surface, 0));
    }

    [Fact]
    public void Tab_chooses_the_links_in_turn_and_Enter_follows_the_chosen_one()
    {
        var (view, surface) = Sample();
        var links = 3;
        view.Render(surface.Canvas);

        for (var i = 0; i < links; i++)
        {
            view.NextLink(forward: true);
        }

        view.FollowLink();

        Assert.Equal(Section, Row(view, surface, 0));
    }

    [Fact]
    public void A_search_shows_its_hit_a_few_rows_down_and_one_that_finds_nothing_says_so()
    {
        var (view, surface) = Sample();
        var missing = "absent";
        view.Render(surface.Canvas);

        view.Search(Needle, forward: true, fromEdge: true);
        var rows = Enumerable.Range(0, view.PageRows).Select(r => Row(view, surface, r)).ToList();
        view.Search(missing, forward: true, fromEdge: false);

        Assert.Contains(rows, r => r.Contains(Needle, StringComparison.Ordinal));
        Assert.Contains(missing, view.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void While_it_is_read_the_view_says_so()
    {
        var reading = new TaskCompletionSource();
        var view = new DocumentView(new FakeLaidOut(DocumentLayout.Empty, reading.Task)) { Bounds = new Rect(0, 0, Height, Width) };
        var surface = new Surface(Height, Width);

        view.Render(surface.Canvas);

        Assert.Contains("Reading", surface.RowText(0), StringComparison.Ordinal);
    }
}
