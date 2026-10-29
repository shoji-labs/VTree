using System.Collections.Concurrent;
using System.Management.Automation;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// Keeps the tree up to date while jobs change what it shows ("Live views"
/// in CLAUDE.md), and shows what they are doing ("Nothing happens
/// silently"): no manual re-log, no invisible work.
/// </summary>
/// <remarks>
/// <para>
/// A followed job's output is its change feed: the operations run with
/// <c>-PassThru</c>, so every item they create arrives as it happens, and
/// its <c>PSParentPath</c> is a container that changed. Changes are
/// coalesced per container (<see cref="ChangeCoalescer"/>), then posted to
/// the UI thread, which refreshes the logged nodes they name.
/// </para>
/// <para>
/// Marks (<see cref="TreeModel.Marks"/>): while a job runs, every container
/// it works on is <see cref="Attention.Busy"/>, with the job's percent when
/// it reports one. When it ends they become <see cref="Attention.Changed"/>
/// (until the user looks: <see cref="Seen"/>), or <see cref="Attention.Error"/>
/// if the job failed or wrote errors; a failure stays until seen too.
/// </para>
/// <para>
/// The job's collections are read, never <c>Receive-Job</c>, so the user's
/// own <c>Receive-Job</c> still gets everything. Containers are identified
/// by their provider-qualified <c>PSPath</c>, the identity every provider
/// item carries (also used by <c>$Tagged</c>).
/// </para>
/// </remarks>
public sealed class LiveTree : IDisposable
{
    private readonly TreeModel _model;
    private readonly UiThread _ui;
    private readonly ChangeCoalescer _changes;
    private readonly List<Followed> _running = []; // UI thread only
    private int _marksPending;

