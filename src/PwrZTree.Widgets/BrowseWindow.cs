using PwrZTree.Terminal;

namespace PwrZTree.Widgets;

/// <summary>A drive the browse window can show: its name and its tree.</summary>
/// <param name="Name">What the title says (<c>C:</c>).</param>
/// <param name="Open">
/// The drive's tree, the one the Directory window shows: asked for when the
/// window first shows the drive, so a drive not logged yet is logged then
/// (ZTW: logging done in Browse changes the real tree).
/// </param>
public sealed record BrowseDrive(string Name, Func<TreeModel> Open)
{
    /// <summary>A drive whose tree is already there.</summary>
    public BrowseDrive(string name, TreeModel model)
        : this(name, () => model)
    {
    }
}

/// <summary>
/// ZTW's Browse window (spec §1.9: F2 at a path prompt): a tree picker in
/// inverted colours over the logged drives' own trees, so what is logged
/// here is logged there too. Enter chooses the highlighted container, Esc
/// leaves; <c>&lt;</c> and <c>&gt;</c> change drive; F4 asks the host for the
/// current directory again; Right logs and expands, Left collapses; the
/// tree's own keys (<c>+</c>, <c>*</c>, Home, End, PgUp, PgDn, Tab) work,
/// unlogging and releasing do not.
/// </summary>
public sealed class BrowseWindow : Element
{
    /// <summary>The window's colours: the tree's, inverted.</summary>
    public static TreeViewColors Inverted { get; } = new()
    {
        Normal = Style.Colors(Color.Black, Color.Cyan),
        Highlight = Style.Colors(Color.BrightWhite, Color.Blue),
        Detail = Style.Colors(Color.Black, Color.Cyan),
        Error = Style.Colors(Color.Red, Color.Cyan),
        Changed = Style.Colors(Color.BrightWhite, Color.Cyan),
        Busy = Style.Colors(Color.Blue, Color.Cyan),
    };

    private TreeView? _tree;

    /// <summary>A window over <paramref name="drives"/>, showing <paramref name="drive"/>.</summary>
    public BrowseWindow(IReadOnlyList<BrowseDrive> drives, int drive)
    {
        Drives = drives is { Count: > 0 } ? drives : throw new ArgumentException("Browse needs a drive.", nameof(drives));
        IsFocusScope = true;
        ZIndex = int.MaxValue;
        KeyPressed += OnKey;
        PreviewKeyPressed += OnPreviewKey;
        PreviewNavigate += OnPreviewNavigate;
        Navigate += (s, e) =>
        {
            if (e.Action == NavigationAction.Back)
            {
                Cancelled?.Invoke(this, EventArgs.Empty);
            }

            e.Handled = true; // moves at the tree's edges stay here
        };
        Show(Math.Clamp(drive, 0, drives.Count - 1));
    }

    /// <summary>The drives, in the order <c>&lt;</c> and <c>&gt;</c> step through them.</summary>
    public IReadOnlyList<BrowseDrive> Drives { get; }

    /// <summary>The drive shown.</summary>
    public int Drive { get; private set; }

    /// <summary>The tree shown (focus it).</summary>
    public TreeView Tree => _tree!;

    /// <summary>Frame and words.</summary>
    public Style Text { get; set; } = Style.Colors(Color.Black, Color.Cyan);

    /// <summary>Keys.</summary>
    public Style Key { get; set; } = Style.Colors(Color.Blue, Color.Cyan);

    /// <summary>Enter: the highlighted container's path.</summary>
    public event EventHandler<string>? Chosen;

    /// <summary>Esc.</summary>
    public event EventHandler? Cancelled;

    /// <summary>The drive changed (<c>&lt;</c>, <c>&gt;</c>): the host may move the cursor to where it was last on it.</summary>
    public event EventHandler? DriveChanged;

    /// <summary>F4: the host moves the cursor to the current directory.</summary>
    public event EventHandler? CurrentRequested;

    /// <summary>Lets go of the trees (call when closing: the drives' models outlive the window).</summary>
    public void Detach() => _tree?.Detach();

