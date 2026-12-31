namespace WinNotch.Tests;

public class SpringTests
{
    [Theory]
    [InlineData(0.8, 1.03)]  // panels: barely noticeable
    [InlineData(0.5, 1.25)]  // logos: a clear bounce
    public void Spring_goes_from_start_to_end_with_a_limited_bounce(double damping, double highest)
    {
        var path = Enumerable.Range(0, 101).Select(i => new Spring(damping).Ease(i / 100.0)).ToArray();
        Assert.Equal(0, path[0], 3);
        Assert.Equal(1, path[100], 3);
        Assert.InRange(path.Max(), 1, highest);
        Assert.InRange(path[98], 0.99, 1.01); // no jump on the last frame
    }
}
