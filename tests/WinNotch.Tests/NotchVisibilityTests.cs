namespace WinNotch.Tests;

public class NotchVisibilityTests
{
    [Theory]
    [InlineData(2, true)]   // full-screen app
    [InlineData(3, true)]   // full-screen Direct3D game
    [InlineData(5, false)]  // normal desktop
    public void Hides_only_for_fullscreen_apps(int userState, bool hidden) =>
        Assert.Equal(hidden, NotchWindow.ShouldHide(userState));
}
