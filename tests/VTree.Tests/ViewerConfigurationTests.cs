namespace VTree.Tests;

/// <summary>
/// Which viewer opens which file is configuration: Viewers.psd1 at every
/// level, merged entry by entry; a plug-in is a module an entry names.
/// </summary>
public sealed class ViewerConfigurationTests : IDisposable
{
    private const string FileName = ViewerConfiguration.FileName;
    private const string Json = "Json";
    private const string Csv = "Csv";
    private const string Sqlite = "Sqlite";
    private const string Archive = "Archive";
    private const string Mine = "Mine";
    private const string Image = "Image";
    private const string Svg = "Svg";
    private const string Video = "Video";
    private const string Heic = "Heic";
    private const string HeicFfmpeg = "HeicFfmpeg";

    // A 16 by 16 picture as macOS writes HEIC (sips).
    private const string TinyHeic = "AAAAJGZ0eXBoZWljAAAAAG1pZjFNaVBybWlhZk1pSEJoZWljAAABw21ldGEAAAAAAAAAIWhkbHIAAAAAAAAAAHBpY3QAAAAAAAAAAAAAAAAAAAAAJGRpbmYAAAAcZHJlZgAAAAAAAAABAAAADHVybCAAAAABAAAADnBpdG0AAAAAAAEAAAA4aWluZgAAAAAAAgAAABVpbmZlAgAAAAABAABodmMxAAAAABVpbmZlAgAAAQACAABFeGlmAAAAABppcmVmAAAAAAAAAA5jZHNjAAIAAQABAAAA5mlwcnAAAADFaXBjbwAAABNjb2xybmNseAACAAIABoAAAAAMY2xsaQDLAEAAAAAUaXNwZQAAAAAAAAAQAAAAEAAAAAlpcm90AAAAABBwaXhpAAAAAAMICAgAAABxaHZjQwEDcAAAALAAAAAAAB7wAPz9+PgAAAsDoAABABdAAQwB//8DcAAAAwCwAAADAAADAB5wJKEAAQAjQgEBA3AAAAMAsAAAAwAAAwAeoBQgQcCTDOIe5FlU3AgIGAKiAAEACUQBwGFyyERTZAAAABlpcG1hAAAAAAAAAAEAAQaBAgMFhoQAAAAsaWxvYwAAAABEAAACAAEAAAABAAACeQAAANMAAgAAAAEAAAH3AAAAggAAAAFtZGF0AAAAAAAAAWUAAAAGRXhpZgAATU0AKgAAAAgABAEaAAUAAAABAAAAPgEbAAUAAAABAAAARgEoAAMAAAABAAIAAIdpAAQAAAABAAAATgAAAAAAAABgAAAAAQAAAGAAAAABAAOgAQADAAAAAQABAACgAgAEAAAAAQAAABCgAwAEAAAAAQAAABAAAAAAAAAAzygBr6EWcA1BXTnRKjv/X3jSm8P0Xtm3GncESNVFbU3xkbnMSeqinuJTPx0qgBGthI4SfobKBM9zzziD5bJL4GJg9nC1KZaMZ7UvoqSAEXglt+nfWO+F2Y1zXBnm+eC3vH/T19Ii+WB1jOE2SPTPpJbUubx8ZfkJyL2RzwJHi8D0ObAVD74Vott/k4mAMBmZMaRehBuT/irLk5vkUAOAJDy1iXGlyigfp3W3qUfLfzF8f+VN4lNuFdkX6CyF70Vvr2Xv99ENwGxTMVHJ/MBTXA==";
    private const string ModuleLevel = "Module";
    private const string UserLevel = "CurrentUser";

