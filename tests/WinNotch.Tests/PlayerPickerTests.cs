namespace WinNotch.Tests;

public class PlayerPickerTests
{
    readonly PlayerPicker _picker = new();

    // Windows keeps naming the browser as the current player: that is the bug these tests pin down.
    string? Pick(params (string, bool)[] players) => _picker.Pick(players, "web");

    [Fact]
    public void Player_started_last_wins_over_the_one_windows_names()
    {
        Assert.Equal("web", Pick(("web", true), ("apple", false)));
        Assert.Equal("apple", Pick(("web", true), ("apple", true)));
    }

    [Fact]
    public void Playing_wins_over_paused() => Assert.Equal("apple", Pick(("web", false), ("apple", true)));

    [Fact]
    public void Pausing_goes_back_to_the_one_still_playing()
    {
        Pick(("web", true), ("apple", false));
        Pick(("web", true), ("apple", true));
        Assert.Equal("web", Pick(("web", true), ("apple", false)));
    }

    [Fact]
    public void Paused_player_stays_when_nothing_else_plays()
    {
        Pick(("web", false), ("apple", true));
        Assert.Equal("apple", Pick(("web", false), ("apple", false)));
    }

    [Fact]
    public void Closed_player_is_forgotten()
    {
        Pick(("web", false), ("apple", true));
        Assert.Equal("web", Pick(("web", false)));
        Assert.Null(new PlayerPicker().Pick(Array.Empty<(string, bool)>(), null));
    }

    [Fact]
    public void At_startup_windows_decides_between_two_playing() =>
        Assert.Equal("web", Pick(("web", true), ("apple", true)));
}
