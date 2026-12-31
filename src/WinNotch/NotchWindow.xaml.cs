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

namespace WinNotch;

public enum NotchTab { Home, Call, Files, Clipboard }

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
    static readonly Size IdleSize = new(160, 8), ToastSize = new(420, 72);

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

    readonly DispatcherTimer _frame = new() { Interval = TimeSpan.FromMilliseconds(200) }; // clocks, lyrics and equalizer
    readonly Dictionary<string, Brush> _avatars = new();
    readonly HttpClient _http;
    readonly string _lyricsFlag; // this file exists when lyrics are on
    IReadOnlyList<LyricLine> _lyrics = Array.Empty<LyricLine>();
    string _lyricsHint = "";
    (string, string, bool) _lyricsSong; // title, artist, duration known
    int _lyricsTurn;
    bool _wasInCall;
    Size _size;
    Brush? _songGlow;
    static readonly Brush CallGlow = Glow(Color.FromRgb(0x4E, 0x52, 0xB8));

    enum Mode { Rest, Open, Toast }

    bool Active => _song.IsPlaying || _discord.State.InCall;

    public NotchWindow(MediaService media, PinnedFiles pins, DiscordClient discord, HttpClient http, string lyricsFlag)
    {
        InitializeComponent();
        _http = http;
        _lyricsFlag = lyricsFlag;
        LyricsButton.IsChecked = File.Exists(lyricsFlag);
        _frame.Tick += (_, _) => ShowTime();
        _discord = discord;
        _discord.Changed += () => Dispatcher.InvokeAsync(ShowCall);
        _discord.NotificationReceived += n => Dispatcher.InvokeAsync(() => ShowNotification(n));
        ShowCall();
        _media = media;
        _media.Changed += ShowSong;
        ShowSong(_song);
        _pins = pins;
        _pins.Items.CollectionChanged += (_, _) => ShowPins();
        Shell.MouseEnter += (_, _) => { _close.Stop(); if (_mode != Mode.Toast) ShowOpen(); };
        Shell.MouseLeave += (_, _) => CloseAfter(TimeSpan.FromMilliseconds(300));
        _close.Tick += (_, _) => TryClose();
        _tick.Tick += (_, _) => FollowScreen();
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
        FollowScreen();
        _tick.Start();
    }

    /// <summary>2 = full-screen app, 3 = full-screen Direct3D game (QUERY_USER_NOTIFICATION_STATE).</summary>
    public static bool ShouldHide(int userState, Func<string> frontApp) =>
        userState == 3 || userState == 2 && frontApp() != "Discord"; // full-screen Discord still needs its call controls

    public void Expand(NotchTab tab)
    {
        (tab switch { NotchTab.Call => CallTab, NotchTab.Files => FilesTab, NotchTab.Clipboard => ClipboardTab, _ => HomeTab }).IsChecked = true;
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
        var newCover = song.Cover != _song.Cover || _songGlow == null;
        _song = song;
        SongTitle.Text = song.Title;
        SongTitle.ToolTip = song.Title;
        SongArtist.Text = song.Artist;
        SongArtist.Visibility = Show(song.Artist != "");
        if (newCover)
        {
            Cover.Background = RestCover.Background =
                song.Cover == null ? null : new ImageBrush(song.Cover) { Stretch = Stretch.UniformToFill };
            RestCover.Visibility = Show(song.Cover != null);
            _songGlow = Glow(song.Cover == null ? Color.FromRgb(0x3E, 0x40, 0x52) : CoverColor.Of(song.Cover));
            ShowTint();
        }
        PreviousButton.IsEnabled = song.CanPrevious;
        PlayButton.IsEnabled = song.CanToggle;
        NextButton.IsEnabled = song.CanNext;
        SetButton(PlayButton, song.IsPlaying ? "\uF8AE" : "\uF5B0", song.IsPlaying ? "Pause" : "Lecture");
        LoadLyrics();
        ShowTime();
        if (_mode == Mode.Rest) ShowRest(); else FitTab();
    }

    /// <summary>Light in the bottom left corner, black at the top right where the notch meets the screen edge.</summary>
    static Brush Glow(Color color) => new RadialGradientBrush
    {
        Center = new(0.05, 1.05), GradientOrigin = new(0.05, 1.05), RadiusX = 1.1, RadiusY = 1.35,
        GradientStops =
        {
            new(Color.Multiply(color, 1.45f), 0), new(Color.Multiply(color, 0.78f), 0.5), new(Colors.Black, 1),
        },
    };

    void ShowTime()
    {
        if (_discord.State.Since is { } since)
        {
            CallClock.Elapsed = DateTimeOffset.UtcNow - since;
            RestClock.Text = Clock(DateTimeOffset.UtcNow - since);
        }

        var position = _song.PositionAt(DateTimeOffset.UtcNow);
        Progress.Visibility = Show(_song.Duration > TimeSpan.Zero);
        Elapsed.Text = Clock(position);
        Total.Text = Clock(_song.Duration);
        Played.Width = _song.Duration > TimeSpan.Zero ? Track.ActualWidth * (position / _song.Duration) : 0;

        var (now, next) = Lyrics.At(_lyrics, position);
        LyricNow.Text = _lyrics.Count == 0 ? _lyricsHint : now == "" ? "♪" : now;
        LyricNext.Text = next;
        RestTitle.Text = now == "" ? _song.Title : now;

        // shortcut: the bars move by themselves, reading the real sound level would need an audio capture.
        for (var i = 0; i < Equalizer.Children.Count; i++)
            ((Border)Equalizer.Children[i]).Height = 4 + 5 * (1 + Math.Sin(DateTime.Now.TimeOfDay.TotalSeconds * (5 + i * 1.7) + i * 2));
        if (_mode == Mode.Rest) FitRest();
    }

    void FitRest()
    {
        if (!Active) { Resize(IdleSize); return; }
        RestView.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        Resize(new(Math.Ceiling(RestView.DesiredSize.Width), 30));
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
        button.Content = glyph;
        button.ToolTip = label;
        AutomationProperties.SetName(button, label);
    }

    void ShowOpen()
    {
        SetMode(Mode.Open);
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
        Resize(new(560, HomeTab.IsChecked != true ? 214
            : 146 + (Progress.Visibility == Visibility.Visible ? 30 : 0) + (LyricsPanel.Visibility == Visibility.Visible ? 62 : 0)));
    }

    void ShowTint()
    {
        Tint.Background = CallTab.IsChecked == true ? CallGlow : _songGlow;
        Tint.Visibility = Show(_mode == Mode.Open);
        CallTint.Visibility = Show(_mode == Mode.Open && CallTab.IsChecked == true);
    }

    void SetMode(Mode mode)
    {
        _mode = mode;
        Shell.CornerRadius = mode == Mode.Open ? new(0, 0, 28, 28) : mode == Mode.Toast ? new(0, 0, 24, 24) : new(0, 0, 16, 16);
        ShowTint();
        RestCall.Visibility = Show(_discord.State.InCall);
        RestSong.Visibility = Show(!_discord.State.InCall);
        if (mode == Mode.Open || mode == Mode.Rest && Active) _frame.Start(); else _frame.Stop();
        RestView.Visibility = Show(mode == Mode.Rest && Active);
        OpenView.Visibility = Show(mode == Mode.Open);
        ToastView.Visibility = Show(mode == Mode.Toast);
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
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(220);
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
        HomePanel.Visibility = LyricsButton.Visibility = Show(HomeTab.IsChecked == true);
        CallPanel.Visibility = Show(CallTab.IsChecked == true);
        ShowTint();
        FilesPanel.Visibility = Show(FilesTab.IsChecked == true);
        if (FilesTab.IsChecked == true) ShowPins(); // files may have moved since last time
        ClipboardPanel.Visibility = Show(ClipboardTab.IsChecked == true);
        ShowCopies();
        FitTab();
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
