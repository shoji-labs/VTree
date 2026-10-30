using ShojiTty.Terminal;
using PwrZTree.Controls;
using ShojiTty.Controls;

namespace PwrZTree;

/// <summary>
/// PwrZTree's commands (<see cref="RoutedCommand"/>): their labels, keys and
/// descriptions, once. <see cref="SessionMode"/> binds them on the screen (any
/// window), the tree or the item list; the command menu and F1's list are
/// made from the bindings within reach of the focus, so they show what works
/// there and only that (user, 2026-10-28: "only show commands that we have
/// implemented"). A letter command's key is its label's marked letter.
/// </summary>
public static class SessionCommands
{
    private static KeyInput Key(KeyCode key, KeyModifiers modifiers = KeyModifiers.None) => new(key, Modifiers: modifiers);

    private static KeyInput Ctrl(char letter) => new(KeyCode.Character, letter, KeyModifiers.Control);

    private static KeyInput Alt(char letter) => new(KeyCode.Character, letter, KeyModifiers.Alt);

    // Letters, anywhere.

    /// <summary>Q: quit, back to where PwrZTree started (ZTW's Quit).</summary>
    public static RoutedCommand Quit { get; } = new("&Quit", "Quit, back to where PwrZTree started") { Last = true };

    /// <summary>L: log a drive (its letter chooses it at once).</summary>
    public static RoutedCommand Log { get; } = new("&Log", "Log a drive (a drive's letter logs it at once)");

    /// <summary>O: open with its program.</summary>
    public static RoutedCommand Open { get; } = new("&Open", "Open with its program (the item, else the container)");

    /// <summary>P: on the clipboard (ZTW's Print, replaced).</summary>
    public static RoutedCommand Clipboard { get; } = new("cli&Pboard", "The tagged items, else the current one, on the clipboard");

    /// <summary>F: the filespec.</summary>
    public static RoutedCommand Filter { get; } = new("&Filter", "Filespec: which items are listed");

    /// <summary>B: every logged container of the branch.</summary>
    public static RoutedCommand Branch { get; } = new("&Branch", "List the items of every logged container of the branch");

    /// <summary>S: every logged container of the drive.</summary>
    public static RoutedCommand Showall { get; } = new("&Showall", "List the items of every logged container of the drive");

    /// <summary>G: every logged container of every logged drive.</summary>
    public static RoutedCommand Global { get; } = new("&Global", "List the items of every logged container of every logged drive");

    /// <summary>x: the drive's console (Alt+X another one).</summary>
    public static RoutedCommand Execute { get; } = new("e&Xecute", "eXecute: the drive's console") { EitherCase = false };

    // Letters, the tree's or the item list's.

    /// <summary>R: rename (the item, or the tree's container).</summary>
    public static RoutedCommand Rename { get; } = new("&Rename", "Rename the item, or the container");

    /// <summary>D, Del: delete (the item, or the tree's container when empty).</summary>
    public static RoutedCommand Delete { get; } = new("&Delete", "Delete the item, or the container (empty)", Key(KeyCode.Delete));

    /// <summary>N: a new date.</summary>
    public static RoutedCommand NewDate { get; } = new("&New date", "New date of the item, or the container");

    /// <summary>M in the tree: make a container.</summary>
    public static RoutedCommand Make { get; } = new("&Make", "Make a container in this one");

    /// <summary>C: copy the item.</summary>
    public static RoutedCommand Copy { get; } = new("&Copy", "Copy the item");

    /// <summary>M in the item list: move the item.</summary>
    public static RoutedCommand Move { get; } = new("&Move", "Move the item");

    /// <summary>E: edit the item.</summary>
    public static RoutedCommand Edit { get; } = new("&Edit", "Edit the item");

    /// <summary>V: view the item.</summary>
    public static RoutedCommand View { get; } = new("&View", "View the item");

