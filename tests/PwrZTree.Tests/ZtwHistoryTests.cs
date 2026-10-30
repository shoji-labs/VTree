using System.Text;

namespace PwrZTree.Tests;

/// <summary>PwrZTree's own history lists, in ZTreeWin's ZTW.HST format.</summary>
public sealed class ZtwHistoryTests : IDisposable
{
    private const string Rename = ZtwHistory.FileRename;
    private const string CrLf = "\r\n";

    // A file as ZTreeWin writes it: other lists, a setting, marked entries.
    private const string ZtreeWins = "dn=newdir\r\nWS+second.txt\r\nWSBfirst.txt\r\nws=a1.txt\r\nxq=dir\r\nzt=10110104000000@1000";

    private readonly Engine _engine = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-history-").FullName;

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private string File(string text)
    {
        var path = Path.Combine(_dir, ZtwHistory.FileName);
        System.IO.File.WriteAllText(path, text, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
        return path;
    }

    private static string Text(string path) => System.IO.File.ReadAllText(path, Encoding.Unicode);

    [Fact]
    public void A_list_is_newest_first_and_marked_entries_are_in_it()
    {
        var path = File(ZtreeWins);

        Assert.Equal(["second.txt", "first.txt", "a1.txt"], ZtwHistory.Recent(path, Rename));
        Assert.Equal(["newdir"], ZtwHistory.Recent(path, ZtwHistory.DirectoryRename));
    }

    [Fact]
    public void Adding_puts_it_first_and_keeps_every_other_line_as_ZTreeWin_wrote_it()
    {
        var path = File(ZtreeWins);
        var mask = "*<_>:001:.*";

        ZtwHistory.Add(path, Rename, mask);

        var expected = string.Join(CrLf, "dn=newdir", "ws=" + mask, "WS+second.txt", "WSBfirst.txt", "ws=a1.txt", "xq=dir", "zt=10110104000000@1000");
        Assert.Equal(expected, Text(path));
        var bom = new byte[] { 0xFF, 0xFE };
        Assert.Equal(bom, System.IO.File.ReadAllBytes(path)[..bom.Length]); // UTF-16 LE, as ZTreeWin reads it
    }

    [Fact]
    public void An_entry_typed_again_moves_to_the_top_once_and_a_marked_one_stays()
    {
        var path = File(ZtreeWins);

        ZtwHistory.Add(path, Rename, "a1.txt");
        ZtwHistory.Add(path, Rename, "first.txt");

        Assert.Equal(["a1.txt", "second.txt", "first.txt"], ZtwHistory.Recent(path, Rename));
    }

    [Fact]
    public void A_list_keeps_64_unmarked_entries_and_every_marked_one()
    {
        var path = File(ZtreeWins);
        var many = ZtwHistory.MaxUnmarked + 10;
        for (var i = 0; i < many; i++)
        {
            ZtwHistory.Add(path, Rename, $"name{i}.txt");
        }

        var list = ZtwHistory.Recent(path, Rename);
        var marked = 2;
        Assert.Equal(ZtwHistory.MaxUnmarked + marked, list.Count);
        Assert.Contains("first.txt", list);
        Assert.DoesNotContain("a1.txt", list); // the oldest unmarked rolled off
    }

    [Fact]
    public void Marks_are_written_as_ZTreeWin_writes_them()
    {
        var path = File(ZtreeWins);
        var letterK = 'k';

        Assert.True(ZtwHistory.SetMark(path, Rename, "a1.txt", letterK));
        Assert.False(ZtwHistory.SetMark(path, Rename, "second.txt", 'B')); // B is first.txt's
        Assert.True(ZtwHistory.SetMark(path, Rename, "second.txt", null));

        var lines = Text(path).Split(CrLf);
        Assert.Contains("ws=second.txt", lines);
        Assert.Contains("WSKa1.txt", lines);   // marks are upper case, after the upper-case code
        Assert.Contains("WSBfirst.txt", lines);
    }

    [Fact]
    public void Removing_takes_only_an_unmarked_entry()
    {
        var path = File(ZtreeWins);

        Assert.False(ZtwHistory.Remove(path, Rename, "first.txt"));
        Assert.True(ZtwHistory.Remove(path, Rename, "a1.txt"));

        Assert.Equal(["second.txt", "first.txt"], ZtwHistory.Recent(path, Rename));
    }

    [Fact]
    public void A_new_list_goes_where_its_code_sorts()
    {
        var path = File(ZtreeWins);
        var spec = "*.md";

        ZtwHistory.Add(path, ZtwHistory.PSItemSpec, spec);

        var lines = Text(path).Split(CrLf);
        Assert.Equal("fs=" + spec, lines[1]); // after dn, before ws
    }

    [Fact]
    public void The_variable_names_the_file_and_the_default_is_never_next_to_the_module()
    {
        var mine = Path.Combine(_dir, "mine.hst");
        _engine.Run($"$global:{ZtwHistory.VariableName} = '{mine}'");

        Assert.Equal(mine, ZtwHistory.PathOf(_engine.Session));
        var moduleFolder = Path.GetDirectoryName(typeof(ZtwHistory).Assembly.Location)!;
        Assert.False(ZtwHistory.DefaultPath.StartsWith(moduleFolder, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task The_store_changes_a_list_at_once_and_writes_the_file_off_the_UI_thread()
    {
        using var space = new ProviderSpace();
        var path = Path.Combine(_dir, "store", ZtwHistory.FileName);
        var list = ZtwHistory.PSItemSpec;
        var line = "*.log";
        var store = new ZtwHistoryStore(path, [list], space);
        await store.LoadAsync();

        store.Add(list, line);

        Assert.Equal(line, store.Recent(list)[0]);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!(System.IO.File.Exists(path) && ZtwHistory.Recent(path, list) is [var written, ..] && written == line))
        {
            Assert.True(DateTime.UtcNow < deadline, "the line never reached the file");
            await Task.Delay(TimeSpan.FromMilliseconds(25));
        }
    }

    [Fact]
    public async Task The_first_time_ZTreeWins_own_file_is_copied()
    {
        using var space = new ProviderSpace();
        var install = Directory.CreateDirectory(Path.Combine(_dir, "ZTreeWin")).FullName;
        var program = Path.Combine(install, "ZTW64.EXE");
        System.IO.File.WriteAllText(program, string.Empty);
        if (!OperatingSystem.IsWindows())
        {
            System.IO.File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); // Get-Command finds programs that can run
        }

        System.IO.File.Copy(File(ZtreeWins), Path.Combine(install, ZtwHistory.FileName));
        var mine = Path.Combine(_dir, "user", ZtwHistory.FileName);
        var path = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", install + Path.PathSeparator + path);
        try
        {
            var from = await ZtwHistory.SeedAsync(space, mine);

            Assert.Equal(Path.Combine(install, ZtwHistory.FileName), from);
            Assert.Equal(ZtreeWins, Text(mine));
            Assert.Null(await ZtwHistory.SeedAsync(space, mine)); // only the first time
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
        }
    }
}
