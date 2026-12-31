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
    [InlineData(0.5, 30)]
    [InlineData(-0.2, 0)] // dragged past either end of the bar
    [InlineData(1.4, 60)]
    [InlineData(double.NaN, 0)] // bar not laid out yet
    public void Point_on_the_bar_gives_a_position_in_the_song(double ratio, double seconds) =>
        Assert.Equal(seconds, Playing.At(ratio).TotalSeconds);

    [Theory]
    [InlineData(10.4, 10, 10.4)]  // agrees with the report: keep the finer estimate
    [InlineData(9.6, 10, 10)]     // we were late
    [InlineData(11.3, 10, 11)]    // we were early
    [InlineData(50, 10, 10.5)]    // moved by the user, or another song: start again from the middle
    [InlineData(10.9, 10.2, 10.2)] // a player that reports fractions is right
    public void Position_cut_to_whole_seconds_is_refined(double expected, double reported, double position) =>
        Assert.Equal(position, MediaState.Refine(TimeSpan.FromSeconds(expected), TimeSpan.FromSeconds(reported)).TotalSeconds, 3);

    [Fact]
    public void Clock_locks_on_what_apple_music_really_reports()
    {
        // Recorded: a report every 1.025 s, cut to the second below. The song really started at 26.43.
        var reports = new[] { (10.146, 43), (13.231, 46), (16.311, 49), (19.409, 52), (20.433, 54), (22.475, 56), (25.540, 59) };
        var (at, position) = (10.146, MediaState.Refine(TimeSpan.Zero, TimeSpan.FromSeconds(43)).TotalSeconds);
        foreach (var (stamp, seconds) in reports.Skip(1))
            (at, position) = (stamp, MediaState.Refine(TimeSpan.FromSeconds(position + stamp - at), TimeSpan.FromSeconds(seconds)).TotalSeconds);
        Assert.InRange(position, 25.540 - 26.43 + 60 - 0.1, 25.540 - 26.43 + 60 + 0.1);
    }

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
        Assert.False(s.CanPrevious || s.CanToggle || s.CanNext || s.CanSeek || s.IsPlaying);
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
