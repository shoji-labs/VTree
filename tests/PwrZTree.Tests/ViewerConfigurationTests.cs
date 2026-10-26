namespace PwrZTree.Tests;

/// <summary>
/// Which viewer opens which file is configuration: Viewers.psd1 at every
/// level, merged entry by entry, and plug-in modules' manifests.
/// </summary>
public sealed class ViewerConfigurationTests : IDisposable
{
    private const string FileName = ViewerConfiguration.FileName;
    private const string Json = "Json";
    private const string Csv = "Csv";
    private const string Sqlite = "Sqlite";
    private const string Mine = "Mine";
    private const string ModuleLevel = "Module";
    private const string UserLevel = "CurrentUser";
    private const string PluginLevel = "Plugin";

    private readonly Engine _engine = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-config-").FullName;

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    // The user's level is next to their profile: (Split-Path $PROFILE.CurrentUserAllHosts)\PwrZTree.
    private string UserFolder()
    {
        var profile = Path.Combine(_dir, "profile", "profile.ps1");
        _engine.Run($"$global:PROFILE = [pscustomobject]@{{ CurrentUserAllHosts = '{profile}' }}");
        var folder = Path.Combine(_dir, "profile", "PwrZTree");
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public void The_module_level_opens_JSON_XML_CSV_and_through_PwrSqlite_databases()
    {
        var viewers = new ViewerConfiguration(_engine.Session).Load();

        string[] shipped = [Json, "Xml", Csv, "Tsv", Sqlite];
        Assert.Equal(shipped, viewers.Select(v => v.Name));
        Assert.All(viewers, v => Assert.Equal(ModuleLevel, v.Level));
        var sqlite = viewers.Single(v => v.Name == Sqlite);
        Assert.Equal(ViewerShow.Drive, sqlite.Show);
        Assert.Contains("Test-SqliteDatabase", sqlite.Requires);   // PwrSqlite is named in the configuration, not in the code
        Assert.Equal(ViewerShow.Grid, viewers.Single(v => v.Name == Csv).Show);
    }

    [Fact]
    public void The_users_level_replaces_removes_and_adds_entries_by_name()
    {
        var folder = UserFolder();
        var userFile = Path.Combine(folder, FileName);
        var semicolons = "Import-Csv -LiteralPath $Path -Delimiter ';'";
        File.WriteAllText(userFile, $$"""
            @{
                Viewers = @(
                    @{ Name = '{{Csv}}'; Extensions = '.csv'; Show = 'Grid'; Records = '{{semicolons.Replace("'", "''", StringComparison.Ordinal)}}' }
                    @{ Name = '{{Sqlite}}'; Remove = $true }
                    @{ Name = '{{Mine}}'; Extensions = '.mine'; Show = 'Tree'; Records = 'Get-Content -LiteralPath $Path | ConvertFrom-Json' }
                )
            }
            """);

        var viewers = new ViewerConfiguration(_engine.Session).Load();

        var csv = viewers.Single(v => v.Name == Csv);
        Assert.Equal(semicolons, csv.Records);
        Assert.Equal(UserLevel, csv.Level);
        Assert.Equal(userFile, csv.Path);
        Assert.DoesNotContain(viewers, v => v.Name == Sqlite);
        Assert.Equal(Mine, viewers[^1].Name);                                  // a new name comes last
        var csvPlace = 2;
        Assert.Equal(csv, viewers[csvPlace]);                                  // a replaced one keeps its place
    }

    [Fact]
    public void A_file_with_code_in_it_is_skipped_and_said_and_the_other_levels_apply()
    {
        var folder = UserFolder();
        File.WriteAllText(Path.Combine(folder, FileName), "@{ Viewers = @(@{ Name = (Get-Date) }) }");
        var configuration = new ViewerConfiguration(_engine.Session);

        var viewers = configuration.Load();

        var problem = Assert.Single(configuration.Problems);
        Assert.Contains("only data is allowed", problem, StringComparison.Ordinal);
        Assert.Contains(viewers, v => v.Name == Json);
    }

    [Fact]
    public void A_plug_in_module_declares_its_viewers_in_its_manifest()
    {
        var plugin = Path.Combine(_dir, "ImageView");
        Directory.CreateDirectory(plugin);
        var manifest = Path.Combine(plugin, "ImageView.psd1");
        var image = "Image";
        File.WriteAllText(manifest, $$"""
            @{
                ModuleVersion = '1.0'
                PrivateData = @{ PwrZTree = @{ Viewers = @(@{ Name = '{{image}}'; Extensions = '.png'; Show = 'Tree'; Records = 'Get-Item -LiteralPath $Path' }) } }
            }
            """);
        _engine.Run($"Import-Module '{manifest}'");

        var viewers = new ViewerConfiguration(_engine.Session).Load();

        var declared = viewers.Single(v => v.Name == image);
        Assert.Equal(PluginLevel, declared.Level);
        Assert.Equal(manifest, declared.Path);
    }
}
