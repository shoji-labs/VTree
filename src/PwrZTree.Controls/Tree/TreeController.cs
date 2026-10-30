using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>What a key can do in the tree.</summary>
public enum TreeCommand
{
    /// <summary>Previous line.</summary>
    Up,

    /// <summary>Next line.</summary>
    Down,

    /// <summary>The parent container.</summary>
    Parent,

    /// <summary>The first child.</summary>
    FirstChild,

    /// <summary>Next sibling (same depth).</summary>
    NextSibling,

    /// <summary>Previous sibling (same depth).</summary>
    PreviousSibling,

    /// <summary>The first line.</summary>
    Home,

    /// <summary>The last line.</summary>
    End,

    /// <summary>ZTW PgUp.</summary>
    PageUp,

    /// <summary>ZTW PgDn.</summary>
    PageDown,

    /// <summary>Log or re-log the current container (ZTW <c>+</c>).</summary>
    Log,

    /// <summary>Log the whole branch (ZTW <c>*</c>).</summary>
    LogBranch,

    /// <summary>Release the branch (ZTW <c>-</c>).</summary>
    Release,

    /// <summary>Log if unlogged; otherwise raise <see cref="TreeController.Activated"/> (ZTW Enter).</summary>
    Activate,

    /// <summary>Expand or collapse: log an unlogged node, otherwise show or hide its children (double-click).</summary>
    Toggle,

    /// <summary>Open the context menu on the cursor (Shift+F10, the right button).</summary>
    ContextMenu,

    /// <summary>Hide or show the cursor's logged children, without releasing them (ZTW F6).</summary>
    ToggleChildren,

    /// <summary>Hide or show the cursor's logged grandchildren, without releasing them (ZTW F5).</summary>
    ToggleGrandchildren,
}

/// <summary>A tree node event.</summary>
public sealed class TreeNodeEventArgs(TreeNode node) : EventArgs
{
    /// <summary>The node.</summary>
    public TreeNode Node { get; } = node;
}

/// <summary>A context menu was asked for on a node, at a screen position.</summary>
public sealed class TreeContextEventArgs(TreeNode node, int row, int column) : EventArgs
{
    /// <summary>The node (the cursor is on it).</summary>
    public TreeNode Node { get; } = node;

    /// <summary>Screen row where the menu should open.</summary>
    public int Row { get; } = row;

    /// <summary>Screen column where the menu should open.</summary>
    public int Column { get; } = column;
}

/// <summary>
/// The tree's Controller (MVC): turns input on a <see cref="TreeView"/> into
/// view-state changes and model actions. Keys go through <see cref="Keymap"/>
/// (data, rebindable); arrows and gamepads arrive as <c>Navigate</c> intents,
/// so focus leaves the tree when a move has nowhere to go.
/// </summary>
public sealed class TreeController
{
    /// <summary>Attaches to <paramref name="view"/>'s routed events.</summary>
    public TreeController(TreeView view)
    {
        View = view ?? throw new ArgumentNullException(nameof(view));
        view.KeyPressed += OnKey;
        view.Navigate += OnNavigate;
        view.Wheel += OnWheel;
        view.Click += OnClick;
    }

    /// <summary>The view controlled.</summary>
    public TreeView View { get; }

    /// <summary>Key → command. Arrows are not here: they arrive as navigation (but can be bound here to override).</summary>
    public Dictionary<KeyInput, TreeCommand> Keymap { get; } = DefaultKeymap();

    /// <summary>
    /// Shift with a letter, or a digit, goes to the next container starting
    /// with it (<see cref="SpellSearch"/>); false leaves those keys to the
    /// tree's host (the viewer's tree, whose letters are commands in either case).
    /// </summary>
    public bool JumpsByName { get; set; } = true;

    /// <summary>Rows per wheel notch.</summary>
    public int WheelRows { get; set; } = 3;

    /// <summary>Enter on a logged container (the host opens its items).</summary>
    public event EventHandler<TreeNodeEventArgs>? Activated;

