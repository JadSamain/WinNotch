namespace WinNotch.Tests;

public class MediaStateTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
    static readonly MediaState Playing = MediaState.Empty with
    {
        IsPlaying = true, Position = TimeSpan.FromSeconds(10), Duration = TimeSpan.FromSeconds(60), ReadAt = Now, Rate = 1,
    };

    [Theory]
    [InlineData("", "Lecture en cours")]
    [InlineData(null, "Lecture en cours")]
    [InlineData("Titre", "Titre")]
    public void Missing_title_uses_fallback(string? title, string shown) => Assert.Equal(shown, MediaState.TitleOr(title));

    [Theory]
    [InlineData("Artiste — Album - Single", "Artiste")] // Apple Music
    [InlineData("Artiste", "Artiste")]
    [InlineData(null, "")]
    public void Album_glued_to_the_artist_is_dropped(string? artist, string shown) =>
        Assert.Equal(shown, MediaState.ArtistOf(artist));

    [Fact]
    public void Empty_state_disables_every_button()
    {
        var s = MediaState.Empty;
        Assert.False(s.CanPrevious || s.CanToggle || s.CanNext || s.IsPlaying);
    }

    [Fact]
    public void Position_advances_while_playing() =>
        Assert.Equal(15, Playing.PositionAt(Now.AddSeconds(5)).TotalSeconds);

    [Fact]
    public void Position_follows_playback_speed() =>
        Assert.Equal(20, (Playing with { Rate = 2 }).PositionAt(Now.AddSeconds(5)).TotalSeconds);

    [Fact]
    public void Position_stands_still_when_paused() =>
        Assert.Equal(10, (Playing with { IsPlaying = false }).PositionAt(Now.AddSeconds(5)).TotalSeconds);

    [Fact]
    public void Position_never_passes_the_end() =>
        Assert.Equal(60, Playing.PositionAt(Now.AddHours(1)).TotalSeconds);
}