    /// <summary>A: the item's attributes (Unix: its mode).</summary>
    public static RoutedCommand Attributes { get; } = new("&Attributes", "Attributes (Unix: mode) of the item");

    // The key line.

    /// <summary>F1: the keys of the window in focus.</summary>
    public static RoutedCommand Help { get; } = new("{F1} Help", "The keys of the window in focus", Key(KeyCode.F1));

    /// <summary>F3: read again what is shown.</summary>
    public static RoutedCommand Refresh { get; } = new("{F3} Refresh", "Read again what is shown", Key(KeyCode.F3));

    /// <summary>F9: the application menu.</summary>
    public static RoutedCommand Menu { get; } = new("{F9} Menu", "The application menu (Menu.psd1)", Key(KeyCode.F9));

    /// <summary>F11: the bookmarks.</summary>
    public static RoutedCommand Bookmarks { get; } = new("{F11} Bookmarks", "The containers visited lately", Key(KeyCode.F11));

    /// <summary>Alt+S: the sort.</summary>
    public static RoutedCommand Sort { get; } = new("{Alt+S} Sort", "Sort the item list", Alt('s'));

    /// <summary>F12: back to the window running a program.</summary>
    public static RoutedCommand Window { get; } = new("{F12} Window", "Back to the window running a program", Key(KeyCode.F12));

    /// <summary>Alt+Q: quit at the UI's location (ZTW's Alt-Quit).</summary>
    public static RoutedCommand QuitHere { get; } = new("{Alt+Q} Quit here", "Quit, the prompt at the UI's location", Alt('q'));

    // Labels for keys the windows' own controllers handle (no key of their own).

    /// <summary>Enter in the tree: its items.</summary>
    public static RoutedCommand ToItems { get; } = new("{◄─┘} Items", "The container's items");

    /// <summary>Enter or Esc in the item list: the tree.</summary>
    public static RoutedCommand ToTree { get; } = new("{◄─┘} Tree", "Back to the tree (Enter, Esc)");

    /// <summary>+ * - in the tree.</summary>
    public static RoutedCommand LogKeys { get; } = new("{+ * -} Log", "Log the container, its branch; release it");

    /// <summary>Tab in the tree.</summary>
    public static RoutedCommand Sibling { get; } = new("{Tab} Sibling", "Next, previous sibling (Tab, Shift+Tab)");

    // F1's list only: Ctrl and Alt variants, and keys with no room on the menu.

    /// <summary>Alt+X: another console on the drive (X is the spell search's, in the tree and the item list).</summary>
    public static RoutedCommand AnotherConsole { get; } = new("Another console", "Another console on the drive", Alt('x'));

    /// <summary>Shift+F3: one level again.</summary>
    public static RoutedCommand RefreshOneLevel { get; } = new("Refresh one level", "Read one level again", Key(KeyCode.F3, KeyModifiers.Shift));

    /// <summary>Alt+F3: re-log.</summary>
    public static RoutedCommand Relog { get; } = new("Re-log", "Read again, the tags go", Key(KeyCode.F3, KeyModifiers.Alt));

    /// <summary>Ctrl+F: everything, or the last filespec.</summary>
    public static RoutedCommand FilterToggle { get; } = new("Filespec on/off", "Everything, or the last filespec", Ctrl('f'));

    /// <summary>Ctrl+B: Branch, tagged only.</summary>
    public static RoutedCommand BranchTagged { get; } = new("Branch, tagged", "Branch: the tagged items only", Ctrl('b'));

    /// <summary>Ctrl+S: Showall, tagged only.</summary>
    public static RoutedCommand ShowallTagged { get; } = new("Showall, tagged", "Showall: the tagged items only", Ctrl('s'));

    /// <summary>Ctrl+G: Global, tagged only.</summary>
    public static RoutedCommand GlobalTagged { get; } = new("Global, tagged", "Global: the tagged items only", Ctrl('g'));

