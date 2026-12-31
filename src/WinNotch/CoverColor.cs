using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinNotch;

public static class CoverColor
{
    const double MaxLuminance = 100; // keeps white text readable on top

    /// <summary>The cover's dominant color; vivid areas weigh more than grey ones.</summary>
    public static Color Of(BitmapSource cover)
    {
        var small = new FormatConvertedBitmap(
            new TransformedBitmap(cover, new ScaleTransform(16.0 / cover.PixelWidth, 16.0 / cover.PixelHeight)),
            PixelFormats.Bgr32, null, 0);
        var stride = small.PixelWidth * 4;
        var pixels = new byte[stride * small.PixelHeight];
        small.CopyPixels(pixels, stride, 0);

        double r = 0, g = 0, b = 0, total = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            double vivid = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) -
                           Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2]));
            var weight = 1 + vivid * vivid / 50;
            b += pixels[i] * weight;
            g += pixels[i + 1] * weight;
            r += pixels[i + 2] * weight;
            total += weight;
        }
        var luminance = (0.299 * r + 0.587 * g + 0.114 * b) / total;
        var scale = (luminance > MaxLuminance ? MaxLuminance / luminance : 1) / total;
        return Color.FromRgb((byte)(r * scale), (byte)(g * scale), (byte)(b * scale));
    }
}
