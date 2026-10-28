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

    // Boxes of occupied bins, the widest split at its median (by pixels) until there are enough.
    private static List<TerminalColor> MedianCut(Histogram histogram)
    {
        var occupied = Enumerable.Range(0, histogram.Count.Length).Where(bin => histogram.Count[bin] > 0).ToList();
        var boxes = new List<List<int>> { occupied };
        while (boxes.Count < MaxColors)
        {
            var (box, channel, range) = boxes.Select(b => Widest(b)).MaxBy(w => w.Range);
            if (range == 0)
            {
                break; // every box is one bin
            }

            box.Sort((a, b) => Channel(a, channel).CompareTo(Channel(b, channel)));
            var half = box.Sum(bin => histogram.Count[bin]) / 2;
            var split = 1;
            for (long seen = histogram.Count[box[0]]; split < box.Count - 1 && seen < half; split++)
            {
                seen += histogram.Count[box[split]];
            }

            boxes.Remove(box);
            boxes.Add(box[..split]);
            boxes.Add(box[split..]);
        }

        return boxes.Select(histogram.Mean).ToList();
    }

    private static (List<int> Box, int Channel, int Range) Widest(List<int> box)
    {
        var best = (Box: box, Channel: 0, Range: 0);
        for (var channel = 0; channel < 3; channel++)
        {
            var values = box.Select(bin => Channel(bin, channel)).ToList();
            var range = values.Max() - values.Min();
            if (range > best.Range)
            {
                best = (box, channel, range);
            }
        }

        return best;
    }

    // Each pixel the nearest colour, its error spread to the pixels not yet done (7/16 right, 3/16, 5/16, 1/16 below).
    private static TerminalImage Dithered(ReadOnlySpan<byte> rgba, int width, int height, int rowBytes, List<TerminalColor> palette)
    {
        var nearest = new Nearest(palette);
        var pixels = new byte[width * height];
        var errors = new int[width + 2, 3];
        var below = new int[width + 2, 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var at = (y * rowBytes) + (x * BytesPerPixel);
                var wanted = new int[3];
                for (var c = 0; c < 3; c++)
                {
                    wanted[c] = Math.Clamp(rgba[at + c] + (errors[x + 1, c] / 16), 0, byte.MaxValue);
                }

                var index = nearest.Of(wanted[0], wanted[1], wanted[2]);
                pixels[(y * width) + x] = index;
                var got = palette[index];
                int[] error = [wanted[0] - got.R, wanted[1] - got.G, wanted[2] - got.B];
                for (var c = 0; c < 3; c++)
                {
                    errors[x + 2, c] += error[c] * 7;
                    below[x, c] += error[c] * 3;
                    below[x + 1, c] += error[c] * 5;
                    below[x + 2, c] += error[c];
                }
            }

            (errors, below) = (below, errors);
            Array.Clear(below);
        }

        return new TerminalImage(width, height, palette, pixels);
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
