using System.Collections;
using System.Management.Automation;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Quantization;
using TerminalColor = PwrZTree.Terminal.Color;
using TerminalImage = PwrZTree.Terminal.TerminalImage;

namespace PwrZTree;

/// <summary>The size a picture is made at, and what fills around it.</summary>
/// <param name="Width">Pixels across.</param>
/// <param name="Height">Pixels down.</param>
/// <param name="Background">What shows around a picture of another shape, and through a transparent one (RGB).</param>
public readonly record struct PictureSize(int Width, int Height, TerminalColor Background);

/// <summary>Which part of a picture is shown: all of it, or a zoomed part.</summary>
/// <param name="Zoom">The magnification; 1 or less (and the default): the whole picture.</param>
/// <param name="X">The share of the picture's width at the view's centre (0 to 1).</param>
/// <param name="Y">The share of its height at the view's centre.</param>
public readonly record struct PictureWindow(double Zoom, double X, double Y)
{
    /// <summary>The whole picture.</summary>
    public bool IsWhole => Zoom <= 1;
}

/// <summary>
/// What an image viewer's PowerShell writes, made into pictures the terminal
/// draws (<see cref="TerminalImage"/>): decoded (a JPEG scaled down while it
/// is read), turned the way its EXIF says, fitted inside the size asked and
/// centred on the background, then reduced to the 256 colours a Sixel image
/// holds.
/// </summary>
public static class PictureDecoder
{
    /// <summary>The most colours a picture keeps (a Sixel image's palette).</summary>
    public const int MaxColors = 256;

    /// <summary>The longest side a zoomed picture is made at (8192 px: 256 MB of pixels at most); a deeper zoom stops there.</summary>
    public const int MaxSide = 8192;

    /// <summary>
    /// The size the whole picture is made at for <paramref name="window"/>:
    /// the view's size times the zoom, so a zoomed part is made, not
    /// enlarged (an SVG drawn wider, a JPEG decoded at more pixels).
    /// </summary>
    public static (int Width, int Height) Enlarged(PictureSize size, PictureWindow window)
    {
        if (window.IsWhole)
        {
            return (size.Width, size.Height);
        }

        var zoom = Math.Min(window.Zoom, MaxSide / (double)Math.Max(1, Math.Max(size.Width, size.Height)));
        return ((int)Math.Round(size.Width * zoom), (int)Math.Round(size.Height * zoom));
    }

    /// <summary>
    /// The pictures of one object a viewer wrote: a file path or
    /// <see cref="FileInfo"/>, a <see cref="Stream"/> or bytes of an encoded
    /// image (each frame of an animated one), or pixels
    /// (<c>@{ Width; Height; Rgba }</c>, four bytes a pixel). Throws for
    /// anything else, or an image it cannot read. With a zoomed
    /// <paramref name="window"/>, the picture is fitted at its
    /// <see cref="Enlarged"/> size and the part in view is cut out.
    /// </summary>
    public static IEnumerable<TerminalImage> Decode(object? output, PictureSize size, PictureWindow window = default)
    {
        var (width, height) = Enlarged(size, window);
        var options = new DecoderOptions { TargetSize = new Size(width, height) };
        using var image = Read(Unwrap(output), options);
        for (var i = 0; i < image.Frames.Count; i++)
        {
            using var frame = image.Frames.CloneFrame(i);
            yield return Picture(frame, size, window);
        }
    }

    // Along one axis: the part of the picture in view (from, length) and where
    // it goes in the view. Larger than the view, the part around the window's
    // centre, never past the picture's edges; smaller, all of it, centred.
    private static (int From, int Length, int At) Axis(int picture, int view, double centre)
    {
        if (picture <= view)
        {
            return (0, picture, (view - picture) / 2);
        }

        var from = (int)Math.Round((centre * picture) - (view / 2.0));
        return (Math.Clamp(from, 0, picture - view), view, 0);
    }

