using TerminalColor = PwrZTree.Terminal.Color;

namespace PwrZTree.Tests;

/// <summary>Pixels reduced to a Sixel image's palette: exact when they fit, close when they do not.</summary>
public class PictureQuantizerTests
{
    private const int BytesPerPixel = 4;
    private const int Side = 64;

    // A picture whose every pixel is a colour of its own: red across, green down, blue mixed.
    private static byte[] Gradient(int side)
    {
        var step = 256 / side;
        var rgba = new byte[side * side * BytesPerPixel];
        for (var y = 0; y < side; y++)
        {
            for (var x = 0; x < side; x++)
            {
                var at = ((y * side) + x) * BytesPerPixel;
                (rgba[at], rgba[at + 1], rgba[at + 2], rgba[at + 3]) = ((byte)(x * step), (byte)(y * step), (byte)((x + y) * step / 2), byte.MaxValue);
            }
        }

        return rgba;
    }

    [Fact]
    public void A_picture_with_few_colours_keeps_them_exactly()
    {
        var (width, height) = (2, 1);
        var (red, blue) = (TerminalColor.FromRgb(byte.MaxValue, 0, 0), TerminalColor.FromRgb(0, 0, byte.MaxValue));
        byte[] rgba = [red.R, red.G, red.B, byte.MaxValue, blue.R, blue.G, blue.B, byte.MaxValue];

        var picture = PictureQuantizer.Quantize(rgba, width, height, width * BytesPerPixel);

        Assert.Equal(red, picture.At(0, 0));
        Assert.Equal(blue, picture.At(1, 0));
    }

    [Fact]
    public void A_picture_with_more_colours_than_a_palette_holds_is_reduced_and_stays_close()
    {
        var rgba = Gradient(Side);
        var closeEnough = 12.0; // the mean difference per channel, out of 255

        var picture = PictureQuantizer.Quantize(rgba, Side, Side, Side * BytesPerPixel);

        Assert.True(picture.Palette.Count <= PictureQuantizer.MaxColors, $"{picture.Palette.Count} colours");
        double difference = 0;
        for (var y = 0; y < Side; y++)
        {
            for (var x = 0; x < Side; x++)
            {
                var at = ((y * Side) + x) * BytesPerPixel;
                var got = picture.At(x, y);
                difference += Math.Abs(got.R - rgba[at]) + Math.Abs(got.G - rgba[at + 1]) + Math.Abs(got.B - rgba[at + 2]);
            }
        }

        var channels = 3;
        Assert.True(difference / (Side * Side * channels) < closeEnough, $"mean difference {difference / (Side * Side * channels)}");
    }
}
