using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using SessionManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace WinNotch;

public record MediaState(string Title, string Artist, bool IsPlaying,
    bool CanPrevious, bool CanToggle, bool CanNext, BitmapSource? Cover)
{
    public static readonly MediaState Empty = new("Aucune musique", "", false, false, false, false, null);

    /// <summary>Position when the player last reported it, at <see cref="ReadAt"/>.</summary>
    public TimeSpan Position { get; init; }
    public DateTimeOffset ReadAt { get; init; }
    public double Rate { get; init; } = 1;

    /// <summary>Zero when unknown.</summary>
    public TimeSpan Duration { get; init; }
    public bool CanSeek { get; init; }

    /// <summary>Position for a point on the progress bar, 0 being its start and 1 its end.</summary>
    public TimeSpan At(double ratio) => double.IsNaN(ratio) ? TimeSpan.Zero : Duration * Math.Clamp(ratio, 0, 1);

    public static string TitleOr(string? title) => string.IsNullOrWhiteSpace(title) ? "Lecture en cours" : title;

    /// <summary>Apple Music sends "artist — album" as the artist.</summary>
    public static string ArtistOf(string? artist) => (artist ?? "").Split(" — ")[0];

    /// <summary>
    /// Apple Music cuts its position to whole seconds, up to a second late. The real one is between this second and the
    /// next: bringing our own estimate back into that range, report after report, makes it exact.
    /// </summary>
    public static TimeSpan Refine(TimeSpan expected, TimeSpan reported)
    {
        var second = TimeSpan.FromSeconds(1);
        if (reported.Ticks % TimeSpan.TicksPerSecond != 0) return reported;
        if (expected < reported - second || expected > reported + 2 * second) return reported + second / 2;
        return expected < reported ? reported : expected > reported + second ? reported + second : expected;
    }

    /// <summary>Players report their position only now and then: work out where it is at this moment.</summary>
    public TimeSpan PositionAt(DateTimeOffset now)
    {
        var position = IsPlaying ? Position + (now - ReadAt) * Rate : Position;
        return position > Duration ? Duration : position < TimeSpan.Zero ? TimeSpan.Zero : position;
    }
}

/// <summary>Follows the player started last. Create and start it on the UI thread.</summary>
public class MediaService
{
    readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    SessionManager? _manager;
    static readonly TimeSpan SeekDelay = TimeSpan.FromSeconds(1.5);

    readonly PlayerPicker _picker = new();
    IReadOnlyList<Session> _sessions = Array.Empty<Session>();
    Session? _session;
    MediaState _state = MediaState.Empty;
    DateTime _holdPosition;
    int _refresh;

    public event Action<MediaState>? Changed;

    public async Task StartAsync()
    {
        _manager = await SessionManager.RequestAsync();
        _manager.SessionsChanged += (_, _) => _ui.InvokeAsync(ListSessions);
        ListSessions();
    }

    // The player can vanish between the click and the call: nothing to do then.
    public Task PreviousAsync() => Try(async s => await s.TrySkipPreviousAsync());
    public Task ToggleAsync() => Try(async s => await s.TryTogglePlayPauseAsync());
    public Task NextAsync() => Try(async s => await s.TrySkipNextAsync());

    public Task SeekAsync(TimeSpan position) => Try(async s =>
    {
        var moved = AppleMusic.Is(s.SourceAppUserModelId) ? await Task.Run(() => AppleMusic.Seek(position))
            : await s.TryChangePlaybackPositionAsync((s.GetTimelineProperties().StartTime + position).Ticks);
        if (!moved) return;
        // Players still report the old position for a moment: show the new one meanwhile, so the bar does not jump back.
        _state = _state with { Position = position, ReadAt = DateTimeOffset.UtcNow };
        _holdPosition = DateTime.UtcNow + SeekDelay;
        Changed?.Invoke(_state);
        await Task.Delay(SeekDelay);
        if (_state.IsPlaying) Refresh(); // when paused, Apple Music reports the old position until it resumes
    });

    async Task Try(Func<Session, Task> action)
    {
        if (_session is not { } session) return;
        try { await action(session); } catch (Exception) { Refresh(); }
    }

