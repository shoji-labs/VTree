using System.Management.Automation;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree.Tests;

/// <summary>Operations run as thread jobs in the user's Get-Job, and the tree follows what they change.</summary>
public sealed class OperationsTests : IDisposable
{
    private readonly Engine _engine = new();
    private readonly ProviderSpace _space = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-").FullName;

    public OperationsTests()
    {
        foreach (var d in new[] { "src/a/deep", "src/b", "dst" })
        {
            Directory.CreateDirectory(Path.Combine(_dir, d));
        }

        File.WriteAllText(Path.Combine(_dir, "src/a/one.txt"), "1");
        File.WriteAllText(Path.Combine(_dir, "src/a/deep/two.txt"), "2");
        File.WriteAllText(Path.Combine(_dir, "src/b/three.txt"), "3");
    }

    public void Dispose()
    {
        _engine.Run("Get-Job | Remove-Job -Force");
        _space.Dispose();
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private string At(string relative) => Path.Combine([_dir, .. relative.Split('/')]);

    private async Task<(TreeModel Model, Operations Operations, LiveTree Live)> LoggedTreeAsync()
    {
        var source = new ProviderTreeSource(_engine.Session, _space);
        var model = new TreeModel(source, source.ItemFor(_dir));
        await model.LogBranchAsync(model.Root);
        var live = new LiveTree(model, _engine.Ui, TimeSpan.FromMilliseconds(50));
        return (model, new Operations(_engine.Session, new ThreadJobs(_space), live), live);
    }

    // Polls on the UI thread (awaits resume there), so the model is read where it is changed.
    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30); // the first thread job loads its module
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for: {what}");
            await Task.Delay(25);
        }
    }

    private static bool Ended(Job job) => job.JobStateInfo.State is JobState.Completed or JobState.Failed or JobState.Stopped;

    // As Delete's and Prune's scripts end, without removing anything from the drive.
    [Fact]
    public Task A_job_given_the_tag_set_untags_in_the_users_live_set() => _engine.OnUiThreadAsync(async () =>
    {
        var set = new TagSet();
        var (gone, stays) = (new FileInfo(At("src/a/one.txt")), new FileInfo(At("src/b/three.txt")));
        set.Add(gone);
        set.Add(stays);
        const string untagAsTheJobsDo = "param($Paths, $Tags) $done = [System.Collections.Generic.List[string]]::new(); $Paths | ForEach-Object { $done.Add($_) }; if ($null -ne $Tags -and $done.Count -gt 0) { $Tags.Untag($done) }";

        var job = await new ThreadJobs(_space).StartAsync("probe", untagAsTheJobsDo, [new[] { TagSet.KeyOf(gone)! }, set], []);
        await UntilAsync(() => Ended(job), "the job to end");

        Assert.Equal(JobState.Completed, job.JobStateInfo.State);
        Assert.False(set.Contains(gone));
        Assert.True(set.Contains(stays));
    });

    [Fact]
    public Task Copy_is_a_thread_job_in_the_users_Get_Job_and_the_tree_follows_it() => _engine.OnUiThreadAsync(async () =>
    {
        var (model, operations, _) = await LoggedTreeAsync();
        Assert.Empty(model.Find(At("dst"))!.Children);

        var job = await operations.CopyAsync([At("src")], At("dst"));

        Assert.Equal("ThreadJob", job.PSJobTypeName);
        await UntilAsync(() => model.Find(At("dst/src")) is not null, "the copied folder in the tree");
        await UntilAsync(() => Ended(job), "the job to end");
        Assert.Equal(JobState.Completed, job.JobStateInfo.State);

        // The user's own session sees the job, and Receive-Job still gets every item.
        Assert.Equal(job.Name, _engine.Invoke<string>($"(Get-Job -Id {job.Id}).Name"));
        Assert.Equal(7, _engine.Invoke<int>($"@(Receive-Job -Id {job.Id} -Keep).Count")); // src, a, deep, b and three files
        Assert.True(File.Exists(At("dst/src/a/deep/two.txt")));
        await UntilAsync(() => model.Marks[At("dst")].Attention == Attention.Changed, "the destination marked changed");
    });

    [Fact]
    public Task New_date_and_attributes_are_set_by_a_job() => _engine.OnUiThreadAsync(async () =>
    {
        var (_, operations, _) = await LoggedTreeAsync();
        var file = At("src/a/one.txt");
        var written = new DateTime(2020, 2, 29, 12, 0, 0, DateTimeKind.Local);
        List<ItemPropertyChange> changes = [new(file, "LastWriteTime", written)];
        if (OperatingSystem.IsWindows())
        {
            changes.Add(new(file, "Attributes", FileAttributes.Archive | FileAttributes.ReadOnly));
        }
        else
        {
            changes.Add(new(file, "UnixFileMode", (UnixFileMode)Convert.ToInt32("640", 8)));
        }

        var job = await operations.SetPropertiesAsync(changes);

        await UntilAsync(() => Ended(job), "the job to end");
        Assert.Equal(JobState.Completed, job.JobStateInfo.State);
        var info = new FileInfo(file);
        Assert.Equal(written, info.LastWriteTime);
        if (OperatingSystem.IsWindows())
        {
            Assert.True(info.IsReadOnly);
            info.IsReadOnly = false; // so the folder can be cleaned up
        }
        else
        {
            Assert.Equal((UnixFileMode)Convert.ToInt32("640", 8), info.UnixFileMode);
        }
    });

    [Fact]
    public Task Make_folder_makes_every_level_and_the_tree_shows_it() => _engine.OnUiThreadAsync(async () =>
    {
        var (model, operations, _) = await LoggedTreeAsync();
        var levels = "new" + Path.DirectorySeparatorChar + "inner";

        var job = await operations.MakeFolderAsync(At("dst"), levels);

        await UntilAsync(() => Ended(job), "the job to end");
        Assert.Equal(JobState.Completed, job.JobStateInfo.State);
        Assert.True(Directory.Exists(At("dst/new/inner")));
        await UntilAsync(() => model.Find(At("dst/new")) is not null, "the new folder in the tree");
    });

    [Fact]
    public Task Graft_moves_a_container_with_everything_in_it_and_the_tree_follows() => _engine.OnUiThreadAsync(async () =>
    {
        var (model, operations, _) = await LoggedTreeAsync();
        var branch = "src/a";
        var grafted = "dst/a";
        var deepest = "dst/a/deep/two.txt";

        var job = await operations.GraftAsync(At(branch), At("dst"), makeDestination: false);

        await UntilAsync(() => Ended(job), "the job to end");
        Assert.Equal(JobState.Completed, job.JobStateInfo.State);
        Assert.True(File.Exists(At(deepest)));
        Assert.False(Directory.Exists(At(branch)));
        await UntilAsync(() => model.Find(At(grafted)) is not null && model.Find(At(branch)) is null, "the branch under its new container in the tree");
    });

    [Fact]
    public Task Graft_makes_a_missing_destination_only_when_told_and_never_renames_the_branch_into_it() => _engine.OnUiThreadAsync(async () =>
    {
        var (_, operations, _) = await LoggedTreeAsync();
        var branch = "src/b";
        var missing = "dst/new";
        var file = "three.txt";

        var refused = await operations.GraftAsync(At(branch), At(missing), makeDestination: false);
        await UntilAsync(() => Ended(refused), "the refused job to end");
        var made = await operations.GraftAsync(At(branch), At(missing), makeDestination: true);
        await UntilAsync(() => Ended(made), "the job to end");

        Assert.NotEmpty(refused.Error);
        Assert.Equal(JobState.Completed, made.JobStateInfo.State);
        Assert.True(File.Exists(Path.Combine(At(missing), Path.GetFileName(At(branch)), file)));
    });

    [Fact]
    public Task The_tree_follows_a_job_while_it_runs_not_only_when_it_ends() => _engine.OnUiThreadAsync(async () =>
    {
        var (model, _, live) = await LoggedTreeAsync();
        Directory.CreateDirectory(At("dst/early"));

        // Reports one item, then keeps running: the tree must not wait for the end.
        var job = await new ThreadJobs(_space).StartAsync(
            "probe", "param($Path) Get-Item -LiteralPath $Path; Start-Sleep -Seconds 30", [At("dst/early")], []);
        live.Follow(job);
        try
        {
            await UntilAsync(() => model.Find(At("dst/early")) is not null, "the reported folder in the tree");
            Assert.Equal(JobState.Running, job.JobStateInfo.State);
        }
        finally
        {
            job.StopJob();
        }
    });

    private string PSPathOf(string path) => _engine.Invoke<string>($"(Get-Item -LiteralPath '{path}').PSPath");

    [Fact]
    public Task A_running_job_marks_its_container_busy_with_its_percent_then_changed_until_seen() => _engine.OnUiThreadAsync(async () =>
    {
        var (model, _, live) = await LoggedTreeAsync();
        var dst = model.Find(At("dst"))!;
        var job = await new ThreadJobs(_space).StartAsync(
            "probe", "Write-Progress -Activity copy -PercentComplete 40; Start-Sleep -Seconds 30", [], []);

        live.Follow(job, [PSPathOf(At("dst"))]);
        try
        {
            Assert.Equal(Attention.Busy, model.Marks[dst.Item.Path].Attention);
            Assert.True(live.IsBusy);
            await UntilAsync(() => model.Marks[dst.Item.Path].Progress == 0.4, "the job's percent on the node");
        }
        finally
        {
            job.StopJob();
        }

        await UntilAsync(() => model.Marks[dst.Item.Path].Attention == Attention.Changed, "the result mark");
        Assert.False(live.IsBusy);

        live.Seen(dst);
        Assert.Equal(Attention.None, model.Marks[dst.Item.Path].Attention);
    });

    [Fact]
    public Task A_job_that_writes_errors_leaves_an_error_mark() => _engine.OnUiThreadAsync(async () =>
    {
        var (model, _, live) = await LoggedTreeAsync();
        var job = await new ThreadJobs(_space).StartAsync("probe", "Write-Error 'boom'", [], []);

        live.Follow(job, [PSPathOf(At("src"))]);

        await UntilAsync(() => model.Marks[At("src")].Attention == Attention.Error, "the error mark");
    });

    [Fact]
    public Task Remove_refreshes_the_container_when_the_job_ends() => _engine.OnUiThreadAsync(async () =>
    {
        var (model, operations, _) = await LoggedTreeAsync();
        Assert.NotNull(model.Find(At("src/b")));

        var job = await operations.RemoveAsync([At("src/b")]);

        await UntilAsync(() => model.Find(At("src/b")) is null, "the removed folder to leave the tree");
        await UntilAsync(() => Ended(job), "the job to end");
        Assert.Equal(JobState.Completed, job.JobStateInfo.State);
        Assert.False(Directory.Exists(At("src/b")));
    });

    [Fact]
    public Task Move_updates_both_containers() => _engine.OnUiThreadAsync(async () =>
    {
        var (model, operations, _) = await LoggedTreeAsync();
        var deep = model.Find(At("src/a/deep"));
        Assert.NotNull(deep);

        await operations.MoveAsync([At("src/a")], At("dst"));

        await UntilAsync(() => model.Find(At("dst/a")) is not null && model.Find(At("src/a")) is null, "the folder to move in the tree");
    });

    [Fact]
    public Task Rename_is_Rename_Item_and_the_tree_follows_it() => _engine.OnUiThreadAsync(async () =>
    {
        const string folder = "src/b", newName = "renamed", renamed = "src/renamed", fileInside = "three.txt";
        var (model, operations, _) = await LoggedTreeAsync();

        var job = await operations.RenameAsync(At(folder), newName);

        await UntilAsync(() => Ended(job), "the job to end");
        Assert.True(job.JobStateInfo.State == JobState.Completed && job.Error.Count == 0, $"{job.JobStateInfo.State}: {string.Join("; ", job.Error)} {job.JobStateInfo.Reason?.Message}");
        await UntilAsync(() => model.Find(At(renamed)) is not null && model.Find(At(folder)) is null, "the renamed folder in the tree");
        Assert.True(File.Exists(Path.Combine(At(renamed), fileInside)));
    });

    [Fact]
    public Task A_job_on_a_users_own_drive_gets_that_drive() => _engine.OnUiThreadAsync(async () =>
    {
        _engine.Run($"New-PSDrive -Name ZT -PSProvider FileSystem -Root '{_dir}' | Out-Null");
        var (_, operations, _) = await LoggedTreeAsync();
        var sep = Path.DirectorySeparatorChar;

        var job = await operations.CopyAsync([$"ZT:{sep}src{sep}b"], $"ZT:{sep}dst");

        await UntilAsync(() => Ended(job), "the job to end");
        Assert.Equal(JobState.Completed, job.JobStateInfo.State);
        Assert.True(File.Exists(At("dst/b/three.txt")));
    });
}
