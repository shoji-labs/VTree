using PwrZTree.Terminal;

namespace PwrZTree.Widgets.Tests;

/// <summary>ZTW's Browse window: a tree picker over the drives' own trees.</summary>
public class BrowseWindowTests
{
    private const string FirstDrive = "Z:";
    private const string SecondDrive = "Y:";
    private const string Build = "Z:/build";
    private const string Bin = "Z:/build/bin";
    private const int Height = 20;
    private const int Width = 60;

    private static async Task<(Screen Screen, BrowseWindow Window, TreeModel Model, List<string?> Answers)> OpenAsync()
    {
        var source = new FakeTreeSource().Dir(FirstDrive, "build", "src").Dir(Build, "bin").Dir(SecondDrive, "docs");
        var first = new TreeModel(source, FakeTreeSource.Item(FirstDrive));
        var second = new TreeModel(source, FakeTreeSource.Item(SecondDrive));
        await first.LogAsync(first.Root);
        var screen = new Screen(Height, Width, new UiThread());
        var window = screen.Add(new BrowseWindow([new(FirstDrive, first), new(SecondDrive, second)], 0) { Bounds = new Rect(0, 0, Height, Width) });
        screen.UpdateLayout();
        screen.Focus.Focus(window.Tree);
        var answers = new List<string?>();
        window.Chosen += (s, path) => answers.Add(path);
        window.Cancelled += (s, e) => answers.Add(null);
        return (screen, window, first, answers);
    }

    [Fact]
    public async Task Right_logs_and_goes_in_and_Enter_chooses_the_highlighted_path()
    {
        var (screen, window, model, answers) = await OpenAsync();
        window.Tree.MoveTo(model.Find(Build)!);

        screen.Dispatch(new KeyInput(KeyCode.Right)); // read
        screen.Dispatch(new KeyInput(KeyCode.Right)); // in
        screen.Dispatch(new KeyInput(KeyCode.Enter));

        Assert.Equal([Bin], answers);
        Assert.Equal(NodeState.Logged, model.Find(Build)!.State); // logged in the drive's own tree
    }

    [Fact]
    public async Task Releasing_is_not_offered_and_Esc_cancels()
    {
        var (screen, window, model, answers) = await OpenAsync();

        screen.Dispatch(new KeyInput(KeyCode.Character, '-'));
        Assert.Equal(NodeState.Logged, model.Root.State);

        screen.Dispatch(new KeyInput(KeyCode.Escape));
        Assert.Equal([null], answers);
    }

    [Fact]
    public async Task Angle_brackets_change_drive()
    {
        var (screen, window, _, _) = await OpenAsync();
        var changed = 0;
        window.DriveChanged += (s, e) => changed++;

        screen.Dispatch(new KeyInput(KeyCode.Character, '>'));

        var second = 1;
        Assert.Equal(second, window.Drive);
        Assert.Equal(SecondDrive, window.Tree.Model.Root.Item.Path);
        Assert.Equal(second, changed);
    }
}
