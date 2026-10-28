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

    /// <summary>
    /// The pictures of one object a viewer wrote: a file path or
    /// <see cref="FileInfo"/>, a <see cref="Stream"/> or bytes of an encoded
    /// image (each frame of an animated one), or pixels
    /// (<c>@{ Width; Height; Rgba }</c>, four bytes a pixel). Throws for
    /// anything else, or an image it cannot read.
    /// </summary>
    public static IEnumerable<TerminalImage> Decode(object? output, PictureSize size)
    {
        var options = new DecoderOptions { TargetSize = new Size(size.Width, size.Height) };
        using var image = Read(Unwrap(output), options);
        for (var i = 0; i < image.Frames.Count; i++)
        {
            using var frame = image.Frames.CloneFrame(i);
            yield return Picture(frame, size);
        }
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
    private static TerminalImage Picture(Image<Rgba32> frame, PictureSize size)
    {
        var background = SixLabors.ImageSharp.Color.FromPixel(new Rgba32(size.Background.R, size.Background.G, size.Background.B));
        frame.Mutate(x => x
            .AutoOrient()
            .Resize(new ResizeOptions { Size = new Size(size.Width, size.Height), Mode = ResizeMode.Pad, PadColor = background })
            .BackgroundColor(background)
            .Quantize(new WuQuantizer(new QuantizerOptions { MaxColors = MaxColors })));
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
