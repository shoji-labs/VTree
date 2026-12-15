using System.Management.Automation;
using VTree.Controls;
using ShojiTty.Controls;

namespace VTree.Tests;

/// <summary>$Tagged: a live global variable the UI and the prompt share.</summary>
public sealed class TagSetTests : IDisposable
{
    private readonly Engine _engine = new();
    private readonly ProviderSpace _space = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("vtree-").FullName;
    private readonly TagSet _set;

    public TagSetTests()
    {
        foreach (var name in new[] { "a.txt", "b.log", "c.log" })
        {
            File.WriteAllText(Path.Combine(_dir, name), name);
        }

        _set = TagSet.Install(_engine.Session, out var warning);
        Assert.Null(warning);
        _engine.Run($"Set-Location -LiteralPath '{_dir}'");
    }

    public void Dispose()
    {
        _space.Dispose();
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private string[] Names() => [.. _set.Select(i => (string)i.Properties["PSChildName"].Value)];

    [Fact]
    public void Items_a_job_removed_are_untagged_by_their_paths_all_at_once()
    {
        _engine.Run("$Tagged = Get-ChildItem");
        var changes = 0;
        _set.Changed += (s, e) => changes++;

        // As the Delete job's script calls it: PSPaths in a list, one never tagged among them.
        _engine.Run("$Tagged.Untag([System.Collections.Generic.List[string]]@((Get-Item b.log).PSPath, (Get-Item c.log).PSPath, 'FileSystem::/never/tagged'))");

        var once = 1;
        Assert.Equal(["a.txt"], Names());
        Assert.Equal(once, changes);
    }

    [Fact]
    public void Assigning_the_variable_fills_the_same_live_set()
    {
        _engine.Run("$Tagged = Get-ChildItem *.log");

        Assert.Equal(["b.log", "c.log"], Names());
        Assert.Same(_set, _engine.Invoke<TagSet>(",$Tagged"));
        Assert.Equal(2, _engine.Invoke<int>("$Tagged.Count"));
    }

    [Fact]
    public void Plus_equals_adds_null_clears_and_strings_are_paths()
    {
        _engine.Run("$Tagged = Get-Item a.txt; $Tagged += Get-Item b.log");
        Assert.Equal(["a.txt", "b.log"], Names());

        _engine.Run("$Tagged = $null");
        Assert.Empty(_set);
        Assert.Same(_set, _engine.Invoke<TagSet>(",$Tagged"));

        _engine.Run("$Tagged = '*.log'");
        Assert.Equal(["b.log", "c.log"], Names());
    }

    [Fact]
    public void Tagged_as_a_path_argument_binds_each_item()
    {
        const string logs = "*.log", separator = "|";
        _engine.Run($"$Tagged = Get-ChildItem {logs}");
        var expected = string.Join(separator, Directory.GetFiles(_dir, logs).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        // dir $Tagged: Get-ChildItem's -Path takes the set as a string[], one path per item.
        var listed = _engine.Invoke<string>($"(Get-ChildItem $Tagged -Name | Sort-Object) -join '{separator}'");

        Assert.Equal(expected, listed);
    }

    [Fact]
    public void Tagged_items_go_down_the_pipeline_as_themselves()
    {
        _engine.Run("$Tagged = Get-ChildItem *.log; $Tagged | Remove-Item");

        Assert.Equal(["a.txt"], Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void A_bad_assignment_fails_and_changes_nothing()
    {
        _engine.Run("$Tagged = Get-Item a.txt");

        var error = Assert.Throws<InvalidOperationException>(() => _engine.Run("$Tagged = 42"));
        Assert.Contains("PSPath", error.Message, StringComparison.Ordinal);
        Assert.Equal(["a.txt"], Names());
        Assert.Throws<InvalidOperationException>(() => _engine.Run("$Tagged = 'missing.txt'"));
        Assert.Equal(["a.txt"], Names());
    }

    [Fact]
    public void Items_are_tagged_by_path_so_a_fresh_read_is_still_tagged()
    {
        _engine.Run("$Tagged = Get-Item a.txt");

        Assert.True(_set.Contains(_engine.Invoke<object>("Get-Item a.txt")));
        Assert.True(_set.Contains(new FileInfo(Path.Combine(_dir, "a.txt"))));
        Assert.False(_set.Contains(new FileInfo(Path.Combine(_dir, "b.log"))));
    }

    [Fact]
    public void Changes_from_the_prompt_raise_Changed_once_per_change()
    {
        var changes = 0;
        _set.Changed += (_, _) => changes++;

        _engine.Run("$Tagged = Get-Item a.txt");
        _engine.Run("$Tagged = Get-Item a.txt");   // the same set: nothing changed

        Assert.Equal(1, changes);
    }

    [Fact]
    public void A_users_own_Tagged_is_left_alone()
    {
        using var other = new Engine();
        other.Run("$Tagged = 'mine'");

        var set = TagSet.Install(other.Session, out var warning);

        Assert.NotNull(warning);
        Assert.Equal("mine", other.Invoke<string>("$Tagged"));
        Assert.Empty(set);
    }

    [Fact]
    public void Installing_twice_returns_the_installed_set() =>
        Assert.Same(_set, TagSet.Install(_engine.Session, out _));

    [Fact]
    public Task The_file_window_tags_into_the_variable() => _engine.OnUiThreadAsync(async () =>
    {
        var model = new PSItemListModel(new ProviderPSItemSource(_engine.Session, _space)) { Tags = _set };
        await model.LoadAsync(_dir);

        model.SetTagged(model.Entries.Where(e => e.Extension == ".log"), tagged: true);

        Assert.Equal(["b.log", "c.log"], Names());
        Assert.Equal(2, _engine.Invoke<int>("$Tagged.Count"));

        _engine.Run("$Tagged = Get-Item b.log");   // and the window follows the variable
        Assert.Equal(["b.log"], model.Tagged.Select(e => e.Name));
    });

    [Fact]
    public Task Registry_values_have_their_own_identity() => _engine.OnUiThreadAsync(async () =>
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // only Windows has the Registry provider
        }

        _engine.Run(@"New-Item -Path HKCU:\Software\VTreeTagTest -Force | Out-Null; " +
            @"New-ItemProperty -Path HKCU:\Software\VTreeTagTest -Name One -Value 1 -PropertyType DWord -Force | Out-Null; " +
            @"New-ItemProperty -Path HKCU:\Software\VTreeTagTest -Name Two -Value 2 -PropertyType DWord -Force | Out-Null");
        try
        {
            var model = new PSItemListModel(new ProviderPSItemSource(_engine.Session, _space)) { Tags = _set };
            await model.LoadAsync(@"HKCU:\Software\VTreeTagTest");

            model.SetTagged([model.Entries.Single(e => e.Name == "Two")], tagged: true);

            Assert.Equal(["Two"], model.Tagged.Select(e => e.Name));
            Assert.EndsWith(@"VTreeTagTest\Two", TagSet.KeyOf(_set[0]), StringComparison.Ordinal);
        }
        finally
        {
            _engine.Run(@"Remove-Item -Path HKCU:\Software\VTreeTagTest -Recurse -Force");
        }
    });
}
