using System.Management.Automation;
using System.Management.Automation.Runspaces;
using ShojiTty.Terminal;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree.Tests;

/// <summary>
/// A real runspace, used from the test thread as the module will use it from
/// the pipeline (UI) thread.
/// </summary>
public sealed class Engine : IDisposable
{
    private readonly Runspace? _previous = Runspace.DefaultRunspace;
    private UiThread? _ui;

    public Engine()
    {
        // Bypass, so format files the tests write load on Windows runners,
        // whose default policy (Restricted) refuses them as scripts.
        var state = InitialSessionState.CreateDefault2();
        if (OperatingSystem.IsWindows())
        {
            state.ExecutionPolicy = Microsoft.PowerShell.ExecutionPolicy.Bypass; // Linux and macOS have no policy: setting one throws
        }
        Runspace = RunspaceFactory.CreateRunspace(state);
        Runspace.Open();
        Runspace.DefaultRunspace = Runspace;
        Session = Invoke<SessionState>("$ExecutionContext.SessionState");
    }

    /// <summary>
    /// Runs <paramref name="test"/> on a UI thread that owns the runspace, as
    /// in the module: after an await, work resumes there, never on a pool
    /// thread (where the runspace's script blocks cannot run).
    /// </summary>
    public Task OnUiThreadAsync(Func<Task> test) =>
        Ui.InvokeAsync(() =>
        {
            Runspace.DefaultRunspace = Runspace;
            return test();
        }).Unwrap();

    /// <summary>The UI thread the tests run on (started on first use).</summary>
    public UiThread Ui => _ui ??= UiThread.Start("Engine UI");

    public Runspace Runspace { get; }

    public SessionState Session { get; }

    public T Invoke<T>(string script)
    {
        using var ps = PowerShell.Create();
        ps.Runspace = Runspace;
        var result = ps.AddScript(script).Invoke();
        if (ps.HadErrors)
        {
            throw new InvalidOperationException(string.Join("; ", ps.Streams.Error));
        }

        return (T)result.Single().BaseObject;
    }

    public void Run(string script)
    {
        using var ps = PowerShell.Create();
        ps.Runspace = Runspace;
        ps.AddScript(script).Invoke();
        if (ps.HadErrors)
        {
            throw new InvalidOperationException(string.Join("; ", ps.Streams.Error));
        }
    }

    public void Dispose()
    {
        _ui?.Exit();
        Runspace.DefaultRunspace = _previous;
        Runspace.Dispose();
    }
}

/// <summary>The tree over PowerShell providers, and $PWD following the cursor.</summary>
public sealed class ProviderTreeTests : IDisposable
{
    private readonly Engine _engine = new();
    private readonly ProviderSpace _space = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-").FullName;

    public ProviderTreeTests()
    {
        foreach (var d in new[] { "src/core", "src/ui", "archive/2024", "docs" })
        {
            Directory.CreateDirectory(Path.Combine(_dir, d));
        }

        File.WriteAllText(Path.Combine(_dir, "readme.txt"), "not a container");
    }

