using System.IO;
using TypeOver;
using Xunit;

namespace TypeOver.Tests;

public sealed class SettingsTests : IDisposable
{
    readonly string _directory = Path.Combine(Path.GetTempPath(), "TypeOverTests", Guid.NewGuid().ToString("n"));
    string FilePath => Path.Combine(_directory, "settings.json");

    [Fact]
    public void MissingFileGivesDefaults()
    {
        var settings = new SettingsStore(FilePath).Load();
        Assert.Equal(new Settings(), settings);
        Assert.True(settings.TrackpadEnabled);
        Assert.Equal(1, settings.PointerSpeed);
    }

    [Fact]
    public void RoundTripsAndCreatesDirectory()
    {
        var store = new SettingsStore(FilePath);
        var saved = new Settings { PointerSpeed = 2.5, ScrollSpeed = 0.5, InvertScroll = true, TrackpadEnabled = false };
        Assert.True(store.Save(saved));
        Assert.Equal(saved, store.Load());
    }

    [Fact]
    public void CorruptFileGivesDefaultsAndOutOfRangeValuesAreClamped()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, "{ not json");
        Assert.Equal(new Settings(), new SettingsStore(FilePath).Load());

        File.WriteAllText(FilePath, """{ "PointerSpeed": 99, "ScrollSpeed": -1 }""");
        var settings = new SettingsStore(FilePath).Load();
        Assert.Equal(Settings.MaxSpeed, settings.PointerSpeed);
        Assert.Equal(Settings.MinSpeed, settings.ScrollSpeed);
    }

    [Fact]
    public void DefaultPathIsInAppData() =>
        Assert.EndsWith(Path.Combine("TypeOver", "settings.json"), SettingsStore.DefaultPath);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }
}
