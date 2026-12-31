using System.ComponentModel;
using System.Diagnostics;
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

public enum NotchTab { Home, Files, Clipboard }

record PinView(string Path, string Name, BitmapSource? Icon)
{
    public double Opacity => Icon == null ? 0.4 : 1;
    public string Tip => Icon == null ? $"Introuvable : {Path}" : Path;
}

public partial class NotchWindow : Window
{
    static readonly Size IdleSize = new(160, 8), ActiveSize = new(240, 30), OpenSize = new(640, 240), ToastSize = new(420, 72);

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

    enum Mode { Rest, Open, Toast }

    bool Active => _song.IsPlaying || _discord.State.InCall;

    public NotchWindow(MediaService media, PinnedFiles pins, DiscordClient discord)
    {
        InitializeComponent();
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
    public static bool ShouldHide(int userState) => userState is 2 or 3;

    public void Expand(NotchTab tab)
    {
        (tab switch { NotchTab.Files => FilesTab, NotchTab.Clipboard => ClipboardTab, _ => HomeTab }).IsChecked = true;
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
        _song = song;
        SongTitle.Text = RestTitle.Text = song.Title;
        SongTitle.ToolTip = song.Title;
        SongArtist.Text = song.Artist;
        Cover.Background = RestCover.Background =
            song.Cover == null ? null : new ImageBrush(song.Cover) { Stretch = Stretch.UniformToFill };
        RestCover.Visibility = Show(song.Cover != null);
        PreviousButton.IsEnabled = song.CanPrevious;
        PlayButton.IsEnabled = song.CanToggle;
        NextButton.IsEnabled = song.CanNext;
        SetButton(PlayButton, song.IsPlaying ? "\uE769" : "\uE768", song.IsPlaying ? "Pause" : "Lecture");
        if (_mode == Mode.Rest) ShowRest();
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
        Resize(OpenSize);
    }

    void ShowRest()
    {
        SetMode(Mode.Rest);
        Resize(Active ? ActiveSize : IdleSize);
    }

    void SetMode(Mode mode)
    {
        _mode = mode;
        RestView.Visibility = Show(mode == Mode.Rest && Active);
        OpenView.Visibility = Show(mode == Mode.Open);
        ToastView.Visibility = Show(mode == Mode.Toast);
    }

    void ShowCall()
    {
        var call = _discord.State;
        var ready = call.Status == DiscordStatus.Ready;
        var muted = call.Muted || call.Deafened;
        CallTitle.Text = call.InCall ? "En appel" : "Discord";
        CallHint.Text = call.Status switch
        {
            DiscordStatus.Offline => "Discord n'est pas lancé",
            DiscordStatus.NeedsAuth => "Autorise WinNotch dans Discord",
            _ => call.Deafened ? "Micro et son coupés" : call.Muted ? "Micro coupé" : "Micro ouvert",
        };
        ConnectButton.Visibility = Show(call.Status == DiscordStatus.NeedsAuth);
        CallButtons.Visibility = Show(ready);
        HangUpButton.Visibility = Show(call.InCall);
        SetButton(MicButton, muted ? "\uF781" : "\uE720", muted ? "Rétablir le micro" : "Couper le micro");
        SetButton(SoundButton, call.Deafened ? "\uE74F" : "\uE767", call.Deafened ? "Rétablir le son" : "Couper le son");
        var danger = (Brush)FindResource("Danger");
        MicButton.Foreground = muted ? danger : Foreground;
        SoundButton.Foreground = call.Deafened ? danger : Foreground;
        RestMic.Visibility = Show(call.InCall);
        RestMic.Text = muted ? "\uF781" : "\uE720";
        RestMic.Foreground = muted ? danger : Foreground;
        if (_mode == Mode.Rest) ShowRest();
    }

    /// <summary>Shows a Discord notification for 5 s, or once the notch closes if it is in use.</summary>
    public void ShowNotification(DiscordNotification notification)
    {
        if (_mode == Mode.Open) { _waitingToast = notification; return; }
        _waitingToast = null;
        _toast = notification;
        ToastTitle.Text = notification.Title;
        ToastBody.Text = notification.Body.ReplaceLineEndings(" ");
        ToastIcon.Background = notification.IconUrl == null ? null
            : new ImageBrush(new BitmapImage(new Uri(notification.IconUrl))) { Stretch = Stretch.UniformToFill };
        SetMode(Mode.Toast);
        Resize(ToastSize);
        CloseAfter(TimeSpan.FromSeconds(5));
    }

    async void OnToastClick(object sender, MouseButtonEventArgs e)
    {
        if (_toast is not { } toast) return;
        ShowRest();
        await _discord.OpenChannelAsync(toast.ChannelId);
        try { Process.Start(new ProcessStartInfo("discord://-/") { UseShellExecute = true })?.Dispose(); } // brings Discord to the front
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
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(220);
        Shell.BeginAnimation(WidthProperty, new DoubleAnimation(size.Width, duration) { EasingFunction = ease });
        Shell.BeginAnimation(HeightProperty, new DoubleAnimation(size.Height, duration) { EasingFunction = ease });
    }

    void FollowScreen()
    {
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
        Top = 0;
        Visibility = ShouldHide(Native.QueryUserState()) ? Visibility.Hidden : Visibility.Visible;
    }

    void OnTabChecked(object sender, RoutedEventArgs e)
    {
        if (ClipboardPanel == null) return; // raised while the XAML is still loading
        HomePanel.Visibility = Show(HomeTab.IsChecked == true);
        FilesPanel.Visibility = Show(FilesTab.IsChecked == true);
        if (FilesTab.IsChecked == true) ShowPins(); // files may have moved since last time
        ClipboardPanel.Visibility = Show(ClipboardTab.IsChecked == true);
        ShowCopies();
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
        // Off the UI thread: an unreachable network path can block for seconds.
        var views = await Task.Run(() => paths.Select(p =>
        {
            var (name, icon) = Native.ShellInfo(p);
            return new PinView(p, name, icon);
        }).ToList());
        if (turn == _pinsTurn) Pins.ItemsSource = views;
    }

    static PinView PinOf(object sender) => (PinView)((FrameworkElement)sender).DataContext;

    void OnPinClick(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(PinOf(sender).Path) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception) { ShowPins(); } // missing file, or the user cancelled
    }

    void OnUnpin(object sender, RoutedEventArgs e) => _pins.Remove(PinOf(sender).Path);

    void OnPinDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(this);

    void OnPinMove(object sender, MouseEventArgs e)
    {
        var moved = e.GetPosition(this) - _dragStart;
        if (e.LeftButton != MouseButtonState.Pressed ||
            Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        // Copy only: dropping a pin somewhere must never move the original.
        DragDrop.DoDragDrop((DependencyObject)sender,
            new DataObject(DataFormats.FileDrop, new[] { PinOf(sender).Path }), DragDropEffects.Copy);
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
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        foreach (var path in paths) _pins.Add(path);
        Peek(NotchTab.Files, TimeSpan.FromSeconds(1.5));
    }

    async void OnPrevious(object sender, RoutedEventArgs e) => await _media.PreviousAsync();
    async void OnPlay(object sender, RoutedEventArgs e) => await _media.ToggleAsync();
    async void OnNext(object sender, RoutedEventArgs e) => await _media.NextAsync();

    void OnQuit(object sender, RoutedEventArgs e) => Close();
}
