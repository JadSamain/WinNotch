using System.Collections.ObjectModel;
using System.Windows.Media.Imaging;

namespace WinNotch;

/// <param name="Key">Identifies the content: the text itself, or a hash of the pixels.</param>
public record ClipboardEntry(string Key, string? Text, BitmapSource? Image)
{
    /// <summary>What the tile shows; laying out a very long text would freeze the notch.</summary>
    public string? Preview => Text is { Length: > 300 } ? Text[..300].Trim() : Text?.Trim();
}

/// <summary>Kept in memory only: copied text can be sensitive.</summary>
public class ClipboardHistory
{
    const int MaxItems = 20;
    const int MaxImages = 5; // about 8 MB of memory for each 1080p screenshot

    public ObservableCollection<ClipboardEntry> Items { get; } = new();

    /// <returns>False when the entry was already there; it then moves to the top.</returns>
    public bool Add(ClipboardEntry entry)
    {
        var known = Items.FirstOrDefault(e => e.Key == entry.Key);
        if (known != null) Items.Remove(known);
        Items.Insert(0, entry);
        if (Items.Count(e => e.Image != null) > MaxImages) Items.Remove(Items.Last(e => e.Image != null));
        if (Items.Count > MaxItems) Items.RemoveAt(MaxItems);
        return known == null;
    }

    public void Clear() => Items.Clear();
}
