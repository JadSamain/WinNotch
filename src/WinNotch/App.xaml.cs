using System.IO;
using System.Windows;
using static System.Environment;

namespace WinNotch;

public partial class App : Application
{
    // Not %APPDATA%: a launch from a packaged app (Claude desktop) would get a private copy of it.
    static readonly string Data = Path.Combine(GetFolderPath(SpecialFolder.UserProfile), ".winnotch");

    Mutex? _single;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, @"Local\WinNotch", out var first);
        if (!first) { Shutdown(); return; }

        var media = new MediaService();
        var pins = new PinnedFiles(Path.Combine(Data, "pins.json"), new[]
        {
            GetFolderPath(SpecialFolder.DesktopDirectory), GetFolderPath(SpecialFolder.MyDocuments),
            Native.DownloadsFolder(), GetFolderPath(SpecialFolder.MyPictures),
        });
        MainWindow = new NotchWindow(media, pins);
        MainWindow.Show();
        await media.StartAsync();
    }
}
