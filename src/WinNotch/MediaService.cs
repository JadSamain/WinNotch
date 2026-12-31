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

    public static MediaState Create(string? title, string? artist, bool isPlaying,
        bool canPrevious, bool canToggle, bool canNext, BitmapSource? cover) =>
        new(string.IsNullOrWhiteSpace(title) ? "Lecture en cours" : title, artist ?? "",
            isPlaying, canPrevious, canToggle, canNext, cover);
}

/// <summary>Follows the media session Windows considers current. Create and start it on the UI thread.</summary>
public class MediaService
{
    readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    SessionManager? _manager;
    Session? _session;
    int _refresh;

    public event Action<MediaState>? Changed;

    public async Task StartAsync()
    {
        _manager = await SessionManager.RequestAsync();
        _manager.CurrentSessionChanged += (_, _) => _ui.InvokeAsync(Attach);
        Attach();
    }

    // The player can vanish between the click and the call: nothing to do then.
    public Task PreviousAsync() => Try(async s => await s.TrySkipPreviousAsync());
    public Task ToggleAsync() => Try(async s => await s.TryTogglePlayPauseAsync());
    public Task NextAsync() => Try(async s => await s.TrySkipNextAsync());

    async Task Try(Func<Session, Task> action)
    {
        if (_session is not { } session) return;
        try { await action(session); } catch (Exception) { Refresh(); }
    }

    void Attach()
    {
        if (_session != null)
        {
            _session.MediaPropertiesChanged -= OnProperties;
            _session.PlaybackInfoChanged -= OnPlayback;
        }
        _session = _manager!.GetCurrentSession();
        if (_session != null)
        {
            _session.MediaPropertiesChanged += OnProperties;
            _session.PlaybackInfoChanged += OnPlayback;
        }
        Refresh();
    }

    void OnProperties(Session s, MediaPropertiesChangedEventArgs e) => _ui.InvokeAsync(Refresh);
    void OnPlayback(Session s, PlaybackInfoChangedEventArgs e) => _ui.InvokeAsync(Refresh);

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
                state = MediaState.Create(media.Title, media.Artist,
                    info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                    can.IsPreviousEnabled,
                    can.IsPlayPauseToggleEnabled || can.IsPlayEnabled || can.IsPauseEnabled,
                    can.IsNextEnabled, await LoadCoverAsync(media.Thumbnail));
            }
        }
        catch (Exception) { /* the session died while being read: show the empty state */ }
        if (turn == _refresh) Changed?.Invoke(state); // a newer refresh wins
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
