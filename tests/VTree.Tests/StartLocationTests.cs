using System.Management.Automation;

namespace VTree.Tests;

/// <summary>Where Enter-VTree starts for a piped drive, item or path.</summary>
public sealed class StartLocationTests : IDisposable
{
    private const string DriveName = "VTreeStart";
    private const string Sub = "sub";
    private const string Bracketed = "set[1]";
    private const string Leaf = "readme.txt";
    private static readonly string Separator = Path.DirectorySeparatorChar.ToString();
    private readonly Engine _engine = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("vtree-").FullName;

    public StartLocationTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, Sub));
        Directory.CreateDirectory(Path.Combine(_dir, Bracketed));
        File.WriteAllText(Path.Combine(_dir, Sub, Leaf), Leaf);
        _engine.Run($"New-PSDrive -Name {DriveName} -PSProvider FileSystem -Root '{_dir}' | Out-Null");
    }

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private string? Of(string script) => StartLocation.Of(_engine.Session, PSObject.AsPSObject(_engine.Invoke<object>(script)));

    [Fact]
    public void A_drive_starts_at_its_root()
    {
        Assert.Equal(DriveName + ":" + Separator, Of($"Get-PSDrive {DriveName}"));
    }

    [Fact]
    public void A_container_starts_at_itself_on_its_drive()
    {
        Assert.Equal(DriveName + ":" + Separator + Sub, Of($"Get-Item {DriveName}:{Separator}{Sub}"));
    }

    [Fact]
    public void A_container_got_by_its_file_system_path_starts_there()
    {
        var sub = Path.Combine(_dir, Sub);

        Assert.Equal(sub, Of($"Get-Item -LiteralPath '{sub}'")!.TrimEnd(Path.DirectorySeparatorChar));
    }

    [Fact]
    public void A_leaf_starts_at_its_container()
    {
        Assert.Equal(DriveName + ":" + Separator + Sub, Of($"Get-Item {DriveName}:{Separator}{Sub}{Separator}{Leaf}"));
    }

    [Fact]
    public void A_wildcard_character_in_a_name_is_taken_literally()
    {
        var location = Of($"Get-Item -LiteralPath '{DriveName}:{Separator}{Bracketed}'");

        Assert.Equal(DriveName + ":" + Separator + WildcardPattern.Escape(Bracketed), location);
        _engine.Session.Path.SetLocation(location!);
        Assert.Equal(DriveName + ":" + Separator + Bracketed, _engine.Session.Path.CurrentLocation.Path);
    }

    [Fact]
    public void A_path_string_is_taken_as_typed()
    {
        var typed = DriveName + ":" + Separator + Sub;

        Assert.Equal(typed, StartLocation.Of(_engine.Session, PSObject.AsPSObject(typed)));
    }

    [Fact]
    public void An_object_with_no_location_names_none()
    {
        Assert.Null(Of("[pscustomobject]@{ Name = 'none' }"));
    }
}
