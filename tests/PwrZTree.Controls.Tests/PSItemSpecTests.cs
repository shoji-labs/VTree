using ShojiTty.Controls;
namespace PwrZTree.Controls.Tests;

/// <summary>ZTW's filespec (spec §1.4): names by part, dates and sizes by group, labels; the worked examples of §1.4.4.</summary>
public class PSItemSpecTests
{
    private static readonly DateTime January15 = new(2026, 1, 15, 10, 30, 0, DateTimeKind.Unspecified);
    private static readonly DateTime March1 = new(2026, 3, 1, 9, 0, 0, DateTimeKind.Unspecified);

    private static PSItemEntry Item(string name, long? length = null, DateTime? modified = null) =>
        new(name, "Z:\\" + name) { Length = length, Modified = modified };

    [Theory]
    [InlineData("*.ps1,*.psm1,*.psd1", "build.psm1", true)]
    [InlineData("*.ps1,*.psm1,*.psd1", "build.cs", false)]
    [InlineData("*.log,-debug*.*", "app.log", true)]
    [InlineData("*.log,-debug*.*", "debug-2026.log", false)]
    [InlineData("-*.tmp;-~*.*", "notes.txt", true)]
    [InlineData("-*.tmp;-~*.*", "scratch.tmp", false)]
    [InlineData("-*.tmp;-~*.*", "~lock.docx", false)]
    [InlineData("report.", "report", true)]
    [InlineData("report.", "report.txt", false)]
    [InlineData(".gitignore", ".gitignore", true)]
    [InlineData("IMG_????.*", "IMG_1.jpg", true)]
    [InlineData("IMG_????.*", "IMG_1234.jpg", true)]
    [InlineData("IMG_????.*", "IMG_12345.jpg", false)]
    [InlineData("IMG_????.*,-IMG_???.*", "IMG_123.jpg", false)]
    [InlineData("IMG_????.*,-IMG_???.*", "IMG_1234.jpg", true)]
    [InlineData("data◄0-3►.csv", "data2.csv", true)]
    [InlineData("data[0-3].csv", "data7.csv", false)]
    [InlineData("data[!0-3].csv", "data7.csv", true)]
    [InlineData("\"My Doc*.docx\"", "My Document.docx", true)]
    [InlineData("\"My Doc*.docx\"", "MyDocument.docx", false)]
    [InlineData("*.TXT", "notes.txt", true)]       // case is ignored
    [InlineData("*", "README", true)]              // * alone: everything (a PowerShell user's expectation)
    [InlineData("*", "notes.txt", true)]
    [InlineData("read*", "readme.md", true)]       // ends with *: any extension
    [InlineData("readme", "readme.md", false)]     // no dot, no *: no extension
    [InlineData("*.*", "LICENSE", true)]           // .* takes none too
    public void Names_match_by_name_part_and_extension(string spec, string name, bool listed)
    {
        Assert.Equal(listed, PSItemSpec.Parse(spec).IsMatch(Item(name)));
    }

    [Fact]
    public void A_greater_bound_followed_by_a_higher_lower_one_is_a_range()
    {
        const string januaryOnly = ">=1-1-2026,<2-1-2026";
        var spec = PSItemSpec.Parse(januaryOnly);

        Assert.True(spec.IsMatch(Item("a.txt", modified: January15)));
        Assert.False(spec.IsMatch(Item("b.txt", modified: March1)));
    }

    [Fact]
    public void Other_bounds_are_ORed()
    {
        const string outside = "<1-1-2026,>2-28-2026"; // before January or after February
        var spec = PSItemSpec.Parse(outside);

        Assert.False(spec.IsMatch(Item("a.txt", modified: January15)));
        Assert.True(spec.IsMatch(Item("b.txt", modified: March1)));
    }

    [Fact]
    public void Sizes_are_bytes_or_K_M_G()
    {
        const long oneMebibyte = 1 << 20;
        const string atLeastOneMebibyte = ">=s1048576", sameInM = ">=s1M";

        foreach (var text in new[] { atLeastOneMebibyte, sameInM })
        {
            var spec = PSItemSpec.Parse(text);
            Assert.True(spec.IsMatch(Item("big.bin", oneMebibyte)));
            Assert.False(spec.IsMatch(Item("small.bin", oneMebibyte - 1)));
        }
    }

    [Fact]
    public void Groups_are_ANDed_and_an_item_without_a_size_or_date_is_not_judged_by_them()
    {
        const string bigVideos = "*.mp4,>s100000000";
        const long big = 200_000_000, small = 1_000;
        var spec = PSItemSpec.Parse(bigVideos);

        Assert.True(spec.IsMatch(Item("movie.mp4", big)));
        Assert.False(spec.IsMatch(Item("clip.mp4", small)));
        Assert.False(spec.IsMatch(Item("disk.iso", big)));
        Assert.True(spec.IsMatch(Item("stream.mp4")));   // no size (another provider): the name decides
    }

