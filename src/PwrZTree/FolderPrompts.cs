using System.Management.Automation;
using ShojiTty.Terminal;
using PwrZTree.Controls;
using ShojiTty.Controls;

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
/// Prompts are rendered **off the UI thread** (user, 2026-10-26: "the
/// integration with ohmyposh is happening in the main/ui thread and is
/// blocking it"), in a <see cref="ConsoleSpace"/> of their own: a runspace
/// on its own thread that loaded the user's profiles, so its
/// <c>prompt</c> is theirs (oh-my-posh's, Starship's...). A prompt
/// function defined at the prompt and not in a profile is not there. A
/// prompt is rendered with <c>Push-Location</c>, <c>prompt</c>,
/// <c>Pop-Location</c> in that space; <c>LocationChangedAction</c> is
/// suspended meanwhile, so location hooks (zoxide and similar) do not
/// record every row, and <c>$LASTEXITCODE</c> is put back. Everything the
/// prompt emits is captured (<c>6&gt;&amp;1</c> for <c>Write-Host</c>
/// prompts); nothing reaches the screen. The user's session is never touched.
/// </para>
/// <para>
/// Rendering takes 50 to 120 ms (oh-my-posh starts a process), one folder at
/// a time: <see cref="DecorationFor"/> answers from the cache and queues
/// what is missing, the host calls <see cref="RenderNext"/> after each frame,
/// which starts the next render when none is running, and
/// <see cref="Rendered"/> says when one arrived (on the caller's context:
/// the UI thread), so the host draws again. The queue and the cache belong
/// to the UI thread.
/// </para>
/// </remarks>
public sealed class FolderPrompts : IDisposable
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

    private readonly SessionState _user;
    private readonly Func<ConsoleSpace> _start;
    private readonly Dictionary<string, ForeignText> _prompts = new(LiveTree.PathComparer);
    private readonly List<string> _queue = [];
    private readonly HashSet<string> _queued = new(LiveTree.PathComparer);
    private ConsoleSpace? _space;
    private bool _rendering;

    /// <summary>
    /// Decorations from the prompt of the space <paramref name="start"/>
    /// makes, when the first folder is rendered (in the session:
    /// <see cref="ConsoleSpace.Start"/> with the user's profiles, called on
    /// the user's pipeline thread), for folders of <paramref name="user"/>'s
    /// drives: each is mirrored into the space before its first render (a
    /// drive made with <c>New-PSDrive</c> is not there otherwise).
    /// </summary>
    public FolderPrompts(SessionState user, Func<ConsoleSpace> start)
    {
        _user = user ?? throw new ArgumentNullException(nameof(user));
        _start = start ?? throw new ArgumentNullException(nameof(start));
    }

    /// <summary>Folders waiting to be rendered.</summary>
    public int Pending => _queue.Count;

    /// <summary>A folder's prompt is being rendered now.</summary>
    public bool IsRendering => _rendering;

    /// <summary>A prompt failed in a folder (shown as no decoration).</summary>
    public event EventHandler<LocationSyncFailedEventArgs>? Failed;

    /// <summary>A folder's prompt arrived (on the context <see cref="RenderNext"/> was called on): draw again.</summary>
    public event EventHandler? Rendered;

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

    /// <summary>
    /// Starts rendering the oldest queued folder in the prompts' space, unless
    /// one is rendering; false when nothing started. Never waits.
    /// </summary>
    public bool RenderNext()
    {
        if (_rendering || _queue.Count == 0)
        {
            return false;
        }

        var path = _queue[0];
        _queue.RemoveAt(0);
        _queued.Remove(path);
        _rendering = true;
        _ = StoreAsync(path);
        return true;
    }

    /// <summary>Renders every queued folder, one after the other (for tests and screenshots).</summary>
    public async Task RenderPendingAsync()
    {
        while (_queue.Count > 0 || _rendering)
        {
            if (!RenderNext())
            {
                await Task.Yield();
            }

            while (_rendering)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(5));
            }
        }
    }

    // Resumes on the caller's context (the UI thread), which owns the cache.
    private async Task StoreAsync(string path)
    {
        var (text, error) = await RenderAsync(path);
        _rendering = false;
        if (error is not null)
        {
            Failed?.Invoke(this, new LocationSyncFailedEventArgs(path, error));
        }

        _prompts[path] = text;
        Rendered?.Invoke(this, EventArgs.Empty);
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
    /// line of text and colours, or empty and why it failed. Runs in the
    /// prompts' space (started on the first call, on the caller's thread:
    /// the user's pipeline thread); the caller's thread only awaits.
    /// </summary>
    public Task<(ForeignText Text, RuntimeException? Error)> RenderAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        _space ??= _start();
        var drive = DriveSpec.Of(_user, path); // on the user's thread, before the space runs
        return _space.InvokeAsync(session =>
        {
            try
            {
                ConsoleSpace.Mirror(session, drive);
                var output = session.InvokeCommand.InvokeScript(session, ScriptBlock.Create(RenderScript), path);
                return (ForeignText.FromVt(string.Concat(output.Select(o => o?.BaseObject as string ?? o?.ToString()))), (RuntimeException?)null);
            }
            catch (RuntimeException ex)
            {
                return (ForeignText.Empty, ex);
            }
        });
    }

    /// <summary>Closes the prompts' space.</summary>
    public void Dispose() => _space?.Dispose();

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
