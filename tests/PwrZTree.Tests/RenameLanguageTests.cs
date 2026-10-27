using System.Management.Automation;

namespace PwrZTree.Tests;

/// <summary>
/// The rename language (spec §3.3): every example there is a test vector of
/// the shipped Rename.ps1, translated into PowerShell and run.
/// </summary>
public sealed class RenameLanguageTests : IDisposable
{
    private const string Holiday = "holiday.v2.jpeg";
    private const string Abc = "ABC.DEF.XYZ";
    private const int TwelveItems = 12;
    private const int FortyTwoItems = 42;

    // The manual's clock for its date examples: 2005-12-31 23:59:59.99.
    private static readonly DateTime ManualClock = new(2005, 12, 31, 23, 59, 59, 990, DateTimeKind.Local);

    private readonly Engine _engine = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-rename-").FullName;

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    // Items for the first name and (count - 1) others after it.
    private List<PSObject> Items(string first, int count = 1)
    {
        var names = new[] { first }.Concat(Enumerable.Range(1, count - 1).Select(i => $"other{i:D3}.txt")).ToList();
        foreach (var name in names)
        {
            File.WriteAllText(Path.Combine(_dir, name), name);
        }

        return names.Select(n => _engine.Session.InvokeProvider.Item.Get(Path.Combine(_dir, n)).Single()).ToList();
    }

    private IReadOnlyList<RenamedItem> Rename(string mask, List<PSObject> items, DateTime? clock = null) =>
        new RenamePlan(mask, items) { Date = clock ?? DateTime.Now }.Compute(_engine.Session);

    private string First(string mask, string source, int count = 1, DateTime? clock = null) => Rename(mask, Items(source, count), clock)[0].NewName;

    [Theory]
    [InlineData("X*.*", "Xoliday.v2.jpeg")]
    [InlineData("*.png", "holiday.v2.png")]
    [InlineData("*_old.*", "holida_old.jpeg")]
    [InlineData("*<_old>.*", "holiday.v2_old.jpeg")]
    [InlineData("??/*.*", "hoiday.v2.jpeg")]
    [InlineData("*.", "holiday.v2")]
    [InlineData("*", "holiday.v2")]
    [InlineData("abc.*", "abc.jpeg")]
    [InlineData("???????.*", "holiday.jpeg")]
    [InlineData("*///.*", "holiday.jpeg")]
    [InlineData("?????????????.*", "holiday.v2.jpeg")]
    [InlineData("<IMG_>*.*", "IMG_holiday.v2.jpeg")]
    [InlineData("*.*<.bak>", "holiday.v2.jpeg.bak")]
    [InlineData("h*0123456789.*", "h0123456789.jpeg")]
    [InlineData("<x>.*", "x.jpeg")]
    public void Masks_give_the_manuals_names(string mask, string expected) => Assert.Equal(expected, First(mask, Holiday));

    [Theory]
    [InlineData("*.txt", "README.txt")]
    [InlineData("x*", "xEADME")]
    public void A_name_without_an_extension(string mask, string expected) => Assert.Equal(expected, First(mask, "README"));

