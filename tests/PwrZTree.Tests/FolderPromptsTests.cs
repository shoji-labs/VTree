using ShojiTty.Terminal;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree.Tests;

/// <summary>
/// Folder decorations from the user's prompt function, rendered off the UI
/// thread: pushd, prompt, popd in a space of their own, and only what
/// differs from the parent.
/// </summary>
public sealed class FolderPromptsTests : IDisposable
{
    // A prompt shaped like oh-my-posh's: segments separated by SGR 0 (user,
    // path, a branch when a .branch file is above, time), powerline-style
    // separators coloured by their neighbours, and a second line.
    private const string Prompt = """
        function global:prompt {
            $e = [char]27
            $branch = $null
            for ($d = Get-Item -LiteralPath $PWD.Path; $d; $d = $d.Parent) {
                $file = Join-Path $d.FullName '.branch'
                if (Test-Path -LiteralPath $file) { $branch = (Get-Content -LiteralPath $file).Trim(); break }
            }
            $global:LASTEXITCODE = 99
            $global:promptThread = [Environment]::CurrentManagedThreadId
            $text = "$e[0m$e[44m user $e[0m$e[45m$($PWD.Path) "
            if ($branch) { $text += "$e[0m$e[43;35m>$e[0m$e[43m $branch $e[0m$e[42;33m>" } else { $text += "$e[0m$e[42;35m>" }
            $text + "$e[0m$e[42m 3ms $e[0m`n> "
        }
        """;

    private const string Repo = "repo";
    private const string Src = "src";
    private const string Plain = "plain";
    private const string Inner = "inner";
    private const string Main = "main";
    private const string Feature = "feature";
    private const string BranchFile = ".branch";

    private readonly Engine _engine = new();
    private readonly ProviderSpace _space = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-").FullName;
    private ConsoleSpace? _promptSpace;