    [Fact]
    public void A_negated_relation_is_its_complement_and_not_equal_excludes()
    {
        const long size = 10;
        Assert.True(PSItemSpec.Parse("-<s10").IsMatch(Item("a.bin", size)));    // -< is >=
        Assert.False(PSItemSpec.Parse("<>s10").IsMatch(Item("a.bin", size)));
        Assert.False(PSItemSpec.Parse("-=s10").IsMatch(Item("a.bin", size)));
    }

    [Fact]
    public void TODAY_counts_back_in_days()
    {
        const int lastWeek = 7;
        var spec = PSItemSpec.Parse($">TODAY-{lastWeek}");

        Assert.True(spec.IsMatch(Item("new.txt", modified: DateTime.Today)));
        Assert.False(spec.IsMatch(Item("old.txt", modified: DateTime.Today.AddDays(-(lastWeek + 1)))));
    }

    [Fact]
    public void A_label_is_shown_and_does_not_change_matching()
    {
        const string label = "Big", rest = ">s50000000";
        const long big = 60_000_000;
        var spec = PSItemSpec.Parse($"{label}: {rest}");

        Assert.Equal(label, spec.Label);
        Assert.True(spec.IsMatch(Item("big.bin", big)));
    }

    [Theory]
    [InlineData("*?.txt")]          // invalid anywhere (§1.4.4)
    [InlineData(">13-45-2026")]     // no such date
    [InlineData(">sMANY")]          // not a size
    [InlineData("\"unclosed")]
    public void Invalid_specs_are_rejected(string spec)
    {
        Assert.Throws<FormatException>(() => PSItemSpec.Parse(spec));
    }

    [Fact]
    public void Everything_is_the_default_and_knows_it()
    {
        const string narrower = "*.log";
        Assert.True(PSItemSpec.All.IsAll);
        Assert.True(PSItemSpec.Parse("*.*").IsAll);
        Assert.False(PSItemSpec.Parse(narrower).IsAll);
    }

    [Fact]
    public async Task The_model_lists_what_matches_and_keeps_the_totals()
    {
        string[] names = ["app.log", "debug.log", "notes.txt"];
        const string logsOnly = "*.log", notDebug = "*.log,-debug*";
        var model = new PSItemListModel(new FixedSource(names.Select(n => Item(n, 1)).ToList()));
        await model.LoadAsync("Z:\\");

        model.SetSpec(PSItemSpec.Parse(logsOnly));
        Assert.Equal(["app.log", "debug.log"], model.Entries.Select(e => e.Name));
        Assert.Equal(names.Length, model.TotalCount);   // ZTW's Total: before the filespec

        model.SetSpec(PSItemSpec.Parse(notDebug));
        Assert.Equal(["app.log"], model.Entries.Select(e => e.Name));
    }

    [Fact]
    public async Task Number_sort_compares_runs_of_digits_as_numbers()
    {
        string[] names = ["file10.txt", "file2.txt", "file1.txt"];
        string[] natural = ["file1.txt", "file2.txt", "file10.txt"];
        var model = new PSItemListModel(new FixedSource(names.Select(n => Item(n)).ToList()));
        await model.LoadAsync("Z:\\");

        model.SetSort(PSItemSort.Number);

        Assert.Equal(natural, model.Entries.Select(e => e.Name));
    }

    [Fact]
    public async Task Several_containers_list_together()
    {
        const string first = "Z:\\a", second = "Z:\\b", inFirst = "one.txt", inSecond = "two.txt";
        var source = new FixedSource(new Dictionary<string, IReadOnlyList<PSItemEntry>>
        {
            [first] = [new PSItemEntry(inFirst, first + "\\" + inFirst)],
            [second] = [new PSItemEntry(inSecond, second + "\\" + inSecond)],
        });
        var model = new PSItemListModel(source);

        await model.LoadAsync([first, second], PSItemScope.Branch);

        Assert.Equal(PSItemScope.Branch, model.Scope);
        Assert.Equal([inFirst, inSecond], model.Entries.Select(e => e.Name));
        Assert.Equal((2, 2), model.Reading);
    }

    private sealed class FixedSource : IPSItemSource
    {
        private readonly Func<string, IReadOnlyList<PSItemEntry>> _itemList;

        public FixedSource(IReadOnlyList<PSItemEntry> entries) => _itemList = _ => entries;

        public FixedSource(Dictionary<string, IReadOnlyList<PSItemEntry>> byContainer) => _itemList = c => byContainer[c];

        public Task<IReadOnlyList<PSItemEntry>> GetPSItemsAsync(string container, CancellationToken cancellationToken) => Task.FromResult(_itemList(container));
    }
}
