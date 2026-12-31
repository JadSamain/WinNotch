using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;

namespace WinNotch;

/// <summary>Paths pinned in the notch. Never touches the pinned files themselves.</summary>
public class PinnedFiles
{
    readonly string _json;

    public ObservableCollection<string> Items { get; }

    public PinnedFiles(string jsonPath, IEnumerable<string> defaults)
    {
        _json = jsonPath;
        Items = new(Read() ?? defaults);
    }

    public void Add(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        if (Items.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        Items.Add(path);
        Save();
    }

    public void Remove(string path)
    {
        if (Items.Remove(path)) Save();
    }

    List<string>? Read()
    {
        if (!File.Exists(_json)) return null;
        try
        {
            if (JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_json)) is { } items) return items;
        }
        catch (JsonException) { }
        File.Copy(_json, _json + ".bak", overwrite: true); // the next save replaces the unreadable file
        return null;
    }

    void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_json)!);
        File.WriteAllText(_json + ".tmp", JsonSerializer.Serialize(Items));
        File.Move(_json + ".tmp", _json, overwrite: true);
    }
}
