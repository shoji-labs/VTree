using System.Collections;
using System.Management.Automation;
using SkiaSharp;
using TerminalColor = ShojiTty.Terminal.Color;
using TerminalImage = ShojiTty.Terminal.TerminalImage;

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
/// draws (<see cref="TerminalImage"/>): decoded with SkiaSharp (a JPEG scaled
/// down while it is read), turned the way its EXIF says, fitted inside the
/// size asked and centred on the background, then reduced to the 256 colours
/// a Sixel image holds (<see cref="PictureQuantizer"/>).
/// </summary>
public static class PictureDecoder
{
    /// <summary>The most colours a picture keeps (a Sixel image's palette).</summary>
    public const int MaxColors = PictureQuantizer.MaxColors;

    /// <summary>The longest side a zoomed picture is made at (8192 px: 256 MB of pixels at most); a deeper zoom stops there.</summary>
    public const int MaxSide = 8192;

    private const int BytesPerPixel = 4;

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
        foreach (var frame in Frames(output, size, window))
        {
            using (frame)
            {
                yield return frame.View(size, window);
            }
        }
    }

    /// <summary>
    /// As <see cref="Decode"/>, the decoded frames themselves, upright, each
    /// to make views from (<see cref="PictureFrame.View"/>): moving over a
    /// zoomed picture makes the new view from the frame already decoded.
    /// The caller disposes each frame.
    /// </summary>
    public static IEnumerable<PictureFrame> Frames(object? output, PictureSize size, PictureWindow window = default)
    {
        NativeLibraries.Register();
        var value = Unwrap(output);
        if (value is IDictionary or PSObject)
        {
            yield return new PictureFrame(value is IDictionary map
                ? Pixels(map["Width"], map["Height"], map["Rgba"])
                : Pixels(((PSObject)value).Properties["Width"]?.Value, ((PSObject)value).Properties["Height"]?.Value, ((PSObject)value).Properties["Rgba"]?.Value));
            yield break;
        }

        using var data = Encoded(value);
        using var codec = SKCodec.Create(data) ?? throw new ArgumentException("Not an image SkiaSharp can read.", nameof(output));
        foreach (var frame in BitmapsOf(codec, Enlarged(size, window)))
        {
            if (Oriented(frame, codec.EncodedOrigin) is { } oriented)
            {
                frame.Dispose();
                yield return new PictureFrame(oriented);
            }
            else
            {
                yield return new PictureFrame(frame);
            }
        }
    }

    private static SKData Encoded(object? output) => output switch
    {
        string path => SKData.Create(path) ?? throw new ArgumentException($"Cannot read {path}.", nameof(output)),
        FileInfo file => SKData.Create(file.FullName) ?? throw new ArgumentException($"Cannot read {file.FullName}.", nameof(output)),
        Stream stream => SKData.Create(Rewound(stream)),
        byte[] bytes => SKData.CreateCopy(bytes),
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

    private static object? Unwrap(object? value) => value is PSObject { BaseObject: not PSCustomObject } wrapped ? wrapped.BaseObject : value;

    private static SKBitmap Pixels(object? width, object? height, object? rgba)
    {
        var w = LanguagePrimitives.ConvertTo<int>(Unwrap(width));
        var h = LanguagePrimitives.ConvertTo<int>(Unwrap(height));
        if (Unwrap(rgba) is not byte[] bytes || bytes.Length != w * h * BytesPerPixel)
        {
            throw new ArgumentException($"Pixels of {w}x{h} need {w * h * BytesPerPixel} bytes of Rgba.", nameof(rgba));
        }

        var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, bitmap.GetPixels(), bytes.Length);
        return bitmap;
    }

    private static bool Decoded(SKCodecResult result) => result is SKCodecResult.Success or SKCodecResult.IncompleteInput;

    // Each frame as a bitmap of its own. A still picture is decoded at the
    // smallest size the codec offers (a JPEG in eighths) that still fills
    // the size it is shown at; an animation's frames build on earlier ones.
    private static IEnumerable<SKBitmap> BitmapsOf(SKCodec codec, (int Width, int Height) shown)
    {
        var frames = codec.FrameInfo;
        if (frames.Length <= 1)
        {
            var info = Scaled(codec, shown);
            var bitmap = new SKBitmap(info);
            var result = codec.GetPixels(info, bitmap.GetPixels());
            if (!Decoded(result))
            {
                bitmap.Dispose();
                throw new ArgumentException($"The image could not be decoded: {result}.");
            }

            yield return bitmap;
            yield break;
        }

        var full = codec.Info.WithColorType(SKColorType.Rgba8888).WithAlphaType(SKAlphaType.Premul);
        var required = frames.Select(f => f.RequiredFrame).Where(r => r >= 0).ToHashSet();
        var kept = new Dictionary<int, SKBitmap>();
        try
        {
            for (var i = 0; i < frames.Length; i++)
            {
                var prior = frames[i].RequiredFrame;
                var bitmap = prior >= 0 && kept.TryGetValue(prior, out var earlier) ? earlier.Copy() : new SKBitmap(full);
                if (prior < 0 || !kept.ContainsKey(prior))
                {
                    bitmap.Erase(SKColors.Transparent);
                    prior = -1;
                }

                var result = codec.GetPixels(full, bitmap.GetPixels(), new SKCodecOptions(i, prior));
                if (!Decoded(result))
                {
                    bitmap.Dispose();
                    throw new ArgumentException($"Frame {i} could not be decoded: {result}.");
                }

                if (required.Contains(i))
                {
                    kept[i] = bitmap.Copy();
                }

                yield return bitmap;
            }
        }
        finally
        {
            foreach (var bitmap in kept.Values)
            {
                bitmap.Dispose();
            }
        }
    }

    private static bool IsTurned(SKEncodedOrigin origin) => origin >= SKEncodedOrigin.LeftTop;

    // The codec's own size, or a smaller one it decodes to directly (a JPEG
    // in eighths) when that still covers the size shown.
    private static SKImageInfo Scaled(SKCodec codec, (int Width, int Height) shown)
    {
        var info = codec.Info.WithColorType(SKColorType.Rgba8888).WithAlphaType(SKAlphaType.Premul);
        var (width, height) = IsTurned(codec.EncodedOrigin) ? (shown.Height, shown.Width) : shown;
        var scale = (float)Math.Min(width / (double)info.Width, height / (double)info.Height);
        if (scale >= 1)
        {
            return info;
        }

        var smaller = codec.GetScaledDimensions(scale);
        var covers = Math.Min(smaller.Width / (double)info.Width, smaller.Height / (double)info.Height) >= scale;
        return covers ? info.WithSize(smaller.Width, smaller.Height) : info;
    }

    // The picture turned upright as its EXIF says, or null when it already is.
    private static SKBitmap? Oriented(SKBitmap frame, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft)
        {
            return null;
        }

        var (w, h) = (frame.Width, frame.Height);
        var turned = new SKBitmap(IsTurned(origin) ? frame.Info.WithSize(h, w) : frame.Info);
        // x' = ScaleX x + SkewX y + TransX, y' = SkewY x + ScaleY y + TransY.
        var matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            _ => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1), // LeftBottom
        };
        using var canvas = new SKCanvas(turned);
        canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(matrix);
        canvas.DrawBitmap(frame, 0, 0);
        return turned;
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

    // The picture fitted at the zoomed size (its own shape, no border), so
    // the zoom and the arrows move over the picture, not over a border
    // around it; the part in view drawn on the background, then quantized.
    internal static TerminalImage Picture(SKBitmap frame, PictureSize size, PictureWindow window)
    {
        var enlarged = Enlarged(size, window);
        var scale = Math.Min(enlarged.Width / (double)frame.Width, enlarged.Height / (double)frame.Height);
        var fitted = (Width: Math.Max(1, (int)Math.Round(frame.Width * scale)), Height: Math.Max(1, (int)Math.Round(frame.Height * scale)));
        var across = Axis(fitted.Width, size.Width, window.IsWhole ? 0.5 : window.X);
        var down = Axis(fitted.Height, size.Height, window.IsWhole ? 0.5 : window.Y);
        var source = new SKRect(
            (float)(across.From / scale),
            (float)(down.From / scale),
            (float)((across.From + across.Length) / scale),
            (float)((down.From + down.Length) / scale));
        var target = SKRect.Create(across.At, down.At, across.Length, down.Length);

        using var view = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(view))
        using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High })
        {
            canvas.Clear(new SKColor(size.Background.R, size.Background.G, size.Background.B));
            canvas.DrawBitmap(frame, source, target, paint);
        }

        return PictureQuantizer.Quantize(view.GetPixelSpan(), view.Width, view.Height, view.RowBytes);
    }
}

/// <summary>
/// One decoded frame of a picture, upright (<see cref="PictureDecoder.Frames"/>):
/// any part of it is made into a picture the terminal draws, without
/// decoding the file again.
/// </summary>
public sealed class PictureFrame : IDisposable
{
    private readonly SKBitmap _bitmap;

    internal PictureFrame(SKBitmap bitmap) => _bitmap = bitmap;

    /// <summary>Its pixels across.</summary>
    public int Width => _bitmap.Width;

    /// <summary>Its pixels down.</summary>
    public int Height => _bitmap.Height;

    /// <summary>The part of it in <paramref name="window"/>, fitted as <see cref="PictureDecoder.Decode"/> fits it.</summary>
    public TerminalImage View(PictureSize size, PictureWindow window = default) => PictureDecoder.Picture(_bitmap, size, window);

    /// <summary>Lets its pixels go.</summary>
    public void Dispose() => _bitmap.Dispose();
}
