using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinNotch;

public class ClipboardWatcher
{
    const int WM_CLIPBOARDUPDATE = 0x031D;
    const string OwnCopy = "WinNotch";

    readonly ClipboardHistory _history;

    /// <summary>Raised for each new image.</summary>
    // shortcut: an image copied from a web page counts as a screenshot, check the clipboard owner if that annoys.
    public event Action<ClipboardEntry>? ScreenshotTaken;

    public ClipboardWatcher(IntPtr hwnd, ClipboardHistory history)
    {
        _history = history;
        HwndSource.FromHwnd(hwnd).AddHook(OnMessage);
        Native.AddClipboardFormatListener(hwnd);
    }

    /// <summary>True when the source app (password managers do this) asks not to be recorded.</summary>
    public static bool IsPrivate(IDataObject data) =>
        data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") ||
        data.GetDataPresent("Clipboard Viewer Ignore") ||
        data.GetDataPresent("CanIncludeInClipboardHistory") &&
        data.GetData("CanIncludeInClipboardHistory") is MemoryStream flag && flag.ReadByte() == 0;

    public void Copy(ClipboardEntry entry)
    {
        var data = new DataObject();
        data.SetData(OwnCopy, true);
        if (entry.Text != null) data.SetText(entry.Text);
        else data.SetImage(entry.Image!);
        try { Clipboard.SetDataObject(data, copy: true); }
        catch (ExternalException) { return; } // held by another app: the user can click again
        _history.Add(entry);
    }

    IntPtr OnMessage(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message == WM_CLIPBOARDUPDATE) Record();
        return IntPtr.Zero;
    }

    async void Record()
    {
        for (var attempt = 0; attempt < 2; attempt++) // WPF already retries for a second by itself
        {
            await Task.Delay(50); // the app that just copied often still holds the clipboard
            try
            {
                if (Read() is { } entry && _history.Add(entry) && entry.Image != null) ScreenshotTaken?.Invoke(entry);
                return;
            }
            catch (ExternalException) { }
        }
    }

    static ClipboardEntry? Read()
    {
        var data = Clipboard.GetDataObject();
        if (data == null || data.GetDataPresent(OwnCopy) || IsPrivate(data)) return null;
        // Text first: Excel and Word also attach a picture of what was copied.
        if (data.GetDataPresent(DataFormats.UnicodeText))
            return data.GetData(DataFormats.UnicodeText) is string text && !string.IsNullOrWhiteSpace(text)
                ? new ClipboardEntry(text, text, null) : null;
        if (!data.GetDataPresent(DataFormats.Bitmap) || Clipboard.GetImage() is not { } source) return null;

        // Bgr32 drops the alpha channel, which many apps leave at 0 and would make the image invisible.
        var stride = source.PixelWidth * 4;
        var pixels = new byte[stride * source.PixelHeight];
        new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0).CopyPixels(pixels, stride, 0);
        var image = BitmapSource.Create(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        image.Freeze();
        return new ClipboardEntry(Convert.ToHexString(SHA256.HashData(pixels)), null, image);
    }
}
