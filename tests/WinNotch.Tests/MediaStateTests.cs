namespace WinNotch.Tests;

public class MediaStateTests
{
    [Fact]
    public void Missing_title_uses_fallback() =>
        Assert.Equal("Lecture en cours", MediaState.Create("", null, true, false, true, false, null).Title);

    [Fact]
    public void Empty_state_disables_every_button()
    {
        var s = MediaState.Empty;
        Assert.False(s.CanPrevious || s.CanToggle || s.CanNext || s.IsPlaying);
    }
}