    /// <summary>
    /// A right click or Shift+F10 on a node. The host shows a
    /// <see cref="ShojiTty.Controls.ContextMenu"/>, typically <see cref="MenuFor"/>
    /// plus its own operations.
    /// </summary>
    public event EventHandler<TreeContextEventArgs>? ContextRequested;

    /// <summary>ZTW's tree keys.</summary>
    public static Dictionary<KeyInput, TreeCommand> DefaultKeymap() => new()
    {
        [new KeyInput(KeyCode.Home)] = TreeCommand.Home,
        [new KeyInput(KeyCode.End)] = TreeCommand.End,
        [new KeyInput(KeyCode.PageUp)] = TreeCommand.PageUp,
        [new KeyInput(KeyCode.PageDown)] = TreeCommand.PageDown,
        [new KeyInput(KeyCode.Backspace)] = TreeCommand.Parent,
        [new KeyInput(KeyCode.Tab)] = TreeCommand.NextSibling,
        [new KeyInput(KeyCode.Tab, '\0', KeyModifiers.Shift)] = TreeCommand.PreviousSibling,
        [new KeyInput(KeyCode.Character, ' ')] = TreeCommand.Down,
        [new KeyInput(KeyCode.Character, '+')] = TreeCommand.Log,
        [new KeyInput(KeyCode.Character, '=')] = TreeCommand.Log,
        [new KeyInput(KeyCode.Character, '*')] = TreeCommand.LogBranch,
        [new KeyInput(KeyCode.Character, '-')] = TreeCommand.Release,
        [new KeyInput(KeyCode.Character, '_')] = TreeCommand.Release,
        [new KeyInput(KeyCode.F10, '\0', KeyModifiers.Shift)] = TreeCommand.ContextMenu,
        [new KeyInput(KeyCode.F5)] = TreeCommand.ToggleGrandchildren,
        [new KeyInput(KeyCode.F6)] = TreeCommand.ToggleChildren,
    };

    /// <summary>The tree's own commands for a node, each with its key, for a context menu.</summary>
    public IReadOnlyList<MenuItem> MenuFor(TreeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var expanded = node.State == NodeState.Logged && !node.IsCollapsed && node.Children.Count > 0;
        return
        [
            new(expanded ? "Collapse" : "Expand", () => Run(node, TreeCommand.Toggle)),
            new("Log branch", () => Run(node, TreeCommand.LogBranch)) { Key = '*' },
            new("Re-log", () => Run(node, TreeCommand.Log)) { Key = '+' },
            new("Release", () => Run(node, TreeCommand.Release)) { Key = '-', IsEnabled = node.State != NodeState.Unlogged },
        ];
    }

    private void Run(TreeNode node, TreeCommand command)
    {
        View.MoveTo(node);
        Execute(command);
    }

