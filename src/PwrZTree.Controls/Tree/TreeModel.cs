using ShojiTty.Controls;
namespace PwrZTree.Controls;

/// <summary>
/// Where a tree's containers come from. The PwrZTree module implements it
/// over PowerShell providers; tests use fakes. Called from the UI thread;
/// the returned task may complete on any thread.
/// </summary>
public interface ITreeSource
{
    /// <summary>The child containers of <paramref name="parent"/> (any order: the model sorts them).</summary>
    Task<IReadOnlyList<TreeItem>> GetChildrenAsync(TreeItem parent, CancellationToken cancellationToken);
}

/// <summary>One container as the source describes it.</summary>
/// <param name="Name">What the tree shows.</param>
/// <param name="Path">Identity: unique in the tree, kept across re-logs (a provider path).</param>
public sealed record TreeItem(string Name, string Path)
{
    /// <summary>Extra text after the name (the root shows e.g. a SUBST target).</summary>
    public string? Detail { get; init; }

    /// <summary>The source's own object (e.g. the provider item), opaque to Widgets.</summary>
    public object? Data { get; init; }

    /// <summary>
    /// Has no children (a value in a document): logged at once without asking
    /// the source, and drawn without a marker.
    /// </summary>
    public bool IsLeaf { get; init; }
}

/// <summary>Whether a node's children have been read ("logged", in ZTW's words).</summary>
public enum NodeState
{
    /// <summary>Not read yet (or released).</summary>
    Unlogged,

    /// <summary>Being read.</summary>
    Loading,

    /// <summary>Read; <see cref="TreeNode.Children"/> is complete.</summary>
    Logged,
}

/// <summary>The one-character log-state marker left of each tree line.</summary>
public enum TreeMarker
{
    /// <summary>Logged, nothing hidden: blank.</summary>
    None,

    /// <summary>Not logged: <c>+</c>.</summary>
    Unlogged,

    /// <summary>Logged, children hidden (F5/F6): <c>·</c>.</summary>
    Collapsed,

    /// <summary>Children hidden, own items released: <c>:</c>.</summary>
    CollapsedUnlogged,

    /// <summary>Some children pruned: <c>-</c>.</summary>
    Pruned,

    /// <summary>Some children pruned, own items released: <c>÷</c>.</summary>
    PrunedUnlogged,
}

/// <summary>A container in the tree model.</summary>
public sealed class TreeNode
{
    private readonly List<TreeNode> _children = [];

    internal TreeNode(TreeItem item, TreeNode? parent)
    {
        Item = item;
        Parent = parent;
        Depth = parent is null ? 0 : parent.Depth + 1;
    }

    /// <summary>What the source said about it.</summary>
    public TreeItem Item { get; internal set; }

    /// <summary>The parent, or null for the root.</summary>
    public TreeNode? Parent { get; }

    /// <summary>0 for the root.</summary>
    public int Depth { get; }

    /// <summary>Child containers, sorted; empty until logged.</summary>
    public IReadOnlyList<TreeNode> Children => _children;

    /// <summary>Whether the children have been read.</summary>
    public NodeState State { get; internal set; }

    /// <summary>Children are logged but hidden (ZTW F5/F6).</summary>
    public bool IsCollapsed { get; internal set; }

    /// <summary>Why the last attempt to log this node failed (e.g. access denied), or null.</summary>
    public Exception? Error { get; internal set; }

    /// <summary>The marker drawn left of the line.</summary>
    public TreeMarker Marker => Item.IsLeaf ? TreeMarker.None : (State, IsCollapsed) switch
    {
        (NodeState.Logged, true) => TreeMarker.Collapsed,
        (NodeState.Logged, false) => TreeMarker.None,
        _ => TreeMarker.Unlogged,
    };

    /// <summary>The last of its parent's children (drawn with <c>└──</c>); true for the root.</summary>
    public bool IsLastChild => Parent is null || Parent._children[^1] == this;

    internal List<TreeNode> ChildList => _children;

    internal CancellationTokenSource? LoadCancellation { get; set; }

    internal Task? LoadTask { get; set; }

