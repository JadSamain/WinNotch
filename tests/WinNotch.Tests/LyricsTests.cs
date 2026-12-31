using System.Net;
using System.Net.Http;

namespace WinNotch.Tests;

public class LyricsTests
{
    readonly FakeHttp _http = new();
    Task<IReadOnlyList<LyricLine>> Find(int seconds) =>
        Lyrics.FindAsync(new HttpClient(_http), "Titre", "Artiste", TimeSpan.FromSeconds(seconds));

    [Fact]
    public void Parses_and_sorts_timestamps() => Assert.Equal(
        new LyricLine[] { new(TimeSpan.FromSeconds(1.5), "un"), new(TimeSpan.FromSeconds(5), "deux"), new(TimeSpan.FromSeconds(61), "un") },
        Lyrics.Parse("[ar:Quelqu'un]\n[00:01.50][01:01.00] un\r\n[00:05.00]deux\nsans horodatage"));

    [Fact]
    public void Current_and_next_line_follow_the_position()
    {
        var lines = Lyrics.Parse("[00:02.00]a\n[00:04.00]b");
        Assert.Equal(("", "a"), Lyrics.At(lines, TimeSpan.FromSeconds(1)));
        Assert.Equal(("a", "b"), Lyrics.At(lines, TimeSpan.FromSeconds(2)));
        Assert.Equal(("b", ""), Lyrics.At(lines, TimeSpan.FromSeconds(9)));
        Assert.Equal(("", ""), Lyrics.At(Array.Empty<LyricLine>(), TimeSpan.Zero));
    }

    [Theory]
    [InlineData("Titre", "Artiste", "Titre Artiste")]
    [InlineData("Titre (Official Video) [4K]", "Artiste - Topic", "Titre Artiste")]
    [InlineData("Artiste - Titre (Clip officiel)", "ArtisteVEVO", "Artiste - Titre")] // YouTube: the title says it all
    public void Search_text_drops_video_noise(string title, string artist, string expected) =>
        Assert.Equal(expected, Lyrics.Query(title, artist));

    [Fact]
    public async Task Picks_the_synced_version_with_the_closest_duration()
    {
        _http.Body = "[{\"duration\":200,\"syncedLyrics\":null},{\"duration\":203,\"syncedLyrics\":\"[00:01.00]loin\"}," +
                     "{\"duration\":201,\"syncedLyrics\":\"[00:01.00]proche\"}]";
        Assert.Equal("proche", (await Find(200)).Single().Text);
        Assert.Equal("https://lrclib.net/api/search?q=Titre%20Artiste", _http.LastUrl!.AbsoluteUri);
    }

    [Fact]
    public async Task Another_length_is_another_song()
    {
        _http.Body = "[{\"duration\":300,\"syncedLyrics\":\"[00:01.00]x\"}]";
        Assert.Empty(await Find(200));
    }

    [Fact]
    public async Task Service_down_means_no_lyrics()
    {
        _http.Status = HttpStatusCode.InternalServerError;
        Assert.Empty(await Find(200));
    }
}
