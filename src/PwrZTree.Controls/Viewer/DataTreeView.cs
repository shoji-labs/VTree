using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>
/// The viewer for structured data (a JSON or XML document, a database): its
/// objects, members and elements as a tree, values beside their names, then
/// the viewer's status and command lines.
/// </summary>
/// <remarks>
/// The tree is a <see cref="TreeView"/> over the document's
/// <see cref="TreeModel"/>, so its keys are the tree's (arrows, <c>+</c>,
/// <c>*</c>, <c>-</c>, Enter, double-click); <see cref="DataTreeController"/>
/// adds the viewer's own (<c>Q</c>, Esc, <c>R</c>).
/// </remarks>
public sealed class DataTreeView : Element
{
    /// <summary>A view of <paramref name="model"/>, its root expanded as it is read.</summary>
    public DataTreeView(TreeModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Tree = Add(new TreeView(model) { ThemeColors = DataColors });
    }

    /// <summary>The colours of a document's tree: values in the theme's value colour.</summary>
    public static TreeViewColors DataColors(Theme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return TreeViewColors.From(theme) with { Detail = Theme.On(theme.Value, theme.Container) };
    }

    /// <summary>The tree (focus it, not this element).</summary>
    public TreeView Tree { get; }

    /// <summary>The host has another view of the same item (its raw text): <c>R</c> switches.</summary>
    public bool CanSwitch { get; set; }

    /// <summary>What the source says of itself (records read so far, a parse error), or null.</summary>
    public Func<string?>? Status { get; set; }

    /// <summary>Where the cursor is, for the status line; by default as PowerShell reaches a member: <c>[0].Tags[1]</c>.</summary>
    public Func<TreeNode, string> Place { get; set; } = DefaultPlace;

    /// <summary>Colours of the status and command lines.</summary>
    public ViewerColors Colors { get => _colors ?? ViewerColors.From(Theme); set => _colors = value; }

    private ViewerColors? _colors;

    /// <summary>The command line at the bottom.</summary>
    public CommandLine Commands => new("VIEW", ViewerCommands.With(this, CanSwitch
        ? ["&Text", "&Hex", "&Dump", "{←→} Collapse/Expand", "{+} Expand", "{*} All", "{-} Collapse", "&Quit"]
        : ["{←→} Collapse/Expand", "{+} Expand", "{*} All", "{-} Collapse", "&Quit"]));

    private static string DefaultPlace(TreeNode node)
    {
        var names = new List<string>();
        for (var n = node; n.Parent is not null; n = n.Parent)
        {
            names.Add(n.Item.Name.TrimEnd(':'));
        }

        if (names.Count == 0)
        {
            return node.Item.Name;
        }

        names.Reverse();
        var place = new System.Text.StringBuilder();
        foreach (var name in names)
        {
            place.Append(place.Length == 0 || name.StartsWith('[') ? "" : ".").Append(name);
        }

        return place.ToString();
    }

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        var rows = Math.Max(1, finalSize.Height - (finalSize.Height >= 4 ? 2 : 1));
        Tree.Measure(new Size(finalSize.Width, rows));
        Tree.Arrange(new Rect(0, 0, rows, finalSize.Width));
        return finalSize;
    }

    /// <inheritdoc/>
    public override void Render(Canvas canvas)
    {
        canvas.Clear(Colors.Text);
        if (canvas.Height < 2)
        {
            return;
        }

        var status = Tree.Bounds.Height;
        var column = canvas.Write(status, 0, TextCells.Truncate(Place(Tree.Cursor), Math.Max(0, canvas.Width / 2)), Colors.Value);
        if (Status?.Invoke() is { Length: > 0 } said)
        {
            var shown = TextCells.Truncate(said, Math.Max(0, canvas.Width - column - 2));
            canvas.Write(status, canvas.Width - TextCells.Width(shown), shown, Colors.Status);
        }

        if (canvas.Height >= 4)
        {
            ViewerView.DrawCommands(canvas, status + 1, Commands, Colors);
        }
    }
}

/// <summary>The raw viewer asked for in one of its modes (the binary views stay one key away from a tree or a grid).</summary>
public sealed class ViewModeEventArgs(ViewMode mode) : EventArgs
{
    /// <summary>The mode.</summary>
    public ViewMode Mode { get; } = mode;

    /// <summary>The raw viewer's mode letters, as in <see cref="ViewerController"/>: A, W, H, D.</summary>
    public static ViewMode? ModeOf(char letter) => char.ToLowerInvariant(letter) switch
    {
        'a' => ViewMode.Alpha,
        'w' => ViewMode.Wrap,
        'h' => ViewMode.Hex,
        'd' => ViewMode.Dump,
        _ => null,
    };
}

/// <summary>
/// The structured viewer's own keys (the tree's are the tree's): <c>Q</c> or
/// Esc close it, <c>R</c> switches to the raw text. Moves at the tree's
/// edges stay in the viewer.
/// </summary>
public sealed class DataTreeController
{
    /// <summary>Attaches to <paramref name="view"/>'s routed events (they bubble up from its tree).</summary>
    public DataTreeController(DataTreeView view)
    {
        View = view ?? throw new ArgumentNullException(nameof(view));
        Tree = new TreeController(view.Tree) { JumpsByName = false };
        view.KeyPressed += OnKey;
        view.PreviewNavigate += OnPreviewNavigate;
        view.Navigate += OnNavigate;
    }

    /// <summary>The view controlled.</summary>
    public DataTreeView View { get; }

    /// <summary>The tree's own controller.</summary>
    public TreeController Tree { get; }

    /// <summary>Raised when the viewer is to close (Esc, Q).</summary>
    public event EventHandler? Closed;

    /// <summary>Raised for <c>R</c> when the view can switch (<see cref="DataTreeView.CanSwitch"/>).</summary>
    public event EventHandler? SwitchRequested;

    /// <summary>Raised for <c>T</c> when the view can switch: the file's text (the raw view in a text mode).</summary>
    public event EventHandler? TextRequested;

    /// <summary>Raised for the raw viewer's mode letters (<c>A</c>, <c>W</c>, <c>H</c>, <c>D</c>): its view, in that mode.</summary>
    public event EventHandler<ViewModeEventArgs>? RawRequested;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key.Key != KeyCode.Character || (e.Key.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0)
        {
            return;
        }

        var letter = char.ToLowerInvariant(e.Key.Character);
        if (letter == 'q')
        {
            Closed?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
        else if (View.CanSwitch && letter == 't')
        {
            TextRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
        else if (View.CanSwitch && letter == 'r')
        {
            SwitchRequested?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
        else if (View.CanSwitch && ViewModeEventArgs.ModeOf(letter) is { } mode)
        {
            RawRequested?.Invoke(this, new ViewModeEventArgs(mode));
            e.Handled = true;
        }
    }

    // Right expands (reading a node not read yet), then goes in; Left
    // collapses, then goes out: as in most tree views, rather than the
    // directory tree's parent and first child.
    private void OnPreviewNavigate(object? sender, NavigateEventArgs e)
    {
        var tree = View.Tree;
        var node = tree.Cursor;
        var expanded = node.State == NodeState.Logged && !node.IsCollapsed && node.Children.Count > 0;
        switch (e.Action)
        {
            case NavigationAction.Right when node.Item.IsLeaf:
                break;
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

    private void OnNavigate(object? sender, NavigateEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (e.Action == NavigationAction.Back)
        {
            Closed?.Invoke(this, EventArgs.Empty);
        }

        e.Handled = true; // a move with nowhere to go stays in the viewer
    }
}
