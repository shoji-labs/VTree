using System.Management.Automation;
using PwrZTree.Controls;
using SkiaSharp;
using TerminalColor = ShojiTty.Terminal.Color;

namespace PwrZTree.Tests;

/// <summary>The file window's thumbnails: made off the UI thread for the files on screen, kept once made, given up when scrolled away.</summary>
public sealed class ThumbnailFeedTests : IDisposable
{
    private const int Width = 16;
    private const int Height = 16;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(10);
    private static readonly PSItemThumbnailSize Size = new(Width, Height, TerminalColor.FromRgb(0, 0, 0));

    // A path written by the viewer is a picture: the file itself.
    private static readonly ViewerEntry PictureViewer = new("Test") { Show = ViewerShow.Image, Image = "$Path" };

    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-thumbnails-").FullName;
    private readonly Engine _engine = new();

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private PSItemEntry PngFile(string name)
    {
        var path = Path.Combine(_dir, name);
        using (var bitmap = new SKBitmap(Width, Height))
        {
            bitmap.Erase(SKColors.Red);
            using var image = SKImage.FromBitmap(bitmap);
            using var png = image.Encode(SKEncodedImageFormat.Png, quality: 100);
            File.WriteAllBytes(path, png.ToArray());
        }

        var file = new FileInfo(path);
        return new PSItemEntry(name, path) { Length = file.Length, Modified = file.LastWriteTime, Data = PSObject.AsPSObject(file) };
    }

    private static Task<ViewerEntry?> Pictures(string path) => Task.FromResult<ViewerEntry?>(PictureViewer);

    private static Task<ViewerEntry?> NoViewer(string path) => Task.FromResult<ViewerEntry?>(null);

    private static async Task<PSItemThumbnail> UntilMadeAsync(ThumbnailFeed feed, PSItemEntry entry)
    {
        var deadline = DateTime.UtcNow + Patience;
        var thumbnail = feed.Show([entry], Size)[0];
        while (thumbnail.State == PSItemThumbnailState.Reading && DateTime.UtcNow < deadline)
        {
            await Task.Delay(Poll);
            thumbnail = feed.Show([entry], Size)[0];
        }

        return thumbnail;
    }

    [Fact]
    public Task A_picture_file_is_reading_at_first_then_its_picture_at_the_size_asked_and_kept() => _engine.OnUiThreadAsync(async () =>
    {
        using var feed = new ThumbnailFeed(_engine.Ui, Pictures);
        var entry = PngFile("red.png");
        var failures = new List<string>();
        feed.Failed += (s, message) => failures.Add(message);

        var first = feed.Show([entry], Size)[0];
        var made = await UntilMadeAsync(feed, entry);
        var again = feed.Show([entry], Size)[0];

        Assert.Equal(PSItemThumbnailState.Reading, first.State);
        Assert.Empty(failures);
        Assert.Equal(PSItemThumbnailState.Ready, made.State);
        Assert.Equal((Width, Height), (made.Image!.Width, made.Image.Height));
        Assert.Same(made.Image, again.Image);
        Assert.Equal(0, feed.Pending);
    });

    [Fact]
    public Task A_file_no_viewer_shows_as_pictures_and_an_item_that_is_no_file_have_none() => _engine.OnUiThreadAsync(async () =>
    {
        using var feed = new ThumbnailFeed(_engine.Ui, NoViewer);
        var file = PngFile("plain.png");
        var variable = new PSItemEntry("HOME", "Env:HOME") { Value = "somewhere" };

        var notAFile = feed.Show([variable], Size)[0];
        var noViewer = await UntilMadeAsync(feed, file);

        Assert.Equal(PSItemThumbnailState.None, notAFile.State);
        Assert.Equal(PSItemThumbnailState.None, noViewer.State);
    });

    [Fact]
    public Task A_file_scrolled_away_before_its_picture_came_is_given_up_and_read_again_when_shown() => _engine.OnUiThreadAsync(async () =>
    {
        var choosing = new TaskCompletionSource<ViewerEntry?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var feed = new ThumbnailFeed(_engine.Ui, _ => choosing.Task);
        var (left, stays) = (PngFile("left.png"), PngFile("stays.png"));

        feed.Show([left, stays], Size);
        var bothWanted = feed.Pending;
        feed.Show([stays], Size);
        var oneWanted = feed.Pending;
        choosing.SetResult(PictureViewer);
        var made = await UntilMadeAsync(feed, stays);
        var shownAgain = feed.Show([left], Size)[0];

        var both = 2;
        var one = 1;
        Assert.Equal(both, bothWanted);
        Assert.Equal(one, oneWanted);
        Assert.Equal(PSItemThumbnailState.Ready, made.State);
        Assert.Equal(PSItemThumbnailState.Reading, shownAgain.State);
    });
}
