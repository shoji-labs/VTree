using System.Management.Automation;

namespace VTree.Tests;

/// <summary>
/// Copy takes items out of a drive that is not the file system (an archive):
/// Copy-Item refuses a source and a destination on different providers, so
/// the items' bytes are read through their provider and written as files.
/// </summary>
public sealed class CrossProviderCopyTests : IDisposable
{
    private const string Drive = "Packed";
    private const string Folder = "docs";
    private const string Member = "picture.bin";
    private const string DeepFolder = "deep";
    private const string DeepMember = "inner.bin";
    private const string EmptyMember = "empty.bin";
    private const string Out = "out";

    // Not text: a NUL, a lone line feed and bytes above ASCII must arrive as they are.
    private static readonly byte[] MemberBytes = [0x00, 0x01, 0x0A, 0x0D, 0x80, 0xFF, 0x42];
    private static readonly byte[] DeepBytes = [0xCA, 0xFE];
    private static readonly DateTime MemberWritten = new(2021, 3, 4, 5, 6, 8, DateTimeKind.Local);

    private readonly Engine _engine = new();
    private readonly ProviderSpace _space = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("vtree-").FullName;
    private readonly string _root = "packed-" + Guid.NewGuid().ToString("N"); // the store is the process's: each test its own

    public CrossProviderCopyTests()
    {
        Directory.CreateDirectory(At(Out));
        ByteDriveProvider.AddFolder(_root);
        ByteDriveProvider.AddFolder(InStore(Folder));
        ByteDriveProvider.AddFolder(InStore(Folder, DeepFolder));
        ByteDriveProvider.AddMember(InStore(Folder, Member), MemberBytes, MemberWritten);
        ByteDriveProvider.AddMember(InStore(Folder, DeepFolder, DeepMember), DeepBytes, MemberWritten);
        ByteDriveProvider.AddMember(InStore(Folder, EmptyMember), [], MemberWritten);
        _engine.Run($"Import-Module '{typeof(ByteDriveProvider).Assembly.Location}'");
        _engine.Run($"$null = New-PSDrive -Name {Drive} -PSProvider {ByteDriveProvider.ProviderName} -Root '{_root}' -Scope Global");
    }

    public void Dispose()
    {
        _engine.Run("Get-Job | Remove-Job -Force");
        _space.Dispose();
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private string At(params string[] parts) => Path.Combine([_dir, .. parts]);

    private string InStore(params string[] parts) => string.Join('\\', [_root, .. parts]);

    private static string Packed(params string[] parts) => $@"{Drive}:\{string.Join('\\', parts)}";

    private Operations NewOperations() => new(_engine.Session, new ThreadJobs(_space));

    private static async Task EndedAsync(Job job)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30); // the first thread job loads its module
        while (job.JobStateInfo.State is not (JobState.Completed or JobState.Failed or JobState.Stopped))
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the job to end");
            await Task.Delay(25);
        }
    }

    private static string ErrorsOf(Job job) => string.Join("; ", job.Error);

    [Fact]
    public Task A_member_of_another_provider_is_copied_as_a_file_with_its_bytes_and_its_date() => _engine.OnUiThreadAsync(async () =>
    {
        var job = await NewOperations().CopyAsync([Packed(Folder, Member)], At(Out));
        await EndedAsync(job);

        Assert.True(job.JobStateInfo.State == JobState.Completed && job.Error.Count == 0, ErrorsOf(job));
        var copied = new FileInfo(At(Out, Member));
        Assert.Equal(MemberBytes, File.ReadAllBytes(copied.FullName));
        Assert.Equal(MemberWritten, copied.LastWriteTime);
    });

    [Fact]
    public Task A_folder_of_another_provider_is_copied_with_everything_in_it() => _engine.OnUiThreadAsync(async () =>
    {
        var job = await NewOperations().CopyAsync([Packed(Folder)], At(Out));
        await EndedAsync(job);

        Assert.True(job.JobStateInfo.State == JobState.Completed && job.Error.Count == 0, ErrorsOf(job));
        Assert.Equal(MemberBytes, File.ReadAllBytes(At(Out, Folder, Member)));
        Assert.Equal(DeepBytes, File.ReadAllBytes(At(Out, Folder, DeepFolder, DeepMember)));
        Assert.Empty(File.ReadAllBytes(At(Out, Folder, EmptyMember)));
    });

    [Fact]
    public Task A_member_copied_under_another_name_takes_it() => _engine.OnUiThreadAsync(async () =>
    {
        const string newName = "renamed.bin";

        var job = await NewOperations().CopyAsync([Packed(Folder, Member)], At(Out), [newName]);
        await EndedAsync(job);

        Assert.True(job.JobStateInfo.State == JobState.Completed && job.Error.Count == 0, ErrorsOf(job));
        Assert.Equal(MemberBytes, File.ReadAllBytes(At(Out, newName)));
        Assert.False(File.Exists(At(Out, Member)));
    });

    [Fact]
    public Task An_item_whose_provider_has_no_bytes_is_reported_and_the_others_are_still_copied() => _engine.OnUiThreadAsync(async () =>
    {
        const string variable = "VTREE_COPY_TEST";
        const string noBytes = "does not read content as bytes";
        _engine.Run($"$env:{variable} = 'a value, not bytes'");
        try
        {
            var job = await NewOperations().CopyAsync([$@"Env:\{variable}", Packed(Folder, Member)], At(Out));
            await EndedAsync(job);

            Assert.Contains(noBytes, ErrorsOf(job), StringComparison.Ordinal);
            Assert.False(File.Exists(At(Out, variable)));
            Assert.Equal(MemberBytes, File.ReadAllBytes(At(Out, Member)));
        }
        finally
        {
            _engine.Run($@"Remove-Item Env:\{variable}");
        }
    });

    [Fact]
    public Task Nothing_is_copied_from_the_file_system_into_another_provider() => _engine.OnUiThreadAsync(async () =>
    {
        const string file = "on-disk.txt";
        const string writesFiles = "writes files";
        File.WriteAllText(At(file), "on the file system");

        var job = await NewOperations().CopyAsync([At(file)], Packed(Folder));
        await EndedAsync(job);

        Assert.Contains(writesFiles, ErrorsOf(job), StringComparison.Ordinal);
        Assert.False(_engine.Invoke<bool>($"Test-Path -LiteralPath '{Packed(Folder, file)}'"));
    });
}