    /// <summary>Refreshes <paramref name="model"/> on <paramref name="ui"/>, at most once per <paramref name="interval"/> per container.</summary>
    public LiveTree(TreeModel model, UiThread ui, TimeSpan? interval = null, TimeProvider? time = null)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _changes = new ChangeCoalescer(interval ?? DefaultInterval, Deliver, PathComparer, time);
    }

    /// <summary>How often a container that keeps changing is re-read.</summary>
    public static TimeSpan DefaultInterval { get; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Paths compare as the platform's providers do: ignoring case on
    /// Windows (file system, registry), exactly elsewhere.
    /// </summary>
    public static StringComparer PathComparer { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Whether a followed job is still running (the host keeps the spinners turning meanwhile).</summary>
    public bool IsBusy => _running.Count > 0;

    /// <summary>A batch of nodes was refreshed on the UI thread (what changed, then the nodes re-read).</summary>
    public event EventHandler<LiveTreeRefreshedEventArgs>? Refreshed;

    /// <summary>
    /// Follows <paramref name="job"/> (call on the UI thread): its output
    /// items mark their containers changed as they arrive; the containers in
    /// <paramref name="busy"/> (<c>PSPath</c>s: the destination, the sources
    /// of a move or delete) are busy from now and refreshed when it ends.
    /// </summary>
    public void Follow(Job job, IEnumerable<string>? busy = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        _ui.VerifyAccess();
        var followed = new Followed(job);
        foreach (var path in busy ?? [])
        {
            followed.Busy.TryAdd(Normalize(path), 0);
        }

        _running.Add(followed);
        var output = job.Output;
        output.DataAdded += (_, e) => Add(followed, output[e.Index]);
        job.Progress.DataAdded += (_, _) => PostMarks();
        job.StateChanged += (_, e) =>
        {
            if (IsFinished(e.JobStateInfo.State))
            {
                End(followed);
            }
        };

        // Output written before we subscribed, and a job that already ended.
        foreach (var item in output.ToArray())
        {
            Add(followed, item);
        }

        ApplyMarks();
        if (IsFinished(job.JobStateInfo.State))
        {
            End(followed);
        }
    }

    /// <summary>
    /// Takes <paramref name="job"/>'s percent (0 to 100, or null) from
    /// <paramref name="percent"/> rather than its progress records: an item
    /// operation counts the items it passed through when the cmdlet reports
    /// nothing (<c>Copy-Item</c> with many paths), so the tree's bar says
    /// what the status line says. Call on the UI thread, after <see cref="Follow"/>.
    /// </summary>
    public void MeasureBy(Job job, Func<int?> percent)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(percent);
        _ui.VerifyAccess();
        if (_running.FirstOrDefault(f => f.Job == job) is { } followed)
        {
            followed.Measure = percent;
            job.Output.DataAdded += (_, _) => PostMarks(); // the count moves with each item passed through
            ApplyMarks();
        }
    }

    /// <summary>
    /// The user looked at <paramref name="node"/> (the cursor is on it):
    /// its changed or failed mark is acknowledged and cleared. Busy stays.
    /// </summary>
    public void Seen(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (_model.Marks[node.Item.Path].Attention is Attention.Changed or Attention.Error)
        {
            _model.Marks.Clear(node.Item.Path);
        }
    }

    /// <summary>The <c>PSPath</c> of the container a tree item stands for, or null.</summary>
    public static string? IdentityOf(TreeItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Data is PSObject data && data.Properties["PSPath"]?.Value is string path ? Normalize(path) : null;
    }

    /// <summary>Stops following; pending changes are dropped.</summary>
    public void Dispose() => _changes.Dispose();

    private static bool IsFinished(JobState state) =>
        state is JobState.Completed or JobState.Failed or JobState.Stopped;

    // Drive roots end with a separator (C:\), children never do.
    private static string Normalize(string path) => path.TrimEnd('\\', '/');

    // Any thread.
    private void Add(Followed followed, PSObject? item)
    {
        if (item?.Properties["PSParentPath"]?.Value is string parent && parent.Length > 0)
        {
            var container = Normalize(parent);
            if (followed.Busy.TryAdd(container, 0))
            {
                PostMarks();
            }

            _changes.Add(container);
        }
    }

    // Any thread: the job ended.
    private void End(Followed followed)
    {
        followed.Ended();
        foreach (var path in followed.Busy.Keys)
        {
            _changes.Add(path);
        }

        _changes.Flush();
        _ui.Post(() => Finish(followed));
    }

    // Timer or job thread: hand the batch to the UI thread.
    private void Deliver(IReadOnlyCollection<string> containers) => _ui.Post(() => Refresh(containers));

    // At most one pending mark update, however fast progress records arrive.
    private void PostMarks()
    {
        if (Interlocked.Exchange(ref _marksPending, 1) == 0)
        {
            _ui.Post(() =>
            {
                Volatile.Write(ref _marksPending, 0);
                ApplyMarks();
            });
        }
    }

    private void Refresh(IReadOnlyCollection<string> containers)
    {
        var wanted = new HashSet<string>(containers, PathComparer);
        var nodes = NodesById().Where(n => wanted.Contains(n.Key)).SelectMany(n => n.Value)
            .Where(n => n.State != NodeState.Unlogged).ToList();
        foreach (var node in nodes)
        {
            _ = _model.RefreshAsync(node); // failures land on node.Error
        }

        ApplyMarks(); // new nodes may stand for busy containers
        Refreshed?.Invoke(this, new LiveTreeRefreshedEventArgs(containers, nodes));
    }

    // UI thread: busy marks for every running job's containers, with its percent.
    private void ApplyMarks()
    {
        var byId = NodesById();
        foreach (var followed in _running)
        {
            var mark = new TreeMark(Attention.Busy, followed.Percent(), followed.Running);
            foreach (var path in followed.Busy.Keys)
            {
                foreach (var node in byId.GetValueOrDefault(path, []))
                {
                    _model.Marks.Set(node.Item.Path, mark);
                }
            }
        }
    }

    // UI thread: the job's containers show its result, unless another job still works there.
    private void Finish(Followed followed)
    {
        if (!_running.Remove(followed))
        {
            return;
        }

        var job = followed.Job;
        var failed = job.JobStateInfo.State == JobState.Failed || job.Error.Count > 0;
        var result = new TreeMark(failed ? Attention.Error : Attention.Changed);
        var stillBusy = new HashSet<string>(_running.SelectMany(f => f.Busy.Keys), PathComparer);
        var byId = NodesById();
        foreach (var path in followed.Busy.Keys.Where(p => !stillBusy.Contains(p)))
        {
            foreach (var node in byId.GetValueOrDefault(path, []))
            {
                _model.Marks.Set(node.Item.Path, result);
            }
        }

        ApplyMarks();
    }

    private Dictionary<string, List<TreeNode>> NodesById()
    {
        var byId = new Dictionary<string, List<TreeNode>>(PathComparer);
        Collect(_model.Root);
        return byId;

        void Collect(TreeNode node)
        {
            if (IdentityOf(node.Item) is { } id)
            {
                if (!byId.TryGetValue(id, out var list))
                {
                    byId[id] = list = [];
                }

                list.Add(node);
            }

            foreach (var child in node.Children)
            {
                Collect(child);
            }
        }
    }

    private sealed class Followed(Job job)
    {
        private readonly TaskCompletionSource _running = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Job Job { get; } = job;

        // The job as a task, for the tree's ring: ends with the job, faulted when it failed.
        public Task Running => _running.Task;

        public void Ended()
        {
            if (Job.JobStateInfo.State == JobState.Failed)
            {
                _running.TrySetException(Job.JobStateInfo.Reason ?? new InvalidOperationException($"{Job.Name} failed"));
            }
            else
            {
                _running.TrySetResult();
            }
        }

        // Containers it works on (PSPaths); filled from job threads.
        public ConcurrentDictionary<string, byte> Busy { get; } = new(PathComparer);

        // Where its percent comes from instead of its progress records (MeasureBy), or null.
        public Func<int?>? Measure { get; set; }

        // The latest percent the job reported (or its measure gives), 0 to 1, or null.
        public double? Percent()
        {
            if (Measure is { } measure)
            {
                return measure() is { } measured ? Math.Clamp(measured, 0, 100) / 100.0 : null;
            }

            var records = Job.Progress;
            for (var i = records.Count - 1; i >= 0; i--)
            {
                if (records[i].PercentComplete >= 0)
                {
                    return Math.Min(records[i].PercentComplete, 100) / 100.0;
                }
            }

            return null;
        }
    }
}

/// <summary>A batch of changes reached the tree.</summary>
public sealed class LiveTreeRefreshedEventArgs(IReadOnlyCollection<string> containers, IReadOnlyList<TreeNode> nodes) : EventArgs
{
    /// <summary>The changed containers (<c>PSPath</c>s).</summary>
    public IReadOnlyCollection<string> Containers { get; } = containers;

    /// <summary>The logged nodes re-read for them.</summary>
    public IReadOnlyList<TreeNode> Nodes { get; } = nodes;
}
