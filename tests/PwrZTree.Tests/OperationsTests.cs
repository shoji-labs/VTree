using System.Management.Automation;
using PwrZTree.Widgets;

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