    /// <summary>Runs a command on the cursor; returns whether it applied (false lets navigation move focus on).</summary>
    public bool Execute(TreeCommand command)
    {
        var view = View;
        var node = view.Cursor;
        switch (command)
        {
            case TreeCommand.Up:
                return view.MoveBy(-1);
            case TreeCommand.Down:
                return view.MoveBy(+1);
            case TreeCommand.Parent:
                if (node.Parent is null)
                {
                    return false;
                }

                view.MoveTo(node.Parent);
                return true;
            case TreeCommand.FirstChild:
                if (node.IsCollapsed || node.Children.Count == 0)
                {
                    return false;
                }

                view.MoveTo(node.Children[0]);
                return true;
            case TreeCommand.NextSibling or TreeCommand.PreviousSibling:
                if (node.Parent is { } parent)
                {
                    var siblings = parent.Children;
                    var i = IndexOf(siblings, node) + (command == TreeCommand.NextSibling ? 1 : -1);
                    if (i >= 0 && i < siblings.Count)
                    {
                        view.MoveTo(siblings[i]);
                    }
                }

                return true;
            case TreeCommand.Home:
                view.MoveToIndex(0);
                return true;
            case TreeCommand.End:
                view.MoveToIndex(int.MaxValue);
                return true;
            case TreeCommand.PageUp:
                view.PageUp();
                return true;
            case TreeCommand.PageDown:
                view.PageDown();
                return true;
            case TreeCommand.Log:
                // Failures are recorded on the node by the model, never thrown.
                _ = view.Model.LogAsync(node);
                return true;
            case TreeCommand.LogBranch:
                _ = view.Model.LogBranchAsync(node);
                return true;
            case TreeCommand.Release:
                view.Model.Release(node);
                return true;
            case TreeCommand.Toggle:
                if (node.State != NodeState.Logged)
                {
                    _ = view.Model.LogAsync(node);
                }
                else if (node.Children.Count > 0)
                {
                    view.Model.SetCollapsed(node, !node.IsCollapsed);
                }

                return true;
            case TreeCommand.ToggleChildren:
                if (node.State == NodeState.Logged && node.Children.Count > 0)
                {
                    view.Model.SetCollapsed(node, !node.IsCollapsed);
                }

                return true;
            case TreeCommand.ToggleGrandchildren:
                // All of them one way: hidden while any is shown, else shown.
                var parents = node.Children.Where(c => c.State == NodeState.Logged && c.Children.Count > 0).ToList();
                var hide = parents.Any(c => !c.IsCollapsed);
                foreach (var child in parents)
                {
                    view.Model.SetCollapsed(child, hide);
                }

                if (node.IsCollapsed && !hide)
                {
                    view.Model.SetCollapsed(node, false); // shown grandchildren need their parents shown
                }

                return true;
            case TreeCommand.ContextMenu:
                if (ContextRequested is null)
                {
                    return false;
                }

                var at = view.ScreenBounds;
                var row = at.Row + view.CursorIndex - view.Top;
                ContextRequested(this, new TreeContextEventArgs(node, row, at.Column + 1 + TreeView.Connectors(node).Length));
                return true;
            case TreeCommand.Activate:
                if (node.State != NodeState.Logged)
                {
                    _ = view.Model.LogAsync(node);
                    return true;
                }

                if (Activated is null)
                {
                    return false;
                }

                Activated(this, new TreeNodeEventArgs(node));
                return true;
            default:
                return false;
        }
    }

    private static int IndexOf(IReadOnlyList<TreeNode> list, TreeNode node)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] == node)
            {
                return i;
            }
        }

        return -1;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (Keymap.TryGetValue(e.Key, out var command))
        {
            e.Handled = Execute(command);
        }
        else if (JumpsByName && SpellSearch.CharacterOf(e.Key) is { } first)
        {
            var rows = View.Model.Rows;
            if (SpellSearch.Next(rows, NameOf, View.CursorIndex, first) is >= 0 and var index)
            {
                View.MoveTo(rows[index]);
            }

            e.Handled = true;
        }
    }

    private static string NameOf(TreeNode node) => node.Item.Name;

    private void OnNavigate(object? sender, NavigateEventArgs e)
    {
        TreeCommand? command = e.Action switch
        {
            NavigationAction.Up => TreeCommand.Up,
            NavigationAction.Down => TreeCommand.Down,
            NavigationAction.Left => TreeCommand.Parent,
            NavigationAction.Right => TreeCommand.FirstChild,
            NavigationAction.Accept => TreeCommand.Activate,
            _ => null,
        };
        if (command is { } c)
        {
            e.Handled = Execute(c);
        }
    }

    private void OnWheel(object? sender, WheelEventArgs e)
    {
        View.ScrollBy(-e.Delta * WheelRows);
        e.Handled = true;
    }

    private void OnClick(object? sender, ClickEventArgs e)
    {
        var at = e.PositionIn(View);
        if (View.NodeAt(at.Row) is not { } node)
        {
            return;
        }

        View.MoveTo(node);
        e.Handled = true;
        if (e.Button == MouseButton.Right)
        {
            ContextRequested?.Invoke(this, new TreeContextEventArgs(node, e.Row, e.Column));
            return;
        }

        if (e.Button != MouseButton.Left)
        {
            return;
        }

        if (at.Column == 0)
        {
            // The marker (+, ·): one click expands or collapses. A double-click's
            // second click must not undo it.
            if (e.ClickCount == 1)
            {
                Execute(TreeCommand.Toggle);
            }
        }
        else if (e.IsDoubleClick)
        {
            Execute(TreeCommand.Toggle);
        }
    }
}