    private readonly Engine _engine = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("vtree-config-").FullName;

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    // The user's level is next to their profile: (Split-Path $PROFILE.CurrentUserAllHosts)\VTree.
    private string UserFolder()
    {
        var profile = Path.Combine(_dir, "profile", "profile.ps1");
        _engine.Run($"$global:PROFILE = [pscustomobject]@{{ CurrentUserAllHosts = '{profile}' }}");
        var folder = Path.Combine(_dir, "profile", "VTree");
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public void The_module_level_opens_JSON_XML_CSV_databases_pictures_and_videos()
    {
        var viewers = new ViewerConfiguration(_engine.Session).Load();

        string[] shipped = [Json, "Xml", "MSBuild", "Yaml", "Markdown", Csv, "Tsv", Sqlite, Archive, Image, Heic, HeicFfmpeg, Svg, Video];
        Assert.Equal(shipped, viewers.Select(v => v.Name));
        Assert.All(viewers, v => Assert.Equal(ModuleLevel, v.Level));
        var sqlite = viewers.Single(v => v.Name == Sqlite);
        Assert.Equal(ViewerShow.Container, sqlite.Show);            // into the tree: no viewer opens
        Assert.Contains("Test-SqliteDatabase", sqlite.Requires);   // PwrSqlite is named in the configuration, not in the code
        var archive = viewers.Single(v => v.Name == Archive);      // PwrArchive mounts the same way
        Assert.Equal(ViewerShow.Container, archive.Show);
        Assert.Contains("Test-Archive", archive.Requires);
        Assert.Equal("Test-Archive -Path $Path", archive.Test);    // magic bytes, never the extension alone
        Assert.Contains(".zip", archive.Extensions);
        Assert.Equal(ViewerShow.Grid, viewers.Single(v => v.Name == Csv).Show);
        Assert.All(viewers.Where(v => v.Name is Image or Heic or HeicFfmpeg or Svg or Video), v => Assert.Equal(ViewerShow.Image, v.Show));
    }

    [Fact]
    public void Only_the_archive_viewer_mounts_a_drive_nothing_can_be_changed_on()
    {
        var viewers = new ViewerConfiguration(_engine.Session).Load();

        Assert.Equal([Archive], viewers.Where(v => v.ReadOnly).Select(v => v.Name));
    }

    [Fact]
    public void The_shipped_plug_ins_are_modules_next_to_the_configuration()
    {
        var viewers = new ViewerConfiguration(_engine.Session).Load();

        foreach (var plugin in viewers.Where(v => v.Name is Svg or Video or Heic or HeicFfmpeg))
        {
            Assert.True(File.Exists(plugin.Module), $"{plugin.Name}: {plugin.Module}");
        }
    }

    // Each HEIC entry whose converter this machine has (sips on macOS, ffmpeg
    // where installed) makes a picture of a real file; one without is not run.
    [Fact]
    public async Task A_HEIC_picture_is_converted_by_the_converter_the_machine_has()
    {
        const int width = 32, height = 32;
        var patience = TimeSpan.FromSeconds(60);
        var folder = Directory.CreateTempSubdirectory("vtree-heic-").FullName;
        try
        {
            var file = Path.Combine(folder, "tiny.heic");
            File.WriteAllBytes(file, Convert.FromBase64String(TinyHeic));
            var size = new PictureSize(width, height, ShojiTty.Terminal.Color.FromRgb(0, 0, 0));
            var entries = new ViewerConfiguration(_engine.Session).Load().Where(v => v.Name is Heic or HeicFfmpeg);
            foreach (var viewer in entries.Where(v => v.Requires.All(HasCommand)))
            {
                var pictures = new List<ShojiTty.Terminal.TerminalImage>();
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var frames = ImageFrames.Start(
                    new ImageRequest(viewer, file, size, Fps: 1),
                    (s, picture) => { lock (pictures) { pictures.Add(picture); } },
                    (s, e) => done.TrySetResult());
                await done.Task.WaitAsync(patience);

                Assert.True(frames.Error is null, $"{viewer.Name}: {frames.Error}");
                var made = Assert.Single(pictures);
                Assert.Equal((width, height), (made.Width, made.Height));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // Not Get-Command: a command it does not find marks the pipeline as failed even with -ErrorAction Ignore.
    private bool HasCommand(string name) =>
        _engine.Invoke<bool>($"[bool]$ExecutionContext.InvokeCommand.GetCommand('{name}', 'Application')");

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
        var csvPlace = 5;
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
    public void A_plug_in_is_named_by_the_configuration_the_parts_of_its_path_joined_from_its_folder_or_a_module_name()
    {
        var folder = UserFolder();
        var (plugins, script) = ("Plugins", "Mine.psm1");
        var named = "SomeInstalledModule";
        var other = "Other";
        File.WriteAllText(Path.Combine(folder, FileName), $$"""
            @{
                Viewers = @(
                    @{ Name = '{{Mine}}'; Extensions = '.mine'; Show = 'Image'; Image = 'Get-MinePicture $Path'; Module = '{{plugins}}', '{{script}}' }
                    @{ Name = '{{other}}'; Extensions = '.other'; Show = 'Image'; Image = 'Get-OtherPicture $Path'; Module = '{{named}}' }
                )
            }
            """);

        var viewers = new ViewerConfiguration(_engine.Session).Load();

        Assert.Equal(Path.Combine(folder, plugins, script), viewers.Single(v => v.Name == Mine).Module);
        Assert.Equal(named, viewers.Single(v => v.Name == other).Module);
    }

    [Fact]
    public void An_image_viewer_without_its_Image_is_skipped_and_said()
    {
        var folder = UserFolder();
        File.WriteAllText(Path.Combine(folder, FileName), $"@{{ Viewers = @(@{{ Name = '{Mine}'; Extensions = '.mine'; Show = 'Image' }}) }}");
        var configuration = new ViewerConfiguration(_engine.Session);

        var viewers = configuration.Load();

        Assert.DoesNotContain(viewers, v => v.Name == Mine);
        Assert.Contains("needs Image", Assert.Single(configuration.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void A_module_manifest_declares_no_viewers_plug_ins_are_configured_statically()
    {
        var plugin = Path.Combine(_dir, "Declaring");
        Directory.CreateDirectory(plugin);
        var manifest = Path.Combine(plugin, "Declaring.psd1");
        File.WriteAllText(manifest, $$"""
            @{
                ModuleVersion = '1.0'
                PrivateData = @{ VTree = @{ Viewers = @(@{ Name = '{{Mine}}'; Extensions = '.png'; Show = 'Tree'; Records = 'Get-Item -LiteralPath $Path' }) } }
            }
            """);
        _engine.Run($"Import-Module '{manifest}'");

        var viewers = new ViewerConfiguration(_engine.Session).Load();

        Assert.DoesNotContain(viewers, v => v.Name == Mine);
    }
}
