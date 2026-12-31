using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace WinNotch;

public enum NotchTab { Home, Files, Clipboard }

public partial class NotchWindow : Window
{
    static readonly Size IdleSize = new(160, 8), ActiveSize = new(240, 30), OpenSize = new(640, 240);

    readonly DispatcherTimer _close = new();
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };

    readonly MediaService _media;
    MediaState _song = MediaState.Empty;
    bool _resting = true;

    bool Active => _song.IsPlaying;

    public NotchWindow(MediaService media)
    {
        InitializeComponent();
        _media = media;
        _media.Changed += ShowSong;
        ShowSong(_song);
        Shell.MouseEnter += (_, _) => { _close.Stop(); ShowOpen(); };
        Shell.MouseLeave += (_, _) => CloseAfter(TimeSpan.FromMilliseconds(300));
        _close.Tick += (_, _) => TryClose();
        _tick.Tick += (_, _) => FollowScreen();
        SourceInitialized += (_, _) => Native.MakeNonActivating(new WindowInteropHelper(this).Handle);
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
        if (_resting) ShowRest();
    }

    static void SetButton(Button button, string glyph, string label)
    {
        button.Content = glyph;
        button.ToolTip = label;
        AutomationProperties.SetName(button, label);
    }

    void ShowOpen()
    {
        _resting = false;
        RestView.Visibility = Visibility.Collapsed;
        OpenView.Visibility = Visibility.Visible;
        Resize(OpenSize);
    }

    void ShowRest()
    {
        _resting = true;
        OpenView.Visibility = Visibility.Collapsed;
        RestView.Visibility = Show(Active);
        Resize(Active ? ActiveSize : IdleSize);
    }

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
        if (!Shell.IsMouseOver) ShowRest();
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
        ClipboardPanel.Visibility = Show(ClipboardTab.IsChecked == true);
    }

    static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    async void OnPrevious(object sender, RoutedEventArgs e) => await _media.PreviousAsync();
    async void OnPlay(object sender, RoutedEventArgs e) => await _media.ToggleAsync();
    async void OnNext(object sender, RoutedEventArgs e) => await _media.NextAsync();

    void OnQuit(object sender, RoutedEventArgs e) => Close();
}
