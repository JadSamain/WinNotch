using System.Windows;
using System.Windows.Media;

namespace WinNotch;

/// <summary>Elapsed time drawn as a dot matrix, 5 × 7 dots per digit.</summary>
public class DotClock : FrameworkElement
{
    const double Pitch = 3.8, Radius = 1.45;

    // One string of rows per digit, 5 dots per row.
    static readonly string[] Digits =
    {
        "01110 10001 10011 10101 11001 10001 01110", "00100 01100 00100 00100 00100 00100 01110",
        "01110 10001 00001 00110 01000 10000 11111", "11110 00001 00001 01110 00001 00001 11110",
        "00010 00110 01010 10010 11111 00010 00010", "11111 10000 11110 00001 00001 10001 01110",
        "00110 01000 10000 11110 10001 10001 01110", "11111 00001 00010 00100 01000 01000 01000",
        "01110 10001 10001 01110 10001 10001 01110", "01110 10001 10001 01111 00001 00010 01100",
    };
    static readonly string[] Colon = "0 0 1 0 1 0 0".Split(' ');

    string _text = "00:00";

    public TimeSpan Elapsed
    {
        set
        {
            var text = value.TotalHours >= 1 ? $"{(int)value.TotalHours}:{value:mm\\:ss}" : $"{value:mm\\:ss}";
            if (text == _text) return;
            _text = text;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    static string[] Rows(char c) => c == ':' ? Colon : Digits[c - '0'].Split(' ');

    protected override Size MeasureOverride(Size available) =>
        new((_text.Sum(c => Rows(c)[0].Length + 1) - 1) * Pitch, 7 * Pitch);

    protected override void OnRender(DrawingContext drawing)
    {
        var column = 0;
        foreach (var rows in _text.Select(Rows))
        {
            for (var y = 0; y < rows.Length; y++)
                for (var x = 0; x < rows[y].Length; x++)
                    if (rows[y][x] == '1')
                        drawing.DrawEllipse(Brushes.White, null, new((column + x + 0.5) * Pitch, (y + 0.5) * Pitch), Radius, Radius);
            column += rows[0].Length + 1;
        }
    }
}
