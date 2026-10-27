using System.Management.Automation;
using PwrZTree.Widgets;

namespace PwrZTree.Tests;

/// <summary>The file window over PowerShell providers: leaf items, or a registry key's values.</summary>
public sealed class ProviderFileSourceTests : IDisposable
{
    private readonly Engine _engine = new();
    private readonly ProviderSpace _space = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-").FullName;

    public ProviderFileSourceTests()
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
    public Task Files_only_with_size_date_mode_and_drive_paths() => _engine.OnUiThreadAsync(async () =>
    {
        var model = new FileListModel(new ProviderFileSource(_engine.Session, _space));

        await model.LoadAsync(_dir);

        Assert.Equal(FileListState.Loaded, model.State);
        Assert.Equal(["a.txt", "b.log"], model.Entries.Select(e => e.Name));   // no folder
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
    public Task Env_lists_its_variables_with_values() => _engine.OnUiThreadAsync(async () =>
    {
        Environment.SetEnvironmentVariable("PWRZTREE_TEST", "hello");
        try
        {
            var model = new FileListModel(new ProviderFileSource(_engine.Session, _space));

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
            var model = new FileListModel(new ProviderFileSource(_engine.Session, _space));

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

    [Fact]
    public Task A_missing_folder_fails_visibly() => _engine.OnUiThreadAsync(async () =>
    {
        var model = new FileListModel(new ProviderFileSource(_engine.Session, _space));

        await model.LoadAsync(Path.Combine(_dir, "gone"));

        Assert.Equal(FileListState.Failed, model.State);
        Assert.NotNull(model.Error);
    });
}
