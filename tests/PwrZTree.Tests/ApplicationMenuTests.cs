namespace PwrZTree.Tests;

/// <summary>The F9 Application Menu as configuration: Menu.psd1 at every level.</summary>
public sealed class ApplicationMenuTests : IDisposable
{
    private const string Git = "Git";
    private const string Mine = "Mine";
    private const string OpenItem = "Open in the system's file browser";

    private readonly Engine _engine = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-menu-").FullName;

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void The_module_level_has_a_menu_of_folders_and_commands()
    {
        var problems = new List<string>();

        var items = ApplicationMenu.Load(_engine.Session, problems);

        Assert.Empty(problems);
        Assert.Contains(items, i => i.Name == OpenItem && i.Script is not null);
        var git = items.Single(i => i.Name == Git);
        Assert.Null(git.Script);
        Assert.NotEmpty(git.Items);
    }

    [Fact]
    public void The_users_level_replaces_removes_and_adds_top_items()
    {
        var profile = Path.Combine(_dir, "profile.ps1");
        _engine.Run($"$global:PROFILE = [pscustomobject]@{{ CurrentUserAllHosts = '{profile}' }}");
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "PwrZTree")).FullName;
        var myGit = "git -C $Directory status --short";
        File.WriteAllText(Path.Combine(folder, ApplicationMenu.FileName), $$"""
            @{
                Items = @(
                    @{ Name = '{{Git}}'; Script = '{{myGit}}' }
                    @{ Name = '{{OpenItem.Replace("'", "''", StringComparison.Ordinal)}}'; Remove = $true }
                    @{ Name = '{{Mine}}'; Items = @( @{ Name = 'Echo'; Script = 'Write-Output $Path' } ) }
                )
            }
            """);
        var problems = new List<string>();

        var items = ApplicationMenu.Load(_engine.Session, problems);

        Assert.Empty(problems);
        Assert.Equal(myGit, items.Single(i => i.Name == Git).Script);   // replaced, in its place
        Assert.DoesNotContain(items, i => i.Name == OpenItem);
        Assert.Equal(Mine, items[^1].Name);
        Assert.Equal("CurrentUser", items[^1].Level);
    }
}
