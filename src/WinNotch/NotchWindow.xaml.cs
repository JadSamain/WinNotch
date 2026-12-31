using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Devices.Radios;

namespace WinNotch;

public enum NotchTab { Home, Call, Files, Clipboard, Controls }

record MemberView(string Name, Brush? Avatar, bool Speaking, string More = "")
{
    public double Ring => Speaking ? 1 : 0;
    public double NameOpacity => Speaking ? 1 : 0.7;
}

record PinView(string Target, string Name, BitmapSource? Icon)
{
    public double Opacity => Icon == null ? 0.4 : 1;
    public string Tip => Icon == null ? $"Introuvable : {Target}" : Target;
}

public partial class NotchWindow : Window
{
    static readonly Size IdleSize = new(160, 8), ToastSize = new(420, 72), EventSize = new(340, 64);

    readonly DispatcherTimer _close = new();
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };

    readonly MediaService _media;
    readonly PinnedFiles _pins;
    readonly ClipboardHistory _copies = new();
    readonly ClipboardWatcher _clipboard;
    int _pinsTurn;
    Point _dragStart;
    MediaState _song = MediaState.Empty;
    readonly DiscordClient _discord;
    Mode _mode = Mode.Rest;
    DiscordNotification? _toast, _waitingToast;

    readonly DispatcherTimer _frame = new() { Interval = TimeSpan.FromMilliseconds(100) }; // clocks and lyrics
    readonly DispatcherTimer _dance = new() { Interval = TimeSpan.FromMilliseconds(66) }; // a WPF animation costs three times more
    readonly Dictionary<string, Brush> _avatars = new();
    readonly HttpClient _http;
    readonly string _lyricsFlag; // this file exists when lyrics are on
    IReadOnlyList<LyricLine> _lyrics = Array.Empty<LyricLine>();
    string _lyricsHint = "";
    (string, string, bool) _lyricsSong; // title, artist, duration known
    int _lyricsTurn;
    bool _wasInCall;
    TimeSpan? _seeking; // where the bar is being dragged
    Size _size;
    readonly Radios _radios = new();
    readonly BluetoothDevices _bluetooth = new();
    Battery? _battery = Battery.Read();
    bool _asleep; // reduced to a thin line until the user wants it back
    bool _reading; // the sliders are showing a value, not changing it
    int? _brightness; // still to be sent to the screen
    bool _sendingBrightness;
    static readonly TimeSpan LyricsLead = TimeSpan.FromSeconds(0.35); // the time to slide in, and to start reading
    Color _songColor = NoCover, _tint = NoCover;
    static readonly Color NoCover = Color.FromRgb(0x3E, 0x40, 0x52), CallColor = Color.FromRgb(0x4E, 0x52, 0xB8);

    static readonly IEasingFunction Smooth = new QuinticEase(), Soft = new Spring(0.8), Bouncy = new Spring(0.5),
        Calm = new CubicEase { EasingMode = EasingMode.EaseInOut };

    /// <summary>Duration of an animation: none when the user turned animations off in Windows.</summary>
    static TimeSpan Ms(int milliseconds) => TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? milliseconds : 0);

    enum Mode { Rest, Open, Toast, Event }

    // Under the mouse, a paused song stays there to be resumed.
    bool Active => !_asleep && (_song.IsPlaying || _discord.State.InCall || _song.CanToggle && Shell.IsMouseOver);

    public NotchWindow(MediaService media, PinnedFiles pins, DiscordClient discord, HttpClient http, string lyricsFlag)
    {
        InitializeComponent();
        _http = http;
        _lyricsFlag = lyricsFlag;
        LyricsButton.IsChecked = File.Exists(lyricsFlag);
        _frame.Tick += (_, _) => ShowTime();
        _dance.Tick += (_, _) => Dance();
        Tint.Background = Glow(_tint);
        _discord = discord;
        _discord.Changed += () => Dispatcher.InvokeAsync(ShowCall);
        _discord.NotificationReceived += n => Dispatcher.InvokeAsync(() => ShowNotification(n));
        ShowCall();
        _media = media;
        _media.Changed += ShowSong;
        ShowSong(_song);
        _pins = pins;
        _pins.Items.CollectionChanged += (_, _) => ShowPins();
        Shell.MouseEnter += (_, _) => { _close.Stop(); if (_mode == Mode.Rest) ShowRest(); };
        Shell.MouseLeave += (_, _) => CloseAfter(TimeSpan.FromMilliseconds(300));
        _close.Tick += (_, _) => TryClose();
        _tick.Tick += (_, _) => { FollowScreen(); ShowControls(); ShowBattery(Battery.Read()); };
        ShowBattery(_battery);
        _bluetooth.Connected += d => Dispatcher.InvokeAsync(() => ShowEvent(d.Glyph, d.Name, "Connecté", d.Battery, Color.FromRgb(0x2F, 0x6B, 0xE0)));
        _bluetooth.Start();
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        Native.MakeNonActivating(hwnd);
        _clipboard = new ClipboardWatcher(hwnd, _copies);
        _clipboard.ScreenshotTaken += _ =>
        {
            CopiesScroll.ScrollToLeftEnd();
            Peek(NotchTab.Clipboard, TimeSpan.FromSeconds(4));
        };
        Copies.ItemsSource = _copies.Items;
        _copies.Items.CollectionChanged += (_, _) => ShowCopies();
        MoveTabPill();
        FollowScreen();
        _tick.Start();
    }

    /// <summary>2 = full-screen app, 3 = full-screen Direct3D game (QUERY_USER_NOTIFICATION_STATE).</summary>
    public static bool ShouldHide(int userState, Func<string> frontApp) =>
        userState == 3 || userState == 2 && frontApp() != "Discord"; // full-screen Discord still needs its call controls

    public void Expand(NotchTab tab)
    {
        (tab switch { NotchTab.Call => CallTab, NotchTab.Files => FilesTab, NotchTab.Clipboard => ClipboardTab,
            NotchTab.Controls => ControlsTab, _ => HomeTab }).IsChecked = true;
        ShowOpen();
    }

    /// <summary>Opens on a tab, then closes by itself unless the mouse is over the notch.</summary>
    public void Peek(NotchTab tab, TimeSpan duration)
    {
        Expand(tab);
        CloseAfter(duration);
    }

    void ShowSong(MediaState song)
    {
        var newCover = song.Cover != _song.Cover;
        if (song.Title != _song.Title)
        {
            SlideUp(SongTitle, 12, 0);
            SlideUp(SongArtist, 18, 0);
        }
        _song = song;
        SongTitle.Text = song.Title;
        SongTitle.ToolTip = song.Title;
        SongArtist.Text = song.Artist;
        SongArtist.Visibility = Show(song.Artist != "");
        RestTitle.Text = song.Title;
        RestArtist.Text = song.Artist == "" ? "" : $" - {song.Artist}";
        if (newCover)
        {
            CoverBefore.Background = Cover.Background;
            Cover.Background = RestCover.Background =
                song.Cover == null ? null : new ImageBrush(song.Cover) { Stretch = Stretch.UniformToFill };
            RestCover.Visibility = Show(song.Cover != null);
            var appear = new DoubleAnimation(0, 1, Ms(450));
            Cover.BeginAnimation(OpacityProperty, appear);
            RestCover.BeginAnimation(OpacityProperty, appear);
            _songColor = song.Cover == null ? NoCover : CoverColor.Of(song.Cover);
            ShowTint();
        }
        PreviousButton.IsEnabled = song.CanPrevious;
        PlayButton.IsEnabled = song.CanToggle;
        NextButton.IsEnabled = song.CanNext;
        var (glyph, label) = song.IsPlaying ? ("\uF8AE", "Pause") : ("\uF5B0", "Lecture");
        SetButton(PlayButton, glyph, label);
        RestPlay.Tag = glyph;
        AutomationProperties.SetName(RestPlay, label);
        RestPlay.IsEnabled = song.CanToggle;
        LoadLyrics();
        ShowTime();
        if (_mode == Mode.Rest) ShowRest(); else FitTab();
    }

    const float Light = 1.45f, Shade = 0.78f;

    /// <summary>Light in the bottom left corner, black at the top right where the notch meets the screen edge.</summary>
    static RadialGradientBrush Glow(Color color) => new()
    {
        Center = new(0.05, 1.05), GradientOrigin = new(0.05, 1.05), RadiusX = 1.1, RadiusY = 1.35,
        GradientStops =
        {
            new(Color.Multiply(color, Light), 0), new(Color.Multiply(color, Shade), 0.5), new(Colors.Black, 1),
        },
    };

    void ShowTime()
    {
        if (_discord.State.Since is { } since)
        {
            CallClock.Elapsed = DateTimeOffset.UtcNow - since;
            RestClock.Text = Clock(DateTimeOffset.UtcNow - since);
        }

        var position = _seeking ?? _song.PositionAt(DateTimeOffset.UtcNow);
        Progress.Visibility = Show(_song.Duration > TimeSpan.Zero);
        Elapsed.Text = Clock(position);
        Total.Text = Clock(_song.Duration);
        Played.Width = _song.Duration > TimeSpan.Zero ? Track.ActualWidth * (position / _song.Duration) : 0;
        Knob.RenderTransform = new TranslateTransform(Played.Width - Knob.Width / 2, 0);
        Knob.Visibility = _song.CanSeek && Track.IsMouseOver || _seeking != null ? Visibility.Visible : Visibility.Hidden;
        Track.Cursor = _song.CanSeek ? Cursors.Hand : null;

        var (now, next) = Lyrics.At(_lyrics, position + LyricsLead);
        if (_lyrics.Count == 0) (now, next) = (_lyricsHint, "");
        else if (now == "") now = "♪";
        if (now == LyricNow.Text && next == LyricNext.Text) return;
        LyricNow.Text = now;
        LyricNext.Text = next;
        FitLyric();
        SlideUp(LyricNow, 26, 0.5); // from where it was waiting as the next line
        SlideUp(LyricNext, 14, 0);
    }

    /// <summary>A long line gets smaller rather than cut.</summary>
    void FitLyric()
    {
        const double largest = 22, smallest = 15;
        LyricNow.FontSize = largest;
        LyricNow.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        var room = LyricsPanel.ActualWidth;
        if (room > 0 && LyricNow.DesiredSize.Width > room) LyricNow.FontSize = Math.Max(smallest, largest * room / LyricNow.DesiredSize.Width - 0.2);
    }

    static void SlideUp(UIElement line, double from, double opacity)
    {
        var duration = Ms(450);
        var move = new TranslateTransform();
        line.RenderTransform = move;
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, 0, duration) { EasingFunction = Smooth });
        line.BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, 1, duration));
    }

    // shortcut: the bars move by themselves, reading the real sound level would need an audio capture.
    void Dance()
    {
        for (var i = 0; i < Equalizer.Children.Count; i++)
            ((Border)Equalizer.Children[i]).Height = 4 + 5 * (1 + Math.Sin(DateTime.Now.TimeOfDay.TotalSeconds * (5 + i * 1.7) + i * 2));
    }

    void FitRest()
    {
        if (!Active) { Resize(IdleSize); return; }
        RestView.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        Resize(new(Math.Ceiling(RestView.DesiredSize.Width / 2) * 2, 30)); // even, to stay sharp once centered
    }

    void OnSeekStart(object sender, MouseButtonEventArgs e)
    {
        if (!_song.CanSeek || !Track.CaptureMouse()) return;
        OnSeekMove(sender, e);
    }

    void OnSeekMove(object sender, MouseEventArgs e)
    {
        if (Track.IsMouseCaptured) _seeking = _song.At(e.GetPosition(Track).X / Track.ActualWidth);
        ShowTime();
    }

    // Only moves the song on release: doing it all along the drag would stutter.
    async void OnSeekEnd(object sender, MouseButtonEventArgs e)
    {
        if (_seeking is not { } position) return;
        _song = _song with { Position = position, ReadAt = DateTimeOffset.UtcNow }; // stay there until the player follows
        Track.ReleaseMouseCapture();
        await _media.SeekAsync(position);
    }

    void OnSeekLost(object sender, MouseEventArgs e)
    {
        _seeking = null;
        ShowTime();
    }

    static string Clock(TimeSpan time) => time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");

    async void LoadLyrics()
    {
        LyricsPanel.Visibility = Show(LyricsButton.IsChecked == true);
        var song = LyricsButton.IsChecked == true && _song != MediaState.Empty ? (_song.Title, _song.Artist, _song.Duration > TimeSpan.Zero) : default;
        if (song == _lyricsSong) return;
        _lyricsSong = song;
        _lyrics = Array.Empty<LyricLine>();
        _lyricsHint = song == default ? "" : "Recherche des paroles…";
        var turn = ++_lyricsTurn;
        if (song == default) return;

        await Task.Delay(1000); // the duration of a new song often arrives just after its title
        if (turn != _lyricsTurn) return;
        var lines = await Lyrics.FindAsync(_http, _song.Title, _song.Artist, _song.Duration);
        if (turn != _lyricsTurn) return;
        _lyrics = lines;
        _lyricsHint = "Pas de paroles synchronisées pour ce titre";
        ShowTime();
    }

    void OnLyrics(object sender, RoutedEventArgs e)
    {
        try
        {
            if (LyricsButton.IsChecked == true)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_lyricsFlag)!);
                File.WriteAllText(_lyricsFlag, "");
            }
            else File.Delete(_lyricsFlag);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // only the choice is not remembered
        LoadLyrics();
        ShowTime();
        FitTab();
    }

    static void SetButton(Button button, string glyph, string label)
    {
        if (button.Content is string before && before != glyph)
        {
            var pop = new ScaleTransform();
            button.RenderTransform = pop;
            button.RenderTransformOrigin = new(0.5, 0.5);
            var grow = new DoubleAnimation(0.6, 1, Ms(500)) { EasingFunction = Bouncy };
            pop.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            pop.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        }
        button.Content = glyph;
        button.ToolTip = label;
        AutomationProperties.SetName(button, label);
    }

    void OnShellClick(object sender, MouseButtonEventArgs e)
    {
        if (_mode is not (Mode.Rest or Mode.Event)) return;
        _asleep = false;
        ShowOpen();
    }

    /// <summary>Up puts the notch to sleep, down wakes it up.</summary>
    void OnShellWheel(object sender, MouseWheelEventArgs e)
    {
        if (_asleep == e.Delta > 0) return;
        _asleep = !_asleep;
        ShowRest();
    }

    void ShowBattery(Battery? battery)
    {
        BatteryNow.Visibility = Show(battery != null);
        if (battery != null)
        {
            BatteryGlyph.Text = battery.Glyph;
            BatteryText.Text = $"{battery.Percent} %";
            if (_battery != null && battery.Plugged != _battery.Plugged)
                ShowEvent(battery.Plugged ? "\uE945" : battery.Glyph, battery.Plugged ? "En charge" : "Sur batterie",
                    battery.Plugged ? "Chargeur branché" : "Chargeur débranché", battery.Percent,
                    battery.Plugged ? Color.FromRgb(0x2F, 0x9F, 0x62) : Color.FromRgb(0x8A, 0x6A, 0x2B));
        }
        _battery = battery;
    }

    /// <summary>Shows for 4 s that something was plugged in or connected, unless the notch is already busy.</summary>
    void ShowEvent(string glyph, string title, string detail, int? percent, Color color)
    {
        if (_mode is Mode.Open or Mode.Toast) return;
        EventGlyph.Text = glyph;
        EventTitle.Text = title;
        EventDetail.Text = detail;
        EventTint.Background = Glow(color);
        EventBattery.Visibility = Show(percent != null);
        SetMode(Mode.Event);
        Resize(EventSize);

        // The logo pops, then the battery fills up to its level.
        var pop = new DoubleAnimation(0.3, 1, Ms(550)) { EasingFunction = Bouncy };
        EventPop.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        EventPop.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        if (percent is { } level)
        {
            EventPercent.Text = $"{level} %";
            EventLevel.Background = level <= 20 ? (Brush)FindResource("Danger") : new SolidColorBrush(Color.FromRgb(0x57, 0xF2, 0x87));
            EventLevel.BeginAnimation(WidthProperty, new DoubleAnimation(0, 33 * level / 100.0, Ms(1100))
                { BeginTime = TimeSpan.FromMilliseconds(250), EasingFunction = Calm });
        }
        CloseAfter(TimeSpan.FromSeconds(4));
    }

    void ShowOpen()
    {
        SetMode(Mode.Open);
        ShowControls();
        FitTab();
    }

    void ShowRest()
    {
        // While closed, so that the tab in use never changes: open next on the call, and leave its tab once it is over.
        var inCall = _discord.State.InCall;
        if (inCall && !_wasInCall) CallTab.IsChecked = true;
        else if (!inCall && CallTab.IsChecked == true) HomeTab.IsChecked = true;
        _wasInCall = inCall;
        SetMode(Mode.Rest);
        FitRest();
    }

    /// <summary>Gives the open notch the height its current tab needs.</summary>
    void FitTab()
    {
        if (_mode != Mode.Open) return;
        Resize(new(560, ControlsTab.IsChecked == true
            ? 64 + 44 * new UIElement[] { VolumeRow, ScreenRow, Devices }.Count(r => r.Visibility == Visibility.Visible) + (RadioButtons.Visibility == Visibility.Visible ? 56 : 0)
            : HomeTab.IsChecked != true ? 214
            : 146 + (Progress.Visibility == Visibility.Visible ? 30 : 0) + (LyricsPanel.Visibility == Visibility.Visible ? 72 : 0)));
    }

    void ShowTint()
    {
        var color = CallTab.IsChecked == true ? CallColor : _songColor;
        if (color != _tint)
        {
            _tint = color;
            var stops = ((RadialGradientBrush)Tint.Background).GradientStops;
            var duration = _mode == Mode.Open ? Ms(700) : TimeSpan.Zero;
            stops[0].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(Color.Multiply(color, Light), duration));
            stops[1].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(Color.Multiply(color, Shade), duration));
        }
        Fade(Tint, _mode == Mode.Open);
        Fade(CallTint, _mode == Mode.Open && CallTab.IsChecked == true);
    }

    void SetMode(Mode mode)
    {
        _mode = mode;
        Shell.Cursor = mode == Mode.Rest ? Cursors.Hand : null;
        ShowTint();
        RestCall.Visibility = Show(_discord.State.InCall);
        RestSong.Visibility = Show(!_discord.State.InCall);
        if (mode == Mode.Open || mode == Mode.Rest && _discord.State.InCall) _frame.Start(); else _frame.Stop();
        _dance.IsEnabled = mode == Mode.Rest && _song.IsPlaying && !_discord.State.InCall;
        Fade(RestView, mode == Mode.Rest && Active);
        Fade(OpenView, mode == Mode.Open);
        Fade(ToastView, mode == Mode.Toast);
        Fade(EventView, mode == Mode.Event);
    }

    /// <summary>IsHitTestVisible tells which way the element is going: one that fades out must not take clicks.</summary>
    void Fade(UIElement element, bool show)
    {
        if (element.IsHitTestVisible == show) return;
        element.IsHitTestVisible = show;
        if (show) element.Visibility = Visibility.Visible;
        var closing = _mode == Mode.Rest; // slowly, and the panel leaves before the pill comes back
        var fade = new DoubleAnimation(show ? 1 : 0, Ms(closing ? 300 : show ? 240 : 120));
        if (show && closing) fade.BeginTime = Ms(300);
        fade.Completed += (_, _) => { if (!element.IsHitTestVisible) element.Visibility = Visibility.Hidden; }; // not collapsed: its layout stays ready to open
        element.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>The corners grow with the notch.</summary>
    void OnShellSize(object sender, SizeChangedEventArgs e)
    {
        var radius = Math.Clamp(16 + (e.NewSize.Height - 30) * 0.1, 16, 28);
        Shell.CornerRadius = Tint.CornerRadius = CallTint.CornerRadius = ToastTint.CornerRadius = EventTint.CornerRadius = new(0, 0, radius, radius);
    }

    void ShowCall()
    {
        var call = _discord.State;
        var ready = call.Status == DiscordStatus.Ready;
        var muted = call.Muted || call.Deafened;
        CallHint.Text = call.Status switch
        {
            DiscordStatus.Offline => "Discord n'est pas lancé",
            DiscordStatus.NeedsAuth => "Autorise WinNotch à piloter tes appels",
            _ => "Aucun appel en cours",
        };
        CallHint.Visibility = Show(!call.InCall);
        CallClock.Visibility = Members.Visibility = HangUpButton.Visibility = Show(call.InCall);
        ConnectButton.Visibility = Show(call.Status == DiscordStatus.NeedsAuth);
        CallButtons.Visibility = Show(ready);

        const int fits = 5;
        var shown = call.Members.Count > fits ? fits - 1 : fits;
        var views = call.Members.Take(shown).Select(m => new MemberView(m.Name, Avatar(m.Avatar), m.Speaking)).ToList();
        if (call.Members.Count > shown)
            views.Add(new("autres", null, call.Members.Skip(shown).Any(m => m.Speaking), $"+{call.Members.Count - shown}"));
        Members.ItemsSource = views;

        MicGlyph.Text = muted ? "\uF781" : "\uE720";
        MicLabel.Text = muted ? "Activer le micro" : "Couper le micro";
        SoundLabel.Text = call.Deafened ? "Activer le son" : "Couper le son";
        Highlight(MicButton, muted, MicLabel.Text);
        Highlight(SoundButton, call.Deafened, SoundLabel.Text);
        RestLive.Visibility = Show(!muted);
        RestMuted.Visibility = Show(muted);

        ShowTime();
        if (_mode == Mode.Rest) ShowRest();
    }

    /// <summary>White while something is cut, so that it cannot be missed.</summary>
    void Highlight(Button button, bool on, string label)
    {
        button.Background = on ? Brushes.White : (Brush)FindResource("Tile");
        button.Foreground = on ? Brushes.Black : Brushes.White;
        AutomationProperties.SetName(button, label);
    }

    /// <summary>Colors the notification after the sender's picture, or Discord's blue until it is loaded.</summary>
    void TintToast()
    {
        var picture = (ToastIcon.Fill as ImageBrush)?.ImageSource as BitmapImage;
        var color = picture is { IsDownloading: false } ? CoverColor.Of(picture) : Color.FromRgb(0x3C, 0x45, 0xA5);
        ToastTint.Background = Glow(color);
        ToastRing.Stroke = new SolidColorBrush(Color.Multiply(color, 1.8f));
    }

    // Kept by address: someone speaking redraws the list, which must not reload the pictures.
    // shortcut: never emptied, a few kB per person seen, clear it if the notch ever runs for months.
    Brush Avatar(string url)
    {
        if (_avatars.TryGetValue(url, out var known)) return known;
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.UriSource = new Uri(url);
        picture.DecodePixelWidth = 96;
        picture.EndInit();
        var brush = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
        picture.DownloadCompleted += (_, _) => { if (ToastIcon.Fill == brush) TintToast(); };
        picture.DownloadFailed += (_, _) => _avatars.Remove(url); // try again next time
        return _avatars[url] = brush;
    }

    /// <summary>Shows a Discord notification for 5 s, or once the notch closes if it is in use.</summary>
    public void ShowNotification(DiscordNotification notification)
    {
        if (_mode == Mode.Open) { _waitingToast = notification; return; }
        _waitingToast = null;
        _toast = notification;
        ToastTitle.Text = notification.Title;
        ToastBody.Text = notification.Body.ReplaceLineEndings(" ");
        ToastIcon.Fill = notification.IconUrl == null ? null : Avatar(notification.IconUrl);
        TintToast();
        SetMode(Mode.Toast);
        Resize(ToastSize);
        CloseAfter(TimeSpan.FromSeconds(5));
    }

    async void OnToastClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // or the notch would take it as a click to open
        if (_toast is not { } toast) return;
        ShowRest();
        var link = await _discord.OpenChannelAsync(toast.ChannelId);
        try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception) { }
    }

    async void OnMic(object sender, RoutedEventArgs e) => await _discord.ToggleMuteAsync();
    async void OnSound(object sender, RoutedEventArgs e) => await _discord.ToggleDeafenAsync();
    async void OnHangUp(object sender, RoutedEventArgs e) => await _discord.HangUpAsync();
    async void OnConnectDiscord(object sender, RoutedEventArgs e) => await _discord.ConnectAccountAsync();

    void CloseAfter(TimeSpan delay)
    {
        _close.Stop();
        _close.Interval = delay;
        _close.Start();
    }

    void TryClose()
    {
        if (Mouse.Captured != null) return; // a menu is open: try again on the next tick
        _close.Stop();
        if (Shell.IsMouseOver) return;
        ShowRest();
        if (_waitingToast is { } waiting) ShowNotification(waiting);
    }

    void Resize(Size size)
    {
        if (size == _size) return;
        _size = size;
        var ease = _mode == Mode.Rest ? Calm : Soft;
        var duration = Ms(_mode == Mode.Rest ? 600 : 650);
        Shell.BeginAnimation(WidthProperty, new DoubleAnimation(size.Width, duration) { EasingFunction = ease });
        Shell.BeginAnimation(HeightProperty, new DoubleAnimation(size.Height, duration) { EasingFunction = ease });
    }

    void FollowScreen()
    {
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
        Top = 0;
        Visibility = ShouldHide(Native.QueryUserState(), Native.FrontApp) ? Visibility.Hidden : Visibility.Visible;
    }

    void OnTabChecked(object sender, RoutedEventArgs e)
    {
        if (ClipboardPanel == null) return; // raised while the XAML is still loading
        MoveTabPill();
        HomePanel.Visibility = LyricsButton.Visibility = Show(HomeTab.IsChecked == true);
        CallPanel.Visibility = Show(CallTab.IsChecked == true);
        ShowTint();
        FilesPanel.Visibility = Show(FilesTab.IsChecked == true);
        if (FilesTab.IsChecked == true) ShowPins(); // files may have moved since last time
        ClipboardPanel.Visibility = Show(ClipboardTab.IsChecked == true);
        ShowCopies();
        ControlsPanel.Visibility = Show(ControlsTab.IsChecked == true);
        ShowControls();
        FitTab();
        foreach (var panel in new UIElement[] { HomePanel, CallPanel, FilesPanel, ClipboardPanel, ControlsPanel })
            if (panel.IsVisible) panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(200)));
    }

    /// <summary>Follows what changes elsewhere: keyboard keys, Windows' own quick settings.</summary>
    async void ShowControls()
    {
        if (_mode != Mode.Open || ControlsTab.IsChecked != true || Mouse.Captured != null) return;
        var volume = Volume.Read();
        VolumeRow.Visibility = Show(volume != null);
        if (volume is { } v)
        {
            SetLevel(VolumeSlider, v.Percent);
            SetButton(MuteButton, v.Muted ? "\uE74F" : "\uE767", v.Muted ? "Activer le son du PC" : "Couper le son du PC");
        }

        await _radios.ReadAsync();
        ShowRadio(WifiButton, _radios.Wifi, "Wi-Fi");
        ShowRadio(BluetoothButton, _radios.Bluetooth, "Bluetooth");
        ShowRadio(AirplaneButton, _radios.Airplane, "Mode avion");
        RadioButtons.Visibility = Show(_radios.Airplane != null || _radios.Wifi != null || _radios.Bluetooth != null);

        var devices = await _bluetooth.ListAsync();
        Devices.Visibility = Show(devices.Count > 0);
        Devices.ItemsSource = devices;

        var brightness = await Task.Run(Brightness.Read);
        ScreenRow.Visibility = Show(brightness != null);
        if (brightness is { } b && Mouse.Captured == null && !_sendingBrightness) SetLevel(ScreenSlider, b);
        FitTab();
    }

    void ShowRadio(Button button, bool? on, string label)
    {
        button.Visibility = Show(on != null);
        Highlight(button, on == true, on == true ? $"{label} : activé" : $"{label} : désactivé");
    }

    void SetLevel(Slider slider, int percent)
    {
        _reading = true;
        slider.Value = percent;
        _reading = false;
    }

    void OnLevelDown(object sender, MouseButtonEventArgs e)
    {
        ((Slider)sender).CaptureMouse();
        OnLevelMove(sender, e);
        e.Handled = true;
    }

    void OnLevelMove(object sender, MouseEventArgs e)
    {
        var slider = (Slider)sender;
        const int knob = 16;
        if (slider.IsMouseCaptured) slider.Value = Math.Clamp((e.GetPosition(slider).X - knob / 2) / (slider.ActualWidth - knob), 0, 1) * 100;
    }

    void OnLevelUp(object sender, MouseButtonEventArgs e) => ((Slider)sender).ReleaseMouseCapture();

    void OnVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_reading) Volume.Set((int)Math.Round(e.NewValue));
    }

    void OnMute(object sender, RoutedEventArgs e)
    {
        Volume.Mute(Volume.Read() is { Muted: false });
        ShowControls();
    }

    // Screens are slow to answer: only send the latest value, once the previous one is through.
    async void OnScreen(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_reading) return;
        _brightness = (int)Math.Round(e.NewValue);
        if (_sendingBrightness) return;
        _sendingBrightness = true;
        while (_brightness is { } percent)
        {
            _brightness = null;
            await Task.Run(() => Brightness.Set(percent));
        }
        _sendingBrightness = false;
    }

    async void OnWifi(object sender, RoutedEventArgs e) { await _radios.ToggleAsync(RadioKind.WiFi); ShowControls(); }
    async void OnBluetooth(object sender, RoutedEventArgs e) { await _radios.ToggleAsync(RadioKind.Bluetooth); ShowControls(); }
    async void OnAirplane(object sender, RoutedEventArgs e) { await _radios.ToggleAirplaneAsync(); ShowControls(); }

    void MoveTabPill()
    {
        var index = Tabs.Children.Cast<RadioButton>().TakeWhile(tab => tab.IsChecked != true).Count();
        const int step = 46; // a tab and its margin
        TabPill.RenderTransform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(index * step, _mode == Mode.Open ? Ms(500) : TimeSpan.Zero) { EasingFunction = Soft });
    }

    void ShowCopies()
    {
        NoCopies.Visibility = Show(_copies.Items.Count == 0);
        ClearButton.Visibility = Show(ClipboardTab.IsChecked == true && _copies.Items.Count > 0);
    }

    void OnCopy(object sender, RoutedEventArgs e) =>
        _clipboard.Copy((ClipboardEntry)((FrameworkElement)sender).DataContext);

    void OnClear(object sender, RoutedEventArgs e) => _copies.Clear();

    void OnCopiesWheel(object sender, MouseWheelEventArgs e)
    {
        CopiesScroll.ScrollToHorizontalOffset(CopiesScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    async void ShowPins()
    {
        var turn = ++_pinsTurn;
        var paths = _pins.Items.ToArray();
        NoPins.Visibility = Show(paths.Length == 0);
        PinsWarning.Text = _pins.Warning;
        // Off the UI thread: an unreachable network path can block for seconds.
        var views = await Task.Run(() => paths.Select(p =>
        {
            var (name, icon) = Native.ShellInfo(p);
            return new PinView(p, name, icon);
        }).ToList());
        if (turn == _pinsTurn) Pins.ItemsSource = views;
    }

    // Null when the list was reloaded meanwhile, with a menu still open on an old tile.
    static PinView? PinOf(object sender) => ((FrameworkElement)sender).DataContext as PinView;

    // Windows only tells the active app about clicks elsewhere: without the focus the menu would stay open.
    void OnMenuOpening(object sender, ContextMenuEventArgs e) =>
        Native.SetForegroundWindow(new WindowInteropHelper(this).Handle);

    void OnPinClick(object sender, RoutedEventArgs e)
    {
        if (PinOf(sender) is not { } pin) return;
        try { Process.Start(new ProcessStartInfo(pin.Target) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception) { ShowPins(); } // missing file, or the user cancelled
    }

    void OnUnpin(object sender, RoutedEventArgs e)
    {
        if (PinOf(sender) is not { } pin) return;
        _pins.Remove(pin.Target);
        ShowPins(); // shows the warning if it could not be saved
    }

    void OnPinDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(this);

    void OnPinMove(object sender, MouseEventArgs e)
    {
        var moved = e.GetPosition(this) - _dragStart;
        if (PinOf(sender) is not { } pin || sender is not Button { IsMouseCaptured: true } || // pressed on this very tile
            Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        // Copy only: dropping a pin somewhere must never move the original.
        DragDrop.DoDragDrop((DependencyObject)sender,
            new DataObject(DataFormats.FileDrop, new[] { pin.Target }), DragDropEffects.Copy);
    }

    void OnDrag(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = !e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.None
            : e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link
            : e.AllowedEffects & DragDropEffects.Copy;
        if (e.Effects == DragDropEffects.None) return;
        _close.Stop();
        if (_mode != Mode.Open) Expand(NotchTab.Files);
    }

    void OnDragLeave(object sender, DragEventArgs e) => CloseAfter(TimeSpan.FromMilliseconds(300));

    void OnDrop(object sender, DragEventArgs e)
    {
        OnDrag(sender, e); // answer with the same effect: the source must never believe its files were moved
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        foreach (var path in paths) _pins.Add(path);
        ShowPins();
        Peek(NotchTab.Files, TimeSpan.FromSeconds(1.5));
    }

    async void OnPrevious(object sender, RoutedEventArgs e) => await _media.PreviousAsync();
    async void OnPlay(object sender, RoutedEventArgs e) => await _media.ToggleAsync();
    async void OnNext(object sender, RoutedEventArgs e) => await _media.NextAsync();

    void OnQuit(object sender, RoutedEventArgs e) => Close();
}
