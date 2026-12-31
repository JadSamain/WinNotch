using System.Windows;

namespace WinNotch;

public partial class App : Application
{
    Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, @"Local\WinNotch", out var first);
        if (!first) { Shutdown(); return; }

        MainWindow = new NotchWindow();
        MainWindow.Show();
    }
}