    void ListSessions()
    {
        foreach (var session in _sessions) session.PlaybackInfoChanged -= OnPlayback;
        _sessions = _manager!.GetSessions();
        foreach (var session in _sessions) session.PlaybackInfoChanged += OnPlayback;
        Follow();
    }

    void Follow()
    {
        var players = _sessions.Select(s => (Session: s, App: s.SourceAppUserModelId, Playing: IsPlaying(s))).ToArray();
        var app = _picker.Pick(players.Select(p => (p.App, p.Playing)).ToArray(), _manager!.GetCurrentSession()?.SourceAppUserModelId);
        var chosen = players.Where(p => p.App == app).OrderByDescending(p => p.Playing).FirstOrDefault().Session;
        if (chosen != _session)
        {
            if (_session != null)
            {
                _session.MediaPropertiesChanged -= OnProperties;
                _session.TimelinePropertiesChanged -= OnTimeline;
            }
            _session = chosen;
            if (_session != null)
            {
                _session.MediaPropertiesChanged += OnProperties;
                _session.TimelinePropertiesChanged += OnTimeline;
            }
        }
        Refresh();
    }

    static bool IsPlaying(Session session)
    {
        try { return session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
        catch (Exception) { return false; } // the player is closing
    }

    void OnProperties(Session s, MediaPropertiesChangedEventArgs e) => _ui.InvokeAsync(Refresh);
    void OnPlayback(Session s, PlaybackInfoChangedEventArgs e) => _ui.InvokeAsync(Follow);

    void OnTimeline(Session s, TimelinePropertiesChangedEventArgs e) => _ui.InvokeAsync(() =>
    {
        if (s != _session) return;
        try { _state = WithTimeline(_state, s); } catch (Exception) { return; }
        Changed?.Invoke(_state);
    });

    MediaState WithTimeline(MediaState state, Session session)
    {
        var timeline = session.GetTimelineProperties();
        if (DateTime.UtcNow < _holdPosition)
            return state with { Position = _state.Position, ReadAt = _state.ReadAt, Duration = timeline.EndTime - timeline.StartTime };
        // Some players leave the date empty (year 1601).
        var readAt = timeline.LastUpdatedTime.Year < 2000 ? DateTimeOffset.UtcNow : timeline.LastUpdatedTime;
        return state with
        {
            Position = MediaState.Refine(_state.PositionAt(readAt), timeline.Position - timeline.StartTime),
            Duration = timeline.EndTime - timeline.StartTime,
            ReadAt = readAt,
        };
    }

    async void Refresh()
    {
        var turn = ++_refresh;
        var state = MediaState.Empty;
        try
        {
            if (_session is { } session)
            {
                var info = session.GetPlaybackInfo();
                var media = await session.TryGetMediaPropertiesAsync();
                var can = info.Controls;
                state = new MediaState(MediaState.TitleOr(media.Title), MediaState.ArtistOf(media.Artist),
                    info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                    can.IsPreviousEnabled,
                    can.IsPlayPauseToggleEnabled || can.IsPlayEnabled || can.IsPauseEnabled,
                    can.IsNextEnabled, await LoadCoverAsync(media.Thumbnail)) { Rate = info.PlaybackRate ?? 1, CanSeek = can.IsPlaybackPositionEnabled || AppleMusic.Is(session.SourceAppUserModelId) };
                state = WithTimeline(state, session);
            }
        }
        catch (Exception) { /* the session died while being read: show the empty state */ }
        if (turn != _refresh) return; // a newer refresh wins
        _state = state;
        Changed?.Invoke(state);
    }

    static async Task<BitmapSource?> LoadCoverAsync(Windows.Storage.Streams.IRandomAccessStreamReference? reference)
    {
        if (reference == null) return null;
        try
        {
            using var source = await reference.OpenReadAsync();
            using var memory = new MemoryStream();
            await source.AsStreamForRead().CopyToAsync(memory);
            memory.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelHeight = 220;
            image.StreamSource = memory;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception) { return null; } // broken artwork must not hide the title and the buttons
    }
}
