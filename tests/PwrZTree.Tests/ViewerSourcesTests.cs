using System.Text;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree.Tests;

/// <summary>What the viewer reads on each provider: a file's bytes, else the item's content or properties.</summary>
public sealed class ViewerSourcesTests : IDisposable
{
    private readonly Engine _engine = new();
    private readonly ProviderSpace _space = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-view-").FullName;

    public void Dispose()
    {
        _space.Dispose();
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private async Task<ViewerModel> ViewAsync(string container, string name)
    {
        var files = new PSItemListModel(new ProviderPSItemSource(_engine.Session, _space));
        await files.LoadAsync(container);
        var entry = files.Entries.Single(e => e.Name == name);
        var (source, notice) = await ViewerSources.OpenAsync(_engine.Session, _space, entry, 80);
        var model = new ViewerModel(source) { Notice = notice };
        await model.ResizeAsync(20, 80);
        await model.OpenAsync();
        return model;
    }

    [Fact]
    public Task A_file_is_read_in_place_and_a_reload_shows_what_was_written_since() => _engine.OnUiThreadAsync(async () =>
    {
        var path = Path.Combine(_dir, "app.log");
        File.WriteAllText(path, "started\n");
        using var model = await ViewAsync(_dir, "app.log");
        Assert.IsType<FileByteSource>(model.Source);
        Assert.Equal(["started"], model.Page.Select(r => r.Text));

        await using (var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) // the viewer holds it open meanwhile
        {
            await writer.WriteAsync(Encoding.UTF8.GetBytes("working\ndone\n"));
        }

        await model.ReloadAsync();
        Assert.Equal(["started", "working", "done"], model.Page.Select(r => r.Text));
    });

    [Fact]
    public Task An_environment_variable_is_its_value() => _engine.OnUiThreadAsync(async () =>
    {
        Environment.SetEnvironmentVariable("PWRZTREE_VIEW", "hello there");
        try
        {
            using var model = await ViewAsync(@"Env:\", "PWRZTREE_VIEW");

            Assert.True(model.Notice is null, model.Notice);
            Assert.Equal("hello there", model.Page[0].Text);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PWRZTREE_VIEW", null);
        }
    });

    [Fact]
    public Task A_registry_value_has_no_content_and_shows_its_properties() => _engine.OnUiThreadAsync(async () =>
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var key = $@"HKCU:\Software\PwrZTree.ViewerTest-{Guid.NewGuid():N}";
        _engine.Run($"New-Item -Path '{key}' -Force | Out-Null; New-ItemProperty -Path '{key}' -Name Answer -Value 42 -PropertyType DWord -Force | Out-Null");
        try
        {
            using var model = await ViewAsync(key, "Answer");

            var shown = string.Join(" | ", model.Page.Select(r => r.Text)) + $" (notice: {model.Notice}; message: {model.Message})";
            Assert.True(model.Page.Any(r => r.Text.StartsWith("Value", StringComparison.Ordinal) && r.Text.TrimEnd().EndsWith("42", StringComparison.Ordinal)), shown);
            Assert.True(model.Page.Any(r => r.Text.Contains("DWord", StringComparison.Ordinal)), shown);
        }
        finally
        {
            _engine.Run($"Remove-Item -Path '{key}' -Recurse -Force");
        }
    });
}
