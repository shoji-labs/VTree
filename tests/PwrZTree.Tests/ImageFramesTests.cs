using System.Collections;
using SkiaSharp;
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

    // A PNG of one colour, or of two side by side (the left half, then the right).
    private static byte[] Png(int width, int height, SKColor left, SKColor? right = null)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Color = right ?? left })
        {
            canvas.Clear(left);
            canvas.DrawRect(SKRect.Create(width / 2, 0, width - (width / 2), height), paint);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, quality: 100);
        return png.ToArray();
    }

    // Three frames of ffmpeg's test pattern, 20x10: the second and third
    // only the strip that changed, drawn over the frame before.
    private const string MovingGif = "R0lGODlhFAAKAPf/MQAAAAAA/wD/FAD/81Qw/4jG0Ir/AO5Ds/oY//8AAP83Hf+xAP/wAP//AP///////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////wD/ACH/C05FVFNDQVBFMi4wAwEAAAAh+QQFCgAPACwAAAAAFAAKAIMAAAAAAP8A/xQA//NUMP+IxtCK/wDuQ7P6GP//AAD/Nx3/sQD/8AD//wD///8A/wAIcAABCEyQQAACBAECNFgoQMCAhw4cCARA8CBChQwFJIAoceAAiwkXNmhIcEDEiRtBYhypceNJjypFknTZkeLHgyEzlnxpM6ZOmgkULGDAwEBDhwMKEEhI4OABgkKLGm34UOnSpgieokwQ0wDLjSYdBAQAIfkEBQoA/wAsAAAHABIAAwAACCMA/wlsYECgQYEB/hEwqOAfg4P/BvwrgHDhvwMQIRpoALFAQAAh+QQFCgD/ACwAAAcAEwADAAAIIwAVLPhHUADBAf8KECBAEMG/AwQjSjSIMIDEfwkuXmSgEWFAADs=";

    [Fact]
    public void An_encoded_picture_is_fitted_inside_the_size_asked_on_the_background()
    {
        var wide = Width * 2; // twice as wide as tall: fills the width, half the height
        var red = new SKColor(Full, None, None);

        var picture = Assert.Single(PictureDecoder.Decode(Png(wide, Height, red), Size));

        Assert.Equal((Width, Height), (picture.Width, picture.Height));
        Assert.Equal(TerminalColor.FromRgb(Full, None, None), picture.At(Width / 2, Height / 2));
        Assert.Equal(Black, picture.At(Width / 2, 0)); // the band above it is the background
    }

    [Fact]
    public void A_path_and_a_stream_are_pictures_too_and_an_animation_is_one_per_frame()
    {
        var frames = 3;
        var path = Path.Combine(_dir, "moving.gif");
        File.WriteAllBytes(path, Convert.FromBase64String(MovingGif));

        var pictures = PictureDecoder.Decode(path, Size).ToList();
        Assert.Equal(frames, pictures.Count);
        var (corner, last) = ((0, 0), frames - 1);
        Assert.Equal(pictures[0].At(corner.Item1, corner.Item2), pictures[last].At(corner.Item1, corner.Item2)); // a later frame keeps what it did not redraw
        using var stream = new MemoryStream(Png(Width, Height, new SKColor(Full, Full, Full)));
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
        var png = Png(Width, Height, new SKColor(Full, None, None), new SKColor(None, None, Full));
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
        var red = new SKColor(Full, None, None);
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
    public async Task Moving_over_a_still_makes_the_new_part_from_the_picture_already_decoded()
    {
        // Left half red, right half blue; the viewer deletes the file once it is
        // decoded, so the moved view can only come from what was kept.
        var path = Path.Combine(_dir, "halves.png");
        File.WriteAllBytes(path, Png(Width, Height, new SKColor(Full, None, None), new SKColor(None, None, Full)));
        var viewer = Viewer("$Path; Remove-Item -LiteralPath $Path");
        var (zoom, left, right, middle) = (2, 0.25, 0.75, 0.5);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var moved = new TaskCompletionSource<TerminalImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var frames = ImageFrames.Start(new ImageRequest(viewer, path, Size, Fps: 1, new PictureWindow(zoom, left, middle)));
        frames.Frame += (s, picture) => { if (!first.TrySetResult()) { moved.TrySetResult(picture); } };
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        frames.Completed += (s, e) => done.TrySetResult();
        await first.Task.WaitAsync(Patience);
        await done.Task.WaitAsync(Patience);

        Assert.False(File.Exists(path));
        Assert.False(frames.Move(new PictureWindow(zoom * 2, right, middle))); // another zoom: read again
        Assert.True(frames.Move(new PictureWindow(zoom, right, middle)));
        var picture = await moved.Task.WaitAsync(Patience);

        Assert.True(frames.Error is null, frames.Error);
        Assert.Equal(TerminalColor.FromRgb(None, None, Full), picture.At(0, Height / 2));
    }

    [Fact]
    public async Task Several_frames_are_not_moved_over_but_read_again()
    {
        var (count, fps) = (2, 50);
        var (whole, left, middle) = (1, 0.25, 0.5);
        var viewer = Viewer($"Get-TestFrame -Width $Width -Height $Height -Count {count}", Plugin());

        var (_, frames) = await RunAsync(viewer, fps);
        using (frames)
        {
            Assert.False(frames.Move(new PictureWindow(whole, left, middle)));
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
