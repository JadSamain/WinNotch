namespace WinNotch.Tests;

public class NotchVisibilityTests
{
    [Theory]
    [InlineData(2, "game", true)]     // full-screen app
    [InlineData(2, "Discord", false)] // the notch controls it
    [InlineData(3, "game", true)]     // full-screen Direct3D game
    [InlineData(5, "game", false)]    // normal desktop
    public void Hides_only_for_fullscreen_apps(int userState, string frontApp, bool hidden) =>
        Assert.Equal(hidden, NotchWindow.ShouldHide(userState, () => frontApp));
}
