using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinNotch.Tests;

public class CoverColorTests
{
    static Color Of(params Color[] stripes)
    {
        var pixels = new byte[32 * 32 * 4];
        for (var i = 0; i < 32 * 32; i++)
        {
            var c = stripes[i / 32 * stripes.Length / 32];
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2]) = (c.B, c.G, c.R);
        }
        return CoverColor.Of(BitmapSource.Create(32, 32, 96, 96, PixelFormats.Bgr32, null, pixels, 32 * 4));
    }

    static double Luminance(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;

    [Fact]
    public void Vivid_color_wins_over_grey_areas()
    {
        var c = Of(Colors.Gray, Colors.Gray, Colors.Gray, Colors.Crimson);
        Assert.True(c.R > 2 * c.G && c.R > 2 * c.B, c.ToString());
    }

    [Fact]
    public void White_text_stays_readable_on_a_bright_cover()
    {
        Assert.InRange(Luminance(Of(Colors.White)), 60, 101);
        Assert.InRange(Luminance(Of(Colors.Yellow)), 60, 101);
    }

    [Fact]
    public void Dark_cover_stays_dark() => Assert.InRange(Luminance(Of(Colors.Black)), 0, 5);
}
