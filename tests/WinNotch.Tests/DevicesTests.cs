namespace WinNotch.Tests;

public class DevicesTests
{
    [Theory]
    [InlineData(1, 0, 80, 80, true)]
    [InlineData(0, 0, 35, 35, false)]
    [InlineData(1, 128, 255, null, false)] // desktop PC
    [InlineData(0, 255, 255, null, false)] // unknown
    [InlineData(1, 8, 255, null, false)]   // level not known yet
    public void Battery_is_read_only_when_there_is_one(byte plugged, byte flag, byte percent, int? expected, bool expectedPlugged)
    {
        var battery = Battery.Parse(plugged, flag, percent);
        Assert.Equal(expected, battery?.Percent);
        Assert.Equal(expectedPlugged, battery?.Plugged ?? false);
    }

    [Theory]
    [InlineData(0x240404, "\uE7F6")] // headset
    [InlineData(0x240418, "\uE7F6")] // headphones
    [InlineData(0x240414, "\uE7F5")] // loudspeaker
    [InlineData(0x5A020C, "\uE8EA")] // phone
    [InlineData(0x002540, "\uE765")] // keyboard
    [InlineData(0x002580, "\uE962")] // mouse
    [InlineData(0x002508, "\uE7FC")] // gamepad
    [InlineData(0, "\uE702")]        // anything else
    public void Classic_device_gets_its_logo(uint classOfDevice, string glyph) =>
        Assert.Equal(glyph, BluetoothDevices.GlyphOfClass(classOfDevice));

    [Theory]
    [InlineData(0x03C1, "\uE765")] // keyboard
    [InlineData(0x03C2, "\uE962")] // mouse
    [InlineData(0x03C4, "\uE7FC")] // gamepad
    [InlineData(0x0941, "\uE7F6")] // earbud
    [InlineData(0, "\uE702")]
    public void Low_energy_device_gets_its_logo(ushort appearance, string glyph) =>
        Assert.Equal(glyph, BluetoothDevices.GlyphOfAppearance(appearance));
}
