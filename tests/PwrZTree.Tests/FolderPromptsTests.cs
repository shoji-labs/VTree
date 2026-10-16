using PwrZTree.Terminal;
using PwrZTree.Widgets;

namespace PwrZTree.Tests;

/// <summary>Folder decorations from the user's prompt function: pushd, prompt, popd, and only what differs from the parent.</summary>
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
            $text = "$e[0m$e[44m user $e[0m$e[45m$($PWD.Path) "
            if ($branch) { $text += "$e[0m$e[43;35m>$e[0m$e[43m $branch $e[0m$e[42;33m>" } else { $text += "$e[0m$e[42;35m>" }
            $text + "$e[0m$e[42m 3ms $e[0m`n> "
        }
        """;

    private readonly Engine _engine = new();
    private readonly ProviderSpace _space = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-").FullName;

    public FolderPromptsTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "plain", "inner"));
        Directory.CreateDirectory(Path.Combine(_dir, "repo", "src"));
        File.WriteAllText(Path.Combine(_dir, "repo", ".branch"), "main");
        _engine.Run(Prompt);
    }

    public void Dispose()
    {
        _space.Dispose();
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private async Task<TreeModel> TreeAsync()
    {
        var source = new ProviderTreeSource(_engine.Session, _space);
        var model = new TreeModel(source, source.ItemFor(_dir));
        await model.LogBranchAsync(model.Root);
        return model;
    }

    private static Dictionary<string, string?> Decorate(TreeModel model, FolderPrompts prompts)
    {
        foreach (var node in model.Rows)
        {
            prompts.DecorationFor(node);
        }

        while (prompts.RenderNext())
        {
        }

        return model.Rows.ToDictionary(n => n.Item.Name, n => prompts.DecorationFor(n)?.PlainText);
    }

    [Fact]
    public Task Only_a_repository_root_shows_what_its_prompt_adds() => _engine.OnUiThreadAsync(async () =>
    {
        var model = await TreeAsync();
        var prompts = new FolderPrompts(_engine.Session);

        var decorations = Decorate(model, prompts);

        Assert.Equal("> main ", decorations["repo"]);   // arrow in, branch; no path, user, time or arrow out
        Assert.Null(decorations["src"]);                // the same branch as its parent
        Assert.Null(decorations["plain"]);
        Assert.Null(decorations["inner"]);
        Assert.Null(decorations[model.Root.Item.Name]);  // the root has no parent to differ from
        Assert.Equal(0, prompts.Pending);
    });

    [Fact]
    public Task Drawing_never_renders_it_only_queues() => _engine.OnUiThreadAsync(async () =>
    {
        var model = await TreeAsync();
        var prompts = new FolderPrompts(_engine.Session);
        var repo = model.Rows.Single(n => n.Item.Name == "repo");

        Assert.Null(prompts.DecorationFor(repo));
        Assert.Null(prompts.DecorationFor(repo));
        Assert.Equal(2, prompts.Pending);              // repo and its parent, once each
    });

    [Fact]
    public Task Rendering_leaves_the_session_as_it_was() => _engine.OnUiThreadAsync(() =>
    {
        _engine.Run("$global:moves = 0; $ExecutionContext.InvokeCommand.LocationChangedAction = { $global:moves++ }; " +
            $"Set-Location -LiteralPath '{_dir}'; Push-Location -LiteralPath '{Path.Combine(_dir, "plain")}'; $global:moves = 0; $global:LASTEXITCODE = 7");
        var prompts = new FolderPrompts(_engine.Session);

        var text = prompts.Render(Path.Combine(_dir, "repo", "src"));

        Assert.Contains(" main ", text.PlainText, StringComparison.Ordinal);
        Assert.DoesNotContain(">", text.PlainText[^3..], StringComparison.Ordinal); // the second line is gone
        Assert.Equal(Path.Combine(_dir, "plain"), _engine.Invoke<string>("$PWD.Path"));
        Assert.Equal(_dir, _engine.Invoke<string>("(Get-Location -Stack).Peek().Path"));
        Assert.Equal(7, _engine.Invoke<int>("$global:LASTEXITCODE"));
        Assert.Equal(0, _engine.Invoke<int>("$global:moves"));   // location hooks did not see the visit
        Assert.True(_engine.Invoke<bool>("$null -ne $ExecutionContext.InvokeCommand.LocationChangedAction")); // the hook is back
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_Write_Host_prompt_is_captured() => _engine.OnUiThreadAsync(() =>
    {
        _engine.Run("function global:prompt { Write-Host -NoNewline -ForegroundColor Green \"[$(Split-Path -Leaf $PWD)]\"; Write-Host ' git:dev'; ' ' }");
        var prompts = new FolderPrompts(_engine.Session);

        var text = prompts.Render(Path.Combine(_dir, "plain"));

        Assert.Equal("[plain] git:dev", text.PlainText); // up to the first line break
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_failing_prompt_is_reported_and_decorates_nothing() => _engine.OnUiThreadAsync(() =>
    {
        _engine.Run("function global:prompt { throw 'broken prompt' }");
        var prompts = new FolderPrompts(_engine.Session);
        string? failed = null;
        prompts.Failed += (_, e) => failed = e.Path;
        var before = _engine.Invoke<string>("$PWD.Path");

        var text = prompts.Render(_dir);

        Assert.True(text.IsBlank);
        Assert.Equal(_dir, failed);
        Assert.Equal(before, _engine.Invoke<string>("$PWD.Path"));       // Pop-Location ran anyway
        return Task.CompletedTask;
    });

    [Fact]
    public Task Invalidating_a_folder_renders_it_and_its_ancestors_again() => _engine.OnUiThreadAsync(async () =>
    {
        var model = await TreeAsync();
        var prompts = new FolderPrompts(_engine.Session);
        Decorate(model, prompts);
        File.WriteAllText(Path.Combine(_dir, "repo", ".branch"), "feature");
        var src = model.Rows.Single(n => n.Item.Name == "src");

        prompts.Invalidate(src);
        var decorations = Decorate(model, prompts);

        Assert.Equal("> feature ", decorations["repo"]);
    });

    [Fact]
    public void Difference_keeps_separators_only_before_kept_segments()
    {
        static ForeignText Text(string s) => ForeignText.FromVt(s.Replace("^", "\u001b[", StringComparison.Ordinal));
        var parent = Text("^0m^44m user ^0m^45mX:\\a ^0m^42;35m>^0m^42m 3ms ^0m");
        var folder = Text("^0m^44m user ^0m^45mX:\\a\\repo ^0m^43;35m>^0m^43m main ^0m^42;33m>^0m^42m 3ms ^0m");

        Assert.Equal("> main ", FolderPrompts.Difference(folder, parent, "repo").PlainText);
        Assert.True(FolderPrompts.Difference(parent, parent, "a").IsBlank);

        // pwsh's own prompt is one segment, the path: nothing to show.
        Assert.True(FolderPrompts.Difference(Text("PS X:\\a\\repo> "), Text("PS X:\\a> "), "repo").IsBlank);
        Assert.True(FolderPrompts.Difference(Text("~/src/My (x86) $ "), Text("~/src $ "), "My (x86)").IsBlank);
    }
}
