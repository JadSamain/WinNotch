using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace WinNotch;

public enum NotchTab { Home, Files, Clipboard }

public partial class NotchWindow : Window
{
    static readonly Size IdleSize = new(160, 8), ActiveSize = new(240, 30), OpenSize = new(640, 240);

    readonly DispatcherTimer _close = new();
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };

    public NotchWindow()
    {
        InitializeComponent();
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

    void ShowOpen()
    {
        RestView.Visibility = Visibility.Collapsed;
        OpenView.Visibility = Visibility.Visible;
        Resize(OpenSize);
    }

    void ShowRest()
    {
        OpenView.Visibility = Visibility.Collapsed;
        RestView.Visibility = Visibility.Visible;
        Resize(IdleSize);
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

    void OnQuit(object sender, RoutedEventArgs e) => Close();
}
