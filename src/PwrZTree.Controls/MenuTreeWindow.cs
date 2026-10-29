using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls;

/// <summary>
/// A menu that is a tree (ZTW's F9 Application Menu, spec §3.5): folders of
/// commands, each command's text beside its name. Enter on a command chooses
/// it (<see cref="Chosen"/>); on a folder, opens or closes it. Right opens,
/// Left closes or goes to the parent; a letter goes to the next item whose
/// name starts with it; Esc leaves. Modal: no key reaches the windows behind.
/// </summary>
public sealed class MenuTreeWindow : Element
{
    /// <summary>A window over <paramref name="model"/> (its root is the menu's title), the root's items shown.</summary>
    public MenuTreeWindow(TreeModel model, string title)
    {
        ArgumentNullException.ThrowIfNull(model);
        Title = title ?? throw new ArgumentNullException(nameof(title));
        IsFocusScope = true;
        ZIndex = int.MaxValue;
        Tree = Add(new TreeView(model) { ThemeColors = TreeViewColors.Popup });
        _ = new TreeController(Tree);
        PreviewKeyPressed += OnPreviewKey;
        KeyPressed += OnKey;
        PreviewNavigate += OnPreviewNavigate;
        Navigate += (s, e) =>
        {
            if (e.Action == NavigationAction.Back)
            {
                Cancelled?.Invoke(this, EventArgs.Empty);
            }

            e.Handled = true;
        };
    }

    /// <summary>The title on the top border.</summary>
    public string Title { get; }

    /// <summary>The menu (focus it).</summary>
    public TreeView Tree { get; }

    /// <summary>Frame and words.</summary>
    public Style Text { get => _text ?? Theme.Popup; set => _text = value; }

    private Style? _text;

    /// <summary>Keys.</summary>
    public Style Key { get => _key ?? Theme.PopupKey; set => _key = value; }

    private Style? _key;

    /// <summary>Enter on a command (a leaf).</summary>
    public event EventHandler<TreeNodeEventArgs>? Chosen;

    /// <summary>Esc.</summary>
    public event EventHandler? Cancelled;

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
        var title = TextCells.Truncate($" {Title} ", width - 2);
        canvas.Write(0, 0, "┌" + new string('─', width - 2) + "┐", Text);
        canvas.Write(0, Math.Max(1, (width - TextCells.Width(title)) / 2), title, Text);
        for (var row = 1; row < height - 1; row++)
        {
            canvas.Write(row, 0, "│", Text);
            canvas.Write(row, width - 1, "│", Text);
        }

        canvas.Write(height - 1, 0, "└" + new string('─', width - 2) + "┘", Text);
        var column = 2;
        foreach (var command in new[] { "{◄─┘} Run", "{→←} Open/Close", "{A..Z} Go to", "{Esc} Close" })
        {
            foreach (var (text, isKey) in CommandMenu.Parse(command))
            {
                column = canvas.Write(height - 2, column, text, isKey ? Key : Text);
            }

            column += 2;
        }
    }

    private void OnPreviewKey(object? sender, KeyEventArgs e)
    {
        if (e.Key.Key != KeyCode.Enter || e.Key.Modifiers != KeyModifiers.None)
        {
            return;
        }

        var node = Tree.Cursor;
        if (node.Item.IsLeaf)
        {
            Chosen?.Invoke(this, new TreeNodeEventArgs(node));
        }
        else if (node.State != NodeState.Logged)
        {
            _ = Tree.Model.LogAsync(node);
        }
        else
        {
            Tree.Model.SetCollapsed(node, !node.IsCollapsed);
        }

        e.Handled = true;
    }

    // A letter: the next visible item after the cursor whose name starts with it (ZTW's menus).
    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && e.Key is { Key: KeyCode.Character, Modifiers: KeyModifiers.None or KeyModifiers.Shift } && char.IsLetterOrDigit(e.Key.Character))
        {
            var rows = Tree.Model.Rows;
            var from = Tree.CursorIndex;
            for (var i = 1; i <= rows.Count; i++)
            {
                var row = rows[(from + i) % rows.Count];
                if (row.Item.Name.StartsWith(e.Key.Character.ToString(), StringComparison.CurrentCultureIgnoreCase))
                {
                    Tree.MoveTo(row);
                    break;
                }
            }
        }

        e.Handled = e.Key.Key is not (KeyCode.Up or KeyCode.Down or KeyCode.Left or KeyCode.Right or KeyCode.Escape or KeyCode.Tab);
    }

    private void OnPreviewNavigate(object? sender, NavigateEventArgs e)
    {
        var node = Tree.Cursor;
        var open = node.State == NodeState.Logged && !node.IsCollapsed && node.Children.Count > 0;
        switch (e.Action)
        {
            case NavigationAction.Right when node.Item.IsLeaf:
                break;
            case NavigationAction.Right when node.State != NodeState.Logged:
                _ = Tree.Model.LogAsync(node);
                break;
            case NavigationAction.Right when node.IsCollapsed:
                Tree.Model.SetCollapsed(node, false);
                break;
            case NavigationAction.Right when open:
                Tree.MoveTo(node.Children[0]);
                break;
            case NavigationAction.Left when open && node.Parent is not null:
                Tree.Model.SetCollapsed(node, true);
                break;
            case NavigationAction.Left when node.Parent is { Parent: not null } parent:
                Tree.MoveTo(parent);
                break;
            case NavigationAction.Left or NavigationAction.Right:
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
