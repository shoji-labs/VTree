using System.Management.Automation;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree.Tests;

/// <summary>The item list over PowerShell providers: leaf items, or a registry key's values, a viewport at a time.</summary>
public sealed class ProviderPSItemSourceTests : IDisposable
{
    private readonly Engine _engine = new();
    private readonly ProviderSpace _space = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-").FullName;

    public ProviderPSItemSourceTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "folder"));
        File.WriteAllText(Path.Combine(_dir, "b.log"), "12345");
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "1");
    }

    public void Dispose()
    {
        _space.Dispose();
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public Task Leaf_items_only_with_size_date_mode_and_drive_paths() => _engine.OnUiThreadAsync(async () =>
    {
        var model = new PSItemListModel(new ProviderPSItemSource(_engine.Session, _space));

        await model.LoadAsync(_dir);

        Assert.Equal(PSItemListState.Loaded, model.State);
        Assert.Equal(["a.txt", "b.log"], model.Entries.Select(e => e.Name));   // no container
        var b = model.Entries[1];
        Assert.Equal(Path.Combine(_dir, "b.log"), b.Path);
        Assert.Equal(5, b.Length);
        Assert.NotNull(b.Modified);
        Assert.False(string.IsNullOrEmpty(b.Attributes));                        // PowerShell's Mode
        if (!OperatingSystem.IsWindows())
        {
            Assert.Matches("^-[r-][w-][x-]", b.Attributes);                      // UnixMode there, not Windows' flags (-----)
        }
        Assert.IsType<FileInfo>(Assert.IsType<PSObject>(b.Data).BaseObject);
        Assert.Equal(6, model.Bytes);
    });

    [Fact]
    public Task A_viewport_is_the_items_after_IndexStart_up_to_Size_on_any_provider() => _engine.OnUiThreadAsync(async () =>
    {
        var (count, indexStart, size) = (12, 4, 3);
        var many = Directory.CreateDirectory(Path.Combine(_dir, "many")).FullName;
        foreach (var i in Enumerable.Range(0, count))
        {
            File.WriteAllText(Path.Combine(many, $"item{i:d2}.txt"), string.Empty);
        }

        IPSItemSource source = new ProviderPSItemSource(_engine.Session, _space);
        var all = await source.GetPSItemsAsync(many, CancellationToken.None);
        var viewport = await source.GetPSItemsAsync(many, indexStart, size, CancellationToken.None);
        var last = await source.GetPSItemsAsync(many, count - 1, size, CancellationToken.None);
        var environment = await source.GetPSItemsAsync(@"Env:\", 0, size, CancellationToken.None);

        Assert.Equal(all.Skip(indexStart).Take(size).Select(e => e.Name), viewport.Select(e => e.Name));
        Assert.Single(last); // fewer than asked: the end
        Assert.Equal(size, environment.Count); // the same query on another provider
    });

    [Fact]
    public Task Env_lists_its_variables_with_values() => _engine.OnUiThreadAsync(async () =>
    {
        Environment.SetEnvironmentVariable("PWRZTREE_TEST", "hello");
        try
        {
            var model = new PSItemListModel(new ProviderPSItemSource(_engine.Session, _space));

            await model.LoadAsync(@"Env:\");

            var entry = model.Entries.Single(e => e.Name == "PWRZTREE_TEST");
            Assert.Equal("hello", entry.Value);
            var ownPath = $"Env:{Path.DirectorySeparatorChar}PWRZTREE_TEST"; // PowerShell joins with the platform's separator
            Assert.Equal(ownPath, entry.Path); // its own path, not the drive's (PSChildName is empty there)
            Assert.Null(entry.Length);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PWRZTREE_TEST", null);
        }
    });

    [Fact]
    public Task A_registry_key_lists_its_values() => _engine.OnUiThreadAsync(async () =>
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // only Windows has the Registry provider
        }

        _engine.Run(@"New-Item -Path HKCU:\Software\PwrZTreeTest -Force | Out-Null; " +
            @"New-ItemProperty -Path HKCU:\Software\PwrZTreeTest -Name Answer -Value 42 -PropertyType DWord -Force | Out-Null; " +
            @"Set-Item -Path HKCU:\Software\PwrZTreeTest -Value 'default'");
        try
        {
            var model = new PSItemListModel(new ProviderPSItemSource(_engine.Session, _space));

            await model.LoadAsync(@"HKCU:\Software\PwrZTreeTest");

            Assert.Equal(["(default)", "Answer"], model.Entries.Select(e => e.Name));
            var answer = model.Entries.Single(e => e.Name == "Answer");
            Assert.Equal("42", answer.Value);
            Assert.Equal("DWord", answer.Attributes);
        }
        finally
        {
            _engine.Run(@"Remove-Item -Path HKCU:\Software\PwrZTreeTest -Recurse -Force");
        }
    });

    // The fallback's provider-generic rules, projected directly: what fills
    // the columns for an item that is no FileSystemInfo (an archive member,
    // a table) and what does not (a string's int Length).
    [Fact]
    public void A_provider_item_with_its_own_facts_fills_size_date_and_mode()
    {
        var stored = new DateTime(2026, 11, 25, 12, 0, 0);
        var member = PSObject.AsPSObject(new
        {
            PSChildName = "tool.exe",
            Length = 4096L,                       // a long: the member's bytes
            LastWriteTime = stored,
            Mode = "rwxr-xr-x",                   // the unix mode text PwrArchive's items carry
        });

        var entry = ProviderPSItemSource.Entry(member, "arcs:");

        Assert.Equal("tool.exe", entry.Name);
        Assert.Equal(Path.Combine("arcs:", "tool.exe"), entry.Path);
        Assert.Equal(4096L, entry.Length);
        Assert.Equal(stored, entry.Modified);
        Assert.Equal("rwxr-xr-x", entry.Attributes);
        Assert.Null(entry.Value);                 // the columns, not the value path
    }

    [Fact]
    public void An_int_length_is_not_a_size_and_the_item_keeps_the_value_path()
    {
        var item = PSObject.AsPSObject(new { PSChildName = "note", Length = 7, Value = "seven" }); // 7: characters, not bytes

        var entry = ProviderPSItemSource.Entry(item, "arcs:");

        Assert.Null(entry.Length);
        Assert.Equal("seven", entry.Value);
    }

    [Fact]
    public Task A_missing_folder_fails_visibly() => _engine.OnUiThreadAsync(async () =>
    {
        var model = new PSItemListModel(new ProviderPSItemSource(_engine.Session, _space));

        await model.LoadAsync(Path.Combine(_dir, "gone"));

        Assert.Equal(PSItemListState.Failed, model.State);
        Assert.NotNull(model.Error);
    });
}