    /// <summary>
    /// The source's read of this node's children while it is logged (it
    /// faults when the read fails; the node then has its <see cref="Error"/>),
    /// or null: what a view's <see cref="BusyRing"/> follows.
    /// </summary>
    public Task? Reading { get; internal set; }

    internal Task? PendingRefresh { get; set; }

    /// <summary>Whether this node is inside <paramref name="ancestor"/>'s subtree.</summary>
    public bool IsDescendantOf(TreeNode ancestor)
    {
        for (var n = Parent; n is not null; n = n.Parent)
        {
            if (n == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The ancestor at <paramref name="depth"/> (this node at its own depth).</summary>
    public TreeNode AncestorAt(int depth)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(depth, Depth);
        ArgumentOutOfRangeException.ThrowIfNegative(depth);
        var n = this;
        while (n.Depth > depth)
        {
            n = n.Parent!;
        }

        return n;
    }

    /// <inheritdoc/>
    public override string ToString() => Item.Path;
}

/// <summary>What changed in the model.</summary>
public enum TreeChange
{
    /// <summary>A node started or finished loading, or failed.</summary>
    State,

    /// <summary>A node's children were (re)read.</summary>
    Children,

    /// <summary>A node's subtree was released.</summary>
    Released,

    /// <summary>A node's children were hidden or shown.</summary>
    Collapsed,

    /// <summary>A node's object came, read off the UI thread (<see cref="TreeModel.Describe"/>).</summary>
    Item,
}

/// <summary>The model changed at <see cref="Node"/>.</summary>
public sealed class TreeChangedEventArgs(TreeNode node, TreeChange change) : EventArgs
{
    /// <summary>The node that changed.</summary>
    public TreeNode Node { get; } = node;

    /// <summary>How.</summary>
    public TreeChange Change { get; } = change;
}

/// <summary>
/// The tree's Model (MVC): nodes, what is logged, what is collapsed, and the
/// flattened list of visible rows. Never draws or reads input. Mutate it on
/// the UI thread: loads resume on the caller's synchronization context.
/// </summary>
public sealed class TreeModel
{
    private readonly ITreeSource _source;
    private List<TreeNode>? _rows;

    /// <summary>A model whose root is <paramref name="root"/> (unlogged until <see cref="LogAsync"/>).</summary>
    public TreeModel(ITreeSource source, TreeItem root, IComparer<TreeItem>? order = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        Root = new TreeNode(root ?? throw new ArgumentNullException(nameof(root)), null);
        Order = order ?? ByName;
    }

    /// <summary>Alphabetical by name, ignoring case (ZTW's tree order).</summary>
    public static IComparer<TreeItem> ByName { get; } =
        Comparer<TreeItem>.Create((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name) is var c and not 0
            ? c
            : StringComparer.Ordinal.Compare(a.Name, b.Name));

    /// <summary>The order the source gives (a document's members, a table's rows).</summary>
    public static IComparer<TreeItem> SourceOrder { get; } = Comparer<TreeItem>.Create((a, b) => 0); // OrderBy is stable

    /// <summary>The root (always the first row).</summary>
    public TreeNode Root { get; }

    /// <summary>How siblings are sorted.</summary>
    public IComparer<TreeItem> Order { get; }

    /// <summary>What nodes ask of the user's attention (changed, busy, failed), keyed by path.</summary>
    public TreeMarks Marks { get; } = new();

    /// <summary>Raised after every change.</summary>
    public event EventHandler<TreeChangedEventArgs>? Changed;

    /// <summary>The visible rows in display order: depth first, children of collapsed nodes hidden.</summary>
    public IReadOnlyList<TreeNode> Rows => _rows ??= Flatten();

    /// <summary>The row index of a node, or -1 when it is not visible.</summary>
    public int IndexOf(TreeNode node) => ((List<TreeNode>)Rows).IndexOf(node);

    /// <summary>
    /// Reads (or re-reads) a node's children. Re-logging keeps the subtrees of
    /// children that still exist. While a load is running, returns that load.
    /// Failures do not throw: they are recorded in <see cref="TreeNode.Error"/>.
    /// </summary>
    public Task LogAsync(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.State == NodeState.Loading && node.LoadTask is { } running)
        {
            return running;
        }

        if (node.Item.IsLeaf)
        {
            node.State = NodeState.Logged;
            Raise(node, TreeChange.Children);
            return Task.CompletedTask;
        }

        var cancellation = new CancellationTokenSource();
        node.LoadCancellation = cancellation;
        node.State = NodeState.Loading;
        Raise(node, TreeChange.State);
        node.LoadTask = LoadCoreAsync(node, cancellation);
        return node.LoadTask;
    }

    /// <summary>
    /// Re-reads a node because its children changed (live views). An unlogged
    /// node is left alone: none of its children are shown. A refresh asked for
    /// while the node is loading runs once more after that load, so a change
    /// made during the read is not missed; further requests meanwhile share
    /// that one extra read.
    /// </summary>
    public Task RefreshAsync(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.State switch
        {
            NodeState.Unlogged => Task.CompletedTask,
            NodeState.Loading when node.LoadTask is { } running => node.PendingRefresh ??= RefreshAfterAsync(node, running),
            _ => LogAsync(node),
        };
    }

    /// <summary>Logs a node and, recursively, its whole branch (ZTW <c>*</c>).</summary>
    public async Task LogBranchAsync(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        await LogAsync(node);
        if (node.State != NodeState.Logged)
        {
            return;
        }

        foreach (var child in node.Children.ToList())
        {
            await LogBranchAsync(child);
        }
    }

    /// <summary>Drops a node's children and marks it unlogged (ZTW <c>-</c>), cancelling loads inside it.</summary>
    public void Release(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        CancelLoads(node);
        node.ChildList.Clear();
        node.State = NodeState.Unlogged;
        node.IsCollapsed = false;
        node.Error = null;
        node.Reading = null;
        Invalidate();
        Raise(node, TreeChange.Released);
    }

    /// <summary>Hides or shows a logged node's children without releasing them.</summary>
    public void SetCollapsed(TreeNode node, bool collapsed)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.IsCollapsed == collapsed)
        {
            return;
        }

