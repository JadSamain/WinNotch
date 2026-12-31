using System.IO;

namespace WinNotch.Tests;

public sealed class PinnedFilesTests : IDisposable
{
    static readonly string[] Defaults = { @"C:\Bureau", @"C:\Docs" };
    readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())).FullName;
    string Json => Path.Combine(_dir, "data", "pins.json");
    PinnedFiles Load() => new(Json, Defaults);

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void First_run_uses_defaults() => Assert.Equal(Defaults, Load().Items);

    [Fact]
    public void Add_persists_and_ignores_duplicates()
    {
        var pins = Load();
        pins.Add(@"C:\A");
        pins.Add(@"c:\a\");
        Assert.Equal(Defaults.Append(@"C:\A"), Load().Items);
    }

    [Fact]
    public void Removing_everything_stays_empty_after_reload()
    {
        var pins = Load();
        foreach (var path in Defaults) pins.Remove(path);
        Assert.Empty(Load().Items);
    }

    [Theory]
    [InlineData("{oops")]
    [InlineData("null")]
    public void Corrupt_json_falls_back_and_keeps_a_copy(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Json)!);
        File.WriteAllText(Json, content);
        var pins = Load();
        Assert.Equal(Defaults, pins.Items);
        Assert.NotNull(pins.Warning);
        Assert.Equal(content, File.ReadAllText(Json + ".bak"));
    }

    [Fact]
    public void Locked_file_neither_blocks_the_start_nor_gets_replaced()
    {
        var pins = Load();
        pins.Add(@"C:\A");
        PinnedFiles during;
        using (File.Open(Json, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            during = Load();
            Assert.Equal(Defaults, during.Items);
            Assert.NotNull(during.Warning);
            pins.Remove(@"C:\A"); // cannot be saved: must not throw
            Assert.NotNull(pins.Warning);
        }
        during.Add(@"C:\B");
        Assert.Equal(Defaults.Append(@"C:\A"), Load().Items);
    }
}
