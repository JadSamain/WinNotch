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
    static readonly Size IdleSize = new(160, 8), ActiveSize = new(240, 30), OpenSize = new(640, 240);

    readonly DispatcherTimer _close = new();
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };

    readonly MediaService _media;
    readonly PinnedFiles _pins;
    readonly ClipboardHistory _copies = new();
    readonly ClipboardWatcher _clipboard;
    int _pinsTurn;
    Point _dragStart;
    MediaState _song = MediaState.Empty;
    bool _resting = true;

    bool Active => _song.IsPlaying;

    public NotchWindow(MediaService media, PinnedFiles pins)
    {
        InitializeComponent();
        _media = media;
        _media.Changed += ShowSong;
        ShowSong(_song);
        _pins = pins;
        _pins.Items.CollectionChanged += (_, _) => ShowPins();
        Shell.MouseEnter += (_, _) => { _close.Stop(); ShowOpen(); };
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
        if (_resting) Expand(NotchTab.Files);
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
