using System.Management.Automation;
using PwrZTree.Terminal;
using PwrZTree.Widgets;

namespace PwrZTree;

/// <summary>
/// Folder decorations from the user's own <c>prompt</c> function (oh-my-posh,
/// Starship, posh-git or hand-written): for each folder, PwrZTree renders the
/// prompt there and shows, next to the folder's name, the segments that
/// differ from its parent's prompt, which in practice is a repository root's
/// branch and state.
/// </summary>
/// <remarks>
/// <para>
/// A prompt is rendered with <c>Push-Location</c>, <c>prompt</c>,
/// <c>Pop-Location</c> in the user's runspace, so it must run on its pipeline
/// thread (the UI thread). <c>LocationChangedAction</c> is suspended
/// meanwhile, so location hooks (zoxide and similar) do not record every row,
/// and <c>$LASTEXITCODE</c> is put back. Everything the prompt emits is
/// captured (<c>6&gt;&amp;1</c> for <c>Write-Host</c> prompts); nothing
/// reaches the screen.
/// </para>
/// <para>
/// Rendering takes 50 to 120 ms, so it is never done while drawing:
/// <see cref="DecorationFor"/> answers from the cache and queues what is
/// missing, and the host calls <see cref="RenderNext"/> once per idle frame.
/// </para>
/// </remarks>
public sealed class FolderPrompts
{
    // In a scope of its own: InvokeScript with a session state dot-sources,
    // which left $Path, $text, $out... in the user's scope.
    private const string RenderScript = """
        & {
            param($Path)
            $commands = $ExecutionContext.InvokeCommand
            $hook = $commands.LocationChangedAction
            $exitCode = $global:LASTEXITCODE
            $commands.LocationChangedAction = $null
            try {
                Push-Location -LiteralPath $Path
                try {
                    $text = foreach ($out in (prompt 6>&1)) {
                        if ($out -is [System.Management.Automation.InformationRecord] -and
                            $out.MessageData -is [System.Management.Automation.HostInformationMessage]) {
                            $out.MessageData.Message
                            if (-not $out.MessageData.NoNewLine) { "`n" }
                        }
                        else { "$out" }
                    }
                    -join $text
                }
                finally { Pop-Location }
            }
            finally {
                $commands.LocationChangedAction = $hook
                $global:LASTEXITCODE = $exitCode
            }
        } @args
        """;

    private readonly SessionState _session;
    private readonly ScriptBlock _render = ScriptBlock.Create(RenderScript);
    private readonly Dictionary<string, ForeignText> _prompts = new(LiveTree.PathComparer);
    private readonly List<string> _queue = [];
    private readonly HashSet<string> _queued = new(LiveTree.PathComparer);

    /// <summary>Decorations from the prompt of <paramref name="session"/> (the user's).</summary>
    public FolderPrompts(SessionState session) =>
        _session = session ?? throw new ArgumentNullException(nameof(session));

    /// <summary>Folders waiting to be rendered.</summary>
    public int Pending => _queue.Count;

    /// <summary>A prompt failed in a folder (shown as no decoration).</summary>
    public event EventHandler<LocationSyncFailedEventArgs>? Failed;

    /// <summary>
    /// The decoration of <paramref name="node"/>: what its prompt shows that
    /// its parent's does not, or null. Never renders; queues the node and its
    /// parent when they are not cached. The root has no parent and gets none.
    /// </summary>
    public ForeignText? DecorationFor(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Parent is not { } parent)
        {
            return null;
        }

        var mine = Cached(node.Item.Path);
        var theirs = Cached(parent.Item.Path);
        if (mine is null || theirs is null)
        {
            return null;
        }

        var difference = Difference(mine, theirs, node.Item.Name);
        return difference.IsBlank ? null : difference;
    }

    /// <summary>Renders the oldest queued folder; false when there was none.</summary>
    public bool RenderNext()
    {
        if (_queue.Count == 0)
        {
            return false;
        }

        var path = _queue[0];
        _queue.RemoveAt(0);
        _queued.Remove(path);
        _prompts[path] = Render(path);
        return true;
    }

    /// <summary>Forgets <paramref name="node"/>'s prompt and its ancestors' (a change inside a repository changes the root's state).</summary>
    public void Invalidate(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        for (var n = node; n is not null; n = n.Parent)
        {
            _prompts.Remove(n.Item.Path);
        }
    }

    /// <summary>Forgets every prompt (e.g. after the user's prompt or theme changed).</summary>
    public void Clear() => _prompts.Clear();

    /// <summary>
    /// The prompt rendered in <paramref name="path"/>, reduced to its first
    /// line of text and colours. Must run on the user's pipeline thread.
    /// </summary>
    public ForeignText Render(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        try
        {
            var output = _session.InvokeCommand.InvokeScript(_session, _render, path);
            return ForeignText.FromVt(string.Concat(output.Select(o => o?.BaseObject as string ?? o?.ToString())));
        }
        catch (RuntimeException ex)
        {
            Failed?.Invoke(this, new LocationSyncFailedEventArgs(path, ex));
            return ForeignText.Empty;
        }
    }

    /// <summary>
    /// The segments of <paramref name="folder"/>'s prompt that are not in
    /// <paramref name="parent"/>'s, without the path (the tree shows it: the
    /// segment that ends with the folder's <paramref name="name"/>, give or\n    /// take punctuation), and
    /// without separators that lead nowhere (a one-character segment, such
    /// as a powerline arrow, is kept only before a kept segment).
    /// </summary>
    /// <remarks>
    /// Segments are compared as strings (text and colours), never measured.
    /// Inside a repository every folder shows the same branch as its parent,
    /// so only the repository's root keeps it.
    /// </remarks>
    public static ForeignText Difference(ForeignText folder, ForeignText parent, string name)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(name);
        var segments = folder.Segments();
        var inParent = parent.Segments().ToHashSet();
        var keep = new bool[segments.Count];
        for (var i = segments.Count - 1; i >= 0; i--)
        {
            var segment = segments[i];
            var shown = segment.PlainText.Trim();
            if (inParent.Contains(segment) || shown.Length == 0 || IsPath(shown, name))
            {
                continue;
            }

            keep[i] = shown.Length > 1 || (i + 1 < segments.Count && keep[i + 1]);
        }

        return ForeignText.Join(segments.Where((_, i) => keep[i]));
    }

    // The path segment ends with the folder's name, give or take the
    // prompt's punctuation ("PS C:\src\repo> ", "~/src/repo $").
    private static bool IsPath(string shown, string name)
    {
        static string Core(string s)
        {
            var end = s.Length;
            while (end > 0 && !char.IsLetterOrDigit(s[end - 1]))
            {
                end--;
            }

            return s[..end].TrimStart();
        }
        var core = Core(name);
        return core.Length > 0 && Core(shown).EndsWith(core, StringComparison.OrdinalIgnoreCase);
    }

    private ForeignText? Cached(string path)
    {
        if (_prompts.TryGetValue(path, out var prompt))
        {
            return prompt;
        }

        if (_queued.Add(path))
        {
            _queue.Add(path);
        }

        return null;
    }
}