        node.IsCollapsed = collapsed;
        Invalidate();
        Raise(node, TreeChange.Collapsed);
    }

    /// <summary>The logged node with this path, or null.</summary>
    public TreeNode? Find(string path) => Find(Root, path);

    /// <summary>
    /// Logs the nodes on the way from the root to <paramref name="path"/>
    /// (those only, not their branches), expanding them, and returns the
    /// deepest node reached: the path's own node, or its nearest ancestor when
    /// a step is missing or cannot be read. Paths compare with
    /// <paramref name="comparison"/> (the provider's case rules); <c>\</c> and
    /// <c>/</c> both separate. A path outside the root's own (a container of
    /// another drive that the source put in this tree) starts from the deepest
    /// node already in the tree that is on its way.
    /// </summary>
    public async Task<TreeNode> RevealAsync(string path, StringComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(path);
        var target = path.TrimEnd('\\', '/');
        var node = IsOnTheWay(Root.Item.Path.TrimEnd('\\', '/'), target, comparison) ? Root : Nearest(Root, target, comparison) ?? Root;
        while (!string.Equals(node.Item.Path.TrimEnd('\\', '/'), target, comparison))
        {
            await LogAsync(node); // No ConfigureAwait(false): the model is mutated on the caller's (UI) context.
            var next = node.ChildList.FirstOrDefault(child => IsOnTheWay(child.Item.Path.TrimEnd('\\', '/'), target, comparison));
            if (next is null)
            {
                return node;
            }

            SetCollapsed(node, false);
            node = next;
        }

        return node;
    }

    // The deepest node under `node` whose path is the target's or one of its ancestors'.
    private static TreeNode? Nearest(TreeNode node, string target, StringComparison comparison)
    {
        TreeNode? nearest = null;
        foreach (var child in node.ChildList)
        {
            var found = Nearest(child, target, comparison)
                ?? (IsOnTheWay(child.Item.Path.TrimEnd('\\', '/'), target, comparison) ? child : null);
            if (found is not null && (nearest is null || found.Item.Path.Length > nearest.Item.Path.Length))
            {
                nearest = found;
            }
        }

        return nearest;
    }

    // Whether a node is the target or one of its ancestors.
    private static bool IsOnTheWay(string node, string target, StringComparison comparison) =>
        target.StartsWith(node, comparison) && (target.Length == node.Length || target[node.Length] is '\\' or '/');

    private async Task RefreshAfterAsync(TreeNode node, Task running)
    {
        await running; // No ConfigureAwait(false): the model is mutated on the caller's (UI) context.
        node.PendingRefresh = null;
        if (node.State == NodeState.Logged)
        {
            await LogAsync(node);
        }
    }

    private async Task LoadCoreAsync(TreeNode node, CancellationTokenSource cancellation)
    {
        IReadOnlyList<TreeItem> items;
        try
        {
            // No ConfigureAwait(false): the rest runs on the caller's (UI) context.
            var reading = _source.GetChildrenAsync(node.Item, cancellation.Token);
            node.Reading = reading;
            items = await reading;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return; // Released meanwhile; Release already reset the node.
        }
#pragma warning disable CA1031 // Any provider failure (access denied, offline drive) is recorded on the node, not thrown.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (node.LoadCancellation == cancellation)
            {
                node.Error = ex;
                node.State = node.ChildList.Count > 0 ? NodeState.Logged : NodeState.Unlogged;
                Raise(node, TreeChange.State);
            }

            return;
        }
        finally
        {
            if (node.LoadCancellation == cancellation)
            {
                node.LoadCancellation = null;
            }

            cancellation.Dispose();
        }

        if (cancellation.IsCancellationRequested || node.State != NodeState.Loading)
        {
            return;
        }

        Merge(node, items);
        node.State = NodeState.Logged;
        node.Error = null;
        Invalidate();
        Raise(node, TreeChange.Children);
    }

    /// <summary>Replaces the children with <paramref name="items"/>, keeping existing nodes (and their subtrees) by path.</summary>
    private void Merge(TreeNode node, IReadOnlyList<TreeItem> items)
    {
        var existing = node.ChildList.ToDictionary(c => c.Item.Path, StringComparer.Ordinal);
        var children = new List<TreeNode>(items.Count);
        foreach (var item in items.OrderBy(i => i, Order))
        {
            if (existing.Remove(item.Path, out var kept))
            {
                kept.Item = item;
                children.Add(kept);
            }
            else
            {
                children.Add(new TreeNode(item, node));
            }
        }

        foreach (var gone in existing.Values)
        {
            CancelLoads(gone);
        }

        node.ChildList.Clear();
        node.ChildList.AddRange(children);
    }

    private static void CancelLoads(TreeNode node)
    {
        if (node.LoadCancellation is { } cancellation)
        {
            cancellation.Cancel();
            node.LoadCancellation = null;
        }

        foreach (var child in node.ChildList)
        {
            CancelLoads(child);
        }
    }

    private static TreeNode? Find(TreeNode node, string path)
    {
        if (string.Equals(node.Item.Path, path, StringComparison.Ordinal))
        {
            return node;
        }

        foreach (var child in node.ChildList)
        {
            if (Find(child, path) is { } hit)
            {
                return hit;
            }
        }

        return null;
    }

    private List<TreeNode> Flatten()
    {
        var rows = new List<TreeNode>();
        Add(Root);
        return rows;

        void Add(TreeNode node)
        {
            rows.Add(node);
            if (!node.IsCollapsed)
            {
                foreach (var child in node.ChildList)
                {
                    Add(child);
                }
            }
        }
    }

    private void Invalidate() => _rows = null;

    /// <summary>
    /// Gives <paramref name="node"/> the object read for it (<see cref="TreeItem.Data"/>),
    /// when its item was made without reading anything (a drive's root,
    /// logged from the UI thread). Call on the UI thread.
    /// </summary>
    public void Describe(TreeNode node, object? data)
    {
        ArgumentNullException.ThrowIfNull(node);
        node.Item = node.Item with { Data = data };
        Raise(node, TreeChange.Item);
    }

    private void Raise(TreeNode node, TreeChange change) => Changed?.Invoke(this, new TreeChangedEventArgs(node, change));
}