    /// <summary>Ctrl+C: copy the tagged items.</summary>
    public static RoutedCommand CopyTagged { get; } = new("Copy tagged", "Copy the tagged items", Ctrl('c'));

    /// <summary>Ctrl+R: rename the tagged items.</summary>
    public static RoutedCommand RenameTagged { get; } = new("Rename tagged", "Rename the tagged items", Ctrl('r'));

    /// <summary>Alt+M: move the tagged items (Ctrl-M is Enter on the wire).</summary>
    public static RoutedCommand MoveTagged { get; } = new("Move tagged", "Move the tagged items", Alt('m'));

    /// <summary>Ctrl+D, Ctrl+Del: delete the tagged items.</summary>
    public static RoutedCommand DeleteTagged { get; } = new("Delete tagged", "Delete the tagged items", Ctrl('d'), Key(KeyCode.Delete, KeyModifiers.Control));

    /// <summary>Ctrl+N: a new date for the tagged items.</summary>
    public static RoutedCommand NewDateTagged { get; } = new("New date, tagged", "New date of the tagged items", Ctrl('n'));

    /// <summary>Ctrl+A: the tagged items' attributes.</summary>
    public static RoutedCommand AttributesTagged { get; } = new("Attributes, tagged", "Attributes of the tagged items", Ctrl('a'));

    /// <summary>Alt+A in the tree: the container's attributes.</summary>
    public static RoutedCommand AttributesContainer { get; } = new("Attributes", "Attributes of the container (F4: its logged containers too)", Alt('a'));

    /// <summary>Alt+P in the tree: prune the branch.</summary>
    public static RoutedCommand Prune { get; } = new("Prune", "Prune the branch", Alt('p'));

    /// <summary>Alt+G in the tree: graft, the container with everything in it into another.</summary>
    public static RoutedCommand Graft { get; } = new("Graft", "Move the container, with everything in it, into another", Alt('g'));

    /// <summary>Ctrl+T in the tree: tag the drive.</summary>
    public static RoutedCommand TagDrive { get; } = new("Tag the drive", "Tag the drive's items", Ctrl('t'));

    /// <summary>Ctrl+U in the tree: untag the drive.</summary>
    public static RoutedCommand UntagDrive { get; } = new("Untag the drive", "Untag the drive's items", Ctrl('u'));

    /// <summary>Ctrl+F7 in the tree: tag the branch.</summary>
    public static RoutedCommand TagBranch { get; } = new("Tag the branch", "Tag the branch's items", Key(KeyCode.F7, KeyModifiers.Control));

    /// <summary>Ctrl+F8 in the tree: untag the branch.</summary>
    public static RoutedCommand UntagBranch { get; } = new("Untag the branch", "Untag the branch's items", Key(KeyCode.F8, KeyModifiers.Control));

    /// <summary>Ctrl+F9 in the tree: flip the branch's tags.</summary>
    public static RoutedCommand InvertBranch { get; } = new("Invert the branch", "Flip the tags of the branch's items", Key(KeyCode.F9, KeyModifiers.Control));

    /// <summary>[ or Alt+Left: an older bookmark.</summary>
    public static RoutedCommand OlderBookmark { get; } = new("Older bookmark", "Back to an older bookmark", new KeyInput(KeyCode.Character, '['), Key(KeyCode.Left, KeyModifiers.Alt));

    /// <summary>] or Alt+Right: a newer bookmark.</summary>
    public static RoutedCommand NewerBookmark { get; } = new("Newer bookmark", "On to a newer bookmark", new KeyInput(KeyCode.Character, ']'), Key(KeyCode.Right, KeyModifiers.Alt));

    /// <summary>Alt+F6: the themes (ZTW's colour toggle).</summary>
    public static RoutedCommand Theme { get; } = new("Theme", "Choose the theme and the windows' style", Key(KeyCode.F6, KeyModifiers.Alt));
}
