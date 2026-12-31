namespace WinNotch.Tests;

public class BrightnessTests
{
    [Theory]
    [InlineData(0, 100, 40, 40)]
    [InlineData(20, 220, 120, 50)] // monitors choose their own range
    [InlineData(0, 0, 0, 0)]       // nonsense answer: no division by zero
    public void Monitor_range_becomes_a_percentage(uint min, uint max, uint value, int percent) =>
        Assert.Equal(percent, Brightness.ToPercent(min, value, max));

    [Theory]
    [InlineData(0, 100, 40, 40)]
    [InlineData(20, 220, 50, 120)]
    [InlineData(20, 220, 100, 220)]
    public void Percentage_goes_back_to_the_monitor_range(uint min, uint max, int percent, uint value) =>
        Assert.Equal(value, Brightness.FromPercent(min, percent, max));
}
