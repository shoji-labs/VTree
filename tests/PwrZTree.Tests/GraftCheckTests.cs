namespace PwrZTree.Tests;

/// <summary>What stops a graft (Alt+G) before anything is asked, read against a real engine.</summary>
public sealed class GraftCheckTests : IDisposable
{
    private readonly Engine _engine = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-").FullName;

    public GraftCheckTests()
    {
        foreach (var d in new[] { "src/a/deep", "dst" })
        {
            Directory.CreateDirectory(At(d));
        }

        File.WriteAllText(At("src/note.txt"), nameof(GraftCheckTests));
    }

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private string At(string relative) => Path.Combine([_dir, .. relative.Split('/')]);

    private string? Refusal(string container, string destination) => GraftCheck.Refusal(_engine.Session, At(container), At(destination));

    [Theory]
    [InlineData("dst")]
    [InlineData("dst/not-yet")]
    [InlineData("dst/not-yet/deeper")]
    public void A_container_grafts_into_another_container_or_one_still_to_be_made(string destination) =>
        Assert.Null(Refusal("src/a", destination));

    [Theory]
    [InlineData("src/a", "src/a")]
    [InlineData("src/a", "src/a/deep")]
    [InlineData("src", "src/a/deep/below")]
    public void A_branch_never_goes_into_itself(string container, string destination) =>
        Assert.Contains("inside the branch", Refusal(container, destination), StringComparison.Ordinal);

    [Fact]
    public void A_branch_is_not_grafted_where_it_already_is()
    {
        var container = "src/a/deep";
        var parent = "src/a";

        Assert.Contains("already", Refusal(container, parent), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("dst", GraftDestination.Container)]
    [InlineData("src/note.txt", GraftDestination.NotContainer)]
    [InlineData("dst/not-yet", GraftDestination.Missing)]
    public async Task What_is_at_the_destination_is_read_off_the_UI_thread(string destination, GraftDestination expected)
    {
        using var space = new ProviderSpace();

        Assert.Equal(expected, await GraftCheck.DestinationAsync(space, null, At(destination)));
    }

    [Fact]
    public void A_branch_stays_on_its_provider()
    {
        var container = At("src/a");
        var otherProvider = @"Env:\";

        Assert.Contains("not FileSystem", GraftCheck.Refusal(_engine.Session, container, otherProvider), StringComparison.Ordinal);
    }
}