    // A tree view of its own over the drive's model: the cursor is the window's.
    private void Show(int drive)
    {
        var focused = _tree is not null && _tree.IsFocused;
        if (_tree is { } old)
        {
            old.Detach();
            Remove(old);
        }

        Drive = drive;
        _tree = Add(new TreeView(Drives[drive].Open()) { Colors = Inverted });
        var controller = new TreeController(_tree);
        controller.Keymap.Remove(new KeyInput(KeyCode.Character, '-')); // the browse window never unlogs
        controller.Keymap.Remove(new KeyInput(KeyCode.Character, '_'));
        if (focused)
        {
            Screen?.Focus.Focus(_tree);
        }
    }

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        var inside = new Rect(1, 1, Math.Max(0, finalSize.Height - 3), Math.Max(0, finalSize.Width - 2));
        Tree.Measure(new Size(inside.Width, inside.Height));
        Tree.Arrange(inside);
        return finalSize;
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        var width = canvas.Width;
        var height = canvas.Height;
        if (width < 4 || height < 4)
        {
            return;
        }

        canvas.Clear(Text);
        var title = $" Browse {Drives[Drive].Name} ";
        canvas.Write(0, 0, "┌" + new string('─', width - 2) + "┐", Text);
        canvas.Write(0, Math.Max(1, (width - TextCells.Width(title)) / 2), TextCells.Truncate(title, width - 2), Text);
        for (var row = 1; row < height - 1; row++)
        {
            canvas.Write(row, 0, "│", Text);
            canvas.Write(row, width - 1, "│", Text);
        }

        canvas.Write(height - 1, 0, "└" + new string('─', width - 2) + "┘", Text);
        var column = 2;
        foreach (var command in new[] { "{◄─┘} Choose", "{Esc} Cancel", "{→←} Expand/Collapse", "{+*} Log", "{< >} Drive", "{F4} Current" })
        {
            foreach (var (text, isKey) in CommandMenu.Parse(command))
            {
                column = canvas.Write(height - 2, column, text, isKey ? Key : Text);
            }

            column += 2;
        }
    }

    // Enter chooses whatever is highlighted (logged or not): it is the window's, not the tree's.
    private void OnPreviewKey(object? sender, KeyEventArgs e)
    {
        if (e.Key.Key == KeyCode.Enter && e.Key.Modifiers == KeyModifiers.None)
        {
            Chosen?.Invoke(this, Tree.Cursor.Item.Path);
            e.Handled = true;
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        switch (e.Key.Key)
        {
            case KeyCode.Character when e.Key.Character is '<' or '>' && Drives.Count > 1:
                Show((Drive + (e.Key.Character == '>' ? 1 : Drives.Count - 1)) % Drives.Count);
                DriveChanged?.Invoke(this, EventArgs.Empty);
                break;
            case KeyCode.F4:
                CurrentRequested?.Invoke(this, EventArgs.Empty);
                break;
        }

        // Modal: no key reaches the windows behind (Q there would quit). Arrows,
        // Enter, Esc and Tab become navigation, which the window handles too.
        e.Handled = e.Key.Key is not (KeyCode.Up or KeyCode.Down or KeyCode.Left or KeyCode.Right or KeyCode.Escape or KeyCode.Tab);
    }

    // Right reads and shows a container's children, then goes in; Left hides them, then goes out.
    private void OnPreviewNavigate(object? sender, NavigateEventArgs e)
    {
        var tree = Tree;
        var node = tree.Cursor;
        var expanded = node.State == NodeState.Logged && !node.IsCollapsed && node.Children.Count > 0;
        switch (e.Action)
        {
            case NavigationAction.Right when node.State != NodeState.Logged:
                _ = tree.Model.LogAsync(node);
                break;
            case NavigationAction.Right when node.IsCollapsed:
                tree.Model.SetCollapsed(node, false);
                break;
            case NavigationAction.Right when expanded:
                tree.MoveTo(node.Children[0]);
                break;
            case NavigationAction.Left when expanded:
                tree.Model.SetCollapsed(node, true);
                break;
            case NavigationAction.Left when node.Parent is { } parent:
                tree.MoveTo(parent);
                break;
            case NavigationAction.Left or NavigationAction.Right:
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
