using ShojiTty.Terminal;
using ShojiTty.Controls;

namespace PwrZTree.Controls.Tests;

/// <summary>The F9 menu's window, and the F11 bookmarks' plain list.</summary>
public class MenuTreeWindowTests
{
    private const string Root = "menu";
    private const string Git = "Git";
    private const string Status = "Status";
    private const string Hash = "Hash them";
    private const string Size = "Size of the folder";
    private const int Height = 20;
    private const int Width = 60;

    private sealed class Menu : ITreeSource
    {
        public Task<IReadOnlyList<TreeItem>> GetChildrenAsync(TreeItem parent, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TreeItem>>(parent.Path == Root
                ? [new(Git, Root + "/0"), new(Hash, Root + "/1") { IsLeaf = true }, new(Size, Root + "/2") { IsLeaf = true }]
                : [new(Status, parent.Path + "/0") { IsLeaf = true }]);
    }

    private static async Task<(Screen Screen, MenuTreeWindow Window, List<string> Chosen)> OpenAsync()
    {
        var model = new TreeModel(new Menu(), new TreeItem(Root, Root), TreeModel.SourceOrder);
        var screen = new Screen(Height, Width, new UiThread());
        var window = screen.Add(new MenuTreeWindow(model, Root) { Bounds = new Rect(0, 0, Height, Width) });
        screen.UpdateLayout();
        screen.Focus.Focus(window.Tree);
        await model.LogAsync(model.Root);
        window.Tree.MoveTo(model.Root.Children[0]);
        var chosen = new List<string>();
        window.Chosen += (s, e) => chosen.Add(e.Node.Item.Name);
        return (screen, window, chosen);
    }

    [Fact]
    public async Task Enter_opens_a_folder_and_runs_a_command()
    {
        var (screen, window, chosen) = await OpenAsync();

        screen.Dispatch(new KeyInput(KeyCode.Enter)); // Git: opened
        Assert.Contains(window.Tree.Model.Rows, r => r.Item.Name == Status);
        Assert.Empty(chosen);

        screen.Dispatch(new KeyInput(KeyCode.Down));
        screen.Dispatch(new KeyInput(KeyCode.Enter));
        Assert.Equal([Status], chosen);
    }

    [Fact]
    public async Task A_letter_goes_to_the_next_item_starting_with_it_and_no_key_leaks()
    {
        var (screen, window, _) = await OpenAsync();
        var behind = 0;
        screen.KeyPressed += (s, e) => behind++;

        screen.Dispatch(new KeyInput(KeyCode.Character, 's'));
        Assert.Equal(Size, window.Tree.Cursor.Item.Name);

        screen.Dispatch(new KeyInput(KeyCode.Character, 'q'));
        Assert.Equal(0, behind);
    }

    [Fact]
    public void A_plain_list_takes_no_marks()
    {
        var store = new MemoryHistoryStore();
        var older = "Z:/older";
        var newer = "Z:/newer";
        store.Add(string.Empty, older);
        store.Add(string.Empty, newer);
        var screen = new Screen(Height, Width, new UiThread());
        var window = screen.Add(new HistoryWindow(store, [new("Bookmarks", string.Empty)], 0, atNewest: true) { Plain = true, Bounds = new Rect(0, 0, Height, Width) });
        screen.Focus.Focus(window);

        Assert.Equal([older, newer], window.Shown.Select(i => i.Text)); // newest at the bottom
        screen.Dispatch(new KeyInput(KeyCode.Insert));
        Assert.Null(window.Current!.Mark);
        screen.Dispatch(new KeyInput(KeyCode.Delete));
        Assert.Equal([older], store.Items);
    }
}
