using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinNotch;

public record LyricLine(TimeSpan Time, string Text);

/// <summary>Synced lyrics from lrclib.net. The song title and artist are sent there, so only call it when the user asked for lyrics.</summary>
public static class Lyrics
{
    static readonly Regex Stamp = new(@"\[(\d+):(\d+(?:\.\d+)?)\]");

    public static IReadOnlyList<LyricLine> Parse(string lrc) => lrc.Split('\n')
        .SelectMany(line => Stamp.Matches(line).Select(m => new LyricLine(
            TimeSpan.FromSeconds(int.Parse(m.Groups[1].Value) * 60 + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)),
            Stamp.Replace(line, "").Trim())))
        .OrderBy(line => line.Time).ToArray();

    public static (string Current, string Next) At(IReadOnlyList<LyricLine> lines, TimeSpan position)
    {
        var next = lines.TakeWhile(line => line.Time <= position).Count();
        return (next > 0 ? lines[next - 1].Text : "", next < lines.Count ? lines[next].Text : "");
    }

    public static string Query(string title, string artist)
    {
        title = Regex.Replace(title, @"\s*(\([^)]*\)|\[[^\]]*\])", "").Trim();
        artist = Regex.Replace(artist, @"\s*(- Topic|VEVO)$", "");
        return title.Contains(" - ") ? title : $"{title} {artist}".Trim();
    }

    /// <returns>Empty when nothing matches or the service is unavailable.</returns>
    public static async Task<IReadOnlyList<LyricLine>> FindAsync(HttpClient http, string title, string artist, TimeSpan duration)
    {
        try
        {
            var json = await http.GetStringAsync("https://lrclib.net/api/search?q=" + Uri.EscapeDataString(Query(title, artist)));
            var best = JsonSerializer.Deserialize<JsonElement>(json).EnumerateArray()
                .Where(song => song.GetProperty("syncedLyrics").ValueKind == JsonValueKind.String)
                .Select(song => (Gap: Math.Abs(song.GetProperty("duration").GetDouble() - duration.TotalSeconds),
                    Text: song.GetProperty("syncedLyrics").GetString()!))
                .Where(song => song.Gap <= 4) // another length is another version, its timing would be wrong
                .OrderBy(song => song.Gap).FirstOrDefault();
            return best.Text == null ? Array.Empty<LyricLine>() : Parse(best.Text);
        }
        catch (Exception) { return Array.Empty<LyricLine>(); } // lyrics are a bonus: never disturb the player
    }
}