    private static Image<Rgba32> Read(object? output, DecoderOptions options) => output switch
    {
        string path => Image.Load<Rgba32>(options, path),
        FileInfo file => Image.Load<Rgba32>(options, file.FullName),
        Stream stream => Image.Load<Rgba32>(options, Rewound(stream)),
        byte[] bytes => Image.Load<Rgba32>(options, bytes),
        IDictionary pixels => Pixels(pixels["Width"], pixels["Height"], pixels["Rgba"]),
        PSObject pixels => Pixels(pixels.Properties["Width"]?.Value, pixels.Properties["Height"]?.Value, pixels.Properties["Rgba"]?.Value),
        _ => throw new ArgumentException($"An image viewer wrote {output?.GetType().Name ?? "null"}: a path, a stream, bytes or @{{ Width; Height; Rgba }} are pictures.", nameof(output)),
    };

    private static Stream Rewound(Stream stream)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0; // ConvertTo-Png hands its stream over where it finished writing
        }

        return stream;
    }

    private static Image<Rgba32> Pixels(object? width, object? height, object? rgba)
    {
        var w = LanguagePrimitives.ConvertTo<int>(Unwrap(width));
        var h = LanguagePrimitives.ConvertTo<int>(Unwrap(height));
        if (Unwrap(rgba) is not byte[] bytes || bytes.Length != w * h * 4)
        {
            throw new ArgumentException($"Pixels of {w}x{h} need {w * h * 4} bytes of Rgba.", nameof(rgba));
        }

        return Image.LoadPixelData<Rgba32>(bytes, w, h);
    }

    private static object? Unwrap(object? value) => value is PSObject { BaseObject: not PSCustomObject } wrapped ? wrapped.BaseObject : value;

    // Turned, fitted, laid on the background, quantized; then indexed into its own palette.
    private static TerminalImage Picture(Image<Rgba32> frame, PictureSize size, PictureWindow window)
    {
        var paper = new Rgba32(size.Background.R, size.Background.G, size.Background.B);
        var background = SixLabors.ImageSharp.Color.FromPixel(paper);
        var enlarged = Enlarged(size, window);
        // The picture fitted at the zoomed size (its own shape, no border),
        // so the zoom and the arrows move over the picture, not over a border
        // around it; then the part in view, on the background.
        frame.Mutate(x => x
            .AutoOrient()
            .Resize(new ResizeOptions { Size = new Size(enlarged.Width, enlarged.Height), Mode = ResizeMode.Max })
            .BackgroundColor(background));
        var across = Axis(frame.Width, size.Width, window.IsWhole ? 0.5 : window.X);
        var down = Axis(frame.Height, size.Height, window.IsWhole ? 0.5 : window.Y);
        frame.Mutate(x => x.Crop(new Rectangle(across.From, down.From, across.Length, down.Length)));
        using var view = new Image<Rgba32>(size.Width, size.Height, paper);
        view.Mutate(x => x
            .DrawImage(frame, new Point(across.At, down.At), 1f)
            .Quantize(new WuQuantizer(new QuantizerOptions { MaxColors = MaxColors })));
        return Indexed(view);
    }

    // The quantized picture as palette indices.
    private static TerminalImage Indexed(Image<Rgba32> frame)
    {
        var palette = new List<TerminalColor>();
        var indices = new Dictionary<Rgba32, byte>();
        var pixels = new byte[frame.Width * frame.Height];
        frame.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    pixels[(y * rows.Width) + x] = IndexOf(row[x], indices, palette);
                }
            }
        });
        return new TerminalImage(frame.Width, frame.Height, palette, pixels);
    }

    private static byte IndexOf(Rgba32 pixel, Dictionary<Rgba32, byte> indices, List<TerminalColor> palette)
    {
        if (!indices.TryGetValue(pixel, out var index))
        {
            index = (byte)palette.Count;
            indices.Add(pixel, index);
            palette.Add(TerminalColor.FromRgb(pixel.R, pixel.G, pixel.B));
        }

        return index;
    }
}
