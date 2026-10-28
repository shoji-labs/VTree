using System.Collections;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.PixelFormats;
using TerminalColor = PwrZTree.Terminal.Color;
using TerminalImage = PwrZTree.Terminal.TerminalImage;

namespace PwrZTree.Tests;

/// <summary>Pictures for the image viewer: what a viewer writes, decoded and fitted, made off the UI thread at its frame rate.</summary>
public sealed class ImageFramesTests : IDisposable
{
    private const int Width = 20;
    private const int Height = 10;
    private const byte Full = 255;
    private const byte None = 0;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly TerminalColor Black = TerminalColor.FromRgb(None, None, None);
    private static readonly PictureSize Size = new(Width, Height, Black);

    private readonly string _dir = Directory.CreateTempSubdirectory("pwrztree-images-").FullName;

    // Bypass for the process, as every engine of the tests sets it: a Windows
    // runner's default (Restricted) refuses the plug-in module these tests
    // write. In a session, the user's own policy applies to plug-ins.
    private readonly Engine _engine = new();

    public void Dispose()
    {
        _engine.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private static byte[] Png(int width, int height, Rgba32 colour)
    {
        using var image = new Image<Rgba32>(width, height, colour);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    [Fact]
    public void An_encoded_picture_is_fitted_inside_the_size_asked_on_the_background()
    {
        var wide = Width * 2; // twice as wide as tall: fills the width, half the height
        var red = new Rgba32(Full, None, None);

        var picture = Assert.Single(PictureDecoder.Decode(Png(wide, Height, red), Size));

        Assert.Equal((Width, Height), (picture.Width, picture.Height));
        Assert.Equal(TerminalColor.FromRgb(Full, None, None), picture.At(Width / 2, Height / 2));
        Assert.Equal(Black, picture.At(Width / 2, 0)); // the band above it is the background
    }

    [Fact]
    public void A_path_and_a_stream_are_pictures_too_and_an_animation_is_one_per_frame()
    {
        var frames = 3;
        using var animation = new Image<Rgba32>(Width, Height, new Rgba32(None, Full, None));
        for (var i = 1; i < frames; i++)
        {
            animation.Frames.AddFrame(new Image<Rgba32>(Width, Height, new Rgba32(None, None, (byte)(Full - i))).Frames.RootFrame);
        }

        var path = Path.Combine(_dir, "moving.gif");
        animation.Save(path, new GifEncoder());

        Assert.Equal(frames, PictureDecoder.Decode(path, Size).Count());
        using var stream = new MemoryStream(Png(Width, Height, new Rgba32(Full, Full, Full)));
        stream.Position = stream.Length; // as a cmdlet hands it over, where it finished writing
        Assert.Single(PictureDecoder.Decode(stream, Size));
    }

    [Fact]
    public void Pixels_are_width_height_and_four_bytes_each()
    {
        var rgba = Enumerable.Repeat(Full, Width * Height * 4).ToArray();
        IDictionary pixels = new Hashtable { ["Width"] = Width, ["Height"] = Height, ["Rgba"] = rgba };

        var picture = Assert.Single(PictureDecoder.Decode(pixels, Size));

        Assert.Equal(TerminalColor.FromRgb(Full, Full, Full), picture.At(0, 0));
        var tooFew = new Hashtable { ["Width"] = Width, ["Height"] = Height, ["Rgba"] = rgba[1..] };
        Assert.Throws<ArgumentException>(() => PictureDecoder.Decode(tooFew, Size).ToList());
    }

    [Fact]
    public void A_zoomed_window_is_made_at_the_enlarged_size_and_shows_the_part_at_its_centre()
    {
        // Left half red, right half blue, the view's shape: fills it whole.
        using var halves = new Image<Rgba32>(Width, Height, new Rgba32(Full, None, None));
        halves.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                rows.GetRowSpan(y)[(Width / 2)..].Fill(new Rgba32(None, None, Full));
            }
        });
        using var stream = new MemoryStream();
        halves.SaveAsPng(stream);
        var png = stream.ToArray();
        var zoom = 2;
        var (left, right, middle) = (0.25, 0.75, 0.5);

        var onTheLeft = Assert.Single(PictureDecoder.Decode(png, Size, new PictureWindow(zoom, left, middle)));
        var onTheRight = Assert.Single(PictureDecoder.Decode(png, Size, new PictureWindow(zoom, right, middle)));

