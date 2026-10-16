using System.Management.Automation;
using PwrZTree.Widgets;

namespace PwrZTree;

/// <summary>
/// Keeps the tree up to date while jobs change what it shows ("Live views"
/// in CLAUDE.md): no manual re-log.
/// </summary>
/// <remarks>
/// <para>
/// A followed job's output is its change feed: the operations run with
/// <c>-PassThru</c>, so every item they create arrives as it happens, and
/// its <c>PSParentPath</c> is a container that changed. Containers the job
/// changes without output (the sources of a delete or move) are passed to
/// <see cref="Follow"/> and refreshed when the job ends. Changes are
/// coalesced per container (<see cref="ChangeCoalescer"/>), then posted to
/// the UI thread, which refreshes the logged nodes they name.
/// </para>
/// <para>
/// The job's collections are read, never <c>Receive-Job</c>, so the user's
/// own <c>Receive-Job</c> still gets everything.
/// </para>
/// <para>
/// Containers are identified by their provider-qualified <c>PSPath</c>, the
/// identity every provider item carries (also used by <c>$Tagged</c>).
/// </para>
/// </remarks>
public sealed class LiveTree : IDisposable
{
    private readonly TreeModel _model;
    private readonly UiThread _ui;
    private readonly ChangeCoalescer _changes;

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

    /// <summary>A batch of nodes was refreshed on the UI thread (what changed, then the nodes re-read).</summary>
    public event EventHandler<LiveTreeRefreshedEventArgs>? Refreshed;

    /// <summary>
    /// Follows <paramref name="job"/>: its output items mark their containers
    /// changed as they arrive; <paramref name="touched"/> (container
    /// <c>PSPath</c>s) are marked changed when it ends.
    /// </summary>
    public void Follow(Job job, IEnumerable<string>? touched = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        var atEnd = touched?.ToArray() ?? [];
        var output = job.Output;
        output.DataAdded += (_, e) => Add(output[e.Index]);
        job.StateChanged += (_, e) =>
        {
            if (IsFinished(e.JobStateInfo.State))
            {
                End();
            }
        };

        // Output written before we subscribed, and a job that already ended.
        foreach (var item in output.ToArray())
        {
            Add(item);
        }

        if (IsFinished(job.JobStateInfo.State))
        {
            End();
        }

        void End()
        {
            foreach (var path in atEnd)
            {
                _changes.Add(Normalize(path));
            }

            _changes.Flush();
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

    private void Add(PSObject? item)
    {
        if (item?.Properties["PSParentPath"]?.Value is string parent && parent.Length > 0)
        {
            _changes.Add(Normalize(parent));
        }
    }

    // Timer or job thread: hand the batch to the UI thread.
    private void Deliver(IReadOnlyCollection<string> containers) => _ui.Post(() => Refresh(containers));

    private void Refresh(IReadOnlyCollection<string> containers)
    {
        var wanted = new HashSet<string>(containers, PathComparer);
        var nodes = new List<TreeNode>();
        Collect(_model.Root);
        foreach (var node in nodes)
        {
            _ = _model.RefreshAsync(node); // failures land on node.Error
        }

        Refreshed?.Invoke(this, new LiveTreeRefreshedEventArgs(containers, nodes));

        void Collect(TreeNode node)
        {
            if (node.State != NodeState.Unlogged && IdentityOf(node.Item) is { } id && wanted.Contains(id))
            {
                nodes.Add(node);
            }

            foreach (var child in node.Children)
            {
                Collect(child);
            }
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
