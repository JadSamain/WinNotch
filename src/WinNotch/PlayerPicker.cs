namespace WinNotch;

/// <summary>
/// Chooses the player to show: the one started last. Windows' own choice is not enough, it can stay on a paused
/// browser video while a music app is playing.
/// </summary>
public class PlayerPicker
{
    readonly List<string> _playing = new(); // oldest start first
    string? _current;

    public string? Pick(IReadOnlyList<(string App, bool Playing)> players, string? windowsChoice)
    {
        var playing = players.Where(p => p.Playing).Select(p => p.App).ToArray();
        _playing.RemoveAll(app => !playing.Contains(app));
        // Several at once only happens at startup: Windows' choice then counts as the latest.
        _playing.AddRange(playing.Except(_playing).OrderBy(app => app == windowsChoice).ToArray());
        return _current = _playing.LastOrDefault() ?? (players.Any(p => p.App == _current) ? _current : windowsChoice);
    }
}