        Assert.Equal((Width * zoom, Height * zoom), PictureDecoder.Enlarged(Size, new PictureWindow(zoom, left, middle)));
        Assert.Equal((Width, Height), (onTheLeft.Width, onTheLeft.Height)); // the view's size, cut from the enlarged picture
        Assert.Equal(TerminalColor.FromRgb(Full, None, None), onTheLeft.At(Width - 1, Height / 2));
        Assert.Equal(TerminalColor.FromRgb(None, None, Full), onTheRight.At(0, Height / 2));
    }

    [Fact]
    public void Zoomed_in_the_view_moves_over_the_picture_not_over_the_border_around_it()
    {
        // A square picture in a view twice as wide: whole, it has borders left and right.
        var side = Height;
        var red = new Rgba32(Full, None, None);
        var zoom = 4; // the square is then as wide as the view
        var farRight = 0.9;

        var whole = Assert.Single(PictureDecoder.Decode(Png(side, side, red), Size));
        var moved = Assert.Single(PictureDecoder.Decode(Png(side, side, red), Size, new PictureWindow(zoom, farRight, 0.5)));

        Assert.Equal(Black, whole.At(Width - 1, Height / 2)); // the border beside the whole picture
        Assert.Equal(TerminalColor.FromRgb(Full, None, None), moved.At(Width - 1, Height / 2)); // zoomed and moved right: still the picture
    }

    [Fact]
    public void Anything_else_is_not_a_picture()
    {
        var number = 42;
        Assert.Throws<ArgumentException>(() => PictureDecoder.Decode(number, Size).ToList());
    }

    private static ViewerEntry Viewer(string image, string? module = null) => new("Test") { Show = ViewerShow.Image, Image = image, Module = module };

    // Pixels of the size asked, as many as $Count says, from a plug-in's function.
    private string Plugin()
    {
        var path = Path.Combine(_dir, "Frames.psm1");
        File.WriteAllText(path, """
            function Get-TestFrame {
                param([int] $Width, [int] $Height, [int] $Count)
                for ($i = 0; $i -lt $Count; $i++) {
                    @{ Width = $Width; Height = $Height; Rgba = [byte[]]::new($Width * $Height * 4) }
                }
            }
            """);
        return path;
    }

    private static async Task<(List<TerminalImage> Pictures, ImageFrames Frames)> RunAsync(ViewerEntry viewer, double fps)
    {
        var pictures = new List<TerminalImage>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frames = ImageFrames.Start(new ImageRequest(viewer, "unused.bin", Size, fps));
        frames.Frame += (s, picture) => { lock (pictures) { pictures.Add(picture); } };
        frames.Completed += (s, e) => done.TrySetResult();
        await done.Task.WaitAsync(Patience);
        return (pictures, frames);
    }

    [Fact]
    public async Task A_plug_in_module_named_by_the_viewer_writes_the_frames_and_each_becomes_a_picture()
    {
        var count = 3;
        var fps = 50;
        var viewer = Viewer($"Get-TestFrame -Width $Width -Height $Height -Count {count}", Plugin());

        var (pictures, frames) = await RunAsync(viewer, fps);
        using (frames)
        {
            Assert.True(frames.Error is null, frames.Error);
            Assert.Equal(count, frames.Count);
            Assert.All(pictures, p => Assert.Equal((Width, Height), (p.Width, p.Height)));
        }
    }

    [Fact]
    public async Task Frames_come_no_faster_than_the_rate_asked()
    {
        var count = 3;
        var fps = 10;
        var viewer = Viewer($"Get-TestFrame -Width $Width -Height $Height -Count {count}", Plugin());
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var (_, frames) = await RunAsync(viewer, fps);
        using (frames)
        {
            var gaps = count - 1;
            Assert.True(clock.Elapsed >= TimeSpan.FromSeconds(gaps / (double)fps), $"{count} frames in {clock.Elapsed}");
        }
    }

    [Fact]
    public async Task A_failing_viewer_says_why()
    {
        var missing = Path.Combine(_dir, "Missing.psm1");

        var (pictures, frames) = await RunAsync(Viewer("$Path", missing), fps: 1);
        using (frames)
        {
            Assert.Empty(pictures);
            Assert.NotNull(frames.Error);
        }
    }

    [Fact]
    public async Task Disposing_stops_an_endless_stream()
    {
        var fps = 50;
        var viewer = Viewer("while ($true) { @{ Width = $Width; Height = $Height; Rgba = [byte[]]::new($Width * $Height * 4) } }");
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var frames = ImageFrames.Start(new ImageRequest(viewer, "unused.bin", Size, fps));
        frames.Frame += (s, picture) => first.TrySetResult();
        await first.Task.WaitAsync(Patience);

        frames.Dispose();
        var shown = frames.Count;
        await Task.Delay(TimeSpan.FromSeconds(1 / (double)fps * 5));

        Assert.Equal(shown, frames.Count);
    }
}
