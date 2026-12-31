using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinNotch.Tests;

public class ClipboardHistoryTests
{
    readonly ClipboardHistory _history = new();

    static ClipboardEntry Text(string text) => new(text, text, null);
    static ClipboardEntry Image(int n) =>
        new($"image {n}", null, BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, new byte[4], 4));

    [Fact]
    public void Newest_first_and_capped_at_20()
    {
        for (var i = 1; i <= 25; i++) _history.Add(Text($"{i}"));
        Assert.Equal(Enumerable.Range(6, 20).Reverse().Select(i => $"{i}"), _history.Items.Select(e => e.Text));
    }

    [Fact]
    public void Keeps_at_most_5_images()
    {
        for (var i = 1; i <= 3; i++) _history.Add(Text($"{i}"));
        for (var i = 1; i <= 7; i++) _history.Add(Image(i));
        Assert.Equal(new[] { "image 7", "image 6", "image 5", "image 4", "image 3", "3", "2", "1" },
            _history.Items.Select(e => e.Key));
    }

    [Fact]
    public void Duplicate_moves_to_top_and_returns_false()
    {
        Assert.True(_history.Add(Text("a")));
        Assert.True(_history.Add(Text("b")));
        Assert.False(_history.Add(Text("a")));
        Assert.Equal(new[] { "a", "b" }, _history.Items.Select(e => e.Key));
    }

    [Fact]
    public void Password_manager_content_is_private()
    {
        Assert.True(ClipboardWatcher.IsPrivate(With("ExcludeClipboardContentFromMonitorProcessing", 0)));
        Assert.True(ClipboardWatcher.IsPrivate(With("Clipboard Viewer Ignore", 0)));
        Assert.True(ClipboardWatcher.IsPrivate(With("CanIncludeInClipboardHistory", 0)));
        Assert.False(ClipboardWatcher.IsPrivate(With("CanIncludeInClipboardHistory", 1)));
        Assert.False(ClipboardWatcher.IsPrivate(new DataObject(DataFormats.UnicodeText, "secret")));
    }

    static DataObject With(string format, int value)
    {
        var data = new DataObject(DataFormats.UnicodeText, "secret");
        data.SetData(format, new MemoryStream(BitConverter.GetBytes(value)));
        return data;
    }
}