    public void Dispose()
    {
        _space.Dispose();
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private (TreeModel Model, ProviderTreeSource Source) ModelAt(string path)
    {
        var source = new ProviderTreeSource(_engine.Session, _space);
        return (new TreeModel(source, source.ItemFor(path)), source);
    }

    [Fact]
    public Task FileSystem_containers_only_sorted_with_drive_paths() => _engine.OnUiThreadAsync(async () =>
    {
            var (model, _) = ModelAt(_dir);
            await model.LogBranchAsync(model.Root);

            Assert.Equal(["archive", "docs", "src"], model.Root.Children.Select(c => c.Item.Name));
            var core = model.Rows.Single(r => r.Item.Name == "core");
            Assert.Equal(Path.Combine(_dir, "src", "core"), core.Item.Path);
            Assert.DoesNotContain("::", core.Item.Path, StringComparison.Ordinal); // not provider-qualified
            Assert.IsType<PSObject>(core.Item.Data);
    });

    [Fact]
    public Task Hidden_folders_are_listed_so_PWD_can_be_in_one() => _engine.OnUiThreadAsync(async () =>
    {
        // Entering from under AppData moved $PWD to the nearest visible folder.
        var hidden = Directory.CreateDirectory(Path.Combine(_dir, ".hidden", "inside"));
        hidden.Parent!.Attributes |= FileAttributes.Hidden; // the dot is enough on Unix
        var (model, _) = ModelAt(_dir);

        var reached = await model.RevealAsync(hidden.FullName, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(hidden.FullName, reached.Item.Path);
    });

    [Fact]
    public Task A_PSDrive_shows_drive_qualified_paths() => _engine.OnUiThreadAsync(async () =>
    {
            _engine.Run($"New-PSDrive -Name ZT -PSProvider FileSystem -Root '{_dir}' | Out-Null");
            var (model, _) = ModelAt("ZT:\\");
            await model.LogAsync(model.Root);

            // The provider's own separator: ZT:\ on Windows, ZT:/ on Unix.
            var sep = Path.DirectorySeparatorChar;
            Assert.Equal($"ZT:{sep}", model.Root.Item.Name);
            Assert.Equal($"ZT:{sep}src", model.Root.Children.Single(c => c.Item.Name == "src").Item.Path);
    });

    [Fact]
    public Task A_grafted_drive_is_a_container_under_another_drives_folder() => _engine.OnUiThreadAsync(GraftAsync);

    // An archive opened in the tree: its drive's root is a child of the
    // folder its file is in, named after the file, until the graft is removed.
    private async Task GraftAsync()
    {
        const string fileName = "pack.zip";   // the name the grafted container shows
        const string inside = "2024";         // the one container under the grafted drive's root
        var sep = Path.DirectorySeparatorChar;
        var graftRoot = $"ZA:{sep}";
        var hostPath = Path.Combine(_dir, "docs");
        _engine.Run($"New-PSDrive -Name ZA -PSProvider FileSystem -Root '{Path.Combine(_dir, "archive")}' | Out-Null");
        var (model, source) = ModelAt(_dir);
        source.AddGraft(hostPath, new TreeItem(fileName, graftRoot));

        await model.LogBranchAsync(model.Root);

        var host = model.Root.Children.Single(IsDocs);
        var graft = Assert.Single(host.Children);
        Assert.Equal(fileName, graft.Item.Name);
        Assert.Equal(graftRoot, graft.Item.Path);
        Assert.True(source.IsGraft(graftRoot));
        var child = Assert.Single(graft.Children);
        Assert.Equal(graftRoot + inside, child.Item.Path);   // read at its own drive's path
        Assert.Same(child, await model.RevealAsync(graftRoot + inside, StringComparison.OrdinalIgnoreCase));

        Assert.True(source.RemoveGraft(graftRoot));
        await model.RefreshAsync(host);

        Assert.Empty(host.Children);
    }

    private static bool IsDocs(TreeNode node) => node.Item.Name == "docs";

    [Fact]
    public Task A_drive_whose_root_changed_is_mirrored_again() => _engine.OnUiThreadAsync(async () =>
    {
            _engine.Run($"New-PSDrive -Name ZT -PSProvider FileSystem -Root '{Path.Combine(_dir, "src")}' | Out-Null");
            var (model, _) = ModelAt("ZT:\\");
            await model.LogAsync(model.Root);
            Assert.Equal(["core", "ui"], model.Root.Children.Select(c => c.Item.Name));

            _engine.Run($"Remove-PSDrive ZT; New-PSDrive -Name ZT -PSProvider FileSystem -Root '{Path.Combine(_dir, "archive")}' | Out-Null");
            await model.LogAsync(model.Root);

            Assert.Equal(["2024"], model.Root.Children.Select(c => c.Item.Name));
    });

    [Fact]
    public Task Env_is_a_flat_drive() => _engine.OnUiThreadAsync(async () =>
    {
            var (model, _) = ModelAt("Env:\\");
            await model.LogAsync(model.Root);

            Assert.Equal(NodeState.Logged, model.Root.State);
            Assert.Empty(model.Root.Children);                 // variables are items, not containers
    });

    [Fact]
    public Task Registry_keys_are_containers_on_windows() => _engine.OnUiThreadAsync(async () =>
    {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            var key = $"HKCU:\\Software\\PwrZTreeTests-{Guid.NewGuid():N}";
            _engine.Run($"New-Item -Path '{key}\\beta\\inner' -Force | Out-Null; New-Item -Path '{key}\\alpha' -Force | Out-Null; " +
                $"New-ItemProperty -Path '{key}' -Name value -Value 1 | Out-Null");
            try
            {
                var (model, _) = ModelAt(key);
                await model.LogBranchAsync(model.Root);

                // Keys are containers; values are properties, not children.
                Assert.Equal(["alpha", "beta"], model.Root.Children.Select(c => c.Item.Name));
                Assert.Equal($"{key}\\beta\\inner", model.Rows.Single(r => r.Item.Name == "inner").Item.Path);
            }
            finally
            {
                _engine.Run($"Remove-Item -Path '{key}' -Recurse -Force");
            }
    });

    [Fact]
    public Task A_missing_container_is_an_error_on_the_node() => _engine.OnUiThreadAsync(async () =>
    {
            var (model, _) = ModelAt(_dir);
            await model.LogAsync(model.Root);
            var docs = model.Root.Children.Single(c => c.Item.Name == "docs");
            Directory.Delete(Path.Combine(_dir, "docs"));

            await model.LogAsync(docs);

            Assert.NotNull(docs.Error);
            Assert.Equal(NodeState.Unlogged, docs.State);
    });

    [Fact]
    public Task PWD_follows_the_cursor_and_fires_location_hooks() => _engine.OnUiThreadAsync(async () =>
    {
            _engine.Run("$global:moves = [System.Collections.Generic.List[string]]::new(); " +
                "$ExecutionContext.InvokeCommand.LocationChangedAction = { $global:moves.Add($_.NewPath.Path) }");
            var (model, _) = ModelAt(_dir);
            await model.LogBranchAsync(model.Root);
            var view = new TreeView(model) { Bounds = new Rect(0, 0, 20, 40) };

            using var sync = new LocationSync(_engine.Session, view);
            Assert.Equal(_dir, _engine.Session.Path.CurrentLocation.Path);

            view.MoveTo(model.Rows.Single(r => r.Item.Name == "ui"));
            var ui = Path.Combine(_dir, "src", "ui");
            Assert.Equal(ui, _engine.Session.Path.CurrentLocation.Path);
            Assert.Equal(ui, _engine.Invoke<string>("$PWD.Path"));
            Assert.Contains(ui, _engine.Invoke<string>("$global:moves -join '|'").Split('|'));
    });

    [Fact]
    public Task A_location_that_cannot_be_set_is_reported_and_PWD_stays() => _engine.OnUiThreadAsync(async () =>
    {
            var (model, _) = ModelAt(_dir);
            await model.LogAsync(model.Root);
            var view = new TreeView(model) { Bounds = new Rect(0, 0, 20, 40) };
            using var sync = new LocationSync(_engine.Session, view);
            string? failed = null;
            sync.Failed += (_, e) => failed = e.Path;
            var docs = model.Root.Children.Single(c => c.Item.Name == "docs");
            Directory.Delete(docs.Item.Path);

            view.MoveTo(docs);

            Assert.Equal(docs.Item.Path, failed);
            Assert.Equal(_dir, _engine.Session.Path.CurrentLocation.Path);
    });
}