    public FolderPromptsTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, Plain, Inner));
        Directory.CreateDirectory(Path.Combine(_dir, Repo, Src));
        File.WriteAllText(Path.Combine(_dir, Repo, BranchFile), Main);
    }

    public void Dispose()
    {
        _promptSpace?.Dispose();
        _space.Dispose();
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    // The prompts' space, as the session makes it but without a profile: the prompt is defined there.
    private FolderPrompts NewPrompts(string prompt = Prompt) => new(_engine.Session, () =>
    {
        _promptSpace = ConsoleSpace.Start(_engine.Session, tags: null, loadProfile: false);
        _promptSpace.Post(session => session.InvokeCommand.InvokeScript(prompt));
        return _promptSpace;
    });

    private Task<T> InPromptSpace<T>(string script) =>
        _promptSpace!.InvokeAsync(session => (T)session.InvokeCommand.InvokeScript(script)[0].BaseObject);

    private async Task<TreeModel> TreeAsync()
    {
        var source = new ProviderTreeSource(_engine.Session, _space);
        var model = new TreeModel(source, source.ItemFor(_dir));
        await model.LogBranchAsync(model.Root);
        return model;
    }

    private static async Task<Dictionary<string, string?>> DecorateAsync(TreeModel model, FolderPrompts prompts)
    {
        foreach (var node in model.Rows)
        {
            prompts.DecorationFor(node);
        }

        await prompts.RenderPendingAsync();
        return model.Rows.ToDictionary(n => n.Item.Name, n => prompts.DecorationFor(n)?.PlainText);
    }

    [Fact]
    public Task Only_a_repository_root_shows_what_its_prompt_adds() => _engine.OnUiThreadAsync(async () =>
    {
        var model = await TreeAsync();
        using var prompts = NewPrompts();

        var decorations = await DecorateAsync(model, prompts);

        Assert.Equal($"> {Main} ", decorations[Repo]);   // arrow in, branch; no path, user, time or arrow out
        Assert.Null(decorations[Src]);                   // the same branch as its parent
        Assert.Null(decorations[Plain]);
        Assert.Null(decorations[Inner]);
        Assert.Null(decorations[model.Root.Item.Name]);  // the root has no parent to differ from
        Assert.Equal(0, prompts.Pending);
    });

    [Fact]
    public Task The_prompt_never_runs_on_the_ui_thread() => _engine.OnUiThreadAsync(async () =>
    {
        var model = await TreeAsync();
        using var prompts = NewPrompts();
        var uiThread = Environment.CurrentManagedThreadId;
        var rendered = 0;
        prompts.Rendered += (s, e) => rendered++;

        await DecorateAsync(model, prompts);

        Assert.NotEqual(uiThread, await InPromptSpace<int>("$global:promptThread"));
        Assert.True(rendered > 0);
        Assert.Equal(uiThread, Environment.CurrentManagedThreadId); // the cache is filled back on the UI thread
    });

    [Fact]
    public Task Drawing_never_renders_it_only_queues() => _engine.OnUiThreadAsync(async () =>
    {
        var model = await TreeAsync();
        using var prompts = NewPrompts();
        var repo = model.Rows.Single(n => n.Item.Name == Repo);

        Assert.Null(prompts.DecorationFor(repo));
        Assert.Null(prompts.DecorationFor(repo));
        var repoAndParent = 2;
        Assert.Equal(repoAndParent, prompts.Pending);   // once each
        Assert.False(prompts.IsRendering);
    });

    [Fact]
    public Task Rendering_leaves_both_sessions_as_they_were() => _engine.OnUiThreadAsync(async () =>
    {
        var usersPlace = _engine.Invoke<string>("$PWD.Path");
        using var prompts = NewPrompts();
        await prompts.RenderAsync(_dir); // the space is there
        var exitCode = 7;
        await InPromptSpace<object>($"$global:moves = 0; $ExecutionContext.InvokeCommand.LocationChangedAction = {{ $global:moves++ }}; " +
            $"Set-Location -LiteralPath '{Path.Combine(_dir, Plain)}'; $global:moves = 0; $global:LASTEXITCODE = {exitCode}; 0");

        var (text, error) = await prompts.RenderAsync(Path.Combine(_dir, Repo, Src));

        Assert.Null(error);
        Assert.Contains($" {Main} ", text.PlainText, StringComparison.Ordinal);
        Assert.DoesNotContain(">", text.PlainText[^3..], StringComparison.Ordinal); // the second line is gone
        Assert.Equal(Path.Combine(_dir, Plain), await InPromptSpace<string>("$PWD.Path"));
        Assert.Equal(exitCode, await InPromptSpace<int>("$global:LASTEXITCODE"));
        Assert.Equal(0, await InPromptSpace<int>("$global:moves"));   // location hooks did not see the visit
        Assert.True(await InPromptSpace<bool>("$null -ne $ExecutionContext.InvokeCommand.LocationChangedAction")); // the hook is back
        Assert.Equal(usersPlace, _engine.Invoke<string>("$PWD.Path")); // the user's session is never touched
    });

    [Fact]
    public Task A_folder_on_a_drive_the_user_made_renders_too() => _engine.OnUiThreadAsync(async () =>
    {
        var drive = "PromptDemo";
        _engine.Run($"New-PSDrive -Name {drive} -PSProvider FileSystem -Root '{_dir}' -Scope Global | Out-Null");
        using var prompts = NewPrompts();

        var (text, error) = await prompts.RenderAsync($@"{drive}:\{Repo}");

        Assert.Null(error); // the drive was mirrored into the prompts' space
        Assert.Contains($" {Main} ", text.PlainText, StringComparison.Ordinal);
    });

    [Fact]
    public Task A_Write_Host_prompt_is_captured() => _engine.OnUiThreadAsync(async () =>
    {
        using var prompts = NewPrompts("function global:prompt { Write-Host -NoNewline -ForegroundColor Green \"[$(Split-Path -Leaf $PWD)]\"; Write-Host ' git:dev'; ' ' }");

        var (text, _) = await prompts.RenderAsync(Path.Combine(_dir, Plain));

        Assert.Equal($"[{Plain}] git:dev", text.PlainText); // up to the first line break
    });

    [Fact]
    public Task A_failing_prompt_is_reported_and_decorates_nothing() => _engine.OnUiThreadAsync(async () =>
    {
        var model = await TreeAsync();
        using var prompts = NewPrompts("function global:prompt { throw 'broken prompt' }");
        string? failed = null;
        prompts.Failed += (_, e) => failed = e.Path;

        var decorations = await DecorateAsync(model, prompts);

        Assert.All(decorations.Values, Assert.Null);
        Assert.NotNull(failed);
    });

    [Fact]
    public Task Invalidating_a_folder_renders_it_and_its_ancestors_again() => _engine.OnUiThreadAsync(async () =>
    {
        var model = await TreeAsync();
        using var prompts = NewPrompts();
        await DecorateAsync(model, prompts);
        File.WriteAllText(Path.Combine(_dir, Repo, BranchFile), Feature);
        var src = model.Rows.Single(n => n.Item.Name == Src);

        prompts.Invalidate(src);
        var decorations = await DecorateAsync(model, prompts);

        Assert.Equal($"> {Feature} ", decorations[Repo]);
    });

    [Fact]
    public void Difference_keeps_separators_only_before_kept_segments()
    {
        static ForeignText Text(string s) => ForeignText.FromVt(s.Replace("^", "\u001b[", StringComparison.Ordinal));
        var parent = Text("^0m^44m user ^0m^45mX:\\a ^0m^42;35m>^0m^42m 3ms ^0m");
        var folder = Text("^0m^44m user ^0m^45mX:\\a\\repo ^0m^43;35m>^0m^43m main ^0m^42;33m>^0m^42m 3ms ^0m");

        Assert.Equal($"> {Main} ", FolderPrompts.Difference(folder, parent, Repo).PlainText);
        Assert.True(FolderPrompts.Difference(parent, parent, "a").IsBlank);

        // pwsh's own prompt is one segment, the path: nothing to show.
        Assert.True(FolderPrompts.Difference(Text("PS X:\\a\\repo> "), Text("PS X:\\a> "), Repo).IsBlank);
        Assert.True(FolderPrompts.Difference(Text("~/src/My (x86) $ "), Text("~/src $ "), "My (x86)").IsBlank);
    }
}
