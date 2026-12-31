using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;

namespace WinNotch;

/// <summary>Paths pinned in the notch. Never touches the pinned files themselves.</summary>
public class PinnedFiles
{
    readonly string _json;
    readonly bool _unreadable; // never save over a list that could not be read

    public ObservableCollection<string> Items { get; }

    /// <summary>What to tell the user when the list could not be read or saved.</summary>
    public string? Warning { get; private set; }

    public PinnedFiles(string jsonPath, IEnumerable<string> defaults)
    {
        _json = jsonPath;
        try { Items = new(Read() ?? defaults); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _unreadable = true;
            Items = new(defaults);
            Warning = "Tes épingles sont illisibles pour le moment. Relance WinNotch pour réessayer.";
        }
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
        File.Copy(_json, _json + ".bak", overwrite: true); // the next save replaces the damaged file
        Warning = "Ta liste d'épingles était abîmée : elle a été remise à zéro.";
        return null;
    }

    void Save()
    {
        if (_unreadable) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_json)!);
            File.WriteAllText(_json + ".tmp", JsonSerializer.Serialize(Items));
            File.Move(_json + ".tmp", _json, overwrite: true);
            Warning = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Warning = "Ce changement n'a pas pu être enregistré.";
        }
    }
}