    [Theory]
    [InlineData("**.*")]
    [InlineData("*<_v.*")]
    [InlineData("*:001.*")]
    [InlineData("*:00X:.*")]
    [InlineData("*:00?:.*")]
    public void Invalid_masks_say_so(string mask)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Rename(mask, Items(Holiday)));
        Assert.StartsWith("Invalid mask", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"v2\"final\"", "holiday.final.jpeg")]
    [InlineData("\"jpeg\"jpg\"E", "holiday.v2.jpg")]
    [InlineData("\".\"_\"", "holiday_v2.jpeg")]
    [InlineData("\".\"_\"X", "holiday_v2_jpeg")]
    [InlineData("\"day\"night\"S", "holiday.v2.jpeg")]
    [InlineData("\"\"\"U", "HOLIDAY.V2.jpeg")]
    [InlineData("\"\"\"BW", "Holiday.V2.Jpeg")]
    [InlineData("\"holiday\"trip\"|*<_>:01:.*", "trip.v2_01.jpeg")]
    public void Find_and_replace(string operation, string expected) => Assert.Equal(expected, First(operation, Holiday));

    [Theory]
    [InlineData("*<_>:001:.*", "holiday.v2_001.jpeg", "_012.txt")]
    [InlineData(":5i10:<->*.*", "10-holiday.v2.jpeg", "65-")]
    [InlineData("*<[>:01:<->:x:<]>.*", "holiday.v2[01-12].jpeg", "[12-12].txt")]
    [InlineData("*<.part=:1:>.*", "holiday.v2.part=1.jpeg", ".part=12.txt")]
    public void Sequence_numbers_count_through_the_items(string mask, string first, string lastEnding)
    {
        var renamed = Rename(mask, Items(Holiday, TwelveItems));

        Assert.Equal(first, renamed[0].NewName);
        Assert.Contains(lastEnding, renamed[^1].NewName, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("*:001:.*", "ABC.DEF001.XYZ")]
    [InlineData(":01:*.*", "01ABC.DEF.XYZ")]
    [InlineData("*.:500:", "ABC.DEF.500")]
    [InlineData("*.*:d99:", "ABC.DEF.XYZ99")]
    [InlineData("*<.>:d100:.*", "ABC.DEF.100.XYZ")]
    [InlineData("*:2i002:.*", "ABC.DEF002.XYZ")]
    [InlineData("*:-001:.*", "ABC.DEF-001.XYZ")]
    [InlineData("*:[001]:.*", "ABC.DEF[001].XYZ")]
    [InlineData("*.*:.001:*", "ABC.DEF.XYZ.001")]
    [InlineData("*:(001)????:.*", "ABC(001).DEF.XYZ")]
    [InlineData("*<.Seq=:001:>.*", "ABC.DEF.Seq=001.XYZ")]
    [InlineData("*:<.Seq>=001:.*", "ABC.DEF.Seq=001.XYZ")]
    [InlineData("*:_01:<_of_>:x:.*", "ABC.DEF_01_of_42.XYZ")]
    [InlineData("*:_dx:<_of_>:x:.*", "ABC.DEF_42_of_42.XYZ")]
    [InlineData("*:_1d0x:<_of_>:0x:.*", "ABC.DEF_41_of_41.XYZ")]
    public void The_manuals_counters_on_the_first_of_42(string mask, string expected) => Assert.Equal(expected, First(mask, Abc, FortyTwoItems));

    [Theory]
    [InlineData("*:[mm-dd-yy]:.*", "ABC.DEF[12-31-05].XYZ")]
    [InlineData(":ccyyjjj.:*.*", "2005365.ABC.DEF.XYZ")]
    [InlineData("*:.(mm-dd-ccyy)-[hh;nn;ss.tt]:.*", "ABC.DEF.(12-31-2005)-[23;59;59.99].XYZ")]
    [InlineData("*<.mm=:mm: dd=:dd: yy=:yy:>.*", "ABC.DEF.mm=12 dd=31 yy=05.XYZ")]
    [InlineData("*:<.mm>=mm<.dd>=dd<.yy>=yy:.*", "ABC.DEF.mm=12.dd=31.yy=05.XYZ")]
    [InlineData(":mmddyy-*-001:.*", "123105-ABC.DEF-001.XYZ")]
    public void The_manuals_dates(string mask, string expected) => Assert.Equal(expected, First(mask, Abc, clock: ManualClock));

    [Fact]
    public void A_date_of_the_items_own()
    {
        Items(Holiday);
        var file = Path.Combine(_dir, Holiday);
        var written = new DateTime(2024, 1, 15, 10, 0, 0, DateTimeKind.Local);
        File.SetLastWriteTime(file, written);
        var items = _engine.Session.InvokeProvider.Item.Get(file).ToList();

        Assert.Equal("holiday.v2_20240115.jpeg", Rename("*<_>:wyyyymmdd:.*", items)[0].NewName);
    }

    [Fact]
    public void A_new_folders_name_takes_colon_pairs_over_an_empty_name()
    {
        // Make (M) gives a level with colon pairs to the language over a blank item.
        var blank = new PSObject(new PSObject());
        blank.Properties.Add(new PSNoteProperty("Name", string.Empty));

        var made = new RenamePlan("Backup :yyyy-mm-dd:", [blank]) { Date = ManualClock }.Compute(_engine.Session)[0].NewName;

        Assert.Equal("Backup 2005-12-31", made);
    }

    [Fact]
    public void A_place_the_items_directory()
    {
        var folder = Path.GetFileName(_dir);

        Assert.Equal($"holiday.v2_{folder}.jpeg", First("*<_>:%6:.*", Holiday));
    }

    [Fact]
    public void A_countdown_below_zero_asks_and_goes_on_from_the_number_given()
    {
        var items = Items("a.txt", 5);
        var plan = new RenamePlan("*:d1:.*", items);

        var ranOut = Assert.Throws<RenameSequenceException>(() => plan.Compute(_engine.Session));
        var third = 2;
        Assert.Equal(third, ranOut.Index);

        var given = 7;
        plan.Restarts[ranOut.Index] = given;
        var names = plan.Compute(_engine.Session).Select(r => r.NewName).ToList();
        Assert.Equal(["a1.txt", "other0010.txt", "other0027.txt", "other0036.txt", "other0045.txt"], names);
    }

    [Theory]
    [InlineData("-replace 'v(\\d)', 'r$1'", "holiday.r2.jpeg")]
    [InlineData("'{0}_{1:D3}{2}' -f $BaseName, $Counter.Up(1), $Extension", "holiday.v2_001.jpeg")]
    [InlineData("{ $_.BaseName.ToUpper() + $_.Extension }", "HOLIDAY.V2.jpeg")]
    [InlineData("= $Name.Replace('.', '-')", "holiday-v2-jpeg")]
    public void PowerShell_works_on_the_same_line(string line, string expected) => Assert.Equal(expected, First(line, Holiday));

    [Fact]
    public void The_translation_is_PowerShell_a_user_can_read()
    {
        var translation = RenamePlan.Translate(_engine.Session, "*<_>:001:.*");

        Assert.True(translation.IsLegacy);
        Assert.Equal("'{0}_{1:D3}{2}' -f $BaseName, $Counter.Up(1), $Extension", translation.Expression);
    }

    [Fact]
    public void New_ItemName_feeds_Rename_Item()
    {
        Items(Holiday);
        _engine.Run($"Import-Module '{typeof(NewItemNameCommand).Assembly.Location}'");
        var renamedTo = "holiday.v2_001.jpeg";
        _engine.Run($"Get-Item -LiteralPath '{Path.Combine(_dir, Holiday)}' | New-ItemName '*<_>:001:.*' | Rename-Item");

        Assert.True(File.Exists(Path.Combine(_dir, renamedTo)));
        Assert.Equal("'{0}_old{1}' -f $BaseName, $Extension", _engine.Invoke<string>("New-ItemName '*<_old>.*' -Translate"));
    }
}
