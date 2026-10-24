using System.Text;
using PwrZTree.Widgets;

namespace PwrZTree.Tests;

/// <summary>A file's records, formatted by PowerShell as they are read, and only as far as they are looked at.</summary>
public sealed class RecordSpoolTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-records-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private FileInfo Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return new FileInfo(path);
    }

    private static async Task<string> TextAsync(RecordSpool source)
    {
        var buffer = new byte[source.Length];
        var read = await source.ReadAsync(0, buffer, CancellationToken.None);
        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 1000 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    [Fact]
    public async Task A_JSON_array_shows_as_PowerShell_formats_its_objects()
    {
        using var spool = RecordSpool.For(Write("people.json", """[{"Name":"Ada","Age":36},{"Name":"Alan","Age":41}]"""), 80)!;

        await UntilAsync(() => spool.IsComplete);

        var text = await TextAsync(spool);
        Assert.Matches(@"Name\s+Age", text); // a table: two properties
        Assert.Matches(@"Alan\s+41", text);
        Assert.Equal(2, spool.Records);
        Assert.Equal("2 records", spool.Status);
    }

    [Fact]
    public async Task Records_are_plain_text_even_while_a_console_renders_in_colour()
    {
        // $PSStyle is one for the process; an eXecute command sets Ansi while it runs.
        var style = System.Management.Automation.PSStyle.Instance;
        var before = style.OutputRendering;
        style.OutputRendering = System.Management.Automation.OutputRendering.Ansi;
        try
        {
            using var spool = RecordSpool.For(Write("colour.json", """[{"Name":"Ada","Age":36},{"Name":"Alan","Age":41}]"""), 80)!;
            await UntilAsync(() => spool.IsComplete);

            var text = await TextAsync(spool);
            Assert.DoesNotContain('\u001b', text);
            Assert.Matches(@"\n\s*Alan\s+41", text); // the table's spacing kept
        }
        finally
        {
            style.OutputRendering = before;
        }
    }

    [Fact]
    public async Task CSV_and_XML_have_records_too_and_other_files_none()
    {
        using var csv = RecordSpool.For(Write("a.csv", "Id,Colour\n1,red\n2,blue\n"), 80)!;
        using var xml = RecordSpool.For(Write("a.xml", "<items><item id='1'>one</item><item id='2'>two</item></items>"), 80)!;

        await UntilAsync(() => csv.IsComplete && xml.IsComplete);

        Assert.Contains("blue", await TextAsync(csv), StringComparison.Ordinal);
        Assert.Equal(2, xml.Records);
        Assert.Null(RecordSpool.For(Write("a.txt", "text"), 80));
    }

    [Fact]
    public async Task It_reads_only_as_far_ahead_as_it_is_looked_at()
    {
        var json = new StringBuilder("[");
        for (var i = 0; i < 300_000; i++)
        {
            json.Append(i == 0 ? "" : ",").Append("{\"Id\":").Append(i).Append(",\"Name\":\"record number ").Append(i).Append("\"}");
        }

        var spool = RecordSpool.For(Write("big.json", json.Append(']').ToString()), 80)!;

        await UntilAsync(() => spool.Status!.Contains("more as you go", StringComparison.Ordinal));
        var paused = spool.Length;
        Assert.InRange(paused, RecordSpool.Ahead, RecordSpool.Ahead + 64 * 1024);
        Assert.False(spool.IsComplete);

        await spool.ReadAsync(paused - 10, new byte[10], CancellationToken.None); // the viewer reached the end
        await UntilAsync(() => spool.Length > paused + (RecordSpool.Ahead / 2));

        spool.Dispose(); // stops the pipeline half way, and lets the file go
        await spool.Closed.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_broken_file_shows_its_records_then_why_it_stopped()
    {
        using var spool = RecordSpool.For(Write("broken.json", """[{"a":1},{"a":2},{"a":"""), 80)!;

        await UntilAsync(() => spool.IsComplete);

        Assert.Equal(2, spool.Records);
        Assert.StartsWith("2 records, then: ", spool.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_search_right_after_opening_finds_the_first_record_even_while_reading()
    {
        var json = "[" + string.Join(",", Enumerable.Range(1, 500).Select(i => $$"""{"Id":{{i}},"City":"{{(i % 4 == 3 ? "Lisbon" : "Madrid")}}"}""")) + "]";
        using var model = new ViewerModel(RecordSpool.For(Write("cities.json", json), 80)!);
        await model.ResizeAsync(20, 80);
        await model.OpenAsync();

        await model.SearchAsync("Lisbon", forward: true, SearchStart.Edge);
        for (var i = 0; i < 300 && model.IsGrowing; i++)
        {
            model.FollowGrowth();
            await Task.Delay(10);
        }

        var hit = Assert.Single(model.Page, r => model.Hit is { } h && h.Offset >= r.Position.Offset && h.Offset < r.Position.Offset + r.Bytes.Length);
        Assert.Matches(@"^\s*3\s+Lisbon", hit.Text);
    }

    [Fact]
    public async Task The_viewer_follows_the_records_as_they_come()
    {
        using var model = new ViewerModel(RecordSpool.For(Write("few.json", """[{"Name":"Ada"},{"Name":"Alan"}]"""), 80)!);
        await model.ResizeAsync(20, 80);
        await model.OpenAsync();

        for (var i = 0; i < 1000 && (model.IsGrowing || model.Page.All(r => !r.Text.Contains("Alan", StringComparison.Ordinal))); i++)
        {
            model.FollowGrowth();
            await Task.Delay(10);
        }

        Assert.Contains(model.Page, r => r.Text.Contains("Alan", StringComparison.Ordinal));
    }
}
