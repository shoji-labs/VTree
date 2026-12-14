namespace VTree.Tests;

/// <summary>
/// What would change a drive a read-only viewer mounted (an archive) is
/// refused with the reason, before anything is asked.
/// </summary>
public sealed class ReadOnlyDrivesTests : IDisposable
{
    private const string Drive = "Sealed";
    private const string Member = "picture.bin";
    private const string Rename = "Rename";
    private const string CopyInstead = "; Copy takes items out of it";

    private readonly Engine _engine = new();
    private readonly ReadOnlyDrives _readOnly = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("vtree-").FullName;
    private readonly string _root = "sealed-" + Guid.NewGuid().ToString("N"); // the store is the process's: each test its own

    public ReadOnlyDrivesTests()
    {
        ByteDriveProvider.AddFolder(_root);
        _engine.Run($"Import-Module '{typeof(ByteDriveProvider).Assembly.Location}'");
        _engine.Run($"$null = New-PSDrive -Name {Drive} -PSProvider {ByteDriveProvider.ProviderName} -Root '{_root}' -Scope Global");
        _readOnly.Add(_engine.Session.Provider.GetOne(ByteDriveProvider.ProviderName));
    }

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private static string Sealed(string name) => $@"{Drive}:\{name}";

    private static string Refused(string what, string hint = "") =>
        $"{what}: {Drive}: is read-only ({ByteDriveProvider.ProviderName}){hint}";

    [Fact]
    public void A_change_to_an_item_of_a_read_only_drive_is_refused_with_the_drive_and_its_provider()
    {
        var refusal = _readOnly.Refusal(_engine.Session, Rename, [Sealed(Member)]);

        Assert.Equal(Refused(Rename), refusal);
    }

    [Fact]
    public void The_refusal_ends_with_what_can_be_done_instead()
    {
        var refusal = _readOnly.Refusal(_engine.Session, Rename, [Sealed(Member)], CopyInstead);

        Assert.Equal(Refused(Rename, CopyInstead), refusal);
    }

    [Fact]
    public void One_item_of_a_read_only_drive_among_others_refuses_them_all()
    {
        var refusal = _readOnly.Refusal(_engine.Session, Rename, [Path.Combine(_dir, Member), Sealed(Member)]);

        Assert.Equal(Refused(Rename), refusal);
    }

    [Fact]
    public void A_change_on_the_file_system_is_not_refused()
    {
        var refusal = _readOnly.Refusal(_engine.Session, Rename, [Path.Combine(_dir, Member)]);

        Assert.Null(refusal);
    }
}
