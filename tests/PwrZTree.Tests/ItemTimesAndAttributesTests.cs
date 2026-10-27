namespace PwrZTree.Tests;

/// <summary>New date's and Attributes' lines (spec 02 P-DATE, P-ATTR).</summary>
public class ItemTimesAndAttributesTests
{
    private static readonly DateTime Current = new(2026, 10, 26, 14, 30, 15, DateTimeKind.Local);

    [Fact]
    public void Set_takes_a_date_and_time_a_date_alone_or_a_time_alone()
    {
        var full = new DateTime(2024, 1, 15, 9, 5, 0, DateTimeKind.Local);
        Assert.True(ItemTimes.TryParseSet("2024-01-15 09:05", Current, out var value));
        Assert.Equal(full, value);

        Assert.True(ItemTimes.TryParseSet("2024-01-15", Current, out value));
        Assert.Equal(full.Date + Current.TimeOfDay, value);          // the item's time kept

        Assert.True(ItemTimes.TryParseSet("09:05", Current, out value));
        Assert.Equal(Current.Date + full.TimeOfDay, value);          // the item's date kept

        Assert.False(ItemTimes.TryParseSet("not a date", Current, out _));
    }

    [Fact]
    public void An_offset_moves_by_dates_then_times_and_e_rounds_up_to_an_even_second()
    {
        Assert.True(ItemTimes.TryParseOffset("+1y-5n", out var offset));
        Assert.Equal(Current.AddYears(1).AddMinutes(-5), offset(Current));

        Assert.True(ItemTimes.TryParseOffset("-3d+10se", out offset));
        var tenLater = Current.AddDays(-3).AddSeconds(10);            // :25, odd
        Assert.Equal(tenLater.AddSeconds(1), offset(Current));

        Assert.False(ItemTimes.TryParseOffset("+1w", out _));
        Assert.False(ItemTimes.TryParseOffset(string.Empty, out _));
    }

    [Fact]
    public void Windows_letters_change_only_what_is_named()
    {
        Assert.True(ItemAttributes.TryParseChange("+A-R", out var add, out var remove));
        var before = FileAttributes.ReadOnly | FileAttributes.Hidden;

        var after = ItemAttributes.Apply(before, add, remove);

        Assert.Equal(FileAttributes.Archive | FileAttributes.Hidden, after);
        Assert.Equal("-A-H", ItemAttributes.Show(after));
        Assert.Equal(FileAttributes.Normal, ItemAttributes.Apply(FileAttributes.ReadOnly, 0, FileAttributes.ReadOnly));
        Assert.False(ItemAttributes.TryParseChange("+X", out _, out _));
    }

    [Fact]
    public void A_Unix_mode_is_octal_or_chmods_symbols()
    {
        var current = (UnixFileMode)Convert.ToInt32("644", 8);

        Assert.True(ItemAttributes.TryParseMode("755", current, out var mode, out _));
        Assert.Equal("rwxr-xr-x (755)", ItemAttributes.ShowMode(mode));

        Assert.True(ItemAttributes.TryParseMode("u+x,go-r", current, out mode, out _));
        Assert.Equal("rwx------ (700)", ItemAttributes.ShowMode(mode));

        Assert.True(ItemAttributes.TryParseMode("a=r", current, out mode, out _));
        Assert.Equal("r--r--r-- (444)", ItemAttributes.ShowMode(mode));

        Assert.False(ItemAttributes.TryParseMode("+h", current, out _, out var why)); // hidden is a name with a period there
        Assert.Contains("rename", why, StringComparison.Ordinal);
    }
}
