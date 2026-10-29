using TerminalColor = PwrZTree.Terminal.Color;
using TerminalImage = PwrZTree.Terminal.TerminalImage;

namespace PwrZTree;

/// <summary>
/// Opaque RGBA pixels reduced to the colours a Sixel image holds: the exact
/// colours when there are few enough, else a median cut of a 5-bit-a-channel
/// histogram (each colour the mean of the pixels it stands for), with
/// Floyd–Steinberg dithering so photos keep their gradients.
/// </summary>
public static class PictureQuantizer
{
    /// <summary>The most colours a picture keeps (a Sixel image's palette).</summary>
    public const int MaxColors = 256;

    private const int Bits = 5;
    private const int Levels = 1 << Bits;
    private const int Shift = 8 - Bits;
    private const int BytesPerPixel = 4;

    /// <summary>The picture of <paramref name="width"/> x <paramref name="height"/> RGBA pixels, <paramref name="rowBytes"/> apart (alpha ignored).</summary>
    public static TerminalImage Quantize(ReadOnlySpan<byte> rgba, int width, int height, int rowBytes)
    {
        var exact = Exact(rgba, width, height, rowBytes);
        return exact ?? Reduced(rgba, width, height, rowBytes);
    }

    private static int Rgb(ReadOnlySpan<byte> rgba, int at) => (rgba[at] << 16) | (rgba[at + 1] << 8) | rgba[at + 2];

