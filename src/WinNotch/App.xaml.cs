using System.IO;
using System.Net.Http;
using System.Windows;
using static System.Environment;

namespace WinNotch;

public partial class App : Application
{
    // Not %APPDATA%: a launch from a packaged app (Claude desktop) would get a private copy of it.
    static readonly string Data = Path.Combine(GetFolderPath(SpecialFolder.UserProfile), ".winnotch");

    const string DiscordClientId = "1588149543445205124"; // public identifier, not a secret

    readonly CancellationTokenSource _stop = new();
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
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WinNotch/1.0");
        var auth = new DiscordAuth(DiscordClientId, Path.Combine(Data, "discord.bin"), http);
        var discord = new DiscordClient(DiscordClientId, auth.GetStoredTokenAsync, auth.AuthorizeAsync,
            "discord-ipc-", TimeSpan.FromSeconds(5));
        MainWindow = new NotchWindow(media, pins, discord, http, Path.Combine(Data, "lyrics.on"));
        MainWindow.Show();
        // An overlay that vanishes is worse than one failed action. Only once the window is visible, or a failed start would linger.
        DispatcherUnhandledException += (_, error) =>
        {
            error.Handled = true;
            try { File.AppendAllText(Path.Combine(Data, "errors.log"), $"{DateTime.Now:s} {error.Exception}\n"); } catch (Exception) { }
        };
        _ = Task.Run(() => discord.RunAsync(_stop.Token));
        await media.StartAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _stop.Cancel();
        base.OnExit(e);
    }
}
