using System.Runtime.InteropServices;

namespace WinNotch;

/// <summary>Battery of the laptop.</summary>
public record Battery(int Percent, bool Plugged)
{
    public string Glyph => ((char)(Percent >= 95 ? Plugged ? 0xEA93 : 0xE83F
        : Percent >= 85 && Plugged ? 0xE83E : (Plugged ? 0xE85A : 0xE850) + Percent / 10)).ToString();

    /// <returns>Null on a PC without battery.</returns>
    public static Battery? Read() => GetSystemPowerStatus(out var s) ? Parse(s.Plugged, s.Flag, s.Percent) : null;

    public static Battery? Parse(byte plugged, byte flag, byte percent) =>
        (flag & 128) != 0 || percent > 100 ? null : new(percent, plugged == 1); // 128 = no battery, 255 = unknown

    [StructLayout(LayoutKind.Sequential)]
    struct Status
    {
        public byte Plugged, Flag, Percent, Saver;
        public int Seconds, FullSeconds;
    }

    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out Status status);
}