    private static TerminalColor ColorOf(int rgb) => TerminalColor.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    // The picture with its own colours, or null when it has more than a palette holds.
    private static TerminalImage? Exact(ReadOnlySpan<byte> rgba, int width, int height, int rowBytes)
    {
        var indices = new Dictionary<int, byte>();
        var palette = new List<TerminalColor>();
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var rgb = Rgb(rgba, (y * rowBytes) + (x * BytesPerPixel));
                if (!indices.TryGetValue(rgb, out var index))
                {
                    if (palette.Count == MaxColors)
                    {
                        return null;
                    }

                    index = (byte)palette.Count;
                    indices.Add(rgb, index);
                    palette.Add(ColorOf(rgb));
                }

                pixels[(y * width) + x] = index;
            }
        }

        return new TerminalImage(width, height, palette, pixels);
    }

    private static int Bin(int r, int g, int b) => ((r >> Shift) << (2 * Bits)) | ((g >> Shift) << Bits) | (b >> Shift);

    private static int Channel(int bin, int channel) => (bin >> ((2 - channel) * Bits)) & (Levels - 1);

    private static TerminalImage Reduced(ReadOnlySpan<byte> rgba, int width, int height, int rowBytes)
    {
        var histogram = new Histogram(Levels * Levels * Levels);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var at = (y * rowBytes) + (x * BytesPerPixel);
                histogram.Add(rgba[at], rgba[at + 1], rgba[at + 2]);
            }
        }

        var palette = MedianCut(histogram);
        return Dithered(rgba, width, height, rowBytes, palette);
    }

    private sealed class Histogram(int bins)
    {
        public long[] Count { get; } = new long[bins];
        public long[] Red { get; } = new long[bins];
        public long[] Green { get; } = new long[bins];
        public long[] Blue { get; } = new long[bins];

        public void Add(int r, int g, int b)
        {
            var bin = Bin(r, g, b);
            Count[bin]++;
            Red[bin] += r;
            Green[bin] += g;
            Blue[bin] += b;
        }

        public TerminalColor Mean(List<int> box)
        {
            long count = 0, r = 0, g = 0, b = 0;
            foreach (var bin in box)
            {
                count += Count[bin];
                r += Red[bin];
                g += Green[bin];
                b += Blue[bin];
            }

            return TerminalColor.FromRgb((byte)(r / count), (byte)(g / count), (byte)(b / count));
        }
    }

    // Boxes of occupied bins, the widest split at its median (by pixels)
    // until there are enough. Each box's widest channel is worked out once,
    // when it is made, not again for every split.
    private static List<TerminalColor> MedianCut(Histogram histogram)
    {
        var occupied = Enumerable.Range(0, histogram.Count.Length).Where(bin => histogram.Count[bin] > 0).ToList();
        var boxes = new List<(List<int> Box, int Channel, int Range)> { Widest(occupied) };
        while (boxes.Count < MaxColors)
        {
            var widest = 0;
            for (var i = 1; i < boxes.Count; i++)
            {
                if (boxes[i].Range > boxes[widest].Range)
                {
                    widest = i;
                }
            }

            var (box, channel, range) = boxes[widest];
            if (range == 0)
            {
                break; // every box is one bin
            }

            box.Sort((a, b) => Channel(a, channel).CompareTo(Channel(b, channel)));
            long total = 0;
            foreach (var bin in box)
            {
                total += histogram.Count[bin];
            }

            var split = 1;
            for (long seen = histogram.Count[box[0]]; split < box.Count - 1 && seen < total / 2; split++)
            {
                seen += histogram.Count[box[split]];
            }

            boxes[widest] = Widest(box[..split]);
            boxes.Add(Widest(box[split..]));
        }

        return boxes.Select(b => histogram.Mean(b.Box)).ToList();
    }

    private static (List<int> Box, int Channel, int Range) Widest(List<int> box)
    {
        Span<int> low = [Levels, Levels, Levels];
        Span<int> high = [-1, -1, -1];
        foreach (var bin in box)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                var value = Channel(bin, channel);
                low[channel] = Math.Min(low[channel], value);
                high[channel] = Math.Max(high[channel], value);
            }
        }

        var best = (Box: box, Channel: 0, Range: 0);
        for (var channel = 0; channel < 3; channel++)
        {
            if (high[channel] - low[channel] > best.Range)
            {
                best = (box, channel, high[channel] - low[channel]);
            }
        }

        return best;
    }

    // Each pixel the nearest colour, its error spread to the pixels not yet
    // done (7/16 right, 3/16, 5/16, 1/16 below). The errors of a row are
    // three ints a pixel, with a pixel's room either side.
    private static TerminalImage Dithered(ReadOnlySpan<byte> rgba, int width, int height, int rowBytes, List<TerminalColor> palette)
    {
        var nearest = new Nearest(palette);
        var colors = palette.Select(c => (R: (int)c.R, G: (int)c.G, B: (int)c.B)).ToArray();
        var pixels = new byte[width * height];
        var errors = new int[(width + 2) * 3];
        var below = new int[(width + 2) * 3];
        for (var y = 0; y < height; y++)
        {
            var row = y * rowBytes;
            for (var x = 0; x < width; x++)
            {
                var at = row + (x * BytesPerPixel);
                var here = (x + 1) * 3;
                var r = Math.Clamp(rgba[at] + (errors[here] / 16), 0, byte.MaxValue);
                var g = Math.Clamp(rgba[at + 1] + (errors[here + 1] / 16), 0, byte.MaxValue);
                var b = Math.Clamp(rgba[at + 2] + (errors[here + 2] / 16), 0, byte.MaxValue);
                var index = nearest.Of(r, g, b);
                pixels[(y * width) + x] = index;
                var got = colors[index];
                Spread(errors, below, here, r - got.R);
                Spread(errors, below, here + 1, g - got.G);
                Spread(errors, below, here + 2, b - got.B);
            }

            (errors, below) = (below, errors);
            Array.Clear(below);
        }

        return new TerminalImage(width, height, palette, pixels);
    }

    // One channel's error from the pixel at `here` (its index in the row's errors).
    private static void Spread(int[] errors, int[] below, int here, int error)
    {
        errors[here + 3] += error * 7;
        below[here - 3] += error * 3;
        below[here] += error * 5;
        below[here + 3] += error;
    }

    // The palette's nearest colour to a 5-bit bin, worked out once per bin.
    private sealed class Nearest(List<TerminalColor> palette)
    {
        private readonly short[] _cache = Enumerable.Repeat((short)-1, Levels * Levels * Levels).ToArray();

        public byte Of(int r, int g, int b)
        {
            var bin = Bin(r, g, b);
            if (_cache[bin] < 0)
            {
                _cache[bin] = Closest(r, g, b);
            }

            return (byte)_cache[bin];
        }

        private short Closest(int r, int g, int b)
        {
            var (best, distance) = (0, int.MaxValue);
            for (var i = 0; i < palette.Count; i++)
            {
                var (dr, dg, db) = (palette[i].R - r, palette[i].G - g, palette[i].B - b);
                var d = (dr * dr) + (dg * dg) + (db * db);
                if (d < distance)
                {
                    (best, distance) = (i, d);
                }
            }

            return (short)best;
        }
    }
}
